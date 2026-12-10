// Switches the world between the two immersion conditions by toggling layers only. The task layer
// (table, task objects, panels, Pip, floor collider, gaze targets) is never touched, so positions,
// colliders and instructions are identical in both conditions.
//   high: sunset sky, the island, vegetation, clouds, particles, spatial ambience, object sounds, haptics
//   low:  grey room of the same footprint, flat neutral light, silence, no haptics
// Before a session and between sessions the neutral (low) look is shown.
using System.Collections.Generic;
using Tether.Data;
using Tether.Flow;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.Interaction.Toolkit.Feedback;

namespace Tether.World
{
    public class ImmersionManager : MonoBehaviour
    {
        [Header("Layers")]
        public GameObject skyLayer;          // distant islands, sun disc
        public GameObject islandLayer;       // island body, grass
        public GameObject vegetationLayer;   // trees, rocks, flowers
        public GameObject cloudLayer;
        public GameObject particleLayer;
        public GameObject ambienceLayer;     // spatial wind + birds
        public GameObject roomLayer;         // low: grey room shell

        [Header("Look")]
        public Light sun;
        public Material skyboxHigh;
        public Color lowBackground = new(0.56f, 0.56f, 0.56f);

        [Header("Feedback (high only)")]
        public AudioClip pickupClip;
        public AudioClip placeClip;

        public SessionFlow flow;
        public SessionRecorder recorder;

        public string Condition { get; private set; } = "none";
        public bool High => Condition == "high";

        public static readonly string[] HighLayers =
            { "sky", "island", "vegetation", "clouds", "particles", "ambient_audio", "object_sounds", "haptics" };
        public static readonly string[] LowLayers = { "room_shell", "flat_lighting" };

        void Awake()
        {
            if (!flow) flow = FindFirstObjectByType<SessionFlow>();
            if (!recorder) recorder = FindFirstObjectByType<SessionRecorder>();
            if (flow)
            {
                flow.ConditionApplied += Apply;
                flow.ImmersionDetails = Details;
            }
            if (recorder) recorder.EventLogged += OnEvent;
        }

        void Start() => Apply("none");

        public string Details(string condition)
            => Json.Write(Json.Obj(("layers", condition == "high" ? HighLayers : LowLayers)));

        /// <summary>high | low | none (none = the neutral look between sessions).</summary>
        public void Apply(string condition)
        {
            Condition = condition;
            bool high = condition == "high";
            foreach (var g in new[] { skyLayer, islandLayer, vegetationLayer, cloudLayer, particleLayer, ambienceLayer })
                if (g) g.SetActive(high);
            if (roomLayer) roomLayer.SetActive(!high);

            if (high)
            {
                RenderSettings.skybox = skyboxHigh;
                RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
                RenderSettings.ambientSkyColor = new Color(0.72f, 0.74f, 0.86f);
                RenderSettings.ambientEquatorColor = new Color(0.86f, 0.72f, 0.6f);
                RenderSettings.ambientGroundColor = new Color(0.36f, 0.38f, 0.3f);
                RenderSettings.fog = true;
                RenderSettings.fogMode = FogMode.Linear;
                RenderSettings.fogColor = new Color(0.96f, 0.78f, 0.68f);
                RenderSettings.fogStartDistance = 40f;
                RenderSettings.fogEndDistance = 180f;
                if (sun)
                {
                    sun.color = new Color(1f, 0.78f, 0.56f);
                    sun.intensity = 1.6f;
                    sun.shadows = LightShadows.Soft;
                    sun.transform.rotation = Quaternion.Euler(17f, 150f, 0f); // late-afternoon sun in front-left, lights what the participant faces
                }
            }
            else
            {
                RenderSettings.skybox = null;
                RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
                RenderSettings.ambientLight = new Color(0.62f, 0.62f, 0.62f);
                RenderSettings.fog = false;
                if (sun)
                {
                    sun.color = Color.white;
                    sun.intensity = 0.55f;
                    sun.shadows = LightShadows.None;
                    sun.transform.rotation = Quaternion.Euler(70f, 0f, 0f);
                }
            }
            foreach (var cam in Camera.allCameras)
            {
                cam.clearFlags = high ? CameraClearFlags.Skybox : CameraClearFlags.SolidColor;
                cam.backgroundColor = lowBackground;
            }
            DynamicGI.UpdateEnvironment();

            // the rig's built-in grab haptics and interaction sounds follow the condition
            foreach (var h in FindObjectsByType<SimpleHapticFeedback>(FindObjectsInactive.Include, FindObjectsSortMode.None)) h.enabled = high;
            foreach (var a in FindObjectsByType<SimpleAudioFeedback>(FindObjectsInactive.Include, FindObjectsSortMode.None)) a.enabled = high;
        }

        // object sounds and controller haptics (high only): a pop + tick on grab, a chime + pulse on placement
        void OnEvent(EventRecord e)
        {
            if (!High) return;
            bool grab = e.@event == "grab", placed = e.@event is "placed_correct" or "piece_placed";
            AudioClip clip = e.@event switch
            {
                "grab" => pickupClip,
                "placed_correct" or "piece_placed" or "marker_reached" => placeClip,
                _ => null,
            };
            if (!clip) return;
            var at = !string.IsNullOrEmpty(e.object_id) && GameObject.Find(e.object_id) is { } go
                ? go.transform.position
                : (Camera.main ? Camera.main.transform.position : Vector3.up * 1.5f);
            AudioSource.PlayClipAtPoint(clip, at, grab ? 0.35f : 0.6f);
            if ((grab || placed) && e.action_source == "human") Haptic(at, grab ? 0.25f : 0.5f, grab ? 0.04f : 0.12f);
        }

        /// <summary>Pulse the controller nearest to the object (controllers mode only).</summary>
        static void Haptic(Vector3 at, float amplitude, float seconds)
        {
            if (SessionContext.InputMode != "controllers") return;
            var best = XRNode.RightHand;
            float bestD = float.MaxValue;
            foreach (var n in new[] { XRNode.LeftHand, XRNode.RightHand })
                if (InputDevices.GetDeviceAtXRNode(n).TryGetFeatureValue(CommonUsages.devicePosition, out var p)
                    && (p - at).sqrMagnitude < bestD) { bestD = (p - at).sqrMagnitude; best = n; }
            InputDevices.GetDeviceAtXRNode(best).SendHapticImpulse(0, amplitude, seconds);
        }

        /// <summary>Every layer root, for tests and the scene builder.</summary>
        public IEnumerable<GameObject> AllLayers()
        {
            foreach (var g in new[] { skyLayer, islandLayer, vegetationLayer, cloudLayer, particleLayer, ambienceLayer, roomLayer })
                if (g) yield return g;
        }
    }
}
