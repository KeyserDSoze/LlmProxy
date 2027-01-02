## Unreleased — ACE-Step weights download

- Installing ACE-Step stopped after the image build with *"python3": executable file not found*. The image is now `llmproxy-acestep:0.2`. Needs the updated Agent, then *Retry install*.

## Unreleased — ACE-Step installs where DNS servers disagree

- The ACE-Step image build failed with *Name does not resolve* for `github.com` on a DGX Spark. Its download tool now resolves names like the rest of the system. Needs the updated Agent, then *Retry install*.

## Unreleased — Top five music models

- *Models → Music* ranks the five most downloaded music models, one per publisher and without repackaged copies. Only ACE-Step 1.5 can be installed.

## Unreleased — A failed download or build shows why

- A failed model installation or engine update showed the start of Docker's output and cut off the error itself. It now shows the end. Needs the updated Agent.

## Unreleased — Agent and gateway updates no longer fail with an unexplained error

- **Update agent** and **Release notes** answered HTTP 500 once GitHub's hourly limit for the server's address was used up. The release list is now read once for everyone, at most every 5 minutes, and an earlier copy is used while GitHub refuses; with none, the message says when to try again.

## Unreleased — Clean up a server, and engine update schedules

- **What's running** now lists the other programs on a server with their open ports and whether they start at boot, and can **stop** them, keep them from starting at boot and **start them again**. LlmProxy, Docker, SSH, networking and system services are protected. Needs the updated Agent. See `docs/host-workloads.md`.
- **Engine schedules**: every few minutes, daily or weekly; install the newer version or only say there is one; and one rule for every engine of a server.
- Database migration `AddEngineScheduleOptions` (new columns with defaults; existing daily schedules are unchanged).

## Unreleased — Lower memory requirement for Qwen3-TTS

- The curated Qwen3-TTS models now need 8 GiB of system RAM instead of 16 (16 GiB together with GPU memory on a DGX Spark, was 24), based on published measurements. See `docs/managed-text-to-speech.md`.

## Unreleased — Administration keys, API access and MCP server

- **Administration keys** (`lpm_…`, Admin → API credentials): read-only or manage, 1–365 days, shown once, revocable. They work on the whole `/api/admin` API; inference keys never get this permission.
- **MCP server** on `/mcp` with the same operations (`whoami`, `fleet_overview`, `list_operations`, `admin_read`, `admin_write`).
- Changes need an explicit confirmation and are audited. No key can read prompts or answers, obtain stored secrets, redirect a stored credential or create other keys.
- Database migration `AddManagementKeys` (new table only). Details in `docs/admin-api-mcp.md`.

## Unreleased — What is running on every server

- New Admin page **What's running** (under Infrastructure): per server, how the memory is split between models, processes LlmProxy did not start, the system, the reserve and what is free; the running models with what reserves their memory (context, parallel requests, GPU share) and their requests in the last 7 days; and suggestions (idle or unpublished models still holding memory, large contexts, vLLM reservations, outside processes) with a link to the action. `GET /api/admin/fleet/overview`.
- **Needs the new Agent release to say how much each model holds**: the Agent now matches host and GPU processes to their containers (name and systemd unit only, never command lines). With an older Agent the page still lists which processes hold GPU memory.

## Unreleased — Your own speech, image and transcription models, and the most downloaded per kind

- **Custom Hugging Face installs for Text to speech, Images and Speech to text**, as already for Text and Embeddings: any Qwen3-TTS repository (new `qwen-tts` engine), Stable Diffusion / SDXL repositories (`diffusers`) and CTranslate2 Whisper conversions (`faster-whisper`). Only safetensors or CTranslate2 weights are downloaded and repository code is never run; an unsupported repository is refused with the reason before the large download.
- **Qwen3-TTS** (Apache-2.0) with four curated profiles: VoiceDesign (voice from a description), Base (voice cloned from a sample) and CustomVoice 1.7B and 0.6B (preset voices). `POST /v1/audio/speech` now takes `instructions`, `language`, `task_type`, `seed`, `ref_audio` (base64 only) and `ref_text`, and `voice` is no longer required when one of `instructions`, `task_type` or `ref_audio` chooses the voice. Speech bodies may be up to 4 MiB. **Needs the new Agent release; built and run on CPU with tiny checkpoints only, not yet on the Spark GPU.**
- **Most downloaded on Hugging Face**, per kind of model, in *Discover & install*: the top 10 that can be installed here (one click) and, folded, the popular ones that cannot, with the reason.
- Playground: voice description and voice sample for Qwen3-TTS; image sizes corrected to 512, 768 and 1024 (256 was refused by the engine). Help has voice design and cloning examples.
- Engine images change tag (`llmproxy-diffusers:0.2`, `llmproxy-faster-whisper:0.2`): they are rebuilt the next time a model needs them.
- Fixed: a fresh Node Agent install did not copy the ACE-Step adapter.
- Security: `Microsoft.Identity.Web` 4.14.2 → 4.16.1 (GHSA-699m-v2jh-245p) and `Microsoft.Bcl.Cryptography` pinned to 10.0.16 (GHSA-jhxf-6qff-p2jg). Sign-in with a real Entra tenant is not covered by CI: check it after updating.

## Unreleased — Long requests: keep-alive and background jobs

- **No more 524 while a model works.** While the gateway waits for the inference node it keeps the connection alive: SSE comment lines on streams (after 15 s) and leading spaces before the JSON of non-streamed answers (after 60 s; chat, responses, images, embeddings, JSON transcriptions). Before that point errors keep their real status and failover; after it the `200` is already sent and a late failure arrives as an error object in the body (or an SSE `data:` event), with the real status in the metrics. Verified on a real Cloudflare tunnel. Binary audio and plain-text transcripts cannot carry filler. Settings `Gateway__KeepAlive__*`; see `docs/long-requests.md`.
- **Background jobs (`Prefer: respond-async`).** Chat, responses, images, speech, transcriptions and embeddings can answer `202` with a job: `GET /v1/jobs/{id}` (status and elapsed time), `GET /v1/jobs/{id}/result` (the answer exactly as the synchronous call would have returned it), `DELETE` (cancel or delete), `GET /v1/jobs`. `wait=N` returns directly when the request is quick. Results are stored encrypted, readable only by the key that asked, deleted after 24 hours. **Songs now always run as jobs** (`POST /v1/audio/songs` → `202`); the Playground follows the job, shows the time and can cancel it. New table `async_jobs` (migration `AddAsyncJobs`). Not built: a queue with position, progress percentages, webhooks.

## Unreleased — Announced answer length in Capacity

- **Capacity has a "Largest answer announced to clients" dropdown** (chat and embedding models): the `max_output_tokens` published on `/v1/models/details`, from 1K up to the window or *Not declared*. It is saved on its own (no restart, no request limit) with **Save announced answer length**, or together with a context change. See `docs/model-capacity.md`.

## Unreleased — Songs: `POST /v1/audio/songs` and the Music kind

- **New endpoint `POST /v1/audio/songs`** (LlmProxy extension, in the style of `/v1/audio/speech`): `style` (required), optional `lyrics` (empty = instrumental), `title`, `duration` (10–600 s), `language`, `response_format` (`mp3`, `wav`, `flac`, `opus`) and runtime hints (`bpm`, `key`, `seed`, `thinking`). The answer is the **audio file** with `Content-Type` and `Content-Disposition` (the title names the download and is written into the file tags), plus `X-Audio-Format/Duration/Seed`. Validated at the gateway, routed only to models of the new kind and never retried after the runtime accepted the song. A song always runs as a **background job** (see below).
- **New model kind Music** (`MusicGeneration`): its own workspace, Playground tab (title, style, lyrics, duration, format, audio player), Help tab with examples, `type: "music"` on `/v1/models/details` and `/v1/modalities` (input `text`, output `audio`), and a content-log rule like images/speech (no audio and no prompt in logs).
- **ACE-Step 1.5** (MIT) as the first curated music model on the new `acestep` runtime: an adapter that turns ACE-Step's asynchronous task API into one call for the gateway, built on the Spark from the exact reviewed ACE-Step commit (ARM64/CUDA 13 and x64/CUDA 12.8 Dockerfiles), pinned 9.4 GiB weights downloaded by an exact file allow-list, offline at run time, ready only after a probe song. One NVIDIA GPU, fixed profile (no Capacity button). **Needs the new Agent release and a first real build/generation on the Spark: experimental, not validated on target hardware.** See `docs/music-generation.md`.

## Unreleased — Workspaces per kind of model, embeddings, streaming voice and a compact Jobs table

- **Endpoint & platform guide documents every client API.** *Help & endpoints → Client endpoints* now has a tab per kind of model: **Discover & limits** (`GET /v1/models`, `GET /v1/models/details`, `GET /v1/modalities`, a response example built from your published model, a table of what each field means, and a snippet that sizes a prompt from `context_window` and `max_output_tokens`), **Text** (streaming chat, chat with an answer limit, chat with a tool, Responses), **Images**, **Audio** (text to speech, speech to text, translation), **Embeddings**, **Voice (streaming)** and **System One**. Examples use the names of models you have actually published (a placeholder when a kind has none), every tab shows how many are published, and a tab can be linked (`/admin/help?tab=audio`). Parameters are the ones the runtimes require (for example `voice` for speech, `file` for uploads, `b64_json` for images).

