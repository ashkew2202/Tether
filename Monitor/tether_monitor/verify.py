"""Session verifier: proves a pulled session folder is complete and unaltered.

Streams every CSV row by row (``hands.csv`` can be ~1.5 GB); nothing is loaded whole.

Hash chain: the live chain file holds one ``chain`` message per line.  Block boundaries are the
cumulative ``bytes`` offsets of consecutive entries, so only the contiguous run of entries from
block 1 can be recomputed.  After a live gap (Wi-Fi drop) the boundaries of the missing blocks
are unknown, so later entries cannot be re-hashed; the gap is reported as a warning and the
file is still checked against the headset manifest (sha256 / bytes / rows).
"""
from __future__ import annotations

import csv
import hashlib
import json
from collections import Counter, defaultdict
from dataclasses import asdict, dataclass, field
from pathlib import Path

from .hashchain import HashChain
from .schema import CSV_FILES, EVENTS, HEADERS

GAP_MS = 50.0
BIG_GAP_MS = 500.0
LOST_WARN_PCT = 10.0
HANDS_LOST_WARN_PCT = 20.0
HANDS_COLS = 251

CONDITIONS = ("high", "low")
MODES = ("controllers", "hands")
TASKS = ("manipulation", "navigation", "collab_human_only", "collab_human_plus_agent",
         "collab_agent_continuation")
FRAME_FILES = ("head.csv", "controllers.csv", "gaze.csv", "hands.csv")


@dataclass
class Check:
    name: str
    ok: bool
    severity: str  # error | warning | info
    message: str = ""


@dataclass
class VerifyResult:
    status: str  # verified | incomplete | failed
    checks: list[Check] = field(default_factory=list)
    stats: dict = field(default_factory=dict)

    def to_dict(self) -> dict:
        return {"status": self.status, "checks": [asdict(c) for c in self.checks], "stats": self.stats}


# ---------------------------------------------------------------- row streaming
def _rows(path: Path, name: str):
    """Yield (t, phase, mode, hand, tracked) per data row; ``bad`` rows yield t=None.

    ``tracked`` is 1/0 or None (gaze has no tracked flag).  Blank lines are skipped.
    """
    hdr = HEADERS[name]
    ncols = len(hdr)
    hand_i = hdr.index("hand") if "hand" in hdr else None
    trk_i = hdr.index("tracked") if "tracked" in hdr else (hdr.index("is_tracked") if "is_tracked" in hdr else None)
    with open(path, "r", encoding="utf-8", errors="replace", newline="") as f:
        f.readline()
        if name == "hands.csv":  # fast path: only the leading columns are needed
            for line in f:
                line = line.rstrip("\r\n")
                if not line:
                    continue
                if line.count(",") != ncols - 1:
                    yield (None, None, None, None, None)
                    continue
                p = line.split(",", 9)
                try:
                    yield (float(p[0]), p[3], p[6], p[7], 1 if p[8] == "1" else 0)
                except ValueError:
                    yield (None, None, None, None, None)
            return
        for r in csv.reader(f):
            if not r:
                continue
            if len(r) != ncols:
                yield (None, None, None, None, None)
                continue
            try:
                t = float(r[0])
            except ValueError:
                yield (None, None, None, None, None)
                continue
            if name == "questionnaire.csv":
                yield (t, None, None, None, None)
                continue
            yield (t, r[3], r[6], r[hand_i] if hand_i is not None else None,
                   (1 if r[trk_i] == "1" else 0) if trk_i is not None else None)


