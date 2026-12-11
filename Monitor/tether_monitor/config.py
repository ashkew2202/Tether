"""Monitor configuration and pseudonymous-ID validation."""
from __future__ import annotations

import re
import tomllib
from dataclasses import dataclass
from pathlib import Path

DEFAULT_DATA_ROOT = Path("C:/Users/Ansh/Documents/Metaverse SOP/Tether_Data")
DEFAULT_CONFIG_PATH = Path(__file__).resolve().parents[1] / "config.toml"


class ConfigError(Exception):
    pass


@dataclass(frozen=True)
class Config:
    data_root: Path = DEFAULT_DATA_ROOT
    adb_path: Path = Path("adb")
    tcp_port: int = 47000
    beacon_port: int = 47001
    http_port: int = 8765
    allowed_subnet: str = "192.168.0.0/16"
    headset_sessions_dir: str = "/sdcard/Android/data/com.tether.vr/files/sessions"


def _inside_git_repo(path: Path) -> bool:
    p = Path(path).resolve()
    return any((d / ".git").exists() for d in (p, *p.parents))


def load_config(path: Path | None = None) -> Config:
    path = Path(path) if path is not None else DEFAULT_CONFIG_PATH
    raw: dict = {}
    if path.is_file():
        try:
            with path.open("rb") as f:
                raw = tomllib.load(f)
        except (tomllib.TOMLDecodeError, UnicodeDecodeError) as e:
            raise ConfigError(f"Config file {path} is not valid TOML: {e}") from e
    fields = Config.__dataclass_fields__
    unknown = set(raw) - set(fields)
    if unknown:
        raise ConfigError(f"Unknown config keys: {', '.join(sorted(unknown))}")
    for key, value in raw.items():
        default = getattr(Config, key)
        want = str if isinstance(default, (Path, str)) else int
        if not isinstance(value, want) or isinstance(value, bool):
            raise ConfigError(f"Config key {key} must be a {'string' if want is str else 'whole number'}.")
    for key in ("data_root", "adb_path"):
        if key in raw:
            raw[key] = Path(raw[key])
    cfg = Config(**raw)
    if _inside_git_repo(cfg.data_root):
        raise ConfigError(
            f"data_root {cfg.data_root} is inside a git repository; "
            "participant data must live outside git."
        )
    return cfg


_PARTICIPANT = re.compile(r"P[0-9]{3}")
_OPERATOR = re.compile(r"OP[0-9]{2}")
_DEVICE = re.compile(r"[A-Za-z0-9_-]{1,16}")


def validate_ids(participant_id, session_number, operator_id, device_id) -> None:
    """Accept pseudonymous IDs only; raise ValueError with a plain message."""
    if not isinstance(participant_id, str) or not _PARTICIPANT.fullmatch(participant_id):
        raise ValueError("Participant ID must be the letter P and 3 digits, e.g. P001. Do not use names.")
    if isinstance(session_number, bool) or not isinstance(session_number, int) or not 1 <= session_number <= 99:
        raise ValueError("Session number must be a whole number from 1 to 99.")
    if not isinstance(operator_id, str) or not _OPERATOR.fullmatch(operator_id):
        raise ValueError("Operator ID must be OP and 2 digits, e.g. OP01. Do not use names.")
    if not isinstance(device_id, str) or not _DEVICE.fullmatch(device_id):
        raise ValueError("Device ID must be 1-16 characters: letters, digits, underscore or hyphen.")
