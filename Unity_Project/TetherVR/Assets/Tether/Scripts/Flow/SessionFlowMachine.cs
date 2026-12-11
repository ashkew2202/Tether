// Pure session state machine (no Unity objects, EditMode-testable). Builds the whole session from
// the operator's meta, walks it step by step, stamps SessionContext-style context and logs every
// transition so events.csv has, per condition x input mode x task: task_start, task_end (or
// task_skipped) exactly once, as the monitor's verifier expects.
//
// Order: Welcome (or Recap) -> for each condition in condition_order: ConditionIntro (immersion_applied)
//   -> for each input mode in input_order: InputSwitch -> Practice (first use of the mode only)
//      -> Manipulation intro + task -> Navigation intro + task -> 3 collab blocks (intro + task) in collab_order
//   -> Questionnaire(condition) -> Break (after the first condition only) -> End.
using System;
using System.Collections.Generic;

namespace Tether.Flow
{
    public enum StepKind { Welcome, ConditionIntro, InputSwitch, Practice, TaskIntro, Task, Questionnaire, Break, End }

    public sealed class FlowStep
    {
        public StepKind Kind;
        public string Phase, ConditionId, TaskId, InputMode, TextKey;
        public string Permission = "none";
        public float CapS;            // tasks: time cap (0 = none)
        public float MinS;            // break: minimum before Continue
        public bool SkippedByConfig;  // collab_agent_continuation with agent_continuation_enabled = false

        public override string ToString() => $"{Kind}:{Phase}/{ConditionId}/{InputMode}/{TaskId}";
    }

    /// <summary>Where the machine writes context and events (SessionRecorder in the app, a list in tests).</summary>
    public interface IFlowLog
    {
        void SetContext(string phase, string conditionId, string taskId, string inputMode);
        void Log(string evt, string objectId, string source, string permission, string detailsJson);
    }

    public sealed class FlowOptions
    {
        public string ConditionOrder = "HL";   // HL | LH
        public string InputOrder = "CH";       // CH | HC
        public string[] CollabOrder = { "collab_human_only", "collab_human_plus_agent", "collab_agent_continuation" };
        public bool AgentContinuationEnabled = true;
        public bool ShortInstructions;
    }

    public sealed class SessionFlowMachine
    {
        public const float InputSwitchHoldS = 1.0f;   // the new input must stay tracked this long
        public const float EndHoldS = 3.0f;           // the End screen shows this long before the session closes

        public static readonly Dictionary<string, string> Delegation = new()
        {
            ["collab_human_only"] = "none",
            ["collab_human_plus_agent"] = "place_piece",
            ["collab_agent_continuation"] = "continue_alone",
        };

        public IReadOnlyList<FlowStep> Steps => _steps;
        public int Index { get; private set; } = -1;
        public FlowStep Current => Index >= 0 && Index < _steps.Count ? _steps[Index] : null;
        public float StepTime { get; private set; }
        public bool Started => Index >= 0;
        public bool Finished { get; private set; }
        public bool Paused { get; set; }
        /// <summary>
        /// True while a practice/task step is frozen because the participant is using the wrong input
        /// (e.g. picked the controllers up again in a hands block). Timers stop like an operator pause.
        /// </summary>
        public bool InputHold { get; private set; }
        public event Action<bool> InputHoldChanged;
        public const float WrongInputS = 0.75f;      // wrong input must persist this long before holding
        float _wrong;
        public float Progress => _steps.Count == 0 ? 0 : Math.Max(0, Index) / (float)(_steps.Count - 1);

        public event Action<FlowStep> StepEntered;
        public event Action<FlowStep> StepExited;
        public event Action<string> ConditionApplied;   // high | low
        public event Action Completed;                  // End step done: close the recording
        /// <summary>Extra JSON members for task_end details (the running activity's results), e.g. "\"placed\":12".</summary>
        public Func<FlowStep, string> TaskEndExtra;
        /// <summary>details_json for immersion_applied (which layers are on), asked after ConditionApplied ran.</summary>
        public Func<string, string> ImmersionDetails;

        readonly List<FlowStep> _steps = new();
        readonly IFlowLog _log;
        float _tracked;

        public SessionFlowMachine(FlowOptions o, TaskConfigData cfg, IFlowLog log)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
            cfg ??= new TaskConfigData();
            Build(o ?? new FlowOptions(), cfg);
        }

        static string Cond(char c) => c == 'H' ? "high" : c == 'L' ? "low" : throw new ArgumentException("condition_order must be HL or LH");
        static string Mode(char c) => c == 'C' ? "controllers" : c == 'H' ? "hands" : throw new ArgumentException("input_order must be CH or HC");

