import asyncio
import dataclasses
import json

import httpx
import pytest
import uvicorn
import websockets

from tether_monitor import protocol
from tether_monitor.config import Config
from tether_monitor.mock_headset import MockHeadset
from tether_monitor.server import create_app


async def until(pred, timeout=8.0):
    end = asyncio.get_running_loop().time() + timeout
    while asyncio.get_running_loop().time() < end:
        r = pred()
        if asyncio.iscoroutine(r):
            r = await r
        if r:
            return r
        await asyncio.sleep(0.02)
    raise AssertionError("timed out waiting for condition")


class Live:
    pass


@pytest.fixture
async def live(tmp_path):
    cfg = dataclasses.replace(Config(), data_root=tmp_path / "data", tcp_port=0, beacon_port=0, http_port=0)
    app = create_app(cfg)
    server = uvicorn.Server(uvicorn.Config(app, host="127.0.0.1", port=0, log_level="warning", lifespan="on"))
    task = asyncio.create_task(server.serve())
    await until(lambda: server.started)
    L = Live()
    L.port = server.servers[0].sockets[0].getsockname()[1]
    L.link, L.root = app.state.link, cfg.data_root
    L.http = httpx.AsyncClient(base_url=f"http://127.0.0.1:{L.port}", timeout=10)
    L.tasks = []
    yield L
    await L.http.aclose()
    for t in L.tasks:
        t.cancel()
    server.should_exit = True
    await task


def mock(live, tmp_path, **kw):
    kw.setdefault("pair", live.link.pair)
    h = MockHeadset("127.0.0.1", live.link.tcp_port, tmp_path / f"mock{len(live.tasks)}", seconds=6.0,
                    seed=1, wait_start=True, speed=1.0, **kw)
    live.tasks.append(asyncio.create_task(h.run()))
    return h


async def state(live):
    return (await live.http.get("/api/state")).json()


async def hello_raw(live, pair=None, device="RAW1"):
    r, w = await asyncio.open_connection("127.0.0.1", live.link.tcp_port)
    w.write(protocol.encode({"type": "hello", "device_id": device, "device_model": "Q3",
                             "app_version": "t", "pair": pair or live.link.pair}))
    await w.drain()
    return r, w


START = {"participant_id": "P001", "operator_id": "OP01", "session_kind": "enrolment"}


async def test_mock_connects_with_pair_code(live, tmp_path):
    s = await state(live)
    assert not s["connected"] and len(s["pair"]) == 4 and s["pair"].isdigit()
    mock(live, tmp_path)
    await until(lambda: live.link.connected)
    s = await state(live)
    assert s["connected"] and s["device"]["device_id"] == "mock-quest3"


async def test_wrong_pair_rejected(live):
    wrong = "0000" if live.link.pair != "0000" else "1111"
    r, w = await hello_raw(live, pair=wrong)
    msg = protocol.decode(await asyncio.wait_for(r.readline(), 3))
    assert msg["type"] == "error" and "pairing" in msg["message"].lower()
    assert await asyncio.wait_for(r.readline(), 3) == b""
    assert not (await state(live))["connected"]
    w.close()


async def test_start_session_counterbalanced(live, tmp_path):
    mock(live, tmp_path)
    await until(lambda: live.link.connected)
    got = {}

    async def cycle(body):
        # one session at a time: end it, let the mock close and drop, then reconnect
        r = await live.http.post("/api/session/start", json=body)
        assert r.status_code == 200, r.text
        assert (await live.http.post("/api/session/end")).status_code == 200
        await until(lambda: live.link.session["ended"])
        await until(lambda: not live.link.connected)
        mock(live, tmp_path)
        await until(lambda: live.link.connected)
        return r.json()

    for pid in ("P001", "P002", "P003"):
        got[pid] = await cycle({**START, "participant_id": pid})
    m1, m2, m3 = got["P001"]["meta"], got["P002"]["meta"], got["P003"]["meta"]
    assert (m1["condition_order"], m1["input_order"]) == ("HL", "CH")
    assert (m2["condition_order"], m2["input_order"]) == ("LH", "CH")
    assert (m3["condition_order"], m3["input_order"]) == ("HL", "HC")
    assert m1["session_id"] == "S01" and m1["device_id"] == "mock-quest3"
    assert got["P001"]["raw_folder"].endswith("_mock-quest3_HLCH")
    assert (live.root / "Raw" / "P001" / got["P001"]["raw_folder"]).is_dir()
    ov = await cycle({**START, "participant_id": "P004", "condition_order": "HL", "input_order": "HC"})
    assert ov["meta"]["condition_order"] == "HL" and ov["meta"]["input_order"] == "HC"
    bad = await live.http.post("/api/session/start", json={**START, "participant_id": "Ansh"})
    assert bad.status_code == 422
    bad = await live.http.post("/api/session/start", json={**START, "participant_id": "P005", "operator_id": "Bob"})
    assert bad.status_code == 422


