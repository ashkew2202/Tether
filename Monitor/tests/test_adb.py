"""Pull & verify over adb, with a fake adb executable standing in for the headset."""
import asyncio
import dataclasses
import json
import os
import stat
import sys
import textwrap

import httpx
import pytest
import uvicorn

from tether_monitor import adb as adbmod
from tether_monitor.config import Config
from tether_monitor.mock_headset import MockHeadset
from tether_monitor.server import create_app

REMOTE = "/sdcard/Android/data/com.tether.vr/files/sessions"

FAKE = textwrap.dedent(r'''
    import json, os, shutil, sys
    cfg = json.load(open(os.environ["FAKE_ADB"], encoding="utf-8"))
    with open(cfg["log"], "a", encoding="utf-8") as f:
        f.write(json.dumps(sys.argv[1:]) + "\n")
    a = sys.argv[1:]
    if a[:1] == ["-s"]:
        a = a[2:]
    def local(remote):
        uid = remote.rsplit("/", 1)[1]
        return uid, cfg["sessions"].get(uid)
    if a == ["devices"]:
        print("List of devices attached")
        for serial, state in cfg["devices"]:
            print(f"{serial}\t{state}")
    elif a[:2] == ["shell", "ls"]:
        uid, src = local(a[2])
        if not src or not os.path.isdir(src):
            print(f"ls: {a[2]}: No such file or directory", file=sys.stderr); sys.exit(1)
    elif a[0] == "pull":
        uid, src = local(a[1])
        shutil.copytree(src, os.path.join(a[2], uid))
        print("1 file pulled")
    elif a[:3] == ["shell", "rm", "-r"]:
        uid, src = local(a[3])
        shutil.rmtree(src)
    else:
        print("unknown", a, file=sys.stderr); sys.exit(2)
''')


class FakeAdb:
    def __init__(self, tmp_path, monkeypatch):
        d = tmp_path / "fakeadb"
        d.mkdir()
        (d / "fake_adb.py").write_text(FAKE, encoding="utf-8")
        if os.name == "nt":
            self.path = d / "adb.cmd"
            self.path.write_text(f'@"{sys.executable}" "{d / "fake_adb.py"}" %*\n', encoding="utf-8")
        else:
            self.path = d / "adb"
            self.path.write_text(f'#!/bin/sh\nexec "{sys.executable}" "{d / "fake_adb.py"}" "$@"\n')
            self.path.chmod(0o755)
        self.cfg_path, self.log = d / "cfg.json", d / "log.jsonl"
        self.cfg = {"devices": [["1WMHH000000000", "device"]], "sessions": {}, "log": str(self.log)}
        self.save()
        monkeypatch.setenv("FAKE_ADB", str(self.cfg_path))

    def save(self):
        self.cfg_path.write_text(json.dumps(self.cfg), encoding="utf-8")

    def calls(self):
        return [json.loads(x) for x in self.log.read_text().splitlines()] if self.log.exists() else []


@pytest.fixture
def fake(tmp_path, monkeypatch):
    return FakeAdb(tmp_path, monkeypatch)


# ---------------------------------------------------------------- Adb class
def test_adb_missing(tmp_path):
    with pytest.raises(adbmod.AdbMissing, match="adb was not found"):
        adbmod.Adb(tmp_path / "nope" / "adb.exe", REMOTE).devices()


def test_unauthorized_message(fake):
    fake.cfg["devices"] = [["1WMHH000000000", "unauthorized"]]
    fake.save()
    with pytest.raises(adbmod.DeviceUnauthorized, match="Allow USB debugging"):
        adbmod.Adb(fake.path, REMOTE).device()


def test_multiple_devices_refused(fake):
    fake.cfg["devices"] = [["A1", "device"], ["B2", "device"]]
    fake.save()
    with pytest.raises(adbmod.MultipleDevices, match="Unplug everything except the headset"):
        adbmod.Adb(fake.path, REMOTE).pull_session("abc", fake.path.parent / "out")
    assert not any(c and "pull" in c for c in fake.calls())


def test_no_device(fake):
    fake.cfg["devices"] = []
    fake.save()
    with pytest.raises(adbmod.NoDevice):
        adbmod.Adb(fake.path, REMOTE).device()


def test_bad_uid_never_reaches_shell(fake):
    with pytest.raises(ValueError):
        adbmod.Adb(fake.path, REMOTE).remove_session("x; rm -rf /")
    assert not any("rm" in c for c in fake.calls())


def test_missing_session_on_headset(fake, tmp_path):
    with pytest.raises(adbmod.SessionNotOnHeadset):
        adbmod.Adb(fake.path, REMOTE).pull_session("abc123", tmp_path / "dest")
    assert not (tmp_path / "dest").exists()