- **Raise or lower a model's context and parallelism from Installed, on a running model.** The *Edit limits* dialog is now **Capacity**: dropdowns (not typed numbers) for the context window, parallel requests, and per engine the vLLM GPU memory fraction or the AirLLM answer length, with the memory/shared-pool explanation (llama.cpp splits one context pool among its slots, shown as "≈ N per slot"). **Apply and restart** restarts a running model in the background (it leaves routing first, requests in flight get up to 90 seconds, routing returns only once the Agent has seen it healthy). **If the new limits do not start** (for example out of memory) the Agent puts the previous limits back and starts the model again, and the result says so. A stopped model can be started with the new limits or just saved. The same change can be applied to the same model on other servers (a stopped one is updated, not started). *Also tell clients the new window* moves the context read on `/v1/models/details`, by default only when it already followed the runtime. Embedding models get their llama.cpp batch recomputed from the new context. Media runtimes (Whisper, Kokoro, Laya, Diffusers) have a fixed profile and no button. `PUT /api/admin/model-management/deployments/{id}/configuration` gains `applyNow`, `keepStopped`, `syncPublishedContext`; a missing output cap or GPU fraction keeps the runtime's value. **Upgrade the Node Agent with the gateway** (`start-jobs`/`restart-jobs` accept and echo a `profile`); an older Agent is reported as too old and routing is restored. Not yet validated on the real Spark GPU. See `docs/model-capacity.md`.
- A start that the Agent refuses no longer leaves routing waiting for a job that does not exist.

- **Publishing no longer loses models after restarts.** All registered names stay visible, including stopped/unrouted ones, with server/process and API-routing states kept separate. **Publish / rename model** selects an existing model and prefills its current public name; the provider is read-only. Rename preserves model/deployment identity, capabilities and model-specific quota IDs/counters without reinstalling; clients must use the new name. Every workspace/selector remains restricted to its model kind. Installed cards link directly to Publishing; a running but disabled model offers health/activate.
- **Activation survives a closed browser or gateway restart.** PostgreSQL routing intent and the exact requested Agent job ID replace browser-owned activation. Per-installation health reconciliation suspends unready routes and restores wanted ones; an explicit Stop/disable stays off. Replayed install jobs preserve renamed identity and routing choices. Migration: `AddRoutingIntent`. **Upgrade the Agent together with the gateway** for correlated `/start-jobs` and persistent `/restart-jobs`. Agent-owned restart keeps desired-running state across stop/start. The gateway refuses a restart if local requests do not drain in 90 seconds; whole-engine restart queue persistence and distributed drain remain open.
- **Engine usage stays accurate after a pull.** Running managed containers on the previous image are still counted, deduplicated with current-image containers; uninstall uses the same protection. A failed Docker inventory is no longer reported as zero running.
- **Remove a published name that nothing serves**: the dashboard's *Needs attention* list offers **Unpublish** for a name with no deployment at all (after a confirmation). The new `DELETE /api/admin/models/{id}` (AdminWrite, audited as `model.unpublish`) refuses a name that still has an installation or deployment, with `409 model_has_deployments`: the database would otherwise cascade those deployments away. To remove a name that is installed but switched off, uninstall it under *Installed* first; then it can be unpublished.
- **The bottom-right activity pill closes**: when everything finished well it disappears by itself after a minute; the small **×** next to it closes it at once (for a failure too, which otherwise stays until read).
- **Fixed a false error after opening Models**: *"Model is running but routing activation needs attention: HTTP 409 … not running"*. The browser no longer activates jobs from the Agent's retained history. Durable gateway reconciliation owns activation and never interprets an old success as a new Start.
- **Publishing, clearer**: the *Models on <server>* window shows one row per model with *Live* / *Off*, *Capacity* and *Enable / Disable*; published names with nothing running here are folded under *Add a published model to this server*; the internal relay address is no longer shown. The page says that installing and starting a model already publishes it, and what the page is for.
- **Models and engines come back by themselves.** After a server reboot, a power cut or a crash the Node Agent now restarts the models that were running (`desiredRunning`): one at a time, never on a hot GPU, only once Docker and the GPU driver are up, with pauses of 1, 2, 5, 10 and 15 minutes and a stop after five failed starts or a crash loop; a missing engine image is installed first. This replaces "no automatic GPU restart": `--restart no` stays, the Agent decides. The model card shows *Restarting automatically* or *Automatic restart stopped*. Switch off with `NodeAgent:BootstrapModels=false`. **Needs the new Agent release.** See `docs/model-bootstrap.md`.
- **Engine updates in the activity panel**: installs and updates of engines show in the pop-up at the bottom right on every page, with a link back to the engines of that server.
- **Restart models after an engine update** (Update dialog, and per automatic-update policy, default on for scheduled updates): running models that use the engine are restarted one at a time, taken out of routing first, with requests in flight allowed to finish; one that does not come back stays out of routing and the rest keep running. New column `runtime_engine_policies.RestartModels` (migration `AddRuntimeEnginePolicyRestartModels`).
- Engine versions that were a long hash (for example vLLM) are shown shortened.
- **Engines per server** (Servers & hardware → *Engines*): for each server, which serving engines (llama.cpp, vLLM, SGLang, AirLLM, faster-whisper, Kokoro, Diffusers, Laya) are installed, their version, image id, size and what uses them; **install, update and uninstall**, **Check for updates** (asks the registry, no download), and an optional **automatic update at a chosen time and time zone** per engine. Long operations run as persistent jobs on the Agent; a running model is never restarted and keeps the version it started with. **Requires an Agent release that includes the engine endpoints.** New table `runtime_engine_policies` (migration `AddRuntimeEnginePolicies`). See `docs/runtime-engines.md`.
- **Playground for every kind of model**: tabs for Model chat, Images, Text to speech, Speech to text, Embeddings and System One classifier, each offering only its running models and showing the picture, an audio player, the transcript or the vector summary with status, latency and request id. Backed by `POST /api/admin/testing/{images|speech|transcriptions|embeddings}`, which use the same routing and capacity pipeline as the public endpoints. Streaming voice is not testable from the Playground yet.
- **`GET /v1/modalities`** (new, not OpenAI): every modality with the models running for it, in one call. See `docs/api-contract.md`.
- **`GET /v1/models` and `GET /v1/models/details` list only models that are running**: enabled, with an enabled deployment on a server that is not Unhealthy or Draining. Stopped or unrouted models no longer appear; calling one still returns `model_not_running`.
- **Admin model lists distinguish inventory and availability**: *Installed* shows running, starting, installing and failed-to-start models, with *Show stopped models* for the rest. *Publishing* always shows every registered name; only public discovery and Playground filter by routing availability.
- **Admin sign-in survives updates.** The Data Protection keys that sign the Admin cookie are stored encrypted in PostgreSQL (`data_protection_keys`, migration `AddDataProtectionKeys`) instead of the container, so an update or restart no longer signs everyone out and replicas share the keys. The key XML is encrypted with a secret derived from `Authentication__ApiKeyPepper`; keep that value unchanged. **One re-login is needed after the update that introduces this.**
- **Playground lists only active models**: enabled, with at least one switched-on deployment on a server that is enabled and neither unhealthy nor draining. A selected model that stops being routable is deselected.
- **One workspace per kind of model** under *Models & inference*: Text (chat), Images, Text to speech, Speech to text, Voice (streaming), Embeddings, plus System One. They share the same pages and components (Discover & install, Installed, Jobs, Publishing); the kind is chosen in the navigation (`/admin/models?kind=...`) instead of a button row inside one crowded page. Install jobs, installed cards, publishing and the catalog are filtered by kind; each workspace shows its own OpenAI-style endpoint and example call.
- **System One is a workspace too** (`/admin/models?kind=SystemOne`, with a *Setup* tab for the default classifier and external services); `/admin/system-one` redirects there. Laya no longer appears among the text models, and no model appears in more than one workspace (Playwright checks every kind against every installed model).
- **Embeddings** (new): `POST /v1/embeddings` (OpenAI-compatible, validated input, up to 4 MiB), a new model kind, four curated GGUF models served by llama.cpp with `--embedding` (Qwen3 Embedding 0.6B/4B, BGE-M3, Nomic Embed Text v1.5) and *Install custom GGUF embedding model*. Their card shows the endpoint, an example call and the context window only.
- **Voice (streaming)** (prepared): `GET /v1/realtime?model=` WebSocket relay with authentication, rate limits, capacity and routing to models of kind `realtime`; works for runtimes the gateway reaches directly and answers `501` for models behind a server Agent. No runtime is bundled.
- `GET /v1/models/details` now also reports `type` and accepts `?type=`; embedding and realtime models describe their modalities and endpoints.
- **Jobs** is a compact paginated table (type, model, status, progress, started, actions) that merges downloads, model starts and administrative operations; the default view shows what is running or waiting for you, failures open their diagnosis, and it becomes cards on a phone.
- Install jobs now carry the kind of model they install (`surface`), so a download appears under the right workspace.
- Tests: paging and filtering, embedding input validation, catalog and launch arguments, WebSocket relay on real loopback sockets, workspaces and install flows in Playwright.

## Unreleased — Paste a Hugging Face link, published model properties and `/v1/models/details`

- **Custom install is mostly automatic.** Paste a Hugging Face link (page URL, `hf.co`, `hf://` or `org/model[:quant]`); the form fills in the engine, GGUF quantization (Q4_K_M preselected), context and public name from the repository's public metadata. GPU split, launch arguments, port and sequences moved under *Advanced runtime settings*.
- **Tool calling, image input and reasoning are detected** from the repository (chat template, pipeline tag, vision config, `mmproj` file) instead of showing "Unknown/Not verified" for every custom model. Curated models keep their catalog declarations.
- **Per-model published properties.** Streaming, tools, vision, reasoning, context window and maximum output are stored on each model (new columns, migration `AddModelCapabilities`), pre-filled and editable at install and afterwards from the installed card (`PUT /api/admin/models/{id}/properties`). Custom models used to be registered with streaming and tools switched off; now the detected values are used.
- **New `GET /v1/models/details`** lists every model with context window, maximum output, input/output modalities, endpoints and capabilities, with `ETag` caching. `/v1/models` is unchanged.
- New admin endpoints: `GET /api/admin/model-management/suggested-properties`; `capabilities` and `hugging-face/inspect` accept a pasted link.
- Tests: link parsing, feature detection (Muse Glimmer metadata), property resolver, details payload, install flow and property editing in Playwright.