async def test_start_requires_headset(live):
    r = await live.http.post("/api/session/start", json=START)
    assert r.status_code == 409


async def test_start_refuses_existing_session(live, tmp_path):
    mock(live, tmp_path)
    await until(lambda: live.link.connected)
    assert (await live.http.post("/api/session/start", json={**START, "session_number": 1})).status_code == 200
    assert (await live.http.post("/api/session/end")).status_code == 200
    await until(lambda: live.link.session["ended"])
    await until(lambda: not live.link.connected)
    mock(live, tmp_path)
    await until(lambda: live.link.connected)
    before = sorted(p.name for p in (live.root / "Raw" / "P001").iterdir())
    r = await live.http.post("/api/session/start", json={**START, "session_number": 1})
    assert r.status_code == 409
    assert sorted(p.name for p in (live.root / "Raw" / "P001").iterdir()) == before


async def test_ws_receives_samples(live, tmp_path):
    mock(live, tmp_path)
    await until(lambda: live.link.connected)
    async with websockets.connect(f"ws://127.0.0.1:{live.port}/ws") as ws:
        first = json.loads(await asyncio.wait_for(ws.recv(), 3))
        assert first["type"] == "state" and first["connected"] is True
        assert (await live.http.post("/api/session/start", json=START)).status_code == 200
        seen = set()
        while not {"sample", "status", "event"} <= seen:
            seen.add(json.loads(await asyncio.wait_for(ws.recv(), 5))["type"])
    d = live.root / "Live" / "P001" / "S01"
    await until(lambda: (d / "live_samples.jsonl").exists() and (d / "live_events.jsonl").exists()
                and (d / "hashchain.jsonl").exists())
    first = json.loads((d / "live_samples.jsonl").read_text().splitlines()[0])
    assert first["type"] == "sample" and "head" in first


async def test_messages_before_session_not_stored(live):
    r, w = await hello_raw(live)
    await until(lambda: live.link.connected)
    w.write(protocol.encode({"type": "chain", "file": "head.csv", "n": 1, "bytes": 5, "hash": "ab"}))
    await w.drain()
    await asyncio.sleep(0.1)
    assert not list((live.root / "Live").glob("*/*"))
    w.close()


async def test_commands_ack(live, tmp_path):
    assert (await live.http.post("/api/session/pause")).status_code == 409
    mock(live, tmp_path)
    await until(lambda: live.link.connected)
    r = await live.http.post("/api/session/pause")
    assert r.status_code == 200 and r.json()["ok"] is True
    assert (await live.http.post("/api/session/mark_bad", json={"reason": "x"})).status_code == 200
    # the session was never started: nothing to pull or delete
    assert (await live.http.post("/api/session/pull_verify")).status_code == 409
    assert (await live.http.post("/api/session/delete_headset_copy")).status_code == 409


async def test_disconnect_reconnect_state(live):
    r, w = await hello_raw(live)
    await until(lambda: live.link.connected)
    w.close()
    await until(lambda: not live.link.connected)
    assert (await state(live))["connected"] is False
    r2, w2 = await hello_raw(live)
    await until(lambda: live.link.connected)
    assert (await state(live))["connected"] is True
    r3, w3 = await hello_raw(live, device="OTHER")
    msg = protocol.decode(await asyncio.wait_for(r3.readline(), 3))
    assert msg["type"] == "error"
    assert live.link.device["device_id"] == "RAW1"
    for x in (w2, w3):
        x.close()


async def test_session_survives_reconnect(live, tmp_path):
    h = mock(live, tmp_path)
    await until(lambda: live.link.connected)
    assert (await live.http.post("/api/session/start", json=START)).status_code == 200
    await h._disconnect()
    await until(lambda: not live.link.connected)
    s = await state(live)
    assert s["session"]["session_id"] == "S01" and not s["connected"]
    await h._connect()
    await until(lambda: live.link.connected)
    assert (await state(live))["session"]["session_id"] == "S01"


