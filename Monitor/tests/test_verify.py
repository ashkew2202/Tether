import asyncio
import hashlib
import json
import shutil

import pytest

from tether_monitor import protocol
from tether_monitor.mock_headset import MockHeadset
from tether_monitor.report import write_report
from tether_monitor.verify import verify_session


def _write_live(path, chains):
    path.write_text("".join(json.dumps(c) + "\n" for c in chains), encoding="utf-8")


def _fix_manifest(d):
    """Recompute bytes/sha/rows so only the intended defect remains."""
    man = json.loads((d / "manifest.json").read_text())
    for name, m in man["files"].items():
        data = (d / name).read_bytes()
        m["bytes"] = len(data)
        m["sha256"] = hashlib.sha256(data).hexdigest()
        m["rows"] = data.count(b"\n") - 1
    (d / "manifest.json").write_text(json.dumps(man), encoding="utf-8")


def _rewrite_lines(path, fn):
    lines = path.read_bytes().decode("utf-8").split("\n")
    out = [lines[0]] + [fn(i, ln) for i, ln in enumerate(lines[1:], start=1)]
    path.write_bytes("\n".join(out).encode("utf-8"))


def _failing(res, severity=None):
    return [c for c in res.checks if not c.ok and (severity is None or c.severity == severity)]


@pytest.fixture(scope="module")
def clean(tmp_path_factory):
    base = tmp_path_factory.mktemp("clean")
    sent = []
    h = MockHeadset(None, None, base / "sess", seconds=12.0, seed=1)
    h._test_sink = sent.append
    asyncio.run(h.run())
    chains = [m for m in sent if m["type"] == "chain"]
    _write_live(base / "hashchain.jsonl", chains)
    return base


@pytest.fixture
def work(clean, tmp_path):
    shutil.copytree(clean / "sess", tmp_path / "sess")
    shutil.copy(clean / "hashchain.jsonl", tmp_path / "hashchain.jsonl")
    return tmp_path


def test_clean_session_verified(work):
    res = verify_session(work / "sess", work / "hashchain.jsonl")
    assert res.status == "verified", [c for c in res.checks if not c.ok]
    assert not _failing(res, "error")
    assert not _failing(res, "warning")
    hs = res.stats["files"]["head.csv"]
    assert hs["rows"] > 900 and hs["mean_hz"] == pytest.approx(90, rel=0.05)
    assert hs["max_gap_ms"] < 50 and hs["dup_timestamps"] == 0
    assert res.stats["files"]["hands.csv"]["rows"] == 2 * hs["rows"]
    # every task once per input mode per condition
    assert len(res.stats["tasks"]) == 2 * 2 * 5
    assert res.stats["tasks"]["high|controllers|navigation"]["marker_reached"] == 8


def test_no_live_chain_is_warning(work):
    res = verify_session(work / "sess", None)
    assert res.status == "verified"
    assert any(c.name == "chain" and not c.ok and c.severity == "warning" for c in res.checks)


def test_edited_byte_fails_chain(work):
    live = [json.loads(x) for x in (work / "hashchain.jsonl").read_text().splitlines()]
    head = [c for c in live if c["file"] == "head.csv"]
    target = head[2]  # block 3
    pos = head[1]["bytes"] + 10
    p = work / "sess" / "head.csv"
    data = bytearray(p.read_bytes())
    data[pos] = ord("7") if data[pos] != ord("7") else ord("8")
    p.write_bytes(bytes(data))
    res = verify_session(work / "sess", work / "hashchain.jsonl")
    assert res.status == "failed"
    msgs = [c.message for c in _failing(res, "error") if c.name.startswith("chain")]
    assert any("head.csv" in m and f"block {target['n']}" in m for m in msgs), msgs
    assert any(c.name.startswith("manifest") for c in _failing(res, "error"))


