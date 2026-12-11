using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Tether.Data;
using Tether.Net;
using UnityEngine;

namespace Tether.Tests
{
    public class WireMessagesTests
    {
        static string[] TopKeys(string json)
        {
            // keys at depth 1 of a single-line JSON object
            var keys = new System.Collections.Generic.List<string>();
            int depth = 0; bool inStr = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (inStr) { if (c == '\\') i++; else if (c == '"') inStr = false; continue; }
                if (c == '"')
                {
                    if (depth == 1 && (json[i - 1] == '{' || json[i - 1] == ','))
                    {
                        int end = json.IndexOf('"', i + 1);
                        keys.Add(json.Substring(i + 1, end - i - 1));
                        i = end;
                        continue;
                    }
                    inStr = true;
                }
                else if (c == '{' || c == '[') depth++;
                else if (c == '}' || c == ']') depth--;
            }
            return keys.ToArray();
        }

        [Test] public void Encode_Sample_FieldNames()
        {
            var joints = new JointSample[26];
            joints[1] = new JointSample { Valid = true, Position = new Vector3(0.1f, 1f, 0.2f), Rotation = Quaternion.identity };
            var line = WireMessages.Sample(12.345678,
                new PoseSample { Tracked = true, Position = new Vector3(0, 1.6f, 0), Rotation = Quaternion.identity, Velocity = new Vector3(0, 0, 0.5f) },
                new ControllerSample { Pose = new PoseSample { Tracked = true, Position = Vector3.one, Rotation = Quaternion.identity } },
                default,
                new GazeSample { Origin = Vector3.up, Direction = Vector3.forward, HitObjectId = "cube_1", Distance = 1.5f },
                new HandSample { Tracked = true, Pinch = 0.5f, Joints = joints }, default);

            StringAssert.EndsWith("\n", line);
            Assert.AreEqual(1, line.Count(ch => ch == '\n'), "one line per message");
            var json = line.TrimEnd('\n');
            Assert.AreEqual(new[] { "type", "t", "head", "left", "right", "gaze", "hands" }, TopKeys(json));
            StringAssert.StartsWith("{\"type\":\"sample\",\"t\":12.34568,", json);
            StringAssert.Contains("\"head\":{\"p\":[0,1.6,0],\"r\":[0,0,0,1],\"speed\":0.5,\"ang_speed\":0}", json);
            StringAssert.Contains("\"right\":{\"tracked\":false,\"p\":null,\"r\":null,\"speed\":null}", json);
            StringAssert.Contains("\"gaze\":{\"o\":[0,1,0],\"d\":[0,0,1],\"hit\":\"cube_1\",\"dist\":1.5}", json);
            StringAssert.Contains("\"hands\":{\"left\":{\"tracked\":true,\"palm\":[0.1,1,0.2],\"pinch\":0.5},\"right\":{\"tracked\":false,\"palm\":null,\"pinch\":null}}", json);
        }

        [Test] public void Encode_Event_MatchesEventsCsvColumns()
        {
            var line = WireMessages.Event(new EventRecord
            {
                t_unity = 3.5, t_utc_ms = 1796909603426, frame = 7, phase = "task", condition_id = "high", task_id = "manipulation",
                input_mode = "hands", @event = "grab", object_id = "cube_1", action_source = "human", delegation_permission = "none",
                details_json = "{\"a\":\"b\"}",
            }).TrimEnd('\n');
            var keys = TopKeys(line);
            Assert.AreEqual("type", keys[0]);
            Assert.AreEqual(Schema.Headers["events.csv"], keys.Skip(1).ToArray());
            StringAssert.Contains("\"details_json\":\"{\\\"a\\\":\\\"b\\\"}\"", line, "details travel as a JSON string, like the CSV cell");
        }

