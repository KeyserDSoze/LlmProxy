"""Files of a CTranslate2 Whisper repository. Tested in CI without a model."""

CONFIG_FILE = "config.json"
_FILES = ("config.json", "model.bin", "tokenizer.json", "preprocessor_config.json",
          "vocabulary.json", "vocabulary.txt")


def select_files(names: list[str]) -> list[str]:
    """CTranslate2 reads its own binary format (not a pickle); nothing else in the repository is downloaded."""
    files = [name for name in names if name in _FILES]
    if "model.bin" not in files or "config.json" not in files:
        raise ValueError("This is not a CTranslate2 Whisper repository (model.bin and config.json are required). "
                         "Choose a faster-whisper / -ct2 conversion.")
    return files


def check_config(config: dict) -> None:
    if "lang_ids" not in config:
        raise ValueError("This CTranslate2 model is not a Whisper model.")
