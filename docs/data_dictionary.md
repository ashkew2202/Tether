# Tether data dictionary

Generated from `Monitor/tether_monitor/schema.py` by `python -m tether_monitor.datadict`; do not edit by hand.

## Session folder

`Tether_Data/Raw/<participant_id>/<session_id>_<date>_<device_id>/` holds one folder per session, read-only once verified:

| File | Rows |
|---|---|
| `head.csv` | one per rendered frame (~72–90 Hz) |
| `controllers.csv` | two per frame (left, right), in both input modes |
| `hands.csv` | two per frame (left, right), in both input modes |
| `gaze.csv` | one per frame |
| `events.csv` | one per event |
| `questionnaire.csv` | one per answered item |
| `meta.json` | session description (keys below) |
| `manifest.json` | format `tether-v1`: row counts, first/last t_unity, SHA-256 and final hash-chain value per file |

Conventions: comma-separated, UTF-8, header row, `.` decimal point, 5 decimals. Untracked devices, hands and joints
write empty cells with a 0 flag; rows are never skipped. Coordinates are Unity world space: metres, left-handed,
y up, origin at the play-area centre on the floor, +z towards the table. Angles are degrees.

Tamper evidence: each file is hashed in 1-second blocks, `h0 = SHA256("TETHER-v1|" + filename)`,
`h_n = SHA256(h_{n-1} ‖ block)`. Block hashes stream live to the monitor (`Live/.../hashchain.jsonl`) and
verification recomputes them from the pulled files.

## `head.csv` (26 columns)

| Column | Meaning |
|---|---|
| `t_unity` | Seconds since app start (`Time.realtimeSinceStartupAsDouble`, monotonic). Use this for durations and ordering. |
| `t_utc_ms` | Wall-clock time, Unix ms: UTC anchor at session start + elapsed `t_unity`. For aligning with other recordings. |
| `frame` | Unity frame number. All rows of one frame share it (one head row, two controller rows, two hand rows, one gaze row). |
| `phase` | Flow phase: waiting | instructions | practice | task | break | questionnaire | end. |
| `condition_id` | Immersion condition in force: high | low | none (none = before the first condition). |
| `task_id` | Activity in force: none | practice | manipulation | navigation | collab_human_only | collab_human_plus_agent | collab_agent_continuation. |
| `input_mode` | Input block in force: controllers | hands. |
| `pos_x` | Position x, metres, Unity world (left-handed, y up). Origin = play-area centre on the floor; +z = towards the table. |
| `pos_y` | Position y (height above the floor), metres. |
| `pos_z` | Position z, metres. |
| `rot_x` | Rotation quaternion x (Unity world). |
| `rot_y` | Rotation quaternion y. |
| `rot_z` | Rotation quaternion z. |
| `rot_w` | Rotation quaternion w. |
| `yaw` | Heading, degrees (Euler y, 0 = facing +z). |
| `pitch` | Pitch, degrees (Euler x, positive = looking down). |
| `roll` | Roll, degrees (Euler z). |
| `vel_x` | Linear velocity x, m/s, finite difference of position between frames. |
| `vel_y` | Linear velocity y, m/s. |
| `vel_z` | Linear velocity z, m/s. |
| `speed` | Linear speed, m/s (magnitude of vel). |
| `angvel_x` | Angular velocity x, deg/s, finite difference of rotation between frames. |
| `angvel_y` | Angular velocity y, deg/s. |
| `angvel_z` | Angular velocity z, deg/s. |
| `ang_speed` | Angular speed, deg/s. |
| `tracked` | 1 if the device was tracked this frame, else 0 (pose cells are then empty). |

## `controllers.csv` (31 columns)

