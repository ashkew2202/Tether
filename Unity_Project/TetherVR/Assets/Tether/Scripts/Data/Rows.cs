// Row builders for every stream. Pure (no Unity XR calls) so EditMode tests can check them.
// Untracked devices/hands/joints write empty cells and a 0 flag, never a skipped row.
using System.Text;
using UnityEngine;

namespace Tether.Data
{
    public struct PoseSample
    {
        public bool Tracked;
        public Vector3 Position;
        public Quaternion Rotation;
        public Vector3 Velocity;
        public Vector3 AngularVelocityDeg;
        public bool VelocityFromDevice;
    }

    public struct ControllerSample
    {
        public PoseSample Pose;
        public float Trigger, Grip;
        public bool Primary, Secondary;
        public Vector2 Stick;
    }

    public struct JointSample
    {
        public bool Valid;
        public Vector3 Position;
        public Quaternion Rotation;
        public float Radius;
    }

    public struct HandSample
    {
        public bool Tracked;
        public bool AimValid;
        public float? Pinch;
        public Vector3? PalmVelocity;
        public float? PalmAngSpeed;
        public bool VelocityFromDevice;
        public JointSample[] Joints;   // Schema.Joints order, 26 entries
    }

    public struct GazeSample
    {
        public Vector3 Origin, Direction;
        public string HitObjectId, HitCategory;
        public Vector3? Hit;
        public float? Distance;
        public double DwellMs;
    }

    public static class Rows
    {
        static string Src(bool device) => device ? "device" : "finite_diff";

        public static string Head(StringBuilder common, PoseSample p)
        {
            var sb = common;
            var ypr = MotionMath.YawPitchRoll(p.Rotation);
            Csv.AppendVec(sb, p.Position);
            Csv.AppendQuat(sb, p.Rotation);
            Csv.AppendVec(sb, ypr);
            Csv.AppendVec(sb, p.Velocity);
            sb.Append(',').Append(Csv.F5(p.Velocity.magnitude));
            Csv.AppendVec(sb, p.AngularVelocityDeg);
            sb.Append(',').Append(Csv.F5(p.AngularVelocityDeg.magnitude));
            sb.Append(',').Append(Csv.B(p.Tracked));
            return sb.ToString();
        }

        public static string Controller(StringBuilder common, string hand, ControllerSample c)
        {
            var sb = common.Append(',').Append(hand);
            if (!c.Pose.Tracked)
            {
                Csv.AppendEmpty(sb, 22);
                return sb.Append(",0").ToString();
            }
            var p = c.Pose;
            Csv.AppendVec(sb, p.Position);
            Csv.AppendQuat(sb, p.Rotation);
            Csv.AppendVec(sb, p.Velocity);
            sb.Append(',').Append(Csv.F5(p.Velocity.magnitude));
            Csv.AppendVec(sb, p.AngularVelocityDeg);
            sb.Append(',').Append(Csv.F5(p.AngularVelocityDeg.magnitude));
            sb.Append(',').Append(Src(p.VelocityFromDevice));
            sb.Append(',').Append(Csv.F5(c.Trigger)).Append(',').Append(Csv.F5(c.Grip));
            sb.Append(',').Append(Csv.B(c.Primary)).Append(',').Append(Csv.B(c.Secondary));
            sb.Append(',').Append(Csv.F5(c.Stick.x)).Append(',').Append(Csv.F5(c.Stick.y));
            return sb.Append(",1").ToString();
        }

        public static string Hand(StringBuilder common, string hand, HandSample h)
        {
            var sb = common.Append(',').Append(hand);
            if (!h.Tracked)
            {
                sb.Append(",0,0");
                Csv.AppendEmpty(sb, 7);
            }
            else
            {
                sb.Append(",1,").Append(Csv.B(h.AimValid));
                sb.Append(',').Append(h.Pinch.HasValue ? Csv.F5(h.Pinch.Value) : "");
                if (h.PalmVelocity.HasValue)
                {
                    Csv.AppendVec(sb, h.PalmVelocity.Value);
                    sb.Append(',').Append(Csv.F5(h.PalmVelocity.Value.magnitude));
                }
                else Csv.AppendEmpty(sb, 4);
                sb.Append(',').Append(h.PalmAngSpeed.HasValue ? Csv.F5(h.PalmAngSpeed.Value) : "");
                sb.Append(',').Append(h.PalmVelocity.HasValue ? Src(h.VelocityFromDevice) : "");
            }
            int n = Schema.Joints.Length;
            for (int i = 0; i < n; i++)
            {
                var j = h.Tracked && h.Joints != null && i < h.Joints.Length ? h.Joints[i] : default;
                if (!j.Valid) { Csv.AppendEmpty(sb, 8); sb.Append(",0"); continue; }
                Csv.AppendVec(sb, j.Position);
                Csv.AppendQuat(sb, j.Rotation);
                sb.Append(',').Append(Csv.F5(j.Radius)).Append(",1");
            }
            return sb.ToString();
        }

        public static string Gaze(StringBuilder common, GazeSample g)
        {
            var sb = common;
            Csv.AppendVec(sb, g.Origin);
            Csv.AppendVec(sb, g.Direction);
            sb.Append(',').Append(Csv.Escape(g.HitObjectId)).Append(',').Append(Csv.Escape(g.HitCategory));
            if (g.Hit.HasValue) Csv.AppendVec(sb, g.Hit.Value); else Csv.AppendEmpty(sb, 3);
            sb.Append(',').Append(g.Distance.HasValue ? Csv.F5(g.Distance.Value) : "");
            sb.Append(',').Append(Csv.F5(g.DwellMs));
            return sb.Append(",0,,,").ToString();   // Quest 3: no eye tracking
        }

        public static string Event(StringBuilder common, string evt, string objectId, string source, string permission, string detailsJson)
            => common.Append(',').Append(Csv.Escape(evt)).Append(',').Append(Csv.Escape(objectId))
                .Append(',').Append(Csv.Escape(source)).Append(',').Append(Csv.Escape(permission ?? "none"))
                .Append(',').Append(Csv.Escape(string.IsNullOrEmpty(detailsJson) ? "{}" : detailsJson)).ToString();

        public static string Questionnaire(double t, long tUtcMs, string conditionId, string itemId, string response, long responseTimeMs)
            => $"{Csv.F5(t)},{Csv.I(tUtcMs)},{Csv.Escape(conditionId)},{Csv.Escape(itemId)},{Csv.Escape(response)},{Csv.I(responseTimeMs)}";
    }
}
