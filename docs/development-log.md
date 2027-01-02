## 2027-01-02 — ACE-Step: no python3 for the weight download; end to end check (source; CI pending)

- Spark (0.2.101): the image builds, then the download step `docker run --entrypoint python3` fails: the interpreter of the image was only in the virtual environment, not on `PATH`. CI had imported the adapter with the venv path and so missed it.
- Fix: venv on `PATH`, image tag `0.2` (the Agent never rebuilds an existing tag). The ARM64 workflow now runs the same interpreter for every adapter.
- New workflow *ACE-Step end to end*: the real Agent builds and downloads, then the container loads the model and makes a song on CPU (`tests/runtime/acestep_cpu_e2e.sh`). It does not cover CUDA.

## 2027-01-01 — ACE-Step on the Spark: musl DNS (source; CI pending)

- The Spark's error, now visible: `uv sync` fails at once with `failed to lookup address information: Name does not resolve` for `github.com`, after apt and git resolved names in the same build.
- `uv` was copied from the Astral image, statically linked with musl. Reproduced with two DNS servers, one answering NXDOMAIN to everything: curl and the glibc build of uv work, the musl one fails with the same message.
- Fix: the recipes download the glibc build of uv 0.7.22 and check its SHA-256. No other adapter uses uv.
- Not verified: the Spark's actual DNS configuration (inferred from the behaviour), the build on the Spark, a generation on a GPU.

## 2027-01-01 — ARM64 images built in CI, music top five (source; CI pending)

- New workflow *ARM64 runtime images* builds the four GPU adapters on `ubuntu-24.04-arm` and imports each server. First run (`53061383034`): all four images built; ACE-Step imported too, so its recipe is **not** broken in itself and the Spark failure depends on the Spark or on a passing network fault. The other three "failures" were the check importing without the settings the Agent passes; fixed.
- Precaution, not a confirmed fix: retries for apt and a 300 s download timeout in the ACE-Step recipes.
- Music ranking: one per publisher, no repackaged copies, top five. Against the live Hub: MusicGen medium, ACE-Step 1.5, Stable Audio 3, Magenta RealTime 2, YuE2 3B.

## 2027-01-01 — ACE-Step build fails on the Spark, error hidden (source; CI pending)

- Report (owner): installing `ACE-Step/Ace-Step1.5` ends with *Docker download failed (1)* and apt lines only.
- The Agent cut Docker's output twice from the wrong end (1200 characters of the 8192-character tail, then 500 in the install job). Both now keep the error; engine jobs had the same cut.
- Cause of the build failure: **not identified**. Checked for the ARM64 recipe: every third-party dependency has a wheel for Linux aarch64 / Python 3.11 / glibc 2.35, all 138 files answer with the expected size, uv 0.7 reads the lock (dry run on x86_64). The build itself was not run: no ARM64 host here.
- Validation: backend 958.

## 2026-12-31 — Full-stack gate failed once on `90d0db8`

- CI `53014354193`: every other job passed; *Run full-stack smoke* exited 1. The job log and diagnostics need a GitHub sign-in, so the failing check is **unknown**. The change (release list, one middleware) is not exercised by that script, and the gate passed on the two commits before.
- The script now publishes the failing message or line as an annotation, and CI runs again with it.
- The owner's retry of *Update agent* succeeded after GitHub's limit reset: Spark Agent 0.2.97.

## 2026-12-31 — HTTP 500 on Update agent: GitHub's request limit (source; CI pending)

- Report (owner): Spark healthy and connected, *Update agent* answers 500.
- Cause: `403 (rate limit exceeded)` from the GitHub releases API, unhandled. Unauthenticated limit: 60 an hour per public address. The assistant's CI polling from the production host used most of it; the gateway could also exhaust it alone (a refresh every 2 minutes per version asked for, two pages each).
- Fix: one shared release list refreshed at most every 5 minutes, earlier copy used on failure, `503 release_list_unavailable` with the retry time, update plans downloaded once.
- Validation: backend 957; throwaway gateway against the real, exhausted limit answered 503 with the message.

## 2026-12-31 — v0.2.96 image push failed in the registry

- CI for `bdfc027` passed and tag `v0.2.96` was created, but *Publish immutable release* failed while pushing the image to GHCR (`unknown: blob unknown to registry`), so `v0.2.96` has no release and must not be deployed.
- This commit publishes the same product under the next version; `v0.2.96` is not reused.

## 2026-12-31 — Other programs on a server, engine schedules (source; CI pending)

- Request (owner): update the engines per server on a chosen schedule, from minutes to weekly; stop the other processes and keep them from starting at boot, to clean the machine and sort out the network side.
- Finding: the 61 GiB "Other processes" on the Spark are `llmproxy-llama.service` and `llmproxy-laya.service`, set up by hand; no enabled deployment routes to them.
- Engine schedules existed (daily, per engine). Added interval/weekly/check-only and a server rule (`*` policy row); runs check the registry first so short intervals do not pull or rebuild needlessly.
- Host workloads: new Agent endpoints (and relay allow-list), gateway `/api/admin/host-workloads`, protected list enforced by the Agent. This reverses the earlier decision to expose no way to stop host processes, at the owner's request.
- Validation: backend 955, Vitest 143, Playwright 123; Agent against a real systemd in an unprivileged container (system and user service stop/disable/restore, manual process, protected refusal).
- Not verified: the DGX Spark, real Docker containers of other applications.

## 2026-12-31 — Qwen3-TTS memory thresholds (source; CI pending)

- Owner asked to check online whether the thresholds were right. Published BF16 figures for the 1.7B models: GPU 4–6.6 GiB, process RAM 2–5.6 GiB. System RAM minimum 16→8, recommended 24→16; GPU memory unchanged. A test keeps the observed Spark state (121.6 total, 34 free) from reading *insufficient*.
- Owner reports gateway and Spark Agent updated to 0.2.94 (gateway checked: `/healthz`, one chat completion, inference key refused with 401 on `/api/admin` and `/mcp`). Owner does not want Cloudflare restrictions on `/api/admin` or `/mcp`.
- Not verified: our own memory measurement, the build and generation on GB10.

## 2026-12-31 — What's running, administration keys and MCP server (source; CI pending)

- Request (owner): understand per server what runs and what holds memory and how to optimize; then drive the whole platform from an agent with keys, API and MCP.
- Trigger: `qwen3-tts-voice-design` showed *insufficient* with 34 GiB free of 121.6 (needs 24 after a 12.2 GiB reserve; the thresholds are unmeasured estimates, not changed).
- What's running: `GET /api/admin/fleet/overview`; the Agent now maps host and GPU processes to containers through `/proc/<pid>/cgroup` (name, unit, RssAnon+RssShmem; never command lines).
- Keys: own table, `ManagementKeyMiddleware` + `ManagementAccessPolicy` in front of the existing routes, so no second API. Every non-GET needs confirmation by default, so new routes are covered; forbidden routes are pinned by a test. Address changes that would move a stored credential are refused to keys.
- MCP: hand-written stateless Streamable HTTP server (no new dependency); tools call the gateway over loopback with the caller's key.
- Validation: backend 930, Vitest 143, Playwright 121 (one Hugging Face inspect test flaky once), visual 62; throwaway gateway + PostgreSQL in Production mode with Entra enabled; official Python MCP client; OpenCode 2.7.0 connects.
- Not verified: production, Spark memory attribution, public tunnel, real Entra creation of a key.

## 2026-12-31 — Custom speech, image and transcription models; Qwen3-TTS; most downloaded per kind (CI green, v0.2.91)

- Request (owner, plus the Game.Maskyr session on his behalf): install from Hugging Face beyond text, show the top 10 by downloads per kind, and batch Italian/English TTS with `Qwen3-TTS-12Hz-1.7B-VoiceDesign` (and Base).
- Runtimes: new `qwen-tts` adapter (official `qwen-tts==0.1.1`, torch 2.10, amd64 CUDA 12.8 and ARM64 CUDA 13 Dockerfiles); `diffusers` generalized to any SD/SDXL safetensors repository; `faster-whisper` to any CTranslate2 Whisper. Each adapter's `contract.py` decides what is downloaded and refuses the rest before the large download. No repository code, no pickles; `ref_audio` is base64 only (the library would otherwise open URLs and file paths).
- Gateway: custom media descriptors (the engine gives the kind), four curated Qwen3-TTS profiles, speech accepts `instructions`/`task_type`/`ref_audio` instead of `voice` (4 MiB body), `GET /api/admin/model-management/hugging-face/popular` (public Hub metadata, 10 min cache, installable vs. not with a reason).
- Admin: ranking panel per kind, custom install for Images/TTS/STT, Playground voice description and sample, image sizes fixed (256 was refused by the engine), Help examples, EN/IT.
- Also fixed: `install-node-agent.sh` did not copy `acestep-runtime`. CI now checks that every adapter folder is installed.
- Restored `docs/project-status.md` and this log: commits `439a7b3` and `8269984` had emptied/truncated them.
- Local validation: backend 912, Vitest 143, Playwright 117, visual 60, Python contract tests; on CPU the real adapters ran with tiny Qwen3-TTS CustomVoice/VoiceDesign/Base, tiny SD and SDXL and `faster-whisper-tiny.en`, downloaded with the Agent's own script; `qwen-tts` dependencies resolve for Linux ARM64. The ranking was checked against the live Hub.
- CI: the first run (52960430150, `e34bdf1`) failed at restore on two advisories published since the previous run (GHSA-699m-v2jh-245p, GHSA-jhxf-6qff-p2jg). Patched versions in `a374a9e`; run 52961671473 green including full stack and PostgreSQL integration; release v0.2.91.
- Not done: any build or generation on the Spark GPU; the Spark Agent still needs its update from Admin. Agent relay bodies are capped at 4 MiB (pre-existing: larger transcription uploads to the Spark fail).

## 2026-11-30 — Long requests: keep-alive and background jobs

- Request: Cloudflare Tunnel drops a response after ~100 s of silence; songs (minutes) and long prefill/reasoning hit it. Discussion settled the HTTP facts: the status line cannot be sent "later in pieces" (a proxy forwards nothing until the head is complete), a chunked body cannot carry an empty chunk, 1xx codes are not reliable across clients, so the only safe signal is a body byte after the head; and a job (`202` + polling) is the only shape for binary results.
- Real-tunnel test (`cloudflared` quick tunnel to a Python origin): silent 150 s → 524 after ~120 s; 200 at once + a space every 25 s → OK; 200 only after 60 s then spaces → OK; SSE comments → OK.
- `ResponseKeepAlive` (Api/Http): commit point (15 s stream / 60 s JSON) measured from the request start, filler every 25 s, `Response.StartAsync` at commit so `Committed` always means the head left; wraps only the wait for the upstream headers (stopped before any exception propagates), so error writers never race the loop. Chat/Responses and multimodal handlers: header/status writes guarded after commit, committed errors go in the body (JSON object or SSE event + `[DONE]`), upstream non-2xx after commit converted, content-started flag so a failure after real bytes still aborts. Failover stays possible until content starts. Transcripts with text/srt/vtt and binary endpoints are excluded.
- Jobs: the job calls the gateway's own route over loopback with the caller's headers plus a per-process secret header that bypasses the async middleware and disables keep-alive (so filler is never stored in a result); everything else (auth, limits, routing, capacity, metrics, content log) is the normal pipeline and nothing is counted twice. Inline hand-over (`wait`) without storing when the answer is quick; otherwise AES-GCM result in `async_jobs` bound to the job id, owner key `cred:<id>`/`admin:<sub>`, 24 h retention, startup sweep marks the replica's running jobs failed. Songs and admin song tests always async; Admin Playground polls, shows elapsed time, can cancel.
- Tests: ResponseKeepAliveTests (real Kestrel: early head, spaces then valid JSON, SSE comments, early failure keeps status, late failure in body, off switches, settings) and AsyncJobTests (direct answer, job + poll + download with headers, loopback carries the key but not Prefer, encrypted + owner isolation, immediate error direct, failed job result, chat job and streaming refusal, cancel/delete, per-key limit, size limit, restart sweep, Prefer parsing, bytes protector); Vitest help examples; Playwright job flow and cancel; `long_request_smoke.sh` against real PostgreSQL (also wired into CI).
- Open: a queue with position, progress, webhooks, Admin list of jobs; keep-alive for System One (fast, skipped); multi-replica cancel; deploy.

## 2026-11-30 — Capacity announced answer length; production 0.2.87

- Capacity dialog: `Largest answer announced to clients` dropdown (`publishedOutputChoices`, bounded by the announced window, “Not declared” allowed); saved alone with `PUT /api/admin/models/{id}/properties` (no restart) or together with a context change. Vitest 143, Playwright capacity 9/9, visual capacity baselines updated, Admin build.
- Production: DB backup, direct SQL update of `muse-glimmer-30b` max output (8192 → 32768, guarded by current values) with a manual audit row, then `llmproxyctl update 0.2.87` (the gateway publishes models from PostgreSQL at start; a direct SQL change is not propagated by Redis reconcile). `/v1/models/details` shows 32768. No admin API call was possible from the host (Entra only), so the Agent update remains an owner action in Admin.

## 2026-11-30 — Music generation: `/v1/audio/songs` and ACE-Step

- Request: music/song models (open source, installable) and an OpenAI-style endpoint taking lyrics/prompt, style and title and returning the audio, listed in Help, details and modalities.
- Design: OpenAI has no music API, so `POST /v1/audio/songs` (JSON in, binary audio out, like speech). Synchronous (as images/speech) because there is no durable job store for results; the Cloudflare ~100 s limit is documented and async jobs go on the roadmap. New `ModelSurface.MusicGeneration = 7` (integer column, no migration).
- Model: ACE-Step 1.5 (MIT). Read its API server (`release_task` → `query_result` → `/v1/audio`, wrapper `{data,code,error}`, one worker) and wrote an adapter that makes it one synchronous call, with a pure `contract.py`. Pinned the source commit (`ca1e85f…`) in both Dockerfiles; verified the lock file carries torch 2.10 `cu130` aarch64 wheels (the Spark) and x64 `cu128`. Weights: pinned snapshot `19671f40…` by an exact file allow-list (checked against the real file list of the repository with a stub: 26 files, extra pickles/scripts/archives ignored, a missing component refused before downloading, every file requested at the pinned commit).
- Agent: runtime `acestep` (validation, image `llmproxy-acestep:0.1`, build folder + ARM64 Dockerfile, GPU required, offline env, GPU restart guard, engine catalog). Gateway: endpoint + validation (`SongRequest`), admin test route `/api/admin/testing/songs`, catalog entry, capabilities note, fixed-profile runtime in the allow-lists, content-log rule, `X-Audio-*` headers forwarded.
- Admin: kind, nav icon, workspace, install notice, Playground tab with audio player, Help tab (three examples including the long-call warning), EN/IT strings.
- Tests: backend 857/857 (validation, details/modalities, catalog, runtime profile, GPU guard, engine Dockerfile choice, content-log surface); Python contract + adapter against a fake ACE-Step server (async task API, tagging, hostile file locations, timeouts, failures without internal detail, serialisation); Vitest 142; Playwright 109 (Music workspace, Playground, Help, publishing isolation); visual baselines regenerated (navigation gained an item). CI now also runs the adapter tests (installs fastapi/uvicorn/httpx/mutagen) and checks the release bundle includes `acestep-runtime`.
- Not done / open: the real ACE-Step build and generation on the Spark GPU; the Spark Agent was not upgraded; Cloudflare limit for long songs; asynchronous job mode; other models (HeartMuLa, YuE) and licences to review. No production deployment.