| Column | Meaning |
|---|---|
| `t_unity` | Seconds since app start (`Time.realtimeSinceStartupAsDouble`, monotonic). Use this for durations and ordering. |
| `t_utc_ms` | Wall-clock time, Unix ms: UTC anchor at session start + elapsed `t_unity`. For aligning with other recordings. |
| `frame` | Unity frame number. All rows of one frame share it (one head row, two controller rows, two hand rows, one gaze row). |
| `phase` | Flow phase: waiting | instructions | practice | task | break | questionnaire | end. |
| `condition_id` | Immersion condition in force: high | low | none (none = before the first condition). |
| `task_id` | Activity in force: none | practice | manipulation | navigation | collab_human_only | collab_human_plus_agent | collab_agent_continuation. |
| `input_mode` | Input block in force: controllers | hands. |
| `hand` | left | right (one row per controller per frame). |
| `pos_x` | Position x, metres, Unity world (left-handed, y up). Origin = play-area centre on the floor; +z = towards the table. |
| `pos_y` | Position y (height above the floor), metres. |
| `pos_z` | Position z, metres. |
| `rot_x` | Rotation quaternion x (Unity world). |
| `rot_y` | Rotation quaternion y. |
| `rot_z` | Rotation quaternion z. |
| `rot_w` | Rotation quaternion w. |
| `vel_x` | Linear velocity x, m/s. |
| `vel_y` | Linear velocity y, m/s. |
| `vel_z` | Linear velocity z, m/s. |
| `speed` | Linear speed, m/s (magnitude of vel). |
| `angvel_x` | Angular velocity x, deg/s. |
| `angvel_y` | Angular velocity y, deg/s. |
| `angvel_z` | Angular velocity z, deg/s. |
| `ang_speed` | Angular speed, deg/s. |
| `vel_source` | device = velocity reported by OpenXR; finite_diff = computed from positions (device value unavailable). |
| `trigger` | Index trigger, 0–1. |
| `grip` | Grip button, 0–1. |
| `primary_btn` | A / X button, 1 = pressed. |
| `secondary_btn` | B / Y button, 1 = pressed. |
| `stick_x` | Thumbstick x, −1 to 1. |
| `stick_y` | Thumbstick y, −1 to 1. |
| `tracked` | 1 if the device was tracked this frame, else 0 (pose cells are then empty). |

## `gaze.csv` (24 columns)

| Column | Meaning |
|---|---|
| `t_unity` | Seconds since app start (`Time.realtimeSinceStartupAsDouble`, monotonic). Use this for durations and ordering. |
| `t_utc_ms` | Wall-clock time, Unix ms: UTC anchor at session start + elapsed `t_unity`. For aligning with other recordings. |
| `frame` | Unity frame number. All rows of one frame share it (one head row, two controller rows, two hand rows, one gaze row). |
| `phase` | Flow phase: waiting | instructions | practice | task | break | questionnaire | end. |
| `condition_id` | Immersion condition in force: high | low | none (none = before the first condition). |
| `task_id` | Activity in force: none | practice | manipulation | navigation | collab_human_only | collab_human_plus_agent | collab_agent_continuation. |
| `input_mode` | Input block in force: controllers | hands. |
| `head_gaze_origin_x` | Head-gaze ray origin x (head position), metres. |
| `head_gaze_origin_y` | Head-gaze ray origin y, metres. |
| `head_gaze_origin_z` | Head-gaze ray origin z, metres. |
| `head_gaze_dir_x` | Head-gaze ray direction x (unit vector, head forward). |
| `head_gaze_dir_y` | Head-gaze ray direction y. |
| `head_gaze_dir_z` | Head-gaze ray direction z. |
| `hit_object_id` | objectId of the first tagged object the ray hits (e.g. obj03, basket_red, m4, piece2, pip, panel); empty if none. |
| `hit_category` | Category of the hit object: object | basket | marker | agent | ui | environment; empty if none. |
| `hit_x` | Hit point x, metres; empty if no hit. |
| `hit_y` | Hit point y, metres. |
| `hit_z` | Hit point z, metres. |
| `hit_distance` | Distance from origin to hit point, metres. |
| `dwell_ms` | Milliseconds the ray has stayed on the current hit object (resets on change). |
| `eye_gaze_available` | Always 0: Quest 3 has no eye tracking. The eye columns stay empty. |
| `eye_gaze_dir_x` | Reserved for eye-gaze direction x (empty). |
| `eye_gaze_dir_y` | Reserved for eye-gaze direction y (empty). |
| `eye_gaze_dir_z` | Reserved for eye-gaze direction z (empty). |

