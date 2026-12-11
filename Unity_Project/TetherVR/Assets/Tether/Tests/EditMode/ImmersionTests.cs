using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Tether.Data;
using Tether.World;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Tether.Tests
{
    /// <summary>Needs Scenes/Session.unity built (Tether/Build Scene) before the run.</summary>
    public class ImmersionTests
    {
        const string ScenePath = "Assets/Tether/Scenes/Session.unity";
        ImmersionManager _im;
        HashSet<Transform> _layers;

        [SetUp]
        public void Open()
        {
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            _im = Object.FindFirstObjectByType<ImmersionManager>(FindObjectsInactive.Include);
            Assert.NotNull(_im, "ImmersionManager missing from the Session scene");
            _layers = new HashSet<Transform>(_im.AllLayers().Select(g => g.transform));
        }

        bool InLayer(Transform t)
        {
            for (; t; t = t.parent) if (_layers.Contains(t)) return true;
            return false;
        }

        Dictionary<Transform, string> Snapshot() =>
            Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .Where(t => !InLayer(t) && !(_im.sun && t == _im.sun.transform)) // the sun angle is part of the look
                .ToDictionary(t => t, t =>
                {
                    var c = t.GetComponent<Collider>();
                    return $"{t.position:F5}|{t.rotation:F5}|{t.lossyScale:F5}|{t.gameObject.activeInHierarchy}|" +
                           (c ? $"{c.enabled}|{c.isTrigger}" : "-");
                });

        [Test]
        public void Immersion_DoesNotMoveTaskObjects()
        {
            var before = Snapshot();
            Assert.That(before.Keys.Any(t => t.name == "Table"), "table should be in the task layer");
            Assert.That(before.Keys.Any(t => t.name == "Floor" && t.GetComponent<Collider>()), "floor collider should be in the task layer");

            _im.Apply("low");
            var low = Snapshot();
            _im.Apply("high");
            var high = Snapshot();

            Assert.AreEqual(before.Count, low.Count);
            Assert.AreEqual(before.Count, high.Count);
            foreach (var kv in before)
            {
                Assert.AreEqual(kv.Value, low[kv.Key], $"{kv.Key.name} changed under low");
                Assert.AreEqual(kv.Value, high[kv.Key], $"{kv.Key.name} changed under high");
            }
        }

        [Test]
        public void Immersion_LayersSwitchAndTaskTargetsStayShared()
        {
            _im.Apply("high");
            Assert.That(_im.islandLayer.activeSelf && _im.vegetationLayer.activeSelf && _im.cloudLayer.activeSelf && _im.ambienceLayer.activeSelf);
            Assert.False(_im.roomLayer.activeSelf);
            Assert.AreEqual(CameraClearFlags.Skybox, RenderRequestedClear());
            _im.Apply("low");
            Assert.False(_im.islandLayer.activeSelf || _im.vegetationLayer.activeSelf || _im.skyLayer.activeSelf
                         || _im.cloudLayer.activeSelf || _im.particleLayer.activeSelf || _im.ambienceLayer.activeSelf);
            Assert.True(_im.roomLayer.activeSelf);
            Assert.IsNull(RenderSettings.skybox);

            foreach (var g in Object.FindObjectsByType<GazeTarget>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                Assert.False(InLayer(g.transform), $"gaze target {g.objectId} sits inside an immersion layer");
            foreach (var l in _im.AllLayers())
                Assert.IsEmpty(l.GetComponentsInChildren<Collider>(true), $"{l.name} has colliders (would change physics or gaze)");

            StringAssert.Contains("\"vegetation\"", _im.Details("high"));
            StringAssert.Contains("\"room_shell\"", _im.Details("low"));
        }

        static CameraClearFlags RenderRequestedClear()
        {
            var cam = Object.FindObjectsByType<Camera>(FindObjectsInactive.Include, FindObjectsSortMode.None).FirstOrDefault();
            return cam ? cam.clearFlags : CameraClearFlags.Skybox;
        }
    }
}
