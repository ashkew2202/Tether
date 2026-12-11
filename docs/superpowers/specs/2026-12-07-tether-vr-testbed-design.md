# Tether: VR behavioural-data testbed (Sky Island) — design

Date: 2026-12-07 · Status: draft for approval
Source requirements: `AVT_APH_Experimental_Workplan_Two_SOP_Students.docx` (v1.0, 5 Dec 2026).

## 1. Intent and why

The research project studies continuous behavioural authentication in VR (AVT / APH, R–O Gap).
It needs a VR application that participants play while the system records, per pseudonymous
participant, their head movement, hand/controller movement, gaze, orientation and speed, plus
task events labelled by source (human vs authorised agent). The data must be verifiable
(complete, correctly timestamped, provably unaltered) and kept private (on the researcher's
laptop, never on GitHub). An operator must be able to watch the session live from the laptop.

This build is deliverables D1 (Unity app with three activities) and D2 (sensor/event logger +
collection manual) of the workplan, plus the session-control part of D3 that the app needs, and a
live monitor.

## 2. Goals, non-goals, anti-goals

Goals
- One standalone Quest 3 app (Unity) with a start platform + three activities on a sky island:
  object manipulation, navigation, collaboration with a scripted assistant ("Pip").
- Two immersion conditions (high / low) of the same scene and tasks, run in counterbalanced order.
- Every-frame logging of head, both controllers, head gaze, speeds and events, with full metadata.
- A laptop monitor (browser dashboard) that starts sessions, shows live data, and pulls, verifies
  and files the complete recordings.
- Clear first-time instructions inside VR, practice round, and an in-VR presence questionnaire.

Non-goals (this build)
- Authentication models, feature extraction, adversarial/synthetic evaluation (Student 2's
  Python pipeline; we only give it clean files and a loader).
- Desktop baseline condition, LLM agent, longitudinal scheduling tools.
- Hand tracking (controllers only; hand-tracking can be added later behind the same logger).

Anti-goals (failure even if it "works")
- Any participant data in git or on any cloud service.
- Silent data loss: a session that looks fine but has gaps, dropped streams or wrong labels.
- Labels that could leak into model inputs (practice vs real, source labels) being ambiguous.
- Changing tasks/instructions between immersion conditions (would confound E1).

## 3. Constraints

- **Quest 3 has no eye tracker.** "Gaze" = head gaze: the head's forward ray, the object it hits,
  the hit point and dwell time. Field names say `head_gaze_*` so nobody mistakes it for eye gaze.
  The logger has a slot for eye gaze (`eye_gaze_*`, empty, `eye_tracking_available=false`) so a
  Quest Pro or other device can fill it later without changing the schema.
- Standalone Android (ARM64, OpenXR). Display runs at 72/90/120 Hz; we lock 90 Hz and record the
  actual rate.
- Unity is not installed yet: Unity 6 LTS + Android Build Support (OpenJDK, SDK/NDK) must be
  installed, and a Unity account must be signed in (the user does the sign-in).
- The headset must be in developer mode and the laptop authorised for USB debugging.
- Headset and laptop on the same Wi-Fi for live monitoring; the full data travels over USB (adb).
- Ethics: pseudonymous IDs only, no names anywhere in the data.

## 4. Approaches considered

Where the game runs
- Link / Air Link (PC renders, data written straight to the laptop) — simplest and safest, but
  tethers participants. Not chosen.
- **Standalone on Quest (chosen).** Participants move freely; data saved on the headset and
  streamed live to the laptop.

Laptop monitor
- **A. Python server + browser dashboard (chosen).** Shares Python with Student 2's pipeline,
  easy to make good-looking, any browser can watch.
- B. PySide6 desktop app — smooth charts, but clunkier UI and a heavier dependency.
- C. Unity spectator build — 3D replay, but doubles Unity work and puts checks in C#.

Game framework: Unity 6 LTS + OpenXR + XR Interaction Toolkit 3 + Meta Quest OpenXR feature
(user asked for XR; also portable to a non-Meta second device).

