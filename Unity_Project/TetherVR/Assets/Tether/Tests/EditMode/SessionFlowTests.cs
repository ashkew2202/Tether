using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Tether.Flow;

namespace Tether.Tests
{
    public class SessionFlowTests
    {
        sealed class Rec : IFlowLog
        {
            public (string phase, string cond, string task, string mode) Ctx;
            public readonly List<(string evt, string obj, string src, string perm, string det, string cond, string mode, string task)> Events = new();
            public void SetContext(string p, string c, string t, string m) => Ctx = (p, c, t, m);
            public void Log(string e, string o, string s, string p, string d) => Events.Add((e, o, s, p, d, Ctx.cond, Ctx.mode, Ctx.task));
            public IEnumerable<string> Names => Events.Select(e => e.evt);
        }

        static readonly string[] Collab = { "collab_human_only", "collab_human_plus_agent", "collab_agent_continuation" };

        static SessionFlowMachine Make(Rec r, string cond = "HL", string inp = "CH", string[] collab = null,
                                       bool agent = true, bool shortInstr = false)
            => new(new FlowOptions { ConditionOrder = cond, InputOrder = inp, CollabOrder = collab ?? Collab,
                AgentContinuationEnabled = agent, ShortInstructions = shortInstr }, new TaskConfigData(), r);

        /// <summary>Drive the whole session as a participant would: track inputs, press through, finish tasks.</summary>
        static void RunAll(SessionFlowMachine m)
        {
            m.Start();
            for (int guard = 0; guard < 500 && !m.Finished; guard++)
            {
                var s = m.Current;
                switch (s.Kind)
                {
                    case StepKind.InputSwitch:
                        m.NotifyTracking(s.InputMode == "controllers", s.InputMode == "hands", 0.6f);
                        m.NotifyTracking(s.InputMode == "controllers", s.InputMode == "hands", 0.6f);
                        break;
                    case StepKind.Break: m.Tick(s.MinS + 1); m.Advance(); break;
                    case StepKind.End: m.Tick(SessionFlowMachine.EndHoldS + 0.1f); break;
                    default: m.Advance(); break;
                }
            }
            Assert.IsTrue(m.Finished, "session reached the end");
        }

        static List<string> Shape(SessionFlowMachine m) => m.Steps.Select(s => s.Kind switch
        {
            StepKind.Task => $"task:{s.ConditionId}:{s.InputMode}:{s.TaskId}",
            StepKind.Practice => $"practice:{s.ConditionId}:{s.InputMode}",
            StepKind.InputSwitch => $"switch:{s.ConditionId}:{s.InputMode}",
            StepKind.ConditionIntro => $"condition:{s.ConditionId}",
            StepKind.Questionnaire => $"questionnaire:{s.ConditionId}",
            StepKind.TaskIntro => null,
            _ => s.Kind.ToString().ToLowerInvariant(),
        }).Where(x => x != null).ToList();

        static IEnumerable<string> Block(string cond, string mode, bool practice)
        {
            yield return $"switch:{cond}:{mode}";
            if (practice) yield return $"practice:{cond}:{mode}";
            yield return $"task:{cond}:{mode}:manipulation";
            yield return $"task:{cond}:{mode}:navigation";
            foreach (var c in Collab) yield return $"task:{cond}:{mode}:{c}";
        }

        [Test] public void FullOrder_HL_CH()
        {
            var expect = new List<string> { "welcome", "condition:high" };
            expect.AddRange(Block("high", "controllers", true));
            expect.AddRange(Block("high", "hands", true));
            expect.AddRange(new[] { "questionnaire:high", "break", "condition:low" });
            expect.AddRange(Block("low", "controllers", false));
            expect.AddRange(Block("low", "hands", false));
            expect.AddRange(new[] { "questionnaire:low", "end" });
            Assert.AreEqual(expect, Shape(Make(new Rec())));
        }

        [Test] public void FullOrder_LH_HC()
        {
            var expect = new List<string> { "welcome", "condition:low" };
            expect.AddRange(Block("low", "hands", true));
            expect.AddRange(Block("low", "controllers", true));
            expect.AddRange(new[] { "questionnaire:low", "break", "condition:high" });
            expect.AddRange(Block("high", "hands", false));
            expect.AddRange(Block("high", "controllers", false));
            expect.AddRange(new[] { "questionnaire:high", "end" });
            Assert.AreEqual(expect, Shape(Make(new Rec(), "LH", "HC")));
        }

