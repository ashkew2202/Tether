// Runs a session in the headset: waits for the operator's start_session (monitor), starts the
// recorder, walks SessionFlowMachine and shows each step on the participant's panels. Operator
// commands (pause / resume / skip / mark bad / end) come from MonitorLink.
//
// Activities (Task 12) plug in through BeginActivity / EndActivity; until one handles a step, the
// panel shows a "Done (test)" button so the flow can be walked through.
//
// Command line (testing): -tetherFlowTest   start a P900 session at launch, no monitor needed, and
//                                           play the participant automatically (buttons, answers, tracking)
//                         -tetherBreakS N   override the minimum break
//                         -tetherTaskS N    flow test: seconds per activity before it counts as done
//                         -tetherQuitAtEnd  quit once the session has closed
using System;
using System.Collections.Generic;
using System.Globalization;
using Tether.Data;
using Tether.Net;
using Tether.UI;
using UnityEngine;

namespace Tether.Flow
{
    public class SessionFlow : MonoBehaviour, IFlowLog
    {
        public SessionRecorder recorder;
        public MonitorLink link;
        public TaskConfig taskConfig;
        public InstructionPanel instructions;
        public QuestionnairePanel questionnaire;
        public WaitingRoomPanel waitingRoom;

        /// <summary>Start the activity for a practice/task step; call CompleteActivity() when done. Return false if not handled.</summary>
        public Func<FlowStep, bool> BeginActivity;
        public Action<FlowStep> EndActivity;
        public event Action<string> ConditionApplied;
        /// <summary>Extra members for task_end details from the running activity.</summary>
        public Func<FlowStep, string> TaskEndExtra;
        /// <summary>details_json for immersion_applied (set by ImmersionManager).</summary>
        public Func<string, string> ImmersionDetails;

        public TaskConfigData Config => _cfg;
        public bool FlowTest => _flowTest;

        public SessionFlowMachine Machine { get; private set; }
        /// <summary>Activities freeze while the operator paused or the participant uses the wrong input.</summary>
        public bool Paused => Machine != null && (Machine.Paused || Machine.InputHold);

        TaskConfigData _cfg;
        Questionnaire _questions;
        bool _flowTest, _quitAtEnd;
        float _testTaskS = 2f, _autoAt = -1;
        string _sessionsDir;
        bool _closing, _activityHandled;

        void Awake()
        {
            if (!recorder) recorder = FindFirstObjectByType<SessionRecorder>();
            if (!link) link = FindFirstObjectByType<MonitorLink>();
            recorder.endCleanlyOnQuit = true;
            Strings.Load("en");
            _questions = Questionnaire.Load();
            _cfg = JsonUtility.FromJson<TaskConfigData>(JsonUtility.ToJson(taskConfig ? taskConfig.data : new TaskConfigData()));

            _flowTest = HasArg("-tetherFlowTest");
            _quitAtEnd = HasArg("-tetherQuitAtEnd");
            _sessionsDir = Arg("-tetherSessionsDir");
            if (float.TryParse(Arg("-tetherBreakS"), NumberStyles.Float, CultureInfo.InvariantCulture, out var b)) _cfg.breakMinS = b;
            else if (_flowTest) _cfg.breakMinS = 2;
            if (float.TryParse(Arg("-tetherTaskS"), NumberStyles.Float, CultureInfo.InvariantCulture, out var ts)) _testTaskS = ts;
        }

        void Start()
        {
            if (link)
            {
                link.CommandHandler = OnCommand;
                link.Progress = () => Machine?.Progress ?? 0f;
            }
            ShowWaiting();
            if (_flowTest)
            {
                Speech.Enabled = false;
                StartSession(new Dictionary<string, object>
                {
                    ["participant_id"] = "P900", ["session_id"] = "S01", ["session_number"] = 1, ["session_kind"] = "enrolment",
                    ["operator_id"] = "OP01", ["device_id"] = link ? link.DeviceId : "flow-test",
                    ["condition_order"] = "HL", ["input_order"] = "CH",
                    ["collab_order"] = new[] { "collab_human_only", "collab_human_plus_agent", "collab_agent_continuation" },
                    ["agent_continuation_enabled"] = true, ["short_instructions"] = false,
                });
            }
        }

        // ------------------------------------------------------------ operator commands
        string OnCommand(WireCommand c)
        {
            switch (c.type)
            {
                case "start_session":
                    if (recorder.Recording) return "A session is already running on the headset.";
                    try { StartSession(c.Meta()); }
                    catch (ArgumentException e) { return e.Message; }
                    return null;
                case "pause":
                case "resume":
                    if (Machine == null || Machine.Finished) return "No session is running.";
                    bool want = c.type == "pause";
                    if (Machine.Paused == want) return want ? "Already paused." : "Not paused.";
                    Machine.Paused = want;
                    instructions.SetFooter(want ? Strings.Get("paused") : "");
                    return null;
                case "skip_task":
                    if (Machine == null || Machine.Finished) return "No session is running.";
                    return Machine.SkipTask() ? null : "Nothing to skip right now.";
                case "end_session":
                    if (Machine == null || !recorder.Recording) return "No session is running.";
                    Machine.Abort();
                    return null;
                case "mark_trial_bad":
                    return recorder.Recording ? null : "No session is running.";
                default:
                    return "Unknown command.";
            }
        }

