# Tether — build status and to-do

Branch: `feat/vr-testbed` (local only, not pushed). Spec: `docs/superpowers/specs/2026-12-07-tether-vr-testbed-design.md`.
Plan: `docs/superpowers/plans/2026-12-07-tether-vr-testbed.md`. Progress ledger (git-ignored):
`.superpowers/sdd/2026-12-07-tether-vr-testbed/progress.md`.

## Done — laptop monitor (Python, 103 tests passing)
- [x] Task 1 — Scaffold, config, data-safety guards (pre-commit hook blocks data files from git)
- [x] Task 2 — Wire protocol, hash chain, mock headset (`python -m tether_monitor.mock_headset --out <dir>` = mock dataset)
- [x] Task 3 — Data store (`Tether_Data` layout, participant index, counterbalancing)
- [x] Task 4 — Verifier + quality report (checksums, hash chain, gaps, tracking loss, dropped streams)
- [x] Task 5 — Headset link + live server (pairing code, reconnect, force-end for a dead headset)
- [x] Task 6 — Browser dashboard (built, live-tested with mock headset, review fixes in)
- [x] Task 6b — Black & white redesign: light/dark (T), chart hover/freeze/10-30-60 s, map zoom/pan/follow/layers,
  event search + details, keyboard shortcuts (?), backfill after reload (`GET /api/recent`)
- [x] Task 7 — Pull & verify over adb (`adb.py`; .incoming → Raw, verify, report, read-only; delete only when verified).
  Tested with a fake adb; **not yet tried against the real Quest** (needs adb on PATH or `adb_path` in config.toml)

## To do (in order)
- [~] Task 8 — Unity XR project setup — project, packages, OpenXR (Link + Quest), XR test scene and Windows
  build done (`Unity_Project/TetherVR`, `Builds/Win/TetherVR.exe`). Left:
  - [x] XR scene tested in the headset over Quest Link: controllers, hands, grabs, smooth turn all work
    (Link needs OVRService running + Developer runtime features on for hands; Unity Hub must stay signed in)
  - [ ] **USB debugging still "unauthorized"** — the Allow prompt never appeared in the headset (Developer Mode is
    on, MTP Notification on). Needed to install the APK. Next try: Meta Quest Developer Hub on the laptop.
  - [ ] Android build of the test scene + install on the Quest (after USB debugging works)
- [x] Task 9 — Unity data core (CSV writer, hash chain, head / controller / hand-joint / head-gaze samplers). 15 EditMode tests pass (shared hash-chain vectors included). A 15 s recording from the Windows build passed every integrity check in the monitor's verifier (headers, manifest sha256/bytes/rows, stream alignment, 251 hand columns). Over Link (60 s, worn for the last ~28 s): head tracked 100% while worn, controllers then both hands tracked, 12 grabs and releases logged, controllers to hands mode switch logged, all integrity checks passed. The verifier's only error is the missing study task events, which come in Task 11 and 12
- [x] Task 10 — Unity monitor link (beacon, pairing, live stream, resend after Wi-Fi drop). 21 EditMode tests pass. Checked end to end, Windows build against the real monitor: paired from the beacon, start / pause / resume / mark bad / end all acked and logged as operator events, sessions verified against the live hash chain. Through a simulated 6 s Wi-Fi drop every chain block was resent in order and the session still verified with no live gap. Not yet run on the Quest itself (beacon reception on Android needs the multicast lock, which is coded but untested)
  - **Check before the study:** the monitor's default `allowed_subnet` is `192.168.0.0/16`, but this laptop is on `172.17.x.x` right now. Set `allowed_subnet` in `config.toml` to the study Wi-Fi's range, or the headset will be refused
- [x] Task 11 — Session flow, instructions + voice-over, questionnaire (controller and hand blocks). 32 EditMode tests pass. New `Session` scene: waiting room with pairing code, then the operator's start runs the whole session. An automated walk-through of a full session (`-tetherFlowTest`) closed cleanly, with task_start/task_end once per condition x input x task, practice once per input mode, and both questionnaires written. The verifier's only errors are the grabs and marker_reached events that Task 12's activities will produce. Questionnaire comes before the break (plan said break first) so participants rate a condition while it's fresh. Spoken instructions use Android TextToSpeech, untested until the Quest build
  - **Check before the study:** the six presence questions are the Slater-Usoh-Steed items reworded for 'the island' (`Resources/questionnaire_sus.json`). Check the wording against the version you cite
- [x] Task 12 — Activities (object manipulation, navigation, collaboration) and Pip the assistant. 40 EditMode tests pass (the sorting order is pinned against an independent Python version). A full simulated session (`-tetherFlowTest`, the app plays the participant) passed the monitor's verifier with status **verified**: 12/12 objects sorted, 8/8 markers and every tower built in all 4 condition x input blocks, Pip never placing in human-only blocks. Props are plain shapes until the island art (Task 13). Not yet tried by a person in the headset
  - Tower pieces snap when let go within 9 cm of the glowing next slot (instead of XRI socket interactors): same behaviour, simpler and steadier for hands and controllers
- [x] Task 13 — Sky island scene + low/high immersion. Built entirely from code (`Tether/Build Scene` -> `Scenes/Session.unity`), so **no asset downloads were needed**: low-poly island, 26 trees, rocks, flowers, drifting clouds and distant islands, pollen motes, procedural sunset sky, synthesized wind/bird/pickup/chime sounds and controller haptics (high); grey 8 x 8 m room, flat light, silence, no haptics (low). ~24k triangles in the scenery. 42 EditMode tests pass, including `Immersion_DoesNotMoveTaskObjects`; `immersion_applied` records the active layers. Full simulated session **verified** with both conditions. Previews: `-executeMethod Tether.EditorTools.ImmersionPreview.Render`
  - Not done from the plan: different hand/controller models per condition (same rig in both), baked lighting (realtime sun + soft shadows instead; check frame rate on the Quest in Task 14, turn shadows off if it misses 90 fps)
  - Optional later: swap in Kenney models / a Poly Haven sky if you want richer art (needs your OK to download)
- [ ] Task 14 — Build APK, full dry run on the Quest with test ID P900, docs (data dictionary, collection manual, protocol)
- [ ] Final whole-branch review, then you decide: merge to main / push to GitHub / open a PR

## Open decisions for you
- [ ] hands.csv is ~1.5 GB per 50-min session (≈30 GB for 20 participants). Keep full detail (default) or reduce precision / rate?
- [ ] Presence questionnaire: SUS is a placeholder until your guide picks one.
- [ ] Ethics approval must be in place before any real participant data (test IDs P900–P999 are for dry runs).

## Known small follow-ups (logged, not blocking)
- [x] Dashboard: event log and charts reset on page reload — fixed (backfill from live files)
- [x] Server: last headset status not cleared after a disconnect — fixed
- [x] Mock headset: live mode didn't retry the first connect — fixed (retries 30 s)
- Pull & verify state (verified / headset deleted) lives in memory: after a monitor restart, re-verify by hand
  with the verifier before deleting anything on the headset.

## How to resume in a new session
Tell Claude: "Resume the Tether build: read docs/TODO.md and the SDD ledger, continue subagent-driven from the first unchecked task."