## `hands.csv` (251 columns)

| Column | Meaning |
|---|---|
| `t_unity` | Seconds since app start (`Time.realtimeSinceStartupAsDouble`, monotonic). Use this for durations and ordering. |
| `t_utc_ms` | Wall-clock time, Unix ms: UTC anchor at session start + elapsed `t_unity`. For aligning with other recordings. |
| `frame` | Unity frame number. All rows of one frame share it (one head row, two controller rows, two hand rows, one gaze row). |
| `phase` | Flow phase: waiting | instructions | practice | task | break | questionnaire | end. |
| `condition_id` | Immersion condition in force: high | low | none (none = before the first condition). |
| `task_id` | Activity in force: none | practice | manipulation | navigation | collab_human_only | collab_human_plus_agent | collab_agent_continuation. |
| `input_mode` | Input block in force: controllers | hands. |
| `hand` | left | right (one row per hand per frame, in both input modes). |
| `is_tracked` | 1 if the hand was tracked this frame, else 0 (all joint cells then empty). |
| `aim_valid` | 1 if the OpenXR aim pose (pointing ray) was valid. |
| `pinch_strength` | Index–thumb pinch, 0–1, from fingertip distance. |
| `vel_source` | device | finite_diff, as in controllers.csv. |
| `<joint>_<field>` | For each of the 26 joints below, fields `px` (position x, metres), `py` (position y, metres), `pz` (position z, metres), `rx` (rotation quaternion x), `ry` (rotation quaternion y), `rz` (rotation quaternion z), `rw` (rotation quaternion w), `radius` (joint radius, metres), `valid` (1 if the joint pose was valid) |

Joints (OpenXR order): `wrist`, `palm`, `thumb_metacarpal`, `thumb_proximal`, `thumb_distal`, `thumb_tip`, `index_metacarpal`, `index_proximal`, `index_intermediate`, `index_distal`, `index_tip`, `middle_metacarpal`, `middle_proximal`, `middle_intermediate`, `middle_distal`, `middle_tip`, `ring_metacarpal`, `ring_proximal`, `ring_intermediate`, `ring_distal`, `ring_tip`, `little_metacarpal`, `little_proximal`, `little_intermediate`, `little_distal`, `little_tip`.

## `events.csv` (12 columns)

| Column | Meaning |
|---|---|
| `t_unity` | Seconds since app start (`Time.realtimeSinceStartupAsDouble`, monotonic). Use this for durations and ordering. |
| `t_utc_ms` | Wall-clock time, Unix ms: UTC anchor at session start + elapsed `t_unity`. For aligning with other recordings. |
| `frame` | Unity frame number. All rows of one frame share it (one head row, two controller rows, two hand rows, one gaze row). |
| `phase` | Flow phase: waiting | instructions | practice | task | break | questionnaire | end. |
| `condition_id` | Immersion condition in force: high | low | none (none = before the first condition). |
| `task_id` | Activity in force: none | practice | manipulation | navigation | collab_human_only | collab_human_plus_agent | collab_agent_continuation. |
| `input_mode` | Input block in force: controllers | hands. |
| `event` | Event name (see the event table below). |
| `object_id` | Object, marker, piece, item or phase the event is about; empty if none. |
| `action_source` | Who caused it: human | agent | operator | system. |
| `delegation_permission` | What Pip was allowed to do at that moment: none | place_piece | continue_alone. |
| `details_json` | Event-specific JSON object, one line (see the event table). |

## `questionnaire.csv` (6 columns)

| Column | Meaning |
|---|---|
| `t_unity` | Seconds since app start (`Time.realtimeSinceStartupAsDouble`, monotonic). Use this for durations and ordering. |
| `t_utc_ms` | Wall-clock time, Unix ms: UTC anchor at session start + elapsed `t_unity`. For aligning with other recordings. |
| `condition_id` | Immersion condition in force: high | low | none (none = before the first condition). |
| `item_id` | Questionnaire item id (from questionnaire_sus.json). |
| `response` | Chosen scale point (1–7). |
| `response_time_ms` | Milliseconds from the item appearing to the answer. |

## Events (`events.csv` `event` column)