        /// <summary>Begin recording and the flow. Throws ArgumentException for a bad meta (refused to the operator).</summary>
        public void StartSession(Dictionary<string, object> meta)
        {
            var opts = new FlowOptions
            {
                ConditionOrder = meta.TryGetValue("condition_order", out var co) ? co as string : "HL",
                InputOrder = meta.TryGetValue("input_order", out var io) ? io as string : "CH",
                CollabOrder = meta.TryGetValue("collab_order", out var cl) ? cl as string[] : null,
                AgentContinuationEnabled = !meta.TryGetValue("agent_continuation_enabled", out var ag) || ag is true,
                ShortInstructions = meta.TryGetValue("short_instructions", out var si) && si is true,
            };
            var machine = new SessionFlowMachine(opts, _cfg, this); // validates before anything is recorded

            meta["task_config"] = _cfg.ToMeta();
            meta["openxr_runtime"] = UnityEngine.XR.XRSettings.loadedDeviceName;
            meta["xri_version"] = "3.7.0";
            meta["hand_tracking_available"] = true;
            recorder.Begin(meta, string.IsNullOrEmpty(_sessionsDir) ? null : _sessionsDir);

            Machine = machine;
            machine.TaskEndExtra = s => TaskEndExtra?.Invoke(s);
            machine.ImmersionDetails = c => ImmersionDetails?.Invoke(c);
            _closing = false;
            Machine.StepEntered += OnStepEntered;
            Machine.StepExited += OnStepExited;
            Machine.ConditionApplied += cond => ConditionApplied?.Invoke(cond);
            Machine.Completed += OnCompleted;
            Machine.InputHoldChanged += OnInputHold;
            waitingRoom?.Hide();
            Machine.Start();
        }

        // ------------------------------------------------------------ IFlowLog
        public void SetContext(string phase, string conditionId, string taskId, string inputMode)
        {
            SessionContext.Phase = phase;
            SessionContext.ConditionId = conditionId;
            SessionContext.TaskId = taskId;
            SessionContext.InputMode = inputMode;
        }

        public void Log(string evt, string objectId, string source, string permission, string detailsJson)
            => recorder.LogEvent(evt, objectId, source, permission, detailsJson);

        // ------------------------------------------------------------ steps -> panels
        void OnStepEntered(FlowStep s)
        {
            questionnaire.Hide();
            string title = Title(s);
            _autoAt = _flowTest ? Time.unscaledTime + 1.0f : -1;
            switch (s.Kind)
            {
                case StepKind.Welcome:
                    instructions.Show(title, Strings.Get(s.TextKey), Strings.Get("btn_ready"), Next);
                    break;
                case StepKind.ConditionIntro:
                case StepKind.TaskIntro:
                    instructions.Show(title, Strings.Get(s.TextKey),
                        Strings.Get(s.Kind == StepKind.TaskIntro ? "btn_start" : "btn_continue"), Next);
                    break;
                case StepKind.InputSwitch:
                    instructions.Show(title, Strings.Get(s.TextKey), null, null);
                    break;
                case StepKind.Practice:
                case StepKind.Task:
                    bool handled = BeginActivity != null && BeginActivity(s);
                    _activityHandled = handled;
                    instructions.Show(title, Strings.Get(s.TextKey), handled ? null : Strings.Get("btn_done_test"), Next,
                        speak: s.Kind == StepKind.Practice);
                    // a real activity plays itself in the flow test; only stand-ins are completed by the timer
                    _autoAt = _flowTest && !handled ? Time.unscaledTime + _testTaskS : -1;
                    break;
                case StepKind.Questionnaire:
                    instructions.Hide();
                    Speech.Say(Strings.Get("questionnaire_intro"));
                    questionnaire.Show(_questions.items, OnAnswer, Next);
                    break;
                case StepKind.Break:
                    instructions.Show(title, Strings.Get(s.TextKey), Strings.Get("btn_continue"), Next);
                    instructions.SetMainInteractable(false);
                    break;
                case StepKind.End:
                    instructions.Show(title, Strings.Get(s.TextKey), null, null);
                    break;
            }
            if (Machine.Paused) instructions.SetFooter(Strings.Get("paused"));
        }

