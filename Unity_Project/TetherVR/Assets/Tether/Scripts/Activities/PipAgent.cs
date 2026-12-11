// Pip, the scripted helper. Floats beside the table with a gentle bob and keeps looking at the
// participant. It never decides to act: CollaborationActivity tells it to deliver a piece only when
// the current block's permission allows it. States: Idle -> Fetch -> Carry -> Place -> Idle, Celebrate.
using System;
using UnityEngine;

namespace Tether.Activities
{
    public class PipAgent : MonoBehaviour
    {
        public enum State { Hidden, Idle, Fetch, Carry, Place, Celebrate }

        public static readonly Vector3 HomePos = new(0.55f, 1.2f, 0.85f);
        public const float Speed = 0.6f; // m/s

        public State Current { get; private set; } = State.Hidden;
        public bool Busy => Current is State.Fetch or State.Carry or State.Place;

        Transform _body;
        Transform _piece;
        Func<Pose> _target;
        Action _done;
        Vector3 _pos;
        float _t, _speedScale = 1f;
        Quaternion _pieceStartRot;

        public static PipAgent Create(ActivityDirector d)
        {
            var root = new GameObject("Pip");
            var pip = root.AddComponent<PipAgent>();
            pip._body = new GameObject("Body").transform;
            pip._body.SetParent(root.transform, false);
            var white = d.Colour(new Color(0.95f, 0.95f, 0.97f));
            var dark = d.Colour(new Color(0.05f, 0.05f, 0.07f));
            var glow = d.Glow(new Color(0.55f, 0.85f, 1f));
            var body = d.Prim(PrimitiveType.Sphere, "Shell", pip._body, Vector3.zero, Vector3.one * 0.16f, white);
            body.GetComponent<Collider>().isTrigger = true; // seen by head gaze, never blocks a piece
            ActivityDirector.Tag(body, "pip", "agent");
            var face = d.Prim(PrimitiveType.Sphere, "Visor", pip._body, Vector3.zero, new Vector3(0.12f, 0.07f, 0.05f), dark, false);
            face.transform.localPosition = new Vector3(0, 0.01f, 0.062f);
            foreach (var x in new[] { -0.022f, 0.022f })
            {
                var eye = d.Prim(PrimitiveType.Sphere, "Eye", pip._body, Vector3.zero, Vector3.one * 0.018f, glow, false);
                eye.transform.localPosition = new Vector3(x, 0.012f, 0.085f);
            }
            var ant = d.Prim(PrimitiveType.Cylinder, "Antenna", pip._body, Vector3.zero, new Vector3(0.006f, 0.03f, 0.006f), dark, false);
            ant.transform.localPosition = new Vector3(0, 0.1f, 0);
            var tip = d.Prim(PrimitiveType.Sphere, "Tip", pip._body, Vector3.zero, Vector3.one * 0.02f, glow, false);
            tip.transform.localPosition = new Vector3(0, 0.135f, 0);
            pip._pos = HomePos;
            root.transform.position = HomePos;
            root.SetActive(false);
            return pip;
        }

        public void Show(float speedScale = 1f)
        {
            _speedScale = speedScale;
            gameObject.SetActive(true);
            if (Current == State.Hidden) { Current = State.Idle; _pos = HomePos; }
        }

        public void Hide()
        {
            Cancel();
            Current = State.Hidden;
            gameObject.SetActive(false);
        }

        /// <summary>Fly to the piece, carry it to the slot (evaluated live), put it down, then call done.</summary>
        public void Deliver(Transform piece, Func<Pose> slot, Action done)
        {
            _piece = piece;
            _target = slot;
            _done = done;
            Current = State.Fetch;
        }

        public void Celebrate() { Current = State.Celebrate; _t = 0; }

        public void Cancel()
        {
            if (_piece && _piece.parent == transform) _piece.SetParent(null, true);
            _piece = null;
            _done = null;
            if (Busy || Current == State.Celebrate) Current = State.Idle;
        }

        void Update()
        {
            float dt = Time.deltaTime, step = Speed * _speedScale * dt;
            _t += dt;
            switch (Current)
            {
                case State.Idle:
                    _pos = Vector3.MoveTowards(_pos, HomePos, step);
                    break;
                case State.Fetch:
                    if (!_piece) { Current = State.Idle; break; }
                    if (Arrive(_piece.position + Vector3.up * 0.13f, step))
                    {
                        _piece.SetParent(transform, true);
                        _pieceStartRot = _piece.rotation;
                        Current = State.Carry;
                    }
                    break;
                case State.Carry:
                {
                    var s = _target();
                    if (Arrive(s.position + Vector3.up * 0.2f, step)) Current = State.Place;
                    if (_piece) _piece.rotation = Quaternion.RotateTowards(_piece.rotation, s.rotation, 180f * dt * _speedScale);
                    break;
                }
                case State.Place:
                {
                    var s = _target();
                    if (Arrive(s.position + Vector3.up * 0.13f, step * 0.6f))
                    {
                        if (_piece) _piece.SetParent(null, true);
                        var cb = _done;
                        _piece = null;
                        _done = null;
                        Current = State.Idle;
                        cb?.Invoke();
                    }
                    break;
                }
                case State.Celebrate:
                    _pos = Vector3.MoveTowards(_pos, HomePos, step);
                    if (_t > 1.5f) Current = State.Idle;
                    break;
            }

            float bob = Current == State.Celebrate ? 0.05f * Mathf.Abs(Mathf.Sin(_t * 8f)) : 0.015f * Mathf.Sin(Time.time * 2.2f);
            transform.position = _pos + Vector3.up * bob;

            // look at the participant (or spin when celebrating)
            var head = Camera.main ? Camera.main.transform.position : new Vector3(0, 1.6f, 0);
            var look = head - transform.position;
            var want = look.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(look.normalized, Vector3.up) : Quaternion.identity;
            if (Current == State.Celebrate) want *= Quaternion.Euler(0, _t * 480f, 0);
            _body.rotation = Quaternion.Slerp(_body.rotation, want, 6f * dt);
        }

        bool Arrive(Vector3 target, float step)
        {
            _pos = Vector3.MoveTowards(_pos, target, step);
            return (_pos - target).sqrMagnitude < 1e-6f;
        }
    }
}
