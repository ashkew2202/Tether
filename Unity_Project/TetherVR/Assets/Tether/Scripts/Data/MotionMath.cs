using UnityEngine;

namespace Tether.Data
{
    public static class MotionMath
    {
        /// <summary>Finite-difference velocity (m/s). Zero when dt is not positive.</summary>
        public static Vector3 LinearVelocity(Vector3 prev, Vector3 cur, double dt)
            => dt > 1e-9 ? (cur - prev) / (float)dt : Vector3.zero;

        /// <summary>World-frame angular velocity in deg/s along the shortest arc from prev to cur.</summary>
        public static Vector3 AngularVelocityDeg(Quaternion prev, Quaternion cur, double dt)
        {
            if (dt <= 1e-9) return Vector3.zero;
            var d = cur * Quaternion.Inverse(prev);
            if (d.w < 0) { d.x = -d.x; d.y = -d.y; d.z = -d.z; d.w = -d.w; }
            float w = Mathf.Clamp(d.w, -1f, 1f);
            float angle = 2f * Mathf.Acos(w);               // radians, 0..pi
            float s = Mathf.Sqrt(Mathf.Max(0f, 1f - w * w)); // sin(angle / 2)
            if (s < 1e-6f || angle < 1e-7f) return Vector3.zero;
            var axis = new Vector3(d.x / s, d.y / s, d.z / s);
            return axis * (angle * Mathf.Rad2Deg / (float)dt);
        }

        /// <summary>Unity Euler angles mapped to signed yaw / pitch / roll in degrees (-180..180].</summary>
        public static Vector3 YawPitchRoll(Quaternion q)
        {
            var e = q.eulerAngles;
            return new Vector3(Signed(e.y), Signed(e.x), Signed(e.z));
        }

        static float Signed(float a) => a > 180f ? a - 360f : a;

        /// <summary>Pinch strength from the thumb-tip to index-tip distance: 0 at ≥ 5 cm, 1 at ≤ 1 cm.</summary>
        public static float PinchFromDistance(float metres) => Mathf.Clamp01((0.05f - metres) / 0.04f);
    }
}
