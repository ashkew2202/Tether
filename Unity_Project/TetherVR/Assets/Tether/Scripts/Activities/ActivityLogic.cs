// Rules of the three activities, free of Unity objects so EditMode tests can drive them.
// Each logic class reports what happened through a log callback: (event, object_id, action_source, details_json);
// the activity adds the current block's delegation_permission and writes it to events.csv.
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace Tether.Activities
{
    public delegate void ActivityLog(string evt, string objectId, string source, string detailsJson);

    /// <summary>xorshift32: the same numbers on every platform and runtime (System.Random is not guaranteed to be).</summary>
    public sealed class Xorshift32
    {
        uint _s;
        public Xorshift32(uint seed) { _s = seed == 0 ? 0x9E3779B9u : seed; }
        public uint Next() { _s ^= _s << 13; _s ^= _s >> 17; _s ^= _s << 5; return _s; }
        public int Range(int n) => (int)(Next() % (uint)n);
    }

    // ------------------------------------------------------------------ manipulation
    public readonly struct ManipItem
    {
        public readonly string Id;
        public readonly int Colour; // 0 red, 1 blue, 2 yellow, 3 green
        public readonly int Shape;  // 0 cube, 1 sphere, 2 cylinder
        public ManipItem(string id, int colour, int shape) { Id = id; Colour = colour; Shape = shape; }
        public override string ToString() => $"{Id}:{Colour}:{Shape}";
    }

    public static class ManipSequence
    {
        public const uint Seed = 1234;
        public static readonly string[] ColourNames = { "red", "blue", "yellow", "green" };

        /// <summary>Fixed order of objects, identical across conditions and participants: each colour equally often, shuffled.</summary>
        public static ManipItem[] Generate(int count = 12, int colours = 4, uint seed = Seed)
        {
            var rng = new Xorshift32(seed);
            var col = new int[count];
            for (int i = 0; i < count; i++) col[i] = i % colours;
            for (int i = count - 1; i > 0; i--) { int j = rng.Range(i + 1); (col[i], col[j]) = (col[j], col[i]); }
            var items = new ManipItem[count];
            for (int i = 0; i < count; i++) items[i] = new ManipItem($"obj{i + 1:00}", col[i], rng.Range(3));
            return items;
        }
    }

    /// <summary>One object at a time: spawn, place in a basket (right colour = done, wrong = reset), next.</summary>
    public sealed class ManipulationLogic
    {
        readonly ManipItem[] _items;
        readonly ActivityLog _log;
        public int Index { get; private set; } = -1;
        public int Correct { get; private set; }
        public int Incorrect { get; private set; }
        public int Resets { get; private set; }
        public bool Completed => Index >= _items.Length;
        public ManipItem? Current => Index >= 0 && Index < _items.Length ? _items[Index] : null;
        public float Progress => _items.Length == 0 ? 1 : Math.Min(1f, Correct / (float)_items.Length);
        public event Action<ManipItem> Spawn;     // show this object at the start position
        public event Action<ManipItem> Respawn;   // put the current object back at the start position

        public ManipulationLogic(ManipItem[] items, ActivityLog log) { _items = items; _log = log; }

        public void Begin() { if (Index < 0) Next(); }

        void Next()
        {
            Index++;
            if (Completed) return;
            var it = _items[Index];
            _log("object_spawn", it.Id, "system", $"{{\"colour\":\"{ManipSequence.ColourNames[it.Colour]}\"}}");
            Spawn?.Invoke(it);
        }

        public void Grabbed(string id, string via) { if (IsCurrent(id)) _log("grab", id, "human", Via(via)); }
        public void Released(string id, string via) { if (IsCurrent(id)) _log("release", id, "human", Via(via)); }

        /// <summary>The current object came to rest in a basket. Returns true if it was the right one.</summary>
        public bool Placed(string id, int basketColour)
        {
            if (!IsCurrent(id)) return false;
            var it = Current.Value;
            string det = $"{{\"basket\":\"{ManipSequence.ColourNames[basketColour]}\"}}";
            if (basketColour == it.Colour)
            {
                Correct++;
                _log("placed_correct", id, "human", det);
                Next();
                return true;
            }
            Incorrect++;
            _log("placed_incorrect", id, "human", det);
            Reset(id, "wrong_basket");
            return false;
        }

        /// <summary>The current object fell off the table or was left somewhere unreachable.</summary>
        public void Reset(string id, string reason)
        {
            if (!IsCurrent(id)) return;
            Resets++;
            _log("object_reset", id, "system", $"{{\"reason\":\"{reason}\"}}");
            Respawn?.Invoke(Current.Value);
        }

        bool IsCurrent(string id) => Current.HasValue && Current.Value.Id == id;
        static string Via(string via) => string.IsNullOrEmpty(via) ? "{}" : $"{{\"via\":\"{via}\"}}";

        public string EndDetails() => $"\"placed_correct\":{Correct},\"placed_incorrect\":{Incorrect},\"resets\":{Resets},\"objects\":{_items.Length}";
    }

    // ------------------------------------------------------------------ navigation
    public sealed class NavigationLogic
    {
        public const float ReachRadius = 0.5f;

        /// <summary>8 fixed marker spots (x, z) inside the 2 x 2 m play area, the same for every block.
        /// Consecutive markers are at least 1 m apart, so each one needs real walking.</summary>
        public static readonly Vector2[] Markers =
        {
            new(0.7f, 0.7f), new(-0.7f, -0.7f), new(0.7f, -0.7f), new(-0.7f, 0.7f),
            new(0.75f, 0f), new(-0.75f, 0f), new(0f, 0.75f), new(0f, -0.75f),
        };

        readonly Vector2[] _spots;
        readonly string[] _ids;
        readonly ActivityLog _log;
        Vector2? _last;
        public int Index { get; private set; } = -1;
        public float DistanceM { get; private set; }
        public bool Completed => Index >= _spots.Length;
        public Vector2? Current => Index >= 0 && Index < _spots.Length ? _spots[Index] : null;
        public string CurrentId => Index >= 0 && Index < _ids.Length ? _ids[Index] : null;
        public float Progress => _spots.Length == 0 ? 1 : Math.Min(1f, Math.Max(0, Index) / (float)_spots.Length);
        public event Action<string, Vector2> Show;

        public NavigationLogic(Vector2[] spots, string[] ids, ActivityLog log) { _spots = spots; _ids = ids; _log = log; }

        public static NavigationLogic Standard(int count, ActivityLog log)
        {
            count = Math.Min(count, Markers.Length);
            var spots = new Vector2[count];
            var ids = new string[count];
            for (int i = 0; i < count; i++) { spots[i] = Markers[i]; ids[i] = $"m{i + 1}"; }
            return new NavigationLogic(spots, ids, log);
        }

        public void Begin() { if (Index < 0) Next(); }

        void Next()
        {
            Index++;
            if (Completed) return;
            var p = _spots[Index];
            _log("marker_shown", _ids[Index], "system", $"{{\"x\":{F(p.x)},\"z\":{F(p.y)}}}");
            Show?.Invoke(_ids[Index], p);
        }

        /// <summary>Feed the head position (world x, z) every frame.</summary>
        public void Update(Vector2 head)
        {
            if (_last.HasValue) DistanceM += Vector2.Distance(_last.Value, head);
            _last = head;
            if (!Current.HasValue) return;
            if (Vector2.Distance(head, Current.Value) <= ReachRadius)
            {
                _log("marker_reached", CurrentId, "human", $"{{\"distance_m\":{F(DistanceM)}}}");
                Next();
            }
        }

        public string EndDetails() => $"\"markers_reached\":{Math.Max(0, Index)},\"distance_m\":{F(DistanceM)}";
        static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    }

    // ------------------------------------------------------------------ collaboration
    /// <summary>
    /// Tower of N pieces built level by level. Who may place: the participant always; Pip only when the
    /// block's permission allows it (place_piece: on request; continue_alone: by itself every Interval s).
    /// </summary>
    public sealed class CollabLogic
    {
        public const float ContinueIntervalS = 3f;

        public readonly string TaskId, Permission;
        readonly string[] _pieces;
        readonly ActivityLog _log;
        readonly HashSet<string> _placed = new();
        float _timer;
        public string AgentPiece { get; private set; }   // piece Pip is carrying, if any
        public int Placed => _placed.Count;
        public int ByHuman { get; private set; }
        public int ByAgent { get; private set; }
        public int Requests { get; private set; }
        public bool Completed => _placed.Count >= _pieces.Length;
        public float Progress => _pieces.Length == 0 ? 1 : _placed.Count / (float)_pieces.Length;
        public bool AgentMayPlace => Permission is "place_piece" or "continue_alone";

        public CollabLogic(string taskId, int pieces, ActivityLog log)
        {
            TaskId = taskId;
            Permission = taskId switch
            {
                "collab_human_plus_agent" => "place_piece",
                "collab_agent_continuation" => "continue_alone",
                _ => "none",
            };
            _pieces = new string[pieces];
            for (int i = 0; i < pieces; i++) _pieces[i] = $"piece{i + 1}";
            _log = log;
        }

        public IReadOnlyList<string> Pieces => _pieces;
        public bool IsPlaced(string id) => _placed.Contains(id);

        public void HumanPlaced(string id)
        {
            if (!Valid(id) || id == AgentPiece) return;
            _placed.Add(id);
            ByHuman++;
            _log("piece_placed", id, "human", $"{{\"level\":{_placed.Count}}}");
        }

        /// <summary>Participant asks Pip (A button or the poke button). Returns the piece Pip should fetch, or null.</summary>
        /// While Pip is busy the press is still logged (ignored: pip_busy) but not counted as a request.
        /// preference: higher = Pip would rather take that piece (e.g. far from the participant's hands).
        public string RequestAgent(string via, Func<string, bool> available = null, Func<string, float> preference = null)
        {
            if (Permission != "place_piece" || Completed) return null;
            bool busy = AgentPiece != null;
            if (!busy) Requests++;
            _log("agent_request", "", "human", busy ? $"{{\"via\":\"{via}\",\"ignored\":\"pip_busy\"}}" : $"{{\"via\":\"{via}\"}}");
            return busy ? null : Take(available, preference);
        }

        /// <summary>continue_alone: Pip starts the next piece every interval. Returns a piece to fetch, or null.</summary>
        public string Tick(float dt, Func<string, bool> available = null, Func<string, float> preference = null)
        {
            if (Permission != "continue_alone" || Completed || AgentPiece != null) return null;
            _timer += dt;
            if (_timer < ContinueIntervalS) return null;
            _timer = 0;
            return Take(available, preference);
        }

        string Take(Func<string, bool> available, Func<string, float> preference = null)
        {
            string best = null;
            float bestScore = float.NegativeInfinity;
            foreach (var p in _pieces)   // ties keep piece order, so it stays deterministic
            {
                if (_placed.Contains(p) || (available != null && !available(p))) continue;
                float score = preference?.Invoke(p) ?? 0f;
                if (best == null || score > bestScore) { best = p; bestScore = score; }
            }
            if (best == null) return null;
            AgentPiece = best;
            _log("agent_place", best, "agent", $"{{\"level\":{_placed.Count + 1}}}");
            return best;
        }

        /// <summary>Pip's piece has snapped into the tower.</summary>
        public void AgentPlaced(string id)
        {
            if (id != AgentPiece || !AgentMayPlace) return;
            AgentPiece = null;
            _placed.Add(id);
            ByAgent++;
            _log("piece_placed", id, "agent", $"{{\"level\":{_placed.Count}}}");
        }

        /// <summary>Pip could not finish (the participant took the piece, block ended).</summary>
        public void AgentAborted() => AgentPiece = null;

        bool Valid(string id) => Array.IndexOf(_pieces, id) >= 0 && !_placed.Contains(id);

        public string EndDetails() => $"\"pieces_placed\":{Placed},\"by_human\":{ByHuman},\"by_agent\":{ByAgent},\"agent_requests\":{Requests}";
    }

    /// <summary>Turns the A button (held state each frame) and poke presses into single "ask Pip" requests.</summary>
    public sealed class AskPipInput
    {
        public const float CooldownS = 0.6f;
        bool _wasDown;
        float _since = 999f;

        /// <summary>Returns "button", "poke" or null for this frame.</summary>
        public string Update(bool buttonDown, bool poked, float dt)
        {
            _since += dt;
            string via = null;
            if (buttonDown && !_wasDown) via = "button";
            else if (poked) via = "poke";
            _wasDown = buttonDown;
            if (via == null || _since < CooldownS) return null;
            _since = 0;
            return via;
        }
    }
}
