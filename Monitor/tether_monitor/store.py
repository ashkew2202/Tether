"""Data store layout, session folders, index/log CSVs and counterbalancing."""
from __future__ import annotations

import csv
import itertools
import os
import re
import stat
import tempfile
from datetime import datetime, timezone
from pathlib import Path

from .config import validate_ids
from .schema import TASK_IDS

INDEX_HEADER = ["participant_id", "first_seen_utc", "sessions", "last_session", "last_status"]
LOG_HEADER = ["utc", "participant_id", "session_id", "operator_id", "device_id", "action", "notes"]

_COLLAB_IDS = sorted(t for t in TASK_IDS if t.startswith("collab_"))
_COLLAB_PERMS = [list(p) for p in itertools.permutations(_COLLAB_IDS)]  # lexicographic


class SessionExistsError(Exception):
    pass


def participant_seq(pid: str) -> int:
    m = re.fullmatch(r"P([0-9]{3})", pid) if isinstance(pid, str) else None
    if not m:
        raise ValueError("Participant ID must be the letter P and 3 digits, e.g. P001.")
    return int(m.group(1))


def counterbalance(participant_seq: int) -> tuple[str, str, list[str]]:
    n = participant_seq
    condition = "HL" if n % 2 == 1 else "LH"
    inp = "CH" if ((n - 1) // 2) % 2 == 0 else "HC"
    return condition, inp, list(_COLLAB_PERMS[(n - 1) % 6])


def _utc_now() -> str:
    return datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def _write_csv_atomic(path: Path, rows: list[list[str]]) -> None:
    fd, tmp = tempfile.mkstemp(dir=path.parent, prefix=path.name + ".", suffix=".tmp")
    try:
        with os.fdopen(fd, "w", newline="", encoding="utf-8") as f:
            csv.writer(f, lineterminator="\r\n").writerows(rows)
            f.flush()
            os.fsync(f.fileno())
        os.replace(tmp, path)
    except BaseException:
        if os.path.exists(tmp):
            os.unlink(tmp)
        raise


def _read_csv(path: Path) -> list[list[str]]:
    with path.open(newline="", encoding="utf-8") as f:
        return list(csv.reader(f))


class DataStore:
    def __init__(self, root: Path):
        self.root = Path(root)

    @property
    def index_path(self) -> Path:
        return self.root / "Participants_Index.csv"

    @property
    def log_path(self) -> Path:
        return self.root / "Collection_Log.csv"

    def ensure_layout(self) -> None:
        for d in ("Raw", "Live", "QualityReports"):
            (self.root / d).mkdir(parents=True, exist_ok=True)
        if not self.index_path.exists():
            _write_csv_atomic(self.index_path, [INDEX_HEADER])
        if not self.log_path.exists():
            _write_csv_atomic(self.log_path, [LOG_HEADER])

    def next_session_number(self, pid: str) -> int:
        folder = self.root / "Raw" / pid
        nums = [int(m.group(1)) for p in folder.glob("S[0-9][0-9]_*")
                if (m := re.match(r"S([0-9]{2})_", p.name))] if folder.is_dir() else []
        return max(nums, default=0) + 1

    def raw_dir(self, pid, session_id, date, device_id, condition_order, input_order) -> Path:
        if not isinstance(session_id, str) or not re.fullmatch(r"S[0-9]{2}", session_id):
            raise ValueError("Session ID must be S and 2 digits, e.g. S01.")
        if not isinstance(date, str) or not re.fullmatch(r"[0-9]{4}-[0-9]{2}-[0-9]{2}", date):
            raise ValueError("Date must look like 2026-12-08.")
        if condition_order not in ("HL", "LH"):
            raise ValueError("Condition order must be HL or LH.")
        if input_order not in ("CH", "HC"):
            raise ValueError("Input order must be CH or HC.")
        return self.root / "Raw" / pid / f"{session_id}_{date}_{device_id}_{condition_order}{input_order}"

    def live_dir(self, pid, session_id) -> Path:
        return self.root / "Live" / pid / session_id

    def reserve_session(self, meta: dict) -> Path:
        pid, sid = meta["participant_id"], meta["session_id"]
        if not isinstance(sid, str) or not re.fullmatch(r"S[0-9]{2}", sid):
            raise ValueError("Session ID must be S and 2 digits, e.g. S01.")
        validate_ids(pid, int(sid[1:]), meta.get("operator_id", "OP00"), meta["device_id"])
        existing = list((self.root / "Raw" / pid).glob(f"{sid}_*")) if (self.root / "Raw" / pid).is_dir() else []
        if existing:
            raise SessionExistsError(f"Session {sid} for {pid} already exists; nothing was overwritten.")
        date = meta.get("date") or str(meta.get("started_utc", ""))[:10] or datetime.now(timezone.utc).strftime("%Y-%m-%d")
        path = self.raw_dir(pid, sid, date, meta["device_id"], meta["condition_order"], meta.get("input_order"))
        path.parent.mkdir(parents=True, exist_ok=True)
        try:
            path.mkdir()
        except FileExistsError:
            raise SessionExistsError(f"Folder {path.name} already exists; nothing was overwritten.") from None
        self._upsert_index(pid, sid, "reserved", new_session=True)
        return path

    def _upsert_index(self, pid, sid, status, new_session=False) -> None:
        rows = _read_csv(self.index_path) if self.index_path.exists() else [INDEX_HEADER]
        for r in rows[1:]:
            if r[0] == pid:
                if new_session:
                    r[2] = str(int(r[2] or 0) + 1)
                r[3], r[4] = sid, status
                break
        else:
            rows.append([pid, _utc_now(), "1" if new_session else "0", sid, status])
        _write_csv_atomic(self.index_path, rows)

    def set_status(self, pid, session_id, status) -> None:
        self._upsert_index(pid, session_id, status)

    def log(self, action: str, **fields) -> None:
        unknown = set(fields) - set(LOG_HEADER)
        if unknown:
            raise ValueError(f"Unknown log fields: {', '.join(sorted(unknown))}")
        row = [_utc_now()] + [str(fields.get(k, "")) for k in LOG_HEADER[1:5]] + [action, str(fields.get("notes", ""))]
        rows = _read_csv(self.log_path) if self.log_path.exists() else [LOG_HEADER]
        rows.append(row)
        _write_csv_atomic(self.log_path, rows)

    def mark_read_only(self, directory: Path) -> None:
        # Windows cannot make directories read-only this way; mark every file.
        for p in Path(directory).rglob("*"):
            if p.is_file():
                os.chmod(p, stat.S_IREAD)
