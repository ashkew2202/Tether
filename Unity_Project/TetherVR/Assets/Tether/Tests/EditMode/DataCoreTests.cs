using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using NUnit.Framework;
using Tether.Data;
using UnityEngine;

namespace Tether.Tests
{
    public class DataCoreTests
    {
        [Serializable] class Vector { public string filename; public string h0; public string[] blocks_b64; public string[] expected_hex; }
        [Serializable] class Vectors { public string description; public Vector[] vectors; }

        string _dir;

        [SetUp] public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "tether_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SessionContext.Reset();
            SessionContext.Anchor(100.0, new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc));
        }

        [TearDown] public void TearDown()
        {
            try { Directory.Delete(_dir, true); } catch { /* temp */ }
        }

        static string RepoFile(string rel) =>
            Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "..", rel));

        // ------------------------------------------------------------------ hash chain
        [Test] public void HashChain_MatchesSharedVectors()
        {
            var json = File.ReadAllText(RepoFile("docs/test_vectors/hashchain.json"));
            var v = JsonUtility.FromJson<Vectors>(json);
            Assert.That(v.vectors.Length, Is.GreaterThanOrEqualTo(3));
            foreach (var vec in v.vectors)
            {
                var chain = new HashChain(vec.filename);
                Assert.AreEqual(vec.h0, chain.Hex, vec.filename + " h0");
                for (int i = 0; i < vec.blocks_b64.Length; i++)
                    Assert.AreEqual(vec.expected_hex[i], chain.Update(Convert.FromBase64String(vec.blocks_b64[i])), $"{vec.filename} block {i + 1}");
                Assert.AreEqual(vec.blocks_b64.Length, chain.N);
            }
        }

        // ------------------------------------------------------------------ writer
        [Test] public void Writer_WritesHeaderFirst_AndChainsEachFlush()
        {
            var path = Path.Combine(_dir, "head.csv");
            var got = new List<(int n, long bytes, string hash)>();
            var w = new CsvStreamWriter(path, "a,b", (f, n, b, h) => { Assert.AreEqual("head.csv", f); got.Add((n, b, h)); }, TimeSpan.Zero);
            Assert.IsTrue(w.Flush(), "first flush writes the header even with no rows");
            Assert.IsFalse(w.Flush(), "nothing queued: no empty block");
            w.Append("1.00000,x", 1.0);
            w.Append("2.00000,y", 2.0);
            Assert.IsTrue(w.Flush());
            w.Append("3.00000,z", 3.0);
            var s = w.Close();

            var bytes = File.ReadAllBytes(path);
            Assert.AreEqual("a,b\n1.00000,x\n2.00000,y\n3.00000,z\n", Encoding.UTF8.GetString(bytes));
            Assert.AreEqual(3, got.Count);
            Assert.AreEqual(new[] { 1, 2, 3 }, got.Select(g => g.n).ToArray());
            Assert.AreEqual(bytes.Length, got[2].bytes);

            // re-chain the file at the reported block boundaries, as the monitor's verifier does
            var chain = new HashChain("head.csv");
            long start = 0;
            foreach (var g in got)
            {
                Assert.AreEqual(g.hash, chain.Update(bytes, (int)start, (int)(g.bytes - start)));
                start = g.bytes;
            }
            Assert.AreEqual(3, s.Rows);
            Assert.AreEqual(bytes.Length, s.Bytes);
            Assert.AreEqual(3, s.ChainBlocks);
            Assert.AreEqual(got[2].hash, s.ChainFinal);
            using var sha = SHA256.Create();
            Assert.AreEqual(HashChain.ToHex(sha.ComputeHash(bytes)), s.Sha256);
            Assert.AreEqual(1.0, s.FirstT);
            Assert.AreEqual(3.0, s.LastT);
        }

        [Test] public void Writer_BackgroundThreadFlushes()
        {
            var path = Path.Combine(_dir, "events.csv");
            int blocks = 0;
            var w = new CsvStreamWriter(path, "h", (f, n, b, h) => Interlocked.Increment(ref blocks), TimeSpan.FromMilliseconds(50));
            w.Append("r1", 1);
            Thread.Sleep(400);
            Assert.That(Volatile.Read(ref blocks), Is.GreaterThanOrEqualTo(1));
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var rd = new StreamReader(fs))
                Assert.AreEqual("h\nr1\n", rd.ReadToEnd(), "flushed bytes readable while still recording");
            w.Close();
        }

        [Test] public void Writer_NeverOverwritesAnExistingFile()
        {
            var path = Path.Combine(_dir, "gaze.csv");
            File.WriteAllText(path, "keep me");
            Assert.Throws<IOException>(() => new CsvStreamWriter(path, "h", null, TimeSpan.Zero));
            Assert.AreEqual("keep me", File.ReadAllText(path));
        }

        [Test] public void Writer_RowsWrittenEvenWhenUntracked()
        {
            int cols = Schema.Headers["controllers.csv"].Length;
            var row = Rows.Controller(SessionContext.Common(101.0), "left", default);
            var cells = row.Split(',');
            Assert.AreEqual(cols, cells.Length);
            Assert.AreEqual("left", cells[7]);
            Assert.AreEqual("0", cells[cols - 1]);
            Assert.IsTrue(cells.Skip(8).Take(22).All(c => c == ""), "untracked controller cells are empty");

            var head = Rows.Head(SessionContext.Common(101.0), new PoseSample { Tracked = false, Rotation = Quaternion.identity });
            var hc = head.Split(',');
            Assert.AreEqual(Schema.Headers["head.csv"].Length, hc.Length);
            Assert.AreEqual("0", hc[hc.Length - 1]);
        }

        // ------------------------------------------------------------------ rows
        [Test] public void CommonPrefix_TimeBase()
        {
            SessionContext.Frame = 42;
            SessionContext.Phase = "task"; SessionContext.ConditionId = "high"; SessionContext.TaskId = "manipulation";
            SessionContext.InputMode = "hands";
            var c = SessionContext.Common(102.5).ToString().Split(',');
            Assert.AreEqual("102.50000", c[0]);
            long anchor = new DateTimeOffset(new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
            Assert.AreEqual((anchor + 2500).ToString(CultureInfo.InvariantCulture), c[1]);
            Assert.AreEqual(new[] { "42", "task", "high", "manipulation", "hands" }, c.Skip(2).ToArray());
        }

        [Test] public void HandRow_Has251ColumnsAndJointOrder()
        {
            var hdr = Schema.Headers["hands.csv"];
            Assert.AreEqual(251, hdr.Length);
            Assert.AreEqual("wrist_px", hdr[17]);
            Assert.AreEqual("palm_px", hdr[26]);
            Assert.AreEqual("little_tip_valid", hdr[250]);

            var joints = new JointSample[26];
            for (int i = 0; i < 26; i++) joints[i] = new JointSample { Valid = true, Position = new Vector3(i, 0, 0), Rotation = Quaternion.identity, Radius = 0.01f };
            var row = Rows.Hand(SessionContext.Common(103.0), "right", new HandSample
            {
                Tracked = true, AimValid = true, Pinch = 0.25f, PalmVelocity = new Vector3(0, 1, 0), PalmAngSpeed = 5f,
                VelocityFromDevice = true, Joints = joints,
            }).Split(',');
            Assert.AreEqual(251, row.Length);
            Assert.AreEqual("right", row[7]);
            Assert.AreEqual("1", row[8]);
            Assert.AreEqual("0.25000", row[10]);
            Assert.AreEqual("device", row[16]);
            Assert.AreEqual("0.00000", row[17]);          // wrist_px = joint 0
            Assert.AreEqual("25.00000", row[17 + 25 * 9]); // little_tip_px = joint 25
            Assert.AreEqual("1", row[250]);
        }

        [Test] public void HandRow_UntrackedWritesEmptyCells()
        {
            var row = Rows.Hand(SessionContext.Common(104.0), "left", new HandSample { Tracked = false }).Split(',');
            Assert.AreEqual(251, row.Length);
            Assert.AreEqual(new[] { "left", "0", "0", "", "", "", "", "", "", "" }, row.Skip(7).Take(10).ToArray());
            for (int j = 0; j < 26; j++)
            {
                var cells = row.Skip(17 + j * 9).Take(9).ToArray();
                Assert.IsTrue(cells.Take(8).All(c => c == ""), $"joint {j} cells empty");
                Assert.AreEqual("0", cells[8], $"joint {j} valid=0");
            }
        }

        [Test] public void GazeAndEventRows_MatchHeaders()
        {
            var g = Rows.Gaze(SessionContext.Common(105.0), new GazeSample
            {
                Origin = Vector3.up, Direction = Vector3.forward, HitObjectId = "cube_1", HitCategory = "object",
                Hit = new Vector3(0, 1, 2), Distance = 2f, DwellMs = 120,
            }).Split(',');
            Assert.AreEqual(Schema.Headers["gaze.csv"].Length, g.Length);
            Assert.AreEqual("0", g[20]); // eye_gaze_available
            var e = Rows.Event(SessionContext.Common(105.0), "grab", "cube_1", "human", "none", "{\"hand\":\"left\",\"n\":1}");
            Assert.IsTrue(e.EndsWith(",grab,cube_1,human,none,\"{\"\"hand\"\":\"\"left\"\",\"\"n\"\":1}\""), e);
        }

        [Test] public void Writer_InvariantCultureDecimals()
        {
            var old = Thread.CurrentThread.CurrentCulture;
            try
            {
                Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
                Assert.AreEqual("1.50000", Csv.F5(1.5));
                Assert.AreEqual("-0.12346", Csv.F5(-0.123456f));
                var head = Rows.Head(SessionContext.Common(106.25), new PoseSample { Tracked = true, Position = new Vector3(1.5f, 2, 3), Rotation = Quaternion.identity });
                Assert.AreEqual(Schema.Headers["head.csv"].Length, head.Split(',').Length);
                StringAssert.StartsWith("106.25000,", head);
                StringAssert.Contains("1.50000,2.00000,3.00000", head);
                Assert.AreEqual("{\"x\":1.5,\"n\":null}", Json.Write(Json.Obj(("x", 1.5), ("n", null))));
            }
            finally { Thread.CurrentThread.CurrentCulture = old; }
        }

        [Test] public void Csv_QuotesLikePython()
        {
            Assert.AreEqual("plain", Csv.Escape("plain"));
            Assert.AreEqual("\"a,b\"", Csv.Escape("a,b"));
            Assert.AreEqual("\"say \"\"hi\"\"\"", Csv.Escape("say \"hi\""));
            Assert.AreEqual("", Csv.Escape(null));
        }

        // ------------------------------------------------------------------ motion
        [Test] public void AngularVelocity_90DegPerSecondYaw()
        {
            var w = MotionMath.AngularVelocityDeg(Quaternion.identity, Quaternion.Euler(0, 9, 0), 0.1);
            Assert.AreEqual(0f, w.x, 1e-3f);
            Assert.AreEqual(90f, w.y, 0.05f);
            Assert.AreEqual(0f, w.z, 1e-3f);
            // shortest arc: 350 deg is -10 deg
            var back = MotionMath.AngularVelocityDeg(Quaternion.identity, Quaternion.Euler(0, 350, 0), 1.0);
            Assert.AreEqual(-10f, back.y, 0.05f);
        }

        [Test] public void LinearVelocity_ZeroDt_ReturnsZero()
        {
            Assert.AreEqual(Vector3.zero, MotionMath.LinearVelocity(Vector3.zero, Vector3.one, 0));
            Assert.AreEqual(Vector3.zero, MotionMath.AngularVelocityDeg(Quaternion.identity, Quaternion.Euler(0, 90, 0), 0));
            var v = MotionMath.LinearVelocity(Vector3.zero, new Vector3(0, 0, 0.5f), 0.25);
            Assert.AreEqual(2f, v.z, 1e-5f);
        }

        [Test] public void Pinch_FromDistance()
        {
            Assert.AreEqual(0f, MotionMath.PinchFromDistance(0.06f));
            Assert.AreEqual(1f, MotionMath.PinchFromDistance(0.005f));
            Assert.AreEqual(0.5f, MotionMath.PinchFromDistance(0.03f), 1e-5f);
        }

        [Test] public void Schema_MatchesPythonEventList()
        {
            var py = File.ReadAllText(RepoFile("Monitor/tether_monitor/schema.py"));
            foreach (var e in Schema.Events) StringAssert.Contains($"\"{e}\"", py, $"event {e} missing from schema.py");
            foreach (var j in Schema.Joints) StringAssert.Contains($"\"{j}\"", py);
        }
    }
}
