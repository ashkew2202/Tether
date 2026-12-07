"""Per-file hash chain: h0 = SHA256("TETHER-v1|" + filename); h_n = SHA256(h_{n-1} || block_n)."""
from __future__ import annotations

import hashlib
from pathlib import Path


class HashChain:
    def __init__(self, filename: str):
        self.filename = filename
        self._h = hashlib.sha256(("TETHER-v1|" + filename).encode("utf-8")).digest()
        self.n = 0

    @property
    def hex(self) -> str:
        return self._h.hex()

    def update(self, block: bytes) -> str:
        self._h = hashlib.sha256(self._h + bytes(block)).digest()
        self.n += 1
        return self._h.hex()


def chain_file(path: Path, block_offsets: list[int]) -> list[str]:
    """Chain hashes of ``path`` split into blocks.

    ``block_offsets`` are the byte offsets at which each block *starts* (first is 0);
    the last block runs to the end of the file. Returns one hex hash per block.
    """
    data = Path(path).read_bytes()
    chain = HashChain(Path(path).name)
    bounds = list(block_offsets) + [len(data)]
    return [chain.update(data[a:b]) for a, b in zip(bounds, bounds[1:])]
