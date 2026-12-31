using System.Numerics;

namespace SkyWright.Engine;

/// <summary>Whether a body fits at a place: it does; it may, by a rule that is not settled; or something stops it.</summary>
public enum NpcRoom { Clear, Contested, Stopped }

/// <summary>What a body meets at a place, and the first object that says so (-1: none).</summary>
public readonly record struct NpcContact(NpcRoom Room, int Owner, NpcContactWhy Why);

public enum NpcContactWhy { None, Solid, LowObstacle, HeadRoom, LayerContact, UnsettledBox, OpenDoor, LockedDoor, PresenceUnread, LooseItem }

/// <summary>The solids of one room as an NPC's body meets them. A closed door that is not locked is no obstacle: an NPC opens it.</summary>
public sealed class NpcObstacles
{
    const float Cell = 64;
    /// <summary>What lies loose and moves when it is met. No lab run put one in an NPC's way, so it closes nothing.</summary>
    static readonly HashSet<string> Loose = new(StringComparer.Ordinal) { "MiscItem", "Weapon", "Armor", "Book", "Ingredient", "Ingestible", "Ammunition", "Key", "Scroll", "SoulGem", "MoveableStatic" };
    readonly record struct Solid(AccessWorldTriangle T, Vector3 Min, Vector3 Max, NpcContactWhy Open);
    readonly List<Solid> _all = [];
    readonly Dictionary<(int, int), List<int>> _grid = [];
    readonly List<int> _large = [];
    readonly float _stop, _pass;

    public NpcObstacles(AccessScene scene, float bodyScale)
    {
        float f = NpcPhysics.HeadFactor(bodyScale); _stop = NpcPhysics.HeadStop * f; _pass = NpcPhysics.HeadPass * f;
        var doors = scene.Doors.ToDictionary(d => d.Ref);
        foreach (var t in scene.Collision.Triangles)
        {
            if (scene.ExcludesNpc(t)) continue;
            var open = NpcContactWhy.None;
            if (doors.TryGetValue(t.Owner, out var door))
            {
                if (door.Lock is { Level: > 0 }) open = NpcContactWhy.LockedDoor;
                else if (door.OpenByDefault) open = NpcContactWhy.OpenDoor;
                else continue;
            }
            else if (!scene.Refs[t.Owner].PresenceSettled) open = NpcContactWhy.PresenceUnread;
            else if (scene.ContactOpen(t.Owner, t.Layer)) open = NpcContactWhy.LayerContact;
            else if (scene.Refs[t.Owner].BaseType is { } type && Loose.Contains(type)) open = NpcContactWhy.LooseItem;
            Add(t, open);
        }
        foreach (var box in scene.UnsettledBoxes) foreach (var t in box.Faces) Add(t, NpcContactWhy.UnsettledBox);
        _asked = new int[_all.Count];
    }
    readonly int[] _asked; int _ask;

