// Starts the right activity for each practice/task step of the session flow, owns the shared props
// (table, Pip) and helpers, and reports the activity's results into task_end.
using System;
using Tether.Data;
using Tether.Flow;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace Tether.Activities
{
    /// <summary>One running activity. Plain C# object; the director calls Update every frame (not while paused).</summary>
    public abstract class Activity
    {
        protected readonly ActivityDirector D;
        public readonly FlowStep Step;
        protected Transform Root;
        public bool Done { get; private set; }
        public abstract float Progress { get; }

        protected Activity(ActivityDirector d, FlowStep step) { D = d; Step = step; }

        public virtual void Begin() => Root = new GameObject("Activity " + (Step.TaskId ?? Step.Kind.ToString())).transform;
        public virtual void Update(float dt) { }
        public virtual void End() { if (Root) UnityEngine.Object.Destroy(Root.gameObject); }
        public virtual string EndDetails() => null;

        /// <summary>Mark done; the director ends the step after this frame's update.</summary>
        protected void Complete() => Done = true;
        protected void Log(string evt, string obj, string src, string details) => D.Log(Step, evt, obj, src, details);
        protected ActivityLog Logger => (e, o, s, d) => Log(e, o, s, d);
    }

    public class ActivityDirector : MonoBehaviour
    {
        public SessionFlow flow;
        public SessionRecorder recorder;
        public Material baseMaterial;
        public Material glowMaterial;
        public GameObject table;

        public static readonly Color[] Colours =
        {
            new(0.86f, 0.22f, 0.20f), new(0.20f, 0.42f, 0.90f), new(0.96f, 0.80f, 0.18f), new(0.24f, 0.70f, 0.32f),
        };

        public const float TableTopY = 0.78f;
        public static readonly Vector3 TableCentre = new(0, TableTopY, 0.55f);

        public Activity Current { get; private set; }
        public bool Autopilot => flow && flow.FlowTest;
        public float PipSpeedScale => Autopilot ? 3f : 1f;

        PipAgent _pip;

        void Awake()
        {
            if (!flow) flow = FindFirstObjectByType<SessionFlow>();
            if (!recorder) recorder = FindFirstObjectByType<SessionRecorder>();
            if (!table) table = GameObject.Find("Table");
            flow.BeginActivity = BeginActivity;
            flow.EndActivity = EndActivity;
            flow.TaskEndExtra = s => Current != null && Current.Step == s ? Current.EndDetails() : null;
        }

        bool BeginActivity(FlowStep s)
        {
            var cfg = flow.Config;
            Current = s.Kind == StepKind.Practice ? new PracticeActivity(this, s) : s.TaskId switch
            {
                "manipulation" => new ManipulationActivity(this, s, ManipSequence.Generate(cfg.manipulationObjects), new[] { 0, 1, 2, 3 }),
                "navigation" => NavigationActivity.Standard(this, s, cfg.navigationMarkers),
                _ when s.TaskId.StartsWith("collab_") => new CollaborationActivity(this, s, cfg.collabPieces),
                _ => null,
            };
            if (Current == null) return false;
            Current.Begin();
            return true;
        }

        void EndActivity(FlowStep s)
        {
            if (Current != null && Current.Step == s)
            {
                Current.End();
                Current = null;
            }
            SetTable(true);
            if (_pip) _pip.Hide();
        }

        void Update()
        {
            var a = Current;
            if (a == null || flow.Paused) return;
            a.Update(Time.deltaTime);
            if (a.Done && a == Current) flow.CompleteActivity();
        }

        // ------------------------------------------------------------ helpers for activities
        public void Log(FlowStep s, string evt, string obj, string src, string details)
            => recorder.LogEvent(evt, obj, src, s.Permission, string.IsNullOrEmpty(details) ? "{}" : details);

        public string Via => SessionContext.InputMode == "hands" ? "{\"via\":\"hands\"}" : "{\"via\":\"controllers\"}";

        public Vector3 Head => Camera.main ? Camera.main.transform.position : new Vector3(0, 1.6f, 0);

        /// <summary>Where the participant's hands (or controllers) and head are, for keeping Pip out of the way.</summary>
        public System.Collections.Generic.IEnumerable<Vector3> HandPoints()
        {
            foreach (var n in new[] { UnityEngine.XR.XRNode.LeftHand, UnityEngine.XR.XRNode.RightHand })
                if (UnityEngine.XR.InputDevices.GetDeviceAtXRNode(n).TryGetFeatureValue(UnityEngine.XR.CommonUsages.devicePosition, out var p))
                    yield return p;
            yield return Head;
        }

        public void SetTable(bool on) { if (table) table.SetActive(on); }

        public Material Colour(Color c)
        {
            var m = new Material(baseMaterial);
            m.SetColor("_BaseColor", c);
            return m;
        }

        public Material Glow(Color c)
        {
            var m = new Material(glowMaterial ? glowMaterial : baseMaterial);
            m.SetColor("_BaseColor", c);
            m.SetColor("_EmissionColor", c * 1.6f);
            return m;
        }

        public GameObject Prim(PrimitiveType type, string name, Transform parent, Vector3 pos, Vector3 scale, Material m, bool collider = true)
        {
            var g = GameObject.CreatePrimitive(type);
            g.name = name;
            g.transform.SetParent(parent, false);
            g.transform.position = pos;
            g.transform.localScale = scale;
            g.GetComponent<Renderer>().sharedMaterial = m;
            if (!collider) Destroy(g.GetComponent<Collider>());
            return g;
        }

        /// <summary>Makes an object grabbable by controllers and hands, and a named gaze target.</summary>
        public XRGrabInteractable Grabbable(GameObject g, string id, string category, Action<string> grabbed, Action<string> released)
        {
            var rb = g.AddComponent<Rigidbody>();
            rb.mass = 0.2f;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            var gi = g.AddComponent<XRGrabInteractable>();
            gi.throwOnDetach = false;
            gi.selectEntered.AddListener(_ => grabbed?.Invoke(id));
            gi.selectExited.AddListener(_ => released?.Invoke(id));
            Tag(g, id, category);
            return gi;
        }

        /// <summary>Moves a physics object for real: body and transform together, at rest.</summary>
        public static void Teleport(Rigidbody rb, Vector3 pos, Quaternion rot)
        {
            if (!rb.isKinematic)
            {
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
            rb.position = pos;
            rb.rotation = rot;
            rb.transform.SetPositionAndRotation(pos, rot);
            Physics.SyncTransforms();
        }

        public static void Tag(GameObject g, string id, string category)
        {
            var t = g.GetComponent<GazeTarget>() ?? g.AddComponent<GazeTarget>();
            t.objectId = id;
            t.category = category;
        }

        public PipAgent Pip
        {
            get
            {
                if (!_pip) _pip = PipAgent.Create(this);
                return _pip;
            }
        }
    }
}
