## 2026-11-15 — Capacity from Installed
- [x] Dropdown capacity dialog for every engine that has context/parallelism, on running and stopped models, with automatic rollback if the new limits do not start.
- [x] Apply to the same model on other servers; update the advertised context on request; embedding batch follows the context.
- [x] Local backend 833/833, Vitest 134/134, Playwright 104/104, visual 60/60, PostgreSQL smoke and a real Agent with a Docker test double.
- [x] Green main CI + immutable release `v0.2.84` (CI 43772238232, release run 43773142804).
- [ ] Upgrade the Spark Agent with the gateway (owner-authorized, backup first), then raise `muse-glimmer-30b` to 64K and observe real memory and start time.
- [ ] Estimate KV-cache memory per context/slot from model metadata and show whether a value fits before applying (today the dialog only warns).
- [ ] Surface the capacity dialog from the Playground/request diagnosis when an engine answers `exceed_context_size_error`.
- [ ] Rollback after an Agent reboot mid-job (today only the guarded bootstrap retries).

## 2026-11-15 — Publishing review
- [x] Registered names stay visible across restarts, including stopped/unrouted installations; public discovery stays active-only.
- [x] Existing-model/server selector, current-name prefill and rename without reinstall; policy IDs/counters preserved; strict kind isolation.
- [x] Durable per-installation readiness/activation independent of browser lifetime and correlated by Agent job ID (not wall clocks).
- [x] Agent-owned persistent restart preserves desired-running; previous-image containers remain counted/protected after a pull.
- [x] Local backend 792/792, Vitest 126/126, functional Playwright 97/97, visual 57/57, PostgreSQL restart/rename/outage smoke and live Agent HTTP correlation check.
- [ ] Green main CI + immutable patch release for this source.
- [ ] Owner-authorized gateway + Spark Agent upgrade (backup first), then real ARM64/GPU reboot and engine-update acceptance.
- [ ] Durable whole-engine restart queue/resumption after gateway interruption (individual accepted starts recover already).
- [ ] Distributed multi-replica restart drain; current request drain is local to the initiating replica.