    void Add(AccessWorldTriangle t, NpcContactWhy open)
    {
        int id = _all.Count; Vector3 min = Vector3.Min(t.A, Vector3.Min(t.B, t.C)), max = Vector3.Max(t.A, Vector3.Max(t.B, t.C));
        _all.Add(new(t, min, max, open));
        int x0 = (int)MathF.Floor(min.X / Cell), x1 = (int)MathF.Floor(max.X / Cell), y0 = (int)MathF.Floor(min.Y / Cell), y1 = (int)MathF.Floor(max.Y / Cell);
        if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) > 256) { _large.Add(id); return; }
        for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) (_grid.TryGetValue((x, y), out var l) ? l : _grid[(x, y)] = []).Add(id);
    }

    void Meet(Vector2 a, Vector2 b, float r, float low, float high, int except, List<int> into)
    {
        into.Clear(); _ask++;
        Vector2 min = Vector2.Min(a, b) - new Vector2(r), max = Vector2.Max(a, b) + new Vector2(r);
        void Ask(List<int> ids)
        {
            foreach (int id in ids)
            {
                if (_asked[id] == _ask) continue; _asked[id] = _ask; var s = _all[id];
                if (s.T.Owner == except || s.Min.Z > high || s.Max.Z < low || s.Min.X > max.X || s.Max.X < min.X || s.Min.Y > max.Y || s.Max.Y < min.Y) continue;
                if (AccessCollisionIndex.SheetMeets(a, b, r, low, high, s.T)) into.Add(id);
            }
        }
        for (int x = (int)MathF.Floor(min.X / Cell); x <= (int)MathF.Floor(max.X / Cell); x++)
            for (int y = (int)MathF.Floor(min.Y / Cell); y <= (int)MathF.Floor(max.Y / Cell); y++)
                if (_grid.TryGetValue((x, y), out var l)) Ask(l);
        Ask(_large);
    }

    readonly List<int> _hits = [], _more = [], _near = [], _low = [];

    /// <summary>What a body meets going straight from <paramref name="a"/> to <paramref name="b"/>, a short way (the ground between them is taken as level at the higher). <paramref name="top"/>: the highest ground within the body's reach (<see cref="NpcNavGraph.TopOf"/>). <paramref name="except"/>: an object left out.</summary>
    public NpcContact At(Vector3 a, Vector3 b, float top, float radius, int except = -1, Func<int, bool>? ignore = null)
    {
        float z = MathF.Max(a.Z, b.Z); top = MathF.Max(top, z); Vector2 p = new(a.X, a.Y), q = new(b.X, b.Y);
        float low = top + NpcPhysics.Step;
        Meet(p, q, radius, low, z + _pass, except, _hits);
        var said = new NpcContact(NpcRoom.Clear, -1, NpcContactWhy.None); _low.Clear();
        foreach (int id in _hits)
        {
            var s = _all[id]; if (_low.Contains(s.T.Owner)) continue;
            if (ignore?.Invoke(s.T.Owner) == true) continue;
            if (s.Open != NpcContactWhy.None) { said = new(NpcRoom.Contested, s.T.Owner, s.Open); continue; }
            if (s.Min.Z >= z + _stop || !AccessCollisionIndex.SheetMeets(p, q, radius, low, z + _stop, s.T)) { if (said.Room == NpcRoom.Clear) said = new(NpcRoom.Contested, s.T.Owner, NpcContactWhy.HeadRoom); continue; }
            if (Deep(s.T.Owner, z) || !Low(s.T.Owner)) return new(NpcRoom.Stopped, s.T.Owner, NpcContactWhy.Solid);
            _low.Add(s.T.Owner);
            if (said.Room == NpcRoom.Clear) said = new(NpcRoom.Contested, s.T.Owner, NpcContactWhy.LowObstacle);
        }
        return said;

        // it stands on the floor here and nothing of it is higher than what thin things were climbed at
        bool Low(int owner)
        {
            float over = top + NpcPhysics.Climb;
            foreach (int id in _hits) if (_all[id].T.Owner == owner && _all[id].Max.Z >= over && AccessCollisionIndex.SheetMeets(p, q, radius, over, z + _pass, _all[id].T)) return false;
            Meet(p, q, radius, z - NpcPhysics.Step, z + NpcPhysics.Floating - 0.5f, except, _more);
            return _more.Any(id => _all[id].T.Owner == owner);
        }
    }

    /// <summary>What holds for a body at every place within <paramref name="r"/> of a point, the ground there no more than <paramref name="dz"/> higher or lower and the highest ground in reach between <paramref name="least"/> and <paramref name="most"/>: it is stopped at each (with one object that stops it), at none,
    /// or neither can be said of all of them (null).</summary>
    public (bool? Stopped, int Owner) Over(Vector3 c, float r, float dz, float least, float most, Func<int, bool>? ignore)
    {
        float z = c.Z, wide = NpcPhysics.Radius + r, narrow = NpcPhysics.Radius - r; var p = new Vector2(c.X, c.Y);
        Meet(p, p, wide, least + NpcPhysics.Step, z + dz + _stop, -1, _hits);
        _hits.RemoveAll(id => _all[id].Open != NpcContactWhy.None || ignore?.Invoke(_all[id].T.Owner) == true);
        if (_hits.Count == 0) return (false, -1);
        Meet(p, p, wide, z - dz - NpcPhysics.Step, z + dz + _pass, -1, _near); bool none = true;
        _low.Clear();
        foreach (int hit in _hits)
        {
            int owner = _all[hit].T.Owner; if (_low.Contains(owner)) continue; _low.Add(owner);
            bool Any(float radius, float from, float to)
            {
                if (radius <= 0 || from > to) return false;
                foreach (int id in _near) if (_all[id] is var s && s.T.Owner == owner && s.Max.Z >= from && s.Min.Z <= to && AccessCollisionIndex.SheetMeets(p, p, radius, from, to, s.T)) return true;
                return false;
            }
            bool low = !Any(wide, least + NpcPhysics.Climb, z + dz + _pass) && Any(narrow, z + dz - NpcPhysics.Step, z - dz + NpcPhysics.Floating - 0.5f) && !Deep(owner, z - dz);
            if (low) continue;
            none = false;
            if (Any(narrow, most + NpcPhysics.Step, z - dz + _stop)
                && (Any(narrow, most + NpcPhysics.Climb, z - dz + _pass) || !Any(wide, z - dz - NpcPhysics.Step, z + dz + NpcPhysics.Floating - 0.5f) || Deep(owner, z + dz))) return (true, owner);
        }
        return (none ? false : null, -1);
    }

    /// <summary>Whether an object is a low box as deep as the one that stopped NPCs, above ground at this height.</summary>
    bool Deep(int owner, float z)
    {
        if (!_box.TryGetValue(owner, out var b)) { var own = _all.Where(s => s.T.Owner == owner && s.Open == NpcContactWhy.None).ToList(); _box[owner] = b = (own.Max(s => s.Max.Z), Width([.. own.SelectMany(s => new[] { s.T.A, s.T.B, s.T.C }).Select(v => new Vector2(v.X, v.Y)).Distinct()])); }
        return b.Top - z >= NpcPhysics.DeepHigh && b.Top - z <= NpcPhysics.Climb && b.Wide >= NpcPhysics.DeepWide - 0.5f;
    }
    readonly Dictionary<int, (float Top, float Wide)> _box = [];

    /// <summary>The least width of points on the plan, whatever way they are turned.</summary>
    static float Width(List<Vector2> points)
    {
        static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
        var by = points.OrderBy(p => p.X).ThenBy(p => p.Y).ToList(); var hull = new List<Vector2>();
        foreach (var half in new[] { by, Enumerable.Reverse(by).ToList() })
        {
            int first = hull.Count;
            foreach (var p in half) { while (hull.Count >= first + 2 && Cross(hull[^1] - hull[^2], p - hull[^1]) <= 0) hull.RemoveAt(hull.Count - 1); hull.Add(p); }
            if (hull.Count > first) hull.RemoveAt(hull.Count - 1);
        }
        float least = float.MaxValue;
        for (int i = 0; i < hull.Count; i++) if (hull[(i + 1) % hull.Count] - hull[i] is var e && e.Length() > 1e-3f) least = MathF.Min(least, hull.Max(p => MathF.Abs(Cross(e, p - hull[i]))) / e.Length());
        return least == float.MaxValue ? 0 : least;
    }

    /// <summary>The first solid thing, higher than a table, on the straight line between two points: what separates a body from what it uses (-1: none).</summary>
    public int Between(Vector3 from, Vector3 to, int except, int also = -1)
    {
        float z = MathF.Max(from.Z, to.Z - NpcPhysics.Climb);
        Meet(new(from.X, from.Y), new(to.X, to.Y), 1, z + NpcPhysics.Climb + 1, z + 100, except, _more);
        foreach (int id in _more) if (_all[id] is { Open: NpcContactWhy.None } s && s.T.Owner != also) return s.T.Owner;
        return -1;
    }
}
