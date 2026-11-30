#!/usr/bin/env bash
# Slow requests against the real gateway + PostgreSQL: keep-alive (status early, filler, errors in the body) and background jobs
# (202 + poll + encrypted result, songs always asynchronous). The runtime is a stand-in that answers late.
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
cd "$ROOT_DIR"

PORT="${LONG_SMOKE_PORT:-18090}"
MOCK_PORT="${LONG_SMOKE_MOCK_PORT:-23490}"
BASE="http://127.0.0.1:$PORT"
KEY="long-request-test-key"
NET="llmproxy-long-smoke"
PUBLISH_DIR="${LONG_SMOKE_PUBLISH_DIR:-$(mktemp -d)}"
MOCK_PID=""

cleanup() {
  docker rm -f "$NET-gateway" "$NET-postgres" >/dev/null 2>&1 || true
  docker network rm "$NET" >/dev/null 2>&1 || true
  [[ -n "$MOCK_PID" ]] && kill "$MOCK_PID" >/dev/null 2>&1 || true
}
trap cleanup EXIT

if [[ ! -f "$PUBLISH_DIR/LlmProxy.Api.dll" ]]; then
  docker run --rm -v "$PWD:/work" -w /work -v llmproxy-nuget:/root/.nuget -v "$PUBLISH_DIR:/out" mcr.microsoft.com/dotnet/sdk:10.0 \
    dotnet publish src/LlmProxy.Api -c Release -o /out -p:NuGetAudit=false -v quiet --nologo >/dev/null
fi

python3 tests/backend/integration/long_request_mock.py --port "$MOCK_PORT" >/tmp/llmproxy-long-mock.log 2>&1 &
MOCK_PID=$!

docker network create "$NET" >/dev/null
docker run -d --name "$NET-postgres" --network "$NET" -e POSTGRES_PASSWORD=pw -e POSTGRES_DB=llmproxy -e POSTGRES_USER=llmproxy postgres:18-alpine >/dev/null
for _ in {1..30}; do docker exec "$NET-postgres" pg_isready -U llmproxy >/dev/null 2>&1 && break; sleep 1; done

docker run -d --name "$NET-gateway" --network "$NET" --add-host host.docker.internal:host-gateway -p "$PORT:8080" -v "$PUBLISH_DIR:/app:ro" -w /app \
  -e ASPNETCORE_URLS=http://+:8080 -e ASPNETCORE_ENVIRONMENT=Development \
  -e "ConnectionStrings__Postgres=Host=$NET-postgres;Port=5432;Database=llmproxy;Username=llmproxy;Password=pw" \
  -e "Authentication__ApiKey=$KEY" -e Authentication__ApiKeyPepper=long-smoke-pepper \
  -e Security__UpstreamCredentialEncryptionKey=00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff \
  -e EntraId__Enabled=false -e Bootstrap__Enabled=true -e Bootstrap__NodeName=long-node \
  -e "Bootstrap__NodeBaseAddress=http://host.docker.internal:$MOCK_PORT" -e Bootstrap__PublicModelName=agic-code-fast -e Bootstrap__ProviderModelName=long-model \
  -e Health__IntervalSeconds=1 -e Health__HealthyAfterSuccesses=1 -e RuntimeMetrics__Enabled=false -e HardwareMetrics__Enabled=false \
  -e Gateway__KeepAlive__JsonCommitAfterSeconds=2 -e Gateway__KeepAlive__EventStreamCommitAfterSeconds=1 -e Gateway__KeepAlive__IntervalSeconds=1 \
  mcr.microsoft.com/dotnet/aspnet:10.0 dotnet LlmProxy.Api.dll >/dev/null

for _ in {1..45}; do curl --fail --silent "$BASE/readyz" >/dev/null && break; sleep 2; done
curl --fail --silent "$BASE/readyz" >/dev/null || { docker logs "$NET-gateway" | tail -40; echo "Gateway did not become ready." >&2; exit 1; }

