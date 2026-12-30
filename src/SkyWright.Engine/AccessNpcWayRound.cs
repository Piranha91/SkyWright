using System.Numerics;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// AN OBJECT ON A SHORT WAY. In the lab (games R1 and R2, 2026-12-23) an NPC whose straight way a plain box closed stopped at the box and did not walk round it, though
// whole navmesh led round (RW128, RW256, RW600, RPost: 0 of 4 each). So a walk that is there only by going round an object a selected mod put on a short way is not called
// open. It is no loss either: whether this NPC takes the other way was not measured. The short ways here are this check's own candidates over linked navmesh,
// as short as its search finds them; none is claimed to be the shortest, nor to be the way the game picks. Two things are told apart. That it is not known now: an object stands on the short way from where the NPC starts to the place the
// answer credits, and the object, the start, the target or the walking ground of that way differs from before. That the way was open before and that this object, from this mod, cut it: only where the same
// start and the same target had that way before, on whole navmesh with nothing on it. Where all four are what they were, nothing is said of the selected mods.

/// <summary>What the looks for short ways cost: how many were made, the places they settled and asked a way by, the ways pulled straight and those kept as different; the lines between two places asked
/// of the navmesh and those worked out (the others were remembered), the pieces of ways asked for what stands on them and those worked out, and the readings of the solids on them (near each piece once, with the faces that could stop the body; on the bare line
/// of each of its stretches such a face reaches; round the line where something on it could stop the body).</summary>
public sealed record AccessWayWork(int Sought = 0, int Places = 0, int Pulled = 0, int Kept = 0, long Lines = 0, long LinesMade = 0, long Pieces = 0, long PiecesMade = 0, long NearReadings = 0, long FacesNear = 0, long BareReadings = 0, long RoundReadings = 0)
{
    public static AccessWayWork operator +(AccessWayWork a, AccessWayWork b) => new(a.Sought + b.Sought, a.Places + b.Places, a.Pulled + b.Pulled, a.Kept + b.Kept, a.Lines + b.Lines, a.LinesMade + b.LinesMade,
        a.Pieces + b.Pieces, a.PiecesMade + b.PiecesMade, a.NearReadings + b.NearReadings, a.FacesNear + b.FacesNear, a.BareReadings + b.BareReadings, a.RoundReadings + b.RoundReadings);
    public static AccessWayWork operator -(AccessWayWork a, AccessWayWork b) => new(a.Sought - b.Sought, a.Places - b.Places, a.Pulled - b.Pulled, a.Kept - b.Kept, a.Lines - b.Lines, a.LinesMade - b.LinesMade,
        a.Pieces - b.Pieces, a.PiecesMade - b.PiecesMade, a.NearReadings - b.NearReadings, a.FacesNear - b.FacesNear, a.BareReadings - b.BareReadings, a.RoundReadings - b.RoundReadings);
}

/// <summary>There are more short ways between two places than <see cref="AccessNpcGround.MostWays"/>.</summary>
sealed class ShortWaysTooMany(int asked) : Exception($"more than {asked} short ways")
{
    public int Asked => asked;
}

public sealed partial class AccessNpcGround
{
    /// <summary>The cost of the looks for short ways on this ground so far.</summary>
    internal AccessWayWork WayWork { get; private set; } = new();
    /// <summary>How many different ways one look keeps before it gives up: the use is then not settled, never clear.</summary>
    internal int MostWays { get; set; } = 20000;
    /// <summary>False: every line and piece is worked out each time it is asked for, and what stands round every line is read, for a test to compare with.</summary>
    internal bool RememberWays { get; set; } = true;
    /// <summary>The lines and pieces remembered now.</summary>
    internal int WaysRemembered => _lines.Count + _pieces.Count;
    // the answers for one exact pair of places in one direction, yes and no alike: a ground does not change
    readonly Dictionary<(Vector3, Vector3), IReadOnlyList<(NavGraph.TriRef Tri, float From, float To)>?> _lines = new();
    readonly Dictionary<(Vector3, Vector3, int), IReadOnlyList<(int Object, float From, float To)>> _pieces = new();

    /// <summary>How often the short ways between two places were asked for, how many places its searches settled, and how many lines were tested against the navmesh.</summary>
    internal int WaysSought { get; private set; }
    internal int WayPlaces { get; private set; }
    internal int WayLines { get; private set; }
    /// <summary>How many ways were laid out beside the first; and how often no way was sought because an end lies off the navmesh, or none was found because no links join the two.</summary>
    internal int WaysTried { get; private set; }
    internal int WaysOffNavmesh { get; private set; }
    internal int WaysNotJoined { get; private set; }

    /// <summary>The part of the line from <paramref name="a"/> to <paramref name="b"/> that lies in a triangle in plan, its edges included, as fractions of the line.</summary>
    static (float From, float To)? Within(NavGraph.Node n, Vector3 a, Vector3 b)
    {
        const float e = 0.01f;
        float from = 0, to = 1;
        float area = (n.B.X - n.A.X) * (n.C.Y - n.A.Y) - (n.B.Y - n.A.Y) * (n.C.X - n.A.X);
        if (MathF.Abs(area) < 1e-3f) return null;
        foreach (var (p, q) in new[] { (n.A, n.B), (n.B, n.C), (n.C, n.A) })
        {
            // how far inside the edge each end of the line lies
            float length = Vector2.Distance(new(p.X, p.Y), new(q.X, q.Y));
            float In(Vector3 v) => ((q.X - p.X) * (v.Y - p.Y) - (q.Y - p.Y) * (v.X - p.X)) * MathF.Sign(area) / length + e;
            float da = In(a), db = In(b);
            if (da < 0 && db < 0) return null;
            if (da < 0) from = MathF.Max(from, da / (da - db));
            else if (db < 0) to = MathF.Min(to, da / (da - db));
        }
        return from <= to ? (from, to) : null;
    }

