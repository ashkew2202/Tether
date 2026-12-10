// Owns one recording session on the headset:
//   <persistentDataPath>/sessions/<session_uid>/{meta.json, head.csv, controllers.csv, gaze.csv,
//   hands.csv, events.csv, questionnaire.csv, manifest.json (clean end only)}
// Every rendered frame is logged by the registered samplers; nothing is ever overwritten.
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Tether.Data
{
    public interface ITetherSampler
    {
        /// <summary>Called once per rendered frame while recording, after XR poses are updated.</summary>
        void Sample(SessionRecorder rec, double t);
    }

    [Serializable]
    public class EventRecord
    {
        public double t_unity;
        public long t_utc_ms;
        public long frame;
        public string phase, condition_id, task_id, input_mode;
        public string @event, object_id, action_source, delegation_permission, details_json;
    }

    [DefaultExecutionOrder(10000)] // after interaction/animation so poses are final for the frame
    public class SessionRecorder : MonoBehaviour
    {
        public static SessionRecorder Instance { get; private set; }

        public const double ClockSyncPeriodS = 10.0;
        public const double LiveSamplePeriodS = 0.05; // 20 Hz downsample for the monitor

        [Tooltip("On app quit: write the manifest (clean end) instead of leaving the session incomplete.")]
        public bool endCleanlyOnQuit;

        public bool Recording { get; private set; }
        public string SessionUid { get; private set; }
        public string SessionDir { get; private set; }
        public long LostFrames { get; private set; }
        public float TrackingLostPct => SessionContext.Frame > 0 ? 100f * LostFrames / SessionContext.Frame : 0f;
        public float Fps { get; private set; }

        /// <summary>(file, n, total bytes, hash). Raised on a background thread.</summary>
        public event CsvStreamWriter.ChainHandler ChainBlock;
        public event Action<EventRecord> EventLogged;
        /// <summary>Raised at ~20 Hz on the main thread; read the samplers' Last* fields.</summary>
        public event Action<SessionRecorder> LiveSampleTick;
        public event Action<string> SessionClosed; // manifest JSON

        // the samplers report what they saw this frame (for tracking-loss and status)
        [NonSerialized] public bool HeadTracked, LeftControllerTracked, RightControllerTracked, LeftHandTracked, RightHandTracked;

        readonly Dictionary<string, CsvStreamWriter> _w = new();
        readonly List<ITetherSampler> _samplers = new();
        Dictionary<string, object> _meta;
        double _nextSync, _nextLive, _lastT;

        public CsvStreamWriter this[string file] => _w.TryGetValue(file, out var w) ? w : null;

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(this); return; }
            Instance = this;
        }

        public void Register(ITetherSampler s) { if (!_samplers.Contains(s)) _samplers.Add(s); }
        public void Unregister(ITetherSampler s) => _samplers.Remove(s);

        /// <summary>Start recording. <paramref name="meta"/> holds the meta.json keys known so far (operator's subset).</summary>
        public string Begin(Dictionary<string, object> meta, string rootDir = null)
        {
            if (Recording) throw new InvalidOperationException("A session is already recording.");
            SessionUid = Guid.NewGuid().ToString("N");
            rootDir ??= Path.Combine(Application.persistentDataPath, "sessions");
            SessionDir = Path.Combine(rootDir, SessionUid);
            if (Directory.Exists(SessionDir)) throw new IOException("Session folder already exists: " + SessionDir);
            Directory.CreateDirectory(SessionDir);

            double t = Time.realtimeSinceStartupAsDouble;
            SessionContext.Reset();
            SessionContext.Anchor(t, DateTime.UtcNow);
            SessionContext.TUnity = t;
            LostFrames = 0;
            _nextSync = t;
            _nextLive = t;
            _lastT = t;

            _meta = new Dictionary<string, object>(meta ?? new Dictionary<string, object>())
            {
                ["session_uid"] = SessionUid,
                ["device_model"] = SystemInfo.deviceModel,
                ["device_serial_hash"] = ShortHash(SystemInfo.deviceUniqueIdentifier),
                ["app_version"] = Application.version,
                ["unity_version"] = Application.unityVersion,
                ["refresh_rate_hz"] = RefreshRate(),
                ["time_base"] = "Time.realtimeSinceStartupAsDouble",
                ["utc_anchor_ms"] = SessionContext.UtcAnchorMs,
                ["started_utc"] = DateTime.UtcNow.ToString("o"),
                ["ended_utc"] = null,
                ["eye_tracking_available"] = false,
            };
            WriteMeta();

            foreach (var file in Schema.Files)
                _w[file] = new CsvStreamWriter(Path.Combine(SessionDir, file), Schema.HeaderLine(file),
                    (f, n, b, h) => ChainBlock?.Invoke(f, n, b, h));
            Recording = true;
            Debug.Log($"[Tether] recording {SessionUid} -> {SessionDir}");
            return SessionUid;
        }

        public void SetMeta(string key, object value)
        {
            if (_meta == null) return;
            _meta[key] = value;
            WriteMeta();
        }

        void WriteMeta() => File.WriteAllText(Path.Combine(SessionDir, "meta.json"), Json.Write(_meta, true));

        void LateUpdate()
        {
            if (!Recording) return;
            double t = Time.realtimeSinceStartupAsDouble;
            double dt = t - _lastT;
            _lastT = t;
            if (dt > 0) Fps = Mathf.Lerp(Fps <= 0 ? 72f : Fps, (float)(1.0 / dt), 0.05f);
            SessionContext.Frame++;
            SessionContext.TUnity = t;

            foreach (var s in _samplers)
            {
                try { s.Sample(this, t); }
                catch (Exception e) { Debug.LogException(e); }
            }

            bool hands = SessionContext.InputMode == "hands";
            bool lost = !HeadTracked || (hands ? !(LeftHandTracked && RightHandTracked)
                                               : !(LeftControllerTracked && RightControllerTracked));
            if (lost) LostFrames++;

            if (t >= _nextSync)
            {
                _nextSync = t + ClockSyncPeriodS;
                LogEvent("clock_sync", "", "system", "none", Json.Write(Json.Obj(("utc_ms", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))));
            }
            if (t >= _nextLive)
            {
                _nextLive = t + LiveSamplePeriodS;
                LiveSampleTick?.Invoke(this);
            }
        }

        public void Write(string file, string row, double t) => this[file]?.Append(row, t);

        public void LogEvent(string evt, string objectId, string source, string permission = "none", string detailsJson = "{}")
        {
            if (!Recording) return;
            double t = Time.realtimeSinceStartupAsDouble;
            Write("events.csv", Rows.Event(SessionContext.Common(t), evt, objectId, source, permission, detailsJson), t);
            EventLogged?.Invoke(new EventRecord
            {
                t_unity = Math.Round(t, 5), t_utc_ms = SessionContext.TUtcMs(t), frame = SessionContext.Frame,
                phase = SessionContext.Phase, condition_id = SessionContext.ConditionId, task_id = SessionContext.TaskId,
                input_mode = SessionContext.InputMode, @event = evt, object_id = objectId ?? "", action_source = source,
                delegation_permission = permission ?? "none", details_json = string.IsNullOrEmpty(detailsJson) ? "{}" : detailsJson,
            });
        }

        public void LogQuestionnaire(string itemId, string response, long responseTimeMs)
        {
            if (!Recording) return;
            double t = Time.realtimeSinceStartupAsDouble;
            Write("questionnaire.csv", Rows.Questionnaire(t, SessionContext.TUtcMs(t), SessionContext.ConditionId, itemId, response, responseTimeMs), t);
        }

        void OnApplicationPause(bool paused)
        {
            if (!Recording) return;
            LogEvent(paused ? "app_paused" : "app_resumed", "", "system");
            if (paused) foreach (var w in _w.Values) w.Flush(); // the app may be killed while paused
        }

        /// <summary>Clean end: close every stream, write manifest.json, return it.</summary>
        public string End()
        {
            if (!Recording) return null;
            Recording = false;
            var files = new Dictionary<string, object>();
            foreach (var kv in _w)
            {
                var s = kv.Value.Close();
                files[kv.Key] = Json.Obj(("rows", s.Rows), ("bytes", s.Bytes), ("sha256", s.Sha256),
                    ("chain_blocks", s.ChainBlocks), ("chain_final", s.ChainFinal),
                    ("first_t_unity", s.FirstT.HasValue ? Math.Round(s.FirstT.Value, 5) : (object)null),
                    ("last_t_unity", s.LastT.HasValue ? Math.Round(s.LastT.Value, 5) : (object)null));
            }
            _w.Clear();
            _meta["ended_utc"] = DateTime.UtcNow.ToString("o");
            WriteMeta();
            var manifest = Json.Write(Json.Obj(("format", Schema.Format), ("session_uid", SessionUid), ("closed", true), ("files", files)), true);
            File.WriteAllText(Path.Combine(SessionDir, "manifest.json"), manifest);
            Debug.Log($"[Tether] session {SessionUid} closed");
            SessionClosed?.Invoke(manifest);
            return manifest;
        }

        void OnApplicationQuit()
        {
            if (!Recording) return;
            if (endCleanlyOnQuit) { LogEvent("phase_end", "", "system"); End(); return; }
            // not a clean end: keep every flushed block, but no manifest (the verifier marks it incomplete)
            Recording = false;
            foreach (var w in _w.Values) w.Close();
            _w.Clear();
        }

        static int RefreshRate()
        {
            var r = Screen.currentResolution.refreshRateRatio.value;
            return r > 0 ? (int)Math.Round(r) : 0;
        }

        static string ShortHash(string s)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            return HashChain.ToHex(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(s ?? ""))).Substring(0, 16);
        }
    }
}