def _analyse_file(path: Path, name: str, add, has_manifest: bool = True) -> dict:
    bad_sev = "error" if has_manifest else "warning"
    st = {"bytes": path.stat().st_size, "rows": 0, "bad_rows": 0, "first_t_unity": None,
          "last_t_unity": None, "duration_s": 0.0, "mean_hz": None, "max_gap_ms": 0.0,
          "gaps_over_50ms": 0, "gaps_over_500ms": 0, "dup_timestamps": 0, "reordered": 0,
          "tracking_lost_pct": None}
    streams: dict = {}  # key -> [first, last, n]
    first_reorder = None
    lost = total = 0
    hl: dict = defaultdict(lambda: [0, 0])  # hand -> [rows, untracked] (hands mode, task phase)
    want_mode = {"controllers.csv": "controllers", "hands.csv": "hands"}.get(name)
    for t, phase, mode, hand, trk in _rows(path, name):
        st["rows"] += 1
        if t is None:
            st["bad_rows"] += 1
            continue
        key = hand if name in ("controllers.csv", "hands.csv") else None
        s = streams.get(key)
        if s is None:
            streams[key] = [t, t, 1]
        else:
            dt = t - s[1]
            if dt < 0:
                st["reordered"] += 1
                if first_reorder is None:
                    first_reorder = st["rows"]
            elif dt == 0:
                st["dup_timestamps"] += 1
            else:
                ms = dt * 1000.0
                if ms > st["max_gap_ms"]:
                    st["max_gap_ms"] = ms
                if ms > GAP_MS:
                    st["gaps_over_50ms"] += 1
                if ms > BIG_GAP_MS:
                    st["gaps_over_500ms"] += 1
            s[1] = t
            s[2] += 1
        if trk is not None and (want_mode is None or mode == want_mode):
            total += 1
            lost += trk == 0
        if name == "hands.csv" and mode == "hands" and phase == "task":
            h = hl[hand]
            h[0] += 1
            h[1] += trk == 0
    if streams:
        st["first_t_unity"] = min(s[0] for s in streams.values())
        st["last_t_unity"] = max(s[1] for s in streams.values())
        st["duration_s"] = st["last_t_unity"] - st["first_t_unity"]
        big = max(streams.values(), key=lambda s: s[2])
        if big[1] > big[0]:
            st["mean_hz"] = (big[2] - 1) / (big[1] - big[0])
    st["max_gap_ms"] = round(st["max_gap_ms"], 3)
    if total:
        st["tracking_lost_pct"] = round(100.0 * lost / total, 2)

    if st["reordered"]:
        add(f"t_unity_order:{name}", False, "error",
            f"{name}: t_unity goes backwards {st['reordered']} time(s), first at data row {first_reorder}")
    else:
        add(f"t_unity_order:{name}", True, "info", f"{name}: t_unity strictly ordered")
    if name in FRAME_FILES:
        if st["dup_timestamps"]:
            add(f"duplicates:{name}", False, "warning", f"{name}: {st['dup_timestamps']} duplicate timestamp(s)")
        if st["gaps_over_500ms"]:
            add(f"gaps:{name}", False, "warning",
                f"{name}: {st['gaps_over_500ms']} gap(s) over 500 ms (max {st['max_gap_ms']:.0f} ms)")
        else:
            add(f"gaps:{name}", True, "info",
                f"{name}: {st['gaps_over_50ms']} gap(s) over 50 ms (max {st['max_gap_ms']:.1f} ms)")
    if st["bad_rows"]:
        add(f"rows:{name}", False, "warning", f"{name}: {st['bad_rows']} malformed row(s)"
            + ("" if has_manifest else " (a truncated last row is expected after a crash)"))
    pct = st["tracking_lost_pct"]
    if pct is not None and name != "gaze.csv":
        add(f"tracking_lost:{name}", pct <= LOST_WARN_PCT, "info" if pct <= LOST_WARN_PCT else "warning",
            f"{name}: tracking lost in {pct:.1f}% of rows")
    if name == "hands.csv":
        for hand, (n, u) in sorted(hl.items()):
            p = 100.0 * u / n if n else 0.0
            add(f"hands_untracked:{hand}", p <= HANDS_LOST_WARN_PCT, "info" if p <= HANDS_LOST_WARN_PCT else "warning",
                f"{hand} hand untracked in {p:.1f}% of task rows with input_mode=hands")
        add("hands_columns", st["bad_rows"] == 0, "info" if st["bad_rows"] == 0 else bad_sev,
            f"hands.csv rows have {HANDS_COLS} columns" if st["bad_rows"] == 0
            else f"hands.csv: {st['bad_rows']} row(s) without {HANDS_COLS} columns")
    return st


