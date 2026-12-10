// Wire protocol (shared contracts): newline-delimited UTF-8 JSON over TCP 47000, beacon on UDP 47001.
// Mirrors Monitor/tether_monitor/protocol.py. Builders are pure so EditMode tests can check them.
using System;
using System.Collections.Generic;
using Tether.Data;
using UnityEngine;

namespace Tether.Net
{
    /// <summary>Any message from the monitor (beacon or command). Unknown keys are ignored.</summary>
    [Serializable]
    public class WireCommand
    {
        public string type;
        // beacon
        public string host;
        public int port;
        public string pair;
        // start_session (meta subset chosen by the operator)
        public string participant_id, session_id, session_kind, operator_id, device_id;
        public int session_number;
        public string condition_order, input_order;
        public string[] collab_order;
        public bool agent_continuation_enabled, short_instructions;
        public string date;
        // mark_trial_bad
        public string reason;
        // error
        public string message;

        public static readonly string[] Commands = { "start_session", "pause", "resume", "skip_task", "mark_trial_bad", "end_session" };
        public bool IsCommand => Array.IndexOf(Commands, type) >= 0;

        /// <summary>The meta.json keys carried by start_session.</summary>
        public Dictionary<string, object> Meta() => new()
        {
            ["participant_id"] = participant_id, ["session_id"] = session_id, ["session_number"] = session_number,
            ["session_kind"] = session_kind, ["operator_id"] = operator_id, ["device_id"] = device_id,
            ["condition_order"] = condition_order, ["input_order"] = input_order,
            ["collab_order"] = collab_order ?? new string[0],
            ["agent_continuation_enabled"] = agent_continuation_enabled, ["short_instructions"] = short_instructions,
        };
    }

    public static class WireMessages
    {
        public static WireCommand Parse(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return null;
            try
            {
                var c = JsonUtility.FromJson<WireCommand>(line);
                return c != null && !string.IsNullOrEmpty(c.type) ? c : null;
            }
            catch (ArgumentException) { return null; }
        }

        static string Line(Dictionary<string, object> o) => Json.Write(o) + "\n";

        public static string Hello(string deviceId, string model, string appVersion, string pair)
            => Line(Json.Obj(("type", "hello"), ("device_id", deviceId), ("device_model", model),
                ("app_version", appVersion), ("pair", pair)));

        public static string Ack(string cmd, bool ok, string message)
            => Line(Json.Obj(("type", "ack"), ("cmd", cmd), ("ok", ok), ("message", message ?? "")));

        public static string Error(string message) => Line(Json.Obj(("type", "error"), ("message", message)));

        public static string Status(string phase, string conditionId, string taskId, string inputMode, bool leftHand,
                                    bool rightHand, float progress, float fps, float lostPct, string sessionUid)
            => Line(Json.Obj(("type", "status"), ("phase", phase), ("condition_id", conditionId), ("task_id", taskId),
                ("input_mode", inputMode), ("hands_tracked", Json.Obj(("left", leftHand), ("right", rightHand))),
                ("progress", R(progress, 4)), ("fps", R(fps, 1)), ("tracking_lost_pct", R(lostPct, 2)),
                ("session_uid", sessionUid ?? "")));

        public static string Chain(string file, int n, long bytes, string hash)
            => Line(Json.Obj(("type", "chain"), ("file", file), ("n", n), ("bytes", bytes), ("hash", hash)));

        public static string SessionClosed(string uid, string manifestJson)
            => Line(Json.Obj(("type", "session_closed"), ("session_uid", uid), ("manifest", new RawJson(OneLine(manifestJson)))));

        /// <summary>Raw newlines in JSON only ever sit between tokens (inside strings they are escaped).</summary>
        static string OneLine(string json) => json?.Replace("\r", "").Replace("\n", "");

        public static string Event(EventRecord e)
            => Line(Json.Obj(("type", "event"), ("t_unity", e.t_unity), ("t_utc_ms", e.t_utc_ms), ("frame", e.frame),
                ("phase", e.phase), ("condition_id", e.condition_id), ("task_id", e.task_id), ("input_mode", e.input_mode),
                ("event", e.@event), ("object_id", e.object_id ?? ""), ("action_source", e.action_source),
                ("delegation_permission", e.delegation_permission ?? "none"), ("details_json", e.details_json ?? "{}")));

