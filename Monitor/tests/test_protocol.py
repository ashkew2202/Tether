import json

import pytest

from tether_monitor import protocol
from tether_monitor.protocol import ProtocolError, decode, encode
from tether_monitor.schema import HEADERS


def _sample_for(t):
    base = {"type": t}
    for k in protocol.REQUIRED[t]:
        base[k] = "none" if k == "delegation_permission" else "x"
    return base


def test_roundtrip_all_types():
    for t in protocol.REQUIRED:
        msg = _sample_for(t)
        line = encode(msg)
        assert line.endswith(b"\n") and line.count(b"\n") == 1
        assert decode(line) == msg


def test_roundtrip_unicode_and_nested():
    msg = {"type": "error", "message": "कनेक्शन टूटा ✓", "extra": {"a": [1, 2]}}
    assert decode(encode(msg)) == msg


def test_decode_rejects_unknown_type():
    with pytest.raises(ProtocolError):
        decode(b'{"type":"nope"}\n')
    with pytest.raises(ProtocolError):
        decode(b'{"no_type":1}\n')


def test_decode_rejects_bad_json_and_non_object():
    for bad in (b"{not json}\n", b"[1,2]\n", b"\xff\xfe\n", b""):
        with pytest.raises(ProtocolError):
            decode(bad)


def test_decode_rejects_missing_keys():
    with pytest.raises(ProtocolError):
        decode(b'{"type":"hello","device_id":"a"}\n')
    with pytest.raises(ProtocolError):
        encode({"type": "chain", "file": "head.csv"})


def test_event_message_requires_events_csv_fields():
    assert set(protocol.REQUIRED["event"]) == set(HEADERS["events.csv"])


def test_event_rejects_bad_delegation_permission():
    msg = {"type": "event", **{k: "" for k in HEADERS["events.csv"]}}
    msg["delegation_permission"] = "ask_only"
    with pytest.raises(ProtocolError):
        decode(json.dumps(msg).encode())
    msg["delegation_permission"] = "place_piece"
    assert decode(json.dumps(msg).encode())["delegation_permission"] == "place_piece"