# ---------------------------------------------------------------- events
def _analyse_events(path: Path, meta: dict, has_manifest: bool, add) -> dict:
    counts: dict[tuple, Counter] = defaultdict(Counter)
    unknown = Counter()
    ended_by_operator = False
    last_t = None
    order_bad = 0
    with open(path, "r", encoding="utf-8", errors="replace", newline="") as f:
        rd = csv.reader(f)
        hdr = next(rd, None)
        if hdr != HEADERS["events.csv"]:
            return {}
        ix = {k: i for i, k in enumerate(hdr)}
        for r in rd:
            if len(r) != len(hdr):
                continue
            ev = r[ix["event"]]
            if ev not in EVENTS:
                unknown[ev] += 1
            if ev == "operator_command" and r[ix["object_id"]] == "end_session":
                ended_by_operator = True
            try:
                t = float(r[0])
                if last_t is not None and t < last_t:
                    order_bad += 1
                last_t = t
            except ValueError:
                pass
            counts[(r[ix["condition_id"]], r[ix["input_mode"]], r[ix["task_id"]])][ev] += 1
    if unknown:
        add("event_names", False, "warning", "unknown event names: " + ", ".join(sorted(unknown)))
    if order_bad:
        add("t_unity_order:events.csv:events", False, "error", f"events.csv: t_unity goes backwards {order_bad} time(s)")

    nav_markers = int((meta.get("task_config") or {}).get("navigation_markers", 8))
    problems = []
    tasks_stats = {}
    for cond in CONDITIONS:
        for mode in MODES:
            for task in TASKS:
                key = f"{cond}|{mode}|{task}"
                c = counts.get((cond, mode, task), Counter())
                tasks_stats[key] = dict(c)
                if c["task_skipped"]:
                    continue  # skipped (operator or config): nothing else is expected
                for need in ("task_start", "task_end"):
                    if c[need] == 0:
                        problems.append(f"{key}: no {need}")
                    elif c[need] > 1:
                        problems.append(f"{key}: {c[need]} x {need} (expected once)")
                if task == "manipulation" and c["grab"] < 1:
                    problems.append(f"{key}: no grab")
                if task == "navigation" and c["marker_reached"] != nav_markers:
                    problems.append(f"{key}: {c['marker_reached']} marker_reached (expected {nav_markers})")
    # extra task keys not in the expected grid (e.g. other conditions) are kept for the report
    for (cond, mode, task), c in counts.items():
        k = f"{cond}|{mode}|{task}"
        if task not in ("none", "practice") and k not in tasks_stats:
            tasks_stats[k] = dict(c)
    if not problems:
        add("task_events", True, "info", "every task has its expected events once per input mode per condition")
    else:
        # a closed session should be complete unless the operator ended it early
        sev = "error" if has_manifest and not ended_by_operator else "warning"
        more = f" (+{len(problems) - 12} more)" if len(problems) > 12 else ""
        add("task_events", False, sev, "; ".join(problems[:12]) + more)
    return tasks_stats


# ---------------------------------------------------------------- chain
def _read_live(path: Path) -> dict[str, dict[int, dict]]:
    out: dict[str, dict[int, dict]] = defaultdict(dict)
    with open(path, "r", encoding="utf-8") as f:
        for line in f:
            try:
                m = json.loads(line)
                if m.get("type") != "chain":
                    continue
                out[str(m["file"])][int(m["n"])] = {"bytes": int(m["bytes"]), "hash": str(m["hash"])}
            except (ValueError, KeyError, TypeError):
                continue
    return out


