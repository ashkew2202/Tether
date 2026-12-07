import asyncio
import csv
import hashlib
import json
from pathlib import Path

import pytest

from tether_monitor import protocol
from tether_monitor.hashchain import chain_file
from tether_monitor.mock_headset import MockHeadset
from tether_monitor.schema import CSV_FILES, EVENTS, HEADERS, META_KEYS


def make(tmp_path, seconds=6.0, **kw):
    return MockHeadset(None, None, tmp_path / "sess", seconds=seconds, seed=1, **kw)


def rows(path):
    with open(path, newline="", encoding="utf-8") as f:
        return list(csv.reader(f))


async def test_mock_writes_exact_headers(tmp_path):
    await make(tmp_path).run()
    d = tmp_path / "sess"
    assert len(HEADERS["hands.csv"]) == 251
    for name in CSV_FILES:
        first = (d / name).read_text(encoding="utf-8").split("\n", 1)[0]
        assert first == ",".join(HEADERS[name]), name


async def test_mock_manifest_matches_files(tmp_path):
    await make(tmp_path).run()
    d = tmp_path / "sess"
    man = json.loads((d / "manifest.json").read_text())
    assert man["format"] == "tether-v1" and man["closed"] is True and man["session_uid"]
    assert set(man["files"]) == set(CSV_FILES)
    for name, m in man["files"].items():
        data = (d / name).read_bytes()
        assert m["bytes"] == len(data)
        assert m["sha256"] == hashlib.sha256(data).hexdigest()
        r = rows(d / name)
        assert m["rows"] == len(r) - 1
        if m["rows"]:
            assert m["first_t_unity"] == pytest.approx(float(r[1][0]))
            assert m["last_t_unity"] == pytest.approx(float(r[-1][0]))
    meta = json.loads((d / "meta.json").read_text())
    assert set(META_KEYS) <= set(meta) and meta["ended_utc"]


async def test_mock_chain_final_matches_file(tmp_path):
    sent = []
    h = make(tmp_path)
    h._test_sink = sent.append
    await h.run()
    d = tmp_path / "sess"
    man = json.loads((d / "manifest.json").read_text())
    for name, m in man["files"].items():
        chains = [c for c in sent if c["type"] == "chain" and c["file"] == name]
        assert len(chains) == m["chain_blocks"]
        assert chains[-1]["hash"] == m["chain_final"]
        assert chains[-1]["bytes"] == m["bytes"]
        # offsets implied by chain messages reproduce the hashes from the file
        offs, pos = [], 0
        for c in chains:
            offs.append(pos)
            pos = c["bytes"]
        assert chain_file(d / name, offs) == [c["hash"] for c in chains]


async def test_mock_die_at_leaves_no_manifest(tmp_path):
    await make(tmp_path, seconds=6.0, die_at=3.0).run()
    d = tmp_path / "sess"
    assert not (d / "manifest.json").exists()
    assert (d / "head.csv").exists() and (d / "meta.json").exists()
    assert len(rows(d / "head.csv")) > 90  # recorded something before dying
    assert json.loads((d / "meta.json").read_text())["ended_utc"] is None


async def test_session_structure_and_events(tmp_path):
    await make(tmp_path, seconds=12.0).run()
    d = tmp_path / "sess"
    meta = json.loads((d / "meta.json").read_text())
    ev = rows(d / "events.csv")
    hdr = ev[0]
    ci = {k: i for i, k in enumerate(hdr)}
    names = [r[ci["event"]] for r in ev[1:]]
    assert set(names) <= set(EVENTS)
    # P900-style counterbalancing: 2 conditions x 2 input modes
    tasks = [(r[ci["condition_id"]], r[ci["input_mode"]], r[ci["task_id"]]) for r in ev[1:] if r[ci["event"]] == "task_start"]
    assert len(tasks) == 2 * 2 * 5
    assert [t[0] for t in tasks[:10]] == [meta["condition_order"] == "HL" and "high" or "low"] * 10
    first_mode = "controllers" if meta["input_order"] == "CH" else "hands"
    assert tasks[0][1] == first_mode
    per_block = [t[2] for t in tasks[:5]]
    assert per_block[:2] == ["manipulation", "navigation"]
    assert len(set(per_block[2:])) == 3
    # practice only on first use of each input mode
    assert names.count("practice_start") == 2
    assert names.count("input_mode_switch") >= 2
    assert names.count("questionnaire_item") == 12
    assert len(rows(d / "questionnaire.csv")) == 13
    assert "clock_sync" in names