## Unreleased — Background operations and visible Agent errors

- **Why uninstall "did nothing":** the gateway answered an Agent failure with `502`, and Cloudflare replaces an origin `502`/`504` with its own HTML page, so Admin only ever said "HTTP 502: the server or reverse proxy returned an HTML error page". The real reason was never shown. Admin and self-service routes now report such failures as `424 Failed Dependency` (original status in `X-LlmProxy-Original-Status`); public `/v1` statuses are unchanged.
- **Background operations.** Stop, force stop, uninstall, capability verification and host preparation now return `202` at once (`POST .../deployments/{id}/{stop|force-stop|remove|verify}-jobs`, `POST .../nodes/{id}/prepare-jobs`) and run on the gateway; the outcome, including the Agent's own message, is read from `GET /api/admin/operations`. The model card shows what is happening and disables its buttons, the *Jobs* tab lists recent operations, and the Background activity dock follows them from every page. The synchronous endpoints still exist.
- **Uninstall:** if the Agent answers `404` (it no longer knows the installation), the stale gateway deployment is now removed instead of failing forever. Every failure is written to the audit log (`model.remove.failed`, with the Agent's message), so it can be read from the database even without the UI.
- Capability verification (up to four probes of two minutes) no longer risks a Cloudflare `524`.
- Tests: `ManagedModelOperations`, `AdminOperationService`, status remap, Vitest dock mapping, Playwright `background-operations.spec.ts`.

## Unreleased — Security follow-up and phone fleet cards

- **Gateway:** inference POST routes refuse a JSON body above `Gateway:MaxRequestBodyBytes` (default 16 MiB, range 64 KiB to 256 MiB) with `413 request_too_large`, after authentication and before any stage reads the body. Multimodal uploads keep their own limits.
- **Agent:** a corrupt `install-jobs.json`, `start-jobs.json` or `models.json` is moved aside (`.corrupt-<time>`, latest five kept) instead of stopping the Agent; output captured from child processes is capped at 4 Mi characters per stream.
- **Admin:** the Hugging Face `config.json` read is bounded even without `Content-Length`.
- **Tests:** a route-level authorization contract test enumerates the real route table (admin policies, `AdminWrite` for changes, `SelfService` for `/api/me`, reviewed allow-list for the rest); verified by mutation that removing one policy fails it.
- **Admin UI:** every Copy button now works over plain HTTP (selection-copy fallback) and says "Copied" or that the browser blocked it; on a phone the fleet table shows one card per server with labelled rows.
- Documented the remaining exposure: runtime secrets in `ExtraArguments` are visible in `docker inspect` and the host process list (`docs/security.md`).

## Unreleased — Background activity dock and readable upgrade notices

- **Background activity.** A dock at the bottom-right of every Admin page follows long operations while you work elsewhere: Agent updates (including draining/verifying/needs-attention and the real download percentage), model downloads, model starts and gateway updates. Open it to see each operation, jump to the page that handles it (`Open`) and `Dismiss`/`Clear finished` once done. It derives everything from the endpoints the pages already use, never invents a percentage, keeps the last known state when an Agent is unreachable, and survives a page reload (session storage).
- **Fleet table.** The long Agent-upgrade notice, update status and download bar moved out of the narrow *Status* cell into a full-width row under the server, so on a phone it no longer becomes a tall column of single words. The first status line (Agent connected · installed vX · tunnel) is unchanged.
- Accessibility: the loading spinner of *My request audit* now has a role for its label.
- Tests: Vitest `BackgroundOperations` (derivation, merge, dock), Playwright `activity-center.spec.ts`; visual baselines regenerated (the dock appears while mock jobs run); the System One visual wait no longer matches a hidden `<option>`.

## Unreleased — Gateway hardening, model profiles and capability verification

**Gateway (breaking error codes, see `docs/api-contract.md`)**
- A model that does not exist or is disabled now answers `404 model_not_found`; a registered model with no routable deployment answers `503 model_not_running` (with `Retry-After`); `503 no_healthy_deployment` is kept for deployments that exist but are not operational. Public messages name only the logical model, never a server, address or provider id.
- **Security fix:** `POST /v1/chat/completions/` (trailing slash) reached the endpoint but skipped the output-token budget and the encrypted content log. The path is now canonicalised once at the start of the pipeline, and `POST /v1/systemone/{model}` is content-logged.
- Output-token budget: `n` greater than 1 is rejected (`unsupported_n`) because the reservation covers a single completion.
- Model names longer than 160 characters are rejected (`model_name_too_long`) and truncated in the sinks, so one client value can no longer drop a whole metrics batch.
- New `Gateway:UpstreamResponseHeaderTimeoutSeconds` (900) and `Gateway:UpstreamIdleTimeoutSeconds` (300): a node that goes silent no longer holds a capacity slot forever; failover happens only before the first byte (`504 upstream_timeout`).
- Hop-by-hop headers and the upstream `Server` banner are no longer forwarded; a stale header cannot corrupt a 502 body; CORS exposes the real `X-LlmProxy-*` ids.
- The local capacity slot is released even if the Redis renewal loop dies; unexpected renewal errors fail closed.

**Hugging Face**
- A 401 on a repository listing means *not found or private*, never *gated* (Hugging Face answers 401 for both; a gated repository is listed normally). The Inspector, the Agent message and the Admin guide no longer send operators to a token form for a mistyped id.

**Model profiles and verification (`docs/model-profiles.md`)**
- The Agent applies curated, sourced launch flags per model family (Muse Glimmer on vLLM/SGLang/llama.cpp, Qwen3 on vLLM): tool-call and reasoning parsers, recommended sampling. Operator arguments always win; `NodeAgent__ApplyModelFamilyProfiles=false` turns it off. Admin shows what was applied, what you overrode, the requirement and the source.
- *Verify capabilities* on a running model sends four tiny requests (chat, reasoning split, streaming, tool call) to the runtime and reports ok / warning / failed / inconclusive per check.
- Startup diagnosis recognises an image that does not know a parser, and tells how to refresh a mutable llama.cpp tag.

**Agent, relay and enrolment**
- Relay paths with percent-encoded dots or slashes (`%2e%2e`) are refused on the gateway and on the Agent.
- `/recover` closes the tunnel that was open with the previous secret; enrolment and recovery are rate-limited per address (30/min); a "direct" Agent address may not be loopback, link-local (cloud metadata), multicast or unspecified.
- Startup refuses a multi-tenant Entra authority and warns about name/e-mail entries in `EntraId:SuperAdmins`.

**Supply chain**
- `package-lock.json` for the Admin app and the frontend tests; CI and the image build use `npm ci`.
- Release archives are built with root ownership and extracted with `--no-same-owner`.
- The deploy workflow validates its `image_tag` input and no longer interpolates it into a root shell.

**Admin**
- Form drafts no longer reset every 10 s, and the browser-origins dialog is filled when it is created instead of one render later (a fast first edit could be overwritten); Routing and Governance respect read-only access; confirmations and visible errors for revoke/rotate/drain/disable/delete; request audit shows the list first; six unused components removed.

## Unreleased — Uninstalled models stay uninstalled, independent sidebar scroll and update notification

- **Fix: uninstalled models came back after a refresh.** The Agent keeps completed install jobs as history, and `POST .../install-jobs/{jobId}/finalize` rebuilt the deployment from such a job without checking that the installation still existed on the Agent. The Models page re-finalized every completed job missing from the overview (every 2.5 s, and again after each page load), so custom models in particular reappeared. `finalize` now answers 409 `installation_removed` unless the installation is still in the Agent inventory; the Models page stops retrying silently.
- **Fix: long navigation could not be scrolled** until the page content had been scrolled to the end. The sidebar is now sticky at window height and scrolls on its own.
- **Update notification.** Admins now see a banner on every page when a newer stable release exists (`Update now`, `Details`, dismiss until the next version), plus a badge on *Release notes*. `Update now` uses the existing Update Agent path (every intermediate release applied in order). The banner shows progress while an update runs, asks for a reload when the gateway comes back on a new version, and explains when the host Update Agent is unreachable (the Release notes page now lists the one-time fix). Read-only administrators see the notice without the button.
- Tests: backend `IsInstallationOnAgent`, Vitest `UpdateBanner`, Playwright `shell-layout.spec.ts`.

## Unreleased — Browser access (CORS) per API key and site-wide

- Web apps can now call `/v1` directly from a browser. Administrators set **site-wide allowed origins** (Credentials -> Browser access (CORS), `GET/PUT /api/admin/cors-settings`, optional preflight cache time) and each API key can list **its own origins** (Credentials -> Origins, at creation or later; users manage their personal keys in My dashboard). `*` allows any origin.
- Preflights are answered from the site-wide list plus the origins of any enabled key; actual responses (including SSE streams and a readable 401) carry `Access-Control-Allow-Origin` for allowed origins. A key that lists origins is rejected with `403 origin_not_allowed` from any other browser origin; requests without an `Origin` header (servers, curl) are unaffected.
- Origins are validated and normalized (`scheme://host[:port]`, max 50), stored in PostgreSQL (`cors_settings`, `api_credentials.AllowedOrigins`), propagated to replicas through the existing credential runtime-state path (site-wide settings refresh every 20 s) and audited without secrets. Help page documents a browser `fetch` example and the security caveat that CORS does not hide a key.
- Tests: origin policy, middleware and interceptor-propagation unit tests, Playwright functional spec, and `tests/backend/integration/cors_smoke.sh` (real gateway, now a CI step).

## Unreleased — Hugging Face repository inspector for custom installs

- Typing `org/model` in *Install custom Hugging Face model* now reads the repository from the public Hugging Face API and shows parameters, precision, weights size, context window, architecture, license and whether it is gated. It suggests an engine (safetensors -> vLLM, GGUF -> llama.cpp) and the context to use, applied with one click.
- GGUF repositories list every quantization with size and split-part count. Repositories without GGUF files list the quantized builds other publishers derived from them (`base_model:quantized:` filter: GGUF, AWQ, GPTQ, FP8, ...), most downloaded first; choosing one switches repository and engine. Formats no available engine can load (MLX, EXL2) are shown but not selectable.
- New `GET /api/admin/model-management/hugging-face/inspect?repository=org/model` (AdminRead, cached 10 minutes, validated repository id, fixed Hub host, bounded `config.json` read). Hub failures degrade to a message; manual entry keeps working.
- Playwright: `LLMPROXY_E2E_PORT` selects another dev-server port when 4173 is occupied by an unrelated project, and the server readiness check now requires `/admin/`.

## Unreleased — Guided Hugging Face access for gated models

- When an install or start fails because a Hugging Face repository is gated/private (HTTP 401/403, rejected token), the Admin shows a guided form on the failed card: open the repository to accept its license, create a read token, paste it, **Save token and retry**. No SSH or environment editing on the inference host.
- New per-server endpoints `GET|PUT|DELETE /api/admin/model-management/nodes/{id}/huggingface-access` (writes need `AdminWrite`) relay to the Node Agent (`/v1/settings/huggingface`, also allowed through the outbound relay). The Agent verifies the token with Hugging Face, stores it owner-only on the inference host and never returns it; `GET` reports only configured/source/account/verified. The gateway does not persist the token; audit records only the account name.
- The token is used for llama.cpp GGUF downloads and for the vLLM/SGLang/AirLLM/media model prefetch container (passed through the process environment, never on a command line). Runtime containers do not receive it. `NodeAgent__HuggingFaceToken` / `HF_TOKEN` remain as an environment fallback that an Admin-supplied token overrides.
- Error messages now point to the Admin flow instead of the environment variable. Tests: 386 backend unit tests, Vitest, Playwright functional + visual baseline for the guide.

## Unreleased — llama.cpp GGUF pinning, startup diagnosis and consolidated Admin workspaces

- **Root cause of `exactly one out metadata, path_model, and file must be defined`.** The Agent started `llama-server --hf-repo repo[:quant]` and let llama.cpp resolve the file at first start. When the Hugging Face listing fails (gated/private 401/403, 404, 429, network) with no cache, or the repository has no matching GGUF, llama.cpp returns an *empty* download plan instead of an error and tries to load the model `''`. The Agent cache was also mounted where recent llama.cpp builds no longer persist downloads.
- **Fix.** The Node Agent now selects one GGUF (plus optional `mmproj`, split parts supported), downloads it at install time into a Hugging Face hub-layout cache with resume and SHA-256 verification, and starts `llama-server --model <local file>`. Gated or rate-limited repositories fail during install with the exact cause. Set `NodeAgent__HuggingFaceToken` (or `HF_TOKEN`) for gated repositories; `NodeAgent__HuggingFaceEndpoint` / `HF_ENDPOINT` select a mirror. The token is sent only to that host. Models installed before this change are prepared on their next Start.
- The gateway pre-checks the repository on install (`ExplainUnresolvableGguf`) and the quantization selector now reports split files, sub-directories and sizes.
- Startup diagnostics recognise the llama.cpp failure patterns and add a "What to do" hint. The Admin shows the root cause, the next step, the on-host log path and the last log lines on the model card instead of one long error string.
- Agent hardening: per-installation locks (no global lock during multi-GB downloads), verified `DELETE`, cancellation kills child `docker`/`nvidia-smi` processes, registry file is owner-only, reserved `ExtraArguments` cannot override the pinned model.
- Release scripts validate `VERSION` as SemVer before it becomes a root-owned path (`install.sh`, `llmproxyctl rollback`); the Update Agent kills a timed-out bootstrap before accepting the next job.
- **Admin UX.** Model lifecycle (installed, discover, activity, publishing) lives in one *Models* workspace; *Servers & hardware* keeps only fleet, hardware and capacity. Old `?section=inventory&tab=deploy` bookmarks redirect. Dashboard has an attention center, installed models are cards with state, endpoint, facts and actions, and `theme.css` provides one design layer (tokens, panels, tables, status chips, light/dark, phone layout).
- **Tests.** Playwright now has a `visual` project: 21 screens rendered against a deterministic API mock with a frozen clock, checked for page errors, failed API calls, horizontal overflow, serious/critical axe violations and pixel regressions (31 baselines under `tests/frontend/e2e/__screenshots__`, rendered only in the pinned Playwright container: `npm run test:visual:docker`, `npm run test:visual:update`). CI runs it as the `visual` job. `tests/backend/integration/admin_ui_live_smoke.sh` (`npm run test:live`) exercises the Admin against a real LlmProxy + PostgreSQL stack in the CI integration job.
## Unreleased — Reliable browser test runner for release CI

- Playwright still runs Chromium-engine E2E tests, but CI uses the preinstalled Google Chrome on ubuntu-latest instead of potentially hanging on a second browser download. Local Playwright retains its normal browser behavior.

## Unreleased — Select real Hugging Face GGUF quantizations and support llama.cpp defaults

- Expose a metadata-only public Hub GGUF filename/quantization selector through a strict validated repository-id endpoint. Parse bounded sibling file metadata, excluding mmproj and incomplete multipart checkpoint filenames; the frontend presents actual supported selections.
- Do not reject a bare GGUF repository for llama.cpp. Its documented --hf-repo default tries Q4_K_M, otherwise falls back to the first matching file. Invalid :quant use with vLLM/SGLang remains a clear HTTP 400.
- Quantization discovery is a *file presence* check, not a guarantee of compatible llama.cpp architecture, multimodal wiring, RAM fit or launch success on DGX Spark.

## Unreleased — Custom GGUF model discovery and validation

- Explicit Hugging Face searches include all task tags, including image-text-to-text GGUF; exact public owner/model IDs get direct metadata lookup, bypassing ranking limits.
- GGUF-tagged results suggest llama.cpp in the review dialog. Custom llama.cpp requires an explicit :quant suffix, with UI guidance and HTTP 400 rather than misleading model-not-found 404.
- No automatic start or inference capability claims for third-party checkpoints; real hardware validation still required.

## Unreleased — Configure memory reservation for existing vLLM installations (2026-10-25)

- Admin *Edit limits* can now set vLLM's `--gpu-memory-utilization` as a typed fractional option (0.10–0.95), defaulting to a suggested conservative **0.70** when first editing on a unified-memory host; changing it does not delete model weights or reinstall the model.
- Existing free-form `--gpu-memory-utilization` flags are superseded when a typed value is configured, avoiding duplicate/conflicting CLI flags. Runtime must be stopped before changing limits.
- Lowering this fraction can fix vLLM startup requests that reserve too much of the Spark's GPU-visible unified memory, but is not guaranteed when host memory is occupied; check actual free memory and competing GPU processes. Thermal incident still requires separate hardware validation.
- A context reduction (e.g. 131072 → 16384) and fewer sequences (4 → 1) lower KV-cache pressure; do not attempt new GPU loading until thermal/power root cause has been assessed.

## Unreleased — Explain vLLM worker root exceptions after failed startup (2026-10-25)

- Docker GPU model startup failure reads a bounded 600-line Docker log before container cleanup, surfaces the original CUDA/ValueError/OutOfMemoryError/ImportError before the generic EngineCore initialization traceback, and retains an abbreviated last-lines excerpt.
- Save the latest bounded, token-redacted postmortem on the inference host under `/var/lib/llmproxy-node-agent/startup-logs/<installationId>.log` (actual directory obeys `NodeAgent:DataDirectory`); owner-only directory/file permissions on Linux, overwrite on each failed attempt.
- A generic vLLM `Engine core initialization failed` does **not** establish the root cause. Previous Spark incident showed insufficient available CUDA/unified memory, but current failure must be diagnosed from its own earlier log lines.
- Never retry a large GPU model automatically after the Spark's thermal/power shutdown. Verify hardware thermals and competing memory consumers first.

## Unreleased — Detect offline Agent stalled during upgrade (2026-10-25)

- Avoid indefinite `updating` after an Agent goes offline. With a stale heartbeat and elapsed timeout, switch to `needs_attention` while preserving distributed routing drain.
- Show safe systemd updater/Agent diagnostics in Fleet. Resume automatically only after verified Agent connectivity and runtime health; manual exit disables all routing instead of implicitly restarting models.

## Unreleased — Async managed model startup and failed-container diagnostics (2026-10-23)

- Execute potentially long GPU `Start` as a durable Agent-owned job instead of coupling it to the Admin HTTP request/WebSocket lifetime. Show progress and failure status in the installed model table and provide explicit cancellation.
- Capture a bounded/redacted Docker log tail before failed containers are removed, retaining cache and actionable startup errors.
- Only enable routing after a distinct `/health`-verified activation step. Preserve strict AdminWrite authorization for remote start/cancel.

## Unreleased — Health checks honor enabled classifier deployment endpoints (2026-10-23)

- Fix physical-node health selection with enabled unmanaged/System One workloads using an explicit runtime root. Do not probe stale `node.BaseAddress` pointing at stopped Qwen3 when a classifier deployment is enabled on another port.
- Preserve disabled-deployment and no-serving-address safety; no Agent pairing, inference runtime, or credential changes.

## Unreleased — Agent WebSocket keepalive compatibility (2026-10-23)

- Reduce Gateway and Node Agent WebSocket Ping/Pong interval from 20 to 5 seconds to tolerate aggressively short proxy idle timeouts observed after 101 upgrades. Preserve the 15-second dead-link detection deadline.
- Validate live relay stability after updating both Gateway and Node Agent; shorter heartbeat cannot solve a forced absolute WebSocket lifetime cap.

## Unreleased — Reduce noisy stopped-runtime probes and diagnose Spark WebSocket drops (2026-10-23)

- Do not poll old node-level `/runtime/18000/metrics` when no enabled legacy unmanaged inference deployment exists; managed deployment metrics retain their independent collector.
- Log Agent WebSocket acceptance, duplicate-session replacement, disconnect reason and uptime on the Gateway. Complete graceful peer Close handshakes.

## 2026-10-23 — Recovering Admin from Spark outbound Agent disconnects (source; CI pending)

Observed after Agent v0.2.53 upgrade: heartbeat shows Agent connected and tunnel ready, but the model overview falls back to cached inventory with `Agent connection lost`; routing remains disabled and the legacy physical node's `BaseAddress` points to stopped Qwen3 at `/runtime/18000`. These signals measure different things; a heartbeat is not proof that the management request relay succeeded.

- The Admin node connection test selects a current enabled deployment runtime, or the **management Agent /health** when none is enabled; it never probes an old stopped model as proof that the Agent is unavailable. Result explicitly declares `probeMode: agent|inference`; inference endpoints are not advertised when no inference is active.
- Read-only GET relay requests retry briefly across WebSocket/Redis owner handoffs, while POST/PUT/DELETE cannot be replayed automatically. Cross-replica owner lease refresh is shorter, and relay GETs fail with an actionable timeout rather than silently waiting 30 minutes. Truncated management JSON is reported as an Agent connection error rather than an unhandled 500.
- Admin does not automatically enable stopped models. This change does not imply the Spark hardware shutdown or original tunnel drop was resolved. NodeAgent and Gateway logs remain necessary for root-cause proof.

## Unreleased — GPU crash-loop and thermal start protections (2026-10-23)

- Stop endless GPU Docker runtime restart loops by requiring deliberate starts after failures and host reboot. Migrate existing managed GPU containers to a no-restart policy when their Node Agent connects.
- Tear down failed/timed-out GPU runtime startups and preserve the model-weight cache.
- Check available NVIDIA temperature sensors before new GPU starts with default 80 °C threshold; show availability and threshold in Admin's Memory & processes. Strict no-sensor blocking can be explicitly enabled.
- Software startup checks cannot prevent hardware overheating or replace NVIDIA firmware, cooling and power protections.

## Unreleased — Host GPU process diagnostics (2026-10-22)

- Include NVIDIA process PID, executable and driver-reported GPU memory in the memory diagnostics panel, including processes outside Docker (e.g. host llama-server). Provide GB10 table fallback for missing structured per-process memory.
- Do not double-count unified GPU/RAM figures or permit killing unidentified host processes from Admin.

## Unreleased — Verified managed stop and memory troubleshooting (2026-10-22)

- Verify Docker Stop before reporting a model stopped; add explicit audited force-stop only for LLMProxy-owned runtimes.
- Show read-only memory diagnosis, Docker cgroup estimates and recent vLLM memory shortfalls. External containers cannot be stopped from the panel; no automatic process termination.

## Unreleased — CI integration registry reliability (2026-10-20)

- Align the integration job's Node.js base-image prefetch with the same Docker Hub image used by the Dockerfile and the passing full-stack gate. Avoid public ECR data-quota failures before integration tests start, without skipping any integration tests.

## Unreleased — Docker checkpoint prefetch compatibility (2026-10-20)

- Use the `python3` executable for the Hugging Face prefetch subprocess: GPU serving images may lack the unversioned `python` alias, which previously caused Docker exit 127 during installation.

## Unreleased — Dependency security maintenance (2026-10-20)

- Enforce patched 10.0.13 transitive NuGet dependencies for System.Security.Cryptography.Pkcs and System.Security.Cryptography.Xml; retain vulnerability checks as build errors.

## Unreleased — Liquid AI LFM2.5-24B-A2B and context presets (2026-10-20)

- Add curated Liquid AI BF16 / FP8 / GGUF Q4_K_M model options with documented LFM Open License 1.0 and 131,072-token published context limit. Engine compatibility must still be validated on actual hosts.
- Display native checkpoint capabilities separately from unverified runtime support (tool-call and reasoning parsers).
- Add install/edit context presets and an explicit "Use maximum" option, bounded by the curated native context; retain safe 8K install defaults and stopped-only edits without weight re-download.
- Context growth can exhaust KV-cache memory or reduce concurrency. The unsupported YaRN override is not silently enabled.

## Unreleased — System One default and managed one-click publication (2026-10-13)

- Administrators can choose a persistent default classifier model for `/v1/systemone`, while explicit aliases override the default and fallback remains deterministic.
- Curated model installs can automatically start, verify and publish their runtime after download, or stop after download when unchecked. Custom repositories require explicit review/start; disconnected browser does not prevent Agent job progress.
- Installed models include ready-to-copy public cURL examples with logical model aliases. New UI is integrated with latest model capability columns; real Spark end-to-end proof is still pending.

## Unreleased — OpenAI-compatible multimodal gateway surfaces (2026-10-11)

- Add strictly isolated logical model surfaces for image generation, text-to-speech and speech-to-text. No audio or image traffic is routed to Chat-only or System One deployments.
- Forward `POST /v1/images/generations`, `/v1/audio/speech`, `/v1/audio/transcriptions` and `/v1/audio/translations` to an **already running** explicitly connected compatible runtime, preserving JSON, audio/binary content types and multipart upload bytes while rewriting public model names to provider model identities.
- Reuse existing API-key authentication, request rate limiting, physical/deployment capacity admission, outbound Agent relay and request metrics. Explicit JSON/audio input size caps and no automatic retries for non-idempotent generation.
- Admin can publish separate image, speech and transcription aliases and configure deployment-specific runtime roots; prohibit blind deploy-to-all for non-Chat workloads.
- Record redacted metadata-only audit for multimodal operations, avoiding accidental logging of uploaded microphone audio or large generated images as UTF-8 text.
- **This is a gateway connector**: installation of Image Diffusers, Whisper, Kokoro, Laya or other local engines is not yet included. See `docs/multimodal-api-roadmap.md` for architecture, SDK examples, limitations and the next Node Agent installer phase.

## Unreleased — Responsive Admin foundation, Light/Dark theme and EN/IT i18n (2026-10-11)

- Replace hard-coded dark-only palette with semantic tokens and **System / Light / Dark** theme, persisted in local browser preferences and shared with the personal user portal.
- Replace the fixed minimum 1100px desktop layout with a mobile navigation drawer, keyboard-close/backdrop behavior, flexible desktop/mobile grids, viewport-safe modals and contained table scrolling. Improve accessible modal focus/escape and tab keyboard controls.
- Add typed internationalization with persistent **English / Italian** selector and `html lang` synchronization. Main Admin navigation, dashboard paths/KPIs and System One guided setup are translated; other legacy operational pages need remaining string migration (tracked openly in UX audit).
- Remove obsolete **UI route aliases** for nodes/hardware/deployments/model-management. Keep canonical admin routes, selected hardware and tab deep links; preserve all existing API endpoints.
- Second UX audit, scope/known gaps and acceptance matrix: `docs/admin-ux-ui-foundation.md`.
- Playwright regression tests for mobile drawer/overflow, deep links/refresh and persisted language/theme preferences.

## Unreleased — Task-first Admin navigation and explicit System One setup (2026-10-11)

- Reorganize Admin navigation by operator task: Models & inference, Infrastructure, Access & policy, Monitor & audit and Platform. Add task-driven Dashboard links with real fleet/model/deployment counts, page descriptions and breadcrumb navigation; keep previous admin URLs and deep-link history.
- Expose **Install & manage models** directly at `/admin/catalog` with hardware selection and Deploy models opened by default. Existing Infrastructure → Inventory links still work; separate model discovery/installation from physical Agent and server management.
- Add first-class **System One classifiers** at `/admin/system-one`: transparent guided setup for an **existing running classifier service**, creating/reusing a typed System One logical model and mapping it to a concrete enabled physical node with an explicit HTTP(S) runtime root. Show registered classifier deployments and direct links to real classifier diagnostics; clarify that the Agent does **not** yet install System One inference engines.
- Disable unsafe System One "Deploy to all active" and require a classifier-specific runtime root for any manually created classifier deployment.
- Move long contextual help to the bottom of the actual workspace, replacing buried controls with immediately actionable information. Add detailed operator journey and IA design audit in `docs/admin-ux-navigation.md`.
- Playwright regression coverage for Dashboard direct paths, F5/deep links, guided classifier publish/connect and safe routing placement.

## Unreleased — Editable runtime limits and public Hugging Face model discovery (2026-10-11)

- AirLLM allows explicitly configured `maxOutputTokens` (1–4096; default 256) and `maxModelLen` up to the documented Qwen3 native context of 32,768, subject to hardware and performance acceptance. Generation now rejects prompt + output requests that exceed its configured context instead of silently truncating the prompt. Larger limits increase latency and memory demand.
- Installation wizard visibly shows defaults and permits changing context, sequence queue size and AirLLM output cap **before** downloading. Installed models expose a stopped-only **Edit limits** operation that keeps cached weights and model identity; next Start applies settings. vLLM/SGLang/llama.cpp output remains caller-controlled `max_tokens` within their context and is not presented as a fixed installed cap.
- Add explicit **Uninstall** confirmation; removes the deployment and runtime container, while safely retaining shared Hugging Face cache to avoid deleting weights used by other models.
- Search the public Hugging Face Hub by trending, recently updated and downloads using a bounded, cached read-only service. Discovered models are presented as **unverified candidates**, requiring manual custom installation review/confirmation. Display source license when available, repository SHA, popularity, last modification and a link to the official model card.
- New installations record the *downloaded/cached revision SHA* (when the Agent prefetches weights), and Admin can compare it with the latest Hugging Face revision without upgrading automatically. Legacy/unknown revisions remain untracked, never reported as outdated by guesswork.
- AirLLM serving image now uses adapter image revision 0.2, rebuilding the adapter on the next Start when necessary while preserving downloaded model files.

## Unreleased — Model capability discovery based on model and runtime (2026-10-11)

- New automatically populated **Capabilities** views in Deploy models: open the catalog, inspect an already installed model or expand the install dialog to compare checkpoint declarations against actual serving adapter support (Chat, structured tool calling, SSE, vision, thinking).
- AirLLM/Qwen3-8B reports base-model tools and thinking **separately** from the intentionally restricted AirLLM API (non-streaming Chat only, no structured tools/vision, partial unstructured `<think>` text). Copies safe checkbox suggestions and real AirLLM limits of 8,192 serving-context tokens by default and 256 maximum output tokens; never advertises the model's optional 131K YaRN context as an enabled runtime setting.
- New `GET /api/admin/model-management/capabilities` resolution for manual/custom model IDs with allowlisted supported runtimes. Known Qwen3 checkpoints have curated documentation metadata; unknown models remain **unknown/unverified**, not guessed from the runtime alone. Playwright and backend tests protect client checkbox safety.

## Unreleased — Recover a running AirLLM runtime whose routing never activated (2026-10-11)

- Managed runtime dashboard distinguishes **Docker container Running** from **healthy + routable**. A long AirLLM layer warmup or interrupted Start request can leave its container running while LLMProxy deployment stays Disabled and the hardware node still reads No Runtime.
- Admin adds **Check health & activate** for running-but-disabled managed deployments. Gateway verifies the Agent's exact managed installation and probes its real runtime `/health` before enabling routing or updating the outbound node service root, without restarting Docker or redownloading model weights.
- Warmup/failure health responses leave routing disabled and return a clear diagnostic instead of implying inference is ready. Backend and browser regression tests cover the divergent states.

## Unreleased — Restore the chosen hardware after F5 (2026-10-11)

- Inventory & model lifecycle now encodes the physical node ID in a `node=` URL parameter alongside `section=inventory&tab=deploy`. Selecting another machine updates browser history; F5 and back/forward restore that exact node and its model page.
- Deep links targeting a deleted/unknown node no longer silently fall back to an unrelated server. In-flight inventory responses from previously selected nodes are discarded, preventing stale hardware compatibility and incorrect installation targeting.
- Playwright coverage exercises two independent hardware nodes, reload, forward/back navigation and invalid deep links.

## Unreleased — Explain offline model installs and restore Admin navigation (2026-10-11)

- Deploy models explains why `FITS` from cached hardware does not permit installation when the management Agent and outbound tunnel are offline, with a Retry connection action and a direct switch to Fleet & access recovery.
- Admin sidebar pages now have permanent `/admin/{page}` URLs; Infrastructure, model lifecycle, Models/Deployments, Governance and Users tab selections are encoded in URL search parameters and restored after F5, browser back and forward.

## Unreleased — Persistent per-server Agent identity and recovery (2026-10-11)

- Infrastructure → Fleet & access now separates **new hardware pairing** (one-use 30-minute invitation) from **existing-node Agent recovery** (persistent, independent per-node recovery key). Administrators can reveal/audit/rotate their own server's encrypted recovery code and copy an HTTPS-based checksum-verified repair/reinstall command at any time.
- Recovering an existing machine rotates its operational Agent bearer on the **original node ID**; node registration, deployments, routing and model cache are not re-created. A running Agent persists its refreshed secret in root-only state across reboots; bootstrap recovery credentials are cleared after success. Previously enrolled nodes can have a recovery key provisioned lazily.
- Re-installing a Linux Agent safely replaces its binary atomically and restarts systemd. A registered hardware row with no inference runtime is shown as **No runtime**, separately from Agent online/offline and tunnel connectivity; it remains ineligible for routing until a model starts.
- Recovery codes are **high-privilege bearer secrets**; endpoint access is AdminWrite, ciphertext is encrypted in PostgreSQL, digests are used for verification, reveal/rotation events are audited, and rotation invalidates previous reinstall commands. Actual Linux reboot/recovery acceptance remains pending.

## Unreleased — Admin model/runtime downloads and AirLLM experiment (2026-10-10)

- NVIDIA GB10/DGX Spark: Node Agent preserves unified-memory GPU devices when `nvidia-smi` reports `[N/A]` for VRAM, with `nvidia-smi -L` fallback for GPU counting; Admin shows indexed accelerators, unified-versus-dedicated memory, CPU utilization and sampled GPU utilization/temperature/power (when supported), refreshed every 15 seconds.
- Hardware fit for shared-memory accelerators now budgets CPU and GPU estimates against the **same available RAM pool**, leaving host headroom; unknown GPU memory is reported as unknown instead of zero VRAM.
- Experimental AirLLM can be installed via Admin on ARM64 hosts using a dedicated NVIDIA PyTorch iGPU base-image build profile, alongside x64. Curated Qwen3-4B/8B/32B layer-streaming profiles and guarded custom Hugging Face models are exposed; actual GB10 build/start/generation and model-specific compatibility are **not yet hardware-validated**. SSE, Responses and tools remain unsupported.

- Admin Infrastructure: selectable compatible inference runtime, advanced execution profile fields, guarded custom Hugging Face models including experimental AirLLM, and per-model NVIDIA GPU-index assignment.
- Paired Linux Node Agent: persistent asynchronous image/model download jobs, per-stage/per-file progress, status/cancellation and explicit interrupted state after restart; Agent relay management allowlist updated for remote job APIs. Agent self-update archive downloads additionally expose measured percentage when size is known, and installation/checksum/health phases.
- Experimental AirLLM 4.0.0: source-bundled Linux Agent Docker build and a bounded single-worker, non-streaming Chat adapter, initial Qwen3-4B catalog profile. Not production-validated; no SSE, Responses or tool calling.
- The Admin finalizes downloads into deployment records when it observes successful completion. Full autonomous reconciliation and GPU performance acceptance are not yet complete.

# Changelog

All notable product changes to **LlmProxy** are recorded here.

The project follows Semantic Versioning from the first formal preview release onward. Because the product is still pre-1.0, incompatible changes may occur between preview/minor releases and must be called out explicitly in release notes.

## [Unreleased]

### Added

- Public same-domain Linux Agent installer and version-pinned archive download links, usable with curl without login; Admin-only 30-minute pairing invitations remain mandatory to enroll a node.

- Redis-coordinated cross-replica Agent WSS relay with encrypted transient per-request streaming forwarding, short-lived owner leases and fail-closed missing-owner handling. Requires acceptance testing across independent gateways.

- Cancel ongoing Admin benchmark jobs without CLI access; cancelled and stale jobs cannot write or apply recommendations.

- Administrator-scheduled checksum-verified Node Agent upgrades delivered through paired Agent heartbeats, with independent systemd updater and automatic rollback when service verification fails.

- One-click Admin inference benchmarks run as persisted background jobs on the gateway with per-concurrency metrics and provisional SLO-based capacity evidence. Results display in the UI; no automatic limit changes.

- Self-service Linux Node Agent pairing in Infrastructure: short-lived one-use invitations, checksum-verified installer, automatic discovery/heartbeats, plus outbound WSS management and SSE inference transport for machines outside the gateway network. Requires one gateway replica for this initial relay and real host acceptance before HA/production use.

- Benchmark SSE integrity checks: interrupted streams and explicit Responses errors now count as failures rather than successful requests, preventing inflated concurrency claims.

- Infrastructure model install dialog accepts logical alias and optional host port; each running installation provides a copyable direct benchmark command without changing production capacity limits.

- Observational per-managed-deployment runtime pressure metrics for vLLM, SGLang and llama.cpp; Infrastructure displays running/queued requests and available cache usage without modifying routing behavior.

- Multiple managed inference configurations of one model on a single physical node, with distinct container/deployment IDs and a PostgreSQL migration using filtered unique indexes. Shared physical-node capacity remains enforced.

- Managed inference deployments support vLLM execution profiles (`maxNumSeqs`, context, KV cache auto/FP8 and CPU offload), official Qwen3 AWQ 4-bit checkpoint entries and experimental llama.cpp (GGUF) / SGLang runtime profiles through the Node Agent. Admin installation records the selected profile and rejects conflicting reinstalls; existing vLLM defaults and gateway routing contract are preserved. Other runtimes require real-device acceptance before production routing.
- Benchmark harness can evaluate explicitly configured p95 TTFT, success-rate and throughput-per-slot proxy SLOs, returning sample-size-aware advisory capacity candidates and per-level reasons in JSON. Live physical/deployment concurrency limits remain operator-controlled; no 12-concurrent-user improvement is claimed without measured evidence.


- Streaming Chat Completions and Responses Request Audit now stores **one reconstructed JSON response** (including partial content, tool calls, usage when known, and terminal/error status) rather than raw per-token SSE events. The Admin and user audit modal offers a readable response and structured JSON inspector. Original client streaming remains unchanged; audit capture is bounded and reports truncation. **Breaking pre-production audit format change:** old raw-SSE audit data is not migrated or supported by a legacy viewer.

- Admin **Infrastructure** unifies physical Fleet & access, Capacity & telemetry, and Inventory & model lifecycle, with post-creation editing of the hardware-wide simultaneous-request ceiling.
- Legacy same-host node rows can be consolidated safely after a distributed drain; deployments preserve their runtime root, encrypted upstream credential and prior inherited concurrency ceiling while moving under one physical hardware limit.
- Model deployments support an encrypted upstream-bearer override so multiple authenticated runtimes/ports on one physical host can share hardware capacity without sharing provider credentials.
- Models & Deployments exposes an explicit per-deployment concurrency editor; an empty deployment limit inherits the physical hardware ceiling.
- Administrator automatic-update policies support Manual, ASAP (five-minute checks), Nightly, Weekly and Monthly cadence, always targeting the latest stable release.
- System One classifiers are first-class logical models/deployments with model → node and node → model visibility, deployment-specific runtime roots, routed diagnostics and `GET /v1/systemone/models`.

- Admin **Request Metrics** now starts with the newest 20 requests and provides server-side pagination plus model, node, credential and success/error filters.
- Disabled, idle inference nodes can be deleted safely from Admin; deletion removes ordinary deployments transactionally and is rejected while the node is enabled, still serving active requests, or still owns managed model installations.
- Newly created or rotated API-key secrets use scope-aware prefixes: `lp_org_` for organization credentials and `lp_usr_` for personal credentials. Existing keys keep working unchanged until rotation.
- The Model & Hardware page exposes the Node Agent installer directly for download.

- Admin **Release Notes & Updates** shows the installed version and subsequent immutable GitHub Releases, exposes the per-release operator command/update plan, and supports **Update now**, scheduled updates, cancellation of pending work and recent job status.
- A persistent, bearer-authenticated **LlmProxy Update Agent** runs on the Linux control-plane host outside the gateway container so update jobs survive container replacement/restart.
- Every immutable release publishes `llmproxy-update-plan.json`; the default plan uses the normal versioned installer, while releases that require special host changes can opt into a checksum-verified bundled `distribution/update.sh` procedure instead of accepting arbitrary UI shell commands.
- Administrator **Model & Hardware** inventories prepared Linux hosts, compares curated deployable-model requirements with currently free GPU VRAM/system RAM/disk, and controls install/start/stop/remove through an authenticated node agent.
- The self-contained **LlmProxy Node Agent** manages Docker/vLLM runtimes on prepared x86_64 or ARM64 Linux hardware and publishes CPU, RAM, disk and NVIDIA GPU inventory.
- Managed deployments carry their own runtime endpoint, catalog identity and agent installation identity, allowing several models on one physical server while keeping routing pools grouped strictly by requested logical model.
- Immutable GitHub Releases publish checksummed Node Agent archives for `linux-x64` and `linux-arm64`, including the systemd unit, environment template and installer.
- The Admin application ships an SVG favicon.
- Admin **Users & Access** introduces a first-class Entra end-user registry with selectable **Manual** census or **Automatic** first-login provisioning, keyed by stable tenant/object ID rather than email.
- Administrators can disable/re-enable end users. Disable blocks the personal portal and revokes all active personal API keys owned by that user's `tid + oid`; re-enable does not resurrect revoked keys.
- The normal-user `/admin/me` surface is now **My dashboard** and includes recent request metadata in addition to personal keys, own usage and request limits.
- Admin **Request Audit** persists exact Chat Completions, Responses and System One request/response bodies as application-encrypted PostgreSQL ciphertext and adds server-side filtering/pagination by user, credential, model, surface, status, request ID and time range, with optional live refresh and exact-body inspection.
- Full-body request-audit retention is independently administrator-configurable from 10 through 4015 days (11 x 365 days), defaults to 30 days and is enforced automatically every four hours; administrators can also run an audited cleanup immediately.
- **My dashboard** now includes **My request audit**, allowing an admitted Entra user to inspect exact retained request/response payloads only for calls attributable to that user's own personal API keys.
- Admin **Playground** tests enabled logical models through real routing/capacity admission and tests the configured System One classifier with an editable JSON payload while showing the raw upstream exchange.
- Admin **Help & Endpoints** provides copy-ready examples for Models, Chat Completions, Responses and System One plus an explanation of authentication, governance, routing, capacity, observability and retention.
- Every principal Admin, Governance, Release Notes and User Portal screen now has a collapsed contextual documentation accordion.
- Newly created or rotated client API keys retain an application-encrypted recovery copy so administrators/super admins can reveal and copy the secret later without changing HMAC-based request authentication.
- Optional public `POST /v1/systemone` gateway surface for Jev-compatible System One classifiers such as Laya, protected by the existing LlmProxy API-key middleware while keeping the classifier upstream private.
- Configurable System One upstream base address, bearer credential and timeout; client Authorization is never forwarded to the classifier.
- Every successful push to `main` now creates one immutable distribution release automatically, starting at `v0.0.1`.
- Automatic release numbering defaults to patch increments and supports intentional `release:minor` / `release:major` commit-message markers.
- The release publication workflow is reusable and is invoked directly after tag allocation, avoiding reliance on workflow recursion from a `GITHUB_TOKEN`-created tag.

### Changed

- Capacity administration now distinguishes admitted people, physical simultaneous inference requests and caller rate/token governance; the live physical-capacity view uses distributed coordination counts when available and shows the local gateway count only as diagnostics.
- Legacy System One bootstrap attaches to an already-registered same-host physical node when possible, keeping its distinct runtime port and bearer at deployment scope instead of manufacturing a separate physical capacity pool.
- Version jumps now preserve every intermediate stable release in order for Admin, automatic and future manual `llmproxyctl update` paths, preventing an intermediate custom migration from being skipped.
- System One now uses the common routing, distributed capacity, failover, request-rate governance, request metrics and encrypted upstream-credential path; legacy `SYSTEM_ONE_*` configuration is imported once for compatibility.
- Immutable release downloads retry transient network failures such as connection resets before failing checksum-verified bootstrap.

- Admin information architecture was compacted around task-focused tabs and action dialogs: Inference Nodes, Hardware, Model & Hardware, Playground, Usage & Governance, and Users & Access no longer keep every creation/configuration form expanded on the page.
- **Models** and **Deployments** are now one bidirectional workspace: operators can inspect model → nodes or node → models, publish logical aliases, deploy to another/all active nodes, and enable/disable routing participation without switching between overlapping pages.
- API Credentials now labels organization vs personal ownership explicitly, explains Usage Group as governance rather than ownership, and keeps administrator reveal/rotate/revoke controls in the same table.
- Logical-model documentation now explains the distinction between client-facing logical aliases and provider/runtime model identifiers.

- Hardware terminology and deployment tooling are hardware-agnostic; DGX remains a supported example rather than the only assumed inference platform.
- Usage & Governance and Release Notes are part of the main Admin navigation; write-only hardware/model lifecycle and user-access controls remain administrator-only.
- Managed stop/remove disables routing before changing the remote model runtime so traffic fails safe.
- Self-service authorization is now Entra authentication + the LlmProxy platform-user registry. The `LlmProxy.User` app role may remain assigned, but normal-user portal admission no longer depends on that role when the registry admits the user.
- GitHub Copilot documentation now distinguishes shared provider/API-key attribution from individual developer identity and explicitly avoids IP/User-Agent/undocumented-header inference.
- API credential rows expose whether a recovery secret is available; older non-recoverable keys can be rotated once, while a still-configured bootstrap key is backfilled automatically at startup.
- The product security contract now separates metadata-only metrics/audit/OTEL from the dedicated encrypted request-audit store; Admin has global visibility, normal users have stable `tid + oid` owner-scoped visibility for personal credentials only, and request headers plus bearer/API secrets remain excluded.
- Distributed Full Stack acceptance is now a required job inside the main CI workflow, so the single successful CI result is the complete release gate.
- Distribution SemVer is injected into the packaged .NET assembly and OCI metadata instead of requiring a bot commit that rewrites source version files.
- Exact version, `latest`, `main`, `sha-<7>` and major/minor GHCR aliases are published from the same validated multi-architecture build.

### Security

- End-user authorization and manual census use stable Entra `tid + oid`; email/UPN/display name remain mutable metadata only.
- Disabling a normal user revokes active personal credentials through the existing runtime cache/outbox propagation path. Shared service credentials are intentionally unaffected because they are not attributable to one person.
- API-key reveal still requires `LlmProxy.Admin`/`AdminWrite`. Global request-audit detail also requires AdminWrite; read-only operators cannot inspect payloads. Normal users can decrypt only request-audit rows attributable to their own personal credentials through `/api/me/content-logs*`.
- API-key reveal actions and retention changes/manual cleanup are audited without secret or payload content.
- Decrypted secret/request-audit responses use `Cache-Control: no-store`; headers, client API keys and upstream bearer credentials are not persisted in request-audit payloads.
- The deployment API-key pepper is now also required to decrypt administrator recovery copies and full-body logs and must be preserved as recovery material.

## [0.2.0-preview.8] - 2026-09-30

### Added

- Immutable GitHub Releases can distribute a checksummed Linux operator bundle containing the production Compose stack, observability configuration, operator scripts and the new `llmproxyctl` command.
- `llmproxyctl` provides status, health, logs, lifecycle, diagnostics, explicit versioned update and local rollback operations while preserving `/opt/llmproxy/.env` and Docker data volumes.
- An immutable release workflow validates the exact `main` SHA before publication; the later automatic release train removes the manual dispatch step.
- Tagged container publication targets both `linux/amd64` and `linux/arm64`, enabling the same product release on x86_64 Linux and DGX Spark / GB10-class ARM64 hosts.
- Tagged publication packages the Linux release bundle/bootstrap/checksums and creates the matching GitHub Release after container SBOM/provenance verification.
- Per-node write-only upstream bearer credentials support protected llama.cpp/vLLM runtimes across health, model discovery, runtime metrics, maintenance warm-up and inference.
- Same-host inference bootstrap validates `host.docker.internal` through Docker's bridge gateway and reports a concrete bind-address fix when the runtime is loopback-only.

### Changed

- The existing production Linux installer is reused as a versioned release primitive instead of requiring a long-lived repository checkout for normal installation and updates.
- Release installs pin the application image to the exact bundle version and keep installed operator bundles under `/opt/llmproxy/releases/<version>`.

### Security

- Linux release bundles are SHA-256 verified before privileged installation.
- Installer callers cannot override the exact release image tag, and the release-tag workflow refuses existing tags rather than moving/reusing them.
- GitHub repository/package download credentials remain outside the LlmProxy application environment.
- Upstream provider bearer plaintext is never returned by Admin APIs or stored in PostgreSQL/Redis; AES-GCM ciphertext uses a stable deployment master key that must be backed up separately.
- A bootstrap provider bearer may be supplied as a one-time installer environment variable and is removed from the long-lived container environment after encrypted bootstrap.

### Known scope

- The release installer deploys LlmProxy and its control-plane dependencies; it does not install llama.cpp/vLLM or model weights.

## [0.2.0-preview.7] - 2026-09-21

### Added

- Administrators can configure request-rate policies for an Entra user across all personal API keys, optionally scoped to one logical model.
- User-level rate policies are persisted in PostgreSQL, published through the transactional runtime-state outbox, synchronized through Redis and enforced from local runtime state without database reads on the inference path.
- `/api/me/rate-limits` and the personal portal expose effective user request-limit metadata in read-only form.
- Admin Usage & Governance exposes user quota creation, enable/disable and deletion for Entra users that already own personal API keys.

### Changed

- Request admission applies user and credential request-rate policies with **AND** semantics.
- Applicable counters are acquired atomically: if either the user policy or credential policy rejects the request, neither counter is incremented.

### Security

- User quota scope uses stable Entra tenant ID + object ID rather than username/email.
- User quotas do not change API-key storage: raw secrets remain one-time values and are never persisted.
- Currency/spend enforcement remains intentionally disabled until an explicit model pricing or chargeback policy exists.

### Known scope

- Aggregate request-count limits are implemented at user/model scope.
- Output-token budgets remain credential/model scoped.
- Monetary spend limits still require a product-defined pricing/accounting model and are not inferred from raw token counts.

## [0.2.0-preview.6] - 2026-09-21

### Added

- Microsoft Entra users with the `LlmProxy.User` application role can create and manage multiple personal inference API keys through `/api/me/api-credentials`.
- Personal API keys are bound to the creator's stable Entra tenant ID (`tid`) and object ID (`oid`), while existing administrator-created credentials remain supported as unowned service credentials.
- Self-service endpoints expose the current Entra identity, personal key metadata, one-time key creation/rotation, revocation and usage aggregated from the existing credential-level telemetry and historical rollups.
- Administrators can inspect credential ownership and a user-oriented credential inventory through `/api/admin/identity`.
- The React control plane exposes `/admin/me` so normal Entra users can create, rotate and revoke personal keys and inspect their own usage without calling administrative APIs.

### Changed

- The Entra role model now distinguishes normal product users (`LlmProxy.User`) from read-only operators (`LlmProxy.Reader`) and administrators (`LlmProxy.Admin`).
- Credential runtime snapshots carry owner identity so key-to-user attribution survives normal local/Redis runtime-state publication.

### Security

- API-key ownership authorization uses immutable Entra `tid` + `oid`, not mutable usernames or email addresses.
- Raw personal keys are returned only once at creation/rotation, are never persisted, and continue to use the existing HMAC/pepper hashing model.
- A user can list, rotate or revoke only credentials owned by the same Entra tenant/object identity; administrative service-key behavior remains separate.

### Known scope

- Request/output-token governance in this release remains credential/model scoped; aggregate user request quotas are added in `0.2.0-preview.7`. Currency/spend enforcement still requires an explicit pricing/chargeback model and is not inferred from token counts.

## [0.2.0-preview.5] - 2026-09-16

### Added

- `docker/scripts/environment-acceptance.sh` turns target-host acceptance into an executable production step after installation.
- The acceptance runner checks Linux/Docker/Compose plus direct VM-to-DGX and gateway Models, Chat, Responses and SSE surfaces, including provider/logical-model advertisement.
- `docs/environment-acceptance.md` defines the evidence contract, pass criteria and the follow-on benchmark/Entra/Cloudflare/Copilot/runner acceptance sequence.
- CI exercises the acceptance runner against the repository mock runtime so syntax, HTTP probes, streaming validation and evidence generation are continuously checked.

### Changed

- Environment acceptance is no longer only a manual checklist: operators get a repeatable PASS/FAIL evidence bundle with HTTP status, content type, TTFB and total request timing.

### Fixed

- API credential usage timestamps no longer republish stale runtime snapshots, preventing a concurrent `LastUsedAtUtc` write from reverting caller-governance, ownership, group, enablement or expiry state in the local inference cache.

- DGX `/health` acceptance now matches canonical vLLM behavior: a successful bodyless status response is accepted without incorrectly requiring JSON or a content type.

### Security

- Acceptance evidence is metadata-only and intentionally excludes prompts, request/response bodies, generated output and bearer secrets. Synthetic payloads and response bodies live only in a temporary owner-only directory, and evidence generation fails if a supplied bearer secret is detected in the bundle.

## [0.2.0-preview.4] - 2026-09-16

### Added

- A single Linux production deployment path now installs the validated full stack: LlmProxy, PostgreSQL, Redis and bundled observability.
- `docker/scripts/install-linux.sh` can prepare a new Linux host across the common Debian/Ubuntu, RHEL/Fedora, SUSE, Arch and Alpine package-manager families: it installs or preserves Docker Engine/Compose v2, prepares `/opt/llmproxy`, generates initial secrets, optionally logs into GHCR, validates DGX connectivity and runs the canonical deployment.
- `docker/.env.production.example` provides an operator-oriented production template separate from development/full-stack examples.
- The production deploy script stages Compose and observability assets under `/opt/llmproxy/runtime`, so running containers do not depend on a transient GitHub Actions workspace.
- Cloudflare Tunnel can be enabled as an optional Compose profile when a tunnel token is present.
- A dedicated Linux production guide covers zero-to-running host bootstrap, private-LAN acceptance, DGX connectivity, Entra/public exposure, self-hosted runner setup, backup, update and rollback.

### Changed

- `docker/scripts/deploy.sh` and `.github/workflows/deploy.yml` now deploy the same Redis-enabled full-stack topology used by the supported production documentation instead of the legacy minimal Compose overlay.
- Production deployment performs Compose validation before pull/up and verifies both `/healthz` and `/readyz` before succeeding.
- The production DGX address is an explicit `CHANGE_ME` placeholder rather than a plausible example IP, preventing accidental unattended deployment against sample infrastructure.

### Security

- Grafana can bind to loopback independently from the gateway; generated installer secrets are not printed; and the production path requires Entra configuration before exposing administrative surfaces through a public tunnel.

## [0.2.0-preview.3] - 2026-09-16

### Added

- Exact SemVer tag publication now requires evidence that the same source SHA already completed the repository `CI` workflow successfully from a push to `main`.
- Release manifests record the validating CI run ID alongside image digest, source SHA, build timestamp, SBOM and provenance evidence.
- The tagged-release validation predicate is a reusable shell guard with positive and negative CI fixtures, so the gate is tested without creating a real immutable tag.

### Changed

- A direct `vX.Y.Z` tag push can no longer publish an exact-version GHCR image solely because the tag matches compiled version metadata; unvalidated source SHAs fail before GHCR publication.

### Security

- Exact versioned container releases are now tied to previously validated `main` source rather than trusting tag creation alone.

## [0.2.0-preview.2] - 2026-09-16

### Added

- GHCR container publication now emits an SPDX software bill of materials (SBOM) as an OCI attestation.
- Published images now include explicit SLSA/BuildKit provenance metadata alongside the existing source SHA and build timestamp identity.
- The publish workflow records the immutable registry digest for every pushed image.

### Changed

- Container publication verifies the pushed digest directly in GHCR and reads both SBOM and provenance back from the registry before the workflow can succeed.

### Security

- Release consumers can inspect the image dependency inventory and build provenance without relying only on mutable tags.

## [0.2.0-preview.1] - 2026-09-16

### Added

- Daily PostgreSQL usage rollups preserve request/token/error accounting after granular request metrics age out.
- Raw request-metric retention and historical rollup retention are independently configurable; defaults are 90 and 730 days.
- Usage reporting transparently combines recent raw metrics with historical rollups and newer raw metrics without double counting.
- Admin Usage & Governance supports reporting windows up to 730 days and shows whether historical rollups contributed to the result.

### Changed

- Usage reporting windows are defined as UTC calendar days so daily historical rollups have deterministic boundaries.
- Request-metric cleanup rolls complete UTC days into durable aggregates before deleting the corresponding raw rows.

## [0.1.0-preview.1] - 2026-09-16

### Added

- OpenAI-compatible Chat Completions and Responses surfaces with SSE streaming and cancellation.
- Logical-model routing across DGX/vLLM with weighted least loaded, round robin and weighted round robin strategies.
- Distributed runtime state using PostgreSQL as durable truth, Redis as shared L2/coordination and local RAM as request-path L1.
- Physical capacity admission with Redis leases, fail-closed coordination and active lease-loss cancellation.
- Caller governance with HMAC-backed credentials, Usage Groups, request-rate limits and output-token budgets.
- Credential rotation with one-time replacement secrets and cross-replica runtime propagation.
- Metadata-only request metrics, audit, vLLM runtime telemetry and optional DGX hardware telemetry.
- Repository-supported PostgreSQL backup/restore operators for Bash and PowerShell with destructive clean-target verification.
- Safe node maintenance flow with distributed admission pre-block, drain-to-zero, health/models/warm-up validation and controlled resume.
- Product version and release notes exposed through the Admin API and Admin UI.

### Changed

- Node maintenance is now the supported path for runtime/model upgrades; a draining node cannot re-enter routing until validation succeeds.
- Release management now follows SemVer while the product remains pre-1.0.

### Fixed

- Closed the cross-replica drain race by enforcing the maintenance marker inside distributed capacity admission.
- Removed the unsafe legacy drain path from normal administration; callers are directed to the maintenance API.

### Security

- Raw prompts, generated content and API secrets remain excluded from persistent telemetry and audit by default.
- Inference credentials are persisted as HMAC hashes; raw credential material is returned only at creation/rotation time.

### External validation still required

- Real DGX Spark/vLLM/model benchmark sweeps and representative multi-DGX coding load.
- Real GitHub Copilot BYOK end-to-end.
- Real Entra app/role configuration and Cloudflare/public-hostname acceptance.
- Customer production backup destination/encryption/retention and native deployment-host acceptance where applicable.
