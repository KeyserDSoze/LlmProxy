"""Revision-pinned Diffusers image runtime (Stable Diffusion / SDXL, GPU, single request).

OpenAI-compatible `/v1/images/generations` for one installed repository. No
repository code execution, pickle weight fallback, image edits or variations.
"""
import asyncio
import base64
import json
import os
import re
import secrets
import time
from contextlib import asynccontextmanager
from io import BytesIO
from pathlib import Path

import torch
from diffusers import DiffusionPipeline
from fastapi import FastAPI, HTTPException
from pydantic import BaseModel, ConfigDict, Field
from fastapi.responses import JSONResponse
from contract import (DEFAULT_MODEL_ID, check_config, defaults, png_matches_request,
                      validate_parameters, weight_variant)


MODEL_ID = os.environ.get("DIFFUSERS_MODEL_ID", DEFAULT_MODEL_ID)
# CPU exists so the adapter can be exercised with a tiny model; the Agent always runs it on an NVIDIA GPU.
DEVICE = os.environ.get("DIFFUSERS_DEVICE", "cuda")
if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]*/[A-Za-z0-9][A-Za-z0-9_.-]*", MODEL_ID):
    raise RuntimeError("DIFFUSERS_MODEL_ID must be a Hugging Face repository ID")
MODEL_SHA = os.environ.get("DIFFUSERS_MODEL_REVISION", "")
if not re.fullmatch(r"[a-f0-9]{40}", MODEL_SHA):
    raise RuntimeError("Diffusers requires an Agent-pinned 40-character revision SHA")
MODEL_ROOT = Path("/root/.cache/huggingface/hub") / ("models--" + MODEL_ID.replace("/", "--")) / "snapshots" / MODEL_SHA
_engine = None
_gate = asyncio.Semaphore(1)


class ImageRequest(BaseModel):
    model_config = ConfigDict(extra="forbid")
    model: str = Field(min_length=1, max_length=160)
    prompt: str = Field(min_length=1, max_length=2000)
    size: str = Field(default="512x512", max_length=16)
    n: int = Field(default=1, ge=1, le=1)
    quality: str = Field(default="standard", max_length=32)
    response_format: str = Field(default="b64_json", max_length=32)
    negative_prompt: str | None = Field(default=None, max_length=1000)
    steps: int | None = Field(default=None, ge=1, le=50)
    guidance_scale: float | None = Field(default=None, ge=0, le=20)
    seed: int | None = Field(default=None, ge=0, le=2147483647)


def validate_request(req: ImageRequest) -> None:
    try:
        validate_parameters(model=req.model, prompt=req.prompt, size=req.size,
                            n=req.n, quality=req.quality,
                            response_format=req.response_format, steps=req.steps,
                            negative_prompt=req.negative_prompt, seed=req.seed,
                            guidance_scale=req.guidance_scale, expected_model=MODEL_ID)
    except LookupError as exc:
        raise HTTPException(status_code=404, detail=str(exc)) from exc
    except ValueError as exc:
        raise HTTPException(status_code=422, detail=str(exc)) from exc


def _create_image(req: ImageRequest) -> bytes:
    width, height = map(int, req.size.split("x"))
    # Unseeded requests must not repeat the same default torch generator seed.
    generator = torch.Generator(device=DEVICE).manual_seed(
        req.seed if req.seed is not None else secrets.randbelow(2**31))
    steps, guidance = defaults(MODEL_ID)
    options = {}
    if req.guidance_scale is not None or guidance is not None:
        options["guidance_scale"] = req.guidance_scale if req.guidance_scale is not None else guidance
    with torch.inference_mode():
        output = _engine(
            prompt=req.prompt, negative_prompt=req.negative_prompt,
            width=width, height=height, num_inference_steps=req.steps or steps,
            num_images_per_prompt=1, generator=generator, **options,
        )
    if len(output.images) != 1:
        raise RuntimeError("Diffusers did not return exactly one generated image")
    image = output.images[0]
    if image.size != (width, height):
        raise RuntimeError("Generated dimensions do not match request")
    buffer = BytesIO()
    image.save(buffer, format="PNG")
    payload = buffer.getvalue()
    if not png_matches_request(payload, width, height):
        raise RuntimeError("Invalid or oversized generated PNG")
    return payload


@asynccontextmanager
async def lifespan(_app: FastAPI):
    global _engine
    if DEVICE == "cuda" and not torch.cuda.is_available():
        raise RuntimeError("This image runtime requires an operational NVIDIA CUDA GPU")
    if not (MODEL_ROOT / "model_index.json").is_file():
        raise RuntimeError("Pinned Diffusers model snapshot not installed by Node Agent")
    check_config(json.loads((MODEL_ROOT / "model_index.json").read_text(encoding="utf-8")))
    variant = weight_variant([path.relative_to(MODEL_ROOT).as_posix()
                              for path in MODEL_ROOT.rglob("*") if path.is_file()])
    _engine = await asyncio.to_thread(
        DiffusionPipeline.from_pretrained, str(MODEL_ROOT),
        torch_dtype=torch.float16 if DEVICE == "cuda" else torch.float32, use_safetensors=True,
        local_files_only=True, variant=variant or None,
    )
    _engine.to(DEVICE)
    # Readiness must prove inference, rather than a container listening on a port.
    await asyncio.to_thread(_create_image, ImageRequest(
        model=MODEL_ID, prompt="a plain red square", size="512x512", steps=1))
    yield
    _engine = None
    if DEVICE == "cuda":
        torch.cuda.empty_cache()


app = FastAPI(title="LlmProxy Diffusers adapter (experimental)", lifespan=lifespan)


@app.get("/health")
async def health():
    if _engine is None:
        raise HTTPException(503, "GPU model is not ready")
    return {"status": "ok", "model": MODEL_ID, "revision": MODEL_SHA,
            "device": DEVICE, "mode": "images"}


@app.get("/v1/models")
async def models():
    return {"object": "list", "data": [
        {"id": MODEL_ID, "object": "model", "owned_by": "llmproxy"}]}


@app.post("/v1/images/generations")
async def generate(req: ImageRequest):
    validate_request(req)
    if _engine is None:
        raise HTTPException(503, "Model not yet ready")
    # Reject excess work promptly rather than queueing unbounded GPU requests.
    try:
        await asyncio.wait_for(_gate.acquire(), timeout=0.05)
    except TimeoutError as exc:
        raise HTTPException(503, "Image runtime is busy",
                            headers={"Retry-After": "1"}) from exc
    try:
        try:
            png = await asyncio.to_thread(_create_image, req)
        except torch.cuda.OutOfMemoryError as exc:
            torch.cuda.empty_cache()
            raise HTTPException(503, "Insufficient GPU memory for image generation") from exc
        except Exception as exc:
            raise HTTPException(500, "Image generation failed") from exc
    finally:
        _gate.release()
    return JSONResponse({"created": int(time.time()),
                         "data": [{"b64_json": base64.b64encode(png).decode("ascii")}]})