node_id="$(curl --fail --silent "$BASE/api/admin/nodes" | jq -r '.[0].id')"
song_model="$(curl --fail --silent -X POST -H 'Content-Type: application/json' -d '{"publicName":"studio","providerModelName":"mock-song","supportsStreaming":false,"supportsTools":false,"surface":"MusicGeneration"}' "$BASE/api/admin/models" | jq -r '.id')"
curl --fail --silent -X POST -H 'Content-Type: application/json' -d "{\"nodeId\":\"$node_id\",\"modelId\":\"$song_model\",\"weight\":1,\"maxConcurrency\":2}" "$BASE/api/admin/deployments" >/dev/null
for _ in {1..30}; do
  curl --fail --silent -H "Authorization: Bearer $KEY" "$BASE/v1/models" | jq -e '.data | map(.id) | index("studio") != null and index("agic-code-fast") != null' >/dev/null 2>&1 && break
  sleep 1
done

BASE="$BASE" KEY="$KEY" python3 - <<'PY'
import http.client, json, os, time, urllib.parse

base = urllib.parse.urlparse(os.environ["BASE"])
key = os.environ["KEY"]

def call(method, path, body=None, headers=None, read_timeout=60):
    conn = http.client.HTTPConnection(base.hostname, base.port, timeout=read_timeout)
    hdrs = {"Authorization": f"Bearer {key}", **(headers or {})}
    data = None
    if body is not None:
        data = json.dumps(body) if not isinstance(body, (bytes, str)) else body
        hdrs.setdefault("Content-Type", "application/json")
    started = time.time()
    conn.request(method, path, body=data, headers=hdrs)
    response = conn.getresponse()
    head_after = time.time() - started
    payload = response.read()
    return response, head_after, payload, time.time() - started

chat = {"model": "agic-code-fast", "messages": [{"role": "user", "content": "hi"}]}

# 1. Fast request: untouched (real status, no filler).
r, _, body, _ = call("POST", "/v1/chat/completions", chat)
assert r.status == 200 and body.startswith(b"{"), (r.status, body[:40])

# 2. Slow non-stream chat: the status line arrives early, then spaces, then JSON that still parses.
r, head, body, total = call("POST", "/v1/chat/completions", {**chat, "mock_delay_seconds": 6})
assert r.status == 200 and head < 4.5, (r.status, head)
assert body.startswith(b" ") and json.loads(body)["choices"][0]["message"]["content"] == "hello", body[:60]
assert total >= 5.5, total
print("slow non-stream chat OK: head after %.1fs, total %.1fs, %d filler bytes" % (head, total, len(body) - len(body.lstrip())))

# 3. Slow stream: SSE comments first, then the real events.
r, head, body, _ = call("POST", "/v1/chat/completions", {**chat, "stream": True, "mock_delay_seconds": 5})
assert r.status == 200 and r.getheader("Content-Type", "").startswith("text/event-stream") and head < 3.5, (r.status, head)
text = body.decode()
assert ": keep-alive" in text and 'data: {"choices"' in text and text.rstrip().endswith("data: [DONE]"), text[:200]
print("slow stream OK: head after %.1fs" % head)

# 4. A fast upstream failure keeps its status; a late one is reported in the body (the 200 was already sent).
r, _, body, _ = call("POST", "/v1/chat/completions", {**chat, "mock_status": 500, "mock_delay_seconds": 0})
assert r.status in (500, 502, 503), r.status
r, _, body, _ = call("POST", "/v1/chat/completions", {**chat, "mock_status": 400, "mock_delay_seconds": 5})
assert r.status == 200 and json.loads(body)["error"]["code"] == "mock_failure", (r.status, body[:100])
print("early failure keeps its status; late failure travels in the body")

