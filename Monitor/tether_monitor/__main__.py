"""``python -m tether_monitor``: beacon + headset link + dashboard server."""
from __future__ import annotations

import argparse
import asyncio
import threading
import webbrowser
from pathlib import Path

import uvicorn

from .config import ConfigError, load_config
from .server import create_app


def main(argv=None) -> None:
    p = argparse.ArgumentParser(prog="tether_monitor")
    p.add_argument("--config", type=Path)
    p.add_argument("--no-browser", action="store_true")
    a = p.parse_args(argv)
    try:
        cfg = load_config(a.config)
    except ConfigError as e:
        raise SystemExit(f"Config problem: {e}") from None
    app = create_app(cfg)
    server = uvicorn.Server(uvicorn.Config(app, host="127.0.0.1", port=cfg.http_port, log_level="info"))
    url = f"http://127.0.0.1:{cfg.http_port}/"
    if not a.no_browser:
        def opener():
            while not server.started and not server.should_exit:
                threading.Event().wait(0.1)
            if server.started:
                webbrowser.open(url)
        threading.Thread(target=opener, daemon=True).start()
    print(f"Tether Monitor at {url}")
    asyncio.run(server.serve())


if __name__ == "__main__":
    main()
