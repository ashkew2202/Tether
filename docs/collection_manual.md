# Tether collection manual

How to set up, run a session, get the data off the headset and fix common problems.
The words to say to the participant are in [protocol.md](protocol.md). Every column in the
data is described in [data_dictionary.md](data_dictionary.md).

## 1. One-time setup

### Laptop

1. Python 3.13. In `Monitor/`:
   ```
   python -m venv .venv
   .venv/Scripts/python -m pip install -r requirements.txt
   .venv/Scripts/python -m pytest -q
   ```
2. Copy `Monitor/config.example.toml` to `Monitor/config.toml` (git-ignored) and check:
   - `data_root`: the `Tether_Data` folder, **outside** the git repository.
   - `allowed_subnet`: the lab Wi-Fi's subnet. The headset is refused if its address is outside it.
     Find the laptop's address with `ipconfig` (e.g. 172.17.46.39 → use `172.16.0.0/12`;
     192.168.1.20 → `192.168.0.0/16`).
   - `adb_path`: `adb` if it is on PATH, otherwise the full path. Unity ships one at
     `C:\Program Files\Unity\Hub\Editor\6000.6.12f1\Editor\Data\PlaybackEngines\AndroidPlayer\SDK\platform-tools\adb.exe`.
3. Allow the monitor through Windows Firewall on private networks when Windows asks
   (TCP 47000, UDP 47001, HTTP 8765).
4. In the repository, once per clone: `git config core.hooksPath .githooks` (stops data files
   from ever being committed).

### Headset (Meta Quest 3)

