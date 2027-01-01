# Model kinds: one workspace and one API per kind

Admin → *Models & inference* has a workspace for every kind of model. They all use the same pages (**Discover & install**, **Installed**, **Jobs**, **Publishing**) and the same components; only the catalog, the endpoint and the properties that make sense change.

Publishing always lists all registered names of the current kind, even when stopped/unrouted. Its existing-model selector shows servers/process state and prefills the current public name; renaming never reinstalls a model. Background health/activation recovery is shared by every kind (`docs/model-publishing.md`). The external-runtime surface selector is fixed to the workspace; there is no cross-kind override.

| Workspace | Surface (internal) | API | Runtime today | Published properties |
| --- | --- | --- | --- | --- |
| Text (chat) | `OpenAi` | `/v1/chat/completions`, `/v1/responses` | vLLM, SGLang, llama.cpp, AirLLM | tools, vision, reasoning, streaming, context, max output |
| Images | `ImageGeneration` | `/v1/images/generations` | Diffusers: Stable Diffusion and SDXL (NVIDIA GPU, experimental) | n/a |
| Text to speech | `SpeechSynthesis` | `/v1/audio/speech` | Kokoro (CPU); Qwen3-TTS (NVIDIA GPU, experimental) | n/a |
| Music | `MusicGeneration` | `/v1/audio/songs` | ACE-Step 1.5 (NVIDIA GPU, experimental) | n/a |
| Speech to text | `AudioTranscription` | `/v1/audio/transcriptions`, `/v1/audio/translations` | faster-whisper (CPU) | n/a |
| Voice (streaming) | `Realtime` | `GET /v1/realtime` (WebSocket) | none bundled; any runtime the gateway reaches directly | n/a |
| Embeddings | `Embedding` | `/v1/embeddings` | llama.cpp `--embedding` (GGUF) | context window |
| System One | `SystemOne` | `/v1/systemone` | Laya (CPU) | n/a; its guided setup is the *Setup* tab |

The **Playground** has one tab per kind (Model chat, Images, Text to speech, Music, Speech to text, Embeddings, System One classifier), each offering only that kind's running models and sending the same request body as the public endpoint through `/api/admin/testing/{images|speech|songs|transcriptions|embeddings}` (`AdminWrite`; same routing, capacity and runtime call as the public route, authenticated by the administrator session). Streaming voice has no Playground tab yet: a browser WebSocket through the administrator session is not built. `GET /v1/modalities` lists every modality with its running models.

By default a workspace lists what is running: *Installed* shows running, starting, installing and failed-to-start models, *Publishing* shows routable models; a tick shows the stopped ones so they can be started or removed. The public `GET /v1/models` follows the same rule.

A model appears in exactly one workspace, by its kind: installed cards, install jobs, the catalog and Publishing are all filtered, so a System One classifier (Laya) never shows up among the text models and an embedding model never among the voice models. System One's own workspace has the same four tabs plus **Setup** (default classifier and connection of an external service); the old address `/admin/system-one` opens it.

The workspace is selected by `?kind=` in the URL (`/admin/models?kind=Embedding`); a missing or unknown value means Text. *Publishing* lists only the models of the workspace; a checkbox shows every type.

## Your own models from Hugging Face

| Workspace | Button | Engine | Accepted repositories |
| --- | --- | --- | --- |
| Text (chat) | *Install custom model* | vLLM, SGLang, llama.cpp, AirLLM | as before: inspected from the Hub, with suggested properties |
| Embeddings | *Install custom GGUF embedding model* | llama.cpp | GGUF |
| Text to speech | *Install custom Qwen3-TTS model* | `qwen-tts` | Qwen3-TTS (CustomVoice, VoiceDesign, Base), original or fine-tuned safetensors; no MLX, GGUF or quantized builds |
| Images | *Install custom Diffusers model* | `diffusers` | `StableDiffusionPipeline` / `StableDiffusionXLPipeline` in the Diffusers folder layout with safetensors weights (`fp16` copy preferred) |
| Speech to text | *Install custom Whisper model* | `faster-whisper` | CTranslate2 conversions of Whisper (`model.bin` + `config.json`) |

