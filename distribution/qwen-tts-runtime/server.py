"""OpenAI-compatible /v1/audio/speech for one revision-pinned Qwen3-TTS model (CustomVoice, VoiceDesign or Base)."""
import asyncio
import json
import math
import os
import re
from contextlib import asynccontextmanager
from io import BytesIO
from pathlib import Path

import numpy as np
import soundfile as sf
import torch
from fastapi import FastAPI, HTTPException
from fastapi.responses import Response
from pydantic import BaseModel, ConfigDict

from contract import (FORMATS, MAX_REFERENCE_SECONDS, MIN_REFERENCE_SECONDS, check_config, plan)

MODEL_ID = os.environ.get("QWEN_TTS_MODEL_ID", "")
MODEL_SHA = os.environ.get("QWEN_TTS_MODEL_REVISION", "")
# CPU exists so the adapter can be exercised with a tiny model; the Agent always runs it on an NVIDIA GPU.
DEVICE = os.environ.get("QWEN_TTS_DEVICE", "cuda")
MAX_NEW_TOKENS = int(os.environ.get("QWEN_TTS_MAX_NEW_TOKENS", "4096"))
MAX_AUDIO_BYTES = 50 * 1024 * 1024
if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]*/[A-Za-z0-9][A-Za-z0-9_.-]*", MODEL_ID):
    raise RuntimeError("QWEN_TTS_MODEL_ID must be a Hugging Face repository ID")
if not re.fullmatch(r"[a-f0-9]{40}", MODEL_SHA):
    raise RuntimeError("Qwen3-TTS requires the Agent-pinned model revision")
SNAPSHOT = Path("/root/.cache/huggingface/hub") / ("models--" + MODEL_ID.replace("/", "--")) / "snapshots" / MODEL_SHA

_engine = None
_type = ""
_speakers: list[str] = []
_gate = asyncio.Semaphore(1)


class SpeechRequest(BaseModel):
    model_config = ConfigDict(extra="ignore")
    model: str
    input: str
    voice: str | None = None
    response_format: str | None = None
    speed: float | None = None
    instructions: str | None = None
    language: str | None = None
    task_type: str | None = None
    seed: int | None = None
    ref_audio: str | None = None
    ref_text: str | None = None


def _read_reference(data: bytes):
    try:
        with BytesIO(data) as source:
            samples, rate = sf.read(source, dtype="float32", always_2d=True)
    except Exception as exc:
        raise ValueError("ref_audio could not be decoded; use WAV, MP3, FLAC or OGG") from exc
    mono = samples.mean(axis=1)
    seconds = len(mono) / rate
    if not MIN_REFERENCE_SECONDS <= seconds <= MAX_REFERENCE_SECONDS:
        raise ValueError(f"ref_audio must last {MIN_REFERENCE_SECONDS:g} to {MAX_REFERENCE_SECONDS:g} seconds")
    return mono.astype(np.float32), int(rate)


def _encode(samples, rate: int, audio_format: str) -> bytes:
    buffer = BytesIO()
    sf.write(buffer, np.clip(samples, -1.0, 1.0), rate, format=audio_format.upper())
    return buffer.getvalue()


def _synthesize(call: dict, max_new_tokens: int = MAX_NEW_TOKENS) -> bytes:
    arguments = {"text": call["text"], "language": call["language"], "max_new_tokens": max_new_tokens}
    method = call["method"]
    if method == "generate_custom_voice":
        arguments.update(speaker=call["speaker"], instruct=call["instruct"])
    elif method == "generate_voice_design":
        arguments.update(instruct=call["instruct"])
    else:
        arguments.update(ref_audio=_read_reference(call["reference"]), ref_text=call["ref_text"],
                         x_vector_only_mode=call["x_vector_only_mode"])
    if call.get("seed") is not None:
        # One request at a time (the gate), so seeding the global generators makes a call repeatable.
        torch.manual_seed(call["seed"])
    with torch.inference_mode():
        waves, rate = getattr(_engine, method)(**arguments)
    if not waves or len(waves[0]) == 0:
        raise RuntimeError("No speech samples generated")
    return _encode(np.asarray(waves[0], dtype=np.float32), rate, call["format"])


def _probe() -> None:
    """Readiness proves a generation with the loaded weights, not just an open port."""
    call = {"text": "Hello.", "language": "english", "format": "wav"}
    if _type == "custom_voice":
        call.update(method="generate_custom_voice", speaker=_speakers[0], instruct=None)
    elif _type == "voice_design":
        call.update(method="generate_voice_design", instruct="A calm adult voice.")
    else:
        tone = [0.2 * math.sin(2 * math.pi * 220 * i / 16000) for i in range(32000)]
        call.update(method="generate_voice_clone", reference=_encode(np.asarray(tone, dtype=np.float32), 16000, "wav"),
                    ref_text=None, x_vector_only_mode=True)
    _synthesize(call, max_new_tokens=24)


@asynccontextmanager
async def lifespan(_app: FastAPI):
    global _engine, _type, _speakers
    if DEVICE == "cuda" and not torch.cuda.is_available():
        raise RuntimeError("Qwen3-TTS requires an operational NVIDIA CUDA GPU")
    config = json.loads((SNAPSHOT / "config.json").read_text(encoding="utf-8"))
    check_config(config)
    _type = config["tts_model_type"]
    _speakers = [name.lower() for name in (config.get("talker_config", {}).get("spk_id") or {})]
    from qwen_tts import Qwen3TTSModel
    _engine = await asyncio.to_thread(
        Qwen3TTSModel.from_pretrained, str(SNAPSHOT),
        device_map="cuda:0" if DEVICE == "cuda" else "cpu",
        dtype=torch.bfloat16 if DEVICE == "cuda" else torch.float32,
        attn_implementation="sdpa")
    await asyncio.to_thread(_probe)
    yield
    _engine = None


app = FastAPI(title="LlmProxy Qwen3-TTS adapter (experimental)", lifespan=lifespan)


@app.get("/health")
async def health():
    if _engine is None:
        raise HTTPException(503, "Model is not ready")
    return {"status": "ok", "model": MODEL_ID, "revision": MODEL_SHA, "type": _type, "voices": sorted(_speakers)}


@app.get("/v1/models")
async def models():
    return {"object": "list", "data": [{"id": MODEL_ID, "object": "model", "owned_by": "llmproxy"}]}


@app.post("/v1/audio/speech")
async def speech(body: SpeechRequest):
    if _engine is None:
        raise HTTPException(503, "Model is not ready")
    try:
        call = plan(model_type=_type, speakers=_speakers, model_id=MODEL_ID, request=body.model_dump())
    except LookupError as exc:
        raise HTTPException(404, str(exc)) from exc
    except ValueError as exc:
        raise HTTPException(422, str(exc)) from exc
    async with _gate:
        try:
            payload = await asyncio.to_thread(_synthesize, call)
        except ValueError as exc:
            raise HTTPException(422, str(exc)) from exc
        except torch.cuda.OutOfMemoryError as exc:
            torch.cuda.empty_cache()
            raise HTTPException(503, "Insufficient GPU memory for speech generation") from exc
        except Exception as exc:
            raise HTTPException(500, "Speech generation failed") from exc
    if len(payload) > MAX_AUDIO_BYTES:
        raise HTTPException(413, "Generated audio exceeds the response limit; split the text")
    return Response(payload, media_type=FORMATS[call["format"]])
