using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Tether.Activities;
using UnityEngine;

namespace Tether.Tests
{
    public class ActivityLogicTests
    {
        readonly List<(string evt, string obj, string src, string det)> _ev = new();
        ActivityLog Log => (e, o, s, d) => _ev.Add((e, o, s, d));
        IEnumerable<string> Names => _ev.Select(e => e.evt);

        [SetUp] public void SetUp() => _ev.Clear();

        [Test] public void ManipSequence_IsDeterministic()
        {
            var a = ManipSequence.Generate();
            var b = ManipSequence.Generate();
            Assert.AreEqual(a.Select(x => x.ToString()), b.Select(x => x.ToString()));
            // pinned against an independent Python implementation of the same xorshift32 shuffle
            Assert.AreEqual(new[]
            {
                "obj01:3:1", "obj02:2:1", "obj03:0:1", "obj04:1:2", "obj05:3:1", "obj06:1:0",
                "obj07:2:2", "obj08:0:0", "obj09:1:1", "obj10:0:1", "obj11:2:0", "obj12:3:2",
            }, a.Select(x => x.ToString()).ToArray());
            for (int c = 0; c < 4; c++) Assert.AreEqual(3, a.Count(x => x.Colour == c), $"colour {c} three times");
            Assert.AreNotEqual(a.Select(x => x.ToString()), ManipSequence.Generate(seed: 99).Select(x => x.ToString()));
        }

        [Test] public void Manipulation_CorrectIncorrectAndReset()
        {
            var items = ManipSequence.Generate();
            var spawned = new List<string>();
            int respawns = 0;
            var m = new ManipulationLogic(items, Log);
            m.Spawn += it => spawned.Add(it.Id);
            m.Respawn += _ => respawns++;
            m.Begin();
            Assert.AreEqual(new[] { "obj01" }, spawned);
            m.Grabbed("obj01", "controller");
            m.Grabbed("obj02", "controller"); // not the current object: ignored
            m.Released("obj01", "controller");
            Assert.IsFalse(m.Placed("obj01", (items[0].Colour + 1) % 4));
            Assert.AreEqual(1, respawns);
            m.Reset("obj01", "dropped");
            Assert.AreEqual(2, respawns);
            Assert.IsTrue(m.Placed("obj01", items[0].Colour));
            Assert.AreEqual(new[] { "obj01", "obj02" }, spawned);
            Assert.AreEqual(new[] { "object_spawn", "grab", "release", "placed_incorrect", "object_reset", "object_reset", "placed_correct", "object_spawn" },
                Names.ToArray());
            Assert.AreEqual("human", _ev.Single(e => e.evt == "grab").src);
            Assert.AreEqual("system", _ev.First(e => e.evt == "object_reset").src);
            for (int i = 1; i < items.Length; i++) m.Placed(items[i].Id, items[i].Colour);
            Assert.IsTrue(m.Completed);
            Assert.AreEqual(1f, m.Progress);
            StringAssert.Contains("\"placed_correct\":12,\"placed_incorrect\":1", m.EndDetails());
        }

        [Test] public void Navigation_MarkersInPlayAreaAndSpaced()
        {
            var pts = NavigationLogic.Markers;
            Assert.AreEqual(8, pts.Length);
            Assert.IsTrue(pts.All(p => Mathf.Abs(p.x) <= 0.8f && Mathf.Abs(p.y) <= 0.8f), "inside the 2 x 2 m area with margin");
            Assert.Greater(pts[0].magnitude, NavigationLogic.ReachRadius, "first marker is not reached from the start");
            for (int i = 1; i < pts.Length; i++)
                Assert.GreaterOrEqual(Vector2.Distance(pts[i - 1], pts[i]), 1.0f, $"marker {i} vs {i + 1}");
        }

        [Test] public void Navigation_ReachesInOrderAndMeasuresDistance()
        {
            var n = NavigationLogic.Standard(8, Log);
            var shown = new List<string>();
            n.Show += (id, _) => shown.Add(id);
            n.Begin();
            n.Update(Vector2.zero);
            n.Update(new Vector2(-0.7f, -0.7f)); // standing on marker 2 first does nothing
            Assert.AreEqual(0, _ev.Count(e => e.evt == "marker_reached"));
            foreach (var p in NavigationLogic.Markers) n.Update(p);
            Assert.IsTrue(n.Completed);
            Assert.AreEqual(Enumerable.Range(1, 8).Select(i => "m" + i), shown);
            Assert.AreEqual(Enumerable.Range(1, 8).Select(i => "m" + i), _ev.Where(e => e.evt == "marker_reached").Select(e => e.obj));
            Assert.Greater(n.DistanceM, 9f);
            StringAssert.Contains("\"markers_reached\":8", n.EndDetails());
        }

