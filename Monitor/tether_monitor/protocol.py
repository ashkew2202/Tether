"""Wire protocol: newline-delimited UTF-8 JSON, one object per line, with a ``type`` field."""
from __future__ import annotations

import json

from .schema import DELEGATION_PERMISSIONS, HEADERS

BEACON_PORT = 47001
TCP_PORT = 47000

_EVENT_KEYS = list(HEADERS["events.csv"])

REQUIRED: dict[str, tuple[str, ...]] = {
    # monitor -> broadcast
    "beacon": ("host", "port", "pair"),
    # app -> monitor
    "hello": ("device_id", "device_model", "app_version", "pair"),
    "status": ("phase", "condition_id", "task_id", "input_mode", "hands_tracked",
               "progress", "fps", "tracking_lost_pct", "session_uid"),
    "sample": ("t", "head", "left", "right", "gaze", "hands"),
    "event": tuple(_EVENT_KEYS),
    "chain": ("file", "n", "bytes", "hash"),
    "session_closed": ("session_uid", "manifest"),
    "error": ("message",),
    "ack": ("cmd", "ok", "message"),
    # monitor -> app
    "start_session": (),
    "pause": (),
    "resume": (),
    "skip_task": (),
    "mark_trial_bad": ("reason",),
    "end_session": (),
}


class ProtocolError(ValueError):
    pass


def _check(msg: dict) -> None:
    t = msg.get("type")
    if t not in REQUIRED:
        raise ProtocolError(f"unknown message type: {t!r}")
    missing = [k for k in REQUIRED[t] if k not in msg]
    if missing:
        raise ProtocolError(f"{t}: missing keys {missing}")
    if t == "event" and msg["delegation_permission"] not in DELEGATION_PERMISSIONS:
        raise ProtocolError(f"event: bad delegation_permission {msg['delegation_permission']!r}")


def encode(msg: dict) -> bytes:
    _check(msg)
    return json.dumps(msg, ensure_ascii=False, separators=(",", ":")).encode("utf-8") + b"\n"


def decode(line: bytes | str) -> dict:
    if isinstance(line, str):
        line = line.encode("utf-8")
    try:
        msg = json.loads(line.decode("utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError) as e:
        raise ProtocolError(f"bad JSON: {e}") from e
    if not isinstance(msg, dict):
        raise ProtocolError("message is not a JSON object")
    _check(msg)
    return msg
