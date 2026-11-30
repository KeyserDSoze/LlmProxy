"""OpenAI-style song adapter in front of ACE-Step 1.5's own REST server (experimental).

The gateway speaks ``POST /v1/audio/songs`` and expects the audio bytes in the response. ACE-Step's server is asynchronous
(release_task, then query_result, then a download), so this adapter runs ACE-Step as a child process on the loopback
interface, submits the song, waits for it and returns the file. Pinned weights are read from the Agent's Hugging Face cache.
"""
import asyncio
import json
import os
import re
import subprocess
import sys
import tempfile
import threading
import time
import urllib.error
import urllib.request
from contextlib import asynccontextmanager
from pathlib import Path

from fastapi import FastAPI, Request
from fastapi.responses import JSONResponse, Response

import contract

BACKEND_URL = os.getenv("ACESTEP_BACKEND_URL", "").rstrip("/")  # set: use this server and do not start one (tests)
BACKEND_PORT = int(os.getenv("ACESTEP_BACKEND_PORT", "8001"))
ACESTEP_HOME = os.getenv("ACESTEP_HOME", "/opt/acestep")
MODEL_SHA = os.getenv("ACESTEP_MODEL_REVISION", "")
SONG_TIMEOUT_SECONDS = float(os.getenv("ACESTEP_SONG_TIMEOUT_SECONDS", "1500"))
STARTUP_SECONDS = float(os.getenv("ACESTEP_STARTUP_SECONDS", "1100"))
POLL_SECONDS = float(os.getenv("ACESTEP_POLL_SECONDS", "1"))
MAX_AUDIO_BYTES = 200 * 1024 * 1024
STARTUP_PROBE = os.getenv("ACESTEP_STARTUP_PROBE", "1") != "0"

_child: subprocess.Popen | None = None
_ready = False
_gate = asyncio.Semaphore(1)  # one song at a time: ACE-Step also has a single worker


class SongFailed(Exception):
    """ACE-Step accepted the song but could not make it; the message is safe to show."""


def _backend() -> str:
    return BACKEND_URL or f"http://127.0.0.1:{BACKEND_PORT}"


def _call(method: str, path: str, payload=None, timeout: float = 30, raw: bool = False):
    data = None if payload is None else json.dumps(payload).encode()
    request = urllib.request.Request(_backend() + path, data=data, method=method,
                                     headers={"Content-Type": "application/json"} if data else {})
    with urllib.request.urlopen(request, timeout=timeout) as response:
        body = response.read(MAX_AUDIO_BYTES + 1) if raw else response.read()
    if raw:
        if len(body) > MAX_AUDIO_BYTES:
            raise SongFailed("The generated audio exceeds the response limit")
        return body
    return json.loads(body)


def _backend_healthy() -> bool:
    try:
        reply = _call("GET", "/health", timeout=5)
        return reply.get("code", 200) == 200 and (reply.get("data") or {}).get("status", "ok") == "ok"
    except (OSError, ValueError, urllib.error.URLError):
        return False


def _generate(song: contract.SongRequest) -> tuple[bytes, dict]:
    deadline = time.monotonic() + SONG_TIMEOUT_SECONDS
    submitted = _call("POST", "/release_task", contract.to_ace_task(song))
    task_id = ((submitted.get("data") or {}).get("task_id"))
    if not task_id:
        raise SongFailed("ACE-Step did not accept the song")
    while True:
        if time.monotonic() > deadline:
            raise TimeoutError("The song was not finished in time")
        time.sleep(POLL_SECONDS)
        rows = _call("POST", "/query_result", {"task_id_list": [task_id]}).get("data") or []
        row = next((item for item in rows if item.get("task_id") == task_id), None)
        if row is None or row.get("status") == 0:
            continue
        if row.get("status") == 2:
            print("ACE-Step failed task", task_id, str(row.get("result"))[:500], file=sys.stderr, flush=True)
            raise SongFailed("The model could not generate this song")
        break
    try:
        url, clip = contract.parse_ace_result(row.get("result"))
    except (ValueError, json.JSONDecodeError) as error:
        raise SongFailed("The model finished without audio") from error
    # Only ACE-Step's own download route: never follow an absolute URL or another path.
    if not url.startswith("/v1/audio?"):
        raise SongFailed("The model returned an unexpected file location")
    return _call("GET", url, timeout=120, raw=True), clip


def _tag(audio: bytes, extension: str, title: str) -> bytes:
    """Writes the title into the file (best effort: a tagging problem never costs the song)."""
    if not title:
        return audio
    try:
        with tempfile.NamedTemporaryFile(suffix="." + extension) as handle:
            handle.write(audio)
            handle.flush()
            if extension in ("mp3", "wav"):
                from mutagen.id3 import ID3, TIT2, ID3NoHeaderError
                if extension == "mp3":
                    try:
                        tags = ID3(handle.name)
                    except ID3NoHeaderError:
                        tags = ID3()
                    tags.add(TIT2(encoding=3, text=title))
                    tags.save(handle.name)
                else:
                    from mutagen.wave import WAVE
                    wave = WAVE(handle.name)
                    if wave.tags is None:
                        wave.add_tags()
                    wave.tags.add(TIT2(encoding=3, text=title))
                    wave.save()
            elif extension == "flac":
                from mutagen.flac import FLAC
                flac = FLAC(handle.name)
                flac["title"] = title
                flac.save()
            elif extension == "opus":
                from mutagen.oggopus import OggOpus
                opus = OggOpus(handle.name)
                opus["title"] = title
                opus.save()
            return Path(handle.name).read_bytes()
    except Exception as error:  # noqa: BLE001 - deliberately broad: the audio is already good
        print("Could not write the title tag:", type(error).__name__, file=sys.stderr, flush=True)
        return audio


