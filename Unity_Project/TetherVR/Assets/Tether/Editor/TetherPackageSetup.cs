// Batch-mode helper: add the XR packages through the Package Manager (it picks the version that
// matches this editor; nothing is pinned by hand), then quit.
//   Unity.exe -batchmode -projectPath <proj> -executeMethod Tether.EditorTools.TetherPackageSetup.AddPackages
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEngine;

namespace Tether.EditorTools
{
    public static class TetherPackageSetup
    {
        static readonly string[] Packages =
        {
            "com.unity.xr.management",
            "com.unity.xr.openxr",
            "com.unity.xr.interaction.toolkit",
            "com.unity.xr.hands",
            "com.unity.test-framework",
        };

        static AddAndRemoveRequest _req;

        public static void AddPackages()
        {
            _req = Client.AddAndRemove(Packages, null);
            EditorApplication.update += Poll;
        }

        static void Poll()
        {
            if (!_req.IsCompleted) return;
            EditorApplication.update -= Poll;
            if (_req.Status == StatusCode.Success)
            {
                foreach (var p in _req.Result) Debug.Log($"[Tether] package {p.name} {p.version}");
                EditorApplication.Exit(0);
            }
            else
            {
                Debug.LogError($"[Tether] package add failed: {_req.Error?.message}");
                EditorApplication.Exit(1);
            }
        }
    }
}
