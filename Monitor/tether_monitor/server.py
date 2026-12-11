"""FastAPI app: operator API, WebSocket feed and static dashboard."""
from __future__ import annotations

import asyncio
import csv
import json
import shutil
import time
from contextlib import asynccontextmanager
from datetime import datetime
from pathlib import Path

from fastapi import FastAPI, HTTPException, WebSocket, WebSocketDisconnect
from fastapi.staticfiles import StaticFiles
from pydantic import BaseModel

from . import adb as adbmod
from .config import Config, validate_ids
from .devicelink import DeviceLink, DeviceNotConnected
from .schema import SESSION_KINDS, TASK_IDS
from .report import write_report
from . import sessions as sessmod
from .store import DataStore, SessionExistsError, counterbalance, participant_seq
from .verify import verify_session

STATIC_DIR = Path(__file__).parent / "static"
COMMANDS = {"pause": "pause", "resume": "resume", "skip_task": "skip_task",
            "mark_bad": "mark_trial_bad", "end": "end_session"}
_COLLAB_IDS = sorted(t for t in TASK_IDS if t.startswith("collab_"))


class StartBody(BaseModel):
    participant_id: str
    operator_id: str = "OP00"   # no operator entry in the dashboard; kept in meta as a fixed value
    session_kind: str = "enrolment"
    short_instructions: bool = False
    agent_continuation_enabled: bool = True
    session_number: int | None = None
    condition_order: str | None = None
    input_order: str | None = None
    collab_order: list[str] | None = None


class ActionBody(BaseModel):
    reason: str = ""
    force: bool = False


RECENT_SAMPLES = 1300  # ~65 s at 20 Hz: covers the longest chart window
RECENT_EVENTS = 400


def _tail_jsonl(path: Path, n: int, chunk: int = 1 << 16) -> list[dict]:
    """Last ``n`` JSON lines of a file that may still be growing (a torn last line is skipped)."""
    if not path.exists():
        return []
    with path.open("rb") as f:
        f.seek(0, 2)
        end = pos = f.tell()
        data = b""
        while pos > 0 and data.count(b"\n") <= n:
            pos = max(0, pos - chunk)
            f.seek(pos)
            data = f.read(end - pos)
    lines = data.split(b"\n")
    if pos > 0:
        lines = lines[1:]  # first line is partial
    out = []
    for ln in lines[-(n + 1):]:
        try:
            out.append(json.loads(ln))
        except ValueError:
            continue
    return out[-n:]


def _ws_queue_put(q: asyncio.Queue, msg: dict) -> None:
    """Never let a slow browser block the link; shed samples before anything else."""
    if q.full():
        dq = q._queue  # type: ignore[attr-defined]
        for i, m in enumerate(dq):
            if m["type"] == "sample":
                del dq[i]
                break
        else:
            if msg["type"] == "sample":
                return
            dq.popleft()
    q.put_nowait(msg)