def _check_chain(path: Path, name: str, entries: dict[int, dict], man: dict | None, add) -> dict:
    size = path.stat().st_size
    ch = HashChain(name)
    prev = 0
    k = 0
    gap = None
    info = {"verified_blocks": 0, "live_blocks": len(entries)}
    with open(path, "rb") as f:
        for n in sorted(entries):
            e = entries[n]
            if n != k + 1:
                gap = (k + 1, n - 1)
                break
            end = e["bytes"]
            if end <= prev or end > size:
                add(f"chain:{name}", False, "error",
                    f"{name} block {n}: live chain says bytes {prev}-{end} but the file is {size} bytes")
                info["verified_blocks"] = k
                return info
            h = ch.update(f.read(end - prev))
            if h != e["hash"]:
                add(f"chain:{name}", False, "error",
                    f"{name} block {n} (bytes {prev}-{end}): hash differs from what the headset sent live; "
                    f"the file was altered in or before this block")
                info["verified_blocks"] = k
                return info
            prev, k = end, n
    info["verified_blocks"] = k
    total = man.get("chain_blocks") if man else None
    if gap is not None:
        add(f"chain:{name}", False, "warning",
            f"{name}: live gap, chain blocks {gap[0]}-{gap[1]} were not received on the laptop; "
            f"{k} block(s) verified, later blocks rely on the manifest")
    elif total is not None and k < total:
        add(f"chain:{name}", False, "warning",
            f"{name}: live gap at the end, blocks {k + 1}-{total} were not received on the laptop; "
            f"{k} block(s) verified")
    elif total is None and prev < size:
        add(f"chain:{name}", False, "warning",
            f"{name}: live gap at the end, {size - prev} byte(s) after the last live chain entry are unverified")
    elif man and man.get("chain_final") and ch.hex != man["chain_final"]:
        add(f"chain:{name}", False, "error", f"{name}: recomputed chain end differs from manifest chain_final")
    else:
        add(f"chain:{name}", True, "info", f"{name}: hash chain verified ({k} blocks)")
    return info


def _check_streams(files: dict, add) -> None:
    """A present stream file must carry data comparable to head.csv (anti-goal: dropped streams)."""
    head = files.get("head.csv")
    for name, ratio in (("controllers.csv", 2.0), ("hands.csv", 2.0), ("gaze.csv", 1.0)):
        s = files.get(name)
        if s is None:
            continue
        if s["rows"] == 0:
            add(f"stream:{name}", False, "warning", f"{name} has no data rows")
            continue
        if not head or not head["rows"]:
            continue
        want = ratio * head["rows"]
        if abs(s["rows"] - want) > 0.01 * want:
            add(f"stream:{name}", False, "warning",
                f"{name}: {s['rows']} rows, expected about {want:.0f} ({ratio:g} x head.csv rows)")
        elif head["duration_s"] - s["duration_s"] > 1.0:
            add(f"stream:{name}", False, "warning",
                f"{name} covers {s['duration_s']:.1f} s but head.csv covers {head['duration_s']:.1f} s")
        else:
            add(f"stream:{name}", True, "info", f"{name}: row count and time span match head.csv")


def _sha256(path: Path) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as f:
        while chunk := f.read(1 << 20):
            h.update(chunk)
    return h.hexdigest()


