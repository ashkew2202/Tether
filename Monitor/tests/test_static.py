"""The dashboard is served, every asset it references resolves, and nothing points off-machine."""
import dataclasses
import re

from fastapi.testclient import TestClient

from tether_monitor.config import Config
from tether_monitor.server import STATIC_DIR, create_app

# Anything that would reach another machine: absolute URLs, protocol-relative URLs, @import of remote CSS.
EXTERNAL = re.compile(r"""(?:https?:|wss?:)?//[a-z0-9.-]+\.[a-z]{2,}|url\(\s*['"]?(?:https?:)?//""", re.I)
EXPECTED = {"app.js", "charts.js", "map.js", "style.css"}


def _client(tmp_path) -> TestClient:
    cfg = dataclasses.replace(Config(), data_root=tmp_path / "data", tcp_port=0, beacon_port=0, http_port=0)
    return TestClient(create_app(cfg))  # no lifespan: static files and routing only


def _refs(text: str) -> set[str]:
    refs = set(re.findall(r"""(?<![\w-])(?:src|href)\s*=\s*["']([^"'#]+)["']""", text))
    refs |= set(re.findall(r"""(?:import|from)\s*["'](\.?/[^"']+)["']""", text))
    return {r.split("?")[0].lstrip("./").lstrip("/") for r in refs if not r.startswith("?")}   # drop ?v= cache tags


def test_index_served_and_assets_resolve(tmp_path):
    client = _client(tmp_path)
    r = client.get("/")
    assert r.status_code == 200
    assert "text/html" in r.headers["content-type"]
    html = r.text
    assert "Tether Monitor" in html and "Dashboard coming" not in html

    seen, todo = set(), _refs(html)
    while todo:
        path = todo.pop()
        if path in seen:
            continue
        seen.add(path)
        a = client.get("/" + path)
        assert a.status_code == 200, f"/{path} -> {a.status_code}"
        if path.endswith(".js"):
            todo |= _refs(a.text) - seen
    assert EXPECTED <= seen, f"index.html does not load {EXPECTED - seen}"
    assert "session.html" in seen, "the dashboard never links to the session page"

    page = client.get("/session.html")
    assert page.status_code == 200 and "text/html" in page.headers["content-type"]
    for path in _refs(page.text):
        assert client.get("/" + path).status_code == 200, f"session.html: /{path} is missing"
    assert {"session.js", "session.css", "style.css"} <= _refs(page.text)

    for f in STATIC_DIR.iterdir():
        if f.suffix in (".html", ".js", ".css"):
            text = f.read_text(encoding="utf-8")
            hit = EXTERNAL.search(text)
            assert hit is None, f"{f.name} references an external URL: {hit.group(0)}"


def test_dashboard_wires_every_operator_endpoint():
    js = (STATIC_DIR / "app.js").read_text(encoding="utf-8")
    for path in ("/api/state", "/api/participants", "/api/session/start", "/api/session/pull_verify",
                 "/api/session/delete_headset_copy", "/api/sessions", "/ws"):
        assert path in js, f"app.js never calls {path}"
    for action in ("pause", "resume", "skip_task", "mark_bad", "end"):
        assert f'"{action}"' in js, f"app.js has no button for {action}"
    assert "force" in js


def test_review_guards():
    js = (STATIC_DIR / "app.js").read_text(encoding="utf-8")
    html = (STATIC_DIR / "index.html").read_text(encoding="utf-8")
    css = (STATIC_DIR / "style.css").read_text(encoding="utf-8")
    # paused state can be missed (reload, WS blip): never hard-disable Pause/Resume
    assert not re.search(r'btn-(pause|resume)"\)\.disabled\s*=', js)
    # a new pull & verify hides any earlier report and Delete button first
    pull = js[js.index('$("btn-pull").addEventListener'):]
    pull = pull[:pull.index("pull_verify")]
    assert '$("report").hidden = true' in pull and '$("btn-delete").hidden = true' in pull
    # Enter in the dialog (e.g. the mark-bad reason) submits OK: Cancel is not a submit button
    assert re.search(r'<button type="button"[^>]*id="dlg-cancel"', html)
    # dialog bodies use blank-line paragraphs, which need pre-line to render
    assert re.search(r"#dlg-body[^{]*\{[^}]*white-space:\s*pre-line", css)
