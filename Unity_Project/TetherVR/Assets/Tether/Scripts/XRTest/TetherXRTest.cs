// In-headset smoke test: shows what the headset reports (controllers / hands, tracking, fps),
// counts grabs, flips a cube black/white while held, and walks the tester through the steps.
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;
using UnityEngine.XR.Hands;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace Tether.XRTest
{
    public class TetherXRTest : MonoBehaviour
    {
        public Text panel;
        public TetherRecordingDemo recording;
        public Material white;
        public Material black;

        readonly List<XRHandSubsystem> _hands = new();
        readonly Dictionary<Transform, Pose> _home = new();
        int _controllerGrabs, _handGrabs;
        bool _sawControllers, _sawHands;
        float _fps = 90f, _nextText;

        void Start()
        {
            foreach (var g in FindObjectsByType<XRGrabInteractable>(FindObjectsSortMode.None))
            {
                _home[g.transform] = new Pose(g.transform.position, g.transform.rotation);
                var r = g.GetComponent<Renderer>();
                g.selectEntered.AddListener(e =>
                {
                    if (r) r.sharedMaterial = black;
                    // the rig switches to hand interactors while hands are tracked
                    if (HandsTracked()) _handGrabs++; else _controllerGrabs++;
                });
                g.selectExited.AddListener(_ => { if (r) r.sharedMaterial = white; });
            }
        }

        bool HandsTracked()
        {
            SubsystemManager.GetSubsystems(_hands);
            foreach (var h in _hands)
                if (h.running && (h.leftHand.isTracked || h.rightHand.isTracked)) return true;
            return false;
        }

        static bool ControllerTracked(XRNode node)
        {
            var d = InputDevices.GetDeviceAtXRNode(node);
            return d.isValid && (d.characteristics & InputDeviceCharacteristics.Controller) != 0
                   && d.TryGetFeatureValue(CommonUsages.isTracked, out var t) && t;
        }

        void Update()
        {
            _fps = Mathf.Lerp(_fps, 1f / Mathf.Max(Time.unscaledDeltaTime, 1e-4f), 0.05f);

            // cubes that fall off the table come back
            foreach (var kv in _home)
                if (kv.Key.position.y < -1f || kv.Key.position.magnitude > 30f)
                {
                    var rb = kv.Key.GetComponent<Rigidbody>();
                    if (rb) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
                    kv.Key.SetPositionAndRotation(kv.Value.position, kv.Value.rotation);
                }

            if (Time.unscaledTime < _nextText || panel == null) return;
            _nextText = Time.unscaledTime + 0.2f;

            bool cl = ControllerTracked(XRNode.LeftHand), cr = ControllerTracked(XRNode.RightHand);
            SubsystemManager.GetSubsystems(_hands);
            bool hl = false, hr = false;
            foreach (var h in _hands) if (h.running) { hl |= h.leftHand.isTracked; hr |= h.rightHand.isTracked; }
            _sawControllers |= cl || cr;
            _sawHands |= hl || hr;
            string mode = hl || hr ? "HANDS" : cl || cr ? "CONTROLLERS" : "NOTHING TRACKED";

            var hmd = InputDevices.GetDeviceAtXRNode(XRNode.Head);
            string device = hmd.isValid ? hmd.name : "no headset";

            var sb = new StringBuilder();
            sb.AppendLine("TETHER  ·  XR TEST");
            sb.AppendLine();
            sb.AppendLine($"Headset      {device}");
            sb.AppendLine($"Frame rate   {_fps:0} fps");
            sb.AppendLine($"Input        {mode}");
            sb.AppendLine($"Controllers  L {(cl ? "●" : "○")}   R {(cr ? "●" : "○")}");
            sb.AppendLine($"Hands        L {(hl ? "●" : "○")}   R {(hr ? "●" : "○")}");
            sb.AppendLine($"Grabs        controller {_controllerGrabs}   hand {_handGrabs}");
            if (recording) sb.AppendLine($"Data         {recording.Status}");
            sb.AppendLine();
            sb.AppendLine(Step(1, _sawControllers, "Hold the controllers. Both dots should fill."));
            sb.AppendLine(Step(2, _controllerGrabs > 0, "Grab a cube with the grip button. It turns black."));
            sb.AppendLine(Step(3, _sawHands, "Put the controllers down. Your hands appear."));
            sb.AppendLine(Step(4, _handGrabs > 0, "Pinch a cube with your fingers to pick it up."));
            if (_sawControllers && _controllerGrabs > 0 && _sawHands && _handGrabs > 0)
            {
                sb.AppendLine();
                sb.AppendLine("ALL CHECKS PASSED. Tell Claude it works.");
            }
            panel.text = sb.ToString();
        }

        static string Step(int n, bool done, string text) => $"{(done ? "[x]" : "[ ]")} {n}. {text}";
    }
}
