# Tether Monitor

Laptop-side monitor for the Tether VR testbed.

## Setup

```
cd Monitor
python -m venv .venv
.venv/Scripts/python -m pip install -r requirements.txt
.venv/Scripts/python -m pytest -q
```

Copy `config.example.toml` to `config.toml` (git-ignored) to override settings.
`data_root` must be outside this git repository.

## Data-safety hook (do this once per clone)

```
git config core.hooksPath .githooks
```

The pre-commit hook rejects `*.csv`, `*.jsonl`, `meta.json` and `manifest.json`
outside `docs/test_vectors/` and `Monitor/tests/fixtures/`, so participant data
cannot be committed by accident.
