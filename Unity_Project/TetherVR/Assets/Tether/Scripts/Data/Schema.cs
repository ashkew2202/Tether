// Mirrors Monitor/tether_monitor/schema.py (the shared contracts). Keep both in step.
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Tether.Data
{
    public static class Schema
    {
        public const string Format = "tether-v1";

        public static readonly string[] Phases = { "waiting", "instructions", "practice", "task", "break", "questionnaire", "end" };
        public static readonly string[] ConditionIds = { "high", "low", "none" };
        public static readonly string[] TaskIds =
        {
            "none", "practice", "manipulation", "navigation",
            "collab_human_only", "collab_human_plus_agent", "collab_agent_continuation",
        };
        public static readonly string[] ActionSources = { "human", "agent", "operator", "system" };
        public static readonly string[] InputModes = { "controllers", "hands" };
        public static readonly string[] DelegationPermissions = { "none", "place_piece", "continue_alone" };

        public static readonly string[] Events =
        {
            "phase_start", "phase_end", "task_start", "task_end", "task_skipped",
            "practice_start", "practice_end",
            "object_spawn", "grab", "release", "placed_correct", "placed_incorrect", "object_reset",
            "marker_shown", "marker_reached", "input_mode_switch",
            "agent_request", "agent_place", "piece_placed",
            "immersion_applied", "clock_sync", "app_paused", "app_resumed",
            "operator_command", "trial_marked_bad", "questionnaire_item",
        };

        static readonly string[] Common = { "t_unity", "t_utc_ms", "frame", "phase", "condition_id", "task_id", "input_mode" };

        public static readonly string[] Joints =
        {
            "wrist", "palm",
            "thumb_metacarpal", "thumb_proximal", "thumb_distal", "thumb_tip",
            "index_metacarpal", "index_proximal", "index_intermediate", "index_distal", "index_tip",
            "middle_metacarpal", "middle_proximal", "middle_intermediate", "middle_distal", "middle_tip",
            "ring_metacarpal", "ring_proximal", "ring_intermediate", "ring_distal", "ring_tip",
            "little_metacarpal", "little_proximal", "little_intermediate", "little_distal", "little_tip",
        };
        public static readonly string[] JointFields = { "px", "py", "pz", "rx", "ry", "rz", "rw", "radius", "valid" };

        static readonly string[] HandsFixed =
        {
            "hand", "is_tracked", "aim_valid", "pinch_strength",
            "palm_vel_x", "palm_vel_y", "palm_vel_z", "palm_speed", "palm_ang_speed", "vel_source",
        };

        public static readonly Dictionary<string, string[]> Headers = new()
        {
            ["head.csv"] = Common.Concat(new[]
            {
                "pos_x", "pos_y", "pos_z", "rot_x", "rot_y", "rot_z", "rot_w",
                "yaw", "pitch", "roll", "vel_x", "vel_y", "vel_z", "speed",
                "angvel_x", "angvel_y", "angvel_z", "ang_speed", "tracked",
            }).ToArray(),
            ["controllers.csv"] = Common.Concat(new[]
            {
                "hand", "pos_x", "pos_y", "pos_z", "rot_x", "rot_y", "rot_z", "rot_w",
                "vel_x", "vel_y", "vel_z", "speed", "angvel_x", "angvel_y", "angvel_z", "ang_speed",
                "vel_source", "trigger", "grip", "primary_btn", "secondary_btn",
                "stick_x", "stick_y", "tracked",
            }).ToArray(),
            ["gaze.csv"] = Common.Concat(new[]
            {
                "head_gaze_origin_x", "head_gaze_origin_y", "head_gaze_origin_z",
                "head_gaze_dir_x", "head_gaze_dir_y", "head_gaze_dir_z",
                "hit_object_id", "hit_category", "hit_x", "hit_y", "hit_z", "hit_distance", "dwell_ms",
                "eye_gaze_available", "eye_gaze_dir_x", "eye_gaze_dir_y", "eye_gaze_dir_z",
            }).ToArray(),
            ["hands.csv"] = Common.Concat(HandsFixed)
                .Concat(Joints.SelectMany(j => JointFields.Select(f => $"{j}_{f}"))).ToArray(),
            ["events.csv"] = Common.Concat(new[] { "event", "object_id", "action_source", "delegation_permission", "details_json" }).ToArray(),
            ["questionnaire.csv"] = new[] { "t_unity", "t_utc_ms", "condition_id", "item_id", "response", "response_time_ms" },
        };

        public static string HeaderLine(string file) => string.Join(",", Headers[file]);
        public static IEnumerable<string> Files => Headers.Keys;
    }

    /// <summary>Invariant-culture formatting and CSV quoting identical to Python's csv module (minimal quoting).</summary>
    public static class Csv
    {
        public static string F5(double v) => double.IsNaN(v) || double.IsInfinity(v) ? "" : v.ToString("F5", CultureInfo.InvariantCulture);
        public static string F5(float v) => F5((double)v);
        public static string I(long v) => v.ToString(CultureInfo.InvariantCulture);
        public static string B(bool v) => v ? "1" : "0";

        public static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0) return s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        public static void AppendVec(StringBuilder sb, UnityEngine.Vector3 v)
        {
            sb.Append(',').Append(F5(v.x)).Append(',').Append(F5(v.y)).Append(',').Append(F5(v.z));
        }

        public static void AppendQuat(StringBuilder sb, UnityEngine.Quaternion q)
        {
            sb.Append(',').Append(F5(q.x)).Append(',').Append(F5(q.y)).Append(',').Append(F5(q.z)).Append(',').Append(F5(q.w));
        }

        public static void AppendEmpty(StringBuilder sb, int n)
        {
            for (int i = 0; i < n; i++) sb.Append(',');
        }
    }
}