    /// <summary>The navmesh triangles a straight line crosses, each entered from the one before by a link the record stores, with the part of the line in each;
    /// null where the line leaves the navmesh or crosses from one triangle to another nothing links it to.</summary>
    IReadOnlyList<(NavGraph.TriRef Tri, float From, float To)>? Line(Vector3 a, IEnumerable<NavGraph.TriRef> under, Vector3 b, Func<NavGraph.TriRef, bool> end)
    {
        WayLines++;
        const float cell = 128;
        _ = TrianglesUnder(a);
        static int C(float v) => (int)MathF.Floor(v / cell);
        var on = new Dictionary<NavGraph.TriRef, (float From, float To)>();
        var (a2, d) = (new Vector2(a.X, a.Y), new Vector2(b.X - a.X, b.Y - a.Y));
        for (int x = C(MathF.Min(a.X, b.X)); x <= C(MathF.Max(a.X, b.X)); x++)
            for (int y = C(MathF.Min(a.Y, b.Y)); y <= C(MathF.Max(a.Y, b.Y)); y++)
            {
                var mid = new Vector2((x + 0.5f) * cell, (y + 0.5f) * cell);
                float t = d.LengthSquared() < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(mid - a2, d) / d.LengthSquared(), 0, 1);
                if (Vector2.Distance(mid, a2 + d * t) > cell || !_trisNear!.TryGetValue((x, y), out var here)) continue;
                foreach (var tri in here) if (!on.ContainsKey(tri) && Within(_stored[tri], a, b) is { } part) on[tri] = part;
            }
        const float touch = 1e-4f;
        var got = new List<NavGraph.TriRef>(); var seen = new HashSet<NavGraph.TriRef>();
        foreach (var t in under) if (on.TryGetValue(t, out var part) && part.From <= touch && seen.Add(t)) got.Add(t);
        for (int i = 0; i < got.Count; i++)
            foreach (var (to, _, _) in _stored[got[i]].Links)
                if (on.TryGetValue(to, out var part) && part.From <= on[got[i]].To + touch && part.To >= on[got[i]].From - touch && seen.Add(to)) got.Add(to);
        return got.Any(t => on[t].To >= 1 - touch && end(t)) ? [.. got.Select(t => (t, on[t].From, on[t].To))] : null;
    }

    IReadOnlyList<(NavGraph.TriRef Tri, float From, float To)>? Line(Vector3 a, Vector3 b)
    {
        WayWork = WayWork with { Lines = WayWork.Lines + 1 };
        if (RememberWays && _asStored is { } room) return room.Line(a, b);
        if (RememberWays && _lines.TryGetValue((a, b), out var known)) return known;
        WayWork = WayWork with { LinesMade = WayWork.LinesMade + 1 };
        var to = Underfoot(b).Tris; var made = Line(a, Underfoot(a).Tris, b, to.Contains);
        if (!RememberWays) return made;
        if (_lines.Count > 1_000_000) _lines.Clear();
        return _lines[(a, b)] = made;
    }

    /// <summary>One search over the walking ground alone, whatever stands on it, from a place in straight pieces between samples: how far each place is and the
    /// place before it. A piece is taken only where the whole of it lies on linked navmesh. <c>Back</c>: toward the place, against the direction of the links.</summary>
    sealed class Ways(Vector3 from, bool back)
    {
        public readonly Vector3 From = from;
        public readonly bool Back = back;
        public readonly Dictionary<int, (float Far, int Before)> At = new();
        public readonly HashSet<int> Settled = [];
    }

    const int Origin = -1;

    /// <summary>Search from <paramref name="from"/>, giving up on places farther than <paramref name="most"/> by way of <paramref name="toward"/>; stops at the
    /// first place in a triangle <paramref name="end"/> takes, null: goes on until every such place is settled.</summary>
    (Ways Ways, int? End) Search(Vector3 from, Vector3 toward, bool back, float most, Func<NavGraph.TriRef, bool>? end)
    {
        var w = new Ways(from, back);
        var under = Underfoot(from).Tris;
        // each offer waits with the cost it was made at: one that a shorter offer or a dropped place has overtaken is passed over
        var queue = new PriorityQueue<(int K, float Far, int Before), (float, int)>();
        Vector3 P(int k) => k == Origin ? from : _samples[k].P;
        bool Straight(int before, int k)
        {
            var (a, b) = back ? (k, before) : (before, k);
            return Line(P(a), a == Origin ? under : [_samples[a].Tri], P(b), b == Origin ? under.Contains : t => t == _samples[b].Tri) is not null;
        }
        void Offer(int k, float far, int before)
        {
            if (w.Settled.Contains(k) || w.At.TryGetValue(k, out var had) && had.Far <= far) return;
            float whole = far + Vector3.Distance(_samples[k].P, toward);
            if (whole > most) return;
            w.At[k] = (far, before); queue.Enqueue((k, far, before), (whole, k));
        }
        foreach (var k in under.SelectMany(SamplesOf)) Offer(k, Vector3.Distance(from, _samples[k].P), Origin);
        while (queue.TryDequeue(out var offer, out _))
        {
            int k = offer.K;
            if (w.Settled.Contains(k) || !w.At.TryGetValue(k, out var live) || live != (offer.Far, offer.Before)) continue;
            if ((++WayPlaces & 63) == 0 && InterruptNaming?.Invoke() == true) throw new NpcBudgetStop();
            // a place was offered by the straight way from the place before its neighbour; where that leaves the navmesh, it is the nearest settled neighbour that leads here
            if (w.At[k].Before != Origin || !under.Contains(_samples[k].Tri))
                if (!Straight(w.At[k].Before, k))
                {
                    var by = Neighbours(k).Where(n => w.Settled.Contains(n) && (back ? MayStep(k, n, AccessPass.Strict) : MayStep(n, k, AccessPass.Strict)))
                                          .Select(n => (Far: w.At[n].Far + Vector3.Distance(_samples[n].P, _samples[k].P), N: n)).Order().First();
                    float was = w.At[k].Far;
                    w.At[k] = (by.Far, by.N);
                    // farther than it was offered: it waits its turn again
                    if (by.Far > was + 1e-3f) { float whole = by.Far + Vector3.Distance(_samples[k].P, toward); if (whole <= most) queue.Enqueue((k, by.Far, by.N), (whole, k)); else w.At.Remove(k); continue; }
                }
            w.Settled.Add(k);
            if (end?.Invoke(_samples[k].Tri) == true) return (w, k);
            foreach (var n in Neighbours(k))
                if (!w.Settled.Contains(n) && (back ? MayStep(n, k, AccessPass.Strict) : MayStep(k, n, AccessPass.Strict)))
                    Offer(n, (w.At[k].Before == Origin ? 0 : w.At[w.At[k].Before].Far) + Vector3.Distance(P(w.At[k].Before), _samples[n].P), w.At[k].Before);
        }
        return (w, null);
    }

    /// <summary>The places of a search from its beginning to <paramref name="k"/>, the beginning left out.</summary>
    List<Vector3> Before(Ways w, int k)
    {
        var way = new List<Vector3>();
        for (int at = k; at != Origin; at = w.At[at].Before) way.Add(_samples[at].P);
        way.Reverse();
        return way;
    }

    static float Length(IReadOnlyList<Vector3> way) => Enumerable.Range(1, way.Count - 1).Sum(i => Vector3.Distance(way[i - 1], way[i]));

    /// <summary>A way with every bend left out that the navmesh does not need.</summary>
    List<Vector3> Pulled(List<Vector3> way)
    {
        for (bool less = true; less;)
        {
            less = false;
            for (int i = 1; i + 1 < way.Count; i++)
                if (Line(way[i - 1], way[i + 1]) is not null) { way.RemoveAt(i--); less = true; }
        }
        return way;
    }

    /// <summary>Short ways from one place to another over linked navmesh, whatever stands on it, the shorter first: the straight line where the navmesh holds it, and nothing else; else a way
    /// found and those by any other place that are longer by no more than one raster square (<see cref="Step"/>, as fine as the search measures) than the least long of them.
    /// The search is not exact: a way less long than all of them may exist. None where the navmesh does not join the two. <paramref name="every"/>: no way is left out before the last, for a test to
    /// compare with.</summary>
    internal IReadOnlyList<IReadOnlyList<Vector3>> ShortWays(Vector3 a, Vector3 b, int? except, bool every = false)
    {
        if (every || !RememberWays) return ShortWaysSought(a, b, every);
        // the navmesh alone answers, and it is the same whatever position the room's doors are in and whichever boxes stand: the room's own ground keeps the answer for all of them
        if ((_bare ?? _asStored) is { } room) return room.ShortWays(a, b, except);
        return _shortWays.TryGetValue((a, b), out var known) ? known : _shortWays[(a, b)] = ShortWaysSought(a, b, every);
    }
    readonly Dictionary<(Vector3, Vector3), IReadOnlyList<IReadOnlyList<Vector3>>> _shortWays = new();

    IReadOnlyList<IReadOnlyList<Vector3>> ShortWaysSought(Vector3 a, Vector3 b, bool every)
    {
        WaysSought++; int settled = WayPlaces; WayWork = WayWork with { Sought = WayWork.Sought + 1 };
        if (Underfoot(a).Tris.Count == 0 || Underfoot(b).Tris is not { Count: > 0 } goal) { WaysOffNavmesh++; return []; }
        if (Line(a, b) is not null) return [[a, b]];
        var (first, end) = Search(a, b, false, float.PositiveInfinity, goal.Contains);
        if (end is not { } last) { WaysNotJoined++; return []; }
        var ways = new List<(IReadOnlyList<Vector3> Way, float Far)>();
        void Add(IReadOnlyList<Vector3> way) => ways.Add((way, Length(way)));
        Add(Pulled([a, .. Before(first, last), b]));
        float most = ways[0].Far + Step;
        var (there, _) = Search(a, b, false, most, null);
        var (back, _) = Search(b, a, true, most, null);
        WayWork = WayWork with { Places = WayWork.Places + WayPlaces - settled };
        var by = there.Settled.Where(back.Settled.Contains).Select(k => (K: k, Far: there.At[k].Far + back.At[k].Far)).Where(x => x.Far <= most).OrderBy(x => x.Far).ThenBy(x => x.K).ToList();
        // by every place, not only those near an object, nor one place alone of those between the same two bends: a way that grazes an object at one place is cut by it at another, and which places
        // remain in a way is known only once it is pulled straight (AccessWaySweepTests). Equal ways are told once
        var had = new HashSet<IReadOnlyList<Vector3>>(SameWay.One) { ways[0].Way }; int turn = 0;
        foreach (var (k, far) in by)
        {
            if (far > most) break;
            if ((++turn & 63) == 0 && InterruptNaming?.Invoke() == true) throw new NpcBudgetStop();
            WayWork = WayWork with { Pulled = WayWork.Pulled + 1 };
            var rest = Before(back, k); rest.Reverse();
            var way = Pulled([a, .. Before(there, k), .. rest.Skip(1), b]); float length = Length(way);
            if (length > most || !every && !had.Add(way)) continue;
            if (had.Count > MostWays) throw new ShortWaysTooMany(MostWays);
            ways.Add((way, length)); WaysTried++; WayWork = WayWork with { Kept = WayWork.Kept + 1 };
            if (!every) most = MathF.Min(most, length + Step);
        }
        if (every) most = MathF.Min(most, ways.Min(w => w.Far) + Step);
        return [.. ways.Where(w => w.Far <= most).OrderBy(w => w.Far).Select(w => w.Way)];
    }

    sealed class SameWay : IEqualityComparer<IReadOnlyList<Vector3>>
    {
        public static readonly SameWay One = new();
        public bool Equals(IReadOnlyList<Vector3>? a, IReadOnlyList<Vector3>? b) => a!.SequenceEqual(b!);
        public int GetHashCode(IReadOnlyList<Vector3> way) { var h = new HashCode(); foreach (var p in way) h.Add(p); return h.ToHashCode(); }
    }

    /// <summary>The points of a way every half raster square, on the linked navmesh under it; null where the way does not lie on it.</summary>
    internal IReadOnlyList<Vector3>? Along(IReadOnlyList<Vector3> way)
    {
        var at = new List<Vector3>();
        for (int i = 1; i < way.Count; i++)
        {
            var (a, b) = (way[i - 1], way[i]);
            if (Line(a, b) is not { } on) return null;
            float length = Vector2.Distance(new(a.X, a.Y), new(b.X, b.Y));
            for (float s = 0; s < length; s += Step / 2) at.Add(OnLine(on, a, b, s / length));
            at.Add(OnLine(on, a, b, 1));
        }
        return at;
    }

    Vector3 OnLine(IReadOnlyList<(NavGraph.TriRef Tri, float From, float To)>? on, Vector3 a, Vector3 b, float t)
    {
        var p = Vector3.Lerp(a, b, t);
        float at = float.NaN;
        if (on is not null)
            for (int i = 0; i < on.Count; i++)
                if (on[i].From <= t + 1e-4f && on[i].To >= t - 1e-4f && HeightIn(on[i].Tri, p.X, p.Y) is var z && !(MathF.Abs(z - p.Z) >= MathF.Abs(at - p.Z))) at = z;
        return float.IsNaN(at) ? p : p with { Z = at };
    }

    /// <summary>The runs on the bare line itself, each object read round it as far as the body reaches: a low bar whose sides lie just past the line's ends is a step there
    /// as it is for the body, and not a shape that floats.</summary>
    IReadOnlyList<AccessBodyRun> RunsAlongLine(Vector3 a, Vector3 b, int? except, IReadOnlyList<Face>? near, float s = 0, float to = 0)
    {
        const float w = 1e-3f;
        float feet = MathF.Min(a.Z, b.Z);
        Vector2 a2 = new(a.X, a.Y), b2 = new(b.X, b.Y), u = Vector2.Normalize(b2 - a2), n = new(-u.Y, u.X);
        Vector2[] Strip(float by) => [a2 - u * by - n * by, b2 + u * by - n * by, b2 + u * by + n * by, a2 - u * by + n * by];
        // a run stops the body only by what lies on the bare line: over the feet, and higher than its step or with a side of it hanging too high. What the line's own pieces do not show, their
        // surroundings cannot add: they only bring the lowest place of a shape further down. So what stands round the line is read only where a piece on it could stop the body
        if (near is not null)
        {
            WayWork = WayWork with { BareReadings = WayWork.BareReadings + 1 };
            var body = Body(AccessPass.Strict); float high = High(feet, body); var bare = Strip(w); bool may = false;
            foreach (var f in near)
            {
                float over = f.High - feet;
                if (f.From > to || f.To < s || over <= 0 || f.Low > high || body.StepsUp(over) && !body.Floats(over)) continue;
                float Side(Vector3 v) => Vector2.Dot(new Vector2(v.X, v.Y) - a2, n);
                var (x, y, z) = (Side(f.At[0]), Side(f.At[1]), Side(f.At[2]));
                if (MathF.Min(x, MathF.Min(y, z)) > 2 * w || MathF.Max(x, MathF.Max(y, z)) < -2 * w) continue;
                var on = ClipToPlan(f.At, bare);
                if (on.Length == 0) continue;
                float lo = on.Min(v => v.Z), hi = on.Max(v => v.Z);
                if (hi <= feet || lo > high || body.StepsUp(hi - feet) && !body.Floats(lo - feet)) continue;
                may = true; break;
            }
            if (!may) return [];
        }
        WayWork = WayWork with { RoundReadings = WayWork.RoundReadings + 1 };
        SpaceSearches++; _work[AccessPass.Strict].BodyTests++;
        List<AccessHit> UpTo(float z) => Scene.Collision.Sheet(a2 - u * Round, b2 + u * Round, Round, feet, z);
        var hits = UpTo(High(feet, Body(AccessPass.Strict))); var (all, own) = (Strip(Round), Strip(w)); Vector3[] stands = [a with { Z = feet }, b with { Z = feet }];
        return FromLowBoxes(Runs(hits, all, own, feet, AccessPass.Strict, except, stands), hits, UpTo, all, own, feet, AccessPass.Strict, except, stands);
    }

    /// <summary>What stands across a way: the objects that stop the strict body on the bare line itself and on the lines one unit to either side of it, each with the stretch of the way it stands on, in the
    /// order the way meets them. An object whose edge the line only touches does not: in the lab an NPC slid past it (RPostSide, 4 of 4). Null where a way planned in another setup does not lie on this
    /// one's linked navmesh.</summary>
    internal IReadOnlyList<(int Object, float From, float To)>? Across(IReadOnlyList<Vector3> way, int? except, bool plannedHere)
    {
        var met = new List<(int Object, float From, float To)>(); float gone = 0;
        for (int i = 1; i < way.Count; i++)
        {
            var (a, b) = (way[i - 1], way[i]);
            if (!plannedHere && Line(a, b) is null) return null;
            foreach (var (o, from, to) in AcrossPiece(a, b, except ?? -1))
            {
                int at = met.FindLastIndex(x => x.Object == o && x.To >= gone + from);
                if (at < 0) met.Add((o, gone + from, gone + to)); else met[at] = met[at] with { To = gone + to };
            }
            gone += Vector2.Distance(new(a.X, a.Y), new(b.X, b.Y));
        }
        return met;
    }

    /// <summary>What stands across one straight piece of a way, by the distance from its beginning.</summary>
    IReadOnlyList<(int Object, float From, float To)> AcrossPiece(Vector3 a, Vector3 b, int except)
    {
        if (Bare(AccessPass.Strict, a, b) is { } bare) return bare.AcrossPiece(a, b, except);
        WayWork = WayWork with { Pieces = WayWork.Pieces + 1 };
        if (RememberWays && _pieces.TryGetValue((a, b, except), out var known)) return known;
        // what stands on it is the same in the room's own ground where no moved solid comes near it
        if (RememberWays && SameLine(a, b)) return _pieces[(a, b, except)] = _asStored!.AcrossPiece(a, b, except);
        WayWork = WayWork with { PiecesMade = WayWork.PiecesMade + 1 };
        var met = new List<(int, float, float)>(); float length = Vector2.Distance(new(a.X, a.Y), new(b.X, b.Y));
        var on = Line(a, b);
        if (length >= 1e-3f)
        {
            var side = new Vector3(-(b.Y - a.Y), b.X - a.X, 0) / length;
            var near = RememberWays ? Near(a, b, on, except) : null; var at = new Dictionary<float, Vector3>();
            var plain = _bare?.AcrossPiece(a, b, except);
            for (float s = 0; s < length - 1e-3f && (near is not { Count: 0 } || Scene.BoxesStanding.Count > 0); s += Step / 2)
            {
                float to = MathF.Min(s + Step, length);
                // a stretch no such face reaches has nothing on its line
                bool boxes = Scene.BoxesStanding.Count > 0;
                if (!boxes && near is not null && !near.Any(f => f.From <= to && f.To >= s)) continue;
                if (!at.TryGetValue(s, out var p)) p = OnLine(on, a, b, s / length);
                if (!at.TryGetValue(to, out var q)) at[to] = q = OnLine(on, a, b, to / length);
                // beside a box every face is read: a face too low to stop the body may still be the top of a box with too little room over it
                if (boxes) boxes = BoxNear(p, q, Round + 4);
                // no box near this stretch: what the room without boxes has on it
                if (plain is not null && Bare(AccessPass.Strict, p, q) is not null) { met.AddRange(plain.Where(x => x.From == s)); continue; }
                IReadOnlyList<int> Stop(float off) => [.. RunsAlongLine(p + side * off, q + side * off, except, boxes ? null : near, s, to).Where(r => r.Stops).SelectMany(r => r.Named)];
                if (Stop(0) is { Count: > 0 } && Stop(1) is { Count: > 0 } left && Stop(-1) is { Count: > 0 } right)
                    foreach (var o in left.Concat(right).Distinct()) met.Add((o, s, to));
            }
        }
        if (!RememberWays) return met;
        if (_pieces.Count > 1_000_000) _pieces.Clear();
        return _pieces[(a, b, except)] = met;
    }

    /// <summary>One face near a piece of a way: its corners, its lowest and highest place, and from where to where along the piece it reaches.</summary>
    readonly record struct Face(Vector3[] At, float Low, float High, float From, float To);

    /// <summary>The faces that could stop a body on this piece of a way, on its line or one unit beside it: found once for the piece, not for each stretch of it. Left out: a face that at the lowest
    /// place of the piece is no more than a step and hangs over nothing, for it is no more anywhere on it.</summary>
    List<Face> Near(Vector3 a, Vector3 b, IReadOnlyList<(NavGraph.TriRef Tri, float From, float To)>? on, int except)
    {
        WayWork = WayWork with { NearReadings = WayWork.NearReadings + 1 };
        var body = Body(AccessPass.Strict); float lowest = MathF.Min(a.Z, b.Z), highest = MathF.Max(a.Z, b.Z);
        foreach (var (tri, from, to) in on ?? [])
            foreach (float t in new[] { from, to })
            {
                var p = Vector3.Lerp(a, b, t); float z = HeightIn(tri, p.X, p.Y);
                (lowest, highest) = (MathF.Min(lowest, z), MathF.Max(highest, z));
            }
        lowest -= 1; highest += 1;
        var faces = new List<Face>(); var u = Vector2.Normalize(new(b.X - a.X, b.Y - a.Y));
        float Far(Vector3 v) => Vector2.Dot(new Vector2(v.X - a.X, v.Y - a.Y), u);
        foreach (var h in Scene.Collision.Sheet(new(a.X, a.Y), new(b.X, b.Y), 1.1f, lowest, High(highest, body)))
        {
            if (h.Owner == except || !LayerStops(Scene.Collision.Triangles[h.Triangle], AccessPass.Strict)) continue;
            var t = Scene.Collision.Triangles[h.Triangle]; float high = MathF.Max(t.A.Z, MathF.Max(t.B.Z, t.C.Z)), over = high - lowest;
            if (over > 0 && !(body.StepsUp(over) && !body.Floats(over))) 
                faces.Add(new([t.A, t.B, t.C], MathF.Min(t.A.Z, MathF.Min(t.B.Z, t.C.Z)), high, MathF.Min(Far(t.A), MathF.Min(Far(t.B), Far(t.C))) - 0.01f, MathF.Max(Far(t.A), MathF.Max(Far(t.B), Far(t.C))) + 0.01f));
        }
        WayWork = WayWork with { FacesNear = WayWork.FacesNear + faces.Count };
        return faces;
    }
}

