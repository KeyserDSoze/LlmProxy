# Music generation: `POST /v1/audio/songs`

Status: **implemented in source, experimental, not yet validated on the real DGX Spark.** The gateway side (routing, validation, capacity, metrics, Admin, Help, Playground) and the adapter contract are covered by CI. What CI cannot prove is that ACE-Step builds and generates on the target GPU: that needs the first install on the Spark.

## The endpoint

OpenAI has no music API, so this endpoint is an LlmProxy extension in the style of `/v1/audio/speech`: JSON in, the audio file out.

```http
POST /v1/audio/songs
Authorization: Bearer <api key>
Content-Type: application/json

{
  "model": "studio",
  "title": "Evening Tide",
  "style": "warm acoustic pop, 90 BPM, soft female vocal",
  "lyrics": "[Verse]\nThe lights come on along the shore\n[Chorus]\nCarry me home on the evening tide",
  "duration": 60,
  "language": "en",
  "response_format": "mp3"
}
```

| Field | Required | Meaning |
| --- | --- | --- |
| `model` | yes | Public (logical) name of a model of kind `music`. Never a chat or image alias. |
| `style` | yes | Genre, mood, instruments, tempo. Up to 2000 characters. |
| `lyrics` | no | The words, optionally with section tags (`[Verse]`, `[Chorus]`, `[Bridge]`). Up to 10 000 characters. **Empty or `[Instrumental]` means an instrumental piece.** |
| `title` | no | Names the download (`Content-Disposition`) and is written into the file's tags (ID3 for mp3/wav, Vorbis comment for flac/opus). Up to 200 characters. |
| `duration` | no | Seconds, 10 to 600. Default 90. |
| `language` | no | Language of the lyrics: an ACE-Step code (`en`, `it`, `es`, `fr`, `de`, `ja`, `zh`, `yue`, ...) or `auto`. Default `en`. |
| `response_format` | no | `mp3` (default), `wav`, `flac` or `opus`. |
| `bpm`, `key`, `seed`, `thinking` | no | Runtime hints: tempo (30-300), key (`A minor`), a seed for a repeatable result, `thinking: true` to let the 1.7B planner write the structure first (slower). Checked by the runtime, which answers `422 invalid_song_request` with the field name. |

**Response**: `202` with the job (see below); the finished job's result is not JSON but HTTP 200 with the audio bytes, `Content-Type` (`audio/mpeg`, `audio/wav`, `audio/flac`, `audio/ogg`), `Content-Disposition: attachment; filename="evening-tide.mp3"; filename*=UTF-8''...` and, when the runtime reports them, `X-Audio-Format`, `X-Audio-Duration` (seconds) and `X-Audio-Seed`. `Cache-Control: no-store`.

Errors use the usual JSON shape: `400 invalid_song_request` (gateway validation), `404 model_not_found`, `503 model_not_running`, `429 capacity_exhausted` / `rate_limit_exceeded` / `too_many_jobs`, `422 song_generation_failed` / `invalid_song_request` (runtime), `504 song_timeout`. Failures of the background run are the job's result.

```bash
curl -i -X POST "$BASE_URL/v1/audio/songs" \
  -H "Authorization: Bearer $LLMPROXY_API_KEY" -H "Content-Type: application/json" \
  -d '{"model":"studio","title":"Evening Tide","style":"warm acoustic pop","lyrics":"[Verse]\nHello","duration":60}'
# HTTP/1.1 202 Accepted   Location: /v1/jobs/job_4f1c0e...
curl "$BASE_URL/v1/jobs/job_4f1c0e..." -H "Authorization: Bearer $LLMPROXY_API_KEY"            # status
curl "$BASE_URL/v1/jobs/job_4f1c0e.../result" -H "Authorization: Bearer $LLMPROXY_API_KEY" --output song.mp3
```

It is also listed in `GET /v1/models/details` (`type: "music"`, input `text`, output `audio`, endpoint `/v1/audio/songs`), `GET /v1/modalities`, Admin → *Music*, the Playground *Music* tab and Help → *Music*.

## A song is a background job

A song takes minutes, so `POST /v1/audio/songs` **always** runs as a job (`docs/long-requests.md`): the gateway answers `202 Accepted` with `Location: /v1/jobs/job_...` and the client polls `GET /v1/jobs/{id}` (`running`, `completed`, `failed`, `canceled`, with the seconds elapsed: there is no percentage), then downloads `GET /v1/jobs/{id}/result`, which is the audio with its `Content-Type`, `Content-Disposition` and `X-Audio-*` headers. `DELETE` cancels it. `Prefer: wait=N` (0-55, default 2) holds the connection so a very short song, or an immediate error such as `400 invalid_song_request` or `404 model_not_found`, comes back directly instead of as a job.