World look: sky island at sunset (chosen over space-station lab and mountain valley).

## 5. What gets built

### 5.1 Repository layout (`Tether/`)

```
Tether/
  Unity_Project/TetherVR/      Unity project (Assets/Tether/... our code and scenes)
  Monitor/                     Python monitor: server, dashboard, pull+verify, shared loader
  docs/                        data dictionary, collection manual, protocol, this spec
  .gitignore                   blocks Tether_Data/, *.csv/*.jsonl outside tests, Unity Library/ etc.
```

Data lives outside the repo at `C:\Users\Ansh\Documents\Metaverse SOP\Tether_Data\` (path set in
a local config file that is git-ignored; a committed `config.example.toml` shows the shape).
A pre-commit check refuses commits that contain data files, as a second guard.

### 5.2 Participant session flow (in VR)

1. **Waiting room**: the start platform shows "Waiting for operator…" until the monitor sends a
   session (participant ID, session number, operator ID, device ID, condition order, delegation
   schedule). Nobody types in VR.
2. **Welcome + instructions** (~3 min): floating panels with text + recorded voice-over: controls
   (grab, point, move), what is being recorded, how to stop if uncomfortable. "I'm ready" button.
3. **Practice**: grab a ball, walk to one marker. Recorded, labelled `phase=practice`.
4. **Condition 1** (high or low immersion): activities ①②③, each preceded by its own short
   instruction panel.
5. **Break + presence questionnaire** in VR (point-and-click Likert items). Questionnaire
   instrument is a supervisor decision (workplan §14 Q4); build supports a configurable item list
   (default: the 6-item SUS presence questionnaire as placeholder until the guide decides).
6. **Condition 2** (the other immersion level), same three activities.
7. **End screen**; monitor runs pull + verify.

Activities (same in both conditions):
- **① Object manipulation** — workbench under trees; 12 objects (fruit/gems/blocks) appear one at a
  time, place each in the matching basket. Cap ~3 min. Events: spawn, grab, release, placed
  correct/incorrect.
- **② Navigation** — 8 glowing markers on a trail. Physical walking inside a ~2×2 m guardian area
  plus smooth stick locomotion for longer distances (no teleport). Cap ~3 min. Events: marker
  shown, reached, locomotion start/stop with type (physical vs stick).
- **③ Collaboration** — build a 10-piece tower with Pip, a floating robot. Delegation conditions
  per session schedule: `human_only`, `human_plus_agent` (Pip places some pieces when the
  participant gestures/asks via a button), `agent_continuation` (participant steps away, Pip
  continues; only if permitted). Every action logged with `action_source` (human/agent) and the
  `delegation_permission` in force.

Exact object counts, caps and layout distances are config values (`TaskConfig` ScriptableObject)
so the pilot can tune them without code changes; the values used are written into `meta.json`.

### 5.3 Immersion conditions

Same geometry, objects positions, tasks, instructions and timing in both.
- **High**: full sky island — sunset skybox, clouds, trees, particles, spatial audio ambience and
  object sounds, controller hand models with haptic feedback.
- **Low**: same layout in a neutral grey room, flat lighting, no skybox/particles/ambient audio,
  plain controller models, no haptics.
Switching is done by one `ImmersionManager` toggling visual/audio/haptic layers; tracking and
task code are untouched.

### 5.4 Logger (on headset)

Sampled every rendered frame (record actual frame dt). Streams written to separate CSV files
(buffered writer on a background thread, flushed each second, file opened per session):

| File | Contents |
|---|---|
| `head.csv` | t_unity, t_utc_ms, frame, phase, task_id, condition_id, pos xyz, rot quat, euler, lin vel xyz, lin speed, ang vel xyz, ang speed, tracking_state |
| `controllers.csv` | per hand: pos, rot, lin vel/speed, ang vel/speed (from OpenXR device velocity where available, else finite difference — flagged), trigger/grip values, button states, tracking_state |
| `gaze.csv` | head_gaze origin+dir, hit object id/category, hit point, hit distance, dwell_ms on current object; eye_gaze_* empty + availability flag |
| `events.csv` | t_unity, t_utc_ms, event name, task_id, object id, action_source, delegation_permission, details json |
| `questionnaire.csv` | item id, response, response time |
| `meta.json` | participant/session/operator/device IDs, device model + pseudonymous serial hash, condition order, delegation schedule, app version, Unity/OpenXR/XRI versions, refresh rate, time-base description, TaskConfig values, start/end UTC |

Session folder on headset: `Android/data/<app>/files/sessions/<session_uid>/`. On session end the
app writes `manifest.json` (row counts, first/last timestamps, SHA-256 per file) and marks the
session closed.

Time base: `Time.realtimeSinceStartupAsDouble` (monotonic) for every row plus a UTC anchor taken at
session start and re-sampled every 10 s in events (`clock_sync`) so drift can be checked.

### 5.5 Live link (headset ↔ laptop)

- Discovery: monitor broadcasts a UDP beacon on the LAN; app connects back over TCP. Manual IP
  entry on the monitor side as fallback.
- Protocol: newline-delimited JSON. Monitor → app: `start_session`, `pause`, `resume`, `skip_task`,
  `mark_trial_bad`, `end_session`. App → monitor: `hello` (device info), `status`, `sample`
  (downsampled ~20 Hz: head, controllers, gaze hit, speeds), `event` (all events, not downsampled).
- Operator actions are themselves logged in `events.csv` with `action_source=operator`.
- If Wi-Fi drops, the game keeps running and recording; the dashboard shows "disconnected" and
  reconnects automatically. Live data is a convenience copy; the headset files are the record.
- Lab LAN only; the monitor only accepts connections from the configured subnet and requires a
  pairing code shown in the headset waiting room.

### 5.6 Monitor (laptop, Python)

FastAPI + WebSocket server, static dashboard (HTML/JS, charts via a lightweight lib).
Dashboard panels:
- Session setup form (participant ID from a dropdown of the participants index or new, session
  no., operator, device, condition order auto-counterbalanced and editable, delegation schedule).
- Top-down island map with participant position, heading arrow and head-gaze ray; activity zones.
- Live charts: head linear/angular speed, controller speeds (last 30 s).
- Current phase/task/progress, event log, operator buttons (pause / skip / mark bad / end).
- Health: frame rate, tracking-lost %, sample rate, connection state.

After session end ("Pull & verify"): adb pull the session folder → verify against `manifest.json`
(checksums, row counts, monotonic timestamps, gap/duplicate checks, tracking-loss %, expected
events per task) → write a quality report → on success, delete the headset copy (operator
confirms) and mark session verified in the index. Raw files are made read-only after verification.

### 5.7 Data folder (`Tether_Data/`, never in git)

```
Tether_Data/
  Raw/<participant_id>/<session_id>_<date>_<device_id>/   head.csv controllers.csv gaze.csv events.csv
                                                         questionnaire.csv meta.json manifest.json
  Live/<participant_id>/<session_id>/                     stream copy received over Wi-Fi
  QualityReports/<participant_id>_<session_id>.html|json
  Participants_Index.csv                                  pseudonymous IDs, sessions, devices, status
  Collection_Log.csv                                      who ran what, when, notes, exclusions