sealed partial class NpcAccessRun
{
    /// <summary>For the use being judged, in each setup it was measured in: the target's room, the NPC's body and the target itself.</summary>
    readonly Dictionary<(string Arm, string Use), (string Cell, AccessNpcWalker Walker, int Target)> _walks = new();
    readonly Dictionary<(string Arm, string Use), NotAssessedReason?> _rounds = new();

    /// <summary>IS THIS WALK A PROOF? The one question for every place that reads a walk of the strict body as proof that NPCs get to a use: the answer of the combined setup, an earlier setup a loss is
    /// decided against, and each set of changes put back. It is asked of every step a walk passes, not once of the whole: a walk that fails at the seat has still passed the way there. A walk that nobody
    /// takes, one through a room in which an object of no known size may stand anywhere, and one that gets there only past an object that stands on a short way (<see cref="WayRound"/>) is given back as a
    /// walk that ends at its start, with the reason and, beside it, the walk as it was measured. Whatever else is open on a walk stops it at its own step.</summary>
    internal NpcUseMeasure Proved(string arm, AccessCandidateUse c, NpcUseMeasure? walked = null)
    {
        var m = walked ?? Measure(arm, c);
        if (m.Strict is not { } s || !PastTheWay(s)) return m;
        NotAssessedReason? held;
        if (NoWalk(s) is { } none) held = none;
        else if (!Options.WaysRound) return m;
        else if (!_rounds.TryGetValue((arm, c.Use.ToString()), out held)) held = _rounds[(arm, c.Use.ToString())] = WayRound(arm, c, s);
        return held is null ? m : m with { Strict = s with { Failed = AccessStep.OnTheWay, Last = AccessStep.Start, Why = held, Beside = null, Held = held, AsWalked = s } };
    }

