# Tether

A VR behavioural-data testbed: a Meta Quest 3 app where participants sort objects, walk to
markers and build a tower with a helper robot (Pip) on a floating sky island, in a high- and a
low-immersion version of the same world, with controllers and with bare hands. The app records
head, controller, hand-joint and head-gaze data every frame, plus every event, and streams a
live copy to a laptop monitor where the operator runs the session and verifies the data.

## Privacy rule

**Participant data never goes into this repository.** It lives in `Tether_Data/`, outside git
(set `data_root` in `Monitor/config.toml`). Only pseudonymous IDs are used (P###, S##, OP##;
P900–P999 for test runs). A pre-commit hook rejects `*.csv`, `*.jsonl`, `meta.json` and
`manifest.json` outside the test-vector folders. Enable it once per clone:

```
git config core.hooksPath .githooks
```

## Layout

| Path | What |
|---|---|
| `Unity_Project/TetherVR/` | Quest app (Unity 6000.6.12f1, URP, OpenXR, XR Interaction Toolkit 3.7, XR Hands). Our code is in `Assets/Tether/`. |
| `Monitor/` | Laptop monitor (Python 3.13, FastAPI): dashboard, live link, pull & verify, quality reports. |
| `docs/collection_manual.md` | Setup, running a session, pulling data, troubleshooting. |
| `docs/protocol.md` | Operator script and the exact text participants see. |
| `docs/data_dictionary.md` | Every file, column, event and meta key (generated from `Monitor/tether_monitor/schema.py`). |
| `docs/test_vectors/` | Shared hash-chain test vectors (the C# and Python tests both check against them). |
| `docs/superpowers/` | Design spec and build plan. |

## Quick start

**Monitor** (laptop):

```
cd Monitor
python -m venv .venv
.venv/Scripts/python -m pip install -r requirements.txt
.venv/Scripts/python -m pytest -q
.venv/Scripts/python -m tether_monitor --config config.toml
```

The dashboard opens at <http://localhost:8765>. Copy `config.example.toml` to `config.toml` first.

**App** (Unity, batch mode; the editor can do the same from the *Tether* menu):

```
Unity.exe -batchmode -quit -projectPath Unity_Project/TetherVR -executeMethod Tether.EditorTools.TetherTestSceneBuilder.BuildSessionScene
Unity.exe -batchmode -projectPath Unity_Project/TetherVR -buildTarget Android -executeMethod Tether.EditorTools.TetherTestSceneBuilder.BuildAndroid
adb install -r Unity_Project/TetherVR/Builds/Android/TetherVR.apk
```

- Tests: `Unity.exe -batchmode -projectPath Unity_Project/TetherVR -runTests -testPlatform EditMode -assemblyNames Tether.Tests -testResults results.xml`
  (build the Session scene first; the immersion test opens it).
- Windows player for running over Quest Link: `...TetherTestSceneBuilder.BuildWindowsSession` →
  `Builds/WinSession/TetherVR.exe`. Add `-tetherFlowTest -tetherQuitAtEnd` to let the app play a
  whole session by itself (participant P900) for testing the data pipeline.
- Preview both immersion conditions as images: `-executeMethod Tether.EditorTools.ImmersionPreview.Render`.

Then follow [docs/collection_manual.md](docs/collection_manual.md).

## How the data is protected

Each file is hashed in 1-second blocks in a chain; the chain streams to the laptop as the session
runs. After the session, *Pull & verify* copies the files over USB, checks them against the
headset's manifest and the live chain, writes a quality report and makes the files read-only.
The headset copy is deleted only after verification passes and the operator confirms.