async def test_beacon_payload_has_pair(live):
    msg = protocol.decode(live.link.beacon_payload())
    assert msg["pair"] == live.link.pair and msg["port"] == live.link.tcp_port


async def test_subnet_check(live):
    assert live.link._allowed("127.0.0.1")
    assert live.link._allowed("192.168.1.20")
    assert not live.link._allowed("8.8.8.8")


async def test_start_while_active_409(live, tmp_path):
    mock(live, tmp_path)
    await until(lambda: live.link.connected)
    assert (await live.http.post("/api/session/start", json=START)).status_code == 200
    r = await live.http.post("/api/session/start", json={**START, "participant_id": "P002"})
    assert r.status_code == 409
    s = await state(live)
    assert s["session"]["participant_id"] == "P001"
    assert not (live.root / "Raw" / "P002").exists()


async def test_unacked_start_keeps_routing(live):
    r, w = await hello_raw(live)  # raw socket never acks
    await until(lambda: live.link.connected)
    old_send = live.link.send

    async def quick(cmd, timeout=0.3):
        return await old_send(cmd, timeout)
    live.link.send = quick
    resp = await live.http.post("/api/session/start", json=START)
    live.link.send = old_send
    assert resp.status_code == 504 and "Check the headset" in resp.json()["detail"]
    s = (await state(live))["session"]
    assert s["state"] == "unconfirmed"
    assert "start_unconfirmed" in (live.root / "Participants_Index.csv").read_text()
    # data keeps flowing into the live files
    w.write(protocol.encode({"type": "chain", "file": "head.csv", "n": 1, "bytes": 5, "hash": "ab"}))
    await w.drain()
    d = live.root / "Live" / "P001" / "S01"
    await until(lambda: (d / "hashchain.jsonl").exists())
    # a status carrying a session uid confirms it
    w.write(protocol.encode({"type": "status", "phase": "task", "condition_id": "high", "task_id": "none",
                             "input_mode": "controllers", "hands_tracked": {"left": 1, "right": 1},
                             "progress": 0.1, "fps": 90, "tracking_lost_pct": 0, "session_uid": "abc"}))
    await w.drain()
    await until(lambda: live.link.session["state"] == "recording")
    assert "recording" in (live.root / "Participants_Index.csv").read_text()
    w.close()


async def test_garbage_and_oversized_lines_survive(live):
    r, w = await hello_raw(live)
    await until(lambda: live.link.connected)
    w.write(b"not json at all\n{\"type\":\"nope\"}\n\xff\xfe\n")
    await w.drain()
    await asyncio.sleep(0.1)
    assert live.link.connected
    w.write(b"x" * (9 * 1024 * 1024) + b"\n")
    try:
        await w.drain()
    except (ConnectionError, OSError):
        pass
    await until(lambda: not live.link.connected)
    assert (await state(live))["connected"] is False
    r2, w2 = await hello_raw(live)  # server still accepts a headset
    await until(lambda: live.link.connected)
    w2.close()


async def test_chain_after_session_closed_is_stored(live):
    r, w = await hello_raw(live)
    await until(lambda: live.link.connected)
    live.link.begin_session({"participant_id": "P001", "session_id": "S01"}, live.root / "Live" / "P001" / "S01")
    w.write(protocol.encode({"type": "session_closed", "session_uid": "u", "manifest": {"closed": True}}))
    w.write(protocol.encode({"type": "chain", "file": "head.csv", "n": 9, "bytes": 5, "hash": "ab"}))
    w.write(protocol.encode({"type": "sample", "t": 1.0, "head": {}, "left": {}, "right": {}, "gaze": {}, "hands": {}}))
    await w.drain()
    d = live.root / "Live" / "P001" / "S01"
    await until(lambda: (d / "hashchain.jsonl").exists())
    assert json.loads((d / "session_closed.json").read_text())["manifest"] == {"closed": True}
    assert '"n":9' in (d / "hashchain.jsonl").read_text()
    await asyncio.sleep(0.1)
    assert not (d / "live_samples.jsonl").exists()
    w.close()


