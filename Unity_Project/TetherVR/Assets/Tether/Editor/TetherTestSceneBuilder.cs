// Builds the XR smoke-test scene, the Session scene (flow + panels), and Windows players that run on
// the Quest over Link.
//   -executeMethod Tether.EditorTools.TetherTestSceneBuilder.BuildScene | BuildSessionScene
//   -executeMethod Tether.EditorTools.TetherTestSceneBuilder.BuildWindows | BuildWindowsSession
using System.IO;
using Tether.XRTest;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace Tether.EditorTools
{
    public static class TetherTestSceneBuilder
    {
        const string ScenePath = "Assets/Tether/Scenes/XRTest.unity";
        const string SessionScenePath = "Assets/Tether/Scenes/Session.unity";
        const string TaskConfigPath = "Assets/Tether/Config/TaskConfig.asset";
        const string MatDir = "Assets/Tether/Materials";
        const string RigPath = "Assets/Samples/XR Interaction Toolkit/3.7.0/Hands Interaction Demo/Prefabs/XR Origin Hands (XR Rig).prefab";

        static Material Mat(string name, Color c, float smooth = 0.4f)
        {
            Directory.CreateDirectory(MatDir);
            string p = $"{MatDir}/{name}.mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(p);
            if (m == null)
            {
                m = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                AssetDatabase.CreateAsset(m, p);
            }
            m.SetColor("_BaseColor", c);
            m.SetFloat("_Smoothness", smooth);
            EditorUtility.SetDirty(m);
            return m;
        }

        static GameObject Box(string name, Vector3 pos, Vector3 scale, Material m, Transform parent = null)
        {
            var g = GameObject.CreatePrimitive(PrimitiveType.Cube);
            g.name = name;
            g.transform.SetParent(parent, false);
            g.transform.position = pos;
            g.transform.localScale = scale;
            g.GetComponent<Renderer>().sharedMaterial = m;
            return g;
        }

        [MenuItem("Tether/Build XR Test Scene")] public static void BuildScene() => Build(false);
        [MenuItem("Tether/Build Scene")] public static void BuildSessionScene() => Build(true);

        static void Build(bool session)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath)!);
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var white = Mat("White", new Color(0.93f, 0.93f, 0.91f), 0.55f);
            var black = Mat("Black", new Color(0.05f, 0.05f, 0.05f), 0.6f);
            var floorM = Mat("Floor", new Color(0.16f, 0.16f, 0.16f), 0.15f);
            var greyM = Mat("Grey", new Color(0.55f, 0.55f, 0.53f), 0.3f);

            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.42f, 0.42f, 0.42f);
            RenderSettings.skybox = null;
            RenderSettings.fog = true;
            RenderSettings.fogColor = new Color(0.07f, 0.07f, 0.07f);
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogStartDistance = 6f;
            RenderSettings.fogEndDistance = 22f;

            var light = new GameObject("Key Light").AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.1f;
            light.shadows = LightShadows.Soft;
            light.transform.rotation = Quaternion.Euler(50f, -30f, 0f);

            var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
            floor.name = "Floor";
            floor.transform.localScale = new Vector3(4f, 1f, 4f);
            floor.GetComponent<Renderer>().sharedMaterial = floorM;

            // 2 x 2 m play area outline (thin white strips on the floor)
            var area = new GameObject("Play Area").transform;
            foreach (var (p, s) in new[] {
                (new Vector3(0, 0.002f, 1), new Vector3(2.02f, 0.004f, 0.02f)),
                (new Vector3(0, 0.002f, -1), new Vector3(2.02f, 0.004f, 0.02f)),
                (new Vector3(1, 0.002f, 0), new Vector3(0.02f, 0.004f, 2.02f)),
                (new Vector3(-1, 0.002f, 0), new Vector3(0.02f, 0.004f, 2.02f)) })
                Object.DestroyImmediate(Box("Edge", p, s, white, area).GetComponent<Collider>());

            // table in front of the participant
            var table = new GameObject("Table").transform;
            Box("Top", new Vector3(0, 0.76f, 0.55f), new Vector3(1.0f, 0.04f, 0.5f), greyM, table);
            foreach (var x in new[] { -0.46f, 0.46f })
            foreach (var z in new[] { 0.34f, 0.76f })
                Box("Leg", new Vector3(x, 0.37f, z), new Vector3(0.04f, 0.74f, 0.04f), black, table);

            // grabbable cubes (XR test scene only; the session scene has the activities)
            if (!session)
            {
            var cubes = new GameObject("Grab Cubes").transform;
            float[] xs = { -0.3f, -0.1f, 0.1f, 0.3f };
            foreach (var x in xs)
            {
                var c = Box("Cube", new Vector3(x, 0.82f, 0.5f), Vector3.one * 0.065f, white, cubes);
                var rb = c.AddComponent<Rigidbody>();
                rb.mass = 0.2f;
                rb.interpolation = RigidbodyInterpolation.Interpolate;
                rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
                var gi = c.AddComponent<XRGrabInteractable>();
                gi.throwOnDetach = true;
            }
            }

            Text text = null;
            if (!session)
            {
            // instruction panel (world-space UI, legacy font: no extra assets needed)
            var canvasGo = new GameObject("Instruction Panel", typeof(Canvas), typeof(CanvasScaler));
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            var rt = (RectTransform)canvasGo.transform;
            rt.sizeDelta = new Vector2(1000, 760);
            rt.position = new Vector3(0, 1.55f, 1.5f);
            rt.localScale = Vector3.one * 0.001f;
            var bg = new GameObject("Background", typeof(Image)).GetComponent<Image>();
            bg.transform.SetParent(canvasGo.transform, false);
            bg.color = new Color(0.02f, 0.02f, 0.02f, 0.92f);
            Stretch((RectTransform)bg.transform, 0);
            var border = new GameObject("Border", typeof(Outline), typeof(Image));
            border.transform.SetParent(canvasGo.transform, false);
            border.GetComponent<Image>().color = new Color(0, 0, 0, 0);
            var ol = border.GetComponent<Outline>();
            ol.effectColor = Color.white; ol.effectDistance = new Vector2(2, 2);
            Stretch((RectTransform)border.transform, 0);
            text = new GameObject("Text", typeof(Text)).GetComponent<Text>();
            text.transform.SetParent(canvasGo.transform, false);
            Stretch((RectTransform)text.transform, 48);
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = 34;
            text.lineSpacing = 1.15f;
            text.color = Color.white;
            text.alignment = TextAnchor.UpperLeft;
            text.text = "TETHER  ·  XR TEST\n\nStarting…";
            }

            // XR rig: controllers + hands
            var rigPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(RigPath);
            var rig = (GameObject)PrefabUtility.InstantiatePrefab(rigPrefab);
            rig.transform.position = Vector3.zero;
            // smooth (continuous) turning on the thumbstick instead of 45° snaps
            foreach (var mb in rig.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                var so = new SerializedObject(mb);
                bool changed = false;
                var smooth = so.FindProperty("m_SmoothTurnEnabled");
                if (smooth != null) { smooth.boolValue = true; changed = true; }
                if (mb.GetType().Name == "ContinuousTurnProvider")
                {
                    var speed = so.FindProperty("m_TurnSpeed");
                    if (speed != null) { speed.floatValue = 90f; changed = true; }
                }
                if (changed) { so.ApplyModifiedPropertiesWithoutUndo(); Debug.Log($"[Tether] smooth turn set on {mb.GetType().Name} ({mb.name})"); }
            }
            foreach (var cam in rig.GetComponentsInChildren<Camera>(true))
            {
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.07f, 0.07f, 0.07f);
            }

            // data core: recorder + samplers + monitor link
            var data = new GameObject("Tether Data");
            var rec = data.AddComponent<Tether.Data.SessionRecorder>();
            data.AddComponent<Tether.Data.TrackingSampler>();
            data.AddComponent<Tether.Data.HandSampler>();
            data.AddComponent<Tether.Data.HeadGazeTracker>();
            data.AddComponent<Tether.Data.PerfLog>();
            var link = data.AddComponent<Tether.Net.MonitorLink>();
            link.recorder = rec;

            if (!session)
            {
                var test = new GameObject("Tether XR Test").AddComponent<TetherXRTest>();
                test.panel = text;
                test.white = white;
                test.black = black;
                var demo = data.AddComponent<TetherRecordingDemo>();
                demo.recorder = rec;
                demo.link = link;
                test.recording = demo;
            }
            else
            {
                // XR UI input: controller rays and finger pokes press world-space buttons (mouse too, for testing)
                new GameObject("EventSystem", typeof(UnityEngine.EventSystems.EventSystem),
                    typeof(UnityEngine.XR.Interaction.Toolkit.UI.XRUIInputModule));

                Directory.CreateDirectory(Path.GetDirectoryName(TaskConfigPath)!);
                var cfg = AssetDatabase.LoadAssetAtPath<Tether.Flow.TaskConfig>(TaskConfigPath);
                if (cfg == null)
                {
                    cfg = ScriptableObject.CreateInstance<Tether.Flow.TaskConfig>();
                    AssetDatabase.CreateAsset(cfg, TaskConfigPath);
                }

                var panels = new GameObject("Participant Panels").transform;
                panels.position = new Vector3(0, 1.45f, 1.35f);
                var instr = new GameObject("Instruction Panel").AddComponent<Tether.UI.InstructionPanel>();
                instr.transform.SetParent(panels, false);
                var quest = new GameObject("Questionnaire Panel").AddComponent<Tether.UI.QuestionnairePanel>();
                quest.transform.SetParent(panels, false);
                var wait = new GameObject("Waiting Room Panel").AddComponent<Tether.UI.WaitingRoomPanel>();
                wait.transform.SetParent(panels, false);
                wait.link = link;

                var glow = Mat("Glow", new Color(1f, 0.82f, 0.35f), 0.5f);
                glow.EnableKeyword("_EMISSION");
                glow.SetColor("_EmissionColor", new Color(1f, 0.82f, 0.35f) * 1.6f);
                glow.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
                EditorUtility.SetDirty(glow);

                var flow = data.AddComponent<Tether.Flow.SessionFlow>();
                flow.recorder = rec;
                flow.link = link;
                flow.taskConfig = cfg;
                flow.instructions = instr;
                flow.questionnaire = quest;
                flow.waitingRoom = wait;

                var director = data.AddComponent<Tether.Activities.ActivityDirector>();
                director.flow = flow;
                director.recorder = rec;
                director.baseMaterial = white;
                director.glowMaterial = glow;
                director.table = GameObject.Find("Table");

                // immersion layers (sky island / grey room); the shared Floor keeps only its collider
                floor.GetComponent<Renderer>().enabled = false;
                RenderSettings.sun = light;
                var im = SkyIslandBuilder.Build(light, Mat);
                im.flow = flow;
                im.recorder = rec;
                im.Apply("none");
            }

            string path = session ? SessionScenePath : ScenePath;
            EditorSceneManager.SaveScene(scene, path);
            var list = new System.Collections.Generic.List<EditorBuildSettingsScene>();
            foreach (var sp in new[] { SessionScenePath, ScenePath })
                if (File.Exists(sp)) list.Add(new EditorBuildSettingsScene(sp, true));
            EditorBuildSettings.scenes = list.ToArray();
            AssetDatabase.SaveAssets();
            Debug.Log("[Tether] scene saved: " + path);
        }

        static void Stretch(RectTransform r, float pad)
        {
            r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one;
            r.offsetMin = new Vector2(pad, pad); r.offsetMax = new Vector2(-pad, -pad);
        }

        public static void BuildWindows() => BuildWin(ScenePath, "Builds/Win/TetherVR.exe");
        public static void BuildWindowsSession() => BuildWin(SessionScenePath, "Builds/WinSession/TetherVR.exe");

        /// <summary>Quest APK of the Session scene (run with -buildTarget Android). Release build, not development.</summary>
        [MenuItem("Tether/Build Quest APK")]
        public static void BuildAndroid()
        {
            string outPath = Path.GetFullPath("Builds/Android/TetherVR.apk");
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            EditorUserBuildSettings.buildAppBundle = false;
            PlayerSettings.enableFrameTimingStats = true;
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { SessionScenePath },
                locationPathName = outPath,
                target = BuildTarget.Android,
                targetGroup = BuildTargetGroup.Android,
                options = BuildOptions.None,
            });
            Debug.Log($"[Tether] build {report.summary.result}: {outPath} ({report.summary.totalErrors} errors, {report.summary.totalSize / 1048576} MB)");
            if (Application.isBatchMode) EditorApplication.Exit(report.summary.result == BuildResult.Succeeded ? 0 : 1);
        }

        static void BuildWin(string scenePath, string exe)
        {
            PlayerSettings.enableFrameTimingStats = true;
            string outPath = Path.GetFullPath(exe);
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { scenePath },
                locationPathName = outPath,
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
                options = BuildOptions.None,
            });
            Debug.Log($"[Tether] build {report.summary.result}: {outPath} ({report.summary.totalErrors} errors)");
            EditorApplication.Exit(report.summary.result == BuildResult.Succeeded ? 0 : 1);
        }
    }
}
