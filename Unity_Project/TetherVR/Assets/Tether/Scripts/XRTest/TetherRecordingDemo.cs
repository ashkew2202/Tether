// Test-scene only: records a dry-run session (P900 / S01 / OP01) from launch so the data core can be
// checked end to end. Command line:
//   -tetherRecordSeconds N   end the session after N seconds and quit (unattended check)
//   -tetherSessionsDir PATH  write sessions there instead of persistentDataPath/sessions
using System;
using System.Collections.Generic;
using Tether.Data;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace Tether.XRTest
{
    public class TetherRecordingDemo : MonoBehaviour
    {
        public SessionRecorder recorder;
        double _stopAt = double.PositiveInfinity;

        public string Status => recorder && recorder.Recording
            ? $"REC  {recorder.SessionUid.Substring(0, 8)}  {SessionContext.Frame} frames  lost {recorder.TrackingLostPct:0.0}%"
            : "not recording";

        void Start()
        {
            if (!recorder) recorder = FindFirstObjectByType<SessionRecorder>();
            recorder.endCleanlyOnQuit = true;
            string dir = Arg("-tetherSessionsDir");
            if (double.TryParse(Arg("-tetherRecordSeconds"), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var secs))
                _stopAt = Time.realtimeSinceStartupAsDouble + secs;

            recorder.Begin(new Dictionary<string, object>
            {
                ["participant_id"] = "P900", ["session_id"] = "S01", ["session_number"] = 1,
                ["session_kind"] = "enrolment", ["operator_id"] = "OP01", ["device_id"] = "xr-test",
                ["condition_order"] = "HL", ["input_order"] = "CH", ["collab_order"] = new string[0],
                ["agent_continuation_enabled"] = false, ["short_instructions"] = false,
                ["openxr_runtime"] = UnityEngine.XR.XRSettings.loadedDeviceName,
                ["xri_version"] = "3.7.0", ["task_config"] = new Dictionary<string, object> { ["scene"] = "XRTest" },
                ["hand_tracking_available"] = true,
            }, string.IsNullOrEmpty(dir) ? null : dir);

            SessionContext.Phase = "practice";
            SessionContext.TaskId = "practice";
            recorder.LogEvent("phase_start", "", "system");

            int i = 0;
            foreach (var g in FindObjectsByType<XRGrabInteractable>(FindObjectsSortMode.InstanceID))
            {
                string id = "cube_" + (++i);
                var gt = g.GetComponent<GazeTarget>() ?? g.gameObject.AddComponent<GazeTarget>();
                gt.objectId = id;
                gt.category = "object";
                recorder.LogEvent("object_spawn", id, "system");
                g.selectEntered.AddListener(e => recorder.LogEvent("grab", id, "human", "none",
                    Json.Write(Json.Obj(("interactor", e.interactorObject.transform.name)))));
                g.selectExited.AddListener(e => recorder.LogEvent("release", id, "human"));
            }
        }

        void Update()
        {
            // hand tracking switches input mode automatically in this scene
            if (recorder.Recording)
            {
                string mode = recorder.LeftHandTracked || recorder.RightHandTracked ? "hands" : "controllers";
                if (mode != SessionContext.InputMode)
                {
                    recorder.LogEvent("input_mode_switch", "", "human", "none", Json.Write(Json.Obj(("to", mode))));
                    SessionContext.InputMode = mode;
                }
            }
            if (Time.realtimeSinceStartupAsDouble >= _stopAt)
            {
                _stopAt = double.PositiveInfinity;
                recorder.LogEvent("phase_end", "", "system");
                recorder.End();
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