async def test_tracking_rows_in_blocks(tmp_path):
    await make(tmp_path, seconds=12.0).run()
    d = tmp_path / "sess"
    hr = rows(d / "hands.csv")
    hc = {k: i for i, k in enumerate(hr[0])}
    cr = rows(d / "controllers.csv")
    cc = {k: i for i, k in enumerate(cr[0])}
    # two rows per frame for hands and controllers, both written every frame
    nframes = len(rows(d / "head.csv")) - 1
    assert len(hr) - 1 == 2 * nframes and len(cr) - 1 == 2 * nframes
    seen_tracked_hand = seen_untracked_hand = seen_ctrl = seen_ctrl_off = False
    for r in hr[1:]:
        if r[hc["input_mode"]] == "hands" and r[hc["is_tracked"]] == "1" and r[hc["phase"]] == "task":
            seen_tracked_hand = True
            assert r[hc["wrist_px"]] != "" and r[hc["wrist_valid"]] == "1"
            assert len(r) == 251
        if r[hc["input_mode"]] == "controllers" and r[hc["phase"]] == "task":
            assert r[hc["is_tracked"]] == "0" and r[hc["wrist_px"]] == "" and r[hc["wrist_valid"]] == "0"
            seen_untracked_hand = True
    for r in cr[1:]:
        if r[cc["input_mode"]] == "controllers" and r[cc["tracked"]] == "1" and r[cc["phase"]] == "task":
            seen_ctrl = True
        if r[cc["input_mode"]] == "hands" and r[cc["phase"]] == "task":
            assert r[cc["tracked"]] == "0"
            seen_ctrl_off = True
    assert seen_tracked_hand and seen_untracked_hand and seen_ctrl and seen_ctrl_off


async def test_live_messages_and_wifi_drop(tmp_path):
    received = []
    connections = []

    async def handle(reader, writer):
        connections.append(1)
        try:
            while True:
                line = await reader.readline()
                if not line:
                    break
                received.append(protocol.decode(line))
        except Exception:
            pass

    server = await asyncio.start_server(handle, "127.0.0.1", 0)
    port = server.sockets[0].getsockname()[1]
    h = MockHeadset("127.0.0.1", port, tmp_path / "sess", seconds=8.0, seed=2,
                    drop_wifi_at=3.0, reconnect_after=1.0, pair="1234")
    await h.run()
    await asyncio.sleep(0.05)
    server.close()
    types = {m["type"] for m in received}
    assert {"hello", "status", "sample", "event", "chain", "session_closed"} <= types
    assert len(connections) == 2  # dropped and reconnected
    assert received[0]["type"] == "hello" and received[0]["pair"] == "1234"
    # recording continued through the drop: manifest still complete
    man = json.loads((tmp_path / "sess" / "manifest.json").read_text())
    live_chains = [m for m in received if m["type"] == "chain" and m["file"] == "head.csv"]
    assert len(live_chains) < man["files"]["head.csv"]["chain_blocks"]  # live gap


async def test_delegation_permission_vocabulary(tmp_path):
    from tether_monitor.schema import DELEGATION_PERMISSIONS
    await make(tmp_path, seconds=12.0).run()
    ev = rows(tmp_path / "sess" / "events.csv")
    ci = {k: i for i, k in enumerate(ev[0])}
    expect = {"collab_human_plus_agent": "place_piece", "collab_agent_continuation": "continue_alone"}
    for r in ev[1:]:
        d = r[ci["delegation_permission"]]
        assert d in DELEGATION_PERMISSIONS
        assert d == expect.get(r[ci["task_id"]], "none"), r
    assert {r[ci["delegation_permission"]] for r in ev[1:]} == set(DELEGATION_PERMISSIONS)
