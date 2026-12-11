// Current session state stamped onto every row, and the time base:
//   t_unity  = Time.realtimeSinceStartupAsDouble (monotonic seconds)
//   t_utc_ms = UTC anchor taken at session start + monotonic delta (never the wall clock per row)
using System;
using System.Text;

namespace Tether.Data
{
    public static class SessionContext
    {
        public static string Phase = "waiting";
        public static string ConditionId = "none";
        public static string TaskId = "none";
        public static string InputMode = "controllers";
        public static long Frame;
        public static double TUnity;

        public static long UtcAnchorMs { get; private set; }
        public static double TAnchor { get; private set; }

        public static void Anchor(double tUnity, DateTime utcNow)
        {
            TAnchor = tUnity;
            UtcAnchorMs = new DateTimeOffset(utcNow.ToUniversalTime()).ToUnixTimeMilliseconds();
        }

        public static long TUtcMs(double tUnity) => UtcAnchorMs + (long)Math.Round((tUnity - TAnchor) * 1000.0);

        public static void Reset()
        {
            Phase = "waiting"; ConditionId = "none"; TaskId = "none"; InputMode = "controllers"; Frame = 0; TUnity = 0;
        }

        /// <summary>t_unity,t_utc_ms,frame,phase,condition_id,task_id,input_mode (no trailing comma).</summary>
        public static StringBuilder Common(double t)
        {
            var sb = new StringBuilder(256);
            sb.Append(Csv.F5(t)).Append(',').Append(Csv.I(TUtcMs(t))).Append(',').Append(Csv.I(Frame)).Append(',')
              .Append(Phase).Append(',').Append(ConditionId).Append(',').Append(TaskId).Append(',').Append(InputMode);
            return sb;
        }
    }
}
