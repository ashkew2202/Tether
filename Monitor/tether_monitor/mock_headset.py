"""Mock Quest headset: writes a real-format session (and optionally talks to the monitor).

Used as the mock dataset for analysis and as the stand-in for the real app in tests.
Standard library only.  ``seconds`` is the *simulated* session length: the standard session
structure (nominal ~50 min) is compressed proportionally, so ``seconds=10`` finishes in a
fraction of a second while ``seconds=3000`` produces a full-length session.

CLI:
  python -m tether_monitor.mock_headset --out DIR [--seconds 60]
  python -m tether_monitor.mock_headset --out DIR --live --host H --port P [--pair 1234]
  (with --live and no --host/--port/--pair the UDP beacon on 47001 is awaited)
"""
from __future__ import annotations

import argparse
import asyncio
import csv
import hashlib
import io
import json
import math
import random
import socket
import tempfile
import time
import uuid
from dataclasses import dataclass, field
from datetime import datetime, timezone
from pathlib import Path

from . import protocol
from .hashchain import HashChain
from .schema import HEADERS, JOINTS, MANIFEST_FORMAT

HZ = 90
DT = 1.0 / HZ
FLUSH_FRAMES = HZ  # one chain block per file per simulated second
CLOCK_SYNC_S = 10.0
SAMPLE_PERIOD = 0.05
QUESTIONNAIRE_ITEMS = ["q1", "q2", "q3", "q4", "q5", "q6"]  # placeholder presence items

TASK_CONFIG = {
    "manipulation_objects": 12, "manipulation_cap_s": 180,
    "navigation_markers": 8, "navigation_cap_s": 120,
    "collab_pieces": 6, "collab_cap_s": 90,
    "practice_balls": 1, "practice_markers": 1, "break_min_s": 60, "refresh_hz": 90,
}
COLLAB_TASKS = ["collab_human_only", "collab_human_plus_agent", "collab_agent_continuation"]
COND_NAME = {"H": "high", "L": "low"}
DELEGATION = {"collab_human_only": "none", "collab_human_plus_agent": "place_piece",
              "collab_agent_continuation": "continue_alone"}
FINGERS = {"thumb": (0.03, 0.03), "index": (0.02, 0.09), "middle": (0.0, 0.095),
           "ring": (-0.02, 0.09), "little": (-0.04, 0.08)}
SEGMENTS = ["metacarpal", "proximal", "intermediate", "distal", "tip"]


# ---------------------------------------------------------------- small helpers
def _qmul(a, b):
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    return (aw * bx + ax * bw + ay * bz - az * by,
            aw * by - ax * bz + ay * bw + az * bx,
            aw * bz + ax * by - ay * bx + az * bw,
            aw * bw - ax * bx - ay * by - az * bz)


def euler_to_quat(yaw, pitch, roll):
    """Unity order (Z, X, Y); angles in degrees; returns x,y,z,w."""
    def q(axis, deg):
        h = math.radians(deg) / 2
        v = [0.0, 0.0, 0.0]
        v[axis] = math.sin(h)
        return (v[0], v[1], v[2], math.cos(h))
    return _qmul(_qmul(q(1, yaw), q(0, pitch)), q(2, roll))


def rotate(qt, v):
    x, y, z, w = qt
    vx, vy, vz = v
    tx, ty, tz = 2 * (y * vz - z * vy), 2 * (z * vx - x * vz), 2 * (x * vy - y * vx)
    return (vx + w * tx + (y * tz - z * ty), vy + w * ty + (z * tx - x * tz),
            vz + w * tz + (x * ty - y * tx))


def f5(x) -> str:
    return f"{x:.5f}"


def norm(v) -> float:
    return math.sqrt(sum(c * c for c in v))