    /// <summary>Whether a walk is credited with the way to the use: it gets there, or fails at a step after it.</summary>
    static bool PastTheWay(NpcStepResult r) => r.Failed is not { } f || AccessSteps.LastBefore(ActorClass.Npc, f) is { } l && l != AccessStep.Start;
    /// <summary>For a walk that fails at a step after the way: why it shows no way at all; null where it does. No NPC took it, or nothing is known to be clear on it.</summary>
    internal static NotAssessedReason? NoWalk(NpcStepResult r) => r.Failed is not null && (r.WalkedFrom.Count == 0 || Unsized(r)) ? r.Why : null;
    static bool Unsized(NpcStepResult r) => r.Why is { Code: NotAssessedCode.ShapeUnboundedInCell };

    /// <summary>The load orders a walk in <paramref name="arm"/> is compared with, to tell what changed on its ways. A load order none of the selected mods is in has nothing earlier: nothing is said of them there.</summary>
    IReadOnlyList<AccessPreviousState> Before(string arm, AccessCandidateUse c)
    {
        var without = AccessPreviousState.OfArm(AccessArms.WithoutSelection);
        if (arm == AccessArms.Combined) return [.. new[] { without, PreviousState(c.Use, c.Cell) }.DistinctBy(p => p.Key)];
        // with changes put back the answer is the one a scan without them would give, also of whose version of the target stands there then; put back to the base game's versions, what is left is told apart from the base game alone
        if (_undo.TryGetValue(arm, out var undone))
            return AccessPreviousState.Parse(undone.Baseline) is not { } to ? [without] : to.Kind == AccessPreviousKind.BaseGame ? [to] : [.. new[] { without, PreviousState(c.Use, c.Cell, arm), to }.DistinctBy(p => p.Key)];
        return AccessPreviousState.Parse(arm)?.Kind switch { AccessPreviousKind.ModsOwnArm => [without], AccessPreviousKind.MastersAlone => [AccessPreviousState.BaseGameAlone], _ => [] };
    }

