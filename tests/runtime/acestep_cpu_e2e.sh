#!/usr/bin/env bash
# ACE-Step from nothing to a song, on a machine without a GPU: the real Node Agent builds the image and downloads the
# weights, then the container starts as the Agent would start it (minus the GPU) and has to make one real song.
set -Eeuo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
WORK="$(mktemp -d)"
STAGE="publishing the Agent"
AGENT_PID=""

annotate() { sed 's/%/%25/g' | cut -c1-300 | awk '{printf "%s%%0A", $0}'; }
finish() {
  local code=$?
  if (( code != 0 )); then
    {
      echo "failed while $STAGE (exit $code)"
      df -h / | tail -1
      free -g | head -2
      [[ -f "$WORK/job.json" ]] && jq -r '"job: \(.status) \(.detail)\n\(.error // "")"' "$WORK/job.json" | tail -n 25
      docker logs song 2>&1 | grep -vE '^\s*$|GET /health' | tail -n 45
    } > "$WORK/report.txt" || true
    cat "$WORK/report.txt"
    [[ -n "${GITHUB_ACTIONS:-}" ]] && echo "::error title=ACE-Step end to end::$(annotate < "$WORK/report.txt")"
  fi
  docker rm -f song >/dev/null 2>&1 || true
  [[ -n "$AGENT_PID" ]] && kill "$AGENT_PID" 2>/dev/null || true
}
trap finish EXIT

arch="$(uname -m)"; [[ "$arch" == aarch64 ]] && rid=linux-arm64 || rid=linux-x64
dotnet publish "$ROOT/src/LlmProxy.NodeAgent" -c Release -r "$rid" --self-contained -o "$WORK/agent" -v quiet
cp -r "$ROOT/distribution/acestep-runtime" "$WORK/agent/"

STAGE="starting the Agent"
cache="$WORK/cache"; mkdir -p "$cache"
( cd "$WORK/agent" && exec env NodeAgent__BearerToken=e2e-token NodeAgent__DataDirectory="$WORK/data" \
    NodeAgent__ModelCacheDirectory="$cache" ASPNETCORE_URLS=http://127.0.0.1:9900 ./LlmProxy.NodeAgent ) > "$WORK/agent.log" 2>&1 &
AGENT_PID=$!
api() { curl -fsS -H 'Authorization: Bearer e2e-token' -H 'Content-Type: application/json' "$@"; }
for _ in {1..30}; do api http://127.0.0.1:9900/v1/models >/dev/null 2>&1 && break; sleep 2; done

STAGE="installing through the Agent (image build and weight download)"
api -X POST http://127.0.0.1:9900/v1/models/install-jobs -d '{"catalogModelId":"ace-step-1-5-music",
  "providerModelName":"ACE-Step/Ace-Step1.5","port":18000,"tensorParallelSize":1,"runtime":"acestep"}' > "$WORK/job.json"
id="$(jq -r .id "$WORK/job.json")"
for _ in {1..360}; do
  api "http://127.0.0.1:9900/v1/models/install-jobs/$id" > "$WORK/job.json"
  status="$(jq -r .status "$WORK/job.json")"
  [[ "$status" == completed || "$status" == failed || "$status" == cancelled ]] && break
  sleep 10
done
[[ "$status" == completed ]]
image="$(docker images --format '{{.Repository}}:{{.Tag}}' llmproxy-acestep | head -n 1)"
sha="$(ls "$cache/hub/models--ACE-Step--Ace-Step1.5/snapshots" | head -n 1)"
echo "installed $image at $sha"; du -sh "$cache"; df -h / | tail -1

STAGE="loading the model and making the first song on CPU"
docker run -d --name song -p 127.0.0.1:18000:8000 -v "$cache:/root/.cache/huggingface" \
  -e "ACESTEP_MODEL_REVISION=$sha" -e HF_HUB_OFFLINE=1 \
  -e ACESTEP_SONG_TIMEOUT_SECONDS=4800 -e ACESTEP_STARTUP_SECONDS=1800 "$image" >/dev/null
ready=false
for _ in {1..600}; do
  curl -fsS http://127.0.0.1:18000/health >/dev/null 2>&1 && { ready=true; break; }
  [[ "$(docker inspect -f '{{.State.Running}}' song)" == true ]] || break
  sleep 10
done
[[ "$ready" == true ]]

STAGE="asking for a song through the public request"
curl -fsS --max-time 4800 -D "$WORK/headers" -o "$WORK/song.mp3" http://127.0.0.1:18000/v1/audio/songs \
  -H 'Content-Type: application/json' -d '{"model":"ACE-Step/Ace-Step1.5","style":"upbeat pop, female vocal",
  "lyrics":"[verse]\nThe morning light is coming through","duration":10,"title":"Check","response_format":"mp3"}'
grep -i '^content-type: audio/mpeg' "$WORK/headers"
size="$(stat -c %s "$WORK/song.mp3")"; (( size > 50000 ))
echo "song made: $size bytes"
[[ -n "${GITHUB_ACTIONS:-}" ]] && echo "::notice title=ACE-Step end to end::installed by the Agent and made a $size byte song on $arch CPU"
