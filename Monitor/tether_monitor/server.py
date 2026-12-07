"""FastAPI app: operator API, WebSocket feed and static dashboard."""
from __future__ import annotations

import asyncio
import csv
import json
from contextlib import asynccontextmanager
from datetime import datetime
from pathlib import Path

from fastapi import FastAPI, HTTPException, WebSocket, WebSocketDisconnect
from fastapi.staticfiles import StaticFiles
from pydantic import BaseModel

from .config import Config, validate_ids
from .devicelink import DeviceLink, DeviceNotConnected
from .schema import SESSION_KINDS, TASK_IDS
from .store import DataStore, SessionExistsError, counterbalance, participant_seq

STATIC_DIR = Path(__file__).parent / "static"
COMMANDS = {"pause": "pause", "resume": "resume", "skip_task": "skip_task",
            "mark_bad": "mark_trial_bad", "end": "end_session"}
_COLLAB_IDS = sorted(t for t in TASK_IDS if t.startswith("collab_"))


class StartBody(BaseModel):
    participant_id: str
    operator_id: str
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

    @asynccontextmanager
    async def lifespan(app: FastAPI):
        store.ensure_layout()
        await link.start()
        try:
            yield
        finally:
            await link.stop()

    app = FastAPI(title="Tether Monitor", lifespan=lifespan)
    app.state.link, app.state.store, app.state.config = link, store, config

    def state() -> dict:
        s = link.session
        return {
            "connected": link.connected, "device": link.device, "pair": link.pair,
            "tcp_port": link.tcp_port, "status": link.status,
            "session": None if s is None else {
                "participant_id": s["meta"]["participant_id"], "session_id": s["meta"]["session_id"],
                "ended": s["ended"], "state": s["state"], "meta": s["meta"]},
        }

    @app.get("/api/state")
    async def get_state():
        return state()

    @app.get("/api/participants")
    async def participants():
        rows = []
        if store.index_path.exists():
            with store.index_path.open(newline="", encoding="utf-8") as f:
                rows = list(csv.DictReader(f))
        for r in rows:
            r["next_session_number"] = store.next_session_number(r["participant_id"])
        return rows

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

    @app.post("/api/session/pull_verify")
    async def pull_verify():
        raise HTTPException(501, "not implemented until adb task")

    @app.post("/api/session/delete_headset_copy")
    async def delete_headset_copy():
        raise HTTPException(501, "not implemented until adb task")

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

    app.mount("/", StaticFiles(directory=STATIC_DIR, html=True), name="static")
    return app
