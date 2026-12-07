import os
import stat

import pytest

from tether_monitor.store import DataStore, SessionExistsError, counterbalance, participant_seq

COLLAB = ["collab_agent_continuation", "collab_human_only", "collab_human_plus_agent"]


def make_meta(pid="P001", sid="S01", device="Q3A", co="HL", io="CH"):
    return {"participant_id": pid, "session_id": sid, "device_id": device,
            "condition_order": co, "input_order": io, "operator_id": "OP01",
            "date": "2026-12-08"}


def read_csv(path):
    import csv
    with open(path, newline="", encoding="utf-8") as f:
        return list(csv.reader(f))


def test_layout_created(tmp_path):
    s = DataStore(tmp_path / "root")
    s.ensure_layout()
    for d in ("Raw", "Live", "QualityReports"):
        assert (tmp_path / "root" / d).is_dir()
    assert read_csv(tmp_path / "root" / "Participants_Index.csv") == [
        ["participant_id", "first_seen_utc", "sessions", "last_session", "last_status"]]
    assert read_csv(tmp_path / "root" / "Collection_Log.csv") == [
        ["utc", "participant_id", "session_id", "operator_id", "device_id", "action", "notes"]]


def test_reserve_twice_raises(tmp_path):
    s = DataStore(tmp_path)
    s.ensure_layout()
    p = s.reserve_session(make_meta())
    assert p == tmp_path / "Raw" / "P001" / "S01_2026-12-08_Q3A_HLCH"
    assert p.is_dir()
    with pytest.raises(SessionExistsError):
        s.reserve_session(make_meta(device="Q3B", co="LH"))  # same pid+session, any folder


def test_next_session_number(tmp_path):
    s = DataStore(tmp_path)
    s.ensure_layout()
    assert s.next_session_number("P001") == 1
    s.reserve_session(make_meta())
    assert s.next_session_number("P001") == 2
    assert s.next_session_number("P002") == 1


def test_counterbalance_first_six():
    got = [counterbalance(n) for n in range(1, 7)]
    assert [g[0] for g in got] == ["HL", "LH", "HL", "LH", "HL", "LH"]
    assert [g[1] for g in got] == ["CH", "CH", "HC", "HC", "CH", "CH"]
    perms = [g[2] for g in got]
    assert perms[0] == ["collab_agent_continuation", "collab_human_only", "collab_human_plus_agent"]
    assert len({tuple(p) for p in perms}) == 6
    assert all(sorted(p) == COLLAB for p in perms)
    assert counterbalance(7)[2] == perms[0]


def test_participant_seq():
    assert participant_seq("P001") == 1
    assert participant_seq("P912") == 912
    with pytest.raises(ValueError):
        participant_seq("Anna")


def test_index_updates(tmp_path):
    s = DataStore(tmp_path)
    s.ensure_layout()
    s.reserve_session(make_meta())
    s.reserve_session(make_meta(sid="S02"))
    s.reserve_session(make_meta(pid="P002"))
    s.set_status("P001", "S02", "complete")
    rows = {r[0]: r for r in read_csv(tmp_path / "Participants_Index.csv")[1:]}
    assert rows["P001"][2:] == ["2", "S02", "complete"]
    assert rows["P002"][3] == "S01"
    assert not list(tmp_path.glob("*.tmp"))


def test_log_appends(tmp_path):
    s = DataStore(tmp_path)
    s.ensure_layout()
    s.log("start", participant_id="P001", session_id="S01", operator_id="OP01",
          device_id="Q3A", notes="a, \"b\"")
    rows = read_csv(tmp_path / "Collection_Log.csv")
    assert rows[1][1:] == ["P001", "S01", "OP01", "Q3A", "start", 'a, "b"']
    assert rows[1][0].endswith("Z")


def test_live_dir(tmp_path):
    s = DataStore(tmp_path)
    s.ensure_layout()
    assert s.live_dir("P001", "S01") == tmp_path / "Live" / "P001" / "S01"


def test_read_only_after_mark(tmp_path):
    s = DataStore(tmp_path)
    s.ensure_layout()
    d = s.reserve_session(make_meta())
    (d / "sub").mkdir()
    (d / "head.csv").write_text("x")
    (d / "sub" / "a.csv").write_text("y")
    s.mark_read_only(d)
    for f in (d / "head.csv", d / "sub" / "a.csv"):
        assert not os.access(f, os.W_OK)
        with pytest.raises(PermissionError):
            f.write_text("z")
    # allow cleanup
    for f in (d / "head.csv", d / "sub" / "a.csv"):
        os.chmod(f, stat.S_IWRITE)


@pytest.mark.parametrize("change", [
    {"input_order": None}, {"input_order": "XX"}, {"condition_order": "HH"},
    {"session_id": "S1"}, {"date": "08-12-2026"}])
def test_reserve_rejects_bad_fields(tmp_path, change):
    s = DataStore(tmp_path)
    s.ensure_layout()
    meta = make_meta()
    meta.update(change)
    with pytest.raises(ValueError):
        s.reserve_session(meta)
    assert not (tmp_path / "Raw" / "P001").exists() or not list((tmp_path / "Raw" / "P001").iterdir())


def test_reserve_missing_input_order_key(tmp_path):
    s = DataStore(tmp_path)
    s.ensure_layout()
    meta = make_meta()
    del meta["input_order"]
    with pytest.raises(ValueError):
        s.reserve_session(meta)
