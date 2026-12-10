// Renders the Session scene in both immersion conditions to PNGs, for checking the look without a headset.
//   -executeMethod Tether.EditorTools.ImmersionPreview.Render -tetherPreviewDir <folder>
using System.IO;
using Tether.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Tether.EditorTools
{
    public static class ImmersionPreview
    {
        public static void Render()
        {
            var args = System.Environment.GetCommandLineArgs();
            string dir = Path.GetFullPath("Builds/Preview");
            for (int i = 0; i < args.Length - 1; i++) if (args[i] == "-tetherPreviewDir") dir = args[i + 1];
            Directory.CreateDirectory(dir);
            EditorSceneManager.OpenScene("Assets/Tether/Scenes/Session.unity");
            var im = Object.FindFirstObjectByType<ImmersionManager>(FindObjectsInactive.Include);
            foreach (var o in Object.FindObjectsByType<Unity.XR.CoreUtils.XROrigin>(FindObjectsSortMode.None)) o.gameObject.SetActive(false);
            var cam = new GameObject("Preview Camera").AddComponent<Camera>();
            cam.fieldOfView = 90;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 400;
            var views = new (string name, Vector3 pos, Vector3 euler)[]
            {
                ("front", new Vector3(0, 1.6f, -0.2f), new Vector3(12, 0, 0)),
                ("back", new Vector3(0, 1.6f, 0.2f), new Vector3(5, 180, 0)),
                ("side", new Vector3(0.3f, 1.6f, 0), new Vector3(8, 255, 0)),
                ("outside", new Vector3(14, 6, -16), new Vector3(14, -40, 0)),
            };
            foreach (var cond in new[] { "high", "low" })
            {
                im.Apply(cond);
                foreach (var v in views)
                {
                    cam.transform.SetPositionAndRotation(v.pos, Quaternion.Euler(v.euler));
                    cam.clearFlags = cond == "high" ? CameraClearFlags.Skybox : CameraClearFlags.SolidColor;
                    cam.backgroundColor = im.lowBackground;
                    var rt = new RenderTexture(1280, 720, 24) { antiAliasing = 4 };
                    cam.targetTexture = rt;
                    cam.Render();
                    RenderTexture.active = rt;
                    var tex = new Texture2D(1280, 720, TextureFormat.RGB24, false);
                    tex.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
                    tex.Apply();
                    File.WriteAllBytes(Path.Combine(dir, $"{cond}_{v.name}.png"), tex.EncodeToPNG());
                    RenderTexture.active = null;
                    cam.targetTexture = null;
                    Object.DestroyImmediate(rt);
                    Object.DestroyImmediate(tex);
                }
            }
            Debug.Log("[Tether] preview written to " + dir);
        }
    }
}