# ---------------------------------------------------------------- main
def verify_session(raw_dir: Path, live_chain: Path | None) -> VerifyResult:
    raw_dir = Path(raw_dir)
    checks: list[Check] = []

    def add(name, ok, severity, message=""):
        checks.append(Check(name, bool(ok), severity, message))

    stats: dict = {"files": {}, "tasks": {}, "chain": {}}

    manifest = None
    mp = raw_dir / "manifest.json"
    if mp.exists():
        try:
            manifest = json.loads(mp.read_text(encoding="utf-8"))
            if not isinstance(manifest, dict) or not isinstance(manifest.get("files"), dict):
                raise ValueError("no 'files' table")
        except (OSError, ValueError) as e:
            add("manifest", False, "error", f"manifest.json unreadable: {e}")
            manifest = None
    has_manifest = manifest is not None
    closed = has_manifest
    if not mp.exists():
        add("manifest", False, "warning", "manifest.json missing: the app did not close the session cleanly")
    elif has_manifest and manifest.get("closed") is not True:
        add("manifest", False, "warning", "manifest says the session was not closed")
        closed = False

    meta = {}
    try:
        meta = json.loads((raw_dir / "meta.json").read_text(encoding="utf-8"))
    except (OSError, ValueError):
        add("meta", False, "warning", "meta.json missing or unreadable")

    present = []
    for name in CSV_FILES:
        p = raw_dir / name
        if not p.exists():
            add(f"headers:{name}", False, "error" if has_manifest else "warning", f"{name} is missing")
            continue
        try:
            with open(p, "r", encoding="utf-8", errors="replace", newline="") as f:
                first = f.readline().rstrip("\r\n")
        except OSError as e:
            add(f"headers:{name}", False, "error", f"{name} could not be read: {e}")
            continue
        if first != ",".join(HEADERS[name]):
            add(f"headers:{name}", False, "error" if has_manifest else "warning",
                f"{name}: header row differs from the schema")
            continue
        add(f"headers:{name}", True, "info", f"{name}: header exact ({len(HEADERS[name])} columns)")
        present.append(name)

    for name in present:
        try:
            stats["files"][name] = _analyse_file(raw_dir / name, name, add, has_manifest)
        except (OSError, UnicodeDecodeError) as e:
            add(f"read:{name}", False, "error", f"{name} could not be read: {e}")

    if has_manifest:
        for name in CSV_FILES:
            m = manifest["files"].get(name)
            if m is None:
                add(f"manifest:{name}", False, "error", f"{name} is not listed in manifest.json")
                continue
            if name not in stats["files"]:
                continue
            s = stats["files"][name]
            bad = []
            if s["bytes"] != m.get("bytes"):
                bad.append(f"bytes {s['bytes']} != {m.get('bytes')}")
            if s["rows"] != m.get("rows"):
                bad.append(f"rows {s['rows']} != {m.get('rows')}")
            try:
                if _sha256(raw_dir / name) != m.get("sha256"):
                    bad.append("sha256 differs")
            except OSError as e:
                bad.append(f"sha256 unreadable: {e}")
            if bad:
                add(f"manifest:{name}", False, "error", f"{name}: " + "; ".join(bad))
            else:
                add(f"manifest:{name}", True, "info", f"{name}: sha256, bytes and rows match the manifest")

    if "events.csv" in present:
        try:
            stats["tasks"] = _analyse_events(raw_dir / "events.csv", meta, has_manifest, add)
        except (OSError, ValueError) as e:
            add("task_events", False, "error" if has_manifest else "warning", f"events.csv could not be analysed: {e}")
    _check_streams(stats["files"], add)

    live = None
    if live_chain is None:
        add("chain", False, "warning", "no live chain file: hash chain check skipped (manifest checks still apply)")
    elif not Path(live_chain).exists():
        add("chain", False, "warning", "live chain file not found: hash chain check skipped")
    else:
        try:
            live = _read_live(Path(live_chain))
        except (OSError, ValueError) as e:
            add("chain", False, "warning", f"live chain file unreadable: {e}; hash chain check skipped")
    if live is not None:
        for name in present:
            entries = live.get(name)
            if not entries:
                add(f"chain:{name}", False, "warning", f"{name}: live gap, no chain entries were received live")
                continue
            try:
                stats["chain"][name] = _check_chain(
                    raw_dir / name, name, entries, manifest["files"].get(name) if has_manifest else None, add)
            except OSError as e:
                add(f"chain:{name}", False, "error", f"{name}: could not recompute chain: {e}")

    if any(not c.ok and c.severity == "error" for c in checks):
        status = "failed"
    elif not has_manifest or not closed:
        status = "incomplete"
    else:
        status = "verified"
    stats["meta"] = {k: meta.get(k) for k in ("participant_id", "session_id", "condition_order", "input_order")}
    return VerifyResult(status, checks, stats)