        // wrong input during a block: the panel asks for the right one; the activity is frozen meanwhile
        void OnInputHold(bool on)
        {
            var s = Machine.Current;
            string key = "switch_to_" + s.InputMode;
            if (on)
            {
                instructions.Show(s.InputMode == "hands" ? "PUT THE CONTROLLERS DOWN" : "PICK UP THE CONTROLLERS",
                    Strings.Get(key), null, null);
                instructions.SetFooter(Strings.Get("input_hold"));
            }
            else
            {
                instructions.Show(Title(s), Strings.Get(s.TextKey),
                    s.Kind == StepKind.TaskIntro ? Strings.Get("btn_start") : (_activityHandled ? null : Strings.Get("btn_done_test")),
                    Next, speak: false);
                instructions.SetFooter("");
            }
        }

        void OnStepExited(FlowStep s)
        {
            if (s.Kind is StepKind.Practice or StepKind.Task) EndActivity?.Invoke(s);
        }

        static string Title(FlowStep s) => s.Kind switch
        {
            StepKind.Welcome => "WELCOME",
            StepKind.ConditionIntro => "THE ISLAND",
            StepKind.InputSwitch => s.InputMode == "hands" ? "SWITCH TO HANDS" : "SWITCH TO CONTROLLERS",
            StepKind.Practice => "PRACTICE",
            StepKind.TaskIntro or StepKind.Task => s.TaskId switch
            {
                "manipulation" => "ACTIVITY 1 · SORTING",
                "navigation" => "ACTIVITY 2 · MARKERS",
                _ => "ACTIVITY 3 · TOWER",
            },
            StepKind.Questionnaire => "QUESTIONS",
            StepKind.Break => "BREAK",
            _ => "THANK YOU",
        };

        void Next() => Machine?.Advance();

        /// <summary>The running activity finished (all objects placed, all markers reached, tower built).</summary>
        public void CompleteActivity()
        {
            var s = Machine?.Current;
            if (s != null && (s.Kind == StepKind.Practice || s.Kind == StepKind.Task)) Machine.Advance();
        }

        void OnAnswer(QuestionnaireItem item, int value, long rtMs)
        {
            recorder.LogQuestionnaire(item.id, value.ToString(CultureInfo.InvariantCulture), rtMs);
            recorder.LogEvent("questionnaire_item", item.id, "human", "none",
                Json.Write(Json.Obj(("response", value), ("response_time_ms", rtMs))));
        }

        void OnCompleted()
        {
            if (_closing) return;
            _closing = true;
            recorder.End();
            SetContext("waiting", "none", "none", SessionContext.InputMode);
            ConditionApplied?.Invoke("none"); // back to the neutral room between sessions
            Machine = null;
            ShowWaiting();
            if (_quitAtEnd) Application.Quit();
        }

        void ShowWaiting()
        {
            instructions?.Hide();
            questionnaire?.Hide();
            waitingRoom?.Show();
        }

        // ------------------------------------------------------------ per frame
        void Update()
        {
            var m = Machine;
            if (m == null || m.Finished) return;
            float dt = Time.unscaledDeltaTime;
            bool ctrl = recorder.LeftControllerTracked && recorder.RightControllerTracked;
            bool anyCtrl = recorder.LeftControllerTracked || recorder.RightControllerTracked;
            bool hands = recorder.LeftHandTracked && recorder.RightHandTracked;
            if (_flowTest)   // simulated participant: always the right input (after 1 s at a switch), real devices ignored
            {
                bool ready = m.Current.Kind != StepKind.InputSwitch || m.StepTime >= 1f;
                ctrl = ready && m.Current.InputMode == "controllers";
                hands = ready && m.Current.InputMode == "hands";
                anyCtrl = ctrl;
            }
            m.NotifyTracking(ctrl, hands, dt, anyCtrl);
            m.Tick(dt);

            var s = m.Current;
            if (s == null || m.Finished) return;
            if (s.Kind == StepKind.Break && !m.Paused)
            {
                float left = s.MinS - m.StepTime;
                instructions.SetMainInteractable(left <= 0);
                instructions.SetFooter(left > 0 ? string.Format(Strings.Get("break_wait"), Mathf.CeilToInt(left)) : "");
            }
            if (_flowTest && _autoAt >= 0 && Time.unscaledTime >= _autoAt && !m.Paused) AutoParticipant(s);
        }

        void AutoParticipant(FlowStep s)
        {
            _autoAt = Time.unscaledTime + 0.4f;
            switch (s.Kind)
            {
                case StepKind.Questionnaire: questionnaire.Answer(4); break;
                case StepKind.Practice:
                case StepKind.Task: CompleteActivity(); break;
                case StepKind.InputSwitch:
                case StepKind.End: break;
                default: instructions.PressMain(); break;
            }
        }

        static bool HasArg(string n) => Array.IndexOf(Environment.GetCommandLineArgs(), n) >= 0;

        static string Arg(string n)
        {
            var a = Environment.GetCommandLineArgs();
            for (int i = 0; i < a.Length - 1; i++) if (a[i] == n) return a[i + 1];
            return null;
        }
    }
}