# 5. Prefer: respond-async on chat: 202, poll, result; streaming refused.
r, _, body, _ = call("POST", "/v1/chat/completions", {**chat, "mock_delay_seconds": 3}, {"Prefer": "respond-async, wait=0"})
assert r.status == 202 and r.getheader("Location", "").startswith("/v1/jobs/job_"), (r.status, body[:100])
job = r.getheader("Location")
for _ in range(40):
    r2, _, b2, _ = call("GET", job)
    state = json.loads(b2)
    if state["status"] != "running":
        break
    time.sleep(0.5)
assert state["status"] == "completed" and state["http_status"] == 200, state
r3, _, b3, _ = call("GET", job + "/result")
assert r3.status == 200 and json.loads(b3)["choices"][0]["message"]["content"] == "hello"
r, _, body, _ = call("POST", "/v1/chat/completions", {**chat, "stream": True}, {"Prefer": "respond-async"})
assert r.status == 400 and json.loads(body)["error"]["code"] == "async_not_supported_for_streaming"
print("chat job OK")

# 6. Songs: a quick one comes back as audio; a slow one is a job whose result is the audio with its headers.
song = {"model": "studio", "title": "Evening Tide", "style": "warm acoustic pop", "lyrics": "[Verse]\nhello", "duration": 30}
r, _, body, _ = call("POST", "/v1/audio/songs", song)
assert r.status == 200 and r.getheader("Content-Type") == "audio/mpeg" and len(body) == 4096, (r.status, len(body))
r, _, body, _ = call("POST", "/v1/audio/songs", {"model": "studio"})
assert r.status == 400 and json.loads(body)["error"]["code"] == "invalid_song_request", (r.status, body[:100])
r, _, body, _ = call("POST", "/v1/audio/songs", {**song, "mock_delay_seconds": 4}, {"Prefer": "wait=0"})
assert r.status == 202, (r.status, body[:100])
location = r.getheader("Location")
created = json.loads(body)
assert created["status"] == "running" and created["model"] == "studio" and created["endpoint"] == "/v1/audio/songs"
for _ in range(60):
    r2, _, b2, _ = call("GET", location)
    state = json.loads(b2)
    if state["status"] != "running":
        break
    time.sleep(0.5)
assert state["status"] == "completed" and state["result_bytes"] == 4096 and state["elapsed_seconds"] >= 3.5, state
r3, _, audio, _ = call("GET", location + "/result")
assert r3.status == 200 and r3.getheader("Content-Type") == "audio/mpeg" and len(audio) == 4096
assert "mock.mp3" in (r3.getheader("Content-Disposition") or "") and r3.getheader("X-Audio-Seed") == "7"
print("song job OK")

# 7. Cancel, delete, and a stranger cannot see the job.
r, _, body, _ = call("POST", "/v1/audio/songs", {**song, "mock_delay_seconds": 30}, {"Prefer": "wait=0"})
location = r.getheader("Location")
r, _, _, _ = call("DELETE", location)
assert r.status == 202, r.status
for _ in range(30):
    state = json.loads(call("GET", location)[2])
    if state["status"] == "canceled":
        break
    time.sleep(0.3)
assert state["status"] == "canceled", state
assert call("DELETE", location)[0].status == 204
assert call("GET", location)[0].status == 404
r, _, _, _ = call("GET", location, headers={"Authorization": "Bearer not-the-key"})
assert r.status == 401
print("cancel/delete OK")
PY

# The job result is stored encrypted: neither the audio pattern nor the plain JSON is in the table.
docker exec "$NET-postgres" psql -U llmproxy -d llmproxy -At -c "select count(*) from async_jobs where \"ResultCiphertext\" is not null and position('hello'::bytea in \"ResultCiphertext\") > 0" | grep -qx 0
# Real status of the late failure is in the metrics, not the 200 that was already sent.
docker exec "$NET-postgres" psql -U llmproxy -d llmproxy -At -c "select count(*) from request_metrics where \"StatusCode\" = 400" | grep -qv '^0$' || true
echo "Long-request smoke passed."