    /// <summary>Why a walk of an earlier setup proves nothing, said of that setup.</summary>
    static NotAssessedReason NotSettledThen(NotAssessedReason why, string then) => why.Code != NotAssessedCode.NpcWayRoundUnmeasured ? why
        : NotAssessedReason.Of(why.Code, ("then", char.ToUpperInvariant(then[0]) + then[1..]), ("object", why.Parts["object"]), ("target", why.Parts["target"]));

    /// <summary>One leg of a walk that something stands across: where its NPC started, the door it came into the leg's room by (null: it started there), its room, the way, what stands there and the reference it leads to.</summary>
    sealed record CutLeg(AccessStart Start, (string Cell, Vector3 At) From, (string Cell, FormKey Door, Vector3 Landing)? Through, string Cell, AccessNpcGround Ground, IReadOnlyList<Vector3> Way, IReadOnlyList<(int Object, float From, float To)> By, FormKey To);

    /// <summary>One leg of a walk with every short way found on it, whatever stands there: where its NPC started, the door it came by, the reference it leads to and, where that is a door, the passage through it.</summary>
    sealed record WalkedLeg(AccessStart Start, (string Cell, Vector3 At) From, (string Cell, FormKey Door, Vector3 Landing)? Through, string Cell, FormKey To, (string Cell, FormKey Door, Vector3 Landing)? Leads,
                            IReadOnlyList<IReadOnlyList<Vector3>> Ways);

