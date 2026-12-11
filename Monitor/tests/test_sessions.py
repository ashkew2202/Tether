"""Read-only session views for the researcher's session page (synthetic data, test IDs only)."""
import csv
import dataclasses
import json

import pytest
from fastapi.testclient import TestClient

from tether_monitor import sessions as S
from tether_monitor.config import Config
from tether_monitor.schema import HEADERS
from tether_monitor.server import create_app
from tether_monitor.store import DataStore

PID, SID = "P950", "S01"
FOLDER = "S01_2026-12-10_PC-test_HLHC"


def ev(t, event, obj="", cond="high", task="none", inp="hands", phase="task", src="system", details=None):
    return {"type": "event", "t_unity": t, "t_utc_ms": 1_000_000 + int(t * 1000), "frame": int(t * 72), "phase": phase,
            "condition_id": cond, "task_id": task, "input_mode": inp, "event": event, "object_id": obj,
            "action_source": src, "delegation_permission": "none", "details_json": json.dumps(details or {})}


EVENTS = [
    ev(1, "immersion_applied", "high", phase="instructions", details={"layers": ["sky", "island"]}),
    ev(2, "task_start", "manipulation", task="manipulation"),
    ev(3, "grab", "obj01", task="manipulation", src="human"),
    ev(4, "object_reset", "obj01", task="manipulation", details={"reason": "dropped"}),
    ev(5, "input_mode_switch", "controllers", task="manipulation", details={"to": "controllers", "unexpected": True}),
    ev(12, "task_end", "manipulation", task="manipulation", details={"reason": "completed", "placed_correct": 12}),
    ev(13, "task_start", "navigation", task="navigation", inp="controllers"),
    ev(20, "questionnaire_item", "sus1", phase="questionnaire", src="human", details={"response": 6, "response_time_ms": 900}),
]


def samples():
    out = []
    for k in range(0, 200):   # 2..22 s at 10 Hz, walking along x; hands seen only for the first half
        t = 2 + k * 0.1
        out.append({"type": "sample", "t": t, "head": {"p": [k * 0.01, 1.6, 0.0]},
                    "left": {"tracked": t > 13}, "right": {"tracked": False},
                    "hands": {"left": {"tracked": t < 7}, "right": {"tracked": False}}})
    return out


def write_live(root, pid=PID, sid=SID, meta=True):
    d = root / "Live" / pid / sid
    d.mkdir(parents=True)
    (d / "live_events.jsonl").write_text("".join(json.dumps(e) + "\n" for e in EVENTS) + '{"torn', encoding="utf-8")
    (d / "live_samples.jsonl").write_text("".join(json.dumps(s) + "\n" for s in samples()), encoding="utf-8")
    if meta:
        (d / "session_meta.json").write_text(json.dumps({"participant_id": pid, "session_id": sid, "operator_id": "OP00",
                                                         "condition_order": "HL", "input_order": "HC"}), encoding="utf-8")
    return d


@pytest.fixture
def store(tmp_path):
    st = DataStore(tmp_path / "data")
    st.ensure_layout()
    st.log("start_session", participant_id=PID, session_id=SID, operator_id="OP00", device_id="PC-test", notes=FOLDER)
    return st


def test_list_and_load_from_live(store):
    write_live(store.root)
    (store.root / "Raw" / PID / FOLDER).mkdir(parents=True)   # reserved, not pulled yet
    rows = S.list_sessions(store)
    assert [(r["participant_id"], r["session_id"]) for r in rows] == [(PID, SID)]
    assert rows[0]["condition_order"] == "HL" and rows[0]["input_order"] == "HC" and not rows[0]["pulled"]

    d = S.load_session(store, PID, SID)
    assert d["sources"]["events"] == "live stream"
    assert "operator_id" not in d["meta"] and d["meta"]["condition_order"] == "HL"
    assert d["summary"]["events"] == len(EVENTS)          # torn last line skipped
    sort, nav = d["segments"]
    assert (sort["label"], sort["condition"], sort["input"], sort["outcome"]) == ("Sorting", "high", "hands", "completed")
    assert sort["duration_s"] == 10 and sort["resets"] == 1 and sort["input_holds"] == 1
    assert sort["result"]["placed_correct"] == 12
    assert sort["tracking_lost_pct"] == pytest.approx(50, abs=2)   # hands seen 2-7 s of 2-12 s
    assert sort["head_distance_m"] == pytest.approx(1.0, abs=0.02) and sort["path"]
    assert nav["outcome"] == "not finished" and nav["input"] == "controllers"
    assert [(b["condition"], b["input"], b["segments"]) for b in d["blocks"]] == [("high", "hands", [0]), ("high", "controllers", [1])]
    assert [s["index"] for s in d["segments"]] == [0, 1]
    assert d["blocks"][0]["layers"] == ["sky", "island"]
    assert d["questionnaire"] == [{"t": 20, "condition": "high", "item": "sus1", "response": 6, "rt_ms": 900}]
    assert all("operator_id" not in r for r in d["log"])
    assert str(store.root) not in json.dumps(d)            # never leaks the data path


def test_pulled_copy_preferred(store):
    write_live(store.root, meta=False)
    raw = store.root / "Raw" / PID / FOLDER
    raw.mkdir(parents=True)
    with (raw / "events.csv").open("w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=HEADERS["events.csv"], extrasaction="ignore")
        w.writeheader()
        w.writerows(EVENTS[:2])
    (raw / "meta.json").write_text(json.dumps({"participant_id": PID, "session_id": SID, "app_version": "0.1.0"}), encoding="utf-8")
    d = S.load_session(store, PID, SID)
    assert d["sources"]["events"] == "headset copy" and d["sources"]["pulled"]
    assert d["summary"]["events"] == 2 and d["meta"]["app_version"] == "0.1.0"


def test_partial_meta_from_folder_name(store):
    write_live(store.root, meta=False)
    d = S.load_session(store, PID, SID)
    assert d["meta"]["_partial"] and d["meta"]["device_id"] == "PC-test" and d["meta"]["input_order"] == "HC"


@pytest.mark.parametrize("pid,sid", [("..", "S01"), ("P950", "../x"), ("p950", "S01"), ("P950", "S1")])
def test_bad_ids_rejected(store, pid, sid):
    with pytest.raises(ValueError):
        S.load_session(store, pid, sid)


def test_endpoints(tmp_path):
    cfg = dataclasses.replace(Config(), data_root=tmp_path / "data", tcp_port=0, beacon_port=0, http_port=0)
    app = create_app(cfg)
    st = app.state.store
    st.ensure_layout()
    write_live(st.root)
    c = TestClient(app)   # no lifespan: the headset link is not started
    assert [r["session_id"] for r in c.get("/api/sessions").json()] == [SID]
    d = c.get(f"/api/sessions/{PID}/{SID}").json()
    assert d["participant_id"] == PID and len(d["segments"]) == 2
    assert c.get("/api/sessions/P951/S01").status_code == 404
    assert c.get("/api/sessions/P9X1/S01").status_code == 422
    assert c.get("/api/sessions/P950/..%2F..").status_code in (404, 422)
    assert c.get("/session.html").status_code == 200
