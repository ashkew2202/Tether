"""Copy a session off the headset with adb, and remove it only on request.

Every failure is an ``AdbError`` subclass with a message an operator can act on
(Review Focus 5): adb missing, headset unauthorised, no headset, two devices.
"""
from __future__ import annotations

import re
import shutil
import subprocess
from pathlib import Path

_UID = re.compile(r"[A-Za-z0-9_-]{1,64}")
TIMEOUT_S = 30 * 60  # hands.csv can be ~1.5 GB; USB 2 copies that in a few minutes


class AdbError(Exception):
    pass


class AdbMissing(AdbError):
    pass


class NoDevice(AdbError):
    pass


class DeviceUnauthorized(AdbError):
    pass


class MultipleDevices(AdbError):
    pass


class SessionNotOnHeadset(AdbError):
    pass


def check_uid(session_uid: str) -> str:
    if not isinstance(session_uid, str) or not _UID.fullmatch(session_uid):
        raise ValueError("The headset reported an unusable session id.")
    return session_uid


class Adb:
    def __init__(self, path: Path | str, sessions_dir: str):
        self.path = str(path)
        self.sessions_dir = sessions_dir.rstrip("/")

    def _run(self, *args: str, timeout: float = 30) -> subprocess.CompletedProcess:
        exe = shutil.which(self.path) or self.path
        try:
            return subprocess.run([exe, *args], capture_output=True, text=True, timeout=timeout,
                                  encoding="utf-8", errors="replace")
        except (FileNotFoundError, PermissionError, OSError) as e:
            raise AdbMissing(
                f"adb was not found ({self.path}). Install Android platform-tools and set adb_path "
                "in Monitor/config.toml.") from e
        except subprocess.TimeoutExpired as e:
            raise AdbError(f"adb did not finish within {int(timeout)} s. Check the USB cable.") from e

    def devices(self) -> list[tuple[str, str]]:
        out = self._run("devices").stdout
        rows = []
        for line in out.splitlines():
            line = line.strip()
            if not line or line.startswith(("List of devices", "*")):
                continue
            parts = line.split()
            if len(parts) >= 2:
                rows.append((parts[0], parts[1]))
        return rows

    def device(self) -> str:
        devs = self.devices()
        if not devs:
            raise NoDevice("No headset found over USB. Plug the Quest in with a data cable and wake it.")
        if len(devs) > 1:
            raise MultipleDevices(
                f"{len(devs)} Android devices are attached ({', '.join(s for s, _ in devs)}). "
                "Unplug everything except the headset.")
        serial, st = devs[0]
        if st == "unauthorized":
            raise DeviceUnauthorized(
                "The headset has not allowed USB debugging. Put it on, accept \"Allow USB debugging\" "
                "(tick \"always allow\"), then try again.")
        if st != "device":
            raise AdbError(f"The headset is in state '{st}'. Reconnect the cable and try again.")
        return serial

    def _remote(self, session_uid: str) -> str:
        return f"{self.sessions_dir}/{check_uid(session_uid)}"

    def pull_session(self, session_uid: str, dest: Path) -> Path:
        """Pull the session folder into ``dest`` (created, must be empty). Returns ``dest``."""
        serial = self.device()
        remote = self._remote(session_uid)
        probe = self._run("-s", serial, "shell", "ls", remote)
        if probe.returncode != 0:
            raise SessionNotOnHeadset(
                f"Session {session_uid} is not on the headset ({remote}). Nothing was copied.")
        dest = Path(dest)
        dest.mkdir(parents=True, exist_ok=False)
        r = self._run("-s", serial, "pull", remote, str(dest), timeout=TIMEOUT_S)
        if r.returncode != 0:
            raise AdbError(f"Copying from the headset failed: {(r.stderr or r.stdout).strip()[:300]}")
        pulled = dest / session_uid
        if not pulled.is_dir():
            raise AdbError("adb finished but the session folder did not arrive.")
        return pulled

    def remove_session(self, session_uid: str) -> None:
        serial = self.device()
        r = self._run("-s", serial, "shell", "rm", "-r", self._remote(session_uid))
        if r.returncode != 0:
            raise AdbError(f"Deleting on the headset failed: {(r.stderr or r.stdout).strip()[:300]}")