        void Build(FlowOptions o, TaskConfigData cfg)
        {
            if (o.ConditionOrder is not ("HL" or "LH")) throw new ArgumentException("condition_order must be HL or LH");
            if (o.InputOrder is not ("CH" or "HC")) throw new ArgumentException("input_order must be CH or HC");
            var collab = o.CollabOrder ?? Array.Empty<string>();
            if (collab.Length != 3 || new HashSet<string>(collab).Count != 3 || !Array.TrueForAll(collab, Delegation.ContainsKey))
                throw new ArgumentException("collab_order must list the three collaboration tasks once each");

            var modes = new[] { Mode(o.InputOrder[0]), Mode(o.InputOrder[1]) };
            FlowStep S(StepKind k, string phase, string cond, string task, string mode, string key)
                => new() { Kind = k, Phase = phase, ConditionId = cond, TaskId = task, InputMode = mode, TextKey = key };

            _steps.Add(S(StepKind.Welcome, "instructions", "none", "none", modes[0], o.ShortInstructions ? "recap" : "welcome"));
            var used = new HashSet<string>();
            for (int ci = 0; ci < 2; ci++)
            {
                string cond = Cond(o.ConditionOrder[ci]);
                _steps.Add(S(StepKind.ConditionIntro, "instructions", cond, "none", modes[0], "condition_start"));
                foreach (var mode in modes)
                {
                    _steps.Add(S(StepKind.InputSwitch, "instructions", cond, "none", mode, "switch_to_" + mode));
                    if (used.Add(mode))
                        _steps.Add(S(StepKind.Practice, "practice", cond, "practice", mode, "practice_" + mode));
                    AddTask(cond, mode, "manipulation", cfg.manipulationCapS, false);
                    AddTask(cond, mode, "navigation", cfg.navigationCapS, false);
                    foreach (var tid in collab)
                        AddTask(cond, mode, tid, cfg.collabCapS, tid == "collab_agent_continuation" && !o.AgentContinuationEnabled);
                }
                _steps.Add(S(StepKind.Questionnaire, "questionnaire", cond, "none", modes[1], "questionnaire_intro"));
                if (ci == 0)
                {
                    var br = S(StepKind.Break, "break", cond, "none", modes[1], "break");
                    br.MinS = cfg.breakMinS;
                    _steps.Add(br);
                }
            }
            _steps.Add(S(StepKind.End, "end", "none", "none", modes[1], "end"));

            void AddTask(string cond, string mode, string tid, float cap, bool skipped)
            {
                var perm = Delegation.TryGetValue(tid, out var p) ? p : "none";
                if (!skipped)
                    _steps.Add(new FlowStep { Kind = StepKind.TaskIntro, Phase = "instructions", ConditionId = cond, TaskId = "none",
                        InputMode = mode, TextKey = "task_" + tid, Permission = perm });
                _steps.Add(new FlowStep { Kind = StepKind.Task, Phase = "task", ConditionId = cond, TaskId = tid, InputMode = mode,
                    TextKey = "task_" + tid, Permission = perm, CapS = cap, SkippedByConfig = skipped });
            }
        }

        // ------------------------------------------------------------ driving
        public void Start()
        {
            if (Started) return;
            Enter(0);
        }

        /// <summary>The current step is done (button pressed, activity completed). False if it may not end yet.</summary>
        public bool Advance(string reason = "completed")
        {
            var s = Current;
            if (s == null || Finished) return false;
            if (s.Kind == StepKind.Break && StepTime < s.MinS) return false;
            if (s.Kind == StepKind.End) return false; // ends by itself
            Exit(reason);
            Enter(Index + 1);
            return true;
        }

        /// <summary>Operator skip: ends the current task (task_skipped, operator) or any non-task step early.</summary>
        public bool SkipTask()
        {
            var s = Current;
            if (s == null || Finished || s.Kind == StepKind.End) return false;
            if (s.Kind == StepKind.Task)
                _log.Log("task_skipped", s.TaskId, "operator", s.Permission, "{\"reason\":\"operator\"}");
            Exit("operator");
            Enter(Index + 1);
            return true;
        }

        /// <summary>Operator ended the session early: close the current step and go to End.</summary>
        public void Abort()
        {
            if (!Started || Finished) return;
            if (Current.Kind != StepKind.End)
            {
                Exit("session_ended");
                Enter(_steps.Count - 1);
            }
        }

        public void Tick(float dt)
        {
            var s = Current;
            if (s == null || Finished || dt <= 0) return;
            if ((Paused || InputHold) && s.Kind != StepKind.End) return;
            StepTime += dt;
            if (s.Kind == StepKind.Task && s.CapS > 0 && StepTime >= s.CapS) Advance("time_cap");
            else if (s.Kind == StepKind.End && StepTime >= EndHoldS)
            {
                _log.Log("phase_end", s.Phase, "system", "none", "{}");
                Finished = true;
                Completed?.Invoke();
            }
        }

