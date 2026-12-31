"""Dependency-free contract of the Qwen3-TTS adapter: request validation and the files an install may download.

Tested in CI without torch, a model or a GPU.
"""
import base64
import binascii

MODEL_TYPES = ("custom_voice", "voice_design", "base")
FORMATS = {"mp3": "audio/mpeg", "wav": "audio/wav", "flac": "audio/flac"}
LANGUAGES = {
    "zh": "chinese", "en": "english", "ja": "japanese", "ko": "korean", "de": "german",
    "fr": "french", "ru": "russian", "pt": "portuguese", "es": "spanish", "it": "italian",
}
# Field names follow vLLM-Omni, so a client written for it works unchanged.
TASK_TYPES = {"customvoice": "custom_voice", "voicedesign": "voice_design", "base": "base"}
MAX_SEED = 2147483647
# The reference travels inside the JSON body, which the gateway and the Agent relay cap at 4 MiB.
MAX_REFERENCE_BYTES = 3 * 1024 * 1024
MIN_REFERENCE_SECONDS = 1.0
MAX_REFERENCE_SECONDS = 60.0


def select_files(names: list[str]) -> list[str]:
    """Weights and tokenizer data only: no scripts, pickles or archives are ever downloaded."""
    files = [name for name in names if name.lower().endswith((".json", ".txt", ".safetensors"))]
    if "config.json" not in files or not any(n.endswith(".safetensors") and "/" not in n for n in files) \
            or not any(n.startswith("speech_tokenizer/") and n.endswith(".safetensors") for n in files):
        raise ValueError("This is not a complete Qwen3-TTS repository in safetensors format "
                         "(config.json, model weights and speech_tokenizer/ are required).")
    return files


CONFIG_FILE = "config.json"


def check_config(config: dict) -> None:
    if config.get("model_type") != "qwen3_tts" or config.get("tts_model_type") not in MODEL_TYPES:
        raise ValueError("Only Qwen3-TTS models (CustomVoice, VoiceDesign or Base) can run on this engine.")
    if config.get("quantization_config"):
        raise ValueError("Quantized Qwen3-TTS builds (for example MLX) are not supported; use the original weights.")


def decode_reference(value: str) -> bytes:
    """Accepts base64 or a data: URL only. The speech library would also open URLs and file paths, so those never reach it."""
    if not isinstance(value, str) or not value.strip():
        raise ValueError("ref_audio must be a base64 string or a data: URL")
    text = value.strip()
    if text.startswith("data:"):
        header, separator, text = text.partition(",")
        if not separator or not header.endswith(";base64") or not header.startswith("data:audio/"):
            raise ValueError("ref_audio data URL must be data:audio/...;base64,...")
    if len(text) > (MAX_REFERENCE_BYTES * 4) // 3 + 8:
        raise ValueError("ref_audio is larger than 3 MiB; send a clip of a few seconds")
    try:
        data = base64.b64decode(text, validate=True)
    except (binascii.Error, ValueError) as exc:
        raise ValueError("ref_audio is not valid base64 (URLs and file paths are not accepted)") from exc
    if len(data) < 100 or len(data) > MAX_REFERENCE_BYTES:
        raise ValueError("ref_audio must be an audio file of at most 3 MiB")
    return data


def plan(*, model_type: str, speakers: list[str], model_id: str, request: dict) -> dict:
    """Turns an OpenAI speech request into the call the model variant supports, or raises LookupError/ValueError."""
    if request.get("model") != model_id:
        raise LookupError("Unknown deployed model")
    text = request.get("input")
    if not isinstance(text, str) or not text.strip() or len(text) > 4096:
        raise ValueError("input must contain 1 to 4096 characters")
    audio_format = request.get("response_format") or "mp3"
    if audio_format not in FORMATS:
        raise ValueError("Supported response_format: " + ", ".join(FORMATS))
    speed = request.get("speed")
    if speed is not None and speed != 1:
        raise ValueError("This model does not support speed; describe the pace in instructions")
    instructions = request.get("instructions")
    if instructions is not None and (not isinstance(instructions, str) or len(instructions) > 2000):
        raise ValueError("instructions must be a string of at most 2000 characters")
    instructions = (instructions or "").strip()
    language = str(request.get("language") or "auto").strip().lower()
    language = LANGUAGES.get(language, language)
    if language != "auto" and language not in LANGUAGES.values():
        raise ValueError("Unsupported language; use auto or one of " + ", ".join(sorted(LANGUAGES)))
    task_type = request.get("task_type")
    if task_type is not None and TASK_TYPES.get(str(task_type).replace("_", "").lower()) != model_type:
        expected = next(name for name, value in (("CustomVoice", "custom_voice"), ("VoiceDesign", "voice_design"),
                                                 ("Base", "base")) if value == model_type)
        raise ValueError(f"task_type does not match this model, which serves {expected}")
    seed = request.get("seed")
    if seed is not None and (not isinstance(seed, int) or not 0 <= seed <= MAX_SEED):
        raise ValueError(f"seed must be an integer between 0 and {MAX_SEED}")
    voice = request.get("voice")
    voice = voice.strip() if isinstance(voice, str) else ""
    reference = request.get("ref_audio")
    if reference is not None and model_type != "base":
        raise ValueError("ref_audio is only for voice cloning (Base) models")

    call = {"text": text, "language": language, "format": audio_format, "seed": seed}
    if model_type == "custom_voice":
        speaker = voice.lower()
        if speaker not in speakers:
            raise ValueError("Unknown voice. Voices of this model: " + ", ".join(sorted(speakers)))
        call.update(method="generate_custom_voice", speaker=speaker, instruct=instructions or None)
    elif model_type == "voice_design":
        description = instructions or (voice if voice.lower() not in ("", "default", "auto") else "")
        if not description:
            raise ValueError("This model designs a voice from a description: send it in instructions")
        call.update(method="generate_voice_design", instruct=description)
    else:
        if reference is None:
            raise ValueError("This is a voice cloning model: send ref_audio (base64) "
                             "and, for better quality, ref_text")
        transcript = request.get("ref_text")
        if transcript is not None and (not isinstance(transcript, str) or len(transcript) > 2000):
            raise ValueError("ref_text must be a string of at most 2000 characters")
        transcript = (transcript or "").strip()
        call.update(method="generate_voice_clone", reference=decode_reference(reference),
                    ref_text=transcript or None, x_vector_only_mode=not transcript)
    return call