        [Test] public void AskPip_WorksFromButtonAndPoke()
        {
            var a = new AskPipInput();
            Assert.AreEqual("button", a.Update(true, false, 0.016f));
            Assert.IsNull(a.Update(true, false, 1f), "holding A does not repeat");
            Assert.IsNull(a.Update(false, false, 0.016f));
            Assert.AreEqual("poke", a.Update(false, true, 0.016f));
            Assert.IsNull(a.Update(true, false, 0.1f), "a second press within the cooldown is ignored");
            a.Update(false, false, 1f);
            Assert.AreEqual("button", a.Update(true, false, 0.016f));

            var c = new CollabLogic("collab_human_plus_agent", 6, Log);
            Assert.AreEqual("piece1", c.RequestAgent("button"));
            c.AgentPlaced("piece1");
            Assert.AreEqual("piece2", c.RequestAgent("poke"));
            var req = _ev.Where(e => e.evt == "agent_request").ToList();
            Assert.AreEqual(new[] { "{\"via\":\"button\"}", "{\"via\":\"poke\"}" }, req.Select(e => e.det));
            Assert.IsTrue(req.All(e => e.src == "human"));
        }

        [Test] public void CollabHumanOnly_AgentNeverPlaces()
        {
            var c = new CollabLogic("collab_human_only", 6, Log);
            Assert.AreEqual("none", c.Permission);
            Assert.IsNull(c.RequestAgent("button"));
            for (int i = 0; i < 100; i++) Assert.IsNull(c.Tick(1f));
            c.AgentPlaced("piece1");
            Assert.IsFalse(_ev.Any(e => e.src == "agent"));
            foreach (var p in c.Pieces) c.HumanPlaced(p);
            Assert.IsTrue(c.Completed);
            Assert.AreEqual(6, c.ByHuman);
            Assert.AreEqual(0, c.ByAgent);
        }

        [Test] public void CollabPlusAgent_PlacementSourceAgent()
        {
            var c = new CollabLogic("collab_human_plus_agent", 6, Log);
            Assert.AreEqual("place_piece", c.Permission);
            c.HumanPlaced("piece1");
            Assert.IsNull(c.Tick(10f), "place_piece: Pip never acts by itself");
            var p = c.RequestAgent("button", id => id != "piece2"); // piece2 is in the participant's hand
            Assert.AreEqual("piece3", p);
            Assert.IsNull(c.RequestAgent("button"), "one piece at a time");
            c.HumanPlaced("piece3"); // Pip is carrying it: the participant cannot place it
            c.AgentPlaced("piece3");
            Assert.AreEqual(new[] { ("piece_placed", "human"), ("agent_request", "human"), ("agent_place", "agent"), ("agent_request", "human"), ("piece_placed", "agent") },
                _ev.Select(e => (e.evt, e.src)).ToArray());
            Assert.AreEqual(2, c.Placed);
        }

        [Test] public void AgentContinuation_PlacesRemainingWithPermission()
        {
            var c = new CollabLogic("collab_agent_continuation", 6, Log);
            Assert.AreEqual("continue_alone", c.Permission);
            Assert.IsNull(c.RequestAgent("button"), "nothing to ask: Pip works alone");
            var order = new List<string>();
            float t = 0;
            while (!c.Completed && t < 60)
            {
                var p = c.Tick(0.5f);
                t += 0.5f;
                if (p != null) { order.Add(p); c.AgentPlaced(p); }
            }
            Assert.IsTrue(c.Completed);
            Assert.AreEqual(Enumerable.Range(1, 6).Select(i => "piece" + i), order);
            Assert.AreEqual(18f, t, 0.01f, "one piece every 3 s");
            Assert.AreEqual(6, c.ByAgent);
            Assert.IsTrue(_ev.All(e => e.src == "agent"));
        }
    }
}
