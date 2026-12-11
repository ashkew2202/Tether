"""Read-only views of stored sessions for the researcher's session page.

A session lives in up to two places under the data root:
  Raw/<pid>/<Sxx_date_device_orders>/   the headset copy (events.csv, questionnaire.csv, meta.json,
                                        manifest.json, ...) once it has been pulled;
  Live/<pid>/<Sxx>/                     what streamed to the laptop during the session
                                        (live_events.jsonl, live_samples.jsonl, session_meta.json,
                                        session_closed.json).
The pulled copy is preferred for events and questionnaire; live samples give movement and tracking.
Nothing here writes, and no absolute path is ever returned.
"""
from __future__ import annotations

import csv
import json
import math
import re
from pathlib import Path

from .store import DataStore

_PID = re.compile(r"P[0-9]{3}")
_SID = re.compile(r"S[0-9]{2}")
_FOLDER = re.compile(r"(S[0-9]{2})_([0-9]{4}-[0-9]{2}-[0-9]{2})_([A-Za-z0-9_-]{1,16})_(HL|LH)(CH|HC)")
PATH_POINTS = 400          # head path points per task, for the page's small maps
TIMELINE_EVENTS = {"task_start", "task_end", "task_skipped", "practice_start", "practice_end"}

TASK_LABELS = {
    "practice": "Practice", "manipulation": "Sorting", "navigation": "Markers",
    "collab_human_only": "Tower · on your own", "collab_human_plus_agent": "Tower · with Pip on request",
    "collab_agent_continuation": "Tower · Pip continues alone",
}


class NotFound(Exception):
    pass


def check_ids(pid: str, sid: str) -> None:
    if not isinstance(pid, str) or not _PID.fullmatch(pid):
        raise ValueError("Participant ID must be the letter P and 3 digits, e.g. P001.")
    if not isinstance(sid, str) or not _SID.fullmatch(sid):
        raise ValueError("Session ID must be S and 2 digits, e.g. S01.")


def _raw_dir(store: DataStore, pid: str, sid: str) -> Path | None:
    folder = store.root / "Raw" / pid
    if not folder.is_dir():
        return None
    hits = sorted(p for p in folder.glob(f"{sid}_*") if p.is_dir() and _FOLDER.fullmatch(p.name))
    return hits[0] if hits else None