def create_app(config: Config, *, beacon_addr: tuple[str, int] | None = None) -> FastAPI:
    store = DataStore(config.data_root)
    link = DeviceLink(config, store, beacon_addr=beacon_addr)
    start_lock = asyncio.Lock()
    adb_lock = asyncio.Lock()
    adb = adbmod.Adb(config.adb_path, config.headset_sessions_dir)

    @asynccontextmanager
    async def lifespan(app: FastAPI):
        store.ensure_layout()
        await link.start()
        try:
            yield
        finally:
            await link.stop()

    app = FastAPI(title="Tether Monitor", lifespan=lifespan)
    app.state.link, app.state.store, app.state.config, app.state.adb = link, store, config, adb

    def state() -> dict:
        s = link.session
        return {
            "connected": link.connected, "device": link.device, "pair": link.pair,
            "tcp_port": link.tcp_port, "status": link.status,
            "session": None if s is None else {
                "participant_id": s["meta"]["participant_id"], "session_id": s["meta"]["session_id"],
                "ended": s["ended"], "state": s["state"], "meta": s["meta"],
                "last_verify": s.get("last_verify"), "headset_deleted": bool(s.get("headset_deleted")),
                "started_at": s.get("started_at")},
        }

    @app.get("/api/state")
    async def get_state():
        return state()

    @app.get("/api/recent")
    async def recent():
        """Recent live samples and events of the current session, so a reloaded dashboard can backfill."""
        s = link.session
        if not s:
            return {"samples": [], "events": [], "sample_age_s": None}
        d: Path = s["live_dir"]
        samples = _tail_jsonl(d / "live_samples.jsonl", RECENT_SAMPLES)
        events = _tail_jsonl(d / "live_events.jsonl", RECENT_EVENTS)
        sp = d / "live_samples.jsonl"
        age = max(0.0, time.time() - sp.stat().st_mtime) if sp.exists() else None
        return {"samples": samples, "events": events, "sample_age_s": age}

    @app.get("/api/participants")
    async def participants():
        rows = []
        if store.index_path.exists():
            with store.index_path.open(newline="", encoding="utf-8") as f:
                rows = list(csv.DictReader(f))
        for r in rows:
            r["next_session_number"] = store.next_session_number(r["participant_id"])
        return rows

    @app.get("/api/sessions")
    async def list_sessions():
        """Every stored session (read-only), newest first."""
        return await asyncio.to_thread(sessmod.list_sessions, store)

    @app.get("/api/sessions/{pid}/{sid}")
    async def session_detail(pid: str, sid: str):
        """Everything about one stored session for the researcher's session page (read-only)."""
        try:
            sessmod.check_ids(pid, sid)
            return await asyncio.to_thread(sessmod.load_session, store, pid, sid)
        except ValueError as e:
            raise HTTPException(422, str(e)) from None
        except sessmod.NotFound as e:
            raise HTTPException(404, str(e)) from None

    @app.post("/api/session/start")
    async def start_session(body: StartBody):
        async with start_lock:
            if not link.connected:
                raise HTTPException(409, "No headset is connected.")
            cur = link.session
            if cur and not cur["ended"]:
                raise HTTPException(409, f"Session {cur['meta']['session_id']} for {cur['meta']['participant_id']} "
                                    "is still active. End it first.")
            if body.session_kind not in SESSION_KINDS:
                raise HTTPException(422, f"session_kind must be one of {', '.join(SESSION_KINDS)}.")
            try:
                cond, inp, collab = counterbalance(participant_seq(body.participant_id))
                number = body.session_number or store.next_session_number(body.participant_id)
                device_id = link.device["device_id"]
                validate_ids(body.participant_id, number, body.operator_id, device_id)
            except ValueError as e:
                raise HTTPException(422, str(e)) from None
            cond = body.condition_order or cond
            inp = body.input_order or inp
            collab = body.collab_order or collab
            if cond not in ("HL", "LH") or inp not in ("CH", "HC"):
                raise HTTPException(422, "condition_order must be HL or LH and input_order CH or HC.")
            if sorted(collab) != _COLLAB_IDS:
                raise HTTPException(422, "collab_order must list the three collaboration tasks once each.")
            sid = f"S{number:02d}"
            meta = {
                "participant_id": body.participant_id, "session_id": sid, "session_number": number,
                "session_kind": body.session_kind, "operator_id": body.operator_id, "device_id": device_id,
                "condition_order": cond, "input_order": inp, "collab_order": collab,
                "agent_continuation_enabled": body.agent_continuation_enabled,
                "short_instructions": body.short_instructions, "date": datetime.now().strftime("%Y-%m-%d"),
            }
            try:
                raw = store.reserve_session(meta)
            except SessionExistsError as e:
                raise HTTPException(409, str(e)) from None
            except ValueError as e:
                raise HTTPException(422, str(e)) from None
            link.begin_session(meta, store.live_dir(body.participant_id, sid))
            link.session["raw_dir"] = raw
            link.session["started_at"] = time.time()
            store.log("start_session", participant_id=body.participant_id, session_id=sid,
                      operator_id=body.operator_id, device_id=device_id, notes=raw.name)
            pid = body.participant_id
            try:
                ack = await link.send({"type": "start_session", **meta})
            except (DeviceNotConnected, asyncio.TimeoutError):
                # The headset may be recording anyway: keep routing live data to this session.
                link.session["state"] = "unconfirmed"
                store.set_status(pid, sid, "start_unconfirmed")
                raise HTTPException(504, "The headset did not confirm the start. Check the headset: it may be "
                                    "recording. Live data is still being stored for this session.") from None
            if not ack["ok"]:
                try:
                    await link.send({"type": "end_session"})  # best effort
                except (DeviceNotConnected, asyncio.TimeoutError):
                    pass
                store.set_status(pid, sid, "start_failed")
                link.clear_session()
                raise HTTPException(502, f"Headset refused to start: {ack['message']}. "
                                    "Check the headset before trying again.")
            link.confirm_session()
            return {"ok": True, "meta": meta, "raw_folder": raw.name}

    def _ended_session() -> dict:
        s = link.session
        if not s:
            raise HTTPException(409, "There is no session to copy. Start and end a session first.")
        if not s["ended"]:
            raise HTTPException(409, "End the session before copying it off the headset.")
        if not s.get("uid"):
            raise HTTPException(409, "The headset never reported this session's id, so it cannot be found on "
                                "the headset. Copy it by hand and run the verifier.")
        return s

    def _pull_and_verify(s: dict) -> dict:
        m = s["meta"]
        pid, sid, uid = m["participant_id"], m["session_id"], s["uid"]
        raw: Path = s["raw_dir"]
        copied = raw.is_dir() and any(raw.iterdir())
        if not copied:
            incoming = store.root / ".incoming" / f"{uid}-{datetime.now().strftime('%H%M%S%f')}"
            try:
                pulled = adb.pull_session(uid, incoming)
                meta_p = pulled / "meta.json"
                if meta_p.exists():
                    got = json.loads(meta_p.read_text(encoding="utf-8"))
                    if (got.get("participant_id"), got.get("session_id")) != (pid, sid):
                        raise adbmod.AdbError(
                            f"The headset folder belongs to {got.get('participant_id')} "
                            f"{got.get('session_id')}, not {pid} {sid}. Nothing was filed.")
                raw.mkdir(parents=True, exist_ok=True)
                for item in pulled.iterdir():
                    shutil.move(str(item), str(raw / item.name))
            finally:
                shutil.rmtree(incoming, ignore_errors=True)
        result = verify_session(raw, s["live_dir"] / "hashchain.jsonl")
        jp, hp = write_report(result, store.root / "QualityReports", pid, sid)
        s["last_verify"] = result.status
        store.set_status(pid, sid, result.status)
        store.log("pull_verify", participant_id=pid, session_id=sid, operator_id=m["operator_id"],
                  device_id=m["device_id"], notes=f"{result.status}; {'re-verified' if copied else 'copied'}")
        if result.status == "verified":
            store.mark_read_only(raw)
        return {"ok": True, "status": result.status, "copied": not copied, "report": result.to_dict(),
                "report_html": hp.name, "raw_folder": raw.name}

    @app.post("/api/session/pull_verify")
    async def pull_verify():
        s = _ended_session()
        if adb_lock.locked():
            raise HTTPException(409, "A copy is already running.")
        async with adb_lock:
            try:
                return await asyncio.to_thread(_pull_and_verify, s)
            except adbmod.AdbMissing as e:
                raise HTTPException(503, str(e)) from None
            except (adbmod.AdbError, ValueError) as e:
                raise HTTPException(409, str(e)) from None

    @app.post("/api/session/delete_headset_copy")
    async def delete_headset_copy():
        s = _ended_session()
        if s.get("last_verify") != "verified":
            raise HTTPException(409, "The headset copy is kept until Pull & verify reports verified.")
        if s.get("headset_deleted"):
            return {"ok": True, "message": "The headset copy was already deleted."}
        async with adb_lock:
            try:
                await asyncio.to_thread(adb.remove_session, s["uid"])
            except adbmod.AdbMissing as e:
                raise HTTPException(503, str(e)) from None
            except (adbmod.AdbError, ValueError) as e:
                raise HTTPException(409, str(e)) from None
        s["headset_deleted"] = True
        m = s["meta"]
        store.log("delete_headset_copy", participant_id=m["participant_id"], session_id=m["session_id"],
                  operator_id=m["operator_id"], device_id=m["device_id"])
        return {"ok": True, "message": "Headset copy deleted. The verified copy is on this laptop."}

    @app.post("/api/session/{action}")
    async def command(action: str, body: ActionBody | None = None):
        if action not in COMMANDS:
            raise HTTPException(404, "Unknown session action.")
        cmd = {"type": COMMANDS[action]}
        if action == "mark_bad":
            cmd["reason"] = (body.reason if body else "")
        force = action == "end" and bool(body and body.force)
        cur = link.session
        try:
            ack = await link.send(cmd)
        except DeviceNotConnected as e:
            if not force:
                hint = " If the headset died, end the session with force." if action == "end" else ""
                raise HTTPException(409, f"{e}{hint}") from None
            ack = None
        except asyncio.TimeoutError:
            if not force:
                raise HTTPException(504, "The headset did not answer in time.") from None
            ack = None
        if force:
            if not cur or cur["ended"]:
                raise HTTPException(409, "There is no active session to end.")
            cur["ended"], cur["forced"] = True, True
            m = cur["meta"]
            store.set_status(m["participant_id"], m["session_id"], "ended" if ack and ack["ok"] else "ended_no_headset")
            store.log("force_end", participant_id=m["participant_id"], session_id=m["session_id"],
                      operator_id=m["operator_id"], device_id=m["device_id"])
            return {"ok": True, "message": "Session ended on the monitor."
                    + ("" if ack and ack["ok"] else " The headset did not confirm; check it.")}
        s = link.session
        if s and action == "end" and ack["ok"] and s["state"] == "unconfirmed":
            s["ended"] = True  # operator ended a start we never confirmed
            store.set_status(s["meta"]["participant_id"], s["meta"]["session_id"], "closed")
        if s:
            store.log(COMMANDS[action], participant_id=s["meta"]["participant_id"],
                      session_id=s["meta"]["session_id"], operator_id=s["meta"]["operator_id"],
                      device_id=s["meta"]["device_id"])
        return {"ok": ack["ok"], "message": ack["message"]}

    @app.websocket("/ws")
    async def ws(sock: WebSocket):
        await sock.accept()
        q: asyncio.Queue = asyncio.Queue(maxsize=200)
        fn = lambda m: _ws_queue_put(q, m)  # noqa: E731
        link.listeners.add(fn)
        async def watch_client():  # notice the browser closing while we wait for messages
            try:
                while True:
                    await sock.receive_text()
            except (WebSocketDisconnect, RuntimeError):
                pass

        watcher = asyncio.create_task(watch_client())
        try:
            await sock.send_text(json.dumps({"type": "state", **state()}))
            while not watcher.done():
                getter = asyncio.create_task(q.get())
                await asyncio.wait({getter, watcher}, return_when=asyncio.FIRST_COMPLETED)
                if not getter.done():
                    getter.cancel()
                    break
                await sock.send_text(json.dumps(getter.result()))
        except (WebSocketDisconnect, RuntimeError):
            pass
        finally:
            watcher.cancel()
            link.listeners.discard(fn)

    @app.middleware("http")
    async def _no_cache(request, call_next):   # dashboard files change between versions: always fetch fresh
        resp = await call_next(request)
        if not request.url.path.startswith("/api"):
            resp.headers["Cache-Control"] = "no-cache"
        return resp

    app.mount("/", StaticFiles(directory=STATIC_DIR, html=True), name="static")
    return app