# ---------------------------------------------------------------- server flow
async def until(pred, timeout=10.0):
    end = asyncio.get_running_loop().time() + timeout
    while asyncio.get_running_loop().time() < end:
        if pred():
            return
        await asyncio.sleep(0.02)
    raise AssertionError("timed out")


@pytest.fixture
async def live(tmp_path, fake):
    cfg = dataclasses.replace(Config(), data_root=tmp_path / "data", tcp_port=0, beacon_port=0, http_port=0,
                              adb_path=fake.path)
    app = create_app(cfg)
    server = uvicorn.Server(uvicorn.Config(app, host="127.0.0.1", port=0, log_level="warning", lifespan="on"))
    task = asyncio.create_task(server.serve())
    await until(lambda: server.started)
    port = server.servers[0].sockets[0].getsockname()[1]
    http = httpx.AsyncClient(base_url=f"http://127.0.0.1:{port}", timeout=30)
    ns = type("L", (), {})()
    ns.link, ns.root, ns.http, ns.fake, ns.tasks = app.state.link, cfg.data_root, http, fake, []
    yield ns
    await http.aclose()
    for t in ns.tasks:
        t.cancel()
    server.should_exit = True
    await task


async def run_session(live, tmp_path, pid="P900"):
    """Start a session with the mock, end it, and register the mock's folder as the headset copy."""
    h = MockHeadset("127.0.0.1", live.link.tcp_port, tmp_path / "headset" / "s", seconds=4.0, seed=3,
                    wait_start=True, speed=1.0, pair=live.link.pair, participant_id=pid)
    live.tasks.append(asyncio.create_task(h.run()))
    await until(lambda: live.link.connected)
    r = await live.http.post("/api/session/start", json={"participant_id": pid, "operator_id": "OP01"})
    assert r.status_code == 200, r.text
    await until(lambda: live.link.session.get("uid"))
    assert (await live.http.post("/api/session/end")).status_code == 200
    await until(lambda: live.link.session["ended"] and (h.dir / "manifest.json").exists())
    await until(lambda: not live.link.connected)
    live.fake.cfg["sessions"] = {h.session_uid: str(h.dir)}
    live.fake.save()
    return h, r.json()


async def test_pull_then_verify_moves_into_raw(live, tmp_path):
    h, started = await run_session(live, tmp_path)
    r = await live.http.post("/api/session/pull_verify")
    assert r.status_code == 200, r.text
    body = r.json()
    assert body["status"] == "verified", body["report"]["checks"]
    raw = live.root / "Raw" / "P900" / started["raw_folder"]
    assert (raw / "manifest.json").exists() and (raw / "head.csv").exists()
    assert not os.access(raw / "head.csv", os.W_OK)  # filed read-only
    assert not list((live.root / ".incoming").iterdir())  # temp copy cleaned up
    assert (live.root / "QualityReports" / "P900_S01.json").exists()
    idx = (live.root / "Participants_Index.csv").read_text()
    assert "verified" in idx
    assert h.dir.exists()  # nothing deleted on the headset yet
    # a second press re-verifies the filed copy instead of pulling again
    pulls = sum(1 for c in live.fake.calls() if "pull" in c)
    r2 = await live.http.post("/api/session/pull_verify")
    assert r2.json()["status"] == "verified" and r2.json()["copied"] is False
    assert sum(1 for c in live.fake.calls() if "pull" in c) == pulls
    # only now may the headset copy go
    d = await live.http.post("/api/session/delete_headset_copy")
    assert d.status_code == 200, d.text
    assert not h.dir.exists()
    for p in raw.iterdir():
        os.chmod(p, stat.S_IWRITE)


async def test_delete_refused_when_not_verified(live, tmp_path):
    h, _ = await run_session(live, tmp_path)
    d = await live.http.post("/api/session/delete_headset_copy")
    assert d.status_code == 409 and "verified" in d.json()["detail"]
    # corrupt the headset copy: verification fails, delete stays refused
    with (h.dir / "head.csv").open("a", encoding="utf-8") as f:
        f.write("garbage,row\n")
    r = await live.http.post("/api/session/pull_verify")
    assert r.status_code == 200 and r.json()["status"] != "verified"
    d = await live.http.post("/api/session/delete_headset_copy")
    assert d.status_code == 409
    assert h.dir.exists()
    assert not any("rm" in c for c in live.fake.calls())


async def test_pull_refused_while_recording_and_adb_errors_are_plain(live, tmp_path):
    assert (await live.http.post("/api/session/pull_verify")).status_code == 409  # no session
    h, _ = await run_session(live, tmp_path)
    live.fake.cfg["devices"] = [["1WMHH000000000", "unauthorized"]]
    live.fake.save()
    r = await live.http.post("/api/session/pull_verify")
    assert r.status_code == 409 and "Allow USB debugging" in r.json()["detail"]
    assert h.dir.exists()
