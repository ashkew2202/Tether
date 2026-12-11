// gaze.csv: head-gaze ray from the HMD camera every frame (Quest 3 has no eye tracking:
// eye_gaze_available = 0, eye columns empty). Objects carry a GazeTarget for id/category.
using UnityEngine;

namespace Tether.Data
{
    public class HeadGazeTracker : MonoBehaviour, ITetherSampler
    {
        public const float MaxDistance = 20f;
        public Camera hmd;
        [Tooltip("Layers the gaze ray can hit. Defaults to the 'GazeTargets' layer if it exists, else everything.")]
        public LayerMask mask = 0;

        public GazeSample Last { get; private set; }
        string _dwellId;
        double _dwellMs, _prevT = -1;

        void OnEnable() { if (SessionRecorder.Instance) SessionRecorder.Instance.Register(this); }
        void Start()
        {
            SessionRecorder.Instance?.Register(this);
            if (mask.value == 0)
            {
                int layer = LayerMask.NameToLayer("GazeTargets");
                mask = layer >= 0 ? 1 << layer : Physics.DefaultRaycastLayers;
            }
        }
        void OnDisable() { if (SessionRecorder.Instance) SessionRecorder.Instance.Unregister(this); }

        public void Sample(SessionRecorder rec, double t)
        {
            if (hmd == null) hmd = Camera.main;
            if (hmd == null) return;
            var tr = hmd.transform;
            var g = new GazeSample { Origin = tr.position, Direction = tr.forward, HitObjectId = "", HitCategory = "" };
            if (Physics.Raycast(tr.position, tr.forward, out var hit, MaxDistance, mask, QueryTriggerInteraction.Collide))
            {
                var target = hit.collider.GetComponentInParent<GazeTarget>();
                g.HitObjectId = target ? target.objectId : hit.collider.name;
                g.HitCategory = target ? target.category : "environment";
                g.Hit = hit.point;
                g.Distance = hit.distance;
            }
            double dt = _prevT < 0 ? 0 : t - _prevT;
            _prevT = t;
            if (g.HitObjectId == _dwellId) _dwellMs += dt * 1000.0;
            else { _dwellId = g.HitObjectId; _dwellMs = 0; }
            g.DwellMs = _dwellMs;
            rec.Write("gaze.csv", Rows.Gaze(SessionContext.Common(t), g), t);
            Last = g;
        }
    }
}
