"""Headset link: UDP pairing beacon and a single-headset TCP server (newline JSON)."""
from __future__ import annotations

import asyncio
import ipaddress
import json
import logging
import secrets
import socket
from pathlib import Path
from typing import Callable

from . import protocol
from .config import Config
from .store import DataStore

log = logging.getLogger("tether.devicelink")

LIVE_FILES = {"sample": "live_samples.jsonl", "event": "live_events.jsonl", "chain": "hashchain.jsonl"}
HELLO_TIMEOUT = 5.0
ACK_TIMEOUT = 5.0


class DeviceNotConnected(Exception):
    pass


def local_ip() -> str:
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    try:
        s.connect(("10.255.255.255", 1))  # no packet is sent
        return s.getsockname()[0]
    except OSError:
        return "127.0.0.1"
    finally:
        s.close()


class _Conn:
    def __init__(self, writer, hello):
        self.writer, self.hello = writer, hello


class DeviceLink:
    def __init__(self, config: Config, store: DataStore, *, beacon_addr: tuple[str, int] | None = None):
        self.config, self.store = config, store
        self.pair = f"{secrets.randbelow(10000):04d}"
        self.tcp_port = config.tcp_port
        self.status: dict | None = None
        self.session: dict | None = None  # {meta, live_dir, ended}
        self.listeners: set[Callable[[dict], None]] = set()
        self._net = ipaddress.ip_network(config.allowed_subnet, strict=False)
        self._beacon_addr = beacon_addr or (("255.255.255.255", config.beacon_port) if config.beacon_port else None)
        self._conn: _Conn | None = None
        self._server = None
        self._beacon_task = None
        self._acks: dict[str, asyncio.Future] = {}
        self._send_lock = asyncio.Lock()
        self._files: dict[str, object] = {}

    # ------------------------------------------------------------ state
    @property
    def connected(self) -> bool:
        return self._conn is not None

    @property
    def device(self) -> dict | None:
        if not self._conn:
            return None
        h = self._conn.hello
        return {k: h.get(k) for k in ("device_id", "device_model", "app_version")}

    def _emit(self, msg: dict) -> None:
        for fn in list(self.listeners):
            try:
                fn(msg)
            except Exception:
                log.exception("listener failed")

    def _allowed(self, ip: str) -> bool:
        try:
            addr = ipaddress.ip_address(ip)
        except ValueError:
            return False
        return addr.is_loopback or addr in self._net

    # ------------------------------------------------------------ lifecycle
    async def start(self) -> None:
        self._server = await asyncio.start_server(self._handle, "0.0.0.0", self.config.tcp_port, limit=2**23)
        self.tcp_port = self._server.sockets[0].getsockname()[1]
        if self._beacon_addr:
            self._beacon_task = asyncio.create_task(self._beacon_loop())

    async def stop(self) -> None:
        if self._beacon_task:
            self._beacon_task.cancel()
            self._beacon_task = None
        if self._conn:
            self._conn.writer.close()
        if self._server:
            self._server.close()
            self._server = None
        self._close_files()

    def beacon_payload(self) -> bytes:
        return protocol.encode({"type": "beacon", "host": local_ip(), "port": self.tcp_port, "pair": self.pair})

    async def _beacon_loop(self) -> None:
        sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        sock.setsockopt(socket.SOL_SOCKET, socket.SO_BROADCAST, 1)
        sock.setblocking(False)
        loop = asyncio.get_running_loop()
        try:
            while True:
                try:
                    await loop.sock_sendto(sock, self.beacon_payload(), self._beacon_addr)
                except OSError:
                    pass  # no network yet; keep trying
                await asyncio.sleep(1.0)
        finally:
            sock.close()

    # ------------------------------------------------------------ session routing
    def begin_session(self, meta: dict, live_dir: Path) -> None:
        self._close_files()
        live_dir.mkdir(parents=True, exist_ok=True)
        try:   # the session page reads the plan from here until the headset copy is pulled
            (live_dir / "session_meta.json").write_text(json.dumps(meta, ensure_ascii=False, indent=1), encoding="utf-8")
        except OSError:
            log.exception("could not write session_meta.json")
        self.session = {"meta": meta, "live_dir": live_dir, "ended": False, "state": "pending", "uid": None, "forced": False}

    def clear_session(self) -> None:
        self._close_files()
        self.session = None

    def _close_files(self) -> None:
        for f in self._files.values():
            try:
                f.close()
            except OSError:
                pass
        self._files.clear()

    def _store_live(self, msg: dict) -> None:
        name = LIVE_FILES.get(msg["type"])
        if not name or not self.session:
            return
        s = self.session
        if s["ended"] and msg["type"] != "chain" and not (s["forced"] and not s.get("mismatch")):
            return  # the headset may still flush chain entries after closing
        try:
            f = self._files.get(name)
            if f is None:
                f = self._files[name] = open(self.session["live_dir"] / name, "a", encoding="utf-8", newline="\n")
            f.write(json.dumps(msg, ensure_ascii=False, separators=(",", ":")) + "\n")
            f.flush()
        except OSError:
            log.exception("could not write live file %s", name)

    # ------------------------------------------------------------ commands
    async def send(self, cmd: dict, timeout: float = ACK_TIMEOUT) -> dict:
        async with self._send_lock:
            conn = self._conn
            if conn is None:
                raise DeviceNotConnected("No headset is connected.")
            name = cmd["type"]
            fut = asyncio.get_running_loop().create_future()
            self._acks[name] = fut
            try:
                conn.writer.write(protocol.encode(cmd))
                await conn.writer.drain()
                return await asyncio.wait_for(fut, timeout)
            except (ConnectionError, OSError):
                raise DeviceNotConnected("The headset connection dropped.") from None
            finally:
                self._acks.pop(name, None)

    # ------------------------------------------------------------ connection handling
    @staticmethod
    async def _reject(writer, message: str) -> None:
        try:
            writer.write(protocol.encode({"type": "error", "message": message}))
            await writer.drain()
        except (ConnectionError, OSError):
            pass
        writer.close()

    async def _handle(self, reader, writer) -> None:
        peer = (writer.get_extra_info("peername") or ("?",))[0]
        if not self._allowed(peer):
            log.warning("rejected peer outside allowed subnet: %s", peer)
            writer.close()
            return
        conn = None
        try:
            try:
                line = await asyncio.wait_for(reader.readline(), HELLO_TIMEOUT)
                hello = protocol.decode(line)
                if hello["type"] != "hello":
                    raise protocol.ProtocolError("expected hello first")
            except (asyncio.TimeoutError, protocol.ProtocolError, ValueError):
                await self._reject(writer, "Expected a hello message.")
                return
            if hello["pair"] != self.pair:
                await self._reject(writer, "Wrong pairing code.")
                return
            old = self._conn
            if old is not None:
                if old.hello["device_id"] != hello["device_id"]:
                    await self._reject(writer, "Another headset is already connected.")
                    return
                old.writer.close()  # same headset reconnecting; drop the stale socket
            conn = self._conn = _Conn(writer, hello)
            self._emit({"type": "connection", "connected": True, "device": self.device})
            while True:
                line = await reader.readline()
                if not line:
                    break
                try:
                    msg = protocol.decode(line)
                except protocol.ProtocolError:
                    continue
                self._dispatch(msg)
        except (ConnectionError, OSError, ValueError, asyncio.IncompleteReadError):
            pass
        finally:
            writer.close()
            if conn is not None and self._conn is conn:
                self._conn = None
                self.status = None  # last phase/fps is no longer current once the headset is gone
                for fut in self._acks.values():
                    if not fut.done():
                        fut.set_exception(DeviceNotConnected("The headset connection dropped."))
                self._emit({"type": "connection", "connected": False, "device": None})

    def confirm_session(self) -> None:
        s = self.session
        if s and s["state"] != "recording":
            s["state"] = "recording"
            m = s["meta"]
            try:
                self.store.set_status(m["participant_id"], m["session_id"], "recording")
            except OSError:
                log.exception("could not update index")

    def _dispatch(self, msg: dict) -> None:
        t = msg["type"]
        s = self.session
        if t == "ack":
            fut = self._acks.get(msg["cmd"])
            if fut and not fut.done():
                fut.set_result(msg)
            elif msg["cmd"] == "start_session" and msg["ok"] and s and s["state"] == "unconfirmed":
                self.confirm_session()  # late ack for a start we had given up waiting on
            return
        if t == "status":
            self.status = msg
            uid = msg.get("session_uid")
            if s and uid:
                if s["uid"] is None:
                    s["uid"] = uid
                elif s["uid"] != uid:
                    s["mismatch"] = True  # a different session on the headset; stop storing for this one
            if s and s["state"] == "unconfirmed" and msg.get("session_uid") and not s["ended"]:
                self.confirm_session()
        elif t == "session_closed" and s and (not s["ended"] or (s["forced"] and not s.get("closed"))):
            s["closed"] = True
            s["ended"] = True
            m = s["meta"]
            try:
                (s["live_dir"] / "session_closed.json").write_text(
                    json.dumps(msg, ensure_ascii=False, indent=1), encoding="utf-8")
                self.store.set_status(m["participant_id"], m["session_id"], "closed")
            except OSError:
                log.exception("could not persist session_closed")
        else:
            self._store_live(msg)
        self._emit(msg)
