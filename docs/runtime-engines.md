# Runtime engines

An **engine** is the program that runs a model on a server: llama.cpp, vLLM, SGLang, AirLLM, faster-whisper, Kokoro, Qwen3-TTS, Diffusers, ACE-Step (songs), Laya. On a node each one is a Docker image. Admin → **Servers & hardware → Engines** shows, per server, which engines are installed, at which version, what uses them, and lets an administrator install, update, uninstall and schedule automatic updates.

Model weights are separate from engines (Hugging Face cache, GGUF store). Installing, updating or removing an engine never touches downloaded model files.

## Engines

| Id | Source | Image (default) | Serves |
|---|---|---|---|
| `vllm` | pulled | `vllm/vllm-openai:latest` | Text (chat) |
| `llama.cpp` | pulled | `ghcr.io/ggml-org/llama.cpp:server-cuda` | Text (chat), Embeddings |
| `sglang` | pulled | `lmsysorg/sglang:latest` | Text (chat) |
| `airllm` | built | `llmproxy-airllm:0.3` | Text (chat), experimental |
| `faster-whisper` | built | `llmproxy-faster-whisper:0.2` | Speech to text |
| `kokoro` | built | `llmproxy-kokoro:0.1` | Text to speech |
| `qwen-tts` | built | `llmproxy-qwen-tts:0.1` | Text to speech |
| `diffusers` | built | `llmproxy-diffusers:0.2` | Images |
| `laya` | built | `llmproxy-laya:0.1` | System One |

*Pulled* engines come from a registry (`docker pull`). *Built* engines are adapters shipped inside the Agent release and built on the server (`docker build --pull`, ARM64 recipe where one exists). The image names follow the Agent options (`DockerImage`, `LlamaCppDockerImage`, `SglangDockerImage`); the inventory resolves them with the same function the model runtime uses, so "installed" cannot disagree with what a model would start.

## What the page shows

- **Status**: Installed / Not installed / Installing / Updating.
- **Version**: the OCI `org.opencontainers.image.version` label if the image has one (a repository path or a long commit hash in it is shortened), otherwise its tag; plus the short image id, an optional revision label, creation date and size. A moving tag such as `latest` or `server-cuda` is shown as the tag; the image id and date are what tell two pulls apart.
- **Used by**: registered installations matched by runtime/container identity, plus running containers with current-image ancestry (deduplicated). After a pull, containers still running the previous image are counted too. Docker inventory failures are errors, never a false zero. Uninstall uses the same check.
- **Updates**: filled in by *Check for updates*. For a pulled image the Agent asks the registry for the digest the tag points to (HEAD on the manifest with the anonymous token flow, the same request Docker makes; no Docker plugin, no download) and compares it with the digests the image was pulled with: *Update available*, *Up to date*, or *Cannot tell* (private repository, no internet from the server, or an image that was not pulled from a registry). Built engines have no registry; *Update* rebuilds them with fresh base layers.
- **Actions**: Install, Update, Uninstall (refused while a running model uses the engine), Cancel for a running job.

Install and Update are **jobs on the Agent** (persisted in `engine-jobs.json`): closing the browser or losing the tunnel does not cancel them, progress is shown in the row, and the Agent runs one engine operation at a time (a second request answers `409`). A job interrupted by an Agent restart is marked `interrupted`; run it again.

A running model keeps the image it started from; a new image applies when it restarts. The Update dialog (shown when running models use the engine) and each automatic-update policy offer **Restart the running models afterwards**, which restarts them one at a time with routing taken off first (see `docs/model-bootstrap.md`). Uninstalling an engine used by stopped models is allowed; those models set the engine up again when they start.

**Activity panel.** Engine installs and updates appear in the pop-up at the bottom right on every page, like downloads and model starts, so you can move around Admin and return to the engines of that server with one click (`/admin/infrastructure?section=engines&node=<id>`). The gateway-side restart of the models shows as *Restart models · <engine>*.

