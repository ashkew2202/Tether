// Batch-mode project setup for Tether VR. Idempotent: safe to run again.
//   -executeMethod Tether.EditorTools.TetherXRSetup.Configure     OpenXR loaders + features, player settings
//   -executeMethod Tether.EditorTools.TetherXRSetup.ImportSamples XRI Starter Assets + Hands demo (rig with controllers and hands)
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;

namespace Tether.EditorTools
{
    public static class TetherXRSetup
    {
        const string XrDir = "Assets/XR";
        const string PerTargetPath = XrDir + "/XRGeneralSettingsPerBuildTarget.asset";

        // OpenXR features by class name (matched by name so this file compiles without every feature's assembly)
        static readonly string[] Common =
        {
            "OculusTouchControllerProfile",  // Quest Touch controllers
            "HandInteractionProfile",         // XR_EXT_hand_interaction
            "HandTracking",                   // XR Hands joint data
            "MetaHandTrackingAim",            // pinch strength / aim pose
        };
        static readonly string[] AndroidOnly = { "MetaQuestFeature" };

        public static void Configure()
        {
            Directory.CreateDirectory(XrDir);
            var perTarget = AssetDatabase.LoadAssetAtPath<XRGeneralSettingsPerBuildTarget>(PerTargetPath);
            if (perTarget == null)
            {
                perTarget = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
                AssetDatabase.CreateAsset(perTarget, PerTargetPath);
            }
            EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, perTarget, true);

            foreach (var group in new[] { BuildTargetGroup.Standalone, BuildTargetGroup.Android })
            {
                var gs = perTarget.SettingsForBuildTarget(group);
                if (gs == null)
                {
                    gs = ScriptableObject.CreateInstance<XRGeneralSettings>();
                    gs.name = $"{group} Settings";
                    var mgr = ScriptableObject.CreateInstance<XRManagerSettings>();
                    mgr.name = $"{group} Providers";
                    gs.Manager = mgr;
                    AssetDatabase.AddObjectToAsset(gs, perTarget);
                    AssetDatabase.AddObjectToAsset(mgr, perTarget);
                    perTarget.SetSettingsForBuildTarget(group, gs);
                }
                gs.InitManagerOnStart = true;
                if (!gs.Manager.activeLoaders.Any(l => l is OpenXRLoader))
                    XRPackageMetadataStore.AssignLoader(gs.Manager, typeof(OpenXRLoader).FullName, group);
                EditorUtility.SetDirty(gs);
                EditorUtility.SetDirty(gs.Manager);
                EnableFeatures(group, group == BuildTargetGroup.Android ? Common.Concat(AndroidOnly) : Common);
            }
            EditorUtility.SetDirty(perTarget);

            // Player settings (plan Task 8): package name, ARM64, IL2CPP, Quest-friendly defaults
            PlayerSettings.companyName = "Tether";
            PlayerSettings.productName = "Tether VR";
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, "com.tether.vr");
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Standalone, "com.tether.vr");
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel32;
            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.runInBackground = true;
            PlayerSettings.defaultScreenWidth = 1280;
            PlayerSettings.defaultScreenHeight = 720;
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;

            AssetDatabase.SaveAssets();
            Debug.Log("[Tether] XR configured: OpenXR on Standalone + Android");
        }

        static void EnableFeatures(BuildTargetGroup group, IEnumerable<string> names)
        {
            UnityEditor.XR.OpenXR.Features.FeatureHelpers.RefreshFeatures(group);
            var settings = OpenXRSettings.GetSettingsForBuildTargetGroup(group);
            if (settings == null) { Debug.LogError($"[Tether] no OpenXR settings for {group}"); return; }
            var want = new HashSet<string>(names);
            foreach (var f in settings.GetFeatures())
            {
                if (!want.Contains(f.GetType().Name)) continue;
                f.enabled = true;
                EditorUtility.SetDirty(f);
                want.Remove(f.GetType().Name);
                Debug.Log($"[Tether] {group}: enabled {f.GetType().Name}");
            }
            foreach (var missing in want) Debug.LogWarning($"[Tether] {group}: feature {missing} not found");
            EditorUtility.SetDirty(settings);
        }

        // --- samples -----------------------------------------------------------------------------
        public static void ImportSamples()
        {
            Import("com.unity.xr.interaction.toolkit", "Starter Assets");
            Import("com.unity.xr.hands", "HandVisualizer");
            Import("com.unity.xr.interaction.toolkit", "Hands Interaction Demo");
            AssetDatabase.Refresh();
            Debug.Log("[Tether] samples imported");
        }

        static void Import(string package, string sampleName)
        {
            var info = UnityEditor.PackageManager.PackageInfo.FindForPackageName(package);
            var sample = UnityEditor.PackageManager.UI.Sample.FindByPackage(package, info.version)
                .FirstOrDefault(s => s.displayName == sampleName);
            if (string.IsNullOrEmpty(sample.displayName)) { Debug.LogError($"[Tether] sample {sampleName} not found in {package}"); return; }
            if (sample.isImported) { Debug.Log($"[Tether] sample {sampleName} already imported"); return; }
            sample.Import(UnityEditor.PackageManager.UI.Sample.ImportOptions.OverridePreviousImports);
            Debug.Log($"[Tether] imported sample {sampleName} -> {sample.importPath}");
        }
    }
}