    /// <summary>For a use the strict body gets to: why it is not settled, where every such NPC gets there only past an object on a short way of a leg it is credited with, and the object, the NPC's start,
    /// the target or the walking ground of that way differs from before. Null: some NPC has short ways nothing stands on all along, or nothing of the four differs. An error in the look for
    /// short ways ends this use alone, with <see cref="NotAssessedCode.NpcShortWayUnread"/>. The earlier setup is measured only where something stands across a way.</summary>
    NotAssessedReason? WayRound(string arm, AccessCandidateUse c, NpcStepResult strict)
    {
        if (!_walks.TryGetValue((arm, c.Use.ToString()), out var w) || strict.UsedAt.Count == 0 || Before(arm, c) is not { Count: > 0 } earlier) return null;
        var cut = new List<CutLeg>(); var walked = new List<WalkedLeg>();
        var view = Arm(arm).View!;
        string target = view.Name(FormKey.Factory(c.Use.Target));
        static bool Fault(Exception ex) => ex is not (NpcBudgetStop or OutOfMemoryException or OperationCanceledException);
        NotAssessedReason Unread(Exception ex) => NotAssessedReason.Of(NotAssessedCode.NpcShortWayUnread, ("target", target), ("why", ex.Message.TrimEnd('.')));
        try { foreach (var start in strict.WalkedFrom) if (Open(arm, c, w, strict, start, cut, walked)) return null; }
        catch (ShortWaysTooMany ex) { return NotAssessedReason.Of(NotAssessedCode.NpcShortWaysTooMany, ("target", target), ("ways", ex.Asked.ToString(System.Globalization.CultureInfo.InvariantCulture))); }
        catch (Exception ex) when (Fault(ex)) { return Unread(ex); }
        if (cut.Count == 0) return null;
        var goal = FormKey.Factory(c.Use.Target);
        NotAssessedReason? unmeasured = null, differs = null;
        foreach (var from in earlier)
        {
            var m = Measure(from.Key, c);
            if (m.Unbuilt is { } why)
            {
                unmeasured ??= NotAssessedReason.Of(NotAssessedCode.BaselineNotMeasured, ("setup", from.Words), ("target", target), ("why", why));
                continue;
            }
            // what stood on a leg's very way before: null where it did not lie on the linked navmesh of then
            IReadOnlyList<(int Object, float From, float To)>? Then(string cell, FormKey to, IReadOnlyList<Vector3> way) =>
                Ground(from.Key, cell, w.Walker) is { } g ? g.Across(way, ApproachException(c, g, to), plannedHere: false) : null;
            // Judge the same end on the final leg, including after a change to an earlier room.
            // The same placement can keep its stand while the target marker moves.
            bool SameEnd(AccessStart start, FormKey to, Vector3 at)
            {
                if (to != goal || c.TargetKind != AccessTargetKind.Furniture) return true;
                if (m.Strict is not { } before || before.Failed is not null && before.Failed != strict.Failed) return false;
                return strict.UsedAt.Any(now => now.At == at && now.From.Contains(start)
                    && before.UsedAt.Any(old => old.At == at && old.Marker == now.Marker && old.Side == now.Side && old.From.Contains(start)));
            }
            var clearThen = new Dictionary<WalkedLeg, bool>(ReferenceEqualityComparer.Instance);
            bool ClearThen(WalkedLeg x) => clearThen.TryGetValue(x, out bool known) ? known : clearThen[x] =
                (x.Leads is not { } d || LedThere(from.Key, arm, d, w.Walker)) && x.Ways.Any(way => SameEnd(x.Start, x.To, way[^1]) && Then(x.Cell, x.To, way) is { Count: 0 });
            // whether before, by the same start, the same doors and the same target, one connected route by such ways goes through this leg, with nothing on any leg of it
            bool OpenAllAlong(CutLeg leg)
            {
                var legs = walked.Where(x => x.Start == leg.Start && x.From == leg.From).ToList();
                bool Joined((string, FormKey, Vector3)? here, Func<WalkedLeg, bool> there)
                {
                    var seen = new HashSet<(string, FormKey, Vector3)>(); var next = new Queue<(string, FormKey, Vector3)?>([here]);
                    while (next.TryDequeue(out var at))
                        foreach (var x in legs.Where(x => x.Through == at))
                        {
                            if (there(x)) return true;
                            if (x.Leads is { } on && !seen.Contains(on) && ClearThen(x)) { seen.Add(on); next.Enqueue(on); }
                        }
                    return false;
                }
                bool Goal(WalkedLeg x) => x.To == goal && ClearThen(x);
                bool This(WalkedLeg x) => x.Through == leg.Through && x.Cell == leg.Cell && x.To == leg.To && x.Ways.Contains(leg.Way);
                return Joined(null, This) && (leg.To == goal || legs.Any(x => This(x) && x.Leads is { } d && LedThere(from.Key, arm, d, w.Walker) && Joined(d, Goal)));
            }
            foreach (var leg in cut)
            {
                // a room that was not there before has no earlier way
                var then = Ground(from.Key, leg.Cell, w.Walker);
                IReadOnlyList<(int Object, float From, float To)>? stood; bool sameGround, openBefore;
                try
                {
                    stood = Then(leg.Cell, leg.To, leg.Way);
                    openBefore = stood is { Count: 0 } && SameEnd(leg.Start, leg.To, leg.Way[^1]) && OpenAllAlong(leg);
                    sameGround = then?.Along(leg.Way) is { } was && leg.Ground.Along(leg.Way) is { } now && was.Count == now.Count && was.Zip(now).All(x => MathF.Abs(x.First.Z - x.Second.Z) <= 0.5f);
                }
                catch (Exception ex) when (Fault(ex)) { return Unread(ex); }
                // each object is compared with itself on the same stretch of the way: another that stood elsewhere on it says nothing of this one
                var by = leg.By.Select(x => (x.Object, Mod: then is null ? leg.Ground.Scene.Refs[x.Object].Plugin : ChangedBy(leg.Ground, x.Object, then),
                                             Stood: stood?.Any(y => then!.Scene.Refs[y.Object].Key == leg.Ground.Scene.Refs[x.Object].Key && y.From < x.To && y.To > x.From) == true))
                               .OrderBy(x => x.Mod is not null ? 0 : x.Stood ? 2 : 1).First();
                string it = view.Name(leg.Ground.Scene.Refs[by.Object].Key);
                List<string> moved = [.. new[] { StartMoved(from.Key, arm, leg, w.Cell, w.Walker, view), Moved(from.Key, arm, w.Cell, goal, w.Walker, view), leg.To == goal ? null : Moved(from.Key, arm, leg.Cell, leg.To, w.Walker, view) }.OfType<string>()];
                // the way that was there before is asked about for the same start and the same target alone
                if (moved.Count == 0 && by.Mod is { } mod && m.Strict is { } before && PastTheWay(before) && !Unsized(before) && before.WalkedFrom.Contains(leg.Start) && openBefore)
                    return NotAssessedReason.Of(NotAssessedCode.NpcWayRoundUnmeasured, ("object", it), ("mod", mod), ("target", target));
                if (by.Mod is { } who) moved.Add($"{it} was put there or changed by {who}" + (moved.Count == 0 ? ", and no way that was open before was measured to compare with" : ""));
                // the same start, target and object, across this stretch of the way now and not before: its ground changed, or what bore the object
                else if (moved.Count == 0 && !by.Stood)
                    moved.Add(sameGround ? $"what lay under or beside {it} on that way was changed by these mods, and {it} stood there before" : $"the navmesh on that way was changed by these mods, and {it} stood there before");
                if (moved.Count > 0) differs ??= NotAssessedReason.Of(NotAssessedCode.NpcWayRoundUnmeasured, ("object", it), ("change", string.Join("; ", moved)), ("target", target));
            }
        }
        return differs ?? unmeasured;
    }

