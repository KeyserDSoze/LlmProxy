# Security

## Trust boundaries

1. Internet / Cloudflare edge.
2. Cloudflare Tunnel to the on-prem VM.
3. LlmProxy application boundary.
4. PostgreSQL network/container boundary.
5. Private network between gateway and DGX runtimes.

## Entra authentication and roles

Production control-plane and user self-service authentication use Microsoft Entra ID through OpenID Connect. Application roles are:

- `LlmProxy.Admin`: full configuration access and administrator bypass of the normal-user registry.
- `LlmProxy.User`: optional normal-user app-role assignment retained for tenant policy/compatibility.
- `LlmProxy.Reader`: read-only operational/admin access.

After Entra authentication, normal-user self-service is authorized by the persisted LlmProxy platform-user registry. Administrators choose either manual census or automatic first-login registration. A disabled platform user is denied self-service even if Entra authentication itself succeeds.

Production startup fails when Entra authentication is not enabled rather than silently exposing administration endpoints.

An installation may additionally configure a host-local `EntraId:SuperAdmins` allow-list. Matching occurs only after successful Entra authentication in the configured tenant and grants the internal `LlmProxy.Admin` role. Plain UPN/email matching is supported for operator convenience, while `oid:<object-id>` entries are preferred because Entra object IDs are stable and user principal names can change.

Personal-key ownership and platform-user authorization are based on the stable Entra `tid` + `oid` claims. Username, email and display name may be retained as non-authoritative metadata but must not be used to authorize access or key ownership. Disabling a normal platform user revokes that user's active personal keys; shared service credentials are outside this user boundary.

See `docs/identity-api-keys.md` and `docs/user-access.md` for the complete role, admission, ownership and lifecycle contract.

## Inference authentication

GitHub Copilot BYOK and other OpenAI-compatible clients use bearer API keys on `/v1/*`.

Two credential forms are supported:

- **service credential**: administrator-created, with no Entra owner, suitable for shared integrations such as centrally configured Copilot or unattended applications;
- **personal credential**: self-created by an enabled Entra-authenticated LlmProxy platform user (or administrator) and permanently associated with the creator's tenant/object identity.

The bootstrap key comes from runtime configuration only and must never be committed.

## API-key storage and lifecycle

LlmProxy authenticates client keys through a cryptographic HMAC hash plus safe metadata such as key prefix, name, timestamps, optional Usage Group and optional Entra owner identifiers. The HMAC pepper remains deployment/recovery secret material outside PostgreSQL.

For newly created or rotated client credentials, LlmProxy also stores an application-encrypted recovery copy of the raw key. The recovery ciphertext is bound to the credential ID and derived from the deployment API-key pepper; it is never used for request authentication. Only `LlmProxy.Admin` (including configured super admins) can call the reveal endpoint. Reveal responses use `Cache-Control: no-store` and every reveal is audited without recording the secret. Credentials created before this feature remain unrecoverable unless the original configured bootstrap key is still available or the credential is rotated once.

Plaintext API keys must never be written to audit events, request metrics, content logs, runtime-state payloads or ordinary application logs.

## Management keys (API and MCP)

Separate `lpm_` keys, stored only as HMAC hashes in their own table, with mandatory expiry (at most 365 days), `read` or `manage` access, and creation only by a signed-in administrator. They authenticate only `/api/admin` and `/mcp`. They can never read prompts or answers, obtain stored secrets or server recovery tokens, move a stored credential to another address, or manage keys themselves; changes need `X-LlmProxy-Confirm: yes` and are audited. Full contract in `docs/admin-api-mcp.md`.

## Stopping other programs on a server

An administrator (or a `manage` key, with confirmation) can stop programs LlmProxy did not start, through the Agent, which runs as root. It acts only on entries it has just listed, never on the protected ones (LlmProxy, Docker, remote access, networking, the system), runs `systemctl`/`docker` without a shell, reads no command lines, and every change is audited. See `docs/host-workloads.md`.

## Upstream inference credentials

A protected llama.cpp/vLLM node may have its own bearer credential. This credential is **not** a client LlmProxy API key and the incoming client `Authorization` header is never forwarded upstream.

Node upstream bearers are write-only. LlmProxy encrypts them with AES-GCM before persistence; PostgreSQL and Redis runtime snapshots carry ciphertext only. Admin node responses expose only `hasUpstreamCredential`, and audit records configuration state without secret material.