def test_wifi_drop_is_warning(tmp_path):
    received = []

    async def go():
        async def handle(reader, writer):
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
                        drop_wifi_at=3.0, reconnect_after=1.0)
        await h.run()
        await asyncio.sleep(0.05)
        server.close()

    asyncio.run(go())
    _write_live(tmp_path / "hashchain.jsonl", [m for m in received if m["type"] == "chain"])
    res = verify_session(tmp_path / "sess", tmp_path / "hashchain.jsonl")
    assert res.status == "verified", [c for c in res.checks if not c.ok]
    assert not _failing(res, "error")
    assert any("live gap" in c.message for c in _failing(res, "warning"))


def test_died_session_incomplete_not_crash(tmp_path):
    sent = []
    h = MockHeadset(None, None, tmp_path / "sess", seconds=6.0, seed=3, die_at=3.0)
    h._test_sink = sent.append
    asyncio.run(h.run())
    _write_live(tmp_path / "hashchain.jsonl", [m for m in sent if m["type"] == "chain"])
    for live in (None, tmp_path / "hashchain.jsonl"):
        res = verify_session(tmp_path / "sess", live)
        assert res.status == "incomplete"
        assert res.stats["files"]["head.csv"]["rows"] > 90
        assert not _failing(res, "error"), _failing(res, "error")


def test_died_session_missing_files_does_not_crash(tmp_path):
    d = tmp_path / "sess"
    d.mkdir()
    (d / "head.csv").write_text("garbage,header\n1,2\n", encoding="utf-8")
    res = verify_session(d, None)
    assert res.status in ("incomplete", "failed")
    assert any(c.name.startswith("headers") and not c.ok for c in res.checks)


def test_tracking_lost_warning(work):
    d = work / "sess"
    _rewrite_lines(d / "head.csv", lambda i, ln: ln[:-1] + "0" if ln and i % 4 == 0 else ln)

    _fix_manifest(d)
    res = verify_session(d, None)
    c = [c for c in res.checks if c.name == "tracking_lost:head.csv"]
    assert c and not c[0].ok and c[0].severity == "warning"
    assert res.stats["files"]["head.csv"]["tracking_lost_pct"] > 20
    assert res.status == "verified"


def test_hands_untracked_in_task_warning(work):
    d = work / "sess"

    def lose(i, ln):
        f = ln.split(",")
        if len(f) == 251 and f[6] == "hands" and f[3] == "task" and i % 2 == 0:
            f[8] = "0"
            return ",".join(f)
        return ln

    _rewrite_lines(d / "hands.csv", lose)
    _fix_manifest(d)
    res = verify_session(d, None)
    assert any(c.name.startswith("hands_untracked") and not c.ok and c.severity == "warning"
               for c in res.checks)


def test_reordered_timestamps_fail(work):
    d = work / "sess"
    lines = (d / "head.csv").read_bytes().decode().split("\n")
    lines[100], lines[101] = lines[101], lines[100]
    (d / "head.csv").write_bytes("\n".join(lines).encode())
    _fix_manifest(d)
    res = verify_session(d, None)
    assert res.status == "failed"
    assert any(c.name == "t_unity_order:head.csv" and not c.ok and c.severity == "error" for c in res.checks)


def test_missing_task_and_skip_excuse(work):
    d = work / "sess"
    # drop every navigation task_end for high/hands -> error; marking it skipped excuses the markers
    def kill(i, ln):
        f = ln.split(",")
        if len(f) > 7 and f[7] == "task_end" and f[4] == "high" and f[5] == "navigation" and f[6] == "hands":
            return ""
        return ln

    _rewrite_lines(d / "events.csv", lambda i, ln: kill(i, ln))
    _fix_manifest(d)
    res = verify_session(d, None)
    assert res.status == "failed"
    msg = " ".join(c.message for c in _failing(res, "error") if c.name == "task_events")
    assert "high|hands|navigation" in msg and "task_end" in msg


def test_config_skipped_task_not_flagged(tmp_path):
    h = MockHeadset(None, None, tmp_path / "sess", seconds=12.0, seed=1, agent_continuation_enabled=False)
    asyncio.run(h.run())
    res = verify_session(tmp_path / "sess", None)
    assert not [c for c in _failing(res, "error") if c.name == "task_events"], _failing(res)