## 2026-11-15 — Help & endpoints: every client API, per kind of model

- Request: the guide only showed list models, chat, responses and System One; the images, audio, embeddings and voice APIs and the model-limits endpoint (`/v1/models/details`) were not discoverable.
- `helpExamples.ts` (pure): per-tab examples built from the published models (`sampleName`, `detailsResponse`, `promptBudgetSnippet`, `publishedCount`); parameters checked against the runtimes (Kokoro `af_heart`/`wav`, Diffusers `size` + `b64_json`, Whisper multipart `file`, `response_format`, `language`; embeddings `input` array; realtime WebSocket relay; System One `X-LlmProxy-Model`). `HelpPage` uses route tabs (`?tab=`), a field table and a kinds table; the CORS/security sections are unchanged.
- Tests: Vitest `helpExamples` (names, counts, declared values vs null, every endpoint covered with its required parameters), Playwright `help.spec.ts` (discover tab, one example per kind, deep link and counts, copy equals what is shown); visual help baseline updated.
- Not changed: gateway APIs. The values in the `/v1/models/details` example are those declared in Admin; undeclared ones are shown as `null`.

## 2026-11-15 — Capacity: raise context and parallelism from Installed, on a running model (CI green, v0.2.84)

- Trigger: a production request failed with llama.cpp `exceed_context_size_error` (`n_prompt_tokens` 35,354 > `n_ctx` 32,768, one slot). The existing *Edit limits* required stopping the model first and a typed number, and was not discoverable as a capacity control.
- Answer to "can llama.cpp take more?": yes, `--ctx-size` (a pool shared by `--parallel` slots); the context is prompt + answer, there is no separate input limit; it needs a restart and more KV-cache memory; the model's own trained context is the sensible ceiling. The gateway does not enforce tokens.
- Agent: `ModelStartJobRequest(JobId, Profile?)` on `start-jobs`/`restart-jobs`; `ModelStartJob` carries `Profile` and `RolledBack`; limits validated **before** any stop (`ManagedRuntimeProfiles.LimitsProblem`); after the stop the new limits are saved with desired-running preserved; a failed start restores the previous limits (`RestoreLimits`) and starts again; restore failure keeps desired-running so guarded bootstrap retries; operator cancel during the restore is respected; `WithEmbeddingBatch` recomputes llama.cpp embedding `--batch-size/--ubatch-size` as the installer does; an Agent that is not stopped by this job is never restarted by a rollback.
- Gateway: `ManagedLimits` (range/engine validation, merge where a missing output cap or GPU fraction keeps the runtime's value, `WantsRestart`, `EffectiveContext`, published-context sync, `ApplyAsync`). `PUT .../configuration` gains `applyNow`/`keepStopped`/`syncPublishedContext` and answers `202` with a `model.limits` operation. Routing: intent kept (`RoutingDesired`), activation barrier = the requested job id, drain 90 s on the local replica (timeout or Agent refusal restores exactly the previous routing state through the new `ModelDeployment.RestoreRouting`; a lost connection keeps the barrier for the recovery worker); an operator-disabled model stays disabled; `CanRecover` accepts a `RolledBack` job. The same `RestoreRouting` now covers `start-jobs` refused by the Agent (it previously left activation waiting for a job that did not exist). An Agent that does not echo the profile is reported as too old.
- Admin: `CapacityForm` + pure `capacityOptions` (dropdown steps up to the catalog ceiling, current value kept, Custom…, per-request tokens, default for the published-context checkbox), siblings checklist, per-engine fields, EN/IT strings, card shows "≈ N per slot" for shared llama.cpp pools, button enabled on running models and disabled for typed media runtimes and while starting. Old modal and its state removed.
- Tests: `ManagedLimitsTests` (restart with routing off while the Agent works, routed again only when healthy, published context only when asked, rollback, failed-without-rollback, Agent refusal, too-old Agent, operator-disabled model, stopped model, merge, effective context, validation, `WantsRestart`), `CapacityProfileTests` (embedding batch bounds/forms, command line, restore, problem detection), recovery test for `RolledBack`; Vitest `capacityOptions`; Playwright `capacity.spec.ts` (running model one step, llama.cpp pool hint + save, apply-and-start, siblings with `keepStopped`, gateway refusal stays in the dialog, out-of-range refused, starting model disabled) and the updated AirLLM spec; visual `model-capacity-dialog` light/dark/phone (spacing and inline checkbox fixed after review).
- Real Agent check (Docker CLI test double + mock runtime, vLLM record): invalid profile → 400 and no docker command; 131072 → `failed`, `rolledBack: true`, running again with 32768 and desired kept (docker log: stop, rm, run fails, logs, update, rm, run); 65536×2 → completed; replay of the same request idempotent; same id with other limits → 409; stop + `start-jobs` with profile → running with 16384; plain `start-jobs` has `profile: null`.
- Isolated PostgreSQL gateway with the mock Agent (`route_catalog_smoke.sh`, now with a capacity section; the mock accepts chunked JSON bodies and echoes `profile`): capacity operation `Succeeded`, routing back and barrier cleared, published context 16384, audit present. Standard Docker build still fails locally at Node 22 Alpine `npm ci` (`Exit handler never called`), so the smoke used a disposable image built from the current API publish and Admin dist; CI builds normally.
- Not validated: the real Spark (GPU memory, real out-of-memory, real start times); the drain across several gateway replicas; Agent reboot mid-job (the guarded bootstrap retries, no rollback). Focused doc: `docs/model-capacity.md`. Release impact: automatic patch.

## 2026-11-15 — Publishing review, durable routing intent and restart identity (CI green, v0.2.83)

- Cause: Publishing filtered by routing, so a running/unrouted model disappeared. Start activation belonged to an open browser; engine restart used a temporary explicit disable and erased Agent desired-running state during its stop/start gap. A moving Docker tag also made previous-image containers vanish from engine usage counts.
- Admin: all registered names in Publishing; server/process and API states separate; existing-model/server selector with current-name prefill, read-only provider, optional health/activate, direct Installed-card Publishing link; external-runtime form isolated by kind even after repeated submissions. Browser start polling is read-only. EN/IT copy, dark and phone editor/publishing baselines.
- Backend: `ModelPublishingEndpoints` (AdminRead runtime status, AdminWrite audited rename). Rename retains model/deployment identity/capabilities, credential/user/group policy IDs and token settings; moves the content-summary default but not historical requests. Registration replay retains renamed ownership and never undoes Stop/activation intent.
- Durable readiness: migration `20261115080000_AddRoutingIntent` (`RoutingDesired` backfilled from `Enabled`, `ActivationStartJobId`, both optimistic concurrency tokens). `ManagedRoutingRecoveryWorker` observes individual Agent processes and `/health`, suspends stopped/unhealthy/unobservable routes, restores wanted ones, skips disabled/draining nodes. Start intent/job ID commits before the Agent call, so browser/gateway loss after acceptance cannot lose activation. The exact job gates recovery; interrupted/failed attempts may recover from a newer guarded bootstrap success on the same Agent. Gateway/Agent clock skew is irrelevant. Historical disabled rows stay off; aged-out required jobs fail closed and need manual health/activate.
- Agent: idempotent caller-assigned start-job IDs; persistent `/restart-jobs` (also on relay allow-list); desired-running persisted before start and preserved during intentional restart, cleared by cancellation/Stop. Stop/force-stop cancel pending starts. Gateway restarter refuses to interrupt requests when its local 90-second drain times out and respects newer operator intent. Engine usage unions registered-container identity with current-image ancestry, deduplicates IDs and fails closed on Docker inventory failure; uninstall uses the same check.
- Local green: backend **792/792** (including retained routing intent during engine restart, rename policy-scope conflicts and replay safety), Admin build, Vitest **126/126**, functional Playwright **97/97**, visual/accessibility **57/57** after updating only intended baselines. Manual screenshot review: dark Publishing and dark/phone editor. Live isolated Agent HTTP: supplied job ID echoed, retry idempotent, body optional, restart persisted. Isolated PostgreSQL/gateway: `COMPOSE_PROJECT_NAME=llmproxy-publishing-review LLMPROXY_PORT=18089 ROUTE_CATALOG_MOCK_PORT=23480 LLMPROXY_SMOKE_SKIP_BUILD=1 bash tests/backend/integration/route_catalog_smoke.sh` passed rename/live L1 publication, restart recovery without a browser, explicit disable surviving another restart, accepted-start correlation with Agent timestamps in 2020, and DB-free catalog/inference during PostgreSQL outage. Stack removed afterwards; no production containers touched.
- Local Docker limitation: standard Node 22 Alpine `npm ci` failed with internal `Exit handler never called`; smoke used an isolated image assembled from the current API publish + Admin dist. CI retains the standard build by default (`LLMPROXY_SMOKE_SKIP_BUILD` is opt-in only). The mock now accepts chunked JSON management requests, matching .NET `JsonContent`.
- Release impact: automatic **patch**, source-history preview value unchanged. Pre-review immutable main baseline `f45d72f` / CI `43645186398` / `v0.2.82` release workflow `43645868753` green. New source still requires green main CI + release evidence.
- External/not done: upgrade real Spark Agent with gateway; actual ARM64/GPU reboot and real engine-update restart acceptance. Distributed multi-replica restart drain and persistence/resumption of the *whole* engine restart sequence remain open (an accepted individual restart is recoverable; the unqueued remainder is not). No deployment without a separate owner request and backup. Focused contract: `docs/model-publishing.md`.

## 2026-11-14 — Unpublish from the dashboard and a closable activity pill (source; CI pending)

- `ModelUnpublish` + `DELETE /api/admin/models/{id}` (AdminWrite). The model→deployment FK cascades, so the endpoint refuses any name that still has a deployment (409) rather than relying on the cascade. Audit `model.unpublish`.
- Dashboard `AttentionCenter`: *Unpublish* button only for names with no deployment (`unpublishId`), confirm, refresh. Names with a switched-off deployment do not get it: uninstall first.
- `ActivityCenter`: close × beside the pill for finished (and failed) items; auto-clear of an all-successful dock after 60 s; bar layout kept identical on phones (`.activityBar`, `.attentionActions` grid placement fix).
- Tests: `ModelUnpublishTests` (removed + audited, refused with a disabled deployment, not found); Vitest auto-clear and close; Playwright `dashboard-attention.spec.ts` (one-step removal, no button for a switched-off name). Local: backend 776/776, Vitest 127/127, Playwright 92/92 (dev server in the Playwright container), visual 53/53 with no baseline change.
- Verified by eye: dock in the Finished state with the × (throwaway capture, removed).

## 2026-11-14 — False "routing activation needs attention" and a clearer Publishing window (source; CI pending)

- Cause of `Model is running but routing activation needs attention: HTTP 409 … not running`: `ModelHardwareExperience` auto-activated routing for any completed start job in the Agent's persisted list (`start-jobs.json`, last 50) whose installation had routing off, so a model stopped on purpose triggered `POST /deployments/{id}/activate`, which correctly answered `runtime_not_running`. Now `finishedRecently` (<= 10 min) and `agentStatus === 'running'` are required.
- Publishing: *Models on <server>* rebuilt (`deployRow`), unused published names folded, intro states that install + start publishes automatically.
- Test hygiene: the mock's `node1Overview()` copies the installation list shallowly, so specs that edit it must `structuredClone` it (a leak made one spec depend on worker order).
- Tests: Vitest `finishedRecently`, Playwright `publishing.spec.ts` (old start ignored, fresh start activated, fresh start of a stopped model ignored, the window, the intro). Local: Vitest 125/125, Playwright 89/89, visual 53/53 (publishing baseline updated).

## 2026-11-14 — Bootstrap of models and engines, engine jobs in the activity panel (source; CI pending)

- Trigger: after the Spark was rebooted the models stayed down (GPU containers run with `--restart no` by design), the gateway kept routing to them and the first requests failed (`Agent connection lost`, `no_healthy_deployment` after 16 s in `request_metrics`); the operator had to start them from the Playground diagnosis. Engine updates were also invisible in the bottom-right activity panel.
- Agent: `DesiredRunning` on `ManagedModelRecord` (true after a verified start, false after stop/configure/install), `ManagedModelBootstrapWorker` + `BootstrapTracker` + pure `ManagedModelBootstrap` (wanted/backoff/describe). Guards: Docker ready, GPU start temperature, NVIDIA driver wait (5 min), one start at a time, engine ensured through a visible engine job, backoff 1/2/5/10/15 min, give up after 5, crash loops keep their count until 10 minutes stable. `GET /v1/models` adds `desiredRunning`, `autoStart`, `autoStartDetail`. Options `BootstrapModels`, `BootstrapDelaySeconds`.
- Live check on a development host (real Docker): wanted/stopped/legacy records classified correctly; missing engine installed first; start enqueued; failure (fake repository) -> `retrying` with 1 min, then attempt 2 with 2 min.
- Gateway: `RuntimeEngineRestarter` (disable routing, drain up to 90 s, stop, start, re-enable; stops at the first model that does not return), `AdminOperationService.StartWithProgress`, `GET /api/admin/engines/nodes/{id}/jobs`, `restartModels` on the job request and on the policy (migration `AddRuntimeEnginePolicyRestartModels`), worker restarts models after a scheduled update that changed the image.
- Admin: engine jobs and the restart operation in the activity dock with a link to `?section=engines&node=`, Update dialog with the restart option, policy option, *Restarting automatically* / *Automatic restart stopped* on model cards (and such a model is listed under Installed), shortened engine versions.
- Tests: `ManagedModelBootstrapTests`, `RuntimeEngineRestarterTests` (fake Agent: one at a time, routing off before stop, failure keeps routing off, drain wait, other engines untouched), Vitest `engine operations`, Playwright `engine-bootstrap.spec.ts` and extended `engines.spec.ts`. Local: backend 773/773, Vitest 124/124, Playwright 84/84 (dev server in the Playwright container), visual 53/53.
- Not verified: a real reboot of the Spark (the Agent on it must be upgraded first), a real engine update followed by a restart of running models, the gateway worker against PostgreSQL.
- Not done (roadmap): marking a single deployment as not ready in routing while its model loads.

## 2026-11-14 — Runtime engines per server with scheduled updates (source; CI pending)

- Agent: `RuntimeEngines.cs` (catalog + pure parsing), `RuntimeEngineService` (inventory via `docker image inspect`, install/update via `docker pull`/`docker build --pull`, remove, update check), `RegistryDigestClient` (registry HEAD with anonymous token flow, no `docker buildx` needed), `RuntimeEngineJobManager` (persistent, one job at a time); six `/v1/runtime-engines*` routes added to the Agent and to the outbound relay allow-list.
- Gateway: `RuntimeEnginePolicyRecord` + migration, `RuntimeEngineAdminEndpoints` (proxy to the Agent, policies, audit), `RuntimeEngineSchedule` (pure daily/time-zone/catch-up logic), `RuntimeEngineUpdateWorker` (conditional-UPDATE claim, waits for the Agent job, records the result).
- Admin: `EnginesExperience.tsx` as a fifth Servers & hardware tab.
- Live check on a development host (real Docker + registry): install job with progress, second job refused (409), up-to-date, update available (3.20 tag re-pointed at the 3.19 image), update with `changed: true`, remove, 404 unknown engine, 400 bad action, 401 without token. The `docker buildx` dependency found on the first attempt was removed.
- Tests: `RuntimeEngineTests` (inspect parsing, versions, reference parsing, token handshake with a fake registry, catalog consistency), `RuntimeEngineScheduleTests` (daylight saving, catch-up, retry, spring gap), `engines.spec.ts`, new `servers-engines` visual screen. Local: backend 749/749, Vitest 120/120, Playwright 77/77 (dev server in the Playwright container), visual 53/53.
- Not verified: the worker against PostgreSQL (CI integration only covers migrations), a real scheduled run, the target ARM64 server and the Spark Agent (needs an Agent upgrade).

## 2026-11-14 — Playground tabs for every kind and `GET /v1/modalities` (CI green, v0.2.77)

- `MultimodalEndpoints.MapAdminTests` exposes the four media pipelines under `/api/admin/testing/*` (AdminWrite) by reusing `ForwardAsync`; `ModelDetails.Modalities` builds `/v1/modalities`.
- Admin: `ModalityPlayground.tsx` (image, speech, transcription, embeddings) and six Playground tabs with running-model counts.
- Tests: `ModalitiesTests` (grouping, empty modalities, vision union), `playground-modalities.spec.ts`; authorization contract test covers the new routes. Local: backend 702/702, Vitest 120/120, Playwright 71/71 (dev server in the Playwright container), visual 51/51 (playground baseline updated).
- CI 43593500672 SUCCESS on `d056e69`; release tag `v0.2.77`. Not verified: calls against real image/TTS/STT/embedding runtimes; no streaming-voice test.

## 2026-11-14 — Only running models in `/v1/models` and the Admin lists (CI green, v0.2.76)

- `IDeploymentCatalog.GetAvailableModelsAsync` (default interface method over `GetCandidatesAsync` + `RouteSelectorSupport.IsOperational`) feeds `/v1/models` and `/v1/models/details`; routing keeps `GetPublicModelsAsync` to tell `model_not_running` from `model_not_found`.
- Admin: Installed hides stopped installations (failed ones stay), Publishing hides non-routable models; ticks restore them. Test: `Available_models_are_only_those_a_request_can_reach`, Playwright `playground-models.spec.ts`.
- Local: backend 699/699, Vitest 120/120, Playwright 66/66, visual 51/51 (publishing baseline updated).
- The first push (`79f4ad8`) failed CI on a wrong assertion in a new Playwright test (failed-to-start models stay visible); fixed in `71fe731`, CI 43591624770 SUCCESS, tag `v0.2.76`.

## 2026-11-14 — Active-only Playground and persistent Admin sessions (CI green, v0.2.75)

- Playground (`routableModels.ts`) offers only models that are enabled with a switched-on deployment on an enabled, non-Unhealthy/Draining server; a stale selection is cleared. Vitest + Playwright cover it.
- Data Protection key ring moved to PostgreSQL via `DatabaseDataProtectionRepository` (application-encrypted, application name `LlmProxy`); migration `20261114090000_AddDataProtectionKeys`. Tests: cookie readable after a simulated restart, keys stored encrypted, undecryptable key skipped, upsert.
- Local: backend 698/698, Vitest 120/120, Playwright 65/65, visual 51/51.
- CI 43588237766 SUCCESS on `81d7a0e` (including the Docker/PostgreSQL integration and full-stack gates, so the migration ran against real PostgreSQL); tag `v0.2.75`. Production was later moved to 0.2.76 by the owner; behaviour of the persistent session after that update is not yet confirmed.

## 2026-11-13 — Workspaces per model kind, embeddings, realtime voice and the Jobs table (source; CI pending)

Request: Jobs as a compact paginated table; split *Models & inference* into text, voice (streaming), text to speech, speech to text, embeddings and images (plus the existing System One), all with the same mode and graphics, and prepare OpenAI-style APIs for every kind. "Voice" was clarified as streaming voice, distinct from TTS and STT.

Design: kinds are data (`modelKinds.ts`), not copies of a page. The existing `ModelHardwareExperience` takes `kind` and filters catalog, installations, jobs and publishing by model surface; the navigation sets `?kind=`. The surface chooser and the stale "available soon" previews were removed (those runtimes already ship). Backend: `ModelSurface.Embedding/Realtime`; embeddings reuse the multimodal forwarding path (validation in `EmbeddingInput`, per-endpoint body limit, metadata-only content log); catalog entries use llama.cpp `--embedding` plus `--batch-size/--ubatch-size` sized to the context (llama.cpp rejects inputs longer than the physical batch); custom embedding models carry their kind in the install declaration because the Agent job does not; install-job lists are annotated with `surface`; `/v1/realtime` is a frame relay (`RealtimeEndpoints.RelayAsync`) that passes a close as a close, because cancelling a receive aborts the peer's socket without a handshake (found by the loopback test).

Honest limits: no realtime runtime is bundled and the Agent relay carries HTTP only, so streaming voice works only for directly reachable runtimes; the embedding models were not run on the Spark; the four GGUF repositories and file names were checked against the Hub API, not downloaded.

Validation (local): backend 694/694, Vitest 117/117, Playwright functional 63/63, visual 51/51 (26 baselines changed because the sidebar changed, 1 replaced).

Not verified: GitHub Actions; an embedding model on the real Spark; a real realtime runtime.

## 2026-11-13 — Paste-a-link install, published model properties, `/v1/models/details` (source; CI pending)

Request: pasting `https://huggingface.co/meta-models/Muse-Glimmer-30B` showed "Base model: Unknown", tool calling "Not verified" and a form of free-text strings to compose; clients need to know each model's limits and features, settable per model.

Measured on the Hub (public API for the repository): `pipeline_tag image-text-to-text`, `config.text_config.max_position_embeddings 131072`, a `chat_template` that renders tool definitions and a reasoning channel, 29.8B BF16 parameters, `generation_config` sampling defaults. All of that was available but unused; custom installs were registered with `SupportsStreaming/SupportsTools = false` (descriptor default), which is why Muse showed no tools.

Changes: `HuggingFaceRepositoryReference` (link parsing), `ModelFeatureHints` (template/pipeline/config/mmproj detection) wired into the inspector, `ModelPropertyResolver` (curated catalog + hints + runtime: AirLLM never claims streaming/tools; llama.cpp context divided among slots), `ModelDefinition` properties + migration + `managed_install_declarations` (the Agent job cannot carry gateway-side declarations), registration applies declared values, `PUT /api/admin/models/{id}/properties`, `GET /v1/models/details` (`/v1/models` untouched). Admin: paste-aware field with auto-fill, `InstallPropertiesEditor`, advanced settings collapsed, installed card shows and edits published properties.

Decisions: values are declarations, never enforcement; Hub metadata only upgrades "unknown" for checkpoints the curated catalog does not know; no new `/v1/models` fields (OpenAI clients stay untouched).

Validation (local): backend 664/664, Vitest 112/112, Playwright functional 60/60, visual 51/51 (4 baselines changed, 1 added).

Not verified: GitHub Actions; installing Muse Glimmer against the real Spark; existing production models still carry the old flags (custom ones have streaming/tools false) until their properties are edited once.

## 2026-11-13 — Background operations; why uninstall failed (source; CI pending)

Report: uninstalling `meta-muse-glimmer` kept failing with "HTTP 502: the server or reverse proxy returned an HTML error page". Production gateway logs showed `DELETE /api/admin/model-management/deployments/6eb3...` answered `502 application/problem+json` in 200-400 ms, repeatedly: the gateway did produce a useful message, but Cloudflare replaced the `502` with an HTML page, so the Agent's reason was never visible. The Agent (Spark) is not reachable from this host, so the exact Agent answer could not be read; the fix therefore makes it readable (status `424`, audit event `model.remove.failed` with the message) and removes the known dead end (Agent `404` means the installation is already gone, so the stale deployment is deleted).

Changes: `AdminOperationService` (in-memory, per replica), `ManagedModelOperations` (shared by the synchronous endpoints and the jobs), `*-jobs` endpoints, `/api/admin/operations`, `AdminErrorStatusMiddleware`; Admin: model cards show the running operation and lock their buttons, results (including verification) arrive through a poll that also works after navigating away, Background activity dock lists the operations. Verification and host preparation were moved to jobs too because they can exceed what Cloudflare waits for.

Not converted (quick or already asynchronous): activate (one health call), configuration save, install and start (already Agent jobs), benchmarks (already jobs). Public `/v1` still returns `502`/`504` for upstream failures and Cloudflare can mask those for API clients.

Validation (local): backend 634/634, Vitest 90/90, Playwright functional 58/58, visual 51/51 (no baseline change).

Not verified: GitHub Actions; a real uninstall against the Spark Agent (the Agent was not reachable from here).

## 2026-11-13 — Security follow-up: request limit, Agent state, authorization test, copy buttons, phone cards (source; CI pending)

Chosen with the operator from the remaining review items. Changes: `RequestBodyLimitMiddleware` (after API-key authentication, before the content log; `Content-Length` check plus Kestrel's per-request limit, chunked overflow mapped to 413); `AgentStateFile` (quarantine of unreadable state files, used by the install-job, start-job and model registries) and a bounded `ProcessRunner` capture; bounded Hub `config.json` read; all endpoint registrations moved into `GatewayEndpointMap` so `EndpointAuthorizationContractTests` can build the real route table (parameter inference needs the container, so every product interface and non-record class is declared as a never-resolved service); `CopyButton`/`copyText` with a selection-copy fallback; fleet table card layout at <= 820 px.

Decisions: the body is still materialised by three stages (read-once refactor is open in the roadmap); runtime secrets in `ExtraArguments` are documented as a known exposure rather than redesigned, because `--api-key` is a supported way to protect a runtime (`docs/release-installation.md`).

Validation (local): backend 618/618 (593 + 25), Vitest 87/87, Playwright functional 56/56, visual 51/51 twice; the authorization test was mutation-checked (removing `RequireAuthorization` from one PUT fails it).

Not verified: GitHub Actions for this source.

## 2026-11-13 — Background activity dock and fleet table notice (source; CI pending)

Request: while an Agent update runs the operator is stuck on the Servers page, and the upgrade notice became a tall column in the narrow *Status* cell on a phone.

Changes: `backgroundOperations.ts` (pure derive/merge/sort/summarize), `useBackgroundOperations.ts` (polling hook: 4 s while something runs, 15 s idle; per-source snapshots so a failed relay call keeps its previous state), `ActivityCenter.tsx` (dock + panel), wired in `App.tsx`. An operation appears only once seen in flight; when it leaves the active set it becomes finished/failed and stays until dismissed; an active operation is never hidden by an earlier dismissal with the same id. `NodesPage` renders the upgrade notice/status/progress in a second full-width row (sticky, screen-wide on phones).

Bug found by the Playwright spec: a poll started with an empty node list was discarded when the node list arrived and the replacement poll was skipped as "in flight", so the dock stayed empty for 15 s. Polls are no longer discarded, a request made while one runs triggers a re-run, and the poll reads the node list from a ref at call time (a re-run of a stale closure would still have seen no servers). The first CI run of this change failed the `visual` job because the dock appeared after the screenshot on a slow runner; the visual spec now waits for the dock.

Validation (local): `tsc -b`, Admin build, Vitest 82/82, Playwright functional 56/56, visual 51/51 stable over four consecutive runs in the Playwright container. Two pre-existing visual flakes fixed (a spinner with `aria-label` and no role; a `getByText().first()` that could resolve a hidden `<option>`).

Not verified: GitHub Actions for this source; behaviour against a real Agent update on the Spark.

## 2026-11-13 — Review follow-up: gateway hardening, model profiles, verification (source; CI pending)

Context: a full review of the repository (gateway, Agents, relay, workflows, Admin) plus a production incident: `POST /v1/chat/completions` for `meta-muse-glimmer` answered `503 no_healthy_deployment` and the operator expected a more specific error. The deployment was simply disabled (`Enabled=false`, startup had failed), and the failure was caused by a mistyped Hugging Face id (`meta/muse-glimmer`; the real repository is `meta-models/Muse-Glimmer-30B-GGUF`).

Findings verified on code before changing it:
- the public path collapsed every routing failure into one status; an existing admin diagnosis (`ModelRouteReadiness`) was used only by the Playground;
- governance middlewares compared the raw path, so a trailing slash bypassed the token budget and the content log (ASP.NET routing ignores the slash); `/v1/systemone/{model}` was never content-logged;
- Hugging Face answers an anonymous 401 identically for a missing and a private repository (measured: `meta/muse-glimmer` and an invented repository both 401, a real gated repository 200 with `gated: manual`), so "401 = gated" in three places was wrong;
- vLLM/SGLang launches never carried `--tool-call-parser`/`--reasoning-parser`/`--generation-config`, although Admin showed Tools/Reasoning capabilities; llama.cpp ignores the sampling a model card recommends;
- `Uri` resolves `%2e%2e`, so the relay's `..` string check was bypassable (proved by a test);
- `docker/scripts` and workflows: `inputs.image_tag` reached a root shell; archives were created with the runner's uid; no lockfiles.

Decisions:
- Profiles are a curated table with source and date, not scraped from Hugging Face: flags end on a Docker command line, and the Hub does not publish them in a machine-readable form. Unknown models and runtimes get nothing. SGLang's Qwen tool-parser name changed between versions, so it is deliberately absent.
- Verification is on demand and not persisted (no migration); it reports `inconclusive` when a request works but proves nothing, instead of guessing.
- Error code changes are visible to clients (`404 model_not_found`, `503 model_not_running`).

Validation (local): backend 593/593, Vitest 68/68, Playwright functional 54/54 and visual 51/51 (9 baselines regenerated in the Playwright container, reviewed by eye; the dev server cannot start here because the host exhausted inotify watchers, so a static build was served), `npm ci` verified on both projects, release bundle built and its ownership inspected (0/0).

Not verified: GitHub Actions for this source, the streaming/idle-timeout paths under a real stalled node (unit-tested configuration only), a real Muse Glimmer start on the Spark with the profile, and that a vLLM image on the target accepts the Qwen3 parsers (a startup failure now explains itself).

## 2026-11-13 — Uninstalled models returning, sidebar scroll, update notification (source; CI pending)

Trigger (real Admin screenshot, v0.2.66): uninstalling models, then refreshing, brought them back; the left navigation did not scroll until the right side had been scrolled to the end; updating the gateway still required an SSH session.

Root causes found by reading the code, not by guessing:
- `finalize` (`NodeModelManagementEndpoints`) trusted a completed Agent install job. `ResolveVerifiedCompletedState` falls back to a `stopped` state built from `job.Result`, so a job whose installation was already uninstalled still registered a deployment. The background worker already guarded this with `CanReconcileJob`, but skips `custom` models; the browser effect in `ModelHardwareExperience` does not, and it re-finalizes every completed job missing from the overview each 2.5 s (the in-memory dedupe set resets on every page load, hence "when I refresh"). Fix: refuse with 409 when the installation is no longer in the Agent inventory (`IsInstallationOnAgent`), and keep the dedupe key on that specific error.
- `styles.css` ("October workspace refresh") made the sidebar `position:sticky; height:auto; overflow:visible`, so a menu taller than the window could only be reached at the end of the page. Now `height:100dvh; overflow-y:auto`.
- The self-update feature already existed (Release notes page, Update Agent, ASAP/nightly policies) but nothing announced a new version. Added `UpdateBanner` (polls `/api/admin/updates` every 60 s, 5 s while a job runs; the backend caches GitHub), a nav badge, post-update reload prompt and an actionable message when the host Update Agent is down.

Validation (local): backend 453/453, Vitest 59/59, Playwright functional 48/48 plus the new `shell-layout` spec (run against a static build because the host hit the inotify watcher limit; the visual project could not be run locally for the same reason), `tsc -b` clean. Sidebar/banner checked in a real Chromium screenshot at 560 px height.

Not verified: GitHub Actions for this source (incl. the visual baselines), the uninstall fix against the real Spark, and that the production host actually runs the Update Agent. If the banner shows "update agent not reachable", run `sudo llmproxyctl update` once on the host. The Agent still keeps completed install jobs after uninstall (harmless now, but they clutter the Jobs tab); purging them on uninstall is a possible follow-up.

## 2026-11-13 — Browser access (CORS) per API key and site-wide (source; CI pending)

Trigger: a web app (`https://ghostwriting.ws`) calling `/v1/models` with its key was blocked by the browser: no `Access-Control-Allow-Origin`, and the preflight (`OPTIONS`, no key) had no answer.

Design: a preflight cannot identify the key, so it is allowed when the origin is in the site-wide list or in the list of any enabled key; the real request is then checked against the authenticated key (enforcement in `InferenceApiKeyMiddleware`, headers via `OnStarting` so SSE is covered). Per-key origins ride on `ApiCredentialSnapshot`, hence the existing outbox/Redis/in-memory path; the site-wide singleton is cached in `CorsPolicyState` and refreshed from PostgreSQL every 20 s so replicas converge without a per-request query. A key without a list stays unrestricted; a key with a list is restricted for browsers only.

Bug found by the real-gateway smoke test, not by unit tests: both credential save interceptors publish a snapshot only for an explicit property list, so changing only the origins did not refresh the runtime cache. `AllowedOriginsText` was added to both lists and an EF in-memory regression test covers it.

Validation (local): backend 452/452, Vitest 50/50, Playwright functional 48/48 and visual 51/51 (credentials/help baselines updated), `cors_smoke.sh` passed against a freshly built gateway + PostgreSQL. Not verified: a real browser against the public hostname/Cloudflare, multi-replica convergence.

## 2026-11-13 — Hugging Face repository inspector for custom installs (source; CI pending)

Request: pasting `meta-models/Muse-Glimmer-30B` showed nothing about quantizations; the GGUF selector only appeared after switching to llama.cpp, and that repository has no GGUF at all.

Design: Hugging Face exposes everything needed on public endpoints. `GET /api/models/{id}?blobs=true` returns tags, config summary, `safetensors.{parameters,total}`, `gguf.{total,architecture,context_length}` and file sizes; `config.json` (via `/resolve/main/`) gives the context window and `quantization_config`; `GET /api/models?filter=base_model:quantized:{id}&sort=downloads` lists community quantized builds (verified against `Qwen/Qwen3-8B`). The gateway does the reads (cache 10 min, validated id, fixed hosts, 512 KiB cap) so no browser CORS or token handling is involved.

Memory estimates are deliberately not computed: weights size is shown, but KV-cache/runtime overhead on unified-memory GB10 hardware is unverified, so fit remains a benchmark question.

Validation (local): backend 406/406, Vitest 50/50, Playwright functional 42/42 and visual 51/51 (new baseline `hf-repository-inspector.png`). Playwright attached to an unrelated Vite preview on port 4173 (another project), which produced misleading failures; `LLMPROXY_E2E_PORT` and a `/admin/` readiness URL now prevent that. Not verified: the inspector against the live Hub for the real target repository.

## 2026-11-12 — Guided Hugging Face access for gated models (source; CI pending)

Trigger: with the pinned GGUF download the real Spark showed `Hugging Face requires authentication for 'meta/muse-glimmer' (HTTP 401)`. The error was correct but fixing it needed SSH and `/etc/llmproxy/node-agent.env`.

Decision: the token is a per-server Agent credential, not gateway state. Admin -> gateway (`AdminWrite`) -> Agent over the authenticated management channel; the Agent verifies it (`whoami-v2`), stores it owner-only and never returns it. The gateway keeps nothing, so there is no new key to recover. Env `HF_TOKEN` remains a fallback.

Scope: GGUF downloader and the model-prefetch container of every other runtime; never runtime containers (model code could read it). The relay allowlist needed `GET|PUT|DELETE /v1/settings/huggingface`; without it outbound-paired servers (the Spark) would have failed with `Management path not allowed`.

Validation (local): backend 386/386 (new `HuggingFaceCredentialStoreTests`), Vitest 44/44, Playwright functional 40/40 and visual 50/50 (new baseline `gated-hugging-face-card.png`). Not verified: a real gated download on the Spark, `whoami-v2` against huggingface.co, relay allowlist on a real outbound tunnel. Local runs under memory pressure showed load-related Playwright flakiness; `--workers=2` was stable.

## 2026-11-12 — llama.cpp empty model path, pinned GGUF downloads, Admin consolidation and Playwright visual suite (source; CI pending)

Incident: installing a custom GGUF model produced `llama_model_load_from_file_impl: exactly one out metadata, path_model, and file must be defined` / `failed to load model ''`, with no identifiable root exception.

Verified against llama.cpp master: `--hf-repo` resolution returns an empty plan (no exception) when the Hub listing fails with no cache or no GGUF matches the tag; the server then loads `''`. Recent llama.cpp also uses the HF hub cache layout, so the previous `/root/.cache/llama.cpp` mount did not persist downloads.

Changes: `GgufFileSelector` + `GgufModelStore` (install-time selection, hub-layout cache, resume, SHA-256, `--model <local path>`, lazy preparation for legacy installs), llama.cpp patterns and hints in `DockerStartupDiagnostics`, gateway-side repository pre-check and richer GGUF variant parsing, Admin model cards with a structured startup diagnosis, one *Models* workspace, `theme.css` design layer, EN/IT strings, Playwright `visual` project + CI job, live Admin smoke in the CI integration job.

Validation (local): backend unit tests 368/368 in the `mcr.microsoft.com/dotnet/sdk:10.0` container (`-p:NuGetAudit=false` because `NU1900` fails the build when `api.nuget.org` is unreachable; CI keeps the audit), benchmark-harness tests pass, Vitest 39/39, Playwright functional suite plus 49 visual tests (31 pixel baselines, stable across repeated runs in `mcr.microsoft.com/playwright:v1.65.0-noble`), `tsc -b` clean, live Admin smoke 22/22 twice against a local Compose stack (real gateway + PostgreSQL, no mocks).

Not verified: GitHub Actions for this source, a real gated-repository download, a real llama.cpp container on DGX Spark/ARM64, real browser rendering on other platforms (baselines are container-rendered only).

Next: push, obtain green CI + the new `visual` job, then install the resulting release on the Spark and retry the failing GGUF; set `NodeAgent__HuggingFaceToken` if the repository is gated.
## Unreleased — Explain vLLM worker root exceptions after failed startup (2026-10-25)

- Docker GPU model startup failure reads a bounded 600-line Docker log before container cleanup, surfaces the original CUDA/ValueError/OutOfMemoryError/ImportError before the generic EngineCore initialization traceback, and retains an abbreviated last-lines excerpt.
- Save the latest bounded, token-redacted postmortem on the inference host under `/var/lib/llmproxy-node-agent/startup-logs/<installationId>.log` (actual directory obeys `NodeAgent:DataDirectory`); owner-only directory/file permissions on Linux, overwrite on each failed attempt.
- A generic vLLM `Engine core initialization failed` does **not** establish the root cause. Previous Spark incident showed insufficient available CUDA/unified memory, but current failure must be diagnosed from its own earlier log lines.
- Never retry a large GPU model automatically after the Spark's thermal/power shutdown. Verify hardware thermals and competing memory consumers first.


## 2026-10-25 — Surface stalled Agent upgrade with missing heartbeat (source; CI pending)

Real Spark fleet screenshot: Node remains `Draining`, Agent reported offline and old installed v0.2.57, requested v0.2.59, stage `updating`, tunnel has no owner. Verified that release 0.2.59 and ARM64 Agent asset are actually published. Updater status/heartbeat cannot be determined from the screenshot alone: inspect systemd `llmproxy-node-agent-update`, Node Agent service and `/var/lib/llmproxy-node-agent/update-status.json` locally on Spark. A successful 101 WebSocket from earlier is not proof of current connectivity.

The durable upgrade worker previously waited indefinitely in `updating` on absent heartbeats. It now marks `needs_attention` after >=12 minutes elapsed and >3 minutes without an Agent heartbeat, preserving the routing drain and never touching Docker containers. Any later verified heartbeat and healthy runtimes can still automatically complete the upgrade. Fleet UI provides local diagnostic commands and allows safe manual exit only with explicit acknowledgement, disabling model routing. No automatic unsafe GPU restarts or pairings.


## 2026-10-23 — Automatic safe Node Agent upgrade with inference routing drain (CI pending)

Admin → Infrastructure → Fleet & access → Update Agent no longer rejects the upgrade with HTTP 409 when a managed model has active routing. The Agent service can be replaced without stopping its Docker inference containers: stopping/restarting models would reload GPU memory and increase thermal risk (especially on DGX Spark). The update request uses the existing distributed node maintenance coordinator to block new inference, persists `Draining` on the physical node and a target+stage marker in PostgreSQL, and returns promptly. A durable gateway worker waits for all previously admitted requests to complete, then writes `DesiredAgentVersion` (only after drain), letting the old Node Agent trigger the existing detached, checksum-verified systemd updater. The worker waits for an authenticated fresh heartbeat proving either target version AND successful local version healthcheck or update failure/rollback. It verifies the Agent management `/health` identity, the installed model inventory, and real `/health` of every still-enabled Agent-managed runtime before reopening the node's routing. No Docker model is automatically stopped, started or retried. On failed verification the node stays Draining/blocked and Admin displays `needs_attention`; on a successful binary rollback, routing can be restored after the same checks. Durable stage `releasing` retries cleanup of Redis admission blocks across gateway restarts. Only the exact existing enabled deployments become route-eligible again; previously disabled deployments remain disabled. Active external unmanaged services are not modified.

The update action now asks for clear confirmation and exposes drain/upgrade/verification progress. Safety decision: never automatically cold-restart a heavy GPU container after a hardware thermal shutdown; no assumption that an Agent update fixes hardware issues.

## 2026-10-23 — Detached persistent GPU model Start jobs and retained failure diagnostics (CI pending)

User observed that LFM2.5 `Start` ends with `Runtime startup cancelled; container cleanup requested`, a generic proxy HTTP 502 and no surviving Docker container logs. The old Admin route waited synchronously for GPU Docker startup and model `/health`; the Node Agent tied the operation to a request cancellation token propagated through Cloudflare/WebSocket, so a transient disconnect aborted model initialization and deleted its container.

- New Agent-local persistent `start-jobs.json`: enqueue with POST and poll with GET over short authenticated relay calls. Starting continues through a browser disconnect or lost relay. On Agent restart, previously queued/running jobs are marked `interrupted`, **never restarted automatically** (GPU safety).
- Gateway enqueue and list routes; Admin installed-model status shows queued/starting/completed/failed, recent Docker error excerpts, explicit cancellation and a separate `/health`-verified routing activation after a completed start.
- New Start and Cancel endpoints require `AdminWrite` when Entra is enabled; status lists retain `AdminRead`.
- Failed startup attempts collect a short token-redacted Docker log tail *before* removing failed containers. Distinguish explicit cancellation from health readiness timeout. Model weights remain cached.
- UI must never show `Model started and enabled` immediately when a background job is merely queued.
- Safety: this doesn't resolve the earlier physical DGX Spark heat/shutdown; do not start the heavy GPU model until cooling/power diagnosis is complete. Real Spark validation pending.

## 2026-10-23 — Wrong physical node health target with enabled external System One deployment (source, CI pending)

Real Admin screenshots: `spark-1d52-a97bbb9e` has four routing deployments, three disabled Agent-managed models on virtual ports 18000/18002/18005 and one **enabled unmanaged** `systemone` classifier at `http://10.0.0.2:8002`. Previously `NodeHealthMonitor` loaded only enabled *managed* runtime roots, then treated *any* enabled deployment as a reason to fall back to `node.BaseAddress`. Consequently, it queried stopped Qwen3 `/runtime/18000/health` instead of the live configured classifier, forcing `Unhealthy` even when the classifier might be working. Fix health selection to check all enabled deployment-specific runtime roots and their credentials, using the legacy node root only for unmanaged deployments without overrides. A managed deployment without an address reports missing runtime rather than checking another model's port. When no deployments are enabled, continue checking the physical Agent `/management/health`. Unit cases explicitly cover external System One, managed port, missing managed root and legacy fallback.

This does **not** fix the independently observed outbound WebSocket disconnections (~10 seconds). The external classifier's reachability from the Gateway and whether it implements `/health` must still be tested; if it is offline, an `Unhealthy` result can be genuine. Do not create/enable GPU serving to mask an unhealthy external classifier.

## 2026-10-23 — Test ~10 second outbound WebSocket closures with a 5-second keepalive (CI pending)

The deployed Spark Agent v0.2.53 repeatedly reaches the Gateway v0.2.54 (`101 Switching Protocols`) but two captured Kestrel sessions terminate without a WebSocket Close frame after 10.34/10.44 seconds. This is not an enrollment or authentication failure. Neither Kestrel logs nor empty cloudflared logs prove whether the client, Cloudflare edge, cloudflared, intermediary NAT, or an origin proxy closed the TCP connection. Both application sides previously sent Ping/Pong only every **20 seconds**, so a 10-second idle intermediary can kill an unused session before the first heartbeat. Move Gateway and Agent WebSocket keepalive interval to **5 seconds** while retaining **15-second Pong deadline**; test with a paired rollout of both binaries and confirm whether session uptime improves beyond 10 seconds. A hard lifetime cap will not be fixed by pings; use network/Cloudflare diagnostics if disconnect persists. Do not start any GPU model during tunnel acceptance after Spark's unexplained thermal/power shutdown.

## 2026-10-23 — Stop polling stopped Agent runtime and trace WebSocket disconnects (source; CI pending)

Live Spark/Gateway logs for 0.2.54 show the Gateway healthy, Redis/PG healthy, repeated outbound WebSocket starts and old `/runtime/18000/metrics` requests even though the Qwen3 managed deployment is disabled. Fixed legacy node-scoped vLLM metrics collection so it only polls enabled, non-Agent-managed deployments. The independent enabled-managed-deployment metrics collector continues observing real runtimes. Added Gateway WebSocket attach/replacement/disconnect diagnostics, including session uptime, close code and categorized error reason; do not log node secrets or inference messages. Respond to peer Close frames with a proper close handshake instead of unconditionally aborting. These changes improve observability but DO NOT prove the root reason for current tunnel drops; correlate with Cloudflare ingress logs, Agent reconnects and duplicate Agent PIDs.

## 2026-10-23 — Recovering Admin from Spark outbound Agent disconnects (source; CI pending)

Observed after Agent v0.2.53 upgrade: heartbeat shows Agent connected and tunnel ready, but the model overview falls back to cached inventory with `Agent connection lost`; routing remains disabled and the legacy physical node's `BaseAddress` points to stopped Qwen3 at `/runtime/18000`. These signals measure different things; a heartbeat is not proof that the management request relay succeeded.

- The Admin node connection test selects a current enabled deployment runtime, or the **management Agent /health** when none is enabled; it never probes an old stopped model as proof that the Agent is unavailable. Result explicitly declares `probeMode: agent|inference`; inference endpoints are not advertised when no inference is active.
- Read-only GET relay requests retry briefly across WebSocket/Redis owner handoffs, while POST/PUT/DELETE cannot be replayed automatically. Cross-replica owner lease refresh is shorter, and relay GETs fail with an actionable timeout rather than silently waiting 30 minutes. Truncated management JSON is reported as an Agent connection error rather than an unhandled 500.
- Admin does not automatically enable stopped models. This change does not imply the Spark hardware shutdown or original tunnel drop was resolved. NodeAgent and Gateway logs remain necessary for root-cause proof.

## 2026-10-23 — GPU crash-loop prevention and temperature start gate (source; CI and real hardware acceptance pending)

A DGX Spark experienced severe heat followed by an abrupt physical shutdown while a large vLLM model repeatedly failed to become healthy. Cause of shutdown is **unverified**: power supply, ventilation, CPU/board and firmware must still be investigated. Software safeguards are not hardware thermal protection.

- Managed GPU-serving Docker containers (vLLM/SGLang/AirLLM/Diffusers and CUDA llama.cpp) are launched with `--restart=no`; this prevents unbounded crash/restart loops and means **manual Admin Start after reboot**. CPU-only media containers keep the previous persistence policy.
- Agent background reconciliation removes `unless-stopped` restart policy from preexisting registered GPU containers without killing them; untracked Docker workloads are untouched.
- A failed or timed-out runtime start requests removal of its own managed container while preserving cached model weights. The Agent records an error and an explicit new Start is required.
- Before new GPU starts, the Agent checks NVIDIA GPU temperature. Default block threshold is **80 Celsius**, adjustable through `NodeAgent__GpuStartMaxTemperatureCelsius` (60–100). An unavailable sensor is reported as unknown; opt-in `NodeAgent__RequireGpuTemperatureSensor=true` rejects starts when thermal data are unavailable. The GPU sensor is **not** a CPU, PSU or enclosure sensor and the Agent does not autonomously shut down a running hot server. Hardware safety remains the operator's responsibility.
- Admin Memory & processes shows temperature, configured start threshold, sensor availability and explanation. Tests cover hot/unknown/cool telemetry and runtime classification.
- After a physical thermal event, inspect power, ventilation, firmware and logs before attempting a restart; never treat a successful model health request as proof of hardware health.

## 2026-10-22 — DGX Spark GPU process attribution follow-up

Actual Spark `nvidia-smi` identified a host PID `llama-server` reserving 58,119 MiB (~56.8 GiB), even though only the LFM2.5 vLLM and Laya Docker containers were running. Docker stats alone would hide this critical clue. Extend the on-demand read-only Agent resource snapshot with structured NVIDIA compute PID/name/memory query and classic process-table fallback, with PID and reported memory rendered in Admin. No external PID termination endpoint is exposed. On GB10/NVIDIA UMA, process-reported GPU memory overlaps with RAM and Docker memory and must never be double counted. Identifying the owning model/systemd service still requires host inspection.

## 2026-10-22 — Spark RAM diagnosis and verified Docker stop (source, CI + hardware acceptance pending)
Stop now checks real Docker state twice before declaring a managed model stopped. Admin also offers explicit audited force-stop restricted to its own registered containers. On-demand Memory & processes lists Docker cgroup RAM usage, managed/external ownership, and recently logged vLLM requested/free/shortfall (historical, not current headroom). No host process kill, automatic victim selection, GPU reset or cache deletion. DGX Spark uses unified CPU/GPU memory: Docker cgroup RSS is not GPU-resident memory, and other host processes/file cache are not attributed. Real Spark/Agent test and exact-head CI remain pending.

# Development log

## 2026-10-20 — Docker/PostgreSQL integration blocked by public ECR

The LFM2.5 revision passed backend unit tests, frontend/Playwright and Redis+OTEL+Grafana full stack, but integration was blocked before executing tests: `docker pull public.ecr.aws/docker/library/node:22-alpine` returned `toomanyrequests: Data limit exceeded` on all five attempts. The production Dockerfile defaults to `node:22-alpine` from Docker Hub and the full-stack job already pre-pulls that exact image successfully. Align integration prefetch with the Dockerfile and full-stack job. Retain all integration steps and the strict all-green release gate.


## 2026-10-20 — Python executable missing during Docker prefetch

The shared Hugging Face prefetch subprocess forced Docker `--entrypoint python`. Some vLLM/SGLang inference images ship only `python3`, causing `exec: "python": executable file not found in $PATH` before any model weights were downloaded. Switch the versioned Python 3 executable for supported managed prefetch images; keep HF cache reuse and the rest of the pipeline unchanged. Confirm actual host images still provide `python3` and `huggingface_hub` in end-to-end acceptance.


## 2026-10-20 — CI restore security gate

The first LFM2.5 CI attempt failed before compilation because NuGet audit treated known System.Security.Cryptography.Pkcs and System.Security.Cryptography.Xml 10.0.10 vulnerabilities as errors. Both advisories have 10.0.13 patched versions. Central transitive package pinning upgrades both without bypassing NuGet audit; rerun exact-head CI to verify restore and tests.


## 2026-10-20 — Liquid AI LFM2.5 and context presets (source; CI/hardware acceptance pending)

LFM2.5-24B-A2B is now curated in the official Liquid AI BF16, FP8 and Q4_K_M GGUF formats, with 131,072 native tokens. The checkpoints have their own LFM Open License 1.0 terms. This catalog addition does not guarantee that the configured vLLM, SGLang or llama.cpp Docker image already implements the new lfm2_moe architecture, FP8 kernels or structured OpenAI tools/reasoning parsers. Real-host tests must prove Chat, SSE, tool-call parsing, memory, long context and restart behaviour before production routing.

On Admin → Models & inference → Install & manage models, installation has explicit 8/16/32/64/128K context presets bounded by the model's published native context and a "Use maximum" shortcut. Installed models can be stopped, edited without re-downloading weights, and restarted to apply the new persisted maxModelLen. The initial 8192-token setting remains conservative. For custom checkpoints the 262144-token Agent policy limit is explicitly unverified as a native model limit. For vLLM and SGLang maxModelLen is per request; llama.cpp --ctx-size is the total context pool shared across slots. Longer context can increase KV cache significantly and reduce sustainable concurrency; catalog memory estimates are not sufficient evidence for 128K operation.

Official sources:
- https://huggingface.co/LiquidAI/LFM2.5-24B-A2B
- https://huggingface.co/LiquidAI/LFM2.5-24B-A2B-FP8
- https://huggingface.co/LiquidAI/LFM2.5-24B-A2B-GGUF


## 2026-10-13 — Combine default System One and one-click publish with current Admin UX

- Combined PR #39 default classifier selection, durable curated start-after-download and public API examples over the latest Admin UI changes without discarding capability columns or theme-aware scrolling.
- Existing PR CI passed; combined code requires fresh CI before a main merge. Physical Spark multimodal inference and packaging obligations remain tracked in #40.


## 2026-10-11 — Isolated OpenAI image/audio gateway surfaces

- Clarified Hugging Face stores some model weights; the serving runtime and System One transport are independent of where checkpoints originate.
- Implemented image generation, TTS and STT/translation OpenAI endpoint forwarding with separate modality model surfaces, safe per-node routing, rate and capacity governance, preserved binary audio streams and redacted metadata-only auditing.
- Published multi-modal API contract and realistic hardware-specific installation roadmap. The existing Laya, Chat, rate policy and Linux Agent installers were not altered; new image/audio engines must be served separately until their Agent runtimes are implemented.
- Added unit tests for validated model surfaces and bounded upload handling; CI and real Spark binary/model integration to be checked before release.

# Development log

## 2026-10-11 — Second Admin UX audit and responsive light/dark + EN/IT foundation

- User explicitly approved dropping obsolete UI aliases. Canonical task-first routes remain, with physical node and tab query selections.
- Implemented responsive mobile drawer, semantic theme tokens across Admin/user portal, system-preference default, persisted EN/IT and system/light/dark controls. Main navigation, Dashboard and System One flow are translated; other operational pages remain an open i18n migration, not represented as fully localized.
- Shared UI primitives now handle modal focus/escape/trap/restore and keyboard tab navigation. Viewport/table regression tests and a prioritized second UX audit recorded in `docs/admin-ux-ui-foundation.md`.
- Runtimes, model install protocol and gateway API contracts are not changed; Node Agent Laya installer remains a separate functional issue (#19).

# Development log

## 2026-10-11 — Admin experience audit and System One classifier workflow

- User could not find where to install System One models. Source audit found the current implementation is a typed `POST /v1/systemone` forwarder with separate logical model publication and deployment root configuration; it is **not** a managed downloadable runtime. The previous model page buried `Surface = SystemOne` inside a modal and allowed unsafe blind deploy-to-all for a classifier.
- Reorganized Admin into task-first model installation, published model/routing, dedicated System One setup, physical infrastructure, governance, metrics and platform groups. Added Dashboard quick actions, breadcrumb + intent descriptions, preserved browser/deep links and hardware identity on refresh.
- Implemented explicit System One connection workflow (new/existing alias, enabled physical node, required explicit runtime root, concurrent request limit) and registered classifier overview, with recovery messaging for partial creation and Playground guidance. Suppressed blind classifier deploy-to-all.
- Documented full route/content inventory and further needed System One **managed installer** work separately. No unsupported promise that downloading a Hugging Face checkpoint automatically implements a typed System One API.
- Added browser regression tests. Await CI before merge/release.

# Development log

## 2026-10-11 — Configurable context/output caps, profile edits, Hub discovery and revision checks

- Audit revealed AirLLM server.py max_tokens hardcoded at 256 and catalog AirLLM default context 8192; raised the curated native upper planning context to 32768 for text Qwen3. Added explicit per-install output cap 1–4096 (default remains 256) and shared prompt+completion context validation.
- Added persistent MaxOutputTokens on Agent registry and gateway install/finalization contracts, plus stopped-only edit endpoint and button. Retain cached weights and model identity on edited profiles; restart to apply. Changed UI remove to confirmed Uninstall, leaving shared HF cache intact.
- Added bounded HTTPS Hugging Face model discovery (trending/updated/downloads, public metadata, gated filtering) and manual review workflow. Track model cache commit hashes for fresh installs and compare with latest Hub SHA without silent upgrades.
- Added regression coverage; real Spark follow-up testing pending.

# Development log

## 2026-10-11 — Capability guidance for Qwen3-8B on AirLLM and other managed runtimes

- User showed a third-party model configuration asking for Tool calling, Streaming, Vision, Thinking and max input/output limits. Qwen3-8B supports tool use and thinking as checkpoint characteristics, but AirLLM's LLMProxy adapter has neither SSE nor structured tool calling nor validated structured thinking control.
- Added a conservative, runtime-aware capability resolver used in managed model catalog, running installations and installation dialog; report lists checkpoint-declared vs serving adapter-usable features, source and configured context/output limits.
- AirLLM explicit limits are context 8192 by default or configured MaxModelLen and max generated tokens 256. Qwen3 native context 32768 and optional 131072 with YaRN must not be confused with actual running AirLLM settings.
- Added copyable suggested client settings without enabling unverified toggles; unknown custom HF models are shown unknown pending validation. Test coverage included.

# Development log

## 2026-10-11 — AirLLM Docker running but gateway model routing disabled

- Real Spark screenshot showed `qwen3-8b-airllm` Agent status `Running`, deployment routing `Disabled`, hardware Fleet `No Runtime`. The Agent reports Running based on `docker inspect` container state, not actual model `/health` readiness; AirLLM may still be converting layers, have failed warmup or outlive a timed-out Start API request.
- Added admin `Check health & activate` for this specific mismatch; the gateway verifies the managed Agent installation ID and live `/health` response before enabling the corresponding deployment and updating the physical-node root. No container restart or model re-download.
- This does not imply GB10/Qwen3-8B AirLLM functional inference until runtime `/health` and Chat pass on the real Spark.

# Development log

## 2026-10-11 — Preserve physical model host identity in Admin URL

- Model lifecycle's selected `nodeId` previously lived only in local React state. The page/tab route was refresh-safe, but F5 could switch to the first discovered hardware node and show the wrong model installations.
- Added persistent URL `node=<node-id>` selection and popstate restoration, canonicalized default node after fleet load and surfaced explicit unavailable-hardware state for invalid/deleted deep links.
- Guarded async overview/polling results against old selected hosts; verified via two-node browser tests that F5 and history preserve hardware selection and Deploy models tab.

# Development log

## 2026-10-11 — Diagnose grey Install with FITS, repair Admin URLs

- Root cause: Catalog fit is based on cached last reported hardware, while installation requires live management Agent. Spark still reports Agent offline and tunnel unavailable.
- Added explicit blocked-install notice with Retry connection and per-node recovery link, without bypassing the safety check.
- Added native history routing for Admin sidebar, Infrastructure, Deploy models and other workspace tabs so F5 and back/forward preserve location, plus Playwright regression.
- Physical Spark recovery through server-specific v0.2.31 code remains pending.



## 2026-10-11 — Admin-managed per-node recovery instead of repeated expiring invitations

- Investigated real spark-1d52 failure: systemd Agent active, but repeated POST /api/agent-connection/enroll HTTP 401 means the Agent cannot find or use persisted pairing state and retries an expired/consumed invitation.
- Added persistent encrypted per-server recovery codes in PostgreSQL, audited reveal/rotation with privileged AdminWrite, and a distinct recover API that rotates the Agent's operational token on its existing node ID.
- Extended Agent settings, outbound worker, installer and public checksum-verified connect script with explicit recovery ID/token path; persist the replacement secret before clearing bootstrap values, preserve model/data directories and restart an already-running Linux Agent.
- Fleet UI now provides recover/repair command on each paired server and differentiates Agent connectivity from an undeployed inference runtime.
- Pending: PR CI, actual Spark repair/heartbeat/tunnel and subsequent reboot/update validation.


## 2026-10-10 — NVIDIA GB10 shared-memory inventory and AirLLM ARM64 build path

- Reproduced observed DGX Spark `NVIDIA GB10, [N/A], [N/A], 580.178.04` misclassification: Node Agent returned `gpus: []` despite functional driver/toolkit.
- Preserved unified-memory NVIDIA GPUs in the Agent inventory, added `nvidia-smi -L` fallback counting and optional CPU/GPU utilization/temperature/power samples.
- Recomputed gateway compatibility with a shared available-RAM budget and reserved host headroom, avoiding double-counted CPU/GPU memory; updated Admin counts, GPU indices and 15-second inventory refresh.
- Added AirLLM native ARM64 Dockerfile selection for Node Agent install jobs and experimental Qwen3-8B/32B entries alongside 4B/custom, plus regression tests and CI asset checks.
- Opened PR #10. Hardware-specific container compatibility, first-run layer conversion, non-streaming inference, model perf and concurrent-client behavior remain **real-host validation pending** (issue #11). No supported assertion that AirLLM has already run on GB10.


## 2026-10-10 — Public Agent binaries and installer on custom LLMProxy domain

- Added no-login public Linux Agent installer served by gateway origin, with allowlisted redirects for immutable x64/ARM64 releases and SHA-256.
- Pair wizard generates the install command from its real origin and offers independent `curl` binary download commands.
- Bootstrap uses domain-hosted version resolution, pinned archive and checksum redirects, then validates SHA-256 before installation.
- Verified persisted enrollment identity, invitation removal, systemd boot and automatic tunnel reconnect in source.


## 2026-10-09 — Explicit completion boundary

Completed in source: Admin-initiated benchmark queue/results/cancellation, paired Agent update scheduling and rollback/status, immutable pairing installer and direct/outbound WSS Agent management. Remaining: cross-replica Agent backplane (NOT present), Linux dependency automation for more distributions, real hardware and separated-network acceptance. Full CI must pass for a release; older v0.2.3 predates this work.


## 2026-10-09 — Agent update status in Admin — CI PENDING

- Detached updater now writes root-only running/succeeded/failed plus release version.
- Agent heartbeat publishes only validated state, and Admin shows the last known update outcome without SSH.


## 2026-10-09 — Immutable Node Agent bootstrap distribution — CI PENDING

- Bundled the one-command pairing helper as an immutable release asset rather than asking operators to execute the mutable repository main branch.
- Published an adjacent SHA-256 asset; each installer invocation also verifies the architecture-specific binary archive checksum.


## 2026-10-09 — Safe benchmark cancellation — CI PENDING

Added audit-logged Admin benchmark cancellation. Workers poll durable job state and cancel active inference requests. Cancelled jobs cannot accidentally apply stale capacity evidence even if a benchmark races completion.


## 2026-10-09 — Node Agent Admin-driven updates — CI PENDING

- Admin queues official newer immutable agent version against a paired node and audit-logs the change.
- Heartbeat carries desired version; the Agent schedules a detached, root-owned systemd transaction.
- New updater verifies published archive SHA-256, replaces the release binary tree, preserves enrollment credentials and model cache, and rolls back on unsuccessful service/HTTP startup.
- Switched admin image build base to Docker Official Node 22 mirrored on AWS Public ECR after repeated Docker Hub OAuth 504 CI failures.


## 2026-10-09 — Admin-run benchmark jobs — CI PENDING

- Removed manual CLI dependency for standard direct runtime sweeps by integrating the existing benchmark runner in API worker.
- Persisted jobs/reports and enforced uniqueness for in-progress jobs per deployment.
- Added Admin initiation, polling, SLO setting and per-concurrency results; recommendations remain advisory.
- Added crash-recovery timeout and use of stored upstream bearer only when required; no prompt bodies in reports.


## 2026-10-09 — Agent auto-pairing / reverse WSS relay — VALIDATION IN PROGRESS

- Added Admin Linux pairing wizard and one-use 30-minute invitations with per-Agent credentials, a 10-second heartbeat and inventory snapshots.
- Added checksum-verified Linux release installer that generates a local bearer and requires no subsequent manual edit for gateway pairing.
- Added Agent-initiated authenticated WebSocket tunnel and HTTP/SSE multiplexing for managed runtime and Agent management operations; local port/path allowlist prevents general remote shell behavior.
- Added provider-neutral virtual runtime routes handled by a named HttpClient delegate for OpenAI, health, model management and metrics calls.
- The Agent reports connected status independently from inference health. Only the gateway replica that owns a socket can currently forward requests; live cross-network acceptance pending.


## 2026-10-09 — Benchmark SSE terminal verification — IMPLEMENTED / VALIDATION PENDING

- Streaming benchmark runner no longer treats HTTP 200 plus partial SSE data as successful inference.
- Records incomplete streams and explicit Responses failures separately; a proper completion is required for success.
- Added Chat/Responses test fixtures simulating normal and prematurely terminated streams.


## 2026-10-09 — Admin alias and benchmark operator flow — IMPLEMENTED / VALIDATION PENDING

- Added UI controls for public model alias and explicit port on managed model install, enabling multi-profile routing within the same logical pool where provider model ID is identical.
- Added per-installed-deployment direct benchmark command, ready to copy, retaining the benchmark CLI's SLO checks and output evidence.
- No automatic concurrency ceiling increase; real-device benchmark acceptance remains required.


## 2026-10-09 — Per-deployment runtime metrics — IMPLEMENTED / VALIDATION PENDING

- Added a new metrics collector/tracker keyed by managed deployment ID, instead of mixing several runtime instances into the node-level vLLM tracker.
- Normalized supported vLLM, SGLang and llama.cpp Prometheus metrics; enabled llama.cpp `--metrics`.
- Exposed live running/queued/cache signals beside installed profiles in Infrastructure Admin, without changing routing or Redis admission behavior.
- Added format/invalid-data tests. Direct hardware verification still required.


## 2026-10-09 — Multi-instance managed inference profiles — IMPLEMENTED / VALIDATION PENDING

- Added identity-based idempotency for installations so distinct runtime profiles no longer conflict on catalog ID.
- Gateway now registers managed deployments by actual installation ID, not just node/model.
- Added PostgreSQL partial unique indexes preserving unmanaged node/model uniqueness and managed node/installation uniqueness, with guarded downgrade.
- Added focused tests and documented shared physical node admission. Hardware concurrency still requires benchmark evidence.


## 2026-10-09 — Capacity SLO evaluator — IMPLEMENTED / VALIDATION PENDING

- Prevented invalid concurrency tests with fewer request samples than target simultaneous slots.
- Added explicit TTFT/success/per-slot aggregate TPS proxy SLO flags and a minimum-sample evaluator in existing benchmark harness.
- Added provisional capacity recommendation and per-level rejection reasons to JSON/console evidence; no autonomous physical limit updates.
- Added focused unit coverage; hardware tests are still required before applying capacities.


## 2026-10-09 — Managed inference runtime profiles and GGUF pilot — IMPLEMENTED / VALIDATION PENDING

- Extended Node Agent to select vLLM or llama.cpp container/entrypoint and runtime-specific port/cache/flags without changing public OpenAI routing contracts.
- Added safe typed controls for sequence capacity, context, vLLM KV cache precision and CPU offload, with validation and recorded installation profiles.
- Added experimental ggml-org Qwen3 4B Q4_K_M GGUF catalog entry and official Qwen3 AWQ INT4 vLLM reference checkpoints, admin install modal and runtime/profile visibility.
- Added SGLang container launcher/profile as a third experimental runtime with a curated Qwen3 AWQ pilot checkpoint; no production-serving claim without hardware verification.
- Existing same-model installations reject conflicting profiles instead of silently ignoring requested settings.
- Added targeted unit tests and operator documentation. CI/hardware validation pending; no 12-user throughput claim.


## 2026-10-08 — Streaming Request Audit JSON reconstruction — IMPLEMENTED / VALIDATION IN PROGRESS

- Replaced unbounded raw SSE byte accumulation with a request-scoped incremental assembler that stores a compact JSON response (Chat Completions and Responses).
- Preserves downstream SSE verbatim; restores tool arguments, text, usage and event/termination metadata; categorizes completed, cancelled, interrupted and incomplete outputs.
- Saves the part already received if a client disconnects or an upstream stream fails, including distinct lease-loss and upstream failure reasons.
- Bounds audit memory/output and marks truncated content; streaming/non-streaming payloads continue to be encrypted in PostgreSQL under existing access/retention rules.
- Added readable/JSON tabs and stream details in the shared Request Audit modal (admin and normal-user portal).
- Intentionally no migration or compatibility parser for old raw SSE content: product is pre-production.
- Added backend unit tests for UTF-8 fragmentation, chat/tool calls, Responses partial/full, cancellation, interruption, truncation and downstream forwarding, plus frontend modal coverage.
- Validation pending exact-head CI and integration evidence.


## 2026-10-04 — Request audit visibility and long retention — IMPLEMENTED / VALIDATION IN PROGRESS

Expanded the existing encrypted full-body content-log subsystem into an explicit **Request Audit** product surface.

Implemented:

- Admin navigation now separates **Request Audit** (inference request/response payloads) from **Administrative Audit** (configuration and sensitive-control actions).
- Admin Request Audit uses a server-side paginated query with filters for user owner, API credential, logical model, surface, HTTP success/error, exact request ID and time range.
- exact request/response detail remains decrypted only on demand and returned with `Cache-Control: no-store`.
- admitted Entra users can list and inspect request-audit payloads through `/api/me/content-logs*`, but only when the row is linked to a personal API credential owned by the same stable `tid + oid`.
- organization/shared credentials and other users' payloads are excluded from self-service; direct non-owned detail lookup returns not found.
- **My dashboard** now exposes **My request audit** with credential/model/surface/status filters and exact-body inspection.
- administrator retention bounds changed from 10-180 days to 10-4015 days (11 x 365), retaining the existing 30-day default and four-hour cleanup cadence.
- frontend/backend integration fixtures and focused security/retention/identity documentation were updated for the new contract.

Security invariants remain unchanged for secrets: request headers, Authorization values, plaintext API keys and upstream bearer credentials are not persisted in the request-audit store; ordinary metrics/audit/OTEL remain metadata-only.

Validation is still required on the exact resulting main SHA. Do not mark this increment DONE until backend, frontend/Vitest, Playwright, Docker/PostgreSQL and distributed Full Stack CI are green.

## 2026-10-03 — Administrator scheduled/self-service updates — DONE / VALIDATED

Added a release-aware control-plane update path designed to survive replacement of the LlmProxy gateway container.

Implemented:

- **Release Notes & Updates** now shows the installed distribution version and discovers later stable immutable GitHub Releases;
- each new release publishes a checksum-covered `llmproxy-update-plan.json` describing a `standard` or `custom` update procedure, restart requirements and the operator-visible command;
- custom host migrations are constrained to the immutable bundle's fixed `distribution/update.sh` entry point; neither the browser nor the Admin API accepts arbitrary shell commands;
- AdminWrite users can run **Update now**, schedule an exact future update, cancel pending work and inspect recent update outcomes;
- the bearer-authenticated **LlmProxy Update Agent** is installed as a systemd service on the Linux control-plane host, outside Docker, and persists scheduling state under `/var/lib/llmproxy-update-agent`;
- the agent replaces its own binary atomically during an upgrade, records the final job outcome, then schedules a self-restart so later updates use the newly installed updater;
- target-version selection expands to an ordered chain of every intervening published stable release, so a custom migration attached to an intermediate version cannot be skipped;
- manual `llmproxyctl update VERSION` and Admin-triggered updates both use the target release's update-plan contract;
- the release workflow publishes the update-plan asset and embeds self-contained x86_64 + ARM64 Update Agent binaries in the Linux operator bundle.

Security/reliability boundary:

- the Update Agent listens on the Docker bridge address and requires a generated bearer stored only in protected host configuration;
- the Admin API accepts only published stable versions newer than the running version;
- update execution uses argument lists and fixed bundle entry points rather than user-supplied shell text;
- gateway/container restart does not terminate the host update worker;
- PostgreSQL/Redis/observability volumes and `/opt/llmproxy/.env` remain governed by the existing installer/update preservation contract.

Focused contract: `docs/update-management.md`.

Validation evidence:

```text
validated feature head         301bb179c6b848dd245f30c185b923b09491792c
PR #5 CI                       37138750752 SUCCESS
Backend build/unit             SUCCESS
Frontend build/Vitest          SUCCESS
Playwright E2E                 SUCCESS
Docker/PostgreSQL integration  SUCCESS
Redis/OTEL/Grafana full stack  SUCCESS
```

The final documentation-status commit must itself re-pass CI before merge. A green `main` CI is still required by the automatic immutable release gate before the new distribution version is published.

## 2026-10-03 — Configurable end-user provisioning and suspension — CANDIDATE

Extended the Entra personal-key model with a first-class `platform_users` registry and administrator-controlled admission policy.

Implemented:

- persisted singleton provisioning mode, default `manual`, with `automatic` first-login registration as an administrator-selectable alternative;
- stable normal-user identity keyed by Entra `tid + oid`; email/principal/display name remain mutable metadata;
- startup migration of pre-existing personal-key owners into the registry;
- `SelfService` authorization now requires successful Entra authentication plus an enabled platform-user record; full administrators bypass the normal-user registry;
- Admin **Users & Access** UI/API for mode changes, manual registration, inventory, 30-day request counts, personal-key counts and enable/disable;
- disable revokes all active personal API keys for the user as part of the same control-plane operation, so both portal and personal-key inference access are blocked;
- re-enable restores portal admission but deliberately leaves revoked keys revoked;
- `/api/me/requests` and **My dashboard** recent-call visibility;
- focused GitHub Copilot attribution documentation: a shared custom-model/BYOK API key is reliable workload/credential identity, not a documented individual developer identity signal.

Public GitHub documentation was reviewed for the custom-model/BYOK and Copilot usage-metrics contracts. The design does not assume undocumented provider-facing user headers. Per-user GitHub metrics may be used later for aggregate adoption reporting, while deterministic request-time LlmProxy attribution requires per-user credentials or a trusted signed identity assertion.

Validation is pending on the exact feature head. Do not promote/release this increment until backend, frontend/Playwright, Docker/PostgreSQL and distributed Full Stack CI are green.

## 2026-10-03 — Administrator observability, testing and in-app documentation — DONE / VALIDATED

Implemented the operator-facing visibility requested for the current LlmProxy control plane on `feature/admin-observability-docs` / PR #1.

Product behavior:

- newly created/rotated client API keys retain their HMAC authentication material and additionally store a purpose-bound AES-GCM recovery copy derived from the deployment API-key pepper;
- `LlmProxy.Admin` and configured super admins can reveal/copy recoverable keys later; reveal responses are no-store and each reveal writes safe audit metadata without the secret;
- pre-feature keys remain cryptographically non-recoverable from HMAC and show **Rotate once**; the configured bootstrap key can be backfilled when its original secret is still supplied at startup;
- Chat Completions, Responses and System One requests are captured at the gateway boundary and persisted only as encrypted request/response ciphertext;
- content-log APIs require `AdminWrite`, excluding `LlmProxy.Reader`;
- full-body retention defaults to 30 days, is configurable from 10 through 180 days, and cleanup runs at startup then every four hours;
- Admin Content Logs polls every two seconds and exposes exact request/response bodies plus correlated routing/TTFT/token metadata where request metrics exist;
- Admin Playground can execute a real logical-model chat through production routing/capacity admission and send editable JSON directly to the configured System One classifier;
- Help & Endpoints documents Models, Chat Completions, Responses and System One usage plus authentication/routing/capacity/rate-limit/observability semantics;
- every principal UI screen now has a closed-by-default contextual documentation accordion.

Security decision:

- ordinary request metrics, audit and OTEL remain metadata-only;
- full prompt/source/output persistence is allowed only inside the dedicated encrypted administrator content-log store under bounded retention;
- request headers, client API keys and upstream bearer tokens are never copied into content logs;
- the API-key pepper is now also a decryption/recovery dependency and must remain backed up outside PostgreSQL.

Validation evidence:

```text
validated feature head         6641739bd80f7eaf2b8a92594a5a75541c82546d
PR #1 CI                       37073147425 SUCCESS
Backend build/unit             SUCCESS
Frontend build/Vitest          SUCCESS
Playwright E2E                 SUCCESS
Docker/PostgreSQL integration  SUCCESS
Redis/OTEL/Grafana full stack  SUCCESS
```

The backend integration smoke proves both requested diagnostic flows: a System One classifier call reaches the classifier mock and returns the expected decision payload, while a model-chat diagnostic traverses normal logical-model routing/capacity and reaches the selected inference mock. The same smoke verifies administrator recovery of the encrypted bootstrap API key, encrypted exact-body content logging and the 10-180 day retention contract.

An earlier feature run exposed two test-fixture gaps (the new `/api/admin/session` mock and one strict Playwright locator); both were corrected before the green exact-head run above. The final documentation-status commit must itself re-pass CI before merge. A green main CI is still required by the automatic immutable release gate.


## 2026-09-21 — Aggregate Entra user request quotas / 0.2.0-preview.7 — VALIDATED

Extended preview.6 personal-key ownership with aggregate request-count governance across every personal API key owned by the same stable Entra `tid + oid`.

Architecture:

- added persisted `UserRateLimitPolicy` with optional logical-model scope;
- reused the existing transactional RatePolicy outbox channel so PostgreSQL remains authoritative, Redis remains shared L2 and local RAM remains request-path L1;
- changed request-rate counter acquisition to accept all applicable policies atomically;
- enforced `user policy AND credential policy` without consuming either counter when one applicable policy rejects;
- extended Redis fixed-window admission with one Lua transaction spanning the user and credential counters;
- kept output-token budgets credential/model scoped and left monetary/spend budgets intentionally undefined until a pricing/chargeback model exists;
- added Admin CRUD/UI for user request limits and read-only `/api/me/rate-limits` + personal-portal visibility;
- extended PostgreSQL governance smoke for two keys sharing one Entra identity and restart republish;
- extended the existing two-gateway Redis smoke to prove one shared aggregate user counter across replicas.

The first validation attempt caught three test-harness issues before promotion: xUnit analyzer violations in the new async tests, missing Vitest API mocks/ambiguous labels after adding the second quota form, and a transient runtime-sync/outbox convergence race. Those were corrected without changing quota semantics.

Final validation:

```text
version                 0.2.0-preview.7
runtime source          df3ecf7cb4ab6a6ff99fa6ea21b1169c44f15a38
CI                      35592623906 SUCCESS
Full Stack              35592624282 SUCCESS
Publish GHCR            35593081824 SUCCESS
image alias             sha-df3ecf7
image digest            sha256:de82c1b7fa29b6d0b7104b1e5960316b6eeea81cf85a9d23c4fcc53ac2ae4d99
attestation manifest    sha256:0da97b9a569aa974e9d77b5dd18d62082cde063fbf87221a908dc70d84fe60b8
SBOM predicate          https://spdx.dev/Document
provenance predicate    https://slsa.dev/provenance/v1
release artifact        10635322261
artifact digest         sha256:d0884b5f48e2ecf00f55a0e52d153131b827f880f41306b89b9a31e8cd93e51b
```

CI proves .NET/unit/frontend/Playwright plus Docker/PostgreSQL governance, restart republish, retention and restore regressives. Full Stack proves transactional outbox recovery and one Redis user request counter shared across two gateway replicas in addition to the existing distributed token-budget, credential-rotation and safe-maintenance proofs.

## 2026-09-21 — Entra-owned personal API keys / 0.2.0-preview.6 — VALIDATED

Implemented the Entra identity/API-key requirement by extending the existing credential and governance model rather than replacing it.

Architecture:

- retained administrator-created **service credentials** for shared/unattended integrations;
- added **personal credentials** permanently bound to stable Entra `tid + oid`;
- added `LlmProxy.User` alongside `LlmProxy.Admin` and `LlmProxy.Reader`;
- added `/api/me` self-service for identity, personal-key list/create/rotate/revoke and own usage;
- added `/admin/me` React self-service UI that does not call administrative APIs;
- added administrator identity inventory under `/api/admin/identity`;
- kept durable request attribution on `ApiCredentialId`, resolving personal-user ownership through the credential instead of duplicating user PII in request rows;
- carried optional owner identity through the local/Redis runtime credential snapshot while preserving compatibility with existing unowned service credentials;
- kept raw secrets one-time-only and HMAC/pepper-backed.

Existing request-rate and output-token policies remain credential/model scoped and therefore apply to personal keys. Aggregated per-user quotas across multiple keys are intentionally not claimed yet because they require explicit precedence/distributed-counter semantics. Monetary/spend budgets are also not implemented because an on-prem vLLM deployment has no authoritative currency cost without an explicit pricing/chargeback model.

The first implementation CI caught two compatibility/test issues before promotion: an E2E strict-selector/text regression and required new owner parameters on the credential snapshot. The UI test was stabilized and owner snapshot fields were made optional-null, preserving existing service-key/test/runtime payload compatibility and rolling-upgrade behavior.

Final validation:

```text
version                 0.2.0-preview.6
runtime source          7da5682f043eeb7e0d0b684eabb0ab6a6b659b35
CI                      35569885810 SUCCESS
Full Stack              35569885843 SUCCESS
Publish GHCR            35570238079 SUCCESS
image alias             sha-7da5682
image digest            sha256:c28c60e004496ae0d3949f616b36cf4ba67ed523f8567218e904bd80730f5a81
attestation manifest    sha256:1530fd684b90668743974ce3d00f8cdd49ca4116d8126619f9e768648e42642a
SBOM predicate          https://spdx.dev/Document
provenance predicate    https://slsa.dev/provenance/v1
release artifact        10625781303
artifact digest         sha256:6ac1a5ebdceaae1e77108a1631f83ac993b997fd01d1fbc6a163f7b4cb7593b7
```

CI includes backend/unit/frontend/Playwright, PostgreSQL migration/integration, governance/rate-limit, outage, retention and restore smokes. Full Stack proves transactional outbox recovery, distributed output-token governance, cross-replica credential rotation and safe maintenance after the credential snapshot extension.

Real Entra tenant acceptance remains external: create/assign Admin/User/Reader app roles, verify browser login, create a personal key through `/admin/me`, call `/v1/*` with it and confirm administrator/own-usage attribution.

Chronological engineering trace for LlmProxy. Canonical current state and resume point live in `docs/project-status.md`; product-visible release history lives in `CHANGELOG.md` and `/admin/releases`.

## 2026-09-09 — Repository, gateway and multi-DGX foundation

Created the .NET 10 layered solution, React/TypeScript Admin, PostgreSQL persistence, Docker/GitHub Actions foundations, logical models, DGX nodes/deployments, `/v1/models`, Chat Completions + SSE and Responses compatibility. Added bearer credentials, Entra administration plumbing, health hysteresis, audit, routing strategies, pre-response-only failover, metadata-only request metrics and vLLM signals.

## 2026-09-09 — Repository-first handover discipline

Introduced root `AGENTS.md` and the rule that meaningful increments update focused docs, project status, development log and roadmap with actual validation evidence.

## 2026-09-10 — DGX/DCGM telemetry + benchmark harness — VALIDATED

```text
telemetry checkpoint 6c238a095273843e713a72fb2e26b2c7c434fc62
benchmark checkpoint 49e7932f14118be403eec042a1393946143776ae
```

Architecture decision: NVIDIA PAIR was evaluated; project owner chose custom LlmProxy + vLLM.

## 2026-09-13 — Capacity Profiles + physical-node admission — VALIDATED

Added persisted benchmark-derived Capacity Profiles and aggregate physical-node concurrency admission.

```text
600ad42cc53ad1e97a259819654ca5cf5480e1db
```

## 2026-09-14 — Caller governance + Usage Groups — VALIDATED

Implemented persisted Usage Groups, request-time group snapshots, credential/model request-rate policies, governance audit and usage reporting/UI.

```text
commit 798f0a460dcc4f89b17e2ce89df66f511d324241
CI     34859931084 SUCCESS
```

## 2026-09-14 — Inference configuration hot path — VALIDATED

Removed synchronous SQL configuration lookups from ordinary inference. Credentials, nodes/models/deployments and caller policies are hydrated at startup and maintained in runtime L1. PostgreSQL-outage smoke proves published configuration remains usable.

```text
credential cache 1f607c8433fe2ca08a1c243b68d87587204f35ee / CI 34860662747
route catalog     42c44753cd00d679a81bf065f410b7a497cdc000 / CI 34871542047
```

## 2026-09-15 — Redis L2 + observability + distributed coordination — VALIDATED

Promoted Redis to shared runtime/coordination L2 while preserving local L1 and PostgreSQL authority. Added OTEL Collector, Tempo, Loki, Prometheus and Grafana; then shared request-rate counters, distributed capacity leases and active lease-loss cancellation.

```text
CI         34961566507 SUCCESS
Full Stack 34961566463 SUCCESS
```

## 2026-09-15 — Transactional runtime-state outbox — VALIDATED

Runtime Node/Model/Deployment/Credential/RatePolicy mutations write an outbox row in the same PostgreSQL transaction. A globally serialized advisory-lock worker publishes ordered Redis state, retries failures and marks rows processed only after acknowledged publication.

```text
implementation 9c6289ef172bed0502068df112b6e6aec4ee8521
CI             34968324786 SUCCESS
Full Stack     34968114492 SUCCESS
```

Later diagnostics/retention proof: CI `34976465066`, Full Stack `34976465149`.

## 2026-09-15 — Output-token budget V1 — VALIDATED

Added shared credential/model output-token budgets with pre-inference reservation, Chat/Responses cap injection, known-usage refund and conservative uncertain-usage charging. Redis coordination is fail closed.

```text
runtime proof 887ebfac98389c0115eaf9c102a60133ede745ff
CI            34987407172 SUCCESS
Full Stack    34987407169 SUCCESS
Admin UI      426c545e841865406615998ca50b28a45c40e6f4 / CI 34988084106 SUCCESS
```

## 2026-09-15 — Credential rotation — VALIDATED

Implemented in-place hard-cutover rotation preserving credential identity/group/policy/history linkage and returning the replacement secret once.

```text
commit     628fbc15dc2c963db802f9f2d9aca4b324225c99
CI         34996328467 SUCCESS
Full Stack 34996328588 SUCCESS
```

## 2026-09-15 — PostgreSQL backup/restore — VALIDATED

Added Bash and PowerShell custom-format PostgreSQL backup/restore operators with SHA-256/non-secret metadata and destructive clean-target restore proof. Redis is rebuilt from PostgreSQL; `Authentication__ApiKeyPepper` remains an external recovery dependency.

```text
cross-platform 66d7a809936f0f21f330d84887c1bb6a4e536f97
CI             35018579785 SUCCESS
```

## 2026-09-15 — Safe model/runtime maintenance — VALIDATED

Implemented distributed maintenance drain/resume with pre-block admission, shared maintenance marker inside capacity admission, drain-to-zero, `/health` + `/v1/models` + one-token warm-up validation and deprecated unsafe legacy drain.

```text
CI         35021524018 SUCCESS
Full Stack 35021524019 SUCCESS
```

## 2026-09-16 — Product SemVer + release/build identity — VALIDATED

Formalized `0.1.0-preview.1`, `/api/admin/product`, `/admin/releases`, compiled/runtime version identity, source SHA/build date, OCI identity labels and main/tag container publication rules.

```text
SemVer final test fix  ee9ac0d17a95b68a79a464dc430e5c8427c9ded9 / CI 35063494349
release identity       c37479bb474d44f9e36726bebba74cdf38e5661e / CI 35064353402 / Publish 35064707488
```

## 2026-09-16 — Historical usage rollups / 0.2.0-preview.1 — VALIDATED

Added daily PostgreSQL usage rollups, raw 90-day vs rollup 730-day retention, complete-day transactional rollup-before-delete, advisory-lock serialization across replicas, idempotent cleanup and raw+rollup reporting without double counting.

```text
commit        5d66c7dcdae42955c6e26849aba84bed4787ff00
CI            35075387110 SUCCESS
Full Stack    35075387186 SUCCESS
Publish GHCR  35075788954 SUCCESS
```

## 2026-09-16 — OCI SBOM + SLSA provenance / 0.2.0-preview.2 — VALIDATED

Added Buildx SPDX SBOM and SLSA/BuildKit provenance, immutable digest capture and post-push OCI-native verification against GHCR. The first convenience-rendering verifier failed despite valid pushed attestations; it was fixed by following OCI attestation descriptors/predicate annotations instead of weakening validation.

```text
commit                d134603672f361474bac9ea330f3bd1a142b5dfa
CI                    35080118201 SUCCESS
Publish GHCR          35080565404 SUCCESS
image digest          sha256:cc26617a5860e126957da2d0e59c8cd8accd1cd3280576d991819ddc2001d880
attestation manifest  sha256:83457ab3eb69c4aac638874daed1f2cf396fa157001f2be9257e48d0d067253d
release artifact      10440082178
```

## 2026-09-16 — Source-validated publication / 0.2.0-preview.3 — VALIDATED

Added `validate-release-main-ci.sh`. Every publication now queries GitHub Actions before GHCR login and requires successful `CI` from a push to `main` on the exact source SHA; workflow-run publication also requires the API-selected CI run to be the triggering run. Exact tags additionally require tag/version match.

```text
commit                e9c8805e8473d3ad4df118d6a623ccef08723761
CI                    35083646699 SUCCESS
Publish GHCR          35084132389 SUCCESS
image digest          sha256:6a7d082ef05d86851926beaf876b933de0fab96255ec25f3ad5ee84a7ac414ec
attestation manifest  sha256:6d60bd6cb26cce447e403081ae1aa6129920f2716a0a1ccfb579b196054997a9
release artifact      10441770750
```

No real immutable Git tag/GitHub Release was created.

## 2026-09-16 — Consolidated Linux production deployment / 0.2.0-preview.4 — VALIDATED

Consolidated production deployment onto the Redis-enabled full stack. Added the canonical `docker/scripts/deploy.sh`, cross-distribution `docker/scripts/install-linux.sh`, production `.env` contract, optional Cloudflare profile, Entra-before-public validation, runtime-asset staging, `/healthz` + `/readyz` success gate and complete zero-to-running runbook.

```text
version               0.2.0-preview.4
final source          58a80a60c2f3a049b279be6bf9583ffa4c1cc088
CI                    35095161900 SUCCESS
Full Stack            35088765577 SUCCESS
Publish GHCR          35095620725 SUCCESS
image digest          sha256:12f6e615d3b5460247c9f0aec7081c8b98b1bf4264d86e30cbe890ad7bcfb40a
attestation manifest  sha256:cd92f248e73e58fca570a687ca0002d10cfc8e5b308e60ce31351454b4933b0b
release artifact      10445034650
artifact digest       sha256:cb2bf6b6d8d34a545c080b866866d7098cedbab66f66f475aa168caf6a93c977
```

Repository validation deliberately did not claim actual target-distro execution.

## 2026-09-16 — Production environment acceptance / 0.2.0-preview.5 — VALIDATED

Implemented `docker/scripts/environment-acceptance.sh` as the executable bridge from repository validation to physical-environment evidence.

The harness:

- records Linux distro/kernel/architecture plus Docker Engine and Compose v2 availability;
- probes direct VM -> DGX/vLLM `/health`, `/v1/models`, Chat and Responses, streaming and non-streaming;
- probes LlmProxy `/healthz`, `/readyz`, `/v1/models`, Chat and Responses, streaming and non-streaming;
- requires exact provider-model visibility directly and logical public-model visibility through the gateway;
- records status/content-type/TTFB/total-time metadata only;
- keeps synthetic requests and response bodies temporary;
- rejects evidence containing gateway/DGX bearer values;
- writes only `summary.md` + `checks.tsv`.

During current-vLLM compatibility review, canonical `/health` behavior was verified to permit an empty/bodyless HTTP 200 response. The initial harness incorrectly expected JSON and would have false-failed a standard healthy vLLM server. The implementation and CI mock were corrected to validate status only and explicitly exercise bodyless health.

Validated runtime/release evidence:

```text
version                0.2.0-preview.5
runtime source         723c47d919a59cf95e447c071ef377ab92a06498
CI                     35099356925 SUCCESS
Publish GHCR           35099987458 SUCCESS
image alias            sha-723c47d
image digest           sha256:7b24e16d264c78eb9c6affa8eadf207c756d883799c8e0503b128ef4004ac1fa
attestation manifest   sha256:b15e45a4024235fd2ba28c6a7711ab64922da4be4003d68b8f7ec0eb78db7712
SBOM predicate         https://spdx.dev/Document
provenance predicate   https://slsa.dev/provenance/v1
release artifact       10448046779
artifact digest        sha256:c90c6ae1db7246afe34f3764543d0ec4a20eed7c6026cf8030e86cc55220562c
```

CI `35099356925` includes the acceptance harness smoke with bodyless `/health`, direct/gateway Chat + Responses SSE/non-SSE, secret scan and the complete existing regression suite.

## 2026-09-16 — Self-hosted production acceptance workflow — VALIDATED

Added `.github/workflows/environment-acceptance.yml` so the same acceptance contract can be launched manually from GitHub Actions once the dedicated production runner exists.

Workflow contract:

- labels: `self-hosted, linux, x64, llmproxy-prod`;
- GitHub environment: `production`;
- no API-key workflow-dispatch inputs;
- protected host configuration read from `/opt/llmproxy/.env` by the root-owned acceptance process;
- non-interactive sudo required on the dedicated runner;
- unexpected evidence files rejected;
- only `summary.md` + `checks.tsv` uploaded;
- 14-day artifact retention;
- available metadata uploaded even when functional acceptance fails, followed by a failing run result;
- runner-local evidence deleted afterward.

Repository checkpoint:

```text
commit                  cdd21d6155de08c6202754560f5b3c9f590071f9
CI                      35110131158 SUCCESS
changed paths           .github/workflows/environment-acceptance.yml
                        README.md
                        docs/environment-acceptance.md
```

CI `35110131158` revalidated backend, frontend/Playwright and the full Docker/PostgreSQL suite: Linux production deployment rendering, environment-acceptance smoke, image identity, backend integration, DGX telemetry, capacity/backpressure, governance, PostgreSQL-outage routing, retention and Bash/PowerShell restore.

This workflow commit is an operator/repository checkpoint, not a replacement for the validated runtime image `sha-723c47d`. The first actual run against the target VM + DGX/vLLM remains external.

## Historical next increment after preview.5

Repository hardening, Linux bootstrap and executable acceptance automation are complete for the current preview. At that checkpoint, the next work was physical/environment acceptance:

1. install the then-current immutable runtime image on the target Linux host;
2. install/validate the `llmproxy-prod` self-hosted runner;
3. run `.github/workflows/environment-acceptance.yml` against the real VM + DGX/vLLM and retain the metadata evidence;
4. benchmark intended models and apply evidence-backed Capacity Profiles;
5. validate real Entra/Cloudflare/GitHub Copilot BYOK;
6. finalize customer-specific HA/storage/backup topology.

Quota expansion remains requirements-driven. Creating a real immutable Git tag/GitHub Release remains an explicit product-owner publication decision.


## 2026-09-30 — Release-based Linux distribution / 0.2.0-preview.8 — IMPLEMENTED IN SOURCE / VALIDATION PENDING

Prepared the next product candidate around immutable operator distribution instead of requiring a Git checkout on each server.

Implemented source changes:

- Linux release bundle builder with SHA-256 checksums;
- release bootstrap that downloads/verifies one exact GitHub Release version;
- `llmproxyctl` for status/health/logs/lifecycle/doctor/version/update/local rollback;
- installed immutable operator bundles under `/opt/llmproxy/releases/<version>` while preserving host-owned `.env` and Docker volumes;
- owner-triggered `Create immutable release tag` workflow requiring exact-SHA CI and Full Stack success;
- tagged publication target expanded to `linux/amd64,linux/arm64`;
- tagged publication prepared to create GitHub Release assets after existing SBOM/provenance verification;
- focused `docs/release-installation.md` runbook.

The existing `install-linux.sh` + `deploy.sh` remain the single host/deployment implementation inside the release bundle.

Validation is intentionally not claimed yet. Required evidence: green candidate CI/Full Stack, multi-arch publication, immutable tag/GitHub Release, then real install/update/rollback on the ARM64 GB10 target.


## 2026-09-30 — Full-stack aggregate user quota smoke convergence hardening

The first `0.2.0-preview.8` validation run exposed a timing race in the existing two-gateway aggregate-user-quota smoke: the first peer request could arrive before the newly-created policy reached that peer's local L1, so it returned 200 without incrementing the shared user counter.

The smoke now proves peer policy application explicitly by probing until the peer enforces the quota, resets only the isolated Redis test counter used by that convergence probe, and then runs the actual primary/peer/primary 200/200/429 assertion from a deterministic empty window. Product quota semantics were not changed.


## 2026-09-30 — Protected local inference + same-host Docker reachability — IMPLEMENTED / VALIDATION IN PROGRESS

Closed the two blockers for a protected llama.cpp/vLLM runtime on the same GB10 host:

- added per-node write-only upstream bearer credentials;
- encrypt provider bearers with AES-GCM before PostgreSQL persistence and Redis/L1 runtime propagation;
- keep the stable encryption master key outside PostgreSQL as `LLMPROXY_UPSTREAM_CREDENTIAL_KEY`;
- apply the node credential to health, model discovery, vLLM metrics, maintenance warm-up and inference while never forwarding the client-facing LlmProxy API key;
- added Admin API/UI set/rotate/clear flows that expose only credential presence;
- added optional one-time `DGX_UPSTREAM_BEARER_TOKEN` bootstrap and remove it from the long-lived container environment after encrypted bootstrap;
- changed same-host Linux preflight to resolve Docker's bridge gateway for `host.docker.internal`, so a llama-server still bound only to loopback fails with an actionable bind-address message;
- added a focused protected-upstream integration smoke;
- made upgrades from earlier installs generate the new stable upstream-credential encryption key when absent;
- aligned deployment validation with the existing runtime rule that Production requires Entra.

The inference runtime/model weights remain externally managed; the gateway now owns the secure connectivity/authentication boundary to that runtime.


## 2026-09-30 — Release operator update hardening

Release-candidate review found and fixed two operator-path issues before publication:

- `llmproxyctl` used a misspelled `INSTAL_DIR` variable for the `current` symlink; CI now executes `config-path` rather than relying only on `bash -n`, catching unbound-variable startup failures.
- protected upstream bearers are write-only after first bootstrap, so release updates cannot repeat a plaintext-authenticated direct provider precheck. First install still performs that check; `llmproxyctl update` skips only the direct DGX check and relies on the persisted encrypted node credential plus post-deploy gateway readiness.
- the release bootstrap help no longer recommends `--skip-dgx-check` for the same-host GB10 first-install path and documents the one-time `DGX_UPSTREAM_BEARER_TOKEN` input.


## 2026-09-30 — Root-safe release bootstrap

Hardened the immutable release bootstrap for operator updates: when already running as root (including `sudo -E llmproxyctl update ...`) it now invokes the bundled installer directly instead of requiring a nested `sudo`. Non-root first installs still use `sudo -E`, with a clear error when sudo is unavailable.


## 2026-09-30 — Maintenance smoke L1 convergence hardening

The final preview.8 Full Stack run exposed a test-only race after validated node resume: the peer's Admin node list reads PostgreSQL and can show `Healthy` before that peer has consumed the route-node event into its local inference L1. The maintenance smoke now waits for an actual peer inference request to succeed, proving cross-replica re-entry on the real request path rather than treating DB visibility as L1 convergence. Product maintenance semantics were unchanged.


## 2026-09-30 — Automatic immutable release train — IMPLEMENTED / LIVE VALIDATION

Replaced owner-triggered version publication with release-on-green-main automation.

New contract:

- every push to `main` receives a complete CI run and older main pushes are no longer cancelled by newer pushes;
- distributed Full Stack acceptance is a required CI job rather than a separate release prerequisite workflow;
- one successful CI run triggers automatic immutable tag allocation;
- the first generated release is `v0.0.1`; normal successful pushes increment patch;
- final commit messages can request `release:minor` or `release:major`;
- source-history version files are not rewritten by bots;
- distribution SemVer is injected into the packaged .NET assembly and OCI labels;
- concurrent tag allocation retries against remote tags rather than reusing an existing version;
- one source SHA receives at most one stable release tag;
- tag allocation calls the reusable publication workflow directly, avoiding GitHub's `GITHUB_TOKEN` recursive-workflow suppression;
- exact-version GHCR tags and GitHub Releases are refused if already present;
- each release publishes amd64 + arm64, verifies SPDX/SLSA evidence and attaches the checksummed Linux bundle/bootstrap.

The historical `0.2.0-preview.*` line remains source/product-history metadata. The installation/update release train is now independent and begins at `0.0.1`.


## 2026-09-30 — Automatic release credential boundary

Live validation of the first automatic tag allocation exposed GitHub's workflow-file protection: the built-in Actions `GITHUB_TOKEN` is a GitHub App installation token and cannot be granted Workflows write permission, so GitHub rejected tagging a source commit that changed `.github/workflows/container.yml`.

Hardened the release train:

- added repository secret contract `RELEASE_TOKEN` using a repository-scoped fine-grained PAT with Contents read/write + Workflows read/write;
- use that credential only for immutable Git tag and GitHub Release operations;
- continue using the short-lived `GITHUB_TOKEN` for CI source validation and GHCR publication;
- added `distribution/AUTOMATIC_RELEASE_SERIES` so migration commits before the final automation setup are intentionally skipped and cannot consume `0.0.1`;
- the first eligible green commit therefore remains the intended `v0.0.1` start of the automatic distribution series.


## 2026-09-30 — Installer progress and persistent diagnostics

Hardened Linux installation as an operator-facing product surface:

- privileged installs emit eight explicit progress stages from host inspection through finalization;
- output is timestamped and persisted under `/var/log/llmproxy/install-<timestamp>.log`, with `latest-install.log` pointing to the newest attempt;
- failure summaries report active stage, exit code, persistent log path and Docker container snapshot without printing secret values;
- deployment reports Compose validation, image pull/start, and liveness/readiness wait progress; readiness timeout retains Compose status + gateway log tail;
- bootstrap failures before privileged installation preserve their temp directory and `bootstrap.log`;
- public release downloads use unauthenticated `curl` when GitHub CLI is absent or not authenticated;
- release docs now document progress, log paths, failure evidence and public download behavior.


## 2026-09-30 — Cloudflare reverse-proxy + Entra browser flow

Physical external acceptance through `llmproxy.opencode.zone` exposed two coupled issues: the Admin SPA loaded through Cloudflare but protected XHR calls were challenged directly to Microsoft, which browsers surface as a cross-origin `Failed to fetch`; and the gateway did not process the tunnel's forwarded HTTPS scheme/host before OIDC.

Fixed the public browser path:

- added explicit one-hop forwarded-header processing behind an opt-in `ReverseProxy:Enabled` setting;
- Cloudflare-enabled Linux installs automatically persist `REVERSE_PROXY_ENABLED=true`;
- protected `/admin` navigation now challenges Entra at the top-level browser request;
- authorization middleware returns plain 401/403 for `/api/*` instead of issuing an OIDC redirect inside fetch;
- frontend differentiates unauthenticated 401 from authenticated-but-forbidden 403;
- documented `http://llmproxy:8080` as the Cloudflare origin and `https://<host>/signin-oidc` as the Entra Web redirect URI.

## 2026-10-03 — Administrator UX consolidation — IMPLEMENTED / VALIDATION IN PROGRESS

Refactored the Admin control plane to reduce page length and remove overlapping workflows without changing routing semantics.

Implemented:

- active/disabled Inference Node tabs, add/credential dialogs, and safe deletion for disabled idle nodes after managed installations are removed;
- Hardware tabs for telemetry, physical capacity and benchmark profiles, with configuration in dialogs;
- Model & Hardware inventory/deploy tabs and direct Node Agent installer download;
- unified Models & Deployments workspace with model-centric and node-centric views plus rapid deployment/routing controls;
- explicit organization/personal API-key scope, administrator secret recovery controls, and scope-aware `lp_org_` / `lp_usr_` prefixes for new/rotated secrets;
- paginated/filterable request-metrics API and Admin request browser, defaulting to the newest 20 rows;
- tabbed Playground, Usage & Governance, and Users & Access, moving create/configure forms into dialogs;
- contextual documentation, unit/e2e coverage and release notes updated with the same product increment.

Compatibility notes:

- existing `lp_` keys remain valid; the scoped prefix is adopted only by newly created or rotated credentials;
- the original `GET /api/admin/metrics?take=` contract remains available while the UI uses `GET /api/admin/metrics/query`;
- the legacy Deployments view identifier resolves to the unified Models & Deployments workspace;
- Routing behavior is intentionally unchanged.

Validation is not claimed until the exact resulting `main` SHA completes CI/Full Stack and the automatic immutable release workflow.


## 2026-10-03 — Safe automatic updates and routed System One

Implemented on the post-v0.0.14 development head:

- added a durable administrator update policy with Manual, ASAP/five-minute, Nightly, Weekly and Monthly modes;
- automatic policy always targets the newest stable release while handing the Update Agent the complete ascending intermediate release chain;
- changed future manual `llmproxyctl update VERSION` to resolve and execute every published stable release between installed and target, failing safe if the chain cannot be proven;
- added retry/backoff to GitHub bootstrap downloads to tolerate transient curl/network reset failures without weakening checksum verification;
- added `ModelSurface` so OpenAI and System One models share the same catalog without being exposed through the wrong public API;
- moved `POST /v1/systemone` onto normal routing, distributed capacity, upstream bearer protection, failover, request-rate governance and request metrics;
- added `GET /v1/systemone/models`, Admin surface labels, System One deployment visibility, deployment-specific runtime roots and a routed classifier Playground diagnostic;
- retained upgrade compatibility by importing the historical `SYSTEM_ONE_*` configuration into a normal node + model + deployment on startup when no System One model exists;
- added update-schedule and route-surface unit coverage and refreshed frontend E2E contracts.

Validation is intentionally not claimed until the exact final main SHA completes the repository CI/full-stack gate and the immutable release workflow.


### 2026-10-03 — Credential runtime-cache race found by governance acceptance

The Docker/PostgreSQL governance smoke exposed a real local-L1 race: background credential-usage persistence can update `LastUsedAtUtc` from an entity loaded before an administrator changes caller governance. The credential cache interceptor previously republished every modified credential, so that non-runtime timestamp write could restore a stale `EnforceCallerGovernance` (or other runtime snapshot field) in memory even though PostgreSQL contained the newer value.

The interceptor now republishes only when runtime-significant credential fields change (hash, enabled/expiry, ownership, usage group or caller-governance). Usage timestamps remain durable/observable but cannot mutate authentication/governance runtime state. The existing governance smoke is the regression acceptance: the first two governed calls must succeed and the third must be rejected immediately after enabling caller governance.


## 2026-10-05 — Physical infrastructure and capacity consolidation

Implemented the operator-facing correction for capacity confusion exposed by GitHub Copilot `429 capacity_exhausted` responses:

- consolidated Inference Nodes, Hardware and Model & Hardware navigation into one **Infrastructure** workspace with Fleet & access, Capacity & telemetry, and Inventory & model lifecycle tabs;
- made the physical node concurrency ceiling editable after creation and labelled it as simultaneous inference requests rather than people;
- exposed separate per-deployment concurrency editing while retaining inheritance from the hardware limit;
- changed live node-capacity reporting to use distributed maintenance/capacity coordination state when available and retain the per-gateway counter as diagnostics;
- added a coordinated same-host consolidation operation for legacy pseudo-nodes: drain source admissions, wait for zero active requests, preserve the runtime root and encrypted upstream bearer at deployment scope, preserve any previously inherited deployment ceiling, move the deployment, then remove the duplicate physical node row;
- made legacy System One bootstrap reuse an existing same-host physical node when possible;
- documented the intended split: Users & Access = admitted people, Infrastructure = physical simultaneous requests, Usage & Governance = caller request/token quotas.

Local validation on the implementation head: Admin production build passed and Vitest passed 26/26 tests. Backend local build could not start CoreCLR in the constrained runner (`0x8007000E`), and Playwright browser installation returned a zero-byte/truncated CDN archive; neither is recorded as a product test failure. Exact-head GitHub CI/Full Stack is the release gate and validation authority.