1. **Developer mode.** In the Meta Horizon app or on [developer.oculus.com](https://developer.oculus.com)
   create or join an organisation, then enable Developer Mode for the headset. (If you do not use
   the phone app, Meta Quest Developer Hub on the laptop can do the same.)
2. **USB debugging.** Connect the headset to the laptop with a USB-C data cable, **put the
   headset on** and accept *Allow USB debugging* (tick *Always allow from this computer*).
   Check on the laptop: `adb devices` must say `device`, not `unauthorized`.
3. **Hand tracking.** Settings → Movement tracking → Hand and body tracking: on, and
   *Auto switch from controllers to hands*: on. The app needs this to change between the
   controller and hand blocks.
4. **Boundary.** Draw a **roomscale boundary of at least 2 × 2 m** with no real furniture inside
   it (the table in VR is virtual). All markers lie inside a 2 × 2 m square around the centre,
   and the participant has to walk to every corner.
5. **Same Wi-Fi** as the laptop (the lab network, not a guest network that isolates devices).
6. **Install the app** (laptop, in the repository):
   ```
   adb install -r Unity_Project/TetherVR/Builds/Android/TetherVR.apk
   ```
   It appears under *Library → Unknown sources* as **Tether VR**.

## 2. Before each session

- Charge the headset (≥ 80 % for a ~50 min session) and both controllers. Clean the lenses.
- Clear the 2 × 2 m area. Stand the participant in its centre, facing the same wall each time,
  and **recentre** (hold the Meta button on the right controller) so the virtual table is in
  front of them and the play area matches the real one.
- Start the monitor:
  ```
  cd Monitor
  .venv/Scripts/python -m tether_monitor --config config.toml
  ```
  The dashboard opens at <http://localhost:8765>. The four-digit **pairing code** is at the top.
- Start **Tether VR** on the headset. The waiting room shows *Connected to the monitor* and the
  same code. If the codes differ, another monitor is running on the network: stop it.

## 3. Running a session

1. **Set up the session** in the dashboard:
   - *Participant*: pick from the list, or choose new and type the next ID (P001, P002, …).
     Dry runs and tests use **P900–P999**; they are marked `test` in the index.
   - *Session kind*: enrolment (first) or follow-up; *Session number* fills itself in.
   - *Operator ID*: your OP## code.
   - *Immersion order*, *Input order* and *Collaboration order* are filled in by the
     counterbalancing scheme from the participant number. Only change them for a documented
     reason (it is logged).
   - *Short instructions*: on for follow-ups (recap instead of the full welcome).
   - *Include "agent continues alone"*: off only if the ethics approval excludes it (the block
     is then logged as `skipped_by_config`).
2. Fit the headset (protocol §2), then **Start session**. The participant reads and hears the
   welcome and presses *I'm ready*.
3. **Watch** the dashboard: the map shows the participant's position and gaze, the charts show
   head and hand speeds, and the health panel shows frame rate, tracking loss and link state.
   The event log shows every grab, placement and marker.
4. Operator buttons:
   - **Pause** / **Resume**: freezes timers and the flow (recording continues). Use it for any
     interruption: discomfort, a question, a cable, a fallen controller.
   - **Skip task**: ends the current activity (logged as `task_skipped`, reason operator).
   - **Mark bad**: flags the current trial with a reason (e.g. "participant talking to operator").
     Use it rather than repeating a task.
   - **End session**: stops early; the files are closed cleanly. Use it if the participant
     wants to stop. *Force end* only if the headset no longer responds.
5. The session ends by itself after the second condition's questionnaire. Help the participant
   take the headset off (protocol §5).

Typical timing: welcome 3 min, each condition ~18–22 min (two input blocks of three activities,
questionnaire, break), total 45–55 min.

## 4. Getting the data off the headset

1. Keep the headset connected by USB, awake and on the waiting room.
2. In the dashboard press **Pull & verify**. The monitor:
   - copies the session folder to `Tether_Data/Raw/<participant>/<session>_<date>_<device>/`,
   - checks every file against `manifest.json` (SHA-256, row counts), the hash chain received
     live, timestamps (monotonic, gaps, duplicates), tracking loss and the expected events of
     every task,
   - writes `Tether_Data/QualityReports/<participant>_<session>.html` and `.json`,
   - marks the files read-only and the session `verified` in `Participants_Index.csv`.
3. Only when the status is **verified**, press **Delete headset copy** and confirm. Nothing is
   ever deleted from the headset otherwise.
4. Add any notes or exclusions in `Tether_Data/Collection_Log.csv`.

Status meanings: **verified** = all checks passed (warnings allowed, read them);
**failed** = at least one error: do not delete the headset copy, see §5.

Warnings that are expected: a *live gap* if the Wi-Fi dropped (the headset files are still
complete), tracking loss while the participant swapped controllers and hands.

## 5. Troubleshooting

| Problem | What to do |
|---|---|
| Waiting room says *Looking for the monitor on this Wi-Fi…* | Same Wi-Fi? Monitor running? Firewall allowed? Laptop address inside `allowed_subnet`? Guest networks often block device-to-device traffic: use the lab network or a phone hotspot. |
| *Wrong pairing code* in the monitor log | Another monitor or an old one is still running. Close all and restart one. |
| `adb devices` shows `unauthorized` | Put the headset on and accept *Allow USB debugging*. If no prompt appears: unplug, toggle Developer Mode off and on in the phone app or MQDH, try another USB-C **data** cable and port, run `adb kill-server`, plug in again with the headset on. |
| `adb devices` shows nothing | Cable is charge-only, or Developer Mode is off. |
| The app does not move on at *Put the controllers down* | Hand tracking or *Auto switch* is off (setup step 3), or the hands are out of view: ask the participant to hold their hands in front of them. *Pick up the controllers*: the controllers are asleep; press a button. |
| Participant walks out of the boundary | Pause, guide them back to the centre, resume. Re-draw the boundary if the markers are outside it. |
| Frame rate below ~85 in the health panel | Close other apps on the headset, check it is not overheating; note it in the collection log. |
| Dashboard *disconnected* mid-session | The session continues and records on the headset. It reconnects by itself; the live gap is reported as a warning after Pull & verify. |
| Pull & verify *failed* | Open the quality report. *Missing files / checksum mismatch*: pull again (headset copy is untouched). *Session not closed*: the app was killed before End; the data up to then is there, record it in the log. Never delete the headset copy of a failed session. |
| Participant feels unwell | Pause, help them take the headset off, sit them down. End the session if they don't want to continue. Record it. |

## 6. Privacy rules

- Only pseudonymous IDs (P###, OP##, S##) go into the app, the monitor and the data. The key
  linking IDs to people and the consent forms are kept separately, never in `Tether_Data`.
- `Tether_Data` is never put in git, email or cloud folders that are not approved for research data.
- The repository's pre-commit hook refuses data files; do not bypass it.