def _read_json(p: Path):
    try:
        return json.loads(p.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None


def _jsonl(p: Path):
    if not p.exists():
        return
    with p.open(encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            try:
                yield json.loads(line)
            except ValueError:
                continue  # torn last line while recording


def _num(v):
    try:
        x = float(v)
        return x if math.isfinite(x) else None
    except (TypeError, ValueError):
        return None


def _details(s):
    if isinstance(s, dict):
        return s
    try:
        d = json.loads(s or "{}")
        return d if isinstance(d, dict) else {"value": d}
    except ValueError:
        return {"raw": s}


def _log_rows(store: DataStore) -> list[dict]:
    if not store.log_path.exists():
        return []
    with store.log_path.open(newline="", encoding="utf-8") as f:
        return list(csv.DictReader(f))


def _index(store: DataStore) -> dict:
    if not store.index_path.exists():
        return {}
    with store.index_path.open(newline="", encoding="utf-8") as f:
        return {r["participant_id"]: r for r in csv.DictReader(f)}


def _folder_meta(name: str) -> dict:
    m = _FOLDER.fullmatch(name or "")
    if not m:
        return {}
    return {"session_id": m.group(1), "date": m.group(2), "device_id": m.group(3),
            "condition_order": m.group(4), "input_order": m.group(5)}


def _verify_status(store: DataStore, pid: str, sid: str):
    rep = _read_json(store.root / "QualityReports" / f"{pid}_{sid}.json")
    return rep.get("status") if isinstance(rep, dict) else None


def list_sessions(store: DataStore) -> list[dict]:
    """Every session found under Raw/ or Live/, newest first."""
    found: dict[tuple[str, str], dict] = {}
    for kind in ("Raw", "Live"):
        base = store.root / kind
        if not base.is_dir():
            continue
        for pdir in base.iterdir():
            if not (pdir.is_dir() and _PID.fullmatch(pdir.name)):
                continue
            for sdir in pdir.iterdir():
                if not sdir.is_dir():
                    continue
                sid = sdir.name[:3]
                if not _SID.fullmatch(sid) or (kind == "Live" and sdir.name != sid):
                    continue
                if kind == "Raw" and not _FOLDER.fullmatch(sdir.name):
                    continue
                found.setdefault((pdir.name, sid), {"participant_id": pdir.name, "session_id": sid})
    log = _log_rows(store)
    idx = _index(store)
    out = []
    for (pid, sid), row in found.items():
        raw = _raw_dir(store, pid, sid)
        live = store.root / "Live" / pid / sid
        started = next((r for r in log if r.get("participant_id") == pid and r.get("session_id") == sid
                        and r.get("action") == "start_session"), None)
        meta = _folder_meta(raw.name if raw else (started or {}).get("notes", ""))
        pulled = bool(raw and (raw / "events.csv").exists())
        closed = (live / "session_closed.json").exists() or bool(raw and (raw / "manifest.json").exists())
        status = _verify_status(store, pid, sid)
        if not status:
            ir = idx.get(pid)
            status = ir["last_status"] if ir and ir.get("last_session") == sid else ("closed" if closed else "ended")
        row.update(meta)
        row.update({"started_utc": (started or {}).get("utc"), "pulled": pulled, "closed": closed,
                    "status": status, "label": f"{pid} · {sid}"})
        out.append(row)
    out.sort(key=lambda r: (r.get("started_utc") or "", r["participant_id"], r["session_id"]), reverse=True)
    return out


def _events(raw: Path | None, live: Path) -> tuple[list[dict], str]:
    if raw and (raw / "events.csv").exists():
        with (raw / "events.csv").open(newline="", encoding="utf-8") as f:
            rows = list(csv.DictReader(f))
        src = "headset copy"
    else:
        rows = [e for e in _jsonl(live / "live_events.jsonl") if e.get("type", "event") == "event"]
        src = "live stream"
    ev = []
    for i, r in enumerate(rows):
        ev.append({
            "i": i, "t": _num(r.get("t_unity")), "utc_ms": _num(r.get("t_utc_ms")),
            "phase": r.get("phase", ""), "condition": r.get("condition_id", ""), "task": r.get("task_id", ""),
            "input": r.get("input_mode", ""), "event": r.get("event", ""), "object": r.get("object_id", ""),
            "source": r.get("action_source", ""), "permission": r.get("delegation_permission", ""),
            "details": _details(r.get("details_json")),
        })
    ev.sort(key=lambda e: (e["t"] if e["t"] is not None else -1, e["i"]))
    return ev, src


def _questionnaire(raw: Path | None, events: list[dict]) -> list[dict]:
    if raw and (raw / "questionnaire.csv").exists():
        with (raw / "questionnaire.csv").open(newline="", encoding="utf-8") as f:
            return [{"t": _num(r.get("t_unity")), "condition": r.get("condition_id", ""), "item": r.get("item_id", ""),
                     "response": _num(r.get("response")), "rt_ms": _num(r.get("response_time_ms"))}
                    for r in csv.DictReader(f)]
    return [{"t": e["t"], "condition": e["condition"], "item": e["object"],
             "response": _num(e["details"].get("response")), "rt_ms": _num(e["details"].get("response_time_ms"))}
            for e in events if e["event"] == "questionnaire_item"]


def _segments(events: list[dict]) -> list[dict]:
    """One row per task or practice run, with what happened inside it."""
    segs, cur = [], None
    for e in events:
        ev = e["event"]
        if ev in ("task_start", "practice_start"):
            cur = {"task": e["task"] if ev == "task_start" else "practice", "condition": e["condition"],
                   "input": e["input"], "t0": e["t"], "t1": None, "outcome": None, "result": {},
                   "counts": {}, "input_holds": 0, "resets": 0, "agent_requests": 0, "ignored_requests": 0,
                   "bad": False, "skipped": False}
            cur["label"] = TASK_LABELS.get(cur["task"], cur["task"])
            segs.append(cur)
            continue
        if cur is None:
            continue
        c = cur["counts"]
        c[ev] = c.get(ev, 0) + 1
        if ev == "input_mode_switch" and e["details"].get("unexpected"):
            cur["input_holds"] += 1
        elif ev == "object_reset":
            cur["resets"] += 1
        elif ev == "agent_request":
            cur["agent_requests"] += 1
            if e["details"].get("ignored"):
                cur["ignored_requests"] += 1
        elif ev == "trial_marked_bad":
            cur["bad"] = True
        elif ev in ("task_end", "practice_end", "task_skipped"):
            cur["t1"] = e["t"]
            cur["result"] = e["details"]
            cur["outcome"] = "skipped" if ev == "task_skipped" else e["details"].get("reason", "ended")
            cur["skipped"] = ev == "task_skipped" or cur["outcome"] == "skipped"
            cur = None
    for i, s in enumerate(segs):
        s["index"] = i
        if s["t0"] is not None and s["t1"] is not None:
            s["duration_s"] = round(s["t1"] - s["t0"], 3)
        else:
            s["duration_s"] = None
            s["outcome"] = s["outcome"] or "not finished"
    return segs


def _blocks(events: list[dict], segs: list[dict]) -> list[dict]:
    """Environment -> input mode blocks in the order they happened (segments listed by index)."""
    blocks: list[dict] = []
    for s in segs:
        key = (s["condition"], s["input"])
        if not blocks or (blocks[-1]["condition"], blocks[-1]["input"]) != key:
            blocks.append({"condition": s["condition"], "input": s["input"], "segments": []})
        blocks[-1]["segments"].append(s)
    layers = {}
    for e in events:
        if e["event"] == "immersion_applied":
            layers[e["object"]] = e["details"].get("layers", [])
    for b in blocks:
        ts = [x for s in b["segments"] for x in (s["t0"], s["t1"]) if x is not None]
        b["t0"], b["t1"] = (min(ts), max(ts)) if ts else (None, None)
        b["layers"] = layers.get(b["condition"], [])
        b["segments"] = [s["index"] for s in b["segments"]]
    return blocks


def _movement(live: Path, segs: list[dict]) -> dict:
    """Per-task head path, distance and how often hands / controllers were seen (live samples)."""
    acc = [{"n": 0, "hands": 0, "ctrl": 0, "dist": 0.0, "last": None, "path": []} for _ in segs]
    spans = [(i, s["t0"], s["t1"] if s["t1"] is not None else math.inf) for i, s in enumerate(segs) if s["t0"] is not None]
    overall = {"n": 0, "hands": 0, "ctrl": 0}
    j = 0
    for smp in _jsonl(live / "live_samples.jsonl"):
        t = _num(smp.get("t"))
        if t is None:
            continue
        hands = smp.get("hands") or {}
        h_seen = any((hands.get(k) or {}).get("tracked") for k in ("left", "right"))
        c_seen = any((smp.get(k) or {}).get("tracked") for k in ("left", "right"))
        overall["n"] += 1
        overall["hands"] += h_seen
        overall["ctrl"] += c_seen
        while j < len(spans) and t > spans[j][2]:
            j += 1
        if j >= len(spans) or t < spans[j][1]:
            continue
        a = acc[spans[j][0]]
        a["n"] += 1
        a["hands"] += h_seen
        a["ctrl"] += c_seen
        p = (smp.get("head") or {}).get("p")
        if isinstance(p, list) and len(p) == 3 and all(_num(v) is not None for v in p):
            xz = (float(p[0]), float(p[2]))
            if a["last"] is not None:
                a["dist"] += math.dist(a["last"], xz)
            a["last"] = xz
            a["path"].append([round(t, 2), round(xz[0], 3), round(xz[1], 3)])
    for s, a in zip(segs, acc):
        path = a["path"]
        if len(path) > PATH_POINTS:
            step = len(path) / PATH_POINTS
            path = [path[int(k * step)] for k in range(PATH_POINTS)] + [path[-1]]
        s["samples"] = a["n"]
        s["hands_seen_pct"] = round(100 * a["hands"] / a["n"], 1) if a["n"] else None
        s["controllers_seen_pct"] = round(100 * a["ctrl"] / a["n"], 1) if a["n"] else None
        expected = s["hands_seen_pct"] if s["input"] == "hands" else s["controllers_seen_pct"]
        s["tracking_lost_pct"] = None if expected is None else round(100 - expected, 1)
        s["head_distance_m"] = round(a["dist"], 2) if a["n"] else None
        s["path"] = path
    n = overall["n"]
    return {"samples": n,
            "hands_seen_pct": round(100 * overall["hands"] / n, 1) if n else None,
            "controllers_seen_pct": round(100 * overall["ctrl"] / n, 1) if n else None}


def load_session(store: DataStore, pid: str, sid: str) -> dict:
    check_ids(pid, sid)
    raw = _raw_dir(store, pid, sid)
    live = store.root / "Live" / pid / sid
    if raw is None and not live.is_dir():
        raise NotFound(f"No session {sid} for {pid}.")
    events, ev_src = _events(raw, live)

    meta = (_read_json(raw / "meta.json") if raw else None) or _read_json(live / "session_meta.json") or {}
    if not meta:
        started = next((r for r in _log_rows(store) if r.get("participant_id") == pid and r.get("session_id") == sid
                        and r.get("action") == "start_session"), None)
        meta = {"participant_id": pid, "session_id": sid,
                **_folder_meta(raw.name if raw else (started or {}).get("notes", ""))}
        if started:
            meta["started_utc"] = started.get("utc")
        meta["_partial"] = True   # only what the folder name and the collection log tell
    if meta.get("operator_id") == "OP00":   # placeholder: the dashboard no longer asks for an operator
        meta.pop("operator_id")

    closed = _read_json(live / "session_closed.json") or {}
    manifest = (_read_json(raw / "manifest.json") if raw else None) or closed.get("manifest")
    segs = _segments(events)
    movement = _movement(live, segs)
    blocks = _blocks(events, segs)
    quest = _questionnaire(raw, events)

    counts: dict[str, int] = {}
    for e in events:
        counts[e["event"]] = counts.get(e["event"], 0) + 1
    ts = [e["t"] for e in events if e["t"] is not None]
    log = [r for r in _log_rows(store) if r.get("participant_id") == pid and r.get("session_id") == sid]
    for r in log:
        r.pop("operator_id", None)
    return {
        "participant_id": pid, "session_id": sid,
        "sources": {"events": ev_src, "pulled": bool(raw and (raw / "events.csv").exists()),
                    "live": live.is_dir(), "closed": bool(closed) or bool(raw and (raw / "manifest.json").exists())},
        "verify_status": _verify_status(store, pid, sid),
        "meta": meta, "manifest": manifest,
        "summary": {"events": len(events), "event_counts": counts,
                    "duration_s": round(max(ts) - min(ts), 1) if ts else None,
                    "tasks": sum(1 for s in segs if s["task"] != "practice"),
                    "tasks_completed": sum(1 for s in segs if s["task"] != "practice" and s["outcome"] == "completed"),
                    "input_holds": sum(s["input_holds"] for s in segs),
                    "resets": counts.get("object_reset", 0), **movement},
        "blocks": blocks, "segments": segs, "questionnaire": quest, "events": events, "log": log,
    }