| Event | Meaning |
|---|---|
| `phase_start` | A flow phase began. object_id = phase. |
| `phase_end` | A flow phase ended. object_id = phase. |
| `task_start` | An activity began. object_id = task_id. |
| `task_end` | An activity ended. details: reason (completed | time_cap | operator), duration_s, plus results: manipulation placed_correct, placed_incorrect, resets, objects; navigation markers_reached, distance_m; collaboration pieces_placed, by_human, by_agent, agent_requests. |
| `task_skipped` | An activity was skipped. details.reason = operator | skipped_by_config. |
| `practice_start` | Practice round began (first block of each input mode). |
| `practice_end` | Practice round ended. details.reason. |
| `object_spawn` | A sorting object appeared at the start spot. object_id = obj01…obj12 / practice_ball. |
| `grab` | The participant picked something up. details.via = controllers | hands. |
| `release` | The participant let go. details.via. |
| `placed_correct` | Object came to rest in the basket of its colour. details.basket. |
| `placed_incorrect` | Object came to rest in another basket (it returns to the start). details.basket. |
| `object_reset` | Object or piece returned to its start. details.reason = dropped | wrong_basket. |
| `marker_shown` | Navigation marker appeared. object_id = m1…m8 / practice_marker. details.x, details.z = its floor position. |
| `marker_reached` | Head came within 0.5 m (horizontal) of the marker. details.distance_m = distance walked so far in this task. |
| `input_mode_switch` | Required input became tracked (controllers picked up or put down). details.to. |
| `agent_request` | The participant asked Pip for help (human_plus_agent). details.via = button | poke. |
| `agent_place` | Pip picked up a piece to place it. action_source = agent. details.level = level it is going to. |
| `piece_placed` | A tower piece snapped onto the tower. action_source = human | agent. details.level. |
| `immersion_applied` | The world switched condition. object_id = high | low. details.layers = active layers. |
| `clock_sync` | UTC re-sampled every 10 s. details.utc_ms; compare with t_utc_ms to measure clock drift. |
| `app_paused` | Operator paused the session (flow and timers stop; recording continues). |
| `app_resumed` | Operator resumed the session. |
| `operator_command` | A command arrived from the monitor. object_id = command type. |
| `trial_marked_bad` | Operator flagged the current trial. details.reason = operator's note. |
| `questionnaire_item` | A questionnaire answer (also in questionnaire.csv). object_id = item id; details.response, details.response_time_ms. |

## `meta.json`

| Key | Meaning |
|---|---|
| `participant_id` | Pseudonymous participant ID, P### (P900–P999 = dry runs, marked test). |
| `session_id` | Session ID, S##. |
| `session_number` | 1 for enrolment, 2+ for follow-ups. |
| `session_kind` | enrolment | follow_up. |
| `operator_id` | Pseudonymous operator ID, OP##. |
| `device_id` | Headset ID: Q3-/PC-/ED- prefix + 8 hex characters. |
| `device_model` | Device model string reported by Unity. |
| `device_serial_hash` | First 16 hex characters of SHA-256 of the device's unique identifier (the identifier itself is never stored). |
| `condition_order` | HL (high first) or LH. |
| `input_order` | CH | HC (C = controllers, H = hands), same in both conditions. |
| `collab_order` | Order of the three tower blocks. |
| `agent_continuation_enabled` | false if the operator disabled the agent_continuation block. |
| `short_instructions` | true if the follow-up recap replaced the full instructions. |
| `app_version` | App version. |
| `unity_version` | Unity version. |
| `openxr_runtime` | OpenXR runtime name and version. |
| `xri_version` | XR Interaction Toolkit version. |
| `refresh_rate_hz` | Display refresh rate at session start. |
| `time_base` | Description of t_unity and t_utc_ms. |
| `utc_anchor_ms` | UTC (Unix ms) at t_unity of session start. |
| `task_config` | Object counts, caps and break length used (TaskConfig). |
| `started_utc` | Session start, ISO 8601 UTC. |
| `ended_utc` | Session end, ISO 8601 UTC. |
| `eye_tracking_available` | false on Quest 3. |
| `hand_tracking_available` | true if hand tracking was available. |