        [Test] public void PracticeOnlyOnFirstUseOfEachMode()
        {
            var r = new Rec();
            var m = Make(r);
            var practice = m.Steps.Where(s => s.Kind == StepKind.Practice).ToList();
            Assert.AreEqual(2, practice.Count);
            Assert.IsTrue(practice.All(s => s.ConditionId == "high"));
            CollectionAssert.AreEquivalent(new[] { "controllers", "hands" }, practice.Select(s => s.InputMode));
            RunAll(m);
            Assert.AreEqual(2, r.Names.Count(n => n == "practice_start"));
            Assert.AreEqual(2, r.Names.Count(n => n == "practice_end"));
        }

        [Test] public void InputSwitchWaitsForTracking()
        {
            var r = new Rec();
            var m = Make(r, inp: "HC");
            m.Start();
            m.Advance(); // welcome
            m.Advance(); // condition intro
            Assert.AreEqual(StepKind.InputSwitch, m.Current.Kind);
            Assert.AreEqual("hands", m.Current.InputMode);
            Assert.AreEqual("hands", r.Ctx.mode, "context switches to the new input on entry");
            for (int i = 0; i < 50; i++) m.NotifyTracking(true, false, 0.1f); // controllers only: keep waiting
            m.NotifyTracking(false, true, 0.5f);
            m.NotifyTracking(true, false, 0.1f); // lost again: hold time restarts
            m.NotifyTracking(false, true, 0.9f);
            Assert.AreEqual(StepKind.InputSwitch, m.Current.Kind);
            Assert.IsFalse(r.Names.Contains("input_mode_switch"));
            m.NotifyTracking(false, true, 0.2f);
            Assert.AreEqual(StepKind.Practice, m.Current.Kind);
            var sw = r.Events.Single(e => e.evt == "input_mode_switch");
            Assert.AreEqual(("hands", "{\"to\":\"hands\"}"), (sw.obj, sw.det));
        }

        [Test] public void CollabOrderRespected()
        {
            var order = new[] { "collab_agent_continuation", "collab_human_only", "collab_human_plus_agent" };
            var m = Make(new Rec(), collab: order);
            var collab = m.Steps.Where(s => s.Kind == StepKind.Task && s.TaskId.StartsWith("collab")).ToList();
            Assert.AreEqual(12, collab.Count);
            for (int i = 0; i < 4; i++) Assert.AreEqual(order, collab.Skip(i * 3).Take(3).Select(s => s.TaskId).ToArray());
            Assert.IsTrue(collab.All(s => s.Permission == SessionFlowMachine.Delegation[s.TaskId]));
            Assert.Throws<System.ArgumentException>(() => Make(new Rec(), collab: new[] { "collab_human_only", "collab_human_only", "collab_human_plus_agent" }));
        }

        [Test] public void AgentContinuationDisabled_LogsSkipped()
        {
            var r = new Rec();
            var m = Make(r, agent: false);
            RunAll(m);
            var skipped = r.Events.Where(e => e.evt == "task_skipped").ToList();
            Assert.AreEqual(4, skipped.Count, "once per condition x input mode");
            Assert.IsTrue(skipped.All(e => e.obj == "collab_agent_continuation" && e.task == "collab_agent_continuation"
                                           && e.src == "system" && e.det.Contains("skipped_by_config") && e.perm == "continue_alone"));
            Assert.IsFalse(r.Events.Any(e => e.task == "collab_agent_continuation" && e.evt == "task_start"));
            Assert.IsFalse(m.Steps.Any(s => s.Kind == StepKind.TaskIntro && s.TextKey == "task_collab_agent_continuation"),
                "no instructions for a block that will not run");
        }

        [Test] public void SkipTask_AdvancesAndLogsOperator()
        {
            var r = new Rec();
            var m = Make(r);
            m.Start();
            while (m.Current.Kind != StepKind.Task)
            {
                if (m.Current.Kind == StepKind.InputSwitch) m.NotifyTracking(true, true, 2f); else m.Advance();
            }
            Assert.AreEqual("manipulation", m.Current.TaskId);
            int before = m.Index;
            Assert.IsTrue(m.SkipTask());
            Assert.AreEqual(before + 1, m.Index);
            var ev = r.Events.SkipWhile(e => e.evt != "task_skipped").Take(3).ToList();
            Assert.AreEqual(new[] { "task_skipped", "task_end", "phase_end" }, ev.Select(e => e.evt).ToArray());
            Assert.AreEqual(("manipulation", "operator", "manipulation"), (ev[0].obj, ev[0].src, ev[0].task));
            StringAssert.Contains("\"reason\":\"operator\"", ev[1].det);
            Assert.AreEqual("manipulation", ev[1].task, "task_end carries the skipped task's context");
        }

        [Test] public void ShortInstructions_UsesRecap()
        {
            Assert.AreEqual("recap", Make(new Rec(), shortInstr: true).Steps[0].TextKey);
            Assert.AreEqual("welcome", Make(new Rec()).Steps[0].TextKey);
        }

