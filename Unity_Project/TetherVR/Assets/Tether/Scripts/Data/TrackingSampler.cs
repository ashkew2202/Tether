// head.csv + controllers.csv, one head row and one row per controller every frame.
// Poses come from UnityEngine.XR.InputDevices in tracking space and are converted to Unity world
// space through the XR Origin's tracking-space transform.
using UnityEngine;
using UnityEngine.XR;

namespace Tether.Data
{
    public class TrackingSampler : MonoBehaviour, ITetherSampler
    {
        [Tooltip("Parent of the tracked camera (XR Origin > Camera Offset). Found automatically when empty.")]
        public Transform trackingSpace;

        public PoseSample LastHead { get; private set; }
        public ControllerSample LastLeft { get; private set; }
        public ControllerSample LastRight { get; private set; }

        PoseSample _prevHead, _prevL, _prevR;
        double _prevT = -1;

        void OnEnable() { if (SessionRecorder.Instance) SessionRecorder.Instance.Register(this); }
        void Start() { SessionRecorder.Instance?.Register(this); }
        void OnDisable() { if (SessionRecorder.Instance) SessionRecorder.Instance.Unregister(this); }

        Transform Space()
        {
            if (trackingSpace == null && Camera.main != null) trackingSpace = Camera.main.transform.parent;
            return trackingSpace;
        }

        public void Sample(SessionRecorder rec, double t)
        {
            var space = Space();
            double dt = _prevT < 0 ? 0 : t - _prevT;

            var head = ReadPose(InputDevices.GetDeviceAtXRNode(XRNode.Head), space, _prevHead, dt, false);
            if (!head.Tracked && Camera.main != null && head.Position == Vector3.zero)
            {   // no XR device (editor without a headset): fall back to the camera transform, flagged untracked
                var c = Camera.main.transform;
                head.Position = c.position;
                head.Rotation = c.rotation;
                head.Velocity = MotionMath.LinearVelocity(_prevHead.Position, head.Position, dt);
                head.AngularVelocityDeg = MotionMath.AngularVelocityDeg(_prevHead.Rotation, head.Rotation, dt);
            }
            var left = ReadController(XRNode.LeftHand, space, _prevL, dt);
            var right = ReadController(XRNode.RightHand, space, _prevR, dt);

            rec.Write("head.csv", Rows.Head(SessionContext.Common(t), head), t);
            rec.Write("controllers.csv", Rows.Controller(SessionContext.Common(t), "left", left), t);
            rec.Write("controllers.csv", Rows.Controller(SessionContext.Common(t), "right", right), t);

            rec.HeadTracked = head.Tracked;
            rec.LeftControllerTracked = left.Pose.Tracked;
            rec.RightControllerTracked = right.Pose.Tracked;
            LastHead = head; LastLeft = left; LastRight = right;
            _prevHead = head; _prevL = left.Pose; _prevR = right.Pose;
            _prevT = t;
        }

        static ControllerSample ReadController(XRNode node, Transform space, PoseSample prev, double dt)
        {
            var d = InputDevices.GetDeviceAtXRNode(node);
            bool isController = d.isValid && (d.characteristics & InputDeviceCharacteristics.Controller) != 0
                                          && (d.characteristics & InputDeviceCharacteristics.HandTracking) == 0;
            var c = new ControllerSample { Pose = isController ? ReadPose(d, space, prev, dt, true) : default };
            if (!isController) return c;
            d.TryGetFeatureValue(CommonUsages.trigger, out c.Trigger);
            d.TryGetFeatureValue(CommonUsages.grip, out c.Grip);
            d.TryGetFeatureValue(CommonUsages.primaryButton, out c.Primary);
            d.TryGetFeatureValue(CommonUsages.secondaryButton, out c.Secondary);
            d.TryGetFeatureValue(CommonUsages.primary2DAxis, out c.Stick);
            return c;
        }

        static PoseSample ReadPose(InputDevice d, Transform space, PoseSample prev, double dt, bool requireTracked)
        {
            var p = new PoseSample();
            if (!d.isValid) return p;
            bool tracked = d.TryGetFeatureValue(CommonUsages.isTracked, out var tr) && tr;
            if (requireTracked && !tracked) return p;
            p.Tracked = tracked;
            bool hasPos = d.TryGetFeatureValue(CommonUsages.devicePosition, out var pos);
            bool hasRot = d.TryGetFeatureValue(CommonUsages.deviceRotation, out var rot);
            if (!hasPos && !hasRot) { p.Tracked = false; return p; }
            p.Position = space ? space.TransformPoint(pos) : pos;
            p.Rotation = space ? space.rotation * rot : rot;

            if (d.TryGetFeatureValue(CommonUsages.deviceVelocity, out var v))
            {
                p.Velocity = space ? space.TransformDirection(v) : v;
                p.VelocityFromDevice = true;
            }
            else p.Velocity = MotionMath.LinearVelocity(prev.Position, p.Position, dt);

            if (d.TryGetFeatureValue(CommonUsages.deviceAngularVelocity, out var av))
                p.AngularVelocityDeg = (space ? space.TransformDirection(av) : av) * Mathf.Rad2Deg;
            else p.AngularVelocityDeg = MotionMath.AngularVelocityDeg(prev.Rotation, p.Rotation, dt);
            return p;
        }
    }
}
