// Test-scene only: stands in for the session flow so the data core and monitor link can be checked
// end to end. With a monitor link it waits for the operator's start_session (dashboard) and obeys
// pause / resume / end; without one, or with -tetherRecordSeconds, it records a P900 dry run at once.
// Command line:
//   -tetherRecordSeconds N   start at launch, end after N seconds and quit (unattended check)
//   -tetherSessionsDir PATH  write sessions there instead of persistentDataPath/sessions
using System;
using System.Collections.Generic;
using Tether.Data;
using Tether.Net;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace Tether.XRTest
{
    public class TetherRecordingDemo : MonoBehaviour
    {
        public SessionRecorder recorder;
        public MonitorLink link;

        double _stopAt = double.PositiveInfinity;
        bool _endRequested, _paused;
        string _dir;
        readonly List<string> _cubes = new();

        public string Status
        {
            get
            {
                string rec = recorder && recorder.Recording
                    ? $"REC {SessionContext.Frame} frames, lost {recorder.TrackingLostPct:0.0}%{(_paused ? " (paused)" : "")}"
                    : "waiting for the operator";
                if (!link) return rec;
                string net = link.State switch
                {
                    LinkState.Connected => $"monitor connected, code {link.PairCode}",
                    LinkState.Connecting => $"connecting to {link.MonitorHost}",
                    LinkState.Rejected => "monitor refused: " + link.LastError,
                    _ => "looking for the monitor",
                };
                return rec + "\nMonitor      " + net;
            }
        }

        void Start()
        {
            if (!recorder) recorder = FindFirstObjectByType<SessionRecorder>();
            if (!link) link = FindFirstObjectByType<MonitorLink>();
            recorder.endCleanlyOnQuit = true;
            _dir = Arg("-tetherSessionsDir");

            int i = 0;
            foreach (var g in FindObjectsByType<XRGrabInteractable>(FindObjectsSortMode.InstanceID))
            {
                string id = "cube_" + (++i);
                _cubes.Add(id);
                var gt = g.GetComponent<GazeTarget>() ?? g.gameObject.AddComponent<GazeTarget>();
                gt.objectId = id;
                gt.category = "object";
                g.selectEntered.AddListener(e => recorder.LogEvent("grab", id, "human", "none",
                    Json.Write(Json.Obj(("interactor", e.interactorObject.transform.name)))));
                g.selectExited.AddListener(e => recorder.LogEvent("release", id, "human"));
            }

            bool unattended = double.TryParse(Arg("-tetherRecordSeconds"), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var secs);
            if (link) link.CommandHandler = OnCommand;
            if (unattended || !link)
            {
                if (unattended) _stopAt = Time.realtimeSinceStartupAsDouble + secs;
                Begin(new Dictionary<string, object>
                {
                    ["participant_id"] = "P900", ["session_id"] = "S01", ["session_number"] = 1,
                    ["session_kind"] = "enrolment", ["operator_id"] = "OP01",
                    ["device_id"] = link ? link.DeviceId : "xr-test",
                    ["condition_order"] = "HL", ["input_order"] = "CH", ["collab_order"] = new string[0],
                    ["agent_continuation_enabled"] = false, ["short_instructions"] = false,
                });
            }
        }

        void Begin(Dictionary<string, object> meta)
        {
            meta["openxr_runtime"] = UnityEngine.XR.XRSettings.loadedDeviceName;
            meta["xri_version"] = "3.7.0";
            meta["task_config"] = new Dictionary<string, object> { ["scene"] = "XRTest" };
            meta["hand_tracking_available"] = true;
            recorder.Begin(meta, string.IsNullOrEmpty(_dir) ? null : _dir);
            _paused = false;
            SessionContext.Phase = "practice";
            SessionContext.TaskId = "practice";
            recorder.LogEvent("phase_start", "", "system");
            foreach (var id in _cubes) recorder.LogEvent("object_spawn", id, "system");
        }

        string OnCommand(WireCommand c)
        {
            switch (c.type)
            {
                case "start_session":
                    if (recorder.Recording) return "A session is already recording on the headset.";
                    Begin(c.Meta());
                    return null;
                case "end_session":
                    if (!recorder.Recording) return "No session is recording.";
                    _endRequested = true; // next frame, so the ack goes out before session_closed
                    return null;
                case "pause":
                case "resume":
                    if (!recorder.Recording) return "No session is recording.";
                    bool want = c.type == "pause";
                    if (_paused == want) return want ? "Already paused." : "Not paused.";
                    _paused = want;
                    return null;
                default:
                    return recorder.Recording ? null : "No session is recording.";
            }
        }

        void Update()
        {
            if (recorder.Recording)
            {
                // hand tracking switches input mode automatically in this scene
                string mode = recorder.LeftHandTracked || recorder.RightHandTracked ? "hands" : "controllers";
                if (mode != SessionContext.InputMode)
                {
                    recorder.LogEvent("input_mode_switch", "", "human", "none", Json.Write(Json.Obj(("to", mode))));
                    SessionContext.InputMode = mode;
                }
            }
            bool timeUp = Time.realtimeSinceStartupAsDouble >= _stopAt;
            if ((timeUp || _endRequested) && recorder.Recording)
            {
                _endRequested = false;
                recorder.LogEvent("phase_end", "", "system");
                SessionContext.Phase = "end";
                recorder.End();
                SessionContext.Phase = "waiting";
                SessionContext.TaskId = "none";
            }
            if (timeUp)
            {
                _stopAt = double.PositiveInfinity;
                Application.Quit();
            }
        }

        static string Arg(string name)
        {
            var a = Environment.GetCommandLineArgs();
            for (int i = 0; i < a.Length - 1; i++) if (a[i] == name) return a[i + 1];
            return null;
        }
    }
}
