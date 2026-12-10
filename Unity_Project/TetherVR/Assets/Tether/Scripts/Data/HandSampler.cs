// hands.csv: one wide row per hand every frame, in both input modes, all 26 OpenXR joints in the
// shared-contract order (XRHandJointID Wrist..LittleTip). Untracked hands/joints write empty cells.
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Hands;

namespace Tether.Data
{
    public class HandSampler : MonoBehaviour, ITetherSampler
    {
        public Transform trackingSpace;

        public HandSample LastLeft { get; private set; }
        public HandSample LastRight { get; private set; }

        readonly List<XRHandSubsystem> _subs = new();
        readonly JointSample[] _jl = new JointSample[26], _jr = new JointSample[26];
        Vector3 _prevPalmL, _prevPalmR;
        Quaternion _prevRotL = Quaternion.identity, _prevRotR = Quaternion.identity;
        bool _hadL, _hadR;
        double _prevT = -1;

        void OnEnable() { if (SessionRecorder.Instance) SessionRecorder.Instance.Register(this); }
        void Start() { SessionRecorder.Instance?.Register(this); }
        void OnDisable() { if (SessionRecorder.Instance) SessionRecorder.Instance.Unregister(this); }

        XRHandSubsystem Subsystem()
        {
            SubsystemManager.GetSubsystems(_subs);
            foreach (var s in _subs) if (s.running) return s;
            return null;
        }

        public void Sample(SessionRecorder rec, double t)
        {
            if (trackingSpace == null && Camera.main != null) trackingSpace = Camera.main.transform.parent;
            double dt = _prevT < 0 ? 0 : t - _prevT;
            var sub = Subsystem();

            var left = Read(sub?.leftHand, _jl, MetaAimHand.left, ref _prevPalmL, ref _prevRotL, ref _hadL, dt);
            var right = Read(sub?.rightHand, _jr, MetaAimHand.right, ref _prevPalmR, ref _prevRotR, ref _hadR, dt);

            rec.Write("hands.csv", Rows.Hand(SessionContext.Common(t), "left", left), t);
            rec.Write("hands.csv", Rows.Hand(SessionContext.Common(t), "right", right), t);
            rec.LeftHandTracked = left.Tracked;
            rec.RightHandTracked = right.Tracked;
            LastLeft = left; LastRight = right;
            _prevT = t;
        }

        HandSample Read(XRHand? maybe, JointSample[] joints, MetaAimHand aim, ref Vector3 prevPalm, ref Quaternion prevRot,
                        ref bool had, double dt)
        {
            var h = new HandSample { Joints = joints };
            if (maybe == null || !maybe.Value.isTracked)
            {
                had = false;
                for (int i = 0; i < joints.Length; i++) joints[i] = default;
                return h;
            }
            var hand = maybe.Value;
            h.Tracked = true;
            var space = trackingSpace;
            for (int i = 0; i < joints.Length; i++)
            {
                var j = hand.GetJoint(XRHandJointIDUtility.FromIndex(i));
                var js = new JointSample();
                if (j.TryGetPose(out var pose))
                {
                    js.Valid = true;
                    js.Position = space ? space.TransformPoint(pose.position) : pose.position;
                    js.Rotation = space ? space.rotation * pose.rotation : pose.rotation;
                    js.Radius = j.TryGetRadius(out var r) ? r : 0f;
                }
                joints[i] = js;
            }

            // palm velocity: from the runtime when it provides it, else finite difference
            var palm = hand.GetJoint(XRHandJointID.Palm);
            var palmJ = joints[1];
            if (palm.TryGetLinearVelocity(out var v))
            {
                h.PalmVelocity = space ? space.TransformDirection(v) : v;
                h.VelocityFromDevice = true;
                h.PalmAngSpeed = palm.TryGetAngularVelocity(out var av) ? av.magnitude * Mathf.Rad2Deg
                    : palmJ.Valid && had ? MotionMath.AngularVelocityDeg(prevRot, palmJ.Rotation, dt).magnitude : (float?)null;
            }
            else if (palmJ.Valid && had)
            {
                h.PalmVelocity = MotionMath.LinearVelocity(prevPalm, palmJ.Position, dt);
                h.PalmAngSpeed = MotionMath.AngularVelocityDeg(prevRot, palmJ.Rotation, dt).magnitude;
            }
            if (palmJ.Valid) { prevPalm = palmJ.Position; prevRot = palmJ.Rotation; had = true; }

            // pinch: Meta aim extension when present, else thumb-tip to index-tip distance
            if (aim != null && aim.added)
            {
                var flags = (MetaAimFlags)aim.aimFlags.ReadValue();
                h.AimValid = (flags & MetaAimFlags.Valid) != 0;
                h.Pinch = aim.pinchStrengthIndex.ReadValue();
            }
            else
            {
                var thumb = joints[5];  // thumb_tip
                var index = joints[10]; // index_tip
                if (thumb.Valid && index.Valid) h.Pinch = MotionMath.PinchFromDistance(Vector3.Distance(thumb.Position, index.Position));
            }
            return h;
        }
    }
}