- Nothing depends on how long the connection lives: Cloudflare Tunnel's ~100 s limit and client timeouts no longer matter.
- The result is stored encrypted for 24 hours, readable only by the key that asked, and deleted after that or on `DELETE`.
- One song at a time per runtime: ACE-Step has a single worker. Further jobs wait for gateway capacity (`maxConcurrency` 1) or fail with `429 capacity_exhausted`.
- A gateway restart fails the jobs it was running (`gateway_restarted`); the runtime may still finish the song it started.

## Runtime: ACE-Step 1.5

The first curated model is **ACE-Step 1.5** (`ACE-Step/Ace-Step1.5`, MIT licence): a diffusion music model with a 1.7B language-model planner, multilingual lyrics, up to 10 minutes of audio. The turbo configuration (8 inference steps) is installed.

```text
client -> gateway /v1/audio/songs -> Agent relay -> container llmproxy-acestep:0.1
                                                     |- adapter (FastAPI, :8000): validation, one song at a time, tags
                                                     `- ACE-Step api_server (127.0.0.1:8001)
                                                          release_task -> query_result -> download
```

- **Adapter** (`distribution/acestep-runtime/`): `contract.py` (pure validation and ACE-Step mapping, unit-tested without a GPU), `server.py` (turns ACE-Step's asynchronous task API into one synchronous call, writes the title tag, hides internal errors), `Dockerfile` (x86_64, CUDA 12.8) and `Dockerfile.arm64` (DGX Spark, CUDA 13). Both build ACE-Step from the **exact reviewed commit** with its own lock file (`uv sync --frozen`), which selects torch 2.10 for CUDA 12.8 / 13.0.
- **Weights**: the Agent downloads a pinned snapshot (9.4 GiB: DiT turbo 4.5, LM 1.7B 3.5, text encoder 1.1, VAE 0.3) at the reviewed commit, by an **exact file allow-list**; no other script, pickle or archive is fetched, and a repository that lost a required file fails before anything is downloaded. At run time the container is offline (`HF_HUB_OFFLINE=1`). The model repository carries two Python files that ACE-Step executes (`trust_remote_code`); they are part of the pinned commit.
- **Readiness**: the container becomes healthy only after ACE-Step is up *and* a 10-second probe song has been generated, so a half-working model never takes traffic. First start takes minutes (model load plus probe).
- **GPU**: one NVIDIA GPU (`gpuDevices` is `0` by default). Like Diffusers, a fixed profile: no context, parallelism or output-length controls and no *Capacity* button. Like the other GPU runtimes it has no implicit Docker restart policy (`RequiresManualGpuRestart`); the Agent's guarded bootstrap decides.
- **Privacy**: the request body (lyrics, style) is not copied to logs. The content-log middleware treats this path like images and speech: metadata only, the audio response is never stored.

## Install

Admin → *Music* → *Discover & install* → **ACE-Step 1.5 — Song generation**. The Agent needs Docker with the NVIDIA runtime and the new release (it must know the `acestep` runtime and ship `acestep-runtime/`); an older Agent does not know the `acestep` runtime and rejects the install, so upgrade it first. The image is built on the server the first time (several minutes, large download of Python wheels) and the model is published under the name you choose, in the Music workspace only.

## Other open models considered

| Model | Licence | Note |
| --- | --- | --- |
| ACE-Step 1.5 | MIT | chosen first: vocals + lyrics, multilingual, up to 10 min, official aarch64 support |
| YuE | model card terms to be read; earlier release CC BY-NC | stronger lyric-to-song, heavy; check the licence before any commercial use |
| HeartMuLa | Apache-2.0 | candidate for a second runtime |
| Stable Audio Open, MusicGen | non-commercial / research terms | instrumentals and effects only, no lyrics |
| Demucs | MIT | stem separation, a different kind of tool (not generation) |

## What remains to validate

1. Build `Dockerfile.arm64` natively on the Spark and generate a first song (time per second of audio, memory, quality for Italian lyrics).
2. Measure the real `maxConcurrency` (one) and the GPU memory next to a chat model on the same unified memory.
3. Measure real song times to size `AsyncJobs__MaxMinutes` and the per-key job limit.
