// The three activities and practice, as scene objects around the shared logic classes.
// Props are simple shapes for now (the sky island art replaces them in Task 13), identical in both
// immersion conditions. With the director's Autopilot (flow test) each activity plays the participant.
using System.Collections.Generic;
using Tether.Data;
using Tether.Flow;
using Tether.UI;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace Tether.Activities
{
    // ------------------------------------------------------------------ manipulation
    /// <summary>Sorting: one object at a time on the front of the table, baskets of four colours along the back.</summary>
    public class ManipulationActivity : Activity
    {
        public static readonly Vector3 StartPos = new(0, ActivityDirector.TableTopY + 0.07f, 0.42f);
        static readonly float[] BasketXs = { -0.36f, -0.12f, 0.12f, 0.36f };
        const float BasketZ = 0.68f, BasketW = 0.19f, BasketD = 0.17f, BasketH = 0.09f, ObjSize = 0.055f;

        readonly ManipItem[] _items;
        readonly int[] _basketColours;
        ManipulationLogic _logic;
        readonly List<(int colour, Bounds inner)> _baskets = new();
        GameObject _obj;
        XRGrabInteractable _grab;
        Rigidbody _rb;
        float _settle, _auto;

        public ManipulationActivity(ActivityDirector d, FlowStep s, ManipItem[] items, int[] basketColours) : base(d, s)
        {
            _items = items;
            _basketColours = basketColours;
        }

        public override float Progress => _logic?.Progress ?? 0;
        public bool LogicDone => _logic != null && _logic.Completed;

        public override void Begin()
        {
            base.Begin();
            D.SetTable(true);
            for (int i = 0; i < _basketColours.Length; i++)
            {
                float x = _basketColours.Length == 1 ? 0.2f : BasketXs[i];
                BuildBasket(new Vector3(x, ActivityDirector.TableTopY, BasketZ), _basketColours[i]);
            }
            _logic = new ManipulationLogic(_items, Logger);
            _logic.Spawn += Spawn;
            _logic.Respawn += _ => ToStart();
            _logic.Begin();
        }

        void BuildBasket(Vector3 floor, int colour)
        {
            var m = D.Colour(ActivityDirector.Colours[colour]);
            string id = "basket_" + ManipSequence.ColourNames[colour];
            var b = new GameObject(id).transform;
            b.SetParent(Root, false);
            float t = 0.008f;
            D.Prim(PrimitiveType.Cube, "Floor", b, floor + Vector3.up * (t / 2), new Vector3(BasketW, t, BasketD), m);
            D.Prim(PrimitiveType.Cube, "Wall", b, floor + new Vector3(0, BasketH / 2, BasketD / 2), new Vector3(BasketW, BasketH, t), m);
            D.Prim(PrimitiveType.Cube, "Wall", b, floor + new Vector3(0, BasketH / 2, -BasketD / 2), new Vector3(BasketW, BasketH, t), m);
            D.Prim(PrimitiveType.Cube, "Wall", b, floor + new Vector3(BasketW / 2, BasketH / 2, 0), new Vector3(t, BasketH, BasketD), m);
            D.Prim(PrimitiveType.Cube, "Wall", b, floor + new Vector3(-BasketW / 2, BasketH / 2, 0), new Vector3(t, BasketH, BasketD), m);
            foreach (Transform c in b) ActivityDirector.Tag(c.gameObject, id, "basket");
            _baskets.Add((colour, new Bounds(floor + Vector3.up * 0.08f, new Vector3(BasketW - 0.01f, 0.16f, BasketD - 0.01f))));
        }

        void Spawn(ManipItem it)
        {
            var type = it.Shape switch { 1 => PrimitiveType.Sphere, 2 => PrimitiveType.Cylinder, _ => PrimitiveType.Cube };
            var scale = type == PrimitiveType.Cylinder ? new Vector3(ObjSize, ObjSize / 2, ObjSize) : Vector3.one * ObjSize;
            _obj = D.Prim(type, it.Id, Root, StartPos, scale, D.Colour(ActivityDirector.Colours[it.Colour]));
            _grab = D.Grabbable(_obj, it.Id, "object", id => _logic.Grabbed(id, null), id => _logic.Released(id, null));
            _rb = _obj.GetComponent<Rigidbody>();
            _settle = 0;
        }

        void ToStart()
        {
            if (!_obj) return;
            _rb.linearVelocity = Vector3.zero;
            _rb.angularVelocity = Vector3.zero;
            _obj.transform.SetPositionAndRotation(StartPos, Quaternion.identity);
            _settle = 0;
        }

        public override void Update(float dt)
        {
            if (_logic.Completed) { Complete(); return; }
            if (!_obj) return;
            if (D.Autopilot) AutoPlay(dt);
            if (_grab.isSelected) { _settle = 0; return; }

            var p = _obj.transform.position;
            foreach (var (colour, inner) in _baskets)
            {
                if (!inner.Contains(p)) continue;
                if (_rb.linearVelocity.magnitude > 0.4f) { _settle = 0; break; }
                _settle += dt;
                if (_settle < 0.25f) break;
                var (o, g, r) = (_obj, _grab, _rb);
                if (_logic.Placed(o.name, colour))
                {
                    g.enabled = false;         // stays in its basket, but no longer collides,
                    r.isKinematic = true;      // so the next object can't come to rest on a pile
                    o.GetComponent<Collider>().enabled = false;
                }
                return;
            }
            var flat = new Vector2(p.x - ActivityDirector.TableCentre.x, p.z - ActivityDirector.TableCentre.z);
            if (p.y < ActivityDirector.TableTopY - 0.3f || flat.magnitude > 1.6f) _logic.Reset(_obj.name, "dropped");
        }

        void AutoPlay(float dt)
        {
            _auto += dt;
            if (_auto < 0.5f || _grab.isSelected || !_logic.Current.HasValue) return;
            _auto = 0;
            var it = _logic.Current.Value;
            int k = System.Array.IndexOf(_basketColours, it.Colour);
            if (k < 0) k = 0;
            var target = _baskets[k].inner.center + Vector3.up * 0.06f;
            if ((_obj.transform.position - target).magnitude < 0.12f) return; // already dropped in, settling
            _logic.Grabbed(it.Id, "autopilot");
            _rb.linearVelocity = Vector3.zero;
            _obj.transform.position = target;
            _logic.Released(it.Id, "autopilot");
        }

        public override string EndDetails() => _logic?.EndDetails();
    }

    // ------------------------------------------------------------------ navigation
    /// <summary>Walk to each glowing marker (table hidden so the whole play area is free).</summary>
    public class NavigationActivity : Activity
    {
        readonly Vector2[] _spots;
        readonly string[] _ids;
        NavigationLogic _logic;
        Transform _marker, _ring;
        Vector2 _sim;
        float _pulse;

        public NavigationActivity(ActivityDirector d, FlowStep s, Vector2[] spots, string[] ids) : base(d, s) { _spots = spots; _ids = ids; }

        public static NavigationActivity Standard(ActivityDirector d, FlowStep s, int count)
        {
            count = Mathf.Min(count, NavigationLogic.Markers.Length);
            var spots = new Vector2[count];
            var ids = new string[count];
            for (int i = 0; i < count; i++) { spots[i] = NavigationLogic.Markers[i]; ids[i] = $"m{i + 1}"; }
            return new NavigationActivity(d, s, spots, ids);
        }

        public override float Progress => _logic?.Progress ?? 0;

        public override void Begin()
        {
            base.Begin();
            D.SetTable(false);
            var glow = D.Glow(new Color(1f, 0.82f, 0.35f));
            _marker = new GameObject("Marker").transform;
            _marker.SetParent(Root, false);
            var disc = D.Prim(PrimitiveType.Cylinder, "Disc", _marker, Vector3.zero, new Vector3(0.5f, 0.005f, 0.5f), glow);
            disc.GetComponent<Collider>().isTrigger = true;
            _ring = D.Prim(PrimitiveType.Cylinder, "Pulse", _marker, Vector3.up * 0.01f, new Vector3(0.6f, 0.002f, 0.6f), glow, false).transform;
            var beam = D.Prim(PrimitiveType.Cylinder, "Beam", _marker, Vector3.up * 1.1f, new Vector3(0.05f, 1.1f, 0.05f), glow);
            beam.GetComponent<Collider>().isTrigger = true;
            _marker.gameObject.SetActive(false);
            _sim = new Vector2(D.Head.x, D.Head.z);

            _logic = new NavigationLogic(_spots, _ids, Logger);
            _logic.Show += (id, p) =>
            {
                _marker.gameObject.SetActive(true);
                _marker.position = new Vector3(p.x, 0, p.y);
                foreach (Transform c in _marker) ActivityDirector.Tag(c.gameObject, id, "marker");
            };
            _logic.Begin();
        }

        public override void Update(float dt)
        {
            if (_logic.Completed) { Complete(); return; }
            _pulse += dt;
            float k = 1f + 0.25f * Mathf.Sin(_pulse * 4f);
            _ring.localScale = new Vector3(0.6f * k, 0.002f, 0.6f * k);

            Vector2 head;
            if (D.Autopilot && _logic.Current.HasValue)
            {
                _sim = Vector2.MoveTowards(_sim, _logic.Current.Value, 3f * dt);
                head = _sim;
            }
            else head = new Vector2(D.Head.x, D.Head.z);
            _logic.Update(head);
            if (_logic.Completed) { _marker.gameObject.SetActive(false); Complete(); }
        }

        public override void End()
        {
            base.End();
            D.SetTable(true);
        }

        public override string EndDetails() => _logic?.EndDetails();
    }

    // ------------------------------------------------------------------ practice
    /// <summary>First use of each input mode: put one ball in one basket, then walk to one marker.</summary>
    public class PracticeActivity : Activity
    {
        ManipulationActivity _ball;
        NavigationActivity _walk;

        public PracticeActivity(ActivityDirector d, FlowStep s) : base(d, s) { }

        public override float Progress => _walk != null ? 0.5f + 0.5f * _walk.Progress : 0.5f * (_ball?.Progress ?? 0);

        public override void Begin()
        {
            base.Begin();
            _ball = new ManipulationActivity(D, Step, new[] { new ManipItem("practice_ball", 0, 1) }, new[] { 0 });
            _ball.Begin();
        }

        public override void Update(float dt)
        {
            if (_walk == null)
            {
                _ball.Update(dt);
                if (!_ball.Done) return;
                _ball.End();
                _walk = new NavigationActivity(D, Step, new[] { new Vector2(-0.75f, -0.35f) }, new[] { "practice_marker" });
                _walk.Begin();
                return;
            }
            _walk.Update(dt);
            if (_walk.Done) Complete();
        }

        public override void End()
        {
            if (_walk == null) _ball?.End(); else _walk.End();
            base.End();
        }
    }

    // ------------------------------------------------------------------ collaboration
    /// <summary>
    /// Six-piece tower on the table. The participant snaps a piece onto the next level by letting go of
    /// it close to the glowing slot. Pip places pieces only when the block's permission allows it:
    /// on request (A button or the 'Ask Pip' button) in human_plus_agent, by itself in agent_continuation.
    /// </summary>
    public class CollaborationActivity : Activity
    {
        const float PieceH = 0.045f, SnapDistance = 0.09f;
        static readonly Vector3 PieceSize = new(0.15f, PieceH, 0.05f);
        static readonly Vector3 TowerBase = new(0.18f, ActivityDirector.TableTopY, 0.6f);

        readonly int _count;
        CollabLogic _logic;
        readonly Dictionary<string, (GameObject go, XRGrabInteractable grab, Rigidbody rb, Vector3 start)> _p = new();
        GameObject _ghost;
        PipAgent _pip;
        readonly AskPipInput _ask = new();
        bool _poked;
        float _celebrate = -1, _auto;

        public CollaborationActivity(ActivityDirector d, FlowStep s, int pieces) : base(d, s) { _count = pieces; }

        public override float Progress => _logic?.Progress ?? 0;

        Pose Slot(int level) => new(TowerBase + Vector3.up * (0.012f + PieceH * (level + 0.5f)),
            Quaternion.Euler(0, level % 2 == 0 ? 0 : 90, 0));

        public override void Begin()
        {
            base.Begin();
            D.SetTable(true);
            _logic = new CollabLogic(Step.TaskId, _count, Logger);
            var wood = D.Colour(new Color(0.93f, 0.9f, 0.84f));
            var baseM = D.Colour(new Color(0.18f, 0.18f, 0.2f));
            var b = D.Prim(PrimitiveType.Cube, "Tower Base", Root, TowerBase + Vector3.up * 0.006f, new Vector3(0.2f, 0.012f, 0.2f), baseM);
            ActivityDirector.Tag(b, "tower", "object");
            _ghost = D.Prim(PrimitiveType.Cube, "Next Slot", Root, Vector3.zero, new Vector3(PieceSize.x, 0.004f, PieceSize.z), D.Glow(new Color(1f, 0.82f, 0.35f)), false);

            for (int i = 0; i < _count; i++)
            {
                string id = _logic.Pieces[i];
                var start = new Vector3(-0.38f + 0.17f * (i % 3), ActivityDirector.TableTopY + PieceH / 2 + 0.002f, 0.44f + 0.17f * (i / 3));
                var go = D.Prim(PrimitiveType.Cube, id, Root, start, PieceSize, wood);
                var grab = D.Grabbable(go, id, "object", g => Log("grab", g, "human", D.Via), Released);
                _p[id] = (go, grab, go.GetComponent<Rigidbody>(), start);
            }

            _pip = D.Pip;
            _pip.Show(D.PipSpeedScale);
            if (Step.TaskId == "collab_human_plus_agent") BuildAskButton();
        }

        void BuildAskButton()
        {
            var holder = new GameObject("Ask Pip").transform;
            holder.SetParent(Root, false);
            holder.position = new Vector3(0.52f, 1.02f, 0.45f);
            var c = UIKit.Canvas("Ask Pip Canvas", holder, new Vector2(300, 140), Vector3.zero);
            var btn = UIKit.Button(c.transform, "Ask", "Ask Pip", 44, () => _poked = true);
            UIKit.Stretch((RectTransform)btn.transform, 14);
            UIKit.Face(holder, D.Head);
        }

        void Released(string id)
        {
            if (_logic.IsPlaced(id) || id == _logic.AgentPiece) return;
            Log("release", id, "human", D.Via);
            var slot = Slot(_logic.Placed);
            if (Vector3.Distance(_p[id].go.transform.position, slot.position) <= SnapDistance)
            {
                Snap(id, slot);
                _logic.HumanPlaced(id);
            }
        }

        void Snap(string id, Pose slot)
        {
            var x = _p[id];
            x.grab.enabled = false;
            x.rb.isKinematic = true;
            x.go.transform.SetParent(Root, true);
            x.go.transform.SetPositionAndRotation(slot.position, slot.rotation);
        }

        bool Available(string id) => !_p[id].grab.isSelected;

        void StartPip(string id)
        {
            var x = _p[id];
            x.grab.enabled = false;
            x.rb.isKinematic = true;
            _pip.Deliver(x.go.transform, () => Slot(_logic.Placed), () =>
            {
                Snap(id, Slot(_logic.Placed));
                _logic.AgentPlaced(id);
            });
        }

        public override void Update(float dt)
        {
            if (_celebrate >= 0)
            {
                _celebrate -= dt;
                if (_celebrate < 0) Complete();
                return;
            }

            bool carrying = _logic.AgentPiece != null;
            _ghost.SetActive(!_logic.Completed);
            if (!_logic.Completed)
            {
                var s = Slot(_logic.Placed);
                _ghost.transform.SetPositionAndRotation(s.position - Vector3.up * (PieceH / 2 - 0.002f), s.rotation);
            }

            foreach (var kv in _p)
            {
                var x = kv.Value;
                if (_logic.IsPlaced(kv.Key) || kv.Key == _logic.AgentPiece || x.grab.isSelected) continue;
                if (x.go.transform.position.y < ActivityDirector.TableTopY - 0.3f)
                {
                    x.rb.linearVelocity = Vector3.zero;
                    x.go.transform.SetPositionAndRotation(x.start, Quaternion.identity);
                    Log("object_reset", kv.Key, "system", "{\"reason\":\"dropped\"}");
                }
            }

            if (Step.TaskId == "collab_human_plus_agent")
            {
                bool a = false;
                if (SessionContext.InputMode == "controllers")
                    InputDevices.GetDeviceAtXRNode(XRNode.RightHand).TryGetFeatureValue(CommonUsages.primaryButton, out a);
                var via = _ask.Update(a, _poked, dt);
                _poked = false;
                if (via != null)
                {
                    var piece = _logic.RequestAgent(via, Available);
                    if (piece != null) StartPip(piece);
                }
            }
            else if (Step.TaskId == "collab_agent_continuation")
            {
                var piece = _logic.Tick(dt, Available);
                if (piece != null) StartPip(piece);
            }

            if (D.Autopilot) AutoPlay(dt, carrying);

            if (_logic.Completed && !_pip.Busy)
            {
                _pip.Celebrate();
                _celebrate = D.Autopilot ? 0.3f : 1.5f;
            }
        }

        void AutoPlay(float dt, bool carrying)
        {
            _auto += dt;
            if (_auto < 0.6f || _logic.Completed) return;
            _auto = 0;
            if (Step.TaskId == "collab_agent_continuation") return; // the participant stays still
            if (Step.TaskId == "collab_human_plus_agent" && _logic.Placed % 2 == 1)
            {
                if (!carrying && !_pip.Busy) _poked = true; // ask Pip for every second piece
                return;
            }
            foreach (var id in _logic.Pieces)
            {
                if (_logic.IsPlaced(id) || id == _logic.AgentPiece) continue;
                Log("grab", id, "human", "{\"via\":\"autopilot\"}");
                _p[id].go.transform.position = Slot(_logic.Placed).position;
                Released(id);
                return;
            }
        }

        public override void End()
        {
            if (_pip) _pip.Cancel();
            base.End();
        }

        public override string EndDetails() => _logic?.EndDetails();
    }
}
