"""Render a VerifyResult as JSON plus a self-contained HTML page (inline CSS, no external URLs)."""
from __future__ import annotations

import json
from html import escape
from pathlib import Path

from .verify import VerifyResult

_CSS = """
body{font:15px/1.45 system-ui,sans-serif;margin:2rem auto;max-width:60rem;color:#1b1f23;padding:0 1rem}
h1{margin-bottom:.2rem}.badge{display:inline-block;padding:.15rem .7rem;border-radius:1rem;color:#fff;font-weight:600}
.verified{background:#1a7f37}.incomplete{background:#9a6700}.failed{background:#cf222e}
table{border-collapse:collapse;width:100%;margin:1rem 0}th,td{border:1px solid #d0d7de;padding:.3rem .5rem;text-align:left}
th{background:#f6f8fa}tr.error td:first-child{border-left:4px solid #cf222e}tr.warning td:first-child{border-left:4px solid #9a6700}
tr.info td:first-child{border-left:4px solid #1a7f37}td.num{text-align:right;font-variant-numeric:tabular-nums}
"""


def _fmt(v) -> str:
    if v is None:
        return ""
    if isinstance(v, float):
        return f"{v:.2f}"
    return str(v)


def write_report(result: VerifyResult, out_dir: Path, pid: str, session_id: str) -> tuple[Path, Path]:
    out_dir = Path(out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    stem = f"quality_{pid}_{session_id}"
    jp, hp = out_dir / f"{stem}.json", out_dir / f"{stem}.html"
    payload = result.to_dict()
    payload["participant_id"], payload["session_id"] = pid, session_id
    jp.write_text(json.dumps(payload, indent=1), encoding="utf-8")

    cols = ["rows", "duration_s", "mean_hz", "max_gap_ms", "gaps_over_50ms", "dup_timestamps", "tracking_lost_pct"]
    h = [f"<!doctype html><html lang=en><meta charset=utf-8><title>Tether quality {escape(pid)} {escape(session_id)}</title>",
         f"<style>{_CSS}</style><body><h1>Session quality: {escape(pid)} / {escape(session_id)}</h1>",
         f"<p>Status: <span class='badge {escape(result.status)}'>{escape(result.status)}</span></p>",
         "<h2>Checks</h2><table><tr><th>Check<th>Result<th>Message</tr>"]
    order = {"error": 0, "warning": 1, "info": 2}
    for c in sorted(result.checks, key=lambda c: (c.ok, order.get(c.severity, 3))):
        res = "ok" if c.ok else c.severity
        h.append(f"<tr class='{escape(c.severity if not c.ok else 'info')}'><td>{escape(c.name)}<td>{res}<td>{escape(c.message)}</tr>")
    h.append("</table><h2>Files</h2><table><tr><th>File" + "".join(f"<th>{c}" for c in cols) + "</tr>")
    for name, s in result.stats.get("files", {}).items():
        h.append(f"<tr><td>{escape(name)}" + "".join(f"<td class=num>{_fmt(s.get(c))}" for c in cols) + "</tr>")
    h.append("</table><h2>Task events</h2><table><tr><th>condition|input|task<th>event counts</tr>")
    for key, c in sorted(result.stats.get("tasks", {}).items()):
        h.append(f"<tr><td>{escape(key)}<td>{escape(', '.join(f'{k}={v}' for k, v in sorted(c.items())))}</tr>")
    h.append("</table></body></html>")
    hp.write_text("\n".join(h), encoding="utf-8")
    return jp, hp
