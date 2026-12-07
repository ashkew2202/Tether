import shutil
import subprocess
from pathlib import Path

import pytest

from tether_monitor.config import ConfigError, load_config, validate_ids

REPO_ROOT = Path(__file__).resolve().parents[2]
HOOK = REPO_ROOT / ".githooks" / "pre-commit"


def test_data_root_inside_repo_rejected(tmp_path):
    cfg = tmp_path / "config.toml"
    inside = (REPO_ROOT / "Tether_Data").as_posix()
    cfg.write_text(f'data_root = "{inside}"\n', encoding="utf-8")
    with pytest.raises(ConfigError):
        load_config(cfg)


def test_defaults_when_no_file(tmp_path):
    c = load_config(tmp_path / "missing.toml")
    assert c.data_root == Path("C:/Users/Ansh/Documents/Metaverse SOP/Tether_Data")
    assert c.tcp_port == 47000
    assert c.beacon_port == 47001
    assert c.http_port == 8765
    assert c.allowed_subnet == "192.168.0.0/16"
    assert c.headset_sessions_dir == "/sdcard/Android/data/com.tether.vr/files/sessions"


def test_file_overrides(tmp_path):
    cfg = tmp_path / "config.toml"
    out = (tmp_path / "data").as_posix()
    cfg.write_text(f'data_root = "{out}"\nhttp_port = 9000\n', encoding="utf-8")
    c = load_config(cfg)
    assert c.data_root == Path(out)
    assert c.http_port == 9000


@pytest.mark.parametrize("bad", ["Ravi", "P1", "P0001"])
def test_validate_ids_rejects_names(bad):
    with pytest.raises(ValueError):
        validate_ids(bad, 1, "OP01", "quest-1")


def test_validate_ids_ok_and_other_fields():
    validate_ids("P001", 1, "OP01", "quest_3-A")
    for args in [("P001", 100, "OP01", "q"), ("P001", 0, "OP01", "q"),
                 ("P001", 1, "Ansh", "q"), ("P001", 1, "OP01", "x" * 17),
                 ("P001", 1, "OP01", "bad id!")]:
        with pytest.raises(ValueError):
            validate_ids(*args)


def _git(cwd, *args):
    return subprocess.run(["git", *args], cwd=cwd, capture_output=True, text=True)


def test_pre_commit_hook_blocks_csv(tmp_path):
    _git(tmp_path, "init", "-q")
    _git(tmp_path, "config", "user.email", "t@t")
    _git(tmp_path, "config", "user.name", "t")
    (tmp_path / ".githooks").mkdir()
    shutil.copy(HOOK, tmp_path / ".githooks" / "pre-commit")
    _git(tmp_path, "config", "core.hooksPath", ".githooks")

    (tmp_path / "x.csv").write_text("a\n")
    _git(tmp_path, "add", "x.csv")
    assert _git(tmp_path, "commit", "-m", "bad").returncode != 0
    _git(tmp_path, "reset", "-q")

    (tmp_path / "docs" / "test_vectors").mkdir(parents=True)
    (tmp_path / "docs" / "test_vectors" / "a.csv").write_text("a\n")
    _git(tmp_path, "add", "docs/test_vectors/a.csv")
    assert _git(tmp_path, "commit", "-m", "ok").returncode == 0