def counterbalance(n: int):
    cond = "HL" if n % 2 == 1 else "LH"
    inp = "CH" if ((n - 1) // 2) % 2 == 0 else "HC"
    perms = [(0, 1, 2), (0, 2, 1), (1, 0, 2), (1, 2, 0), (2, 0, 1), (2, 1, 0)]
    collab = [COLLAB_TASKS[i] for i in perms[(n - 1) % 6]]
    return cond, inp, collab


def _csv_line(values) -> str:
    out = io.StringIO()
    csv.writer(out, lineterminator="").writerow(values)
    return out.getvalue()


# ---------------------------------------------------------------- session plan
@dataclass
class Segment:
    phase: str
    task_id: str
    condition: str
    mode: str
    weight: float                      # nominal seconds
    kind: str = "plain"                # plain | task | practice | questionnaire | switch
    events: list = field(default_factory=list)  # (frac, name, object_id, source, details)
    gated: bool = False                # first half: new input mode not yet tracked
    delegation: str = "none"


def build_plan(cond_order, input_order, collab_order, agent_enabled=True):
    """Session structure: condition x input blocks; practice on first use of each input mode;
    manipulation, navigation and 3 collab blocks per input block; questionnaire per condition."""
    modes = ["controllers" if c == "C" else "hands" for c in input_order]
    plan = [Segment("waiting", "none", "none", modes[0], 5),
            Segment("instructions", "none", "none", modes[0], 30)]
    used = set()
    for ci, c in enumerate(cond_order):
        cond = COND_NAME[c]
        plan.append(Segment("instructions", "none", cond, modes[0], 3,
                            events=[(0.1, "immersion_applied", cond, "system", {})]))
        for mode in modes:
            plan.append(Segment("instructions", "none", cond, mode, 10, kind="switch", gated=True,
                                events=[(0.5, "input_mode_switch", mode, "system", {"to": mode})]))
            if mode not in used:
                used.add(mode)
                ev = [(0.2, "object_spawn", "practice_ball", "system", {}),
                      (0.4, "grab", "practice_ball", "human", {}),
                      (0.6, "release", "practice_ball", "human", {}),
                      (0.7, "placed_correct", "practice_ball", "human", {}),
                      (0.8, "marker_shown", "practice_marker", "system", {}),
                      (0.9, "marker_reached", "practice_marker", "human", {})]
                plan.append(Segment("practice", "practice", cond, mode, 30, kind="practice", events=ev))
            plan.append(Segment("instructions", "none", cond, mode, 8))
            ev = []
            n = TASK_CONFIG["manipulation_objects"]
            step = 0.9 / n
            for i in range(n):
                f = 0.03 + step * i
                oid = f"obj{i + 1:02d}"
                ev += [(f, "object_spawn", oid, "system", {}), (f + 0.2 * step, "grab", oid, "human", {}),
                       (f + 0.5 * step, "release", oid, "human", {})]
                if i % 6 == 4:
                    ev += [(f + 0.6 * step, "placed_incorrect", oid, "human", {}),
                           (f + 0.7 * step, "object_reset", oid, "system", {})]
                else:
                    ev.append((f + 0.6 * step, "placed_correct", oid, "human", {}))
            plan.append(Segment("task", "manipulation", cond, mode, 150, kind="task", events=ev))
            plan.append(Segment("instructions", "none", cond, mode, 8))
            n = TASK_CONFIG["navigation_markers"]
            ev = []
            for i in range(n):
                f = 0.04 + 0.9 * i / n
                ev += [(f, "marker_shown", f"m{i + 1}", "system", {}),
                       (f + 0.7 * 0.9 / n, "marker_reached", f"m{i + 1}", "human", {})]
            plan.append(Segment("task", "navigation", cond, mode, 90, kind="task", events=ev))
            plan.append(Segment("instructions", "none", cond, mode, 8))
            for tid in collab_order:
                if tid == "collab_agent_continuation" and not agent_enabled:
                    plan.append(Segment("task", tid, cond, mode, 1, kind="task", delegation=DELEGATION[tid],
                                        events=[(0.5, "task_skipped", "", "system", {"reason": "skipped_by_config"})]))
                    continue
                ev = []
                n = TASK_CONFIG["collab_pieces"]
                for i in range(n):
                    f = 0.05 + 0.9 * i / n
                    pid = f"piece{i + 1}"
                    if tid == "collab_human_only":
                        ev.append((f, "piece_placed", pid, "human", {}))
                    elif tid == "collab_human_plus_agent":
                        if i % 2:
                            ev += [(f, "agent_request", pid, "human", {}), (f + 0.03, "agent_place", pid, "agent", {}),
                                   (f + 0.04, "piece_placed", pid, "agent", {})]
                        else:
                            ev.append((f, "piece_placed", pid, "human", {}))
                    else:
                        ev += [(f, "agent_place", pid, "agent", {}), (f + 0.02, "piece_placed", pid, "agent", {})]
                plan.append(Segment("task", tid, cond, mode, 70, kind="task", events=ev, delegation=DELEGATION[tid]))
        if ci == 0:
            plan.append(Segment("break", "none", cond, modes[-1], 60))
        n = len(QUESTIONNAIRE_ITEMS)
        ev = [((i + 0.5) / n, "questionnaire_item", it, "human", {}) for i, it in enumerate(QUESTIONNAIRE_ITEMS)]
        plan.append(Segment("questionnaire", "none", cond, modes[-1], 40, kind="questionnaire", events=ev))
    plan.append(Segment("end", "none", "none", modes[-1], 5))
    return plan


# ---------------------------------------------------------------- the headset
class _Buf:
    """One CSV file: buffered rows, hash chain, bookkeeping for the manifest."""

    def __init__(self, path: Path, header: list[str]):
        self.path = path
        self.header = ",".join(header) + "\n"
        self.chain = HashChain(path.name)
        self.lines: list[str] = []
        self.rows = 0
        self.bytes = 0
        self.sha = hashlib.sha256()
        self.first_t = None
        self.last_t = None
        self.first_block = True
        path.write_bytes(b"")

    def add(self, line: str, t: float):
        self.lines.append(line + "\n")
        self.rows += 1
        if self.first_t is None:
            self.first_t = t
        self.last_t = t

    def flush(self):
        if not self.lines and not self.first_block:
            return None
        text = "".join(self.lines)
        if self.first_block:
            text = self.header + text
            self.first_block = False
        block = text.encode("utf-8")
        with open(self.path, "ab") as f:
            f.write(block)
        self.lines = []
        self.bytes += len(block)
        self.sha.update(block)
        return self.bytes, self.chain.update(block)


class MockHeadset:
    def __init__(self, host, port, session_dir: Path, seconds: float,
                 drop_wifi_at: float | None = None, die_at: float | None = None, *,
                 pair: str = "0000", participant_id: str = "P900", session_id: str = "S01",
                 operator_id: str = "OP01", device_id: str = "mock-quest3", seed: int = 0,
                 agent_continuation_enabled: bool = True, short_instructions: bool = False,
                 reconnect_after: float = 3.0, speed: float | None = None, wait_start: bool = False):
        self.host, self.port, self.pair = host, port, pair
        self.dir = Path(session_dir)
        self.seconds = float(seconds)
        self.drop_wifi_at, self.die_at = drop_wifi_at, die_at
        self.participant_id, self.session_id, self.operator_id = participant_id, session_id, operator_id
        self.device_id = device_id
        self.rng = random.Random(seed)
        self.agent_enabled = agent_continuation_enabled
        self.short_instructions = short_instructions
        self.reconnect_after = reconnect_after
        self.speed = speed  # None = as fast as possible, 1.0 = real time (sim seconds)
        self.session_uid = uuid.UUID(int=self.rng.getrandbits(128)).hex
        self._writer = None
        self._reader_task = None
        self._test_sink = None  # tests: callable receiving every message the app would send
        self._paused = False
        self._skip = False
        self._end = False
        self._started = not wait_start
        self.connect_retries = 30
        self._cmds: list[dict] = []
        self.ended_cleanly = False

    # ------------------------------------------------------------ network
    def _send(self, msg: dict) -> None:
        if self._test_sink is not None:
            self._test_sink(msg)
        w = self._writer
        if w is None:
            return
        try:
            w.write(protocol.encode(msg))
        except Exception:
            self._writer = None

    async def _connect(self) -> None:
        if not self.host or not self.port:
            return
        try:
            reader, writer = await asyncio.open_connection(self.host, self.port)
        except OSError:
            return
        self._writer = writer
        self._reader_task = asyncio.create_task(self._read_commands(reader))
        self._send({"type": "hello", "device_id": self.device_id, "device_model": "Quest 3 (mock)",
                    "app_version": "mock-0.1", "pair": self.pair})

    async def _disconnect(self) -> None:
        w, self._writer = self._writer, None
        if self._reader_task:
            self._reader_task.cancel()
            self._reader_task = None
        if w is not None:
            try:
                w.close()
            except Exception:
                pass

    async def _read_commands(self, reader) -> None:
        try:
            while True:
                line = await reader.readline()
                if not line:
                    break
                try:
                    self._cmds.append(protocol.decode(line))
                except protocol.ProtocolError as e:
                    self._send({"type": "error", "message": str(e)})
        except (asyncio.CancelledError, ConnectionError, OSError):
            pass

    # ------------------------------------------------------------ main
    async def run(self) -> None:
        self.dir.mkdir(parents=True, exist_ok=True)
        if (self.dir / "meta.json").exists():
            raise FileExistsError(f"{self.dir} already holds a session")
        n = int(self.participant_id[1:])
        cond_order, input_order, collab = counterbalance(n)
        plan = build_plan(cond_order, input_order, collab, self.agent_enabled)
        scale = self.seconds / sum(s.weight for s in plan)
        total_frames = sum(max(2, round(s.weight * scale * HZ)) for s in plan)
        self.meta = self._meta(cond_order, input_order, collab)
        self._write_meta(ended=None)
        self.bufs = {name: _Buf(self.dir / name, HEADERS[name]) for name in HEADERS}

        self.t0 = 100.0 + self.rng.random() * 50  # monotonic "time since startup"
        self.cur_t = self.t0
        self.anchor_ms = self.meta["utc_anchor_ms"]
        self.frame = 0
        self.sim = 0.0
        self.cur = {"phase": "waiting", "cond": "none", "task": "none", "mode": "controllers"}
        self._lost = 0
        self._last_sample = -1.0
        self._dwell = {"obj": None, "ms": 0.0}
        self._prev = {}
        self._reconnect_at = None
        self._dropped = False
        self._next_sync = 0.0
        self._hand_on = {"left": False, "right": False}
        self._hand_pose = {}
        self._last = {}
        self._wall0 = time.monotonic()
        await self._connect()
        # live mode: the monitor may not be up yet; keep trying for a while before recording alone
        tries = 0
        while self.host and self.port and self._writer is None and tries < self.connect_retries:
            tries += 1
            await asyncio.sleep(1.0)
            await self._connect()

        died = False
        for seg in plan:
            if await self._run_segment(seg, scale, total_frames):
                died = True
                break
            if self._end:
                break
        if died:  # app killed: unflushed rows are lost, no manifest
            await self._disconnect()
            return
        self._flush_all()
        self._write_meta(ended=datetime.now(timezone.utc).isoformat())
        manifest = self._manifest()
        (self.dir / "manifest.json").write_text(json.dumps(manifest, indent=1), encoding="utf-8")
        self._send({"type": "session_closed", "session_uid": self.session_uid, "manifest": manifest})
        if self._writer is not None:
            try:
                await self._writer.drain()
            except Exception:
                pass
        await self._disconnect()
        self.ended_cleanly = True

    # ------------------------------------------------------------ segment loop
    async def _run_segment(self, seg: Segment, scale: float, total_frames: int) -> bool:
        """Returns True if the app 'died' during this segment."""
        nfr = max(2, round(seg.weight * scale * HZ))
        self.cur = {"phase": seg.phase, "cond": seg.condition, "task": seg.task_id, "mode": seg.mode}
        deleg = seg.delegation
        evs = []

        def add(idx, name, oid, src, details):
            evs.append((min(max(idx, 0), nfr - 1), len(evs), name, oid, src, details))

        add(0, "phase_start", seg.phase, "system", {})
        if seg.kind == "task":
            add(0, "task_start", seg.task_id, "system", {})
        if seg.kind == "practice":
            add(0, "practice_start", "", "system", {})
        for frac, name, oid, src, det in seg.events:
            add(int(frac * nfr), name, oid, src, det)
        if seg.kind == "task":
            add(nfr - 1, "task_end", seg.task_id, "system", {})
        if seg.kind == "practice":
            add(nfr - 1, "practice_end", "", "system", {})
        add(nfr - 1, "phase_end", seg.phase, "system", {})
        evs.sort()
        ei = 0
        i = 0
        while i < nfr:
            if self._cmds:
                self._handle_commands()
            if self._end:
                return False
            if self._paused or not self._started:
                await asyncio.sleep(0.005)
                continue
            if self._skip and seg.kind == "task":
                self._skip = False
                self._event("task_skipped", seg.task_id, "operator", deleg, {"reason": "operator"})
                i = nfr - 1
                evs = [e for e in evs if e[2] in ("task_end", "phase_end")]
                ei = 0
            if self.die_at is not None and self.sim >= self.die_at:
                return True
            if self.drop_wifi_at is not None and not self._dropped and self.sim >= self.drop_wifi_at:
                self._dropped = True
                await self._disconnect()
                self._reconnect_at = self.sim + self.reconnect_after
            if self._reconnect_at is not None and self.sim >= self._reconnect_at:
                self._reconnect_at = None
                await self._connect()
            gated = seg.gated and i < nfr * 0.5
            self._write_frame(seg, gated)
            while ei < len(evs) and evs[ei][0] <= i:
                _, _, name, oid, src, det = evs[ei]
                ei += 1
                if name == "questionnaire_item":
                    rt = 1500 + self.rng.randrange(0, 2500)
                    resp = self.rng.randrange(1, 8)
                    det = {"response": resp}
                    self.bufs["questionnaire.csv"].add(
                        _csv_line([f5(self.cur_t), self._utc(self.cur_t), seg.condition, oid, resp, rt]),
                        self.cur_t)
                self._event(name, oid, src, deleg, det)
            self._emit_live(total_frames)
            self.frame += 1
            self.sim += DT
            i += 1
            if self.frame % FLUSH_FRAMES == 0:
                self._flush_all()
            if self.frame % 45 == 0:
                if self.speed:
                    await asyncio.sleep(max(0.0, self._wall0 + self.sim / self.speed - time.monotonic()))
                else:
                    await asyncio.sleep(0)
        return False

    def _handle_commands(self) -> None:
        cmds, self._cmds = self._cmds, []
        for c in cmds:
            cmd = c["type"]
            ok, msg = True, ""
            if cmd == "start_session":
                self._started = True
                # adopt the operator's IDs, as the real app does, so the pulled folder matches the monitor
                for k in ("participant_id", "session_id", "session_number", "session_kind", "operator_id"):
                    if k in c:
                        self.meta[k] = c[k]
                self._write_meta(ended=None)
            elif cmd == "pause":
                if not self._paused:
                    self._paused = True
                    self._event("app_paused", "", "operator", "none", {})
            elif cmd == "resume":
                if self._paused:
                    self._paused = False
                    self._event("app_resumed", "", "operator", "none", {})
            elif cmd == "skip_task":
                self._skip = True
                self._event("operator_command", cmd, "operator", "none", {})
            elif cmd == "mark_trial_bad":
                self._event("trial_marked_bad", "", "operator", "none", {"reason": c.get("reason", "")})
            elif cmd == "end_session":
                self._end = True
                self._event("operator_command", cmd, "operator", "none", {})
            else:
                ok, msg = False, f"unexpected command {cmd}"
            self._send({"type": "ack", "cmd": cmd, "ok": ok, "message": msg})

    # ------------------------------------------------------------ output helpers
    def _utc(self, t: float) -> int:
        return self.anchor_ms + round((t - self.t0) * 1000)

    def _flush_all(self) -> None:
        for name, b in self.bufs.items():
            r = b.flush()
            if r:
                self._send({"type": "chain", "file": name, "n": b.chain.n, "bytes": r[0], "hash": r[1]})

    def _common(self, t: float) -> list[str]:
        c = self.cur
        return [f5(t), str(self._utc(t)), str(self.frame), c["phase"], c["cond"], c["task"], c["mode"]]

    def _event(self, name, oid, src, deleg, details) -> None:
        t = self.cur_t
        det = json.dumps(details, ensure_ascii=False, separators=(",", ":"))
        row = self._common(t) + [name, oid, src, deleg or "none", det]
        self.bufs["events.csv"].add(_csv_line(row), t)
        msg = dict(zip(HEADERS["events.csv"], row))
        msg.update(type="event", t_unity=t, t_utc_ms=self._utc(t), frame=self.frame)
        self._send(msg)

    # ------------------------------------------------------------ per-frame kinematics
    @staticmethod
    def _pose(s):
        """Synthetic walk inside 2 x 2 m + head turns."""
        pos = (0.7 * math.sin(0.35 * s), 1.62 + 0.01 * math.sin(2.2 * s), 0.7 * math.sin(0.23 * s + 1.0))
        return pos, 50 * math.sin(0.4 * s) + 20 * math.sin(1.3 * s), 8 * math.sin(0.7 * s), 2 * math.sin(0.5 * s)

    def _vel(self, key, pos, t):
        prev = self._prev.get(key)
        self._prev[key] = (pos, t)
        if prev is None or t <= prev[1]:
            return (0.0, 0.0, 0.0)
        return tuple((a - b) / (t - prev[1]) for a, b in zip(pos, prev[0]))

    def _write_frame(self, seg: Segment, gated: bool) -> None:
        t = self.t0 + self.sim + 0.0002 * math.sin(self.frame * 1.7)  # slight dt jitter, monotonic
        self.cur_t = t
        common = self._common(t)
        mode = seg.mode
        hp, yaw, pitch, roll = self._pose(self.sim)
        hq = euler_to_quat(yaw, pitch, roll)
        hv = self._vel("head", hp, t)
        prev = self._prev.get("head_ang")
        self._prev["head_ang"] = ((yaw, pitch, roll), t)
        if prev is None or t <= prev[1]:
            av = (0.0, 0.0, 0.0)
        else:
            d = t - prev[1]
            av = ((pitch - prev[0][1]) / d, (yaw - prev[0][0]) / d, (roll - prev[0][2]) / d)
        self.bufs["head.csv"].add(",".join(common + [
            *map(f5, hp), *map(f5, hq), f5(yaw), f5(pitch), f5(roll), *map(f5, hv), f5(norm(hv)),
            *map(f5, av), f5(norm(av)), "1"]), t)

        in_task = seg.phase in ("task", "practice")
        lost_now = False
        for hand, sgn in (("left", -1), ("right", 1)):
            off = (0.25 * sgn + 0.05 * math.sin(2 * self.sim + sgn), -0.35 + 0.08 * math.sin(1.7 * self.sim),
                   0.4 + 0.1 * math.sin(1.1 * self.sim + (0 if sgn > 0 else 1.5)))
            o = rotate(euler_to_quat(yaw, 0, 0), off)
            hpos = (hp[0] + o[0], hp[1] + o[1], hp[2] + o[2])
            hrot = euler_to_quat(yaw + 10 * sgn, pitch + 20 * math.sin(self.sim), 0)
            drop = seg.phase not in ("waiting", "end") and self.rng.random() < 0.01
            active_on = not gated and not drop
            ctrl_on = mode == "controllers" and active_on
            hand_on = mode == "hands" and active_on
            lost_now = lost_now or not active_on
            self._hand_on[hand] = hand_on
            vel = self._vel(hand, hpos, t)
            speed = norm(vel)
            trig = max(0.0, math.sin(1.1 * self.sim + sgn)) if in_task else 0.0
            if ctrl_on:
                grip = max(0.0, math.sin(0.9 * self.sim + 2 * sgn)) if in_task else 0.0
                angv = (0.0, 10 * math.cos(self.sim), 0.0)
                row = [hand, *map(f5, hpos), *map(f5, hrot), *map(f5, vel), f5(speed), *map(f5, angv),
                       f5(norm(angv)), "device", f5(trig), f5(grip), "1" if trig > 0.95 else "0", "0",
                       f5(0), f5(0), "1"]
            else:
                row = [hand] + [""] * 22 + ["0"]
            assert len(row) == 24
            self.bufs["controllers.csv"].add(",".join(common + row), t)
            if hand_on:
                pinch = 0.5 + 0.5 * math.sin(1.1 * self.sim + sgn) if in_task else 0.1
                fixed = [hand, "1", "1", f5(pinch), *map(f5, vel), f5(speed), f5(abs(15 * math.cos(self.sim))),
                         "finite_diff"]
                joints = []
                for p, r, rad in self._joints(hpos, hrot, sgn, pinch):
                    joints += [*map(f5, p), *map(f5, r), f5(rad), "1"]
            else:
                pinch = 0.0
                fixed = [hand, "0", "0", "", "", "", "", "", "", ""]
                joints = ["", "", "", "", "", "", "", "", "0"] * len(JOINTS)
            self.bufs["hands.csv"].add(",".join(common + fixed + joints), t)
            self._hand_pose[hand] = (hpos, hrot, speed, pinch)
        if lost_now and not gated:
            self._lost += 1

        gdir = rotate(hq, (0, 0, 1))
        cat, oid, dist = self._gaze_target(seg)
        hit = tuple(a + b * dist for a, b in zip(hp, gdir))
        if oid == self._dwell["obj"]:
            self._dwell["ms"] += DT * 1000
        else:
            self._dwell = {"obj": oid, "ms": 0.0}
        self.bufs["gaze.csv"].add(",".join(common + [
            *map(f5, hp), *map(f5, gdir), oid, cat, *map(f5, hit), f5(dist), f5(self._dwell["ms"]),
            "0", "", "", ""]), t)
        self._last = {"hp": hp, "hq": hq, "hv": hv, "av": av, "gdir": gdir, "dist": dist, "oid": oid}

    def _gaze_target(self, seg):
        if seg.phase != "task":
            return "environment", "island", 3.0
        return [("object", "obj01", 1.4), ("basket", "basket_red", 1.8), ("marker", "m1", 2.5),
                ("environment", "island", 3.0), ("object", "obj02", 1.2), ("agent", "pip", 2.0)][
            int(self.sim / 1.3) % 6]

    @staticmethod
    def _joints(hpos, hrot, sgn, pinch):
        out = []
        for name in JOINTS:
            if name == "wrist":
                off = (0.0, 0.0, 0.0)
            elif name == "palm":
                off = (0.0, 0.0, 0.05)
            else:
                f, seg = name.split("_", 1)
                bx, bz = FINGERS[f]
                idx = SEGMENTS.index(seg) + (1 if f == "thumb" else 0)
                off = (bx * sgn + (0.02 * idx * sgn if f == "thumb" else 0.0), -0.015 * idx * idx * pinch,
                       bz + 0.03 * idx - 0.01 * pinch * idx)
            p = rotate(hrot, off)
            out.append(((hpos[0] + p[0], hpos[1] + p[1], hpos[2] + p[2]), hrot,
                        0.008 if name.endswith("tip") else 0.006))
        return out

    # ------------------------------------------------------------ live messages
    def _emit_live(self, total_frames: int) -> None:
        if self.sim - self._last_sample >= SAMPLE_PERIOD - 1e-9:
            self._last_sample = self.sim
            L = self._last
            hp = self._hand_pose

            def dev(h):
                p, r, s, _ = hp[h]
                return {"p": [round(v, 4) for v in p], "r": [round(v, 4) for v in r], "speed": round(s, 4)}

            def hand(h):
                p, _, _, pinch = hp[h]
                return {"tracked": self._hand_on[h], "palm": [round(v, 4) for v in p], "pinch": round(pinch, 3)}

            self._send({
                "type": "sample", "t": round(self.cur_t, 5),
                "head": {"p": [round(v, 4) for v in L["hp"]], "r": [round(v, 4) for v in L["hq"]],
                         "speed": round(norm(L["hv"]), 4), "ang_speed": round(norm(L["av"]), 3)},
                "left": dev("left"), "right": dev("right"),
                "gaze": {"o": [round(v, 4) for v in L["hp"]], "d": [round(v, 4) for v in L["gdir"]],
                         "hit": L["oid"], "dist": round(L["dist"], 3)},
                "hands": {"left": hand("left"), "right": hand("right")},
            })
        if self.frame % HZ == 0:
            self._send({
                "type": "status", "phase": self.cur["phase"], "condition_id": self.cur["cond"],
                "task_id": self.cur["task"], "input_mode": self.cur["mode"],
                "hands_tracked": dict(self._hand_on),
                "progress": round(self.frame / max(1, total_frames), 4), "fps": 90.0,
                "tracking_lost_pct": round(100.0 * self._lost / max(1, self.frame), 2),
                "session_uid": self.session_uid})
        if self.sim >= self._next_sync:
            self._next_sync += CLOCK_SYNC_S
            self._event("clock_sync", "", "system", "none", {"utc_ms": self._utc(self.cur_t)})

    # ------------------------------------------------------------ meta / manifest
    def _meta(self, cond_order, input_order, collab) -> dict:
        now = datetime.now(timezone.utc)
        return {
            "participant_id": self.participant_id, "session_id": self.session_id,
            "session_number": int(self.session_id[1:]), "session_kind": "enrolment",
            "operator_id": self.operator_id, "device_id": self.device_id,
            "device_model": "Quest 3 (mock)", "device_serial_hash": hashlib.sha256(b"mock").hexdigest()[:16],
            "condition_order": cond_order, "input_order": input_order, "collab_order": collab,
            "agent_continuation_enabled": self.agent_enabled, "short_instructions": self.short_instructions,
            "app_version": "mock-0.1", "unity_version": "mock", "openxr_runtime": "mock", "xri_version": "mock",
            "refresh_rate_hz": HZ, "time_base": "Time.realtimeSinceStartupAsDouble",
            "utc_anchor_ms": int(now.timestamp() * 1000), "task_config": dict(TASK_CONFIG),
            "started_utc": now.isoformat(), "ended_utc": None,
            "eye_tracking_available": False, "hand_tracking_available": True,
        }

    def _write_meta(self, ended) -> None:
        self.meta["ended_utc"] = ended
        (self.dir / "meta.json").write_text(json.dumps(self.meta, indent=1), encoding="utf-8")

    def _manifest(self) -> dict:
        files = {}
        for name, b in self.bufs.items():
            files[name] = {"rows": b.rows, "bytes": b.bytes, "sha256": b.sha.hexdigest(),
                           "chain_blocks": b.chain.n, "chain_final": b.chain.hex,
                           "first_t_unity": float(f5(b.first_t)) if b.first_t is not None else None,
                           "last_t_unity": float(f5(b.last_t)) if b.last_t is not None else None}
        return {"format": MANIFEST_FORMAT, "session_uid": self.session_uid, "closed": True, "files": files}


# ---------------------------------------------------------------- beacon + CLI
class _Beacon(asyncio.DatagramProtocol):
    def __init__(self, fut):
        self.fut = fut

    def datagram_received(self, data, addr):
        try:
            msg = protocol.decode(data)
        except protocol.ProtocolError:
            return
        if msg["type"] == "beacon" and not self.fut.done():
            self.fut.set_result(msg)


async def wait_for_beacon(port: int = protocol.BEACON_PORT, timeout: float = 30.0) -> dict:
    loop = asyncio.get_running_loop()
    fut = loop.create_future()
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    sock.bind(("", port))
    sock.setblocking(False)
    transport, _ = await loop.create_datagram_endpoint(lambda: _Beacon(fut), sock=sock)
    try:
        return await asyncio.wait_for(fut, timeout)
    finally:
        transport.close()


async def _amain(a) -> None:
    host, port, pair = a.host, a.port, a.pair
    if a.live and not (host and port and pair):
        b = await wait_for_beacon(timeout=a.beacon_timeout)
        host, port, pair = host or b["host"], port or b["port"], pair or b["pair"]
    out = Path(a.out) if a.out else Path(tempfile.mkdtemp(prefix="tether_mock_"))
    h = MockHeadset(host if a.live else None, port if a.live else None, out, a.seconds,
                    drop_wifi_at=a.drop_wifi_at, die_at=a.die_at, pair=pair or "0000",
                    participant_id=a.participant, session_id=a.session, seed=a.seed,
                    speed=a.speed, wait_start=a.wait_start)
    await h.run()
    print(f"mock session written to {out}")


def main(argv=None) -> None:
    p = argparse.ArgumentParser(description="Mock Tether headset")
    p.add_argument("--out", help="session directory (created; must not already hold a session)")
    p.add_argument("--seconds", type=float, default=60.0, help="simulated session length (default 60; ~3000 = full)")
    p.add_argument("--participant", default="P900")
    p.add_argument("--session", default="S01")
    p.add_argument("--seed", type=int, default=0)
    p.add_argument("--speed", type=float, default=None, help="1.0 = real time; default as fast as possible")
    p.add_argument("--live", action="store_true")
    p.add_argument("--host")
    p.add_argument("--port", type=int)
    p.add_argument("--pair")
    p.add_argument("--wait-start", action="store_true", help="wait for start_session before recording")
    p.add_argument("--drop-wifi-at", type=float)
    p.add_argument("--die-at", type=float)
    p.add_argument("--beacon-timeout", type=float, default=30.0)
    a = p.parse_args(argv)
    if not a.live and not a.out:
        p.error("--out is required unless --live")
    asyncio.run(_amain(a))


if __name__ == "__main__":
    main()