def test_ws_queue_sheds_samples_first():
    from tether_monitor.server import _ws_queue_put
    q = asyncio.Queue(maxsize=3)
    for m in ({"type": "event"}, {"type": "sample", "i": 1}, {"type": "status"}):
        _ws_queue_put(q, m)
    _ws_queue_put(q, {"type": "connection"})
    assert [m["type"] for m in q._queue] == ["event", "status", "connection"]
    _ws_queue_put(q, {"type": "sample"})
    assert [m["type"] for m in q._queue] == ["event", "status", "connection"]


async def test_force_end_dead_headset(live, tmp_path):
    h = mock(live, tmp_path)
    await until(lambda: live.link.connected)
    assert (await live.http.post("/api/session/start", json=START)).status_code == 200
    await h._disconnect()  # battery died: no session_closed ever arrives
    await until(lambda: not live.link.connected)
    r = await live.http.post("/api/session/end")
    assert r.status_code == 409 and "force" in r.json()["detail"]
    assert not live.link.session["ended"]
    r = await live.http.post("/api/session/end", json={"force": True})
    assert r.status_code == 200
    assert "ended_no_headset" in (live.root / "Participants_Index.csv").read_text()
    assert "force_end" in (live.root / "Collection_Log.csv").read_text()
    live.tasks[0].cancel()
    mock(live, tmp_path)
    await until(lambda: live.link.connected)
    r = await live.http.post("/api/session/start", json={**START, "participant_id": "P002"})
    assert r.status_code == 200, r.text


async def test_force_end_without_session_409(live):
    r, w = await hello_raw(live)
    await until(lambda: live.link.connected)
    assert (await live.http.post("/api/session/end", json={"force": True})).status_code == 409
    w.close()


def _status(uid):
    return protocol.encode({"type": "status", "phase": "task", "condition_id": "high", "task_id": "none",
                            "input_mode": "controllers", "hands_tracked": {"left": 1, "right": 1},
                            "progress": 0.1, "fps": 90, "tracking_lost_pct": 0, "session_uid": uid})


async def test_reconnect_after_force_end_stores_but_not_active(live):
    r, w = await hello_raw(live)
    await until(lambda: live.link.connected)
    live.link.begin_session({"participant_id": "P001", "session_id": "S01", "operator_id": "OP01",
                             "device_id": "RAW1"}, live.root / "Live" / "P001" / "S01")
    live.link.confirm_session()
    w.write(_status("uidA"))
    await w.drain()
    await until(lambda: live.link.session["uid"] == "uidA")
    w.close()
    await until(lambda: not live.link.connected)
    assert (await live.http.post("/api/session/end", json={"force": True})).status_code == 200
    r2, w2 = await hello_raw(live)
    await until(lambda: live.link.connected)
    w2.write(_status("uidA"))
    w2.write(protocol.encode({"type": "sample", "t": 1.0, "head": {}, "left": {}, "right": {}, "gaze": {}, "hands": {}}))
    await w2.drain()
    d = live.root / "Live" / "P001" / "S01"
    await until(lambda: (d / "live_samples.jsonl").exists())
    assert live.link.session["ended"] is True
    s = (await state(live))["session"]
    assert s["ended"] is True
    w2.close()


def test_tail_jsonl_skips_torn_line(tmp_path):
    from tether_monitor.server import _tail_jsonl
    p = tmp_path / "x.jsonl"
    p.write_text("".join(json.dumps({"i": i}) + "\n" for i in range(5000)) + '{"torn":', encoding="utf-8")
    got = _tail_jsonl(p, 100, chunk=512)
    assert [g["i"] for g in got] == list(range(4900, 5000))
    assert _tail_jsonl(tmp_path / "missing.jsonl", 10) == []


async def test_recent_backfills_a_reloaded_dashboard(live, tmp_path):
    assert (await live.http.get("/api/recent")).json() == {"samples": [], "events": [], "sample_age_s": None}
    mock(live, tmp_path)
    await until(lambda: live.link.connected)
    assert (await live.http.post("/api/session/start", json=START)).status_code == 200
    d = live.root / "Live" / "P001" / "S01"
    await until(lambda: (d / "live_events.jsonl").exists() and (d / "live_samples.jsonl").exists())
    r = (await live.http.get("/api/recent")).json()
    assert r["samples"] and r["samples"][-1]["type"] == "sample"
    assert r["events"] and r["events"][0]["type"] == "event"
    assert 0 <= r["sample_age_s"] < 5
    s = await state(live)
    assert isinstance(s["session"]["started_at"], float)
