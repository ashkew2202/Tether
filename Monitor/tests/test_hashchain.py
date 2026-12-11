import base64
import hashlib
import json
from pathlib import Path

from tether_monitor.hashchain import HashChain, chain_file

VECTORS = Path(__file__).resolve().parents[2] / "docs" / "test_vectors" / "hashchain.json"


def test_vectors_match():
    data = json.loads(VECTORS.read_text(encoding="utf-8"))
    assert data["vectors"]
    for v in data["vectors"]:
        c = HashChain(v["filename"])
        assert c.hex == v["h0"] and c.n == 0
        for b64, expected in zip(v["blocks_b64"], v["expected_hex"]):
            assert c.update(base64.b64decode(b64)) == expected
            assert c.hex == expected
        assert c.n == len(v["expected_hex"])


def test_chain_file_matches_incremental(tmp_path):
    blocks = [b"a,b\n", b"1,2\n3,4\n", b"5,6\n"]
    p = tmp_path / "head.csv"
    p.write_bytes(b"".join(blocks))
    offsets = [0, len(blocks[0]), len(blocks[0]) + len(blocks[1])]
    c = HashChain("head.csv")
    assert chain_file(p, offsets) == [c.update(b) for b in blocks]


def test_h0_definition():
    assert HashChain("x.csv").hex == hashlib.sha256(b"TETHER-v1|x.csv").hexdigest()