        public static string Sample(double t, PoseSample head, ControllerSample left, ControllerSample right,
                                    GazeSample gaze, HandSample lh, HandSample rh)
            => Line(Json.Obj(("type", "sample"), ("t", Math.Round(t, 5)),
                ("head", Json.Obj(("p", V(head.Position)), ("r", Q(head.Rotation)),
                    ("speed", R(head.Velocity.magnitude, 4)), ("ang_speed", R(head.AngularVelocityDeg.magnitude, 3)))),
                ("left", Dev(left)), ("right", Dev(right)),
                ("gaze", Json.Obj(("o", V(gaze.Origin)), ("d", V(gaze.Direction)),
                    ("hit", string.IsNullOrEmpty(gaze.HitObjectId) ? null : gaze.HitObjectId),
                    ("dist", gaze.Distance.HasValue ? R(gaze.Distance.Value, 3) : (object)null))),
                ("hands", Json.Obj(("left", Hand(lh)), ("right", Hand(rh))))));

        static Dictionary<string, object> Dev(ControllerSample c) => c.Pose.Tracked
            ? Json.Obj(("tracked", true), ("p", V(c.Pose.Position)), ("r", Q(c.Pose.Rotation)), ("speed", R(c.Pose.Velocity.magnitude, 4)))
            : Json.Obj(("tracked", false), ("p", null), ("r", null), ("speed", null));

        static Dictionary<string, object> Hand(HandSample h)
        {
            bool palm = h.Tracked && h.Joints != null && h.Joints.Length > 1 && h.Joints[1].Valid;
            return Json.Obj(("tracked", h.Tracked), ("palm", palm ? V(h.Joints[1].Position) : null),
                ("pinch", h.Tracked && h.Pinch.HasValue ? R(h.Pinch.Value, 3) : (object)null));
        }

        static double R(double v, int d) => Math.Round(v, d);
        static double[] V(Vector3 v) => new[] { R(v.x, 4), R(v.y, 4), R(v.z, 4) };
        static double[] Q(Quaternion q) => new[] { R(q.x, 4), R(q.y, 4), R(q.z, 4), R(q.w, 4) };
    }

    /// <summary>
    /// Outgoing queue, bounded. When full, the oldest droppable line (sample/status) goes first;
    /// chain/event/ack/session_closed lines are never dropped, so they are resent after a reconnect.
    /// Thread-safe.
    /// </summary>
    public sealed class OutQueue
    {
        readonly LinkedList<(string line, bool droppable)> _q = new();
        readonly object _lock = new();
        public int Capacity { get; }
        public long Dropped { get; private set; }

        public OutQueue(int capacity = 2000) { Capacity = Math.Max(1, capacity); }

        public int Count { get { lock (_lock) return _q.Count; } }

        public static bool IsDroppable(string line)
            => line.StartsWith("{\"type\":\"sample\"", StringComparison.Ordinal)
               || line.StartsWith("{\"type\":\"status\"", StringComparison.Ordinal);

        public void Enqueue(string line) => Enqueue(line, IsDroppable(line));

        public void Enqueue(string line, bool droppable)
        {
            lock (_lock)
            {
                while (_q.Count >= Capacity)
                {
                    var node = _q.First;
                    while (node != null && !node.Value.droppable) node = node.Next;
                    if (node == null) break; // only must-keep lines: grow rather than lose them
                    _q.Remove(node);
                    Dropped++;
                }
                if (droppable && _q.Count >= Capacity) { Dropped++; return; }
                _q.AddLast((line, droppable));
            }
        }

        public bool TryDequeue(out string line)
        {
            lock (_lock)
            {
                if (_q.Count == 0) { line = null; return false; }
                line = _q.First.Value.line;
                _q.RemoveFirst();
                return true;
            }
        }

        /// <summary>Put a line back at the front (its send failed).</summary>
        public void PushFront(string line)
        {
            lock (_lock) _q.AddFirst((line, IsDroppable(line)));
        }

        public List<string> Snapshot() { lock (_lock) { var l = new List<string>(); foreach (var x in _q) l.Add(x.line); return l; } }
    }
}
