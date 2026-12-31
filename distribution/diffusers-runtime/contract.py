"""Dependency-free public image runtime contract: request validation, loadable pipelines and downloadable files.

Tested in CI without requiring a downloaded model or an NVIDIA GPU.
"""
import struct

DEFAULT_MODEL_ID = "segmind/SSD-1B"
SUPPORTED_SIZES = frozenset({"512x512", "768x768", "1024x1024"})
# Pipelines the pinned diffusers version loads and this adapter knows how to call.
SUPPORTED_PIPELINES = frozenset({"StableDiffusionPipeline", "StableDiffusionXLPipeline"})
PNG_HEADER = b"\x89PNG\r\n\x1a\n"
MAX_PNG_BYTES = 8 * 1024 * 1024
MAX_STEPS = 50
_WEIGHT_FOLDERS = ("unet", "vae", "text_encoder", "text_encoder_2", "safety_checker")
_DATA_FOLDERS = _WEIGHT_FOLDERS + ("scheduler", "tokenizer", "tokenizer_2", "feature_extractor")
_PLAIN = ("model", "diffusion_pytorch_model")

CONFIG_FILE = "model_index.json"


def _variant_of(filename: str) -> str | None:
    """'' for plain weights, 'fp16' for the half-precision copy, None for anything else (EMA, other variants)."""
    stem = filename[: -len(".safetensors")]
    base, _, rest = stem.partition(".")
    base = base.split("-0")[0]
    if base not in _PLAIN:
        return None
    if not rest:
        return ""
    return "fp16" if rest == "fp16" or rest.startswith("fp16-") else None


def weight_variant(names: list[str]) -> str:
    """Which weights to use for every component: 'fp16' when all components publish it, otherwise the plain files."""
    published: dict[str, set[str]] = {}
    for name in names:
        folder, separator, filename = name.partition("/")
        if not separator or folder not in _WEIGHT_FOLDERS or not filename.endswith(".safetensors"):
            continue
        variant = _variant_of(filename)
        if variant is not None:
            published.setdefault(folder, set()).add(variant)
    pickled = {name.partition("/")[0] for name in names
               if name.partition("/")[0] in _WEIGHT_FOLDERS and name.endswith((".bin", ".ckpt", ".pt"))}
    if "unet" not in published or pickled - set(published):
        raise ValueError("This repository has no complete safetensors weights in the Diffusers layout "
                         "(pickle checkpoints and single-file repacks are not loaded).")
    for variant in ("fp16", ""):
        if all(variant in found for found in published.values()):
            return variant
    raise ValueError("The components publish different weight precisions; this repository cannot be loaded.")


def select_files(names: list[str]) -> list[str]:
    if "model_index.json" not in names:
        raise ValueError("This is not a Diffusers repository (model_index.json is missing).")
    variant = weight_variant(names)
    selected = ["model_index.json"]
    for name in names:
        folder, separator, filename = name.partition("/")
        if not separator or folder not in _DATA_FOLDERS or "/" in filename:
            continue
        if filename.endswith(".safetensors"):
            if _variant_of(filename) == variant:
                selected.append(name)
        elif filename.endswith((".json", ".txt", ".model", ".vocab", ".merges")):
            selected.append(name)
    return selected


def check_config(index: dict) -> None:
    """Refuses pipelines this adapter cannot call and any component that would load code shipped by the repository."""
    pipeline = index.get("_class_name")
    if not isinstance(pipeline, str) or pipeline not in SUPPORTED_PIPELINES:
        raise ValueError(f"Pipeline {pipeline!r} is not supported by this engine; "
                         "supported: Stable Diffusion and Stable Diffusion XL.")
    for name, component in index.items():
        # "stable_diffusion" names diffusers' own pipeline module (the SD safety checker), not a file of the repository.
        if not name.startswith("_") and isinstance(component, list) and \
                component[0] not in (None, "diffusers", "transformers", "stable_diffusion"):
            raise ValueError(f"Component {name} needs code from the repository, which is never executed.")


def defaults(model_id: str) -> tuple[int, float | None]:
    """Distilled models (turbo, lightning) work with a few steps and no guidance; others use the pipeline default."""
    name = model_id.lower()
    return (4, 0.0) if ("turbo" in name or "lightning" in name) else (20, None)


def validate_parameters(*, model: str, prompt: str, size: str, n: int,
                        quality: str, response_format: str, steps: int | None,
                        negative_prompt: str | None, seed: int | None,
                        guidance_scale: float | None = None, expected_model: str = DEFAULT_MODEL_ID) -> None:
    if model != expected_model:
        raise LookupError("Unknown image model")
    if not isinstance(prompt, str) or not 1 <= len(prompt) <= 2000:
        raise ValueError("Prompt must contain 1–2000 characters")
    if size not in SUPPORTED_SIZES:
        raise ValueError("Supported sizes: 512x512, 768x768, 1024x1024")
    if n != 1 or quality != "standard" or response_format != "b64_json":
        raise ValueError("Only one standard-quality b64_json image is supported")
    if steps is not None and (not isinstance(steps, int) or not 1 <= steps <= MAX_STEPS):
        raise ValueError(f"Steps must be between 1 and {MAX_STEPS}")
    if guidance_scale is not None and not 0 <= guidance_scale <= 20:
        raise ValueError("guidance_scale must be between 0 and 20")
    if negative_prompt is not None and len(negative_prompt) > 1000:
        raise ValueError("Negative prompt is too long")
    if seed is not None and not 0 <= seed <= 2147483647:
        raise ValueError("Seed is outside the supported range")


def png_matches_request(payload: bytes, width: int, height: int) -> bool:
    if len(payload) < 24 or len(payload) > MAX_PNG_BYTES:
        return False
    if not payload.startswith(PNG_HEADER) or payload[12:16] != b"IHDR":
        return False
    return struct.unpack(">II", payload[16:24]) == (width, height)
