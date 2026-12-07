"""Single source of truth for CSV headers, enumerations and event names.

Mirrored by the Unity ``Schema.cs``; keep both in step with the shared contracts.
"""
from __future__ import annotations

PHASES = ("waiting", "instructions", "practice", "task", "break", "questionnaire", "end")
CONDITION_IDS = ("high", "low", "none")
TASK_IDS = (
    "none", "practice", "manipulation", "navigation",
    "collab_human_only", "collab_human_plus_agent", "collab_agent_continuation",
)
ACTION_SOURCES = ("human", "agent", "operator", "system")
SESSION_KINDS = ("enrolment", "follow_up")
INPUT_MODES = ("controllers", "hands")
INPUT_ORDERS = ("CH", "HC")
DELEGATION_PERMISSIONS = ("none", "place_piece", "continue_alone")
HANDS = ("left", "right")
VEL_SOURCES = ("device", "finite_diff")

# Canonical event names (controller ruling R3 with R8 applied: no stick_move_*,
# input_mode_switch added; the "practice_*" family is spelled out).
EVENTS = (
    "phase_start", "phase_end", "task_start", "task_end", "task_skipped",
    "practice_start", "practice_end",
    "object_spawn", "grab", "release", "placed_correct", "placed_incorrect", "object_reset",
    "marker_shown", "marker_reached", "input_mode_switch",
    "agent_request", "agent_place", "piece_placed",
    "immersion_applied", "clock_sync", "app_paused", "app_resumed",
    "operator_command", "trial_marked_bad", "questionnaire_item",
)

_COMMON = ["t_unity", "t_utc_ms", "frame", "phase", "condition_id", "task_id", "input_mode"]

JOINTS = (
    "wrist", "palm",
    "thumb_metacarpal", "thumb_proximal", "thumb_distal", "thumb_tip",
    "index_metacarpal", "index_proximal", "index_intermediate", "index_distal", "index_tip",
    "middle_metacarpal", "middle_proximal", "middle_intermediate", "middle_distal", "middle_tip",
    "ring_metacarpal", "ring_proximal", "ring_intermediate", "ring_distal", "ring_tip",
    "little_metacarpal", "little_proximal", "little_intermediate", "little_distal", "little_tip",
)
JOINT_FIELDS = ("px", "py", "pz", "rx", "ry", "rz", "rw", "radius", "valid")

HANDS_FIXED = [
    "hand", "is_tracked", "aim_valid", "pinch_strength",
    "palm_vel_x", "palm_vel_y", "palm_vel_z", "palm_speed", "palm_ang_speed", "vel_source",
]

HEADERS: dict[str, list[str]] = {
    "head.csv": _COMMON + [
        "pos_x", "pos_y", "pos_z", "rot_x", "rot_y", "rot_z", "rot_w",
        "yaw", "pitch", "roll", "vel_x", "vel_y", "vel_z", "speed",
        "angvel_x", "angvel_y", "angvel_z", "ang_speed", "tracked",
    ],
    "controllers.csv": _COMMON + [
        "hand", "pos_x", "pos_y", "pos_z", "rot_x", "rot_y", "rot_z", "rot_w",
        "vel_x", "vel_y", "vel_z", "speed", "angvel_x", "angvel_y", "angvel_z", "ang_speed",
        "vel_source", "trigger", "grip", "primary_btn", "secondary_btn",
        "stick_x", "stick_y", "tracked",
    ],
    "gaze.csv": _COMMON + [
        "head_gaze_origin_x", "head_gaze_origin_y", "head_gaze_origin_z",
        "head_gaze_dir_x", "head_gaze_dir_y", "head_gaze_dir_z",
        "hit_object_id", "hit_category", "hit_x", "hit_y", "hit_z", "hit_distance", "dwell_ms",
        "eye_gaze_available", "eye_gaze_dir_x", "eye_gaze_dir_y", "eye_gaze_dir_z",
    ],
    "hands.csv": _COMMON + HANDS_FIXED + [f"{j}_{f}" for j in JOINTS for f in JOINT_FIELDS],
    "events.csv": _COMMON + ["event", "object_id", "action_source", "delegation_permission", "details_json"],
    "questionnaire.csv": ["t_unity", "t_utc_ms", "condition_id", "item_id", "response", "response_time_ms"],
}

CSV_FILES = tuple(HEADERS)

META_KEYS = (
    "participant_id", "session_id", "session_number", "session_kind", "operator_id", "device_id",
    "device_model", "device_serial_hash", "condition_order", "input_order", "collab_order",
    "agent_continuation_enabled", "short_instructions", "app_version", "unity_version",
    "openxr_runtime", "xri_version", "refresh_rate_hz", "time_base", "utc_anchor_ms",
    "task_config", "started_utc", "ended_utc", "eye_tracking_available", "hand_tracking_available",
)

MANIFEST_FORMAT = "tether-v1"
