# Tether VR Testbed Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A standalone Quest 3 Unity app (sky island, three activities, two immersion conditions) that records head / controller / head-gaze / speed / event data per pseudonymous participant, plus a laptop browser monitor that starts sessions, shows live data, and pulls, verifies and files the recordings outside git.

**Architecture:** Two programs sharing one wire protocol and one file format. The Unity app writes per-session CSV streams on the headset (hash-chained per flushed block) and streams a downsampled copy plus chain hashes over TCP. The Python monitor (FastAPI + WebSocket + static dashboard) controls sessions, stores the live copy, pulls the full files over adb and verifies them against the manifest and the independently received hash chain. Python is built first with a mock headset so it is testable before Unity exists.

**Tech Stack:** Unity 6000.6.12f1 (already installed) + URP + OpenXR + XR Interaction Toolkit 3 + XR Hands + Meta Quest OpenXR feature, Unity Test Framework, TextMeshPro, Android TTS via `AndroidJavaObject`. Python 3.13, FastAPI, uvicorn, pytest, httpx; dashboard in plain HTML/JS with `<canvas>` charts (no CDN, works offline).

**Spec:** `docs/superpowers/specs/2026-12-07-tether-vr-testbed-design.md`

## Global Constraints

- Participant data never enters git: `Tether_Data` lives at `C:\Users\Ansh\Documents\Metaverse SOP\Tether_Data\` (from git-ignored `Monitor/config.toml`); a pre-commit hook rejects `*.csv`, `*.jsonl`, `meta.json`, `manifest.json` outside `docs/test_vectors/` and `Monitor/tests/fixtures/`.
- Pseudonymous IDs only: participant `P` + 3 digits (`P001`), session `S` + 2 digits, operator `OP` + 2 digits, device id free text ≤ 16 chars `[A-Za-z0-9_-]`. Monitor rejects anything else (no names).
- Gaze fields are named `head_gaze_*`; `eye_gaze_*` columns exist, empty, with `eye_gaze_available=0` on Quest 3.
- Units: metres, seconds, m/s, deg/s; Unity left-handed Y-up world; quaternions x,y,z,w; floats written with invariant culture, 5 decimals.
- Time: `t_unity` = `Time.realtimeSinceStartupAsDouble` (s, monotonic); `t_utc_ms` = Unix ms derived from the session-start UTC anchor + monotonic delta; `clock_sync` event every 10 s.
- Every rendered frame is logged (display locked to 90 Hz, actual dt recorded). Rows are written even when tracking is lost (`tracked=0`), never skipped.
- Enumerations (exact strings): `phase` ∈ waiting|instructions|practice|task|break|questionnaire|end; `condition_id` ∈ high|low|none; `task_id` ∈ none|practice|manipulation|navigation|collab_human_only|collab_human_plus_agent|collab_agent_continuation; `action_source` ∈ human|agent|operator|system; `session_kind` ∈ enrolment|follow_up; `input_mode` ∈ controllers|hands; `input_order` ∈ CH|HC.
- Same geometry, positions, tasks, instructions and timing in both immersion conditions; only `ImmersionManager` layers differ.
- Nothing on the headset is deleted unless verification passed and the operator confirmed.
- No package version pins in Unity (per create-xr skill); Python deps pinned in `Monitor/requirements.txt`.
- Downloads (Unity install, asset packs) only after the user confirms the list.

## Shared contracts (used by both halves)

**CSV headers (exact, in this order):**
- `head.csv`: `t_unity,t_utc_ms,frame,phase,condition_id,task_id,input_mode,pos_x,pos_y,pos_z,rot_x,rot_y,rot_z,rot_w,yaw,pitch,roll,vel_x,vel_y,vel_z,speed,angvel_x,angvel_y,angvel_z,ang_speed,tracked`
- `controllers.csv` (one row per hand per frame): `t_unity,t_utc_ms,frame,phase,condition_id,task_id,input_mode,hand,pos_x,pos_y,pos_z,rot_x,rot_y,rot_z,rot_w,vel_x,vel_y,vel_z,speed,angvel_x,angvel_y,angvel_z,ang_speed,vel_source,trigger,grip,primary_btn,secondary_btn,stick_x,stick_y,tracked` (`hand` ∈ left|right, `vel_source` ∈ device|finite_diff)
- `gaze.csv`: `t_unity,t_utc_ms,frame,phase,condition_id,task_id,input_mode,head_gaze_origin_x,head_gaze_origin_y,head_gaze_origin_z,head_gaze_dir_x,head_gaze_dir_y,head_gaze_dir_z,hit_object_id,hit_category,hit_x,hit_y,hit_z,hit_distance,dwell_ms,eye_gaze_available,eye_gaze_dir_x,eye_gaze_dir_y,eye_gaze_dir_z`
- `hands.csv` (wide; one row per hand per frame, written every frame in both input modes): `t_unity,t_utc_ms,frame,phase,condition_id,task_id,input_mode,hand,is_tracked,aim_valid,pinch_strength,palm_vel_x,palm_vel_y,palm_vel_z,palm_speed,palm_ang_speed,vel_source` followed by, for each joint J in this order (26 OpenXR joints): `J_px,J_py,J_pz,J_rx,J_ry,J_rz,J_rw,J_radius,J_valid`. Joint order: `wrist,palm,thumb_metacarpal,thumb_proximal,thumb_distal,thumb_tip,index_metacarpal,index_proximal,index_intermediate,index_distal,index_tip,middle_metacarpal,middle_proximal,middle_intermediate,middle_distal,middle_tip,ring_metacarpal,ring_proximal,ring_intermediate,ring_distal,ring_tip,little_metacarpal,little_proximal,little_intermediate,little_distal,little_tip`. Total 17 + 26×9 = 251 columns. Untracked hands/joints write empty cells and `is_tracked=0` / `J_valid=0`.
- `events.csv`: `t_unity,t_utc_ms,frame,phase,condition_id,task_id,input_mode,event,object_id,action_source,delegation_permission,details_json`
- `questionnaire.csv`: `t_unity,t_utc_ms,condition_id,item_id,response,response_time_ms`

**Hash chain (per file):** `h0 = SHA256(UTF8("TETHER-v1|" + filename))`; for each flushed block `b_n` (the exact bytes appended, header row included in block 1) `h_n = SHA256(h_{n-1} raw 32 bytes ‖ b_n)`; transmitted as lowercase hex. Shared test vectors: `docs/test_vectors/hashchain.json` (both Python and Unity tests load it).

**`manifest.json`:** `{"format":"tether-v1","session_uid":…,"closed":true|false,"files":{"<name>":{"rows":int,"bytes":int,"sha256":hex,"chain_blocks":int,"chain_final":hex,"first_t_unity":float,"last_t_unity":float}}}`. Written on clean end; absent if the app died.

**`meta.json` keys:** `participant_id, session_id, session_number, session_kind, operator_id, device_id, device_model, device_serial_hash, condition_order ("HL"|"LH"), input_order ("CH"|"HC"), collab_order (list of 3 task_ids), agent_continuation_enabled, short_instructions, app_version, unity_version, openxr_runtime, xri_version, refresh_rate_hz, time_base, utc_anchor_ms, task_config {…}, started_utc, ended_utc, eye_tracking_available, hand_tracking_available`.

**Wire protocol (TCP, port 47000, newline-delimited JSON, UTF-8; UDP beacon port 47001):**
- Beacon (monitor → broadcast, every 1 s): `{"type":"beacon","host":ip,"port":47000,"pair":"4-digit"}`
- App → monitor: `hello{device_id,device_model,app_version,pair}`, `status{phase,condition_id,task_id,input_mode,hands_tracked:{left,right},progress,fps,tracking_lost_pct,session_uid}`, `sample{t,head:{p,r,speed,ang_speed},left:{p,r,speed},right:{p,r,speed},gaze:{o,d,hit,dist},hands:{left:{tracked,palm:[x,y,z],pinch},right:{…}}}` (~20 Hz), `event{…same fields as events.csv…}`, `chain{file,n,bytes,hash}`, `session_closed{session_uid,manifest}`, `error{message}`
- Monitor → app: `start_session{meta subset}`, `pause`, `resume`, `skip_task`, `mark_trial_bad{reason}`, `end_session`
- App answers each command with `ack{cmd,ok,message}`.

## Review Focus

1. Wi-Fi drops mid-session → headset keeps recording; dashboard shows "disconnected" and reconnects; verification reports a *live gap* (chain entries missing on laptop) as a warning, not a failure, and still verifies against the headset files.
2. App killed / headset battery dies / headset taken off (app pauses) → partial session without `manifest.json`; verifier rebuilds counts from the files, marks the session `incomplete`, never crashes; `app_paused`/`app_resumed` events logged.
3. Controller or hand out of view, or leaving guardian → rows continue with `tracked=0` / `is_tracked=0` (empty joint cells), `tracking_lost_pct` rises on the dashboard; a hand block where hands are untracked > 20% is a verifier warning.
4. Reused participant+session number → monitor refuses to start and never overwrites an existing `Raw/` folder.
5. adb missing, headset unauthorised, or two devices attached → dashboard shows a clear message; headset copy is never deleted.

---

## Part A — Monitor (Python), buildable now

### Task 1: Monitor scaffold, config, data-safety guards

**Files:**
- Create: `Monitor/pyproject.toml`, `Monitor/requirements.txt` (fastapi, uvicorn[standard], httpx, pytest, pytest-asyncio — pinned), `Monitor/tether_monitor/__init__.py`, `Monitor/tether_monitor/config.py`, `Monitor/config.example.toml`, `Monitor/tests/test_config.py`, `.githooks/pre-commit`, `.gitignore` (add `Tether_Data/`, `Monitor/config.toml`, `.venv/`, `__pycache__/`, Unity `Library/ Temp/ Obj/ Build/ Builds/ Logs/ UserSettings/ *.apk`)
- Create: `docs/test_vectors/hashchain.json`

**Interfaces:**
- Produces: `load_config(path: Path | None = None) -> Config` with fields `data_root: Path`, `adb_path: Path`, `tcp_port: int = 47000`, `beacon_port: int = 47001`, `http_port: int = 8765`, `allowed_subnet: str = "192.168.0.0/16"`, `headset_sessions_dir: str = "/sdcard/Android/data/com.tether.vr/files/sessions"`. `data_root` must not be inside the git repo (raise `ConfigError`).
- Produces: `validate_ids(participant_id, session_number, operator_id, device_id) -> None` raising `ValueError` with a plain message.

- [ ] Step 1: Tests: `test_data_root_inside_repo_rejected`, `test_defaults_when_no_file` (data_root default = `C:/Users/Ansh/Documents/Metaverse SOP/Tether_Data`), `test_validate_ids_rejects_names` (`"Ravi"`, `"P1"`, `"P0001"` rejected; `"P001"` ok), `test_pre_commit_hook_blocks_csv` (subprocess in a temp git repo with the hook: committing `x.csv` fails, `docs/test_vectors/a.csv` passes).
- [ ] Step 2: Run `cd Monitor && python -m pytest -q` → fails (module missing).
- [ ] Step 3: Implement config (tomllib), validators, hook (bash, `git diff --cached --name-only`), `git config core.hooksPath .githooks` documented in README. Generate `hashchain.json` with a small Python snippet: 3 vectors (filename, blocks as base64, expected hex per step), including an empty block and a multi-byte UTF-8 block.
- [ ] Step 4: Tests pass.
- [ ] Step 5: Commit `Monitor: scaffold, config, data-safety guards`.

### Task 2: Protocol, hash chain, mock headset

**Files:** Create `Monitor/tether_monitor/protocol.py`, `Monitor/tether_monitor/hashchain.py`, `Monitor/tether_monitor/mock_headset.py`, tests `Monitor/tests/test_protocol.py`, `Monitor/tests/test_hashchain.py`, `Monitor/tests/test_mock_headset.py`

**Interfaces:**
- Produces: `encode(msg: dict) -> bytes` (one line), `decode(line: bytes) -> dict` (raises `ProtocolError` on bad JSON, unknown `type`, or missing required keys per type table above).
- Produces: `class HashChain(filename: str)` with `update(block: bytes) -> str` (hex), `.n: int`, `.hex: str`; `chain_file(path: Path, block_offsets: list[int]) -> list[str]`.
- Produces: `MockHeadset(host, port, session_dir: Path, seconds: float, drop_wifi_at: float | None = None, die_at: float | None = None)`, `async run()` — writes real-format CSVs (including `hands.csv` with plausible joint poses in hand blocks and `is_tracked=0` rows in controller blocks) + meta + manifest at 90 Hz (synthetic walk + head turns), sends hello/status/sample/event/chain like the app. Also CLI: `python -m tether_monitor.mock_headset --out <dir>` (gives Student 2 mock data).

- [ ] Step 1: Tests: `test_vectors_match` (loads `docs/test_vectors/hashchain.json`), `test_decode_rejects_unknown_type`, `test_roundtrip_all_types`, `test_mock_writes_exact_headers` (headers equal the Shared contracts strings), `test_mock_manifest_matches_files`, `test_mock_die_at_leaves_no_manifest`.
- [ ] Step 2: Run → fail.
- [ ] Step 3: Implement. Header strings live in one module `tether_monitor/schema.py` (`HEADERS: dict[str, list[str]]`, enums) and are imported everywhere.
- [ ] Step 4: Pass. Step 5: Commit `Monitor: protocol, hash chain, mock headset`.

### Task 3: Data store and counterbalancing

**Files:** Create `Monitor/tether_monitor/store.py`, `Monitor/tests/test_store.py`

**Interfaces:**
- Produces: `class DataStore(root: Path)`: `ensure_layout()` creates `Raw/ Live/ QualityReports/` + `Participants_Index.csv` (`participant_id,first_seen_utc,sessions,last_session,last_status`) + `Collection_Log.csv` (`utc,participant_id,session_id,operator_id,device_id,action,notes`); `next_session_number(pid) -> int`; `raw_dir(pid, session_id, date, device_id, condition_order) -> Path` (`Raw/P001/S01_2026-12-08_Q3A_HL/`); `reserve_session(meta) -> Path` (raises `SessionExistsError` if folder exists — Review Focus 4); `live_dir(pid, session_id) -> Path`; `log(action, **fields)`; `set_status(pid, session_id, status)`; `mark_read_only(dir)`.
- Produces: `counterbalance(participant_seq: int) -> tuple[str, str, list[str]]` → (condition order, input order, collab order): condition order `"HL"` for odd seq, `"LH"` for even; input order `"CH"` if `((seq-1)//2) % 2 == 0` else `"HC"`; collab order = the 6 permutations of the three collab task_ids cycled by `(seq-1) % 6` in lexicographic order.

- [ ] Step 1: Tests: `test_layout_created`, `test_reserve_twice_raises`, `test_counterbalance_first_six` (exact expected tuples for seq 1–6: condition HL,LH,HL,LH,HL,LH; input CH,CH,HC,HC,CH,CH), `test_index_updates`, `test_read_only_after_mark`.
- [ ] Steps 2–5: fail → implement → pass → commit `Monitor: data store and counterbalancing`.

### Task 4: Verifier and quality report

**Files:** Create `Monitor/tether_monitor/verify.py`, `Monitor/tether_monitor/report.py`, `Monitor/tests/test_verify.py`

**Interfaces:**
- Consumes: `schema.HEADERS`, `HashChain`.
- Produces: `verify_session(raw_dir: Path, live_chain: Path | None) -> VerifyResult` (dataclass: `status` ∈ verified|incomplete|failed, `checks: list[Check(name, ok, severity ∈ error|warning|info, message)]`, `stats: dict` per file: rows, duration_s, mean_hz, max_gap_ms, dup_timestamps, tracking_lost_pct, per-task event counts). Checks: headers exact; sha256/rows/bytes match manifest; `t_unity` strictly increasing per file (per hand for controllers); gaps > 50 ms counted, > 500 ms warning; duplicates; tracking-lost % (warning > 10%); hands untracked > 20% within `input_mode=hands` task rows (warning); `hands.csv` has 251 columns; expected events present per task (`task_start`, `task_end`, ≥1 grab for manipulation, 8 `marker_reached` unless a `task_skipped` event exists for that task; every task appears once per input mode per condition); chain recomputed from files with block sizes from `live_chain` equals received hashes (mismatch = error; missing tail = warning "live gap"; `live_chain=None` → chain check skipped with a warning, manifest checks still apply). No manifest → `incomplete` with stats from files.
- Produces: `write_report(result, out_dir: Path, pid, session_id) -> tuple[Path, Path]` (JSON + human-readable HTML).

- [ ] Step 1: Tests using the mock headset output: `test_clean_session_verified`, `test_edited_byte_fails_chain` (flip one byte in head.csv → failed, names the file and block), `test_wifi_drop_is_warning`, `test_died_session_incomplete_not_crash`, `test_tracking_lost_warning`, `test_reordered_timestamps_fail`.
- [ ] Steps 2–5: fail → implement → pass → commit `Monitor: verifier and quality report`.

### Task 5: Device link and live server

**Files:** Create `Monitor/tether_monitor/devicelink.py`, `Monitor/tether_monitor/server.py`, `Monitor/tether_monitor/__main__.py`, `Monitor/tests/test_server.py`

**Interfaces:**
- Consumes: protocol, store, config, `counterbalance`.
- Produces: `DeviceLink` (asyncio): UDP beacon broadcaster with a random 4-digit pairing code; TCP server accepting one headset, rejecting peers outside `allowed_subnet` or with wrong `pair`; writes every received `sample`/`event` to `Live/<pid>/<sid>/live_samples.jsonl` / `live_events.jsonl` and `chain` to `hashchain.jsonl`; `send(cmd: dict) -> ack dict` (5 s timeout).
- Produces HTTP API (FastAPI app factory `create_app(config) -> FastAPI`): `GET /api/state` (connection, pairing code, current status), `POST /api/session/start` (body: participant_id, session_kind, operator_id, short_instructions, agent_continuation_enabled; server fills session_number, condition/input/collab order from counterbalance, editable overrides `condition_order`, `input_order`, `collab_order`), `POST /api/session/{pause|resume|skip_task|mark_bad|end}`, `POST /api/session/pull_verify`, `POST /api/session/delete_headset_copy` (refused unless last verify = verified), `GET /api/participants`, `WS /ws` (pushes status/sample/event/connection messages). Static files from `Monitor/tether_monitor/static/`.
- CLI: `python -m tether_monitor` starts everything and opens the browser.

- [ ] Step 1: Tests (httpx + mock headset): `test_mock_connects_with_pair_code`, `test_wrong_pair_rejected`, `test_start_session_counterbalanced`, `test_start_refuses_existing_session` (409), `test_ws_receives_samples`, `test_disconnect_reconnect_state`.
- [ ] Steps 2–5: fail → implement → pass → commit `Monitor: device link and live server`.

### Task 6: Dashboard UI

**Files:** Create `Monitor/tether_monitor/static/index.html`, `static/app.js`, `static/charts.js`, `static/map.js`, `static/style.css`, `Monitor/tests/test_static.py`

**Interfaces:** Consumes the HTTP/WS API of Task 5 only.

Panels (sky-island palette: warm sunset accents on a light/dark neutral base): connection card (pairing code big, device, fps, tracking-lost %, current input mode, left/right hand tracked lights); session setup form (participant dropdown + "new", session kind, operator, toggles; shows computed condition/collab order with edit); top-down map (island outline, activity zones ①②③, participant dot + heading arrow + head-gaze ray + current gaze target label + palm dots when hands are tracked); charts (head speed, head angular speed, left/right controller speed, last 30 s, canvas); phase/task/progress bar; event log (filter by source human/agent/operator); operator buttons with confirm on End and Mark bad; after end: Pull & verify button → report summary with green/amber/red checks → "Delete headset copy" only when verified.

- [ ] Step 1: Test `test_index_served_and_assets_resolve` (all referenced static paths return 200, no external URLs in HTML/JS).
- [ ] Step 2: Implement; run monitor with `python -m tether_monitor.mock_headset --live` and check in the browser pane (preview) that the map moves, charts scroll, events list, controls ack. Screenshot.
- [ ] Step 3: Commit `Monitor: dashboard`.

### Task 7: Pull & verify over adb

**Files:** Create `Monitor/tether_monitor/adb.py`, modify `server.py` (wire endpoints), test `Monitor/tests/test_adb.py`

**Interfaces:**
- Produces: `Adb(path)`: `devices() -> list[(serial, state)]`; `pull_session(session_uid, dest: Path)`; `remove_session(session_uid)`; errors `AdbMissing`, `DeviceUnauthorized`, `MultipleDevices`, `NoDevice` with plain messages (Review Focus 5). Pull goes to a temp dir inside `data_root/.incoming/`, then moved into the reserved `Raw/...` folder, then verified, report written, index updated, raw folder made read-only.

- [ ] Step 1: Tests with a fake adb executable (a small Python script placed on a temp path): `test_unauthorized_message`, `test_multiple_devices_refused`, `test_pull_then_verify_moves_into_raw`, `test_delete_refused_when_not_verified`.
- [ ] Steps 2–5: fail → implement → pass → commit `Monitor: adb pull and verify`.

---

## Part B — Unity app

### Task 8: Unity install and XR project setup

Needs the user: approve the Unity 6 LTS + Android Build Support install, sign in to Unity, accept "Allow USB debugging" on the headset.

**Files:** Create `Unity_Project/TetherVR/` (Unity project, URP template).

- [ ] Step 1: Follow `unity:using-unity` → `unity-cli` to install the latest Unity 6 LTS with Android module (OpenJDK, SDK, NDK) and the CLI; create project `Unity_Project/TetherVR` (Universal 3D template). Commit the empty project (`Assets/ Packages/ ProjectSettings/` only).
- [ ] Step 2: Follow `unity:using-unity` → `create-xr` with answers: device Meta Quest 3; controllers and hand tracking; interactions near + far + poke (+ UI); movement: stationary/physical walking only (no stick locomotion during tasks — spec 6b); turning: none. Run its status/done checks. Also enable Meta Quest feature, set refresh 90 Hz, package name `com.tether.vr`, ARM64, IL2CPP, min API per create-xr.
- [ ] Step 3: Add packages: Unity Test Framework, TextMeshPro (via unity-package-management skill).
- [ ] Step 4: Verify: `unity command console status` 0 errors; Android build profile active. Commit `Unity: project with OpenXR + XRI for Quest 3`.

### Task 9: Data core — writer, hash chain, samplers

**Files (all under `Unity_Project/TetherVR/Assets/Tether/`):** `Scripts/Data/Schema.cs`, `Scripts/Data/HashChain.cs`, `Scripts/Data/CsvStreamWriter.cs`, `Scripts/Data/SessionRecorder.cs`, `Scripts/Data/TrackingSampler.cs`, `Scripts/Data/HeadGazeTracker.cs`, `Scripts/Data/HandSampler.cs`, `Scripts/Data/GazeTarget.cs`, `Scripts/Data/SessionContext.cs`, `Scripts/Tether.asmdef`; tests `Tests/EditMode/HashChainTests.cs`, `Tests/EditMode/CsvStreamWriterTests.cs`, `Tests/EditMode/MotionMathTests.cs`, `Tests/EditMode/Tether.Tests.asmdef`.

**Interfaces:**
- `Schema` — header constants identical to Shared contracts; enum string constants.
- `HashChain(string filename)`: `string Update(byte[] block)`, `int N`, `string Hex`.
- `CsvStreamWriter(string path, string header, Action<string,int,int,string> onChain /*file,n,bytes,hash*/)`: `void Append(string row)` (thread-safe queue), flush on background thread every 1.0 s → append bytes, update chain, raise `onChain`; `Close() -> FileSummary(rows, bytes, sha256, chainBlocks, chainFinal, firstT, lastT)`.
- `SessionContext` (static current state): `Phase`, `ConditionId`, `TaskId`, `Frame`, `UtcAnchorMs`, `TUnity`, `TUtcMs()`.
- `SessionRecorder` (MonoBehaviour): `Begin(SessionMeta meta)` creates `Application.persistentDataPath/sessions/<session_uid>/`, writes `meta.json`, opens writers; `LogEvent(string evt, string objectId, string source, string permission, string detailsJson)`; `LogQuestionnaire(...)`; `End()` writes `manifest.json`; logs `app_paused`/`app_resumed` on `OnApplicationPause`, `clock_sync` every 10 s; events `OnChain`, `OnSample` (20 Hz downsample) for the network layer.
- `MotionMath`: `static Vector3 LinearVelocity(Vector3 prev, Vector3 cur, double dt)`, `static Vector3 AngularVelocityDeg(Quaternion prev, Quaternion cur, double dt)` (shortest arc, deg/s).
- `TrackingSampler` runs in `Application.onBeforeRender`-synchronised late update: reads HMD + controllers via `UnityEngine.XR.InputDevices` (`devicePosition`, `deviceRotation`, `deviceVelocity`, `deviceAngularVelocity`, `trigger`, `grip`, buttons, `primary2DAxis`, `isTracked`); velocity from device when available (`vel_source=device`) else MotionMath; writes rows every frame.
- `HandSampler`: reads `XRHandSubsystem` (package `com.unity.xr.hands`) each frame after `updatedHands`; writes one `hands.csv` row per hand with all 26 joints in the Shared-contracts order (`XRHandJointID` Wrist…LittleTip), joint radius, validity, pinch strength from the Meta aim extension when available (else thumb-tip↔index-tip distance mapped 0.0 at ≥ 5 cm to 1.0 at ≤ 1 cm), palm velocity from the joint when provided (`vel_source=device`) else MotionMath.
- `HeadGazeTracker`: forward raycast (max 20 m, layer mask "GazeTargets") from the HMD camera; `GazeTarget` component holds `objectId`, `category`; dwell_ms accumulates while hit object unchanged.

- [ ] Step 1: EditMode tests: `HashChain_MatchesSharedVectors` (reads `docs/test_vectors/hashchain.json` via relative path from project root), `Writer_WritesHeaderFirst_AndChainsEachFlush`, `Writer_RowsWrittenEvenWhenUntracked`, `HandRow_Has251ColumnsAndJointOrder`, `HandRow_UntrackedWritesEmptyCells`, `Writer_InvariantCultureDecimals` (run with `de-DE` culture → `1.50000`), `AngularVelocity_90DegPerSecondYaw`, `LinearVelocity_ZeroDt_ReturnsZero`.
- [ ] Step 2: Run EditMode tests via unity CLI → fail.
- [ ] Step 3: Implement.
- [ ] Step 4: Tests pass; console 0 errors. Commit `Unity: data core (writer, hash chain, samplers)`.

### Task 10: Monitor link on the headset

**Files:** `Scripts/Net/MonitorLink.cs`, `Scripts/Net/WireMessages.cs`, test `Tests/EditMode/WireMessagesTests.cs`

**Interfaces:**
- `MonitorLink` (MonoBehaviour): listens UDP 47001 for beacons, shows pairing code on the waiting-room panel, connects TCP, sends `hello`; forwards `SessionRecorder.OnSample/OnEvent/OnChain/status (1 Hz)`; reconnects with back-off (1→5 s) without affecting recording; outgoing queue bounded (drop oldest `sample` first, never drop `chain`/`event` — buffer and resend after reconnect); raises `C# events` `StartSession(SessionMeta)`, `Pause`, `Resume`, `SkipTask`, `MarkTrialBad(string)`, `EndSession`; replies `ack`. Commands are logged as events with `action_source=operator`.
- `WireMessages`: build/parse JSON lines (JsonUtility-compatible DTOs) with the exact field names from Shared contracts.

- [ ] Step 1: Tests `Encode_Sample_FieldNames`, `Parse_StartSession`, `Queue_KeepsChainDropsOldSamples`.
- [ ] Steps 2–4: fail → implement → pass. Then a live check: Editor Play mode (no headset) against `python -m tether_monitor` — dashboard shows the Editor as a device (XR off, samples from a simulated rig are fine).
- [ ] Step 5: Commit `Unity: monitor link`.

### Task 11: Session flow, instructions, questionnaire

**Files:** `Scripts/Flow/SessionFlow.cs`, `Scripts/Flow/TaskConfig.cs` (ScriptableObject) + `Config/TaskConfig.asset`, `Scripts/Flow/Strings.cs` (+ `Resources/strings_en.json`), `Scripts/Flow/Speech.cs`, `Scripts/UI/InstructionPanel.cs`, `Scripts/UI/QuestionnairePanel.cs`, `Scripts/UI/WaitingRoomPanel.cs`, `Resources/questionnaire_sus.json`; test `Tests/EditMode/SessionFlowTests.cs`

**Interfaces:**
- `TaskConfig` defaults: manipulation objects 12, cap 180 s; navigation markers 8 within the 2 × 2 m play area, cap 120 s; collab pieces 6 per block, cap 90 s per block; practice 1 ball + 1 marker; break min 60 s; refresh 90.
- `SessionFlow`: pure state machine class `SessionFlowMachine` (testable, no Unity objects) + MonoBehaviour driver. States: Waiting → Welcome(instructions, "I'm ready") → [Condition A: for each input mode in `input_order`: InputSwitch (wait until that input is tracked; logs `input_mode_switch`) → Practice (first time this mode is used in the session) → ManipIntro → Manipulation → NavIntro → Navigation → CollabIntro → 3 collab blocks in `collab_order`] → Break + Questionnaire(A) → [Condition B same] → Questionnaire(B) → End. `SessionContext.InputMode` is set by InputSwitch. `short_instructions` replaces Welcome with a recap. `agent_continuation_enabled=false` → that block logged `task_skipped` with details `skipped_by_config`. `skip_task` jumps to next task, logs `task_skipped` with `action_source=operator`. Every transition sets `SessionContext` and logs `phase_start/phase_end`, `task_start/task_end`.
- `Strings.Get(key)` from the JSON table (English now). `Speech.Say(text)`: Android `TextToSpeech` via `AndroidJavaObject`; in Editor logs only. Every instruction panel has a replay 🔊 button.
- Questionnaire: items from JSON (`id`, `text`, `scale_min`, `scale_max`, labels); far-ray point-and-click 7-point buttons; logs to `questionnaire.csv` with response time.

Instruction copy (exact, English):
- Welcome: "Welcome! In this session you'll do three short activities on a floating island. We record how your head and hands move and where you look — nothing else. You can stop at any time: just say so to the researcher. Press the trigger on 'I'm ready' to begin."
- Controls: "Grab: squeeze the side (grip) button. Point and select: aim and pull the trigger. Move: walk."
- Switch to hands: "Put both controllers down on the table and hold up your hands."
- Switch to controllers: "Pick up both controllers."
- Hand controls: "Grab: pinch or close your hand around an object. Press buttons: touch them with your finger. Move: walk."
- Manipulation: "Pick up each object and place it in the basket of the same colour."
- Navigation: "Walk to each glowing marker. A new one appears when you reach it."
- Collab human_only: "Build the tower on your own. Pip will watch."
- Collab human_plus_agent: "Build the tower together with Pip. Press A (or touch the 'Ask Pip' button) to ask Pip to place the next piece."
- Collab agent_continuation: "Lower your controllers and stay still. Pip will finish the tower."

- [ ] Step 1: Tests on `SessionFlowMachine`: `FullOrder_HL_CH`, `FullOrder_LH_HC`, `PracticeOnlyOnFirstUseOfEachMode`, `InputSwitchWaitsForTracking`, `CollabOrderRespected`, `AgentContinuationDisabled_LogsSkipped`, `SkipTask_AdvancesAndLogsOperator`, `ShortInstructions_UsesRecap`.
- [ ] Steps 2–4: fail → implement → pass.
- [ ] Step 5: Commit `Unity: session flow, instructions, questionnaire`.

### Task 12: The three activities and Pip

**Files:** `Scripts/Activities/ManipulationActivity.cs`, `Scripts/Activities/NavigationActivity.cs`, `Scripts/Activities/CollaborationActivity.cs`, `Scripts/Activities/PipAgent.cs`, `Scripts/Activities/IActivity.cs`; tests `Tests/EditMode/ActivityLogicTests.cs`

**Interfaces:**
- `IActivity { string TaskId; void Begin(); void End(); event Action Completed; float Progress; }`
- Manipulation: fixed seeded sequence (same across conditions and participants: seed 1234) of 12 objects from 4 colours; uses `XRGrabInteractable` select events (works for controller grab and hand pinch/grasp alike) → `grab`, `release`, `placed_correct|placed_incorrect` (basket trigger) with object id; object respawns at start if dropped off the table (`object_reset`).
- Navigation: 8 fixed marker positions within the 2 × 2 m play area (same in both input modes); trigger volume at head position (radius 0.5 m) → `marker_reached`; physical distance walked in `task_end` details.
- Collaboration: 6-piece tower with snap sockets (`XRSocketInteractor`); `human_only`: Pip idles and watches; `human_plus_agent`: A button (controllers) or poking the floating 'Ask Pip' button (hands) → `agent_request` (human) → Pip flies piece in (`agent_place`, `action_source=agent`, `delegation_permission=place_piece`); `agent_continuation`: Pip places all remaining pieces at 3 s intervals (`delegation_permission=continue_alone`). Every placement records the source.
- `PipAgent`: scripted state machine (Idle, Fetch, Carry, Place, Celebrate), floating bob animation, looks at participant; never acts without a permission from the current block.

- [ ] Step 1: Tests (pure logic classes split from MonoBehaviours): `ManipSequence_IsDeterministic`, `AskPip_WorksFromButtonAndPoke`, `CollabHumanOnly_AgentNeverPlaces`, `CollabPlusAgent_PlacementSourceAgent`, `AgentContinuation_PlacesRemainingWithPermission`.
- [ ] Steps 2–4: fail → implement → pass.
- [ ] Step 5: Commit `Unity: activities and Pip`.

### Task 13: Sky island scene and immersion conditions

Needs the user: confirm the asset list before download.

**Files:** `Scripts/Environment/ImmersionManager.cs`, `Editor/SceneBuilder.cs` (menu `Tether/Build Scene` constructs `Scenes/SkyIsland.unity` from prefabs + code so layout is reproducible), `Art/` (imported CC0 assets), `Audio/` (ambience, pickups), `Settings/` URP volume profiles.

Proposed assets (to confirm): Kenney "Nature Kit" + "Food Kit" + "Furniture Kit" (CC0 models), Poly Haven sunset HDRI (CC0, for skybox), Kenney "Interface Sounds" + a CC0 wind/birds ambience; Pip built from primitives + emissive material (no download).

**Interfaces:**
- `ImmersionManager.Apply(string conditionId)`: high → sunset skybox, clouds/particles, trees and props layer, spatial ambient audio + object sounds, hand models, haptics on grab/place; low → grey room shell (same footprint), flat neutral lighting, props layer off except task objects, audio muted, plain controller models, haptics off. Logs `immersion_applied` with the list of active layers. Task objects, positions, colliders and gaze targets are identical (shared parent not touched by the manager).
- Gaze targets: task objects, baskets, markers, Pip, instruction panels, tower — each with `GazeTarget(objectId, category)`.
- Performance: 90 fps target on Quest 3 — static batching, baked lighting for high, ≤ 150k tris visible, URP Quest settings from create-xr.

- [ ] Step 1: Build scene via `Tether/Build Scene`; Play mode in Editor (XR Device Simulator) — walk through the flow, confirm both conditions keep the same task-object positions (EditMode test `Immersion_DoesNotMoveTaskObjects` loads the scene, records transforms, applies low then high, compares).
- [ ] Step 2: Test passes; console 0 errors. Commit `Unity: sky island scene and immersion conditions`.

### Task 14: Build, headset run, docs

**Files:** `docs/data_dictionary.md`, `docs/collection_manual.md`, `docs/protocol.md`, `README.md` (repo overview, setup, how to run monitor, privacy rule).

- [ ] Step 1: Build APK via unity CLI (Android, development build off), `adb install -r`, launch. Check fps ≥ 88 average via status messages.
- [ ] Step 2: End-to-end dry run with the researcher as `P900` (test ID range P900–P999 reserved for dry runs; index marks them `test`): pairing, full session both conditions, Wi-Fi toggled off/on mid-navigation, pull & verify → `verified` with a live-gap warning. Screenshot the dashboard and attach the quality report summary.
- [ ] Step 3: Write the three docs (data dictionary generated from `schema.py` + hand notes; manual covers developer mode, hand tracking + auto-switch between hands and controllers enabled in Quest settings, guardian 2×2 m, pairing, running, pulling, troubleshooting the Review Focus cases; protocol has the exact operator script and the instruction copy).
- [ ] Step 4: Confirm `git status` shows no data files; commit `Docs and first headset run`.