        [Test] public void Encode_HelloStatusChainAck()
        {
            Assert.AreEqual("{\"type\":\"hello\",\"device_id\":\"Q3-1\",\"device_model\":\"Quest 3\",\"app_version\":\"0.1\",\"pair\":\"0420\"}\n",
                WireMessages.Hello("Q3-1", "Quest 3", "0.1", "0420"));
            Assert.AreEqual("{\"type\":\"chain\",\"file\":\"head.csv\",\"n\":3,\"bytes\":12345678901,\"hash\":\"ab\"}\n",
                WireMessages.Chain("head.csv", 3, 12345678901L, "ab"));
            Assert.AreEqual("{\"type\":\"ack\",\"cmd\":\"pause\",\"ok\":false,\"message\":\"No session is recording.\"}\n",
                WireMessages.Ack("pause", false, "No session is recording."));
            var st = WireMessages.Status("task", "low", "navigation", "controllers", true, false, 0.25f, 71.96f, 1.234f, "uid").TrimEnd('\n');
            Assert.AreEqual(new[] { "type", "phase", "condition_id", "task_id", "input_mode", "hands_tracked", "progress", "fps", "tracking_lost_pct", "session_uid" }, TopKeys(st));
            StringAssert.Contains("\"hands_tracked\":{\"left\":true,\"right\":false}", st);
            StringAssert.Contains("\"fps\":72", st);
            var closed = WireMessages.SessionClosed("uid", "{\n \"format\": \"tether-v1\"\n}");
            Assert.AreEqual(1, closed.Count(ch => ch == '\n'), "pretty manifest must not break the line framing");
            Assert.IsFalse(Regex.IsMatch(closed.TrimEnd('\n'), "\n"));
        }

        [Test] public void Parse_StartSession()
        {
            var c = WireMessages.Parse("{\"type\":\"start_session\",\"participant_id\":\"P007\",\"session_id\":\"S02\",\"session_number\":2," +
                "\"session_kind\":\"follow_up\",\"operator_id\":\"OP03\",\"device_id\":\"Q3-abc\",\"condition_order\":\"LH\"," +
                "\"input_order\":\"HC\",\"collab_order\":[\"collab_human_plus_agent\",\"collab_human_only\",\"collab_agent_continuation\"]," +
                "\"agent_continuation_enabled\":true,\"short_instructions\":false,\"date\":\"2026-12-10\",\"extra\":{\"x\":1}}");
            Assert.IsNotNull(c);
            Assert.IsTrue(c.IsCommand);
            Assert.AreEqual("start_session", c.type);
            var m = c.Meta();
            Assert.AreEqual("P007", m["participant_id"]);
            Assert.AreEqual(2, m["session_number"]);
            Assert.AreEqual("LH", m["condition_order"]);
            Assert.AreEqual(new[] { "collab_human_plus_agent", "collab_human_only", "collab_agent_continuation" }, m["collab_order"]);
            Assert.AreEqual(true, m["agent_continuation_enabled"]);

            var b = WireMessages.Parse("{\"type\":\"beacon\",\"host\":\"192.168.1.20\",\"port\":47000,\"pair\":\"0042\"}");
            Assert.AreEqual(("beacon", 47000, "0042"), (b.type, b.port, b.pair));
            Assert.IsFalse(b.IsCommand);
            Assert.AreEqual("Too far", WireMessages.Parse("{\"type\":\"mark_trial_bad\",\"reason\":\"Too far\"}").reason);
            Assert.IsNull(WireMessages.Parse("not json"));
            Assert.IsNull(WireMessages.Parse("{\"no_type\":1}"));
        }

        [Test] public void Queue_KeepsChainDropsOldSamples()
        {
            var q = new OutQueue(4);
            string S(int i) => $"{{\"type\":\"sample\",\"t\":{i}}}\n";
            string C(int i) => WireMessages.Chain("head.csv", i, i, "h");
            q.Enqueue(S(1)); q.Enqueue(C(1)); q.Enqueue(S(2)); q.Enqueue(S(3));
            q.Enqueue(C(2)); // full: drops sample 1
            q.Enqueue(C(3)); // drops sample 2
            q.Enqueue(C(4)); // drops sample 3
            q.Enqueue(C(5)); // only chain lines left: grows, never drops them
            q.Enqueue(S(9)); // a new sample with no room is dropped instead
            Assert.AreEqual(new[] { C(1), C(2), C(3), C(4), C(5) }, q.Snapshot().ToArray());
            Assert.AreEqual(4, q.Dropped);

            Assert.IsTrue(q.TryDequeue(out var first));
            q.PushFront(first); // failed send goes back first, order kept
            Assert.AreEqual(C(1), q.Snapshot()[0]);
        }

        [Test] public void Queue_ClassifiesDroppableLines()
        {
            Assert.IsTrue(OutQueue.IsDroppable(WireMessages.Status("waiting", "none", "none", "controllers", false, false, 0, 0, 0, "")));
            Assert.IsFalse(OutQueue.IsDroppable(WireMessages.Ack("pause", true, "")));
            Assert.IsFalse(OutQueue.IsDroppable(WireMessages.SessionClosed("u", "{}")));
            Assert.IsFalse(OutQueue.IsDroppable(WireMessages.Event(new EventRecord { @event = "grab" })));
        }
    }
}
