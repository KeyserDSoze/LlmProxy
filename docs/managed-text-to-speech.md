# Managed text-to-speech

Two engines serve `POST /v1/audio/speech`: Kokoro (CPU, one English voice) and Qwen3-TTS (NVIDIA GPU). The request schema of both is in `docs/api-contract.md`.

## Experimental managed Kokoro CPU TTS

First iterative runtime proposal for issue #24. Uses Apache-2.0 checkpoint
`hexgrad/Kokoro-82M` and the curated American English `af_heart` voice.
This is separate from managed Chat, Whisper STT and System One. Exposes a
constrained `POST /v1/audio/speech` accepting the OpenAI `model`, `input`,
`voice`, `response_format` and `speed` properties. The initial adapter
supports only `response_format=wav`, voice `af_heart` and speed 0.5–2;
unsupported formats/voices return 422 rather than pretending to work.

Agent installs pinned HF weights, serializes CPU inference, stops/starts via
the existing managed container lifecycle, and registers only on
`ModelSurface.AudioSpeech`. No real-time streaming, voice cloning or
unbounded length: inputs are limited to 4,000 characters.

The runtime includes `espeak-ng`; its licensing and the complete third-party
dependency tree require an explicit redistribution review before production.
The model weights have a separate Apache-2.0 license.

### Acceptance prerequisites

- Build on Linux amd64 and GB10 arm64 with package and PyTorch wheel smoke.
- Download snapshot and `af_heart` voice, test cold/offline starts with
  `HF_HUB_OFFLINE=1`, verify loaded SHA and assert no implicit network fetch.
- Synthesize 2–3 English utterances through `/v1/audio/speech`, decode
  actual RIFF/WAVE audio and listen for audible content.
- Check input/output limits, unsupported formats/voices, full API key and
  relay routing, CPU latency, memory, restart, update and uninstall.
- Explicitly confirm gateway request audit stores metadata, never WAV bytes.
- Add more voices/languages and MP3 only after validated format conversion
  and voice licensing.

Not production ready until both ARM64 and x64 audio acceptance and legal
review are complete.

## Experimental managed Qwen3-TTS (`qwen-tts`)

Adapter in `distribution/qwen-tts-runtime/` around the official `qwen-tts==0.1.1` package (torch 2.10; CUDA 12.8 on amd64, CUDA 13 on ARM64/GB10 with `Dockerfile.arm64`). The Node Agent builds `llmproxy-qwen-tts:0.1` on the server, downloads the pinned safetensors and tokenizer files of one repository and starts it offline on one GPU. Ready means a short generation succeeded.

| Curated name | Repository | How the voice is chosen |
| --- | --- | --- |
| `qwen3-tts-voice-design` | `Qwen/Qwen3-TTS-12Hz-1.7B-VoiceDesign` | described in `instructions` |
| `qwen3-tts-base` | `Qwen/Qwen3-TTS-12Hz-1.7B-Base` | cloned from `ref_audio` |
| `qwen3-tts-custom-voice` | `Qwen/Qwen3-TTS-12Hz-1.7B-CustomVoice` | preset `voice` |
| `qwen3-tts-custom-voice-0-6b` | `Qwen/Qwen3-TTS-12Hz-0.6B-CustomVoice` | preset `voice`, smaller |

The curated names are the default published names; any other Qwen3-TTS repository installs through *Install custom Qwen3-TTS model*. All are Apache-2.0 as published by Qwen.

**One character, many sentences.** VoiceDesign invents the voice from the description at every call, so different sentences can sound slightly different even with the same `seed`. For a stable character, generate one sample with VoiceDesign and clone it with Base (`ref_audio` + `ref_text`), which needs both models installed (two processes, each with its own weights in GPU memory).

**Memory planning.** Admin asks for at least 8 GiB of GPU memory and 8 GiB of system RAM (16 GiB together on a Spark, whose memory is shared); 6 + 8 for the 0.6B model. These are estimates from figures others published for the 1.7B models in BF16, not measurements of ours: weights of 4.2 GiB on disk, about 4–6.6 GiB of GPU memory and 2–5.6 GiB of process RAM ([Faster Qwen3-TTS Studio memory benchmark](https://hangry-labs.github.io/faster-qwen3-tts-studio/benchmarks/memory/gpu/BENCHMARKS.html), another implementation; [about 6 GB per 1.7B model on GB10](https://forums.developer.nvidia.com/t/three-times-voiceclone-voicedesign-customvoice-faster-qwen3-tts-for-nvidia-dgx-spark-gb10/370530)). *What's running* shows the real figure once a model is installed.

**Verified:** the adapter with the real library on CPU, with tiny CustomVoice, VoiceDesign and Base checkpoints, through the Agent's own download script; dependency resolution for Linux ARM64. **Not verified:** the image build and any generation on a GB10 or other NVIDIA GPU, memory use, speed and audio quality. The faster `faster-qwen3-tts` implementation is not used.