```
Consent records are not stored here (workplan §9.3: kept separately).

### 5.8 Docs

`docs/data_dictionary.md` (every column, unit, frame), `docs/collection_manual.md` (setup, headset
fit, running a session, pulling data, troubleshooting), `docs/protocol.md` (session script with
exact operator wording).

## 6. Decided by the user
- Standalone Quest app; browser-dashboard monitor; all three activities in the first build;
  sky-island look; Unity + XR (OpenXR / XR Interaction Toolkit); data outside git in the user's folder.
- Session flow, activities, physical walking + stick locomotion (no teleport), in-VR questionnaire
  — approved as proposed.

- **One headset, one laptop.** The monitor handles a single device at a time (`device_id` is
  still recorded in every session so a second device can be added later without schema changes).

## 6a. Calls made after the builder check (Claude's proposals; user did not object)
- **Delegation layout:** activity ③ has three short tower blocks in every immersion condition, in
  counterbalanced order: `human_only`, `human_plus_agent`, `agent_continuation`. In
  `agent_continuation` the participant keeps the headset on, lowers the controllers and stops
  acting (instructed on a panel); tracking keeps recording so the data shows human idleness while
  Pip acts. An operator setting disables this block if the guide/ethics say no; the block is then
  logged as `skipped_by_config`.
- **Instruction language:** English text + text-to-speech voice-over (Android TTS); all strings in
  one localisation table so Hindi can be added later.
- **Session kinds:** `meta.json` has `session_kind` (`enrolment` | `follow_up`) and
  `session_number`. No genuine/impostor flag in the app: impostor, replay and synthetic labels are
  analysis-time labels kept in `Dataset/Evaluation_Labels` (workplan §9.3). Follow-up sessions run
  the same flow; an operator toggle can shorten instructions to a recap, logged in `meta.json`.
- **Tamper evidence:** each 1-second flushed block gets a hash chained to the previous block's
  hash (`hash_n = SHA256(hash_{n-1} || block)`); chain hashes stream live to the laptop and are
  stored in `Live/…/hashchain.jsonl`. Verification recomputes the chain from the pulled files and
  compares with the independently received chain, so later edits or corruption are detectable.
  Not a cryptographic signature against a malicious lab member with device access.

## 6b. Change (user, 2026-12-07): raw hand data, controller and hand blocks

Supersedes the non-goal "Hand tracking (controllers only…)" and parts of 5.2 / 5.4.
- **User decision:** record raw hand-tracking data; each immersion condition runs the activities
  twice, once with **controllers** and once with **bare hands**, in counterbalanced order
  (`input_order` "CH" | "HC", same order in both immersion conditions). Session ≈ 45–55 min.
- Quest tracks hands only when controllers are put down, so input modes are separate blocks.
  The app waits until the required input is tracked before starting a block ("Put the controllers
  down on the table" / "Pick up the controllers"), logging `input_mode_switch`.
- New file `hands.csv`, wide format, one row per hand per frame, written every frame in both modes
  (`is_tracked=0` when not tracked): wrist/palm speeds, pinch strength, aim validity, and for each
  of the 26 OpenXR joints position, rotation, radius and validity.
- Every per-frame CSV and `events.csv` gain an `input_mode` column (`controllers` | `hands`).
- Hand-mode interaction (Claude's calls): grab by pinch/grasp (XRI hand interaction), press panels
  by poke, ask Pip by poking a floating "Ask Pip" button; no stick in hand mode.
- **Locomotion change (Claude's call):** so navigation is comparable across input modes, all
  navigation markers and task areas fit in the 2 × 2 m play area and stick locomotion is off during
  tasks in both modes (it was planned for long distances). Physical walking only.
- Timing per input block: manipulation 12 objects / 180 s cap; navigation 8 markers / 120 s cap;
  collaboration 3 blocks × 6 pieces / 90 s cap each. A practice round precedes the first block of
  each input mode.
- Counterbalancing for participant number n: condition order HL if n odd else LH; input order
  CH if ((n−1) div 2) even else HC; collab order = permutation (n−1) mod 6.

## 7. Left to the builder (marked as Claude's calls)
- Asset sources: free CC0 packs (Kenney, Poly Haven HDRI/skybox) and Unity's free XRI samples;
  list confirmed with the user before download.
- Pip's model/voice, exact island layout, colour palette, chart library.
- Python version for the monitor (3.13 present on the laptop), package layout, test setup.
- Default questionnaire placeholder (SUS) until the guide chooses.