def test_report_files(work, tmp_path):
    res = verify_session(work / "sess", work / "hashchain.jsonl")
    out = tmp_path / "rep"
    jp, hp = write_report(res, out, "P900", "S01")
    data = json.loads(jp.read_text(encoding="utf-8"))
    assert data["status"] == "verified" and data["checks"] and "files" in data["stats"]
    html = hp.read_text(encoding="utf-8")
    assert "verified" in html and "P900" in html and "head.csv" in html
    assert "http://" not in html and "https://" not in html


def _trunc(path, drop=15):
    data = path.read_bytes()
    path.write_bytes(data[:-drop])


def test_truncated_last_rows_without_manifest_incomplete(work):
    d = work / "sess"
    (d / "manifest.json").unlink()
    _trunc(d / "hands.csv", 40)
    _trunc(d / "head.csv", 10)
    ev = (d / "events.csv").read_bytes()
    (d / "events.csv").write_bytes(ev[:-3] + "\u00e9".encode("utf-8")[:1])  # half a multibyte char
    res = verify_session(d, None)
    assert res.status == "incomplete", [c for c in res.checks if not c.ok and c.severity == "error"]
    assert not _failing(res, "error")
    assert any(c.name == "hands_columns" and c.severity == "warning" and not c.ok for c in res.checks)


def test_garbled_header_without_manifest_is_warning(work):
    d = work / "sess"
    (d / "manifest.json").unlink()
    (d / "gaze.csv").write_bytes(b"t_unity,t_utc_")
    res = verify_session(d, None)
    assert res.status == "incomplete" and not _failing(res, "error")


def test_manifest_not_closed_is_incomplete(work):
    d = work / "sess"
    man = json.loads((d / "manifest.json").read_text())
    man["closed"] = False
    (d / "manifest.json").write_text(json.dumps(man))
    assert verify_session(d, None).status == "incomplete"


def _stream_warns(res, name):
    return [c for c in res.checks if c.name == f"stream:{name}" and not c.ok and c.severity == "warning"]


def test_empty_stream_file_warns(work):
    d = work / "sess"
    hdr = (d / "hands.csv").read_bytes().split(b"\n", 1)[0] + b"\n"
    (d / "hands.csv").write_bytes(hdr)
    _fix_manifest(d)
    res = verify_session(d, None)
    assert any("no data rows" in c.message for c in _stream_warns(res, "hands.csv"))


def test_stream_row_ratio_warns(work):
    d = work / "sess"
    lines = (d / "gaze.csv").read_bytes().split(b"\n")
    (d / "gaze.csv").write_bytes(b"\n".join(lines[:-60]) + b"\n")  # about 5% fewer rows
    _fix_manifest(d)
    res = verify_session(d, None)
    assert any("expected about" in c.message for c in _stream_warns(res, "gaze.csv"))


def test_stream_short_span_warns(work):
    d = work / "sess"
    lines = (d / "head.csv").read_bytes().decode().split("\n")
    f = lines[-2].split(",")
    f[0] = f"{float(f[0]) + 5:.5f}"
    lines[-2] = ",".join(f)
    (d / "head.csv").write_bytes("\n".join(lines).encode())
    _fix_manifest(d)
    res = verify_session(d, None)
    assert any("covers" in c.message for c in _stream_warns(res, "gaze.csv"))


def test_unreadable_inputs_become_checks(work, tmp_path):
    d = work / "sess"
    (d / "events.csv").unlink()
    (d / "events.csv").mkdir()  # reading a directory raises OSError
    res = verify_session(d, work / "hashchain.jsonl")
    assert res.status == "failed" and res.checks
    res = verify_session(work / "sess", work)  # live chain path is a directory
    assert any(c.name == "chain" and not c.ok for c in res.checks)


def test_report_stem(work, tmp_path):
    res = verify_session(work / "sess", None)
    jp, hp = write_report(res, tmp_path / "r", "P900", "S01")
    assert jp.name == "P900_S01.json" and hp.name == "P900_S01.html"