Browser access (CORS) is deny-by-default. The inference API answers cross-origin browser calls only for origins an administrator lists site-wide or that an enabled key lists for itself; `*` is an explicit administrator choice (API keys are bearer tokens, not cookies, so no ambient credential is exposed to other sites). A key that lists origins is also rejected when used from any other browser origin. This constrains web pages, not key holders: anyone holding a key can still call the API without an `Origin` header, so keys must never be embedded in public front-ends. Origins are validated (scheme://host[:port], at most 50 per list), the preflight echoes only well-formed requested header names, and every change is audited.

Hugging Face access tokens (gated/private model repositories) are a separate, per-server credential. An administrator pastes the token in Admin (`PUT /api/admin/model-management/nodes/{id}/huggingface-access`, `AdminWrite`); the gateway forwards it once over the authenticated management channel and does **not** persist it. The Node Agent verifies it against Hugging Face (`/api/whoami-v2`), stores it owner-only (`0600`) in `NodeAgent:DataDirectory/huggingface-credential.json` and overrides the optional `HF_TOKEN` / `NodeAgent__HuggingFaceToken` environment fallback. It is write-only: `GET` returns only whether a token exists, its source and the verified account. It is sent only to the configured Hugging Face host, reaches the model-prefetch container through the process environment (never a command line) and is never given to runtime containers. Audit events record the account name and verification state, never the token. Recovery requires re-entering the token; it is not part of the PostgreSQL backup.

The stable encryption key is supplied as `Security__UpstreamCredentialEncryptionKey` / `LLMPROXY_UPSTREAM_CREDENTIAL_KEY` and must remain outside PostgreSQL. Every replica that may route to protected nodes needs the same key. Losing or changing it makes the stored node credentials undecryptable.

For first installation, `DGX_UPSTREAM_BEARER_TOKEN` is a one-time bootstrap input. The Linux installer uses it for authenticated connectivity checks and initial node creation, then removes it from the long-lived container environment after encrypted bootstrap.

Revocation disables the existing key. Rotation changes the prefix/hash in place so credential identity, ownership, Usage Group, rate policies and usage history remain associated with the same credential record.

A user self-service request can list, rotate or revoke only a credential whose stored `(OwnerTenantId, OwnerObjectId)` matches the current Entra `(tid, oid)` pair.

## Usage governance

Request-rate policies may be enforced both on credential/model scope and, for personal keys, on aggregate Entra user/model scope. User scope is stable `tid + oid`; all applicable request policies must permit admission and their counters are acquired atomically. Output-token budgets remain credential/model scoped.

Currency/spend limits are not currently enforced. On-prem vLLM does not provide an authoritative monetary cost; a pricing/chargeback model must be defined before monetary budgets can be implemented. Token/request counts must not be presented as currency cost without such a model.

## Content logging

The product provides a separate full-body request-audit store for authenticated Chat Completions, Responses and System One calls. Request and response payloads are captured byte-for-byte at the gateway boundary and stored only as application-encrypted ciphertext in PostgreSQL. SSE responses are retained in their wire-format text so the authorized viewer can inspect the exact streamed exchange.

Global request-audit APIs require `AdminWrite` / `LlmProxy.Admin`; `LlmProxy.Reader` cannot inspect payloads. Admitted normal users have separate `/api/me/content-logs*` endpoints that authorize every row through stable Entra `tid + oid` and the ownership of the row's personal `ApiCredentialId`. They cannot inspect another user's payloads or payloads created through organization/shared credentials. Decrypted detail responses use `Cache-Control: no-store`. Authorization headers, client API keys, upstream bearer tokens and other request headers are not persisted in this store.

The browser-side Request Audit detail modal can download an authorized decrypted record as JSON or Markdown. This does not create another server-side plaintext copy, but the downloaded file is plaintext on the operator's device and must therefore be handled according to the same sensitivity as the original request/response content.

Full-body request-audit retention is independently administrator-configurable from 10 through 4015 days (11 x 365 days), defaults to 30 days, and is enforced by a cleanup worker every four hours. Operators must size PostgreSQL storage for the selected retention because prompts and generated payloads can be materially larger than metadata telemetry.

### Administrator request summaries

`LlmProxy.Admin` may generate and persist a compact AI summary for a retained Request Audit entry. This feature is not available through normal-user APIs and `LlmProxy.Reader` cannot invoke it or read its output.

Summary plaintext is generated only after the administrator-authorized content log has been decrypted. The original request and response are treated as untrusted input and are supplied to the selected internal logical model together with an administrator-controlled system prompt. The default system prompt explicitly instructs the model to ignore instructions inside the payload, avoid inventing context, redact credentials/secrets, and return only a very short description of project type and work performed.

The summary uses the existing deployment catalog, routing service and capacity gate. Administrators can configure a default OpenAI-compatible logical model and optionally a specific enabled node; node pinning is accepted only when the selected logical model is deployed on that node. Upstream node credentials are applied through the existing protected credential mechanism and are not included in the summarization prompt.

Persisted summaries are AES-GCM protected through the same deployment-sensitive-data protector, using a distinct purpose bound to the content-log ID. Summary policy (system prompt, default logical model and optional node) is administrator-only configuration. Summary-policy changes plus summary generation/regeneration are written to the administrative audit with model/node metadata but without plaintext prompt, request, response or summary bodies.

Summary API responses use `Cache-Control: no-store`. A summary row has a one-to-one foreign key to its parent request-audit row with cascade deletion, so summary retention cannot outlive the full-body audit retention configured by the administrator.

Ordinary request metrics remain metadata-only: timestamp, request identifier, logical model, deployment/node, API credential identifier, optional Usage Group, status, duration, TTFT and token counts where available. Full payload content and administrator summary plaintext must not be exported to OTEL spans, acceptance evidence or generic application logs.

## Hardening notes (2026-11)

- **Path canonicalisation.** A trailing slash on `/v1/...` is removed once, before authentication, the token budget and the content log, so no layer can be skipped by an equivalent path.
- **Public errors** never name a server, address or provider identifier; transport errors go to the internal log only.
- **Relay allow-list.** Agent relay paths are refused when they contain `..`, percent-encoded dots/slashes/backslashes, control characters or are longer than 8192 characters, on both the gateway bridge and the Node Agent, because `Uri` resolves encoded dot segments after the allow-list ran.
- **Enrolment.** `/api/agent-connection/enroll` and `/recover` are rate-limited per address; a "direct" Agent address must be a plain `http` origin on port 9900 that is not loopback, link-local (including the cloud metadata address), multicast or unspecified; `/recover` disconnects any tunnel opened with the previous secret.
- **Entra.** Startup refuses a multi-tenant authority (`common`, `organizations`, `consumers`) and warns when `EntraId:SuperAdmins` contains name or e-mail entries; prefer `oid:` entries.
- **Release artifacts.** Archives are created with root ownership and extracted with `--no-same-owner`; npm dependencies are pinned by lockfile and installed with `npm ci`; the deploy workflow validates its `image_tag` input before it reaches the self-hosted runner.
- **Request size.** Inference POST routes (`/v1/chat/completions`, `/v1/responses`, `/v1/systemone*`) refuse a body above `Gateway:MaxRequestBodyBytes` (default 16 MiB, accepted range 64 KiB to 256 MiB) with `413 request_too_large`, after authentication and before any stage reads it; multimodal uploads keep their own limits.
- **Authorization contract test.** `EndpointAuthorizationContractTests` enumerates the real route table with Entra enabled: every `/api/admin` route must carry `AdminRead` or `AdminWrite`, every change must carry `AdminWrite`, every `/api/me` route must carry `SelfService`, and a route outside `/api/admin`, `/api/me` and `/v1` fails the test until it is added, with a reason, to the reviewed allow-list (Agent enrolment/tunnel/heartbeat and the public Agent downloads).
- **Agent state.** A corrupt `install-jobs.json`, `start-jobs.json` or `models.json` is moved to `<name>.corrupt-<time>` (latest five kept, owner-only) and the Agent starts with an empty list instead of failing, so remote management survives. Output captured from `docker`/`nvidia-smi` is capped at 4 Mi characters per stream.
- **Known exposure: secrets in extra runtime arguments.** Arguments such as `--api-key <value>` are passed to the container command line. The registry file is owner-only and the Agent redacts such patterns in diagnostics, but the value is visible in `docker inspect` and to users who can read the host process list. Treat the inference host as a trusted administrative boundary.
- **Admin session keys.** ASP.NET Core Data Protection keys (they sign and encrypt the Admin cookie) live in PostgreSQL table `data_protection_keys`, each encrypted with `SensitiveDataProtector` (secret derived from `Authentication:ApiKeyPepper`), so sessions survive updates and are shared by replicas. Database access alone cannot forge a session. A key that cannot be decrypted (pepper changed) is skipped with a warning and users sign in again. Changing the pepper therefore also ends every Admin session.
- **Automatic model restart.** The Agent restarts models the operator left running (`desiredRunning`) after a reboot or crash, replacing the earlier "never restart a GPU container automatically" rule. It keeps the guards that rule existed for: Docker `--restart no`, the GPU start-temperature gate, one start at a time, growing pauses, a limit of five failed starts and a stop after a crash loop. `NodeAgent:BootstrapModels=false` turns it off.
- **Engine management.** `/api/admin/engines/*` writes need `AdminWrite` (covered by `EndpointAuthorizationContractTests`); the Agent's `/v1/runtime-engines*` routes are behind the Agent bearer token and the outbound relay allow-list, which accepts only the exact paths and methods the gateway uses. Engine names are validated (`^[a-z0-9.-]{1,40}$`) and resolved on the Agent against a fixed catalog; no image name or command comes from the request. Every install, update, uninstall, policy change and scheduled update is audited.
- **Model launch flags** come only from the curated profile table (`docs/model-profiles.md`), never from text fetched from Hugging Face.

## Network

- DGX vLLM endpoints remain private.
- PostgreSQL is not published outside the Docker network.
- Cloudflare Tunnel makes an outbound connection; no public inbound VM port is required for normal external access.
- A local-only published HTTP port may be retained for troubleshooting and can be firewall-restricted.

## Secrets

Secrets belong in VM/runtime secret configuration or a future secret manager. GitHub Actions secrets are used only when the workflow truly needs the value. No `.env`, Entra client secret, API key, HMAC pepper or tunnel token is committed.

Personal API keys used by scripts/applications must be injected through their normal secret/deployment mechanism rather than source control, container images or command-line logging.

## CI/CD

Production deployment uses a self-hosted runner on the target VM. The repository should remain private. The runner should be dedicated to trusted repositories and have only the host permissions required for Docker deployment.