## Automatic updates

A schedule is set **per engine** (*Auto-update…*) or once **for every engine of a server** (*Every engine on this server → Set rule…*). The server rule covers installed engines that have no schedule of their own, including ones installed later.

| Choice | Values |
|---|---|
| How often | every 5–1440 minutes, every day at a time, every week on a day at a time (IANA time zone, default the browser's) |
| When a newer version exists | **Install it** or **Only tell me** |
| Restart the running models after an update | on by default, one at a time with routing taken off first |

The gateway worker `RuntimeEngineUpdateWorker` looks every minute, claims a due schedule with a single conditional `UPDATE` (so only one replica acts), asks the Agent for the engines and, for downloaded images, whether the registry has a newer one, then:

- downloads only when there is something newer; a daily or weekly schedule also pulls when the registry cannot be checked, a short interval does not;
- **built** engines have nothing to check (a newer adapter arrives with an Agent update): a daily or weekly schedule that installs rebuilds them with fresh base layers, an interval or *Only tell me* leaves them alone;
- never installs an engine that is not installed;
- records `updated`, `up_to_date`, `update_available`, `not_checkable`, `unknown`, `skipped`, `failed` or `waiting` (shown in the row; updates and new failures are audited as `engine.auto-update`, actor `scheduler`).

A daily or weekly slot missed because the gateway or server was unreachable is retried every 15 minutes for 12 hours.

**Short intervals and restarts.** Some images, llama.cpp's among them, are published several times a day. With a short interval and restart on, the models using them reload every time. Use *Only tell me* or a nightly time if that is not wanted.

Programs that are not engines of LlmProxy (a hand-installed llama.cpp service, for example) are not updated by this: see `docs/host-workloads.md`.

## API

Admin API, `AdminRead` for reads and `AdminWrite` for the rest:

```http
GET    /api/admin/engines/nodes/{nodeId}                      inventory + policies + jobs
POST   /api/admin/engines/nodes/{nodeId}/check-updates
POST   /api/admin/engines/nodes/{nodeId}/{engineId}/jobs      {"action":"install"|"update","restartModels":false}  -> 202
DELETE /api/admin/engines/nodes/{nodeId}/jobs/{jobId}         cancel
DELETE /api/admin/engines/nodes/{nodeId}/{engineId}           uninstall (409 while in use)
GET    /api/admin/engines/nodes/{nodeId}/jobs                 only the Agent's engine jobs (what the activity panel polls)
PUT    /api/admin/engines/nodes/{nodeId}/{engineId}/policy    {"autoUpdate":true,"frequency":"daily","updateAtLocal":"03:30","timeZone":"Europe/Rome","restartModels":true,"checkOnly":false}
PUT    /api/admin/engines/nodes/{nodeId}/policy               same body, for every engine; frequency "interval" uses intervalMinutes, "weekly" uses weekday (0 = Sunday)
```

Agent API (management port, bearer token; paths are on the relay allow-list for outbound Agents):

```http
GET    /v1/runtime-engines
POST   /v1/runtime-engines/check-updates
GET    /v1/runtime-engines/jobs
POST   /v1/runtime-engines/{engineId}/jobs
DELETE /v1/runtime-engines/jobs/{jobId}
DELETE /v1/runtime-engines/{engineId}
```

## Requirements and limits

- The Agent must be a release that includes these endpoints. An older Agent answers 404 and the page says "Upgrade the Agent first".
- Update checks need the server to reach the registry; pulls need it too. Private registries are reported as *Cannot tell* (no stored registry credentials).
- The llama.cpp *build number* (`llama-server --version`) is not read; use the tag, image id and date.
- Validated against real Docker and a real registry on a development host (install job with progress, concurrent job refused, up-to-date, update available, update that changed the image, remove, unknown engine, bad action, missing token); the target ARM64/GB10 server is still **EXTERNAL**.
