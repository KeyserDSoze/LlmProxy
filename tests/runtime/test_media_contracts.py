"""Qwen3-TTS and CTranslate2 Whisper contracts. No GPU, PyTorch or third-party package required."""
import base64
import importlib.util
import pathlib
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2] / "distribution"


def load(folder: str, name: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / folder / "contract.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


tts = load("qwen-tts-runtime", "llmproxy_qwen_tts_contract")
whisper = load("faster-whisper-runtime", "llmproxy_whisper_contract")

MODEL = "org/voice"
SPEAKERS = ["ryan", "vivian"]
AUDIO = base64.b64encode(b"R" * 400).decode()


def plan(kind, **request):
    return tts.plan(model_type=kind, speakers=SPEAKERS, model_id=MODEL,
                    request={"model": MODEL, "input": "Hello", "voice": "Ryan"} | request)


class QwenTtsContractTests(unittest.TestCase):
    def test_custom_voice_uses_the_voice_name_and_optional_instructions(self):
        call = plan("custom_voice", instructions="cheerful", language="it")
        self.assertEqual((call["method"], call["speaker"], call["instruct"], call["language"], call["format"]),
                         ("generate_custom_voice", "ryan", "cheerful", "italian", "mp3"))
        with self.assertRaisesRegex(ValueError, "ryan, vivian"):
            plan("custom_voice", voice="alloy")

    def test_voice_design_needs_a_description(self):
        self.assertEqual(plan("voice_design", instructions="old sailor")["instruct"], "old sailor")
        self.assertEqual(plan("voice_design", voice="a young woman")["instruct"], "a young woman")
        with self.assertRaisesRegex(ValueError, "description"):
            plan("voice_design", voice="default")

    def test_cloning_takes_base64_only(self):
        call = plan("base", ref_audio="data:audio/wav;base64," + AUDIO, ref_text="Hi there")
        self.assertEqual((call["method"], call["ref_text"], call["x_vector_only_mode"], len(call["reference"])),
                         ("generate_voice_clone", "Hi there", False, 400))
        self.assertTrue(plan("base", ref_audio=AUDIO)["x_vector_only_mode"])
        with self.assertRaisesRegex(ValueError, "ref_audio"):
            plan("base")
        for unsafe in ("https://example.com/a.wav", "/etc/passwd", "file:///etc/passwd", "data:text/plain;base64," + AUDIO,
                       "A" * (5 * 1024 * 1024)):
            with self.subTest(unsafe=unsafe[:40]), self.assertRaises(ValueError):
                plan("base", ref_audio=unsafe)

    def test_vllm_omni_fields_task_type_and_seed(self):
        call = plan("voice_design", voice=None, instructions="old man", task_type="VoiceDesign", language="Italian", seed=7)
        self.assertEqual((call["language"], call["seed"], call["instruct"]), ("italian", 7, "old man"))
        self.assertEqual(plan("base", task_type="Base", ref_audio=AUDIO)["method"], "generate_voice_clone")
        for request in ({"task_type": "Base"}, {"task_type": "other"}, {"seed": -1}, {"seed": "7"}):
            with self.subTest(request=request), self.assertRaises(ValueError):
                plan("voice_design", instructions="old man", **request)

    def test_invalid_requests(self):
        for request in ({"input": ""}, {"input": "x" * 4097}, {"response_format": "aac"}, {"speed": 2},
                        {"language": "xx"}, {"instructions": "x" * 2001}, {"ref_audio": AUDIO}):
            with self.subTest(request=list(request)), self.assertRaises(ValueError):
                plan("custom_voice", **request)
        with self.assertRaises(LookupError):
            plan("custom_voice", model="other/model")

    def test_files_and_config(self):
        names = ["config.json", "model.safetensors", "speech_tokenizer/model.safetensors", "vocab.json",
                 "merges.txt", "README.md", "modeling.py", "pytorch_model.bin"]
        self.assertEqual(tts.select_files(names),
                         ["config.json", "model.safetensors", "speech_tokenizer/model.safetensors", "vocab.json", "merges.txt"])
        with self.assertRaises(ValueError):
            tts.select_files(["config.json", "model.safetensors"])
        tts.check_config({"model_type": "qwen3_tts", "tts_model_type": "base"})
        for bad in ({"model_type": "llama"}, {"model_type": "qwen3_tts", "tts_model_type": "other"},
                    {"model_type": "qwen3_tts", "tts_model_type": "base", "quantization_config": {"bits": 4}}):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                tts.check_config(bad)


class WhisperContractTests(unittest.TestCase):
    def test_only_ctranslate2_files(self):
        self.assertEqual(whisper.select_files(["config.json", "model.bin", "tokenizer.json", "vocabulary.txt",
                                               "pytorch_model.bin", "convert.py", "onnx/model.bin"]),
                         ["config.json", "model.bin", "tokenizer.json", "vocabulary.txt"])
        with self.assertRaises(ValueError):
            whisper.select_files(["config.json", "model.safetensors"])
        whisper.check_config({"lang_ids": [50259]})
        with self.assertRaises(ValueError):
            whisper.check_config({"architectures": ["Other"]})


if __name__ == "__main__":
    unittest.main()