        /// <summary>
        /// Called every frame with what is tracked. Completes InputSwitch once the target input holds, and
        /// during practice/tasks holds the step while the participant uses the other input.
        /// anyController: at least one controller tracked (defaults to controllersTracked).
        /// </summary>
        public void NotifyTracking(bool controllersTracked, bool handsTracked, float dt, bool? anyController = null)
        {
            var s = Current;
            if (s == null || Paused) return;
            if (s.Kind is StepKind.Practice or StepKind.TaskIntro or StepKind.Task)
            {
                GuardInput(s, controllersTracked, handsTracked, anyController ?? controllersTracked, dt);
                return;
            }
            if (s.Kind != StepKind.InputSwitch) return;
            bool ok = s.InputMode == "hands" ? handsTracked : controllersTracked;
            _tracked = ok ? _tracked + dt : 0;
            if (_tracked >= InputSwitchHoldS)
            {
                _log.Log("input_mode_switch", s.InputMode, "system", "none", "{\"to\":\"" + s.InputMode + "\"}");
                Advance();
            }
        }

        void GuardInput(FlowStep s, bool ctrl, bool hands, bool anyCtrl, float dt)
        {
            bool handsBlock = s.InputMode == "hands";
            bool wrong = handsBlock ? anyCtrl : !anyCtrl && hands;
            bool right = handsBlock ? hands && !anyCtrl : ctrl;
            string other = handsBlock ? "controllers" : "hands";
            if (!InputHold)
            {
                _wrong = wrong ? _wrong + dt : 0;
                if (_wrong < WrongInputS) return;
                InputHold = true;
                _tracked = 0;
                _log.Log("input_mode_switch", other, "human", s.Permission,
                    "{\"to\":\"" + other + "\",\"unexpected\":true,\"block\":\"" + s.InputMode + "\"}");
                InputHoldChanged?.Invoke(true);
            }
            else
            {
                _tracked = right ? _tracked + dt : 0;
                if (_tracked < InputSwitchHoldS) return;
                SetHold(false);
                _log.Log("input_mode_switch", s.InputMode, "human", s.Permission,
                    "{\"to\":\"" + s.InputMode + "\",\"resumed\":true}");
            }
        }

        void SetHold(bool on)
        {
            _wrong = 0;
            _tracked = 0;
            if (InputHold == on) return;
            InputHold = on;
            InputHoldChanged?.Invoke(on);
        }

        // ------------------------------------------------------------ transitions
        void Enter(int i)
        {
            Index = i;
            StepTime = 0;
            SetHold(false);
            var s = _steps[i];
            _log.SetContext(s.Phase, s.ConditionId, s.TaskId, s.InputMode);
            _log.Log("phase_start", s.Phase, "system", "none", "{}");
            switch (s.Kind)
            {
                case StepKind.ConditionIntro:
                    ConditionApplied?.Invoke(s.ConditionId); // switch the world first, then record what is on
                    _log.Log("immersion_applied", s.ConditionId, "system", "none", ImmersionDetails?.Invoke(s.ConditionId) ?? "{}");
                    break;
                case StepKind.Practice:
                    _log.Log("practice_start", "", "system", "none", "{}");
                    break;
                case StepKind.Task when s.SkippedByConfig:
                    _log.Log("task_skipped", s.TaskId, "system", s.Permission, "{\"reason\":\"skipped_by_config\"}");
                    break;
                case StepKind.Task:
                    _log.Log("task_start", s.TaskId, "system", s.Permission, "{}");
                    break;
            }
            StepEntered?.Invoke(s);
            if (s.Kind == StepKind.Task && s.SkippedByConfig)
            {
                _log.Log("phase_end", s.Phase, "system", "none", "{}");
                StepExited?.Invoke(s);
                Enter(i + 1);
            }
        }

        void Exit(string reason)
        {
            var s = Current;
            switch (s.Kind)
            {
                case StepKind.Practice:
                    _log.Log("practice_end", "", "system", "none", "{\"reason\":\"" + reason + "\"}");
                    break;
                case StepKind.Task:
                    string extra = TaskEndExtra?.Invoke(s);
                    _log.Log("task_end", s.TaskId, "system", s.Permission,
                        "{\"reason\":\"" + reason + "\",\"duration_s\":" + StepTime.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
                        + (string.IsNullOrEmpty(extra) ? "" : "," + extra) + "}");
                    break;
            }
            _log.Log("phase_end", s.Phase, "system", "none", "{}");
            StepExited?.Invoke(s);
        }
    }
}
