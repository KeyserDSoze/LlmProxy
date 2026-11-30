"""Pure contract of the song runtime: validation, ACE-Step request mapping and response metadata.

No GPU, PyTorch or third-party package is needed, so the contract is unit-tested in CI.
The public request is the one documented as ``POST /v1/audio/songs``.
"""
import re
import unicodedata
from dataclasses import dataclass
from urllib.parse import quote

MODEL_ID = "ACE-Step/Ace-Step1.5"

# ACE-Step's own list (acestep/constants.py VALID_LANGUAGES); "auto" is accepted as an alias of "unknown".
LANGUAGES = frozenset(
    "ar az bg bn ca cs da de el en es fa fi fr he hi hr ht hu id is it ja ko la lt ms ne nl no pa pl pt ro ru sa sk sr sv sw "
    "ta te th tl tr uk ur vi yue zh unknown".split())

# response_format -> (ACE-Step audio_format, file extension, media type)
FORMATS = {
    "mp3": ("mp3", "mp3", "audio/mpeg"),
    "wav": ("wav", "wav", "audio/wav"),
    "flac": ("flac", "flac", "audio/flac"),
    "opus": ("opus", "opus", "audio/ogg"),
}

DEFAULT_FORMAT = "mp3"
DEFAULT_DURATION = 90.0
MIN_DURATION, MAX_DURATION = 10.0, 600.0
MAX_STYLE, MAX_LYRICS, MAX_TITLE = 2000, 10000, 200
INSTRUMENTAL = "[Instrumental]"
KEY_PATTERN = re.compile(r"^[A-Ga-g][#b♯♭]?\s?(major|minor|maj|min|m)?$", re.IGNORECASE)
_CONTROL = re.compile(r"[\x00-\x08\x0b\x0c\x0e-\x1f\x7f]")


@dataclass(frozen=True)
class SongRequest:
    style: str
    lyrics: str
    title: str
    duration: float
    language: str
    response_format: str
    thinking: bool
    bpm: int | None
    key: str | None
    seed: int | None

    @property
    def instrumental(self) -> bool:
        return self.lyrics == INSTRUMENTAL


def _text(body, field, maximum, required=False, default=""):
    value = body.get(field)
    if value is None:
        if required:
            raise ValueError(f"{field} is required")
        return default
    if not isinstance(value, str):
        raise ValueError(f"{field} must be a string")
    value = value.strip()
    if required and not value:
        raise ValueError(f"{field} is required")
    if len(value) > maximum:
        raise ValueError(f"{field} must be at most {maximum} characters")
    if _CONTROL.search(value):
        raise ValueError(f"{field} contains control characters")
    return value


def parse_song(body: dict) -> SongRequest:
    """Validates a request body. Raises ValueError with a message that is safe to show to the caller."""
    if not isinstance(body, dict):
        raise ValueError("The request body must be a JSON object")
    style = _text(body, "style", MAX_STYLE, required=True)
    lyrics = _text(body, "lyrics", MAX_LYRICS)
    title = _text(body, "title", MAX_TITLE)
    # No words means an instrumental piece: ACE-Step expects this exact marker.
    if not lyrics or lyrics.lower() in {"[instrumental]", "instrumental"}:
        lyrics = INSTRUMENTAL

    duration = body.get("duration", DEFAULT_DURATION)
    if isinstance(duration, bool) or not isinstance(duration, (int, float)) or duration != duration:
        raise ValueError("duration must be a number of seconds")
    if not MIN_DURATION <= float(duration) <= MAX_DURATION:
        raise ValueError(f"duration must be between {int(MIN_DURATION)} and {int(MAX_DURATION)} seconds")

    language = str(body.get("language", "en")).strip().lower() if body.get("language") is not None else "en"
    if language == "auto":
        language = "unknown"
    if language not in LANGUAGES:
        raise ValueError("language must be one of the ACE-Step language codes (for example en, it, es, fr, de, ja) or auto")

    fmt = body.get("response_format", DEFAULT_FORMAT)
    if not isinstance(fmt, str) or fmt.lower() not in FORMATS:
        raise ValueError("response_format must be one of: " + ", ".join(FORMATS))

    thinking = body.get("thinking", False)
    if not isinstance(thinking, bool):
        raise ValueError("thinking must be true or false")

    bpm = body.get("bpm")
    if bpm is not None:
        if isinstance(bpm, bool) or not isinstance(bpm, int) or not 30 <= bpm <= 300:
            raise ValueError("bpm must be a whole number between 30 and 300")

    key = body.get("key")
    if key is not None:
        if not isinstance(key, str) or not KEY_PATTERN.match(key.strip()):
            raise ValueError("key must look like 'C major' or 'A minor'")
        key = key.strip()

    seed = body.get("seed")
    if seed is not None:
        if isinstance(seed, bool) or not isinstance(seed, int) or not 0 <= seed <= 2**31 - 1:
            raise ValueError("seed must be a whole number between 0 and 2147483647")

    return SongRequest(style, lyrics, title, float(duration), language, fmt.lower(), thinking, bpm, key, seed)


