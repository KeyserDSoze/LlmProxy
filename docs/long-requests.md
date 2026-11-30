# Long requests: keep-alive and background jobs

A reverse proxy in front of the gateway (Cloudflare Tunnel) cuts a connection that is silent for about 100 seconds and answers the client **HTTP 524**. A model can legitimately stay silent longer: a 100K-token prompt may need minutes of prefill before the first token, a reasoning model may think for minutes before a non-streamed answer, a song takes minutes. The gateway has two tools, chosen by the shape of the answer.

Verified on a real Cloudflare quick tunnel (not on the production hostname): a silent origin is cut with 524 at about 120 s; the same call survives 150 s with SSE comments, with spaces after a JSON head, and with the head sent only after 60 s.

## 1. Keep-alive (automatic)

While the gateway waits for the inference node, it sends the response head and then one harmless byte at an interval.

| Answer | Starts after | Filler (every 25 s) | Why it is safe |
| --- | --- | --- | --- |
| Stream (`stream: true`) on chat and responses | 15 s | `: keep-alive` SSE comment | clients ignore SSE comments |
| JSON, not streamed: chat, responses, images, embeddings, transcriptions with `json`/`verbose_json` | 60 s | one space | whitespace before a JSON value is valid; the SDK parses the body as usual |

Not covered, by design: binary audio (`/v1/audio/speech`, songs) and the plain-text transcript formats (`text`, `srt`, `vtt`; `vtt` must start with `WEBVTT`): filler would corrupt them. Use a job (below). System One answers in seconds and has no keep-alive.

What changes for the client:

- Before the start time nothing is sent, so a request that fails early (no capacity, node down, `429`) still returns its real status code and the gateway can still fail over to another deployment.
- After it the `200` is already sent. If the node then fails, the error travels **in the body**: an OpenAI-style `{"error": {...}}` object for JSON, or `data: {"error": ...}` followed by `data: [DONE]` for a stream. The real status stays in the gateway metrics (`request_metrics.StatusCode`). A failover is still possible until real content has been written (the filler is not content); once content is flowing a failure cuts the connection, as before.
- A request that already started its real answer is never touched.

Settings (environment variables of the gateway container, or `appsettings`):

| Variable | Default | Meaning |
| --- | --- | --- |
| `Gateway__KeepAlive__Enabled` | `true` | switches it off everywhere |
| `Gateway__KeepAlive__JsonCommitAfterSeconds` | 60 | 1-90; keep below the proxy limit |
| `Gateway__KeepAlive__EventStreamCommitAfterSeconds` | 15 | 1-90 |
| `Gateway__KeepAlive__IntervalSeconds` | 25 | 1-90 |

## 2. Background jobs (`Prefer: respond-async`)

For requests that take minutes, or when the client cannot hold a connection, send `Prefer: respond-async` ([RFC 7240](https://www.rfc-editor.org/rfc/rfc7240)) on `/v1/chat/completions`, `/v1/responses`, `/v1/images/generations`, `/v1/audio/speech`, `/v1/audio/transcriptions`, `/v1/audio/translations` or `/v1/embeddings`. **Songs always run as jobs.** A streamed request cannot (`400 async_not_supported_for_streaming`).

```http
POST /v1/chat/completions
Prefer: respond-async, wait=30        <- optional: hold the connection up to 30 s (0-55; default 2)

HTTP/1.1 202 Accepted
Location: /v1/jobs/job_4f1c0e...
Preference-Applied: respond-async
Retry-After: 5
{"id":"job_4f1c0e...","object":"llmproxy.job","status":"running","endpoint":"/v1/chat/completions","model":"agic-code-fast","created_at":1796060655,"elapsed_seconds":0.1,"url":"/v1/jobs/job_4f1c0e..."}
```

If the job finishes within `wait` (or fails at once, for example `400` validation or `404 model_not_found`) the answer is returned **directly**, exactly as a synchronous call, and nothing is stored.

| Call | Answer |
| --- | --- |
| `GET /v1/jobs/{id}` | `status`: `running`, `completed`, `failed`, `canceled`; `elapsed_seconds`; `http_status` and `result_bytes` when finished; `error.code` (`canceled`, `job_timeout`, `result_too_large`, `gateway_restarted`, `upstream_NNN`). **No percentage**: the engines report none. |
| `GET /v1/jobs/{id}/result` | the stored answer exactly as the synchronous call would have returned it: the same status code, `Content-Type`, `Content-Disposition`, `X-Audio-*`, body. `409 job_not_finished` while running, `410` if canceled. A failed job returns the runtime's own error (for example `400`). |
| `DELETE /v1/jobs/{id}` | cancels a running job (the call to the runtime is aborted) or deletes a finished one with its result |
| `GET /v1/jobs` | the caller's jobs, newest first |

How it works: the job calls the gateway's own public route over loopback with the caller's original headers, so authentication, rate limits and quotas, model routing, capacity, request metrics and the content log are exactly those of a normal request and nothing is counted twice (the request that created the job is answered before any of them). The Authorization header is kept only in memory until the job ends.

Safety and limits:

- **The result is a prompt's answer, so it is stored only encrypted** (AES-GCM, key derived from `Authentication__ApiKeyPepper`, bound to the job id) in `async_jobs`, never in clear and never in logs. Only the credential that created the job can read, list or delete it (`404` for anyone else); an administrator's Playground jobs belong to that administrator.
- Results expire after **24 hours** (`AsyncJobs__RetentionHours`, 1-168) and are deleted by a worker every ten minutes. At most 100 MiB per result (`AsyncJobs__MaxResultMegabytes`), 4 running jobs per key (`AsyncJobs__MaxPerOwner`), 16 per gateway (`AsyncJobs__MaxRunning`), 45 minutes per job (`AsyncJobs__MaxMinutes`); beyond them `429 too_many_jobs` / `job_queue_full`.
- A job runs on the gateway replica that accepted it. If that process restarts, its running jobs become `failed` with `gateway_restarted` (the client simply submits again). Cancel works on the replica that runs the job (`409 job_runs_elsewhere` otherwise). There is no queue: when capacity is exhausted the job fails with the usual `429 capacity_exhausted` as its result.
- Migration `AddAsyncJobs` creates the table (nothing to do on upgrade).

The Admin Playground uses the same mechanism through `/api/admin/testing/songs` and `/api/admin/testing/jobs/{id}`: it polls, shows the elapsed time, offers *Cancel*, and plays the result.

## Not built

- A real queue with position and estimated wait.
- Progress percentages (the engines do not report them).
- Webhooks when a job finishes.
- An Admin list of everyone's jobs (administrators only see their own Playground jobs).