## 2026-11-14 — Bootstrap
- [x] Models that were running come back after a reboot or crash (Agent), engines ensured first.
- [x] Engine installs/updates in the activity panel; optional restart of running models after an update.
- [ ] Green CI, upgrade the Agent on the Spark, then reboot it once and confirm the models return without a first request.
- [x] Per-deployment managed readiness in routing (periodic Agent + `/health` reconciliation, with durable wanted state and start-job barrier; see 2026-11-15).
- [ ] Multi-replica drain for the restart (it waits on the local replica's active requests only).

## 2026-11-14 — Runtime engines
- [x] Engine inventory, install, update, uninstall per server; update check; scheduled automatic update with time zone.
- [ ] Green CI, upgrade the Spark Agent, then verify a real engine update and one scheduled run.
- [ ] Read the llama.cpp build number (`llama-server --version`) instead of only the tag/image id.
- [ ] Registry credentials for private engine images.

# Roadmap

## 2026-11-14 — Sessions and Playground
- [x] Playground lists only active (routable) models.
- [x] Admin sign-in survives updates (Data Protection keys in PostgreSQL).
- [x] Green CI (v0.2.75–v0.2.77).
- [ ] Install 0.2.77 on production (backup first) and confirm the Admin session survives the update (production is on 0.2.76).

## 2026-11-13 — Review follow-up
- [x] Specific routing errors on the public API; trailing-slash governance bypass closed.
- [x] Upstream response-header and stream-idle timeouts.
- [x] Hugging Face 401 = not found or private (Inspector, Agent, Admin guide).
- [x] Curated model-family profiles (Muse Glimmer, Qwen3/vLLM) and on-demand capability verification.
- [x] Relay `%2e` guard, `/recover` closes the old tunnel, enrolment rate limit, direct-address validation.
- [x] Lockfiles and `npm ci`; archive ownership; deploy workflow input validation.
- [ ] Green CI (including the visual job) for this source; then reinstall Muse Glimmer with `meta-models/Muse-Glimmer-30B-GGUF` and run *Verify capabilities* on the Spark.
- [x] Request-body size limit on inference routes (`Gateway:MaxRequestBodyBytes`, default 16 MiB, `413 request_too_large`).
- [ ] Read the body once and share it across the content-log, token-budget and forwarding stages (they still each materialise it as text).
- [x] Agent: corrupt job/registry file is quarantined instead of stopping the Agent; captured command output is capped at 4 Mi characters; the Hub `config.json` read is bounded without `Content-Length`.
- [ ] Agent: runtime secrets given as `ExtraArguments` (for example `--api-key`) stay visible in `docker inspect` and the host process list; move them to an environment file if that exposure matters. Documented in `docs/security.md`.
- [ ] Sign release assets (cosign) and refuse Agent downgrades.
- [x] Route-level authorization test (`EndpointAuthorizationContractTests`: every `/api/admin` route has a policy, changes need `AdminWrite`, `/api/me` needs `SelfService`, anything else must be in a reviewed allow-list).
- [x] One workspace per model kind (text, images, TTS, STT, streaming voice, embeddings, System One), compact paginated Jobs table, `POST /v1/embeddings`, `GET /v1/realtime` relay.
- [x] Custom Hugging Face installs for speech (Qwen3-TTS), images (SD/SDXL) and transcription (CTranslate2 Whisper), and a top 10 by downloads per kind (`docs/model-kinds.md`).
- [ ] On the Spark: build `qwen-tts`, run VoiceDesign and Base for real, measure memory and time per sentence for batch generation; build and generate with a custom SDXL.
- [x] Per-server "What's running" view with memory split and optimization hints; administration keys and MCP server (`docs/admin-api-mcp.md`).
- [x] Stop other programs on a server and keep them from starting at boot; engine update schedules down to minutes, weekly, check-only and per server.
- [ ] Check on the Spark: stop the old `llmproxy-llama`/`llmproxy-laya` services from Admin, and one engine schedule.
- [ ] Check the memory split on the Spark, and an update and a model install driven through the API.
- [ ] Take a database backup as part of a gateway update started from Admin or the API.
- [ ] Let the Agent relay carry request bodies above 4 MiB (transcription uploads to an Agent-hosted model are capped there, below the documented 25 MiB).
- [ ] Validate a realtime runtime (speech-to-speech) on the target hardware and carry WebSocket through the Agent relay.
- [ ] Measure embedding throughput and recommended slots per curated model on the Spark; add a *Try it* panel per kind (embedding vector length, TTS player, STT upload).
- [ ] Move System One onto the same workspace pages.
- [x] Per-model published properties and `GET /v1/models/details`; install form filled from a pasted Hugging Face link.
- [ ] Backfill published properties for models installed before this release automatically (today: edit once per model).
- [ ] Read `generation_config.json` sampling defaults and show them as suggested client settings.
- [x] Long Agent actions (stop, force stop, uninstall, verify, host prepare) are background operations; admin failures are readable behind Cloudflare.
- [ ] Persist operations in PostgreSQL if a multi-replica gateway needs to show them from any replica.
- [x] Copy buttons work over plain HTTP and say when the browser blocks the copy.
- [x] Fleet table renders one card per server on a phone.
- [ ] Extend profiles only with a cited source (LFM2.5, gpt-oss, Gemma 4, Llama 3.x); persist verification results if operators want history.

## 2026-11-13 — Admin polish
- [x] Uninstalled models are not re-registered from old Agent install jobs.
- [x] Sidebar scrolls independently of the page.
- [x] Update banner/badge and `Update now` from any Admin page.
- [ ] Green CI (including visual baselines) for this source; then verify uninstall on the real Spark and the update from the web app on the production host.
- [ ] Optional: purge completed install jobs on the Agent when their installation is uninstalled.

## 2026-11-12 — Model startup reliability and Admin UX
- [x] Browser access (CORS): site-wide origins, per-key origins, preflight, enforcement, audit.
- [ ] Validate CORS from a real browser through the public hostname/Cloudflare and with two replicas.
- [ ] Optional: per-origin rate limits or usage reporting by origin (the Origin header is not recorded today).
- [x] Repository inspector in custom install (parameters, formats, context, GGUF quantizations, community quantized builds).
- [ ] Compare weights size with the selected server's free memory and show fit (needs a verified KV-cache/unified-memory model first).
- [x] Guided Hugging Face token flow on failed install/start cards (Admin -> Agent, owner-only storage).
- [ ] Validate the gated-model flow on the Spark (outbound tunnel + `meta/muse-glimmer`-style repository).
- [ ] Show the configured Hugging Face account per server in *Servers & hardware* and allow removal there.
- [x] llama.cpp GGUF is selected, downloaded and pinned at install time; `--model` receives a local file.
- [x] Startup failures show root cause, next step and the on-host log path on the model card.
- [x] Models workspace consolidated; Servers & hardware limited to fleet, hardware and capacity.
- [x] Playwright visual regression (mock API, axe, overflow, pixels) in CI; live Admin smoke script.
- [ ] Green CI (including the `visual` job) for this source, then validate on the real Spark with the failing GGUF.
- [x] Live Admin UI smoke (`admin_ui_live_smoke.sh`) runs in the CI integration job.
- [ ] Surface `modelFile` and download progress per file for split GGUF in the install job card.
## 2026-10-23 — GPU safety after Spark shutdown
- [x] No automatic restart for managed GPU inference; reconcile legacy Docker policies; explicit restart after host reboot.
- [x] Remove failed runtime containers to release device allocations; do not touch external Docker.
- [x] Best-effort NVIDIA start-temperature gate (80 C default, strict missing-sensor option) and Admin visibility.
- [ ] Validate exact-head CI and release packaging, and measure actual behavior on DGX Spark before declaring hardware-safe.
- [ ] Investigate power/thermal cause and collect firmware/board sensors; add reliable live-monitor/kill controls only after hardware acceptance.
- [ ] Design opt-in safe restart after reboot with backoff and hardware admission proofs instead of unconditional Docker restarts.

## 2026-10-22 — Managed memory diagnosis
- [x] Verified Docker Stop, explicit audited force-stop for registered managed installations only.
- [x] Read-only resource snapshot, approximate Docker RAM and historical vLLM startup shortfall.
- [ ] CI and live DGX Spark test: verify runtime release, actual memory recovery after stop, and inference health.
- [x] Read-only NVIDIA GPU PID inventory, with GB10 fallback and tests. Values may overlap system RAM and Docker RSS.
- [ ] Associate host PIDs to specific models/systemd units without exposing secret process arguments; no auto-termination of unknown processes.

## 2026-10-20 — LFM2.5 and long-context controls

- [x] Catalog official LiquidAI BF16 / FP8 / GGUF checkpoints with native-context and license metadata.
- [x] Expose native-context presets and maximum shortcut at installation and stopped-only editing; do not assume larger context is safe.
- [ ] Green exact-head CI for C#/TypeScript and real GPU/ARM64 runtime compatibility acceptance, including tool parser, SSE, 128K memory and concurrency.


## 2026-10-13 — System One / managed catalog publication

- [x] Implement persistent preferred System One model and fallback, with explicit alias override and shared Gateway selection (PR #39).
- [x] Implement opt-in curated model install/start/verify/publish and safe automatic reconciliation; retain download-only option (PR #39).
- [ ] Recheck combined PR #39 CI with new capability columns before promoting to main.
- [ ] Complete actual GB10/ARM64 end-to-end evidence before claiming support for Laya/Kokoro/Diffusers (#40).


Status legend: `DONE` implemented and validated; `PLANNED` not complete; `EXTERNAL` requires target infrastructure/tenant/hardware; `OWNER ACTION` requires an explicit product-owner decision.

For canonical current state use `docs/project-status.md`. Product-visible changes live in `CHANGELOG.md` and `/admin/releases`.

## 2026-10-11 Agent fleet identity and recovery

- [x] Differentiate one-time pairing invitation, durable node identity and admin-managed persistent per-node recovery code.
- [x] Add admin-controlled encrypted reveal/rotation and copyable checksum-verified reinstall command for an existing physical node.
- [x] Extend Agent to reclaim existing node ID without resetting deployments/models, persisting root-only identity and clearing bootstrap credentials.
- [x] Distinguish No runtime deployed from hardware/Agent transport health in Fleet view.
- [ ] End-to-end recovery of spark-1d52 from expired invitation HTTP 401, plus OS reboot, upgrade, and reverse WebSocket reconnect verification.

## 2026-10-03 control-plane follow-up

- [x] Persist administrator automatic-update policy: Manual / ASAP 5m / Nightly / Weekly / Monthly.
- [x] Always update to latest through the complete intermediate stable release chain; never skip a custom update plan.
- [x] Make future manual `llmproxyctl update` resolve the same safe multi-release chain.
- [x] Add retry/backoff to immutable release downloads.
- [x] Promote System One to the shared logical-model/deployment/node topology.
- [x] Apply routing, capacity, failover, request-rate governance and metrics to System One.
- [x] Surface System One deployment/routing in Models & Deployments and Playground.
- [ ] Validate the exact main head and real target-host update from the previous installed release.
- [x] Correct NVIDIA GB10 GPU count and unified-memory inventory in Node Agent; use one host RAM pool for CPU/GPU compatibility planning.
- [x] Expose optional CPU/GPU utilization/temperature/power in Inventory, with automatic refresh and explicit unknown metrics.
- [x] Bundle experimental native ARM64 AirLLM build selection and Qwen3 4B/8B/32B catalog profiles for Admin installs.
- [ ] Verify a native AirLLM image build, Qwen3 checkpoint layer conversion and successful non-streaming generation on the real GB10; publish evidence before declaring hardware support validated.
- [ ] Benchmark real GB10 throughput and memory contention across model sizes; do not advertise true concurrent GPU generation for AirLLM's single worker.

## M0 — Repository bootstrap — DONE

- DONE: .NET 10 layered solution, React/TypeScript Admin, PostgreSQL/EF, Docker, GitHub Actions, GHCR.
- DONE: repository-first handover discipline.
- DONE: SemVer identity, changelog and Admin release-notes page.

## M1 — Copilot -> gateway -> one inference node — REPOSITORY DONE / EXTERNAL ACCEPTANCE REMAINS

- DONE: logical models, `/v1/models`, Chat Completions + SSE, Responses compatibility.
- DONE: bearer/API-key auth from runtime L1.
- DONE: route/model/deployment runtime catalog.
- EXTERNAL: real GitHub Copilot BYOK through target public endpoint.

## M2 — Multi-node — DONE FOR CURRENT MVP

- DONE: node/model/deployment administration and health hysteresis.
- DONE: weighted least loaded / round robin / weighted round robin.
- DONE: pre-response-only failover.
- DONE: deployment + physical-node capacity admission.
- DONE: Redis distributed capacity leases and fail-closed lease-loss handling.
- DONE: safe distributed maintenance drain/resume with cross-replica admission pre-block and validated warm-up.

## M3 — Enterprise administration — DONE FOR CURRENT MVP

- DONE: Entra plumbing with Admin/User/Reader roles.
- DONE: React admin control plane plus `/admin/me` personal-key user portal.
- DONE: task-focused Admin UX with tabs/dialogs for long configuration pages and a unified Models & Deployments workspace.
- DONE (source): background activity dock for Agent updates, model downloads/starts and gateway updates, visible from every Admin page; fleet-table upgrade notice moved to a full-width row.
- DONE: first-class platform-user registry with administrator-selectable manual census or automatic first-login provisioning.
- DONE: administrator user disable/re-enable; disable blocks self-service and revokes active personal API keys.
- DONE: user dashboard recent request history plus owner-scoped exact request/response audit from personal credentials.
- DONE: HMAC-hashed DB-backed service and Entra-owned personal credentials + runtime cache.
- DONE: stable `tid+oid` ownership, rotation/revocation and audit.
- DONE: administrator-recoverable encrypted copies for newly created/rotated client API keys with audited reveal/copy; authentication remains HMAC-only.
- DONE: per-page closed documentation accordions and dedicated Help & Endpoints guidance.
- DONE: product version/build and patch-note visibility.
- DONE: administrator release discovery plus immediate/scheduled control-plane updates through a persistent host Update Agent.
- DONE: immutable per-release update-plan metadata with standard fallback and constrained bundled custom-update procedures.
- EXTERNAL: real Entra app registration/roles.

## M4 — Observability — DONE FOR CURRENT MVP / PRODUCTION STORAGE EVOLUTION REMAINS

- DONE: request/status/duration/TTFT/token/attempt metrics.
- DONE: paginated/filterable administrator request browser with server-side model/node/credential/status filtering.
- DONE: vLLM pressure + optional DCGM telemetry.
- DONE: OTEL Collector + Tempo + Loki + Prometheus + Grafana bundle.
- DONE: trace correlation and capacity-lease-loss evidence.
- IMPLEMENTED / VALIDATION PENDING: bounded incremental reconstruction of Chat Completions and Responses SSE into single encrypted audit JSON, with partial output and cancellation/interruption status (no legacy log migration).
- DONE: encrypted full request/response audit for Chat Completions, Responses and System One, with global Admin inspection and stable `tid+oid` owner-scoped user self-inspection.
- DONE: paginated/filterable Admin Request Audit with optional 2-second live refresh, exact payload inspection and correlation to request metrics.
- DONE: request-audit retention administrator-configurable 10-4015 days (11 years) with four-hour cleanup.
- DONE: Admin model/System One Playground and classifier configuration visibility.
- PLANNED/EXTERNAL: customer-specific HA/object-storage/retention choices.

## M5 — Capacity and smart routing — DONE FOR CURRENT MVP / EXTERNAL CALIBRATION REMAINS

- DONE: vLLM queue/running/KV-cache signals and EWMA feedback.
- DONE: persisted routing tuning and benchmark-derived Capacity Profiles.
- DONE: benchmark harness + audited capacity apply workflow.
- DONE: Redis lease renewal/recovery and proactive safety watchdog.
- DONE: maintenance marker participates in atomic Redis admission.
- EXTERNAL: real hardware benchmark profiles + representative Copilot load.

## M6 — Operator onboarding / Linux deployability — REPOSITORY DONE / EXTERNAL HOST ACCEPTANCE REMAINS

- DONE: development quickstart and distributed full-stack Compose bundle.
- DONE: canonical production topology is the Redis-enabled full stack.
- DONE: dedicated production env template with explicit secret/inference-node placeholders.
- DONE: `docker/scripts/install-linux.sh` prepares a new host and invokes the canonical production deploy path.
- DONE: Docker official repository path for Debian, Ubuntu, Fedora, CentOS and RHEL.
- DONE: common distro-package fallbacks for `apt`, `dnf`/`yum`, `zypper`, `pacman` and `apk`, plus Compose CLI-plugin fallback.
- DONE: preserve existing working Docker + Compose installations and existing `/opt/llmproxy/.env`.
- DONE: generate initial PostgreSQL/Redis/API-key/pepper/Grafana secrets without printing them.
- DONE: optional GHCR login without persisting the package token into application config.
- DONE: inference runtime `/health` + `/v1/models` precheck before normal first deployment.
- DONE: production runtime assets staged under `/opt/llmproxy/runtime` instead of runner workspace.
- DONE: manual deployment and GitHub Actions deployment share `docker/scripts/deploy.sh`.
- DONE: production preflight validates placeholders, Production environment, Compose rendering and Entra-before-public-Cloudflare rule.
- DONE: deployment requires `/healthz` + `/readyz` before success.
- DONE: PostgreSQL backup/restore Bash + PowerShell operators with clean-target proof.
- DONE: full Linux production runbook including installer, Entra/Cloudflare, backup, update and rollback.
- DONE: executable `docker/scripts/environment-acceptance.sh` for host, direct inference runtime and gateway functional acceptance.
- DONE: metadata-only `summary.md` + `checks.tsv` acceptance evidence with secret-content guard.
- DONE: canonical bodyless vLLM `/health` handled as status-only acceptance.
- DONE: CI smoke exercises Chat/Responses streaming and non-streaming through direct/mock DGX and gateway surfaces.
- DONE: `.github/workflows/environment-acceptance.yml` for manual production acceptance on the `llmproxy-prod` self-hosted runner; no API-key dispatch inputs; short-lived metadata artifact only.
- EXTERNAL: execute installer on the chosen production distro/version and record package/service behavior.
- EXTERNAL: execute the acceptance workflow against the real gateway host + inference runtime.
- EXTERNAL: production Cloudflare Tunnel + self-hosted runner operational/reboot proof.
- EXTERNAL: customer backup destination, encryption and retention schedule.

## M7 — Caller governance — DONE FOR CURRENT V1

- DONE: credential/model request-rate policies and Redis shared counters.
- DONE: aggregate Entra-user request-rate policies spanning all personal keys with atomic user+credential admission.
- DONE: output-token budgets on credential/model scope.
- DONE: pre-inference reservation and Chat/Responses output-cap injection.
- DONE: settlement/refund and conservative uncertain-usage charge.
- DONE: `429 rate_limit_exceeded` / `429 token_budget_exceeded` separation.
- DONE: fail-closed Redis token-budget coordination.
- DONE: runtime/outbox policy propagation.
- DONE: Admin Apply/Clear UI and audit.

Future quota extensions remain requirements-driven: aggregate **output-token** user budgets need explicit reservation/settlement precedence; input/total-token budgets need tokenizer/estimation semantics; monetary budgets need pricing/accounting semantics.

## M8 — Usage Groups and reporting — DONE FOR CURRENT MVP

- DONE: Usage Group administration and primary group per credential.
- DONE: request-time group snapshot for historical attribution.
- DONE: usage aggregation/UI by group, credential and logical model.
- DONE: credential rotation preserves group/history identity.
- DONE: daily PostgreSQL historical rollups.
- DONE: raw + rollup reporting without double counting.
- DONE: Admin windows up to 730 days with visible raw/rollup provenance.
- PLANNED: archive/deletion semantics if required.
- PLANNED/EXTERNAL: Copilot usage-metrics ingestion for per-user/adoption analytics. GitHub's separate user-level reports must not be treated as a live request identity signal.

Shared Copilot credentials are not individual user identity. Never infer users from IP.

## M9 — Inference hot-path hardening — DONE

- DONE: credentials/routes/policies from local L1.
- DONE: DB-free ordinary config lookup after startup.
- DONE: PostgreSQL-outage inference smoke.
- DONE: Redis L2 synchronization while preserving L1.
- DONE: old credential hash removed after rotation convergence.
- DONE: maintenance block piggybacks on distributed capacity admission.

## M10 — Retention and operational hygiene — DONE FOR CURRENT MVP

- DONE: raw request metrics 90-day default.
- DONE: daily usage rollups 730-day default.
- DONE: audit 365-day default.
- DONE: processed runtime outbox 30-day default.
- DONE: pending outbox never retention-deleted.
- DONE: daily rollup-before-delete compaction with PostgreSQL advisory lock.
- DONE: manual/background cleanup, idempotent rerun and Docker smoke proof.
- DONE: encrypted full-body request-audit retention defaults to 30 days, is bounded to 10-4015 days (11 years) and is automatically cleaned every four hours.

## M11 — Distributed runtime state / HA — DONE FOR CURRENT MVP

```text
PostgreSQL = durable source of truth + runtime-state outbox + usage rollups
Redis      = distributed L2 + shared request/capacity/token-budget/maintenance coordination
local RAM  = per-replica request-path L1
```

- DONE: Redis snapshot/version/event synchronization + reconciliation.
- DONE: peer L1 updates and runtime-sync diagnostics.
- DONE: global request-rate counters.
- DONE: distributed capacity leases + active lease-loss safety.
- DONE: PostgreSQL transactional outbox.
- DONE: globally ordered advisory-lock publication/retry.
- DONE: Redis shared token budget.
- DONE: credential rotation propagation.
- DONE: clean Redis reconstruction from restored PostgreSQL.
- DONE: cross-replica maintenance pre-block/drain/resume.
- DONE: retention compaction serialized across replicas via PostgreSQL advisory transaction lock.
- PLANNED/EXTERNAL: customer-specific Redis HA/redundancy design.

## M12 — Managed hardware and model lifecycle — REPOSITORY DONE / REAL-HARDWARE ACCEPTANCE REMAINS

- DONE: hardware-agnostic node terminology and routing grouped by logical model.
- DONE: deployment-specific runtime endpoints so one physical host can serve multiple models on independent ports.
- DONE: unified Infrastructure workspace for physical fleet, capacity/telemetry and management-agent inventory/model lifecycle.
- DONE: editable node-wide simultaneous-request ceiling plus separate per-deployment concurrency controls.
- DONE: safe coordinated consolidation of legacy same-host runtime rows while preserving runtime endpoint, encrypted bearer and deployment ceiling.
- DONE: live node-capacity administration reports distributed Redis activity when available instead of presenting one gateway's local count as the physical total.
- DONE: curated deployable-model metadata with license, source, capabilities and conservative RAM/VRAM/disk/GPU planning envelopes.
- DONE: administrator Model & Hardware UI with live inventory, compatibility explanations and install/start/stop/remove lifecycle actions.
- DONE: authenticated LlmProxy Node Agent for Docker/vLLM lifecycle and NVIDIA inventory on prepared Linux hosts.
- DONE: x86_64 + ARM64 self-contained Node Agent release artifacts and systemd installation assets.
- EXTERNAL: validate each target hardware/driver/runtime combination and benchmark representative context/concurrency before production capacity is applied.

## M13 — Product/release hardening — AUTOMATIC IMMUTABLE RELEASE TRAIN

- DONE: output-token quota V1.
- DONE: credential rotation.
- DONE: backup/restore with real clean-target proof.
- DONE: safe model/runtime upgrade + draining strategy.
- DONE: SemVer + runtime release object + Admin patch notes.
- DONE: release/build identity and tag consistency automation.
- DONE: long-term usage rollups.
- DONE: GHCR SBOM/provenance generation and registry-native verification.
- DONE: immutable digest + release-manifest artifact.
- DONE: exact SemVer tag path requires previously successful `main` CI for the same SHA.
- DONE: every main/tag publication uses the same Actions-API source-validation gate before GHCR login.
- DONE: production Linux deployment consolidated onto the Redis-enabled full stack.
- DONE: cross-distribution host bootstrap script + production runbook.
- DONE: production environment-acceptance harness + metadata-only evidence contract.
- DONE: bodyless canonical vLLM health compatibility fix.
- DONE: self-hosted manual acceptance workflow on the production runner labels.
- DONE: Entra-owned personal API keys, `LlmProxy.User` self-service, own-usage view and administrator identity inventory.
- DONE: aggregate Entra-user request quotas + Admin/User UI visibility in `0.2.0-preview.7`.
- DONE: checksummed Linux release bundle + bootstrap + `llmproxyctl` install/update/rollback path.
- DONE: multi-architecture `linux/amd64` + `linux/arm64` GHCR publication and GitHub Release assets.
- DONE: every successful `main` CI run automatically allocates one immutable stable SemVer tag, starting at `v0.0.1`.
- DONE: full-stack distributed acceptance is a required job inside CI, so no release can be minted without it.
- DONE: patch is the default increment; commit markers `release:minor` / `release:major` intentionally advance larger components.

Validated runtime checkpoint:

```text
version           0.2.0-preview.7
commit            df3ecf7cb4ab6a6ff99fa6ea21b1169c44f15a38
CI                35592623906 SUCCESS
Full Stack        35592624282 SUCCESS
Publish GHCR      35593081824 SUCCESS
image alias       sha-df3ecf7
image digest      sha256:de82c1b7fa29b6d0b7104b1e5960316b6eeea81cf85a9d23c4fcc53ac2ae4d99
```

## Current development order

**New priority (2026-10-10):** after restoring green CI and validating outbound Agent transport, deliver the AirLLM experimental runtime and apples-to-apples multi-user benchmark. Do not defer the AirLLM experiment behind a universal model catalog or unrelated engine additions. Refer to [AirLLM concurrency experiment](airllm-concurrency-experiment.md).

1. Validate the first automatically generated `v0.0.x` GitHub Releases, including multi-architecture assets.
2. Install/update/rollback the latest exact `0.0.x` release on the ARM64 GB10 target; keep `sha-7e1534c` as the pre-autorelease fallback checkpoint until target-host acceptance is green.
2. Install/validate the dedicated `llmproxy-prod` self-hosted runner and execute `.github/workflows/environment-acceptance.yml` against the real gateway host + inference runtime.
3. Run real hardware benchmark sweeps + representative Copilot load and apply measured Capacity Profiles.
4. Validate real Entra Admin/User/Reader login + personal-key self-service + aggregate user request quotas, then Cloudflare + GitHub Copilot BYOK end-to-end.
5. Define customer-specific PostgreSQL/Redis/observability HA/storage and scheduled-backup destination/encryption/retention.
6. Expand remaining quota semantics only with explicit tokenizer/pricing requirements.
7. Preserve the automatic immutable release train; use `release:minor` / `release:major` only for intentional SemVer line changes.

NVIDIA Personal AI Router (PAIR) was evaluated and rejected for the current direction; continue LlmProxy + vLLM unless explicitly reopened.

## Music generation (2026-11-30)

- IMPLEMENTED / VALIDATION PENDING: `POST /v1/audio/songs`, kind `MusicGeneration`, ACE-Step 1.5 runtime `acestep` (see `docs/music-generation.md`).
- NEXT: build the ARM64 image on the real Spark, generate a first song, measure time per second of audio and GPU memory beside a chat model; calibrate `maxConcurrency` (1).
- IMPLEMENTED / VALIDATION PENDING IN PRODUCTION: asynchronous songs and `Prefer: respond-async` jobs, plus keep-alive for slow chat/images/embeddings (`docs/long-requests.md`). NEXT: queue with position, webhooks, Admin job list, cross-replica cancel.
- LATER: a second music runtime (HeartMuLa Apache-2.0; YuE after a licence review), stem separation (Demucs) as its own kind of tool.

## Multi-runtime inference roadmap (2026-10-09)

- IMPLEMENTED / VALIDATION PENDING: vLLM managed execution profiles (sequence cap, max context, KV dtype, CPU offload) with admin UI.
- IMPLEMENTED / VALIDATION PENDING: llama.cpp GGUF experimental managed engine, NVIDIA CUDA image and source checkpoint.
- NEXT: real hardware direct-versus-gateway benchmarks with sustainable-concurrency SLO and measured capacity profile, not hypothetical user-count multipliers.
- IMPLEMENTED / VALIDATION PENDING: separate installations/deployments for multiple profiles of the same model on one node, with filtered database uniqueness.
- IMPLEMENTED / VALIDATION PENDING: initial SGLang managed Docker launch and curated AWQ pilot; NEXT: independent metrics parser, OpenAI Chat/Responses/SSE/tool-call compatibility and hardware acceptance.
- **PRIORITY P0 — PLANNED / NOT IMPLEMENTED:** AirLLM layer-by-layer/expert streaming as a managed experimental engine on paired Linux hosts, with an LLMProxy-owned OpenAI-compatible serving adapter, explicit runtime image/version and hardware compatibility gates. This is a core hypothesis of LLMProxy, not deferred background research. See [AirLLM concurrency experiment](airllm-concurrency-experiment.md).
- **PRIORITY P0 — PLANNED:** benchmark AirLLM versus vLLM (and optionally llama.cpp/SGLang) on the **same host and same verified checkpoint**, comparing serial execution, request queueing, layer-aware batching if technically feasible, and multiple independent instances. Test 1/2/4/8/12/16 clients and report sustainable concurrency, TTFT, latency p50/p95, throughput, failures, GPU/RAM/disk usage and model-preparation overhead.
- **PRIORITY P0 — SAFETY:** never equate low VRAM consumption or accepted requests with sustainable parallelism. Keep AirLLM experimental/out of production routing until Chat/Responses/SSE completion, cancellation, HTTP compatibility, health, resource isolation and real-host acceptance have passed. Never automatically raise concurrency based only on theoretical fit.

- IMPLEMENTED / VALIDATION PENDING: benchmark SLO evaluator proposing candidate concurrency from measured evidence; still requires controlled live hardware repetitions and operator approval.

- IMPLEMENTED / VALIDATION PENDING: per-deployment vLLM/SGLang/llama.cpp telemetry normalized for the Admin; do not feed scheduler until benchmark evidence.

- [x] Admin one-time Agent invitations, verified installer, registration, heartbeat and outbound WebSocket relay (CI/target-host acceptance pending).
- [x] Redis-backed cross-replica Agent relay with ephemeral ownership and encrypted transient request/response frames (CI/HA soak and failover acceptance outstanding).
- [ ] Real remote WSS SSE resilience, tool-calling and load acceptance.
- [x] Admin-queued immutable Node Agent self-update (version resolution, checksum validation, systemd swap/rollback, heartbeat result), pending Linux host acceptance.
- [x] Admin-run benchmark jobs with server-side SLO results, cancellation and manual capacity approval, pending live inference acceptance.
- [ ] Safe one-time host Docker/NVIDIA prerequisites onboarding and diagnostics without manual commands where distributions support automated setup.

- [x] Admin-run persisted benchmark sweeps with synthetic payloads and explicit application of recommended capacity (CI/hardware acceptance pending).