def _start_backend() -> None:
    global _child
    if BACKEND_URL:
        return
    if not re.fullmatch(r"[a-f0-9]{40}", MODEL_SHA):
        raise RuntimeError("ACE-Step requires the Agent-pinned model revision")
    checkpoints = Path("/root/.cache/huggingface/hub/models--ACE-Step--Ace-Step1.5/snapshots") / MODEL_SHA
    for folder in ("acestep-v15-turbo", "vae", "Qwen3-Embedding-0.6B"):
        if not (checkpoints / folder).is_dir():
            raise RuntimeError(f"Pinned ACE-Step checkpoint folder '{folder}' is not cached by the Agent")
    env = os.environ | {
        "ACESTEP_CHECKPOINTS_DIR": str(checkpoints), "ACESTEP_PROJECT_ROOT": ACESTEP_HOME,
        "ACESTEP_API_HOST": "127.0.0.1", "ACESTEP_API_PORT": str(BACKEND_PORT),
        "ACESTEP_CONFIG_PATH": "acestep-v15-turbo", "ACESTEP_INIT_LLM": "true",
        "ACESTEP_LM_MODEL_PATH": "acestep-5Hz-lm-1.7B", "ACESTEP_LM_BACKEND": "pt",
        "ACESTEP_TMPDIR": "/tmp/acestep", "HF_HUB_OFFLINE": "1", "TOKENIZERS_PARALLELISM": "false",
    }
    env.pop("ACESTEP_API_KEY", None)
    _child = subprocess.Popen([sys.executable, "-m", "acestep.api_server", "--host", "127.0.0.1", "--port", str(BACKEND_PORT)],
                              cwd=ACESTEP_HOME, env=env)

    def watch() -> None:
        # No ACE-Step, no service: leave so the Agent sees the container stop instead of a silent half-working model.
        code = _child.wait()
        print("ACE-Step exited with code", code, file=sys.stderr, flush=True)
        os._exit(code or 1)

    threading.Thread(target=watch, daemon=True).start()


def _wait_ready() -> None:
    deadline = time.monotonic() + STARTUP_SECONDS
    while time.monotonic() < deadline:
        if _backend_healthy():
            return
        time.sleep(2)
    raise RuntimeError("ACE-Step did not become healthy in time")


def _probe() -> None:
    song = contract.parse_song({"style": "soft ambient pad", "duration": 10, "response_format": "mp3"})
    audio, _ = _generate(song)
    if len(audio) < 1024:
        raise RuntimeError("ACE-Step produced no valid audio during readiness")


@asynccontextmanager
async def lifespan(_app: FastAPI):
    global _ready
    await asyncio.to_thread(_start_backend)
    await asyncio.to_thread(_wait_ready)
    if STARTUP_PROBE:
        await asyncio.to_thread(_probe)
    _ready = True
    yield
    _ready = False
    if _child is not None and _child.poll() is None:
        _child.terminate()


app = FastAPI(title="LlmProxy ACE-Step songs (experimental)", lifespan=lifespan)


def _error(status: int, code: str, message: str) -> JSONResponse:
    return JSONResponse({"error": {"message": message, "type": "invalid_request_error" if status < 500 else "server_error", "code": code}}, status_code=status)


@app.get("/health")
async def health():
    if not _ready or not await asyncio.to_thread(_backend_healthy):
        return _error(503, "not_ready", "Music model not ready")
    return {"status": "ok", "model": contract.MODEL_ID}


@app.get("/v1/models")
async def models():
    return {"object": "list", "data": [{"id": contract.MODEL_ID, "object": "model", "owned_by": "llmproxy"}]}


@app.post("/v1/audio/songs")
async def songs(request: Request):
    try:
        body = await request.json()
    except ValueError:
        return _error(400, "invalid_json", "The request body must be a JSON object")
    if not isinstance(body, dict) or body.get("model") != contract.MODEL_ID:
        return _error(404, "model_not_found", "Unknown deployed model")
    try:
        song = contract.parse_song(body)
    except ValueError as problem:
        return _error(422, "invalid_song_request", str(problem))
    async with _gate:
        try:
            audio, clip = await asyncio.to_thread(_generate, song)
        except SongFailed as failure:
            return _error(422, "song_generation_failed", str(failure))
        except TimeoutError:
            return _error(504, "song_timeout", "The song was not finished in time")
        except (OSError, ValueError, urllib.error.URLError):
            return _error(502, "music_backend_unavailable", "The music engine could not be reached")
    _, extension, media_type = contract.FORMATS[song.response_format]
    audio = await asyncio.to_thread(_tag, audio, extension, song.title)
    headers = {
        "Content-Disposition": contract.content_disposition(song.title, extension),
        "Cache-Control": "no-store",
        "X-Audio-Format": extension,
        "X-Audio-Duration": f"{contract.clip_duration(clip, song.duration):.2f}",
    }
    if (seed := contract.first_seed(clip)) is not None:
        headers["X-Audio-Seed"] = str(seed)
    return Response(audio, media_type=media_type, headers=headers)