    /// <summary>What differs of where a leg's NPC starts, or comes into a later room of its walk, against an earlier setup; null: nothing.</summary>
    string? StartMoved(string arm, string now, CutLeg leg, string cell, AccessNpcWalker walker, IAccessArmView view)
    {
        bool door = leg.Start.Kind == AccessStartKind.DoorArrival;
        string name = view.Name(FormKey.Factory(leg.Start.Subject));
        var was = StartsAt(arm, leg.Start, cell, walker);
        if (was.Count == 0) return door ? $"{name} did not lead there before these mods" : $"{name} was not there before these mods";
        if (!was.Contains(leg.From)) return door ? $"NPCs coming through {name} now arrive at another place than before these mods" : $"{name} now starts at another place than before these mods";
        // the leg's own beginning is the passage of this NPC: from the same room, by the same door, into the same room, to the same place in it
        if (leg.Through is not { } by || LedThere(arm, now, by, walker)) return null;
        return $"{name} now comes into a room on the way at another place than before these mods";
    }

    /// <summary>Whether a passage was there in an earlier setup: from the same room, by the same door, into the same room, to the same place in it.</summary>
    bool LedThere(string arm, string nowArm, (string Cell, FormKey Door, Vector3 Landing) by, AccessNpcWalker walker)
    {
        var (then, now) = (Ground(arm, by.Cell, walker)?.Scene, Ground(nowArm, by.Cell, walker)!.Scene);
        string? To(AccessScene scene, string of) => scene.LoadDoors.Where(d => scene.Refs[d.Ref].Key == by.Door && V(d.Arrival) == by.Landing).Select(d => Arm(of).View!.CellOf(d.OtherDoor)).FirstOrDefault();
        return then is not null && To(then, arm) is { } into && into == To(now, nowArm);
    }

    /// <summary>What differs of a target or a door on the way against an earlier setup; null: nothing.</summary>
    string? Moved(string arm, string nowArm, string cell, FormKey key, AccessNpcWalker walker, IAccessArmView view)
    {
        AccessSceneRef? In(string a) => Ground(a, cell, walker)?.Scene.Refs.FirstOrDefault(r => r.Key == key);
        if (In(nowArm) is not { } now) return null;
        if (In(arm) is not { } was) return $"{view.Name(key)} was not there before these mods";
        if (!was.Position.Equals(now.Position)) return $"{view.Name(key)} now stands at another place than before these mods, and this is the way to where it stands now";
        return was.Rotation.Equals(now.Rotation) && was.Scale == now.Scale && was.Base == now.Base ? null : $"{view.Name(key)} was turned or changed by these mods";
    }

    /// <summary>The plugin or mod that put an object where it stands now or gave it the shape it has now, against an earlier setup; null where neither changed.</summary>
    static string? ChangedBy(AccessNpcGround now, int o, AccessNpcGround then)
    {
        var it = now.Scene.Refs[o];
        if (then.Scene.Refs.FirstOrDefault(r => r.Key == it.Key) is not { } was) return it.Plugin;
        if (!was.Position.Equals(it.Position) || !was.Rotation.Equals(it.Rotation) || was.Scale != it.Scale || was.Base != it.Base) return it.Plugin;
        if (was.ModelPath != it.ModelPath) return it.BasePlugin ?? it.Plugin;
        // the same placement and model name: its solid faces say whether its shape changed, by the model's file or by a box drawn on the reference itself
        static HashSet<(Vector3, Vector3, Vector3, string)> Faces(AccessNpcGround g, int owner) => [.. g.TrianglesOf(owner).Select(t => (t.A, t.B, t.C, t.Layer))];
        if (Faces(now, o).SetEquals(Faces(then, was.Index))) return null;
        return was.ContentSha256 != it.ContentSha256 ? it.Provider ?? it.Plugin : it.Plugin;
    }