        [Test] public void FullRun_MeetsVerifierEventRules()
        {
            var r = new Rec();
            var m = Make(r);
            bool completed = false;
            m.Completed += () => completed = true;
            RunAll(m);
            Assert.IsTrue(completed);
            foreach (var cond in new[] { "high", "low" })
            foreach (var mode in new[] { "controllers", "hands" })
            foreach (var task in new[] { "manipulation", "navigation" }.Concat(Collab))
            {
                var c = r.Events.Where(e => e.cond == cond && e.mode == mode && e.task == task).Select(e => e.evt).ToList();
                Assert.AreEqual(1, c.Count(x => x == "task_start"), $"{cond}|{mode}|{task} task_start");
                Assert.AreEqual(1, c.Count(x => x == "task_end"), $"{cond}|{mode}|{task} task_end");
            }
            Assert.AreEqual(r.Names.Count(n => n == "phase_start"), r.Names.Count(n => n == "phase_end"), "phases balanced");
            CollectionAssert.AreEqual(new[] { "high", "low" }, r.Events.Where(e => e.evt == "immersion_applied").Select(e => e.obj));
            Assert.IsTrue(r.Events.All(e => Tether.Data.Schema.Events.Contains(e.evt)), "only schema event names");
            Assert.AreEqual(1f, m.Progress, 1e-6);
        }

        [Test] public void TimeCap_EndsTask()
        {
            var r = new Rec();
            var m = Make(r);
            m.Start();
            while (m.Current.Kind != StepKind.Task) { if (m.Current.Kind == StepKind.InputSwitch) m.NotifyTracking(true, true, 2f); else m.Advance(); }
            m.Paused = true;
            m.Tick(500);
            Assert.AreEqual("manipulation", m.Current.TaskId, "paused: the clock stops");
            m.Paused = false;
            m.Tick(179);
            Assert.AreEqual("manipulation", m.Current.TaskId);
            m.Tick(1.5f);
            Assert.AreNotEqual("manipulation", m.Current.TaskId);
            StringAssert.Contains("\"reason\":\"time_cap\"", r.Events.Last(e => e.evt == "task_end").det);
            m.TaskEndExtra = st => st.TaskId == "navigation" ? "\"distance_m\":3.5" : null;
            m.SkipTask();
            Assert.AreEqual("navigation", m.Current.TaskId);
            m.SkipTask();
            StringAssert.EndsWith(",\"distance_m\":3.5}", r.Events.Last(e => e.evt == "task_end").det);
        }

        [Test] public void Break_RefusesContinueBeforeMinimum_AndAbortGoesToEnd()
        {
            var r = new Rec();
            var m = Make(r);
            m.Start();
            while (m.Current.Kind != StepKind.Break) { if (m.Current.Kind == StepKind.InputSwitch) m.NotifyTracking(true, true, 2f); else m.Advance(); }
            m.Tick(30);
            Assert.IsFalse(m.Advance());
            m.Tick(31);
            Assert.IsTrue(m.Advance());
            m.Abort();
            Assert.AreEqual(StepKind.End, m.Current.Kind);
            Assert.IsFalse(m.Finished);
            m.Tick(SessionFlowMachine.EndHoldS + 0.1f);
            Assert.IsTrue(m.Finished);
        }

        [Test]
        public void WrongInputDuringHandsTask_HoldsTimerAndResumes()
        {
            var r = new Rec();
            var m = Make(r, inp: "HC");
            m.Start();
            while (!(m.Current.Kind == StepKind.Task && m.Current.InputMode == "hands"))
            {
                if (m.Current.Kind == StepKind.InputSwitch) m.NotifyTracking(false, true, 2f); else m.Advance();
            }
            m.Tick(1f);
            Assert.AreEqual(1f, m.StepTime, 1e-4);

            m.NotifyTracking(false, false, 0.5f, anyController: true);   // brief controller blip: no hold
            Assert.False(m.InputHold);
            m.NotifyTracking(false, false, 0.5f, anyController: true);   // > 0.75 s: hold
            Assert.True(m.InputHold);
            m.Tick(5f);
            Assert.AreEqual(1f, m.StepTime, 1e-4, "task time must not run while held");

            m.NotifyTracking(false, true, 0.6f, anyController: false);
            Assert.True(m.InputHold, "hands must hold for 1 s before resuming");
            m.NotifyTracking(false, true, 0.6f, anyController: false);
            Assert.False(m.InputHold);
            m.Tick(1f);
            Assert.AreEqual(2f, m.StepTime, 1e-4);

            var sw = r.Events.Where(e => e.evt == "input_mode_switch").Select(e => e.det).ToList();
            Assert.That(sw.Any(d => d.Contains("\"unexpected\":true") && d.Contains("\"to\":\"controllers\"")));
            Assert.That(sw.Any(d => d.Contains("\"resumed\":true")));
        }
    }
}