Music, streaming voice and System One have no general engine, so they offer the curated profiles only.

For the three media engines the kind comes from the engine, the profile is fixed (no context, sequences or launch arguments, one GPU for `qwen-tts` and `diffusers`) and the installation needs the licence acknowledgement. **Repository code is never executed and pickle weights are never downloaded**: each adapter has a `contract.py` that lists the files it may fetch and checks the repository's own configuration before anything large is downloaded, so an unsupported repository fails in seconds with the reason on the job. A custom model is *unverified*: its memory need and quality are unknown until you run it.

## Most downloaded on Hugging Face

*Discover & install* shows, above the text search, the **ten most downloaded repositories of that kind that can be installed here**, with the engine that would load each (a curated profile when one exists), and a folded list of popular ones that cannot, with the reason: an add-on such as a LoRA, a packaging no engine reads (MLX, ONNX, Core ML, single-file repacks), an architecture newer than the installed engine, or a family no engine serves. Gated repositories stay listed and say that access must be approved on Hugging Face first. Voice (streaming) and System One have nothing to rank.

**Music** is shorter: a **top five**, one model per publisher (the part before `/`), with repackaged copies (GGUF, audio.cpp, single-file) and add-ons left out, because a few models appear many times under other names. The ones without an engine are shown open. Downloads count only the publisher's own repository, so a model mostly downloaded through copies ranks low. Today only ACE-Step 1.5 has an engine.

`GET /api/admin/model-management/hugging-face/popular?kind=<Surface>` returns `{kind, installable[], other[]}` (`id`, `downloads` of the last 30 days, `likes`, `license`, `gated`, `url`, `runtime`, `catalogModelId`, `reason` = `adapter` | `format` | `newer_engine` | `no_engine`). It reads only public Hub metadata (no token), caches each kind for 10 minutes and answers `503` when the Hub is unreachable. Text asks only for repositories with a chat template. The judgement is made from the file list and configuration, so it is a filter, not a promise: the Agent checks again at install and a start can still fail for memory.

## Embeddings

Curated GGUF models (Qwen3 Embedding 0.6B and 4B, BGE-M3, Nomic Embed Text v1.5) are installed like any other model. The gateway starts llama.cpp with `--embedding` and a physical batch (`--batch-size`/`--ubatch-size`) as large as the per-slot context (at most 8192), because llama.cpp refuses an input longer than the physical batch. The pooling type comes from the GGUF file. *Install custom GGUF embedding model* accepts any GGUF repository (the kind travels with the install so the model is registered as an embedding model).

Limits to know: dense vectors only; very long inputs are bounded by the served context; throughput and the right number of parallel slots must be measured on your hardware before bulk indexing.

## Music

`POST /v1/audio/songs` turns lyrics (or an instrumental brief), a style and a title into an audio file. The first curated model is ACE-Step 1.5 on the new `acestep` runtime (NVIDIA GPU, fixed profile, no Capacity button). The call is synchronous and a song takes minutes, so it always runs as a background job (`202` + `/v1/jobs`, `docs/long-requests.md`). Full contract, runtime, weights and open questions: `docs/music-generation.md`.

## Voice (streaming)

`/v1/realtime` is prepared and tested with a real WebSocket relay, but there is no curated runtime yet and the Agent relay does not carry WebSocket. Until a runtime that speaks the realtime protocol is validated on the target hardware, treat it as available only for directly reachable runtimes.

## Jobs

The *Jobs* tab is one compact table for downloads, model starts and administrative operations of the workspace: type, model, status, progress, start time and the actions that apply (cancel, retry, register, start, activate). It is paginated (10, 25 or 50 rows) and shows what is running or waiting for you by default; failures open their diagnosis by themselves.