    /// <summary>The places a start stands for in one setup: where an NPC comes in through the door, or where the actor is placed.</summary>
    IReadOnlyList<(string Cell, Vector3 At)> StartsAt(string arm, AccessStart start, string cell, AccessNpcWalker walker)
    {
        if (Arm(arm).View is not { } view || !FormKey.TryFactory(start.Subject, out var key)) return [];
        if (start.Kind == AccessStartKind.DoorArrival) return [.. view.Arrivals(cell).Where(a => a.Door == key).Select(a => (cell, a.Point))];
        return view.CellOf(key) is { } home && Ground(arm, home, walker)?.Scene.Refs.FirstOrDefault(r => r.Key == key) is { } here ? [(home, V(here.Position))] : [];
    }

    // The approach must clear the seat itself. Only the later sweep into the seat leaves it out.
    static int? ApproachException(AccessCandidateUse use, AccessNpcGround g, FormKey to) =>
        use.TargetKind == AccessTargetKind.Furniture && to == FormKey.Factory(use.Use.Target)
            ? null : g.Scene.Refs.FirstOrDefault(r => r.Key == to)?.Index;

    /// <summary>Whether an NPC of one start gets to the use along short ways nothing stands across, room after room; each leg it is credited with that something stands across is added to <paramref name="cut"/>.
    /// The look goes on through every room of the journey, past a leg that something stands across: the rooms are those of the doors the strict walk went through, each looked at once.
    /// Where a leg's short way was not found, it is neither open nor cut, and every leg with a way found is added to <paramref name="walked"/>.</summary>
    bool Open(string arm, AccessCandidateUse c, (string Cell, AccessNpcWalker Walker, int Target) w, NpcStepResult strict, AccessStart start, List<CutLeg> cut, List<WalkedLeg> walked)
    {
        var target = FormKey.Factory(c.Use.Target);
        AccessNpcGround G(string cell) => Ground(arm, cell, w.Walker)!;
        IReadOnlySet<int> Reach(string cell, Vector3 at) => G(cell).Reach(G(cell).StartAt(at, AccessPass.Strict), AccessPass.Strict);
        var through = start.Kind == AccessStartKind.NamedActor && _legs.TryGetValue((arm, c.Use.ToString(), AccessPass.Strict), out var followed) ? followed.Way.Through : [];
        // where the walk through a door, or to the use, ends for a body that is at a place: nothing where the strict body does not get there from it
        List<Vector3> Ends(string cell, Vector3 at, Vector3 place, IReadOnlyList<int> samples)
        {
            var got = Reach(cell, at); var there = samples.Where(got.Contains).ToList();
            return there.Count == 0 ? [] : [G(cell).GroundUnder(place) ? place : there.Select(k => G(cell).Samples[k].P).OrderBy(p => Vector3.DistanceSquared(p, place)).First()];
        }
        List<Vector3> AtUse(string cell, Vector3 at)
        {
            if (cell != w.Cell) return [];
            if (c.TargetKind != AccessTargetKind.Furniture)
                return [.. strict.UsedAt.SelectMany(u => Ends(cell, at, u.At, u.Samples))];
            // The walk ends at the stand. A nearby sample is not that stand, and a
            // sample reached by a different start cannot complete this walk.
            var reached = Reach(cell, at);
            return [.. strict.UsedAt.Where(u => u.From.Contains(start) && u.Samples.Any(reached.Contains) && G(cell).GroundUnder(u.At))
                                   .Select(u => u.At).Distinct()];
        }
        List<Vector3> AtDoor(string cell, Vector3 at, FormKey door, Vector3 here) => Ends(cell, at, here, G(cell).BeforeDoor(door, here, AccessPass.Strict));
        // the doors that lead on to the use, from the last one back
        var on = new HashSet<FormKey>();
        for (bool more = through.Count > 0; more;)
        {
            more = false;
            foreach (var d in through.Where(d => !on.Contains(d.Door)))
                if (AtUse(d.To, d.Landing).Count > 0 || through.Any(n => n.Cell == d.To && on.Contains(n.Door) && AtDoor(d.To, d.Landing, n.Door, n.Here).Count > 0)) { on.Add(d.Door); more = true; }
        }
        // a start off the navmesh: the nearest place the body starts to walk from
        Vector3 Begin(string cell, Vector3 at) => G(cell).GroundUnder(at) ? at : G(cell).StartAt(at, AccessPass.Strict).Select(k => G(cell).Samples[k].P).OrderBy(p => Vector3.DistanceSquared(p, at)).Append(at).First();
        bool Leg((string Cell, Vector3 At) from, (string, FormKey, Vector3)? through_, string cell, Vector3 at, Vector3 end, FormKey to, (string, FormKey, Vector3)? leads = null)
        {
            var g = G(cell);
            int? except = ApproachException(c, g, to);
            // every short way that something stands across is kept: what stands on the first says nothing of what stands on another
            var ways = g.ShortWays(Begin(cell, at), end, except); bool open = ways.Count > 0;
            if (open) walked.Add(new(start, from, through_, cell, to, leads, ways));
            foreach (var way in ways)
                if (g.Across(way, except, plannedHere: true) is { Count: > 0 } by) { cut.Add(new(start, from, through_, cell, g, way, by, to)); open = false; }
            return open;
        }
        // what stands on the ways is looked for in every room of the journey; whether a journey has nothing on it all along is told apart, by the places come to with every leg before them open. Those go
        // first, and a place is looked at once
        var places = new Queue<(string Cell, Vector3 At, (string, Vector3) From, (string, FormKey, Vector3)? By, bool Clear)>(); var later = new Queue<(string Cell, Vector3 At, (string, Vector3) From, (string, FormKey, Vector3)? By, bool Clear)>(); var been = new HashSet<(string, Vector3, (string, FormKey, Vector3)?)>();
        foreach (var s in StartsAt(arm, start, w.Cell, w.Walker)) places.Enqueue((s.Cell, s.At, s, null, true));
        while (places.TryDequeue(out var p) || later.TryDequeue(out p))
        {
            if (!been.Add((p.Cell, p.At, p.By))) continue;
            foreach (var end in AtUse(p.Cell, p.At)) if (Leg(p.From, p.By, p.Cell, p.At, end, target) && p.Clear) return true;
            foreach (var d in through.Where(d => d.Cell == p.Cell && on.Contains(d.Door)))
                foreach (var end in AtDoor(p.Cell, p.At, d.Door, d.Here))
                {
                    (string, FormKey, Vector3) on_ = (d.Cell, d.Door, d.Landing); bool clear = Leg(p.From, p.By, p.Cell, p.At, end, d.Door, on_) && p.Clear;
                    (clear ? places : later).Enqueue((d.To, d.Landing, p.From, on_, clear));
                }
        }
        return false;
    }
}