def to_ace_task(request: SongRequest) -> dict:
    """The body of ACE-Step's ``POST /release_task`` for this song: one clip, no batch, LM only when asked."""
    task = {
        "prompt": request.style,
        "lyrics": request.lyrics,
        "thinking": request.thinking,
        "vocal_language": request.language,
        "audio_format": FORMATS[request.response_format][0],
        "audio_duration": request.duration,
        "batch_size": 1,
        "use_random_seed": request.seed is None,
        # Without "thinking" the planner must not run behind our back (it would add minutes to a request).
        "use_cot_caption": request.thinking,
        "use_cot_language": request.thinking,
        "use_format": False,
    }
    if request.seed is not None:
        task["seed"] = request.seed
    if request.bpm is not None:
        task["bpm"] = request.bpm
    if request.key is not None:
        task["key_scale"] = request.key
    return task


def parse_ace_result(raw) -> tuple[str, dict]:
    """The audio URL and the metadata of the first clip of a finished task. ``raw`` is ACE-Step's ``result`` field."""
    import json
    items = json.loads(raw) if isinstance(raw, str) else raw
    if not isinstance(items, list) or not items:
        raise ValueError("ACE-Step finished without any audio")
    first = items[0]
    if not isinstance(first, dict) or not first.get("file"):
        raise ValueError("ACE-Step finished without an audio file")
    return str(first["file"]), first


def first_seed(clip: dict) -> int | None:
    """ACE-Step reports the seed(s) as a comma-separated string."""
    value = str(clip.get("seed_value", "")).split(",")[0].strip()
    return int(value) if re.fullmatch(r"\d+", value) else None


def clip_duration(clip: dict, requested: float) -> float:
    metas = clip.get("metas") if isinstance(clip.get("metas"), dict) else {}
    try:
        duration = float(metas.get("duration"))
        return duration if duration > 0 else requested
    except (TypeError, ValueError):
        return requested


def file_stem(title: str) -> str:
    """ASCII, filesystem-safe name for the download (the real title travels in filename*)."""
    folded = unicodedata.normalize("NFKD", title).encode("ascii", "ignore").decode("ascii")
    stem = re.sub(r"[^A-Za-z0-9]+", "-", folded).strip("-").lower()[:80]
    return stem or "song"


def content_disposition(title: str, extension: str) -> str:
    ascii_name = f"{file_stem(title)}.{extension}"
    if not title:
        return f'attachment; filename="{ascii_name}"'
    clean = re.sub(r"\s+", " ", re.sub(r'[\\/:*?"<>|\r\n]+', " ", title)).strip() or "song"
    return f"attachment; filename=\"{ascii_name}\"; filename*=UTF-8''{quote(clean + '.' + extension, safe='')}"
