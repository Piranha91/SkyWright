using System.Numerics;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// NAVMESH LINKS WITH NO WAY BACK. A triangle stores its links to its neighbours one by one, so a link may have no return link.
// What the game does with one on level ground is not measured; this counts them, which uses of the room need one from which start,
// and how many uses could need one at most, with every place that found no walking ground listed with its reason.

/// <summary>One stored link with no return link. <see cref="BetweenNavmeshes"/>: it joins two navmesh records. <see cref="Ledge"/>:
/// it is stored as a drop, which is one way by design. <see cref="OnAWay"/>: a walk from a place NPCs start at to a use, passing no
/// triangle twice, can cross it, taken forward or backward; a link on a spur off every such walk is not on a way.</summary>
public sealed record AccessOneWayLink(NavGraph.TriRef From, NavGraph.TriRef To, string Plugin, bool BetweenNavmeshes, bool Ledge, bool OnAWay);

/// <summary>Why a place has no walking ground to count it at.</summary>
public enum AccessNoGround
{
    /// <summary>The object is not in the room in this setup, so it has no place.</summary>
    NotPlaced,
    /// <summary>The room has no navmesh.</summary>
    NoNavmesh,
    /// <summary>There is navmesh near enough in plan, but none within the height range.</summary>
    AnotherHeight,
    /// <summary>The nearest navmesh in the height range is farther than the reach.</summary>
    TooFar,
}

/// <summary>A start or one place of a use (its own place, or one entry of a seat), with the triangle it is counted at, or why none.
/// <see cref="Distance"/>: the plan distance to the nearest edge of navmesh in the height range (0: over it; null: none).</summary>
public sealed record AccessWayPlace(string Name, Vector3 At, NavGraph.TriRef? Triangle, float? Distance, AccessNoGround? Why);

/// <summary>A use that needs a link with no return from one start. <see cref="Backwards"/>: it is reached only if such a link is walked
/// against its stored direction, else only along one. <see cref="Everywhere"/>: no walking ground within reach of the use is reached
/// otherwise; else only some of its places need the link.</summary>
public sealed record AccessOneWayNeed(string Start, string Use, bool Backwards, bool Everywhere);

/// <summary>The one-way links of a room and what depends on them.</summary>
public sealed record AccessOneWayLinksOfRoom(int LinksStored, IReadOnlyList<AccessOneWayLink> Links, IReadOnlyList<AccessWayPlace> Starts, IReadOnlyList<AccessWayPlace> Places,
                                             IReadOnlyList<AccessOneWayNeed> Needs)
{
    /// <summary>Whether a one-way link is all that joins two parts of the room's walking ground. Where it is not, no use can need one
    /// from any start, listed or not.</summary>
    public bool Divides { get; init; }
    /// <summary>The uses that could need a one-way link from the starts listed: those that do, those with a place that found no walking
    /// ground, and, where a start found none, those in a part of the room such a link divides.</summary>
    public IReadOnlyList<string> UsesAtMost { get; init; } = [];
    /// <summary>The same from any start whatever, one not listed included (an NPC that walks from one use to another).</summary>
    public IReadOnlyList<string> UsesAtMostFromAnywhere { get; init; } = [];
    /// <summary>Pairs of a start and a use not asked because one of them found no walking ground, and how many of them could need a
    /// one-way link (none where <see cref="Divides"/> is false).</summary>
    public int PairsNotAsked { get; init; }
    public int PairsNotAskedThatCouldNeedOne { get; init; }
}

public static class AccessOneWayLinks
{
    /// <summary>How far above or below a place its walking ground may lie: the same storey, as the NPC check takes a start's.</summary>
    public const float Storey = AccessNpcGround.Step * 4;
    /// <summary>How far a use may stand off the edge of the walking ground and still be counted at it.</summary>
    public const float Beside = 128;
    /// <summary>The same for a start: one raster square, as the NPC check's generous pass takes it.</summary>
    public const float BesideStart = AccessNpcGround.Step;

    /// <param name="starts">Where NPCs start in the room: its load doors' arrivals and the actors placed in it.</param>
    /// <param name="uses">The room's uses, by name, with every place each may be used from (its own, and each entry of a seat); no
    /// place: the object is not in the room.</param>
    public static AccessOneWayLinksOfRoom Of(IReadOnlyList<AccessViewNavmesh> navmeshes, IReadOnlyList<(string Start, Vector3 At)> starts, IReadOnlyList<(string Use, IReadOnlyList<Vector3> Places)> uses)
    {
        var navs = navmeshes.Where(n => !n.Geometry.Deleted).ToDictionary(n => n.Geometry.FormKey, n => n.Geometry);
        var plugin = navmeshes.ToDictionary(n => n.Geometry.FormKey, n => n.Plugin);
        // every stored link of any type, a ledge up included: a drop whose far side stores the climb has a return link
        var nodes = NavGraph.Build(navs, NavGraph.LinkPolicy.AllLinks).Nodes;
        var pairs = nodes.SelectMany(n => n.Value.Links.Select(l => (From: n.Key, l.To))).Where(p => p.From != p.To && nodes.ContainsKey(p.To)).ToHashSet();
        var oneWay = pairs.Where(p => !pairs.Contains((p.To, p.From))).ToHashSet();
        var next = pairs.ToLookup(p => p.From, p => p.To); var back = pairs.ToLookup(p => p.To, p => p.From);
        IEnumerable<NavGraph.TriRef> Either(NavGraph.TriRef t) => next[t].Concat(back[t]);
        IEnumerable<NavGraph.TriRef> TwoWay(NavGraph.TriRef t) => next[t].Where(n => !oneWay.Contains((t, n)));

        // the parts of the walking ground joined by links stored both ways, and by any link: where they differ a one-way link divides
        var part = Parts(nodes.Keys, TwoWay); var joined = Parts(nodes.Keys, Either);
        var divided = nodes.Keys.GroupBy(t => joined[t]).Where(g => g.Select(t => part[t]).Distinct().Count() > 1).Select(g => g.Key).ToHashSet();

        var from = starts.Select(s => Place(s.Start, s.At, BesideStart).Place).ToList();
        var places = new List<AccessWayPlace>(); var at = new Dictionary<string, (HashSet<NavGraph.TriRef> Near, HashSet<NavGraph.TriRef> Reach, bool Lost)>(StringComparer.Ordinal);
        foreach (var (use, list) in uses)
        {
            var found = list.Select(p => Place(use, p, Beside)).ToList();
            places.AddRange(found.Count == 0 ? [new(use, default, null, null, AccessNoGround.NotPlaced)] : found.Select(f => f.Place));
            at[use] = (found.Select(f => f.Place.Triangle).OfType<NavGraph.TriRef>().ToHashSet(), found.SelectMany(f => f.Reach).ToHashSet(), found.Count == 0 || found.Any(f => f.Place.Triangle is null));
        }

        var needs = new List<AccessOneWayNeed>();
        foreach (var s in from.Where(s => s.Triangle is { } t && divided.Contains(joined[t])))
        {
            var stored = Walk(s.Triangle!.Value, t => next[t]); int own = part[s.Triangle.Value], whole = joined[s.Triangle.Value];
            foreach (var (use, u) in at)
            {
                var near = u.Near.Where(t => joined[t] == whole && part[t] != own).ToList();
                bool every = u.Reach.All(t => part[t] != own);
                var reach = every ? u.Reach.Where(t => joined[t] == whole).ToList() : near;
                if (reach.Count > 0) needs.Add(new(s.Name, use, !reach.Any(stored.Contains), every));
            }
        }

        bool lostStart = from.Any(s => s.Triangle is null);
        bool Could(string use) => at[use].Lost || at[use].Reach.Any(t => divided.Contains(joined[t]));
        var most = divided.Count == 0 ? [] : at.Keys.Where(u => at[u].Lost || needs.Any(n => n.Use == u) || lostStart && Could(u)).ToList();
        int unasked = from.Sum(s => at.Values.Count(u => s.Triangle is null || u.Near.Count == 0));

        var ends = at.Values.SelectMany(u => u.Near).ToHashSet(); var begins = from.Select(s => s.Triangle).OfType<NavGraph.TriRef>().ToHashSet();
        var crossed = new Crossing(nodes.Keys, Either, begins, ends);
        var links = oneWay.Select(p => new AccessOneWayLink(p.From, p.To, plugin[p.From.Mesh], p.From.Mesh != p.To.Mesh,
                                                            nodes[p.From].LinkTypes.GetValueOrDefault(p.To) is (int)NavGraph.EdgeLinkType.LedgeUp or (int)NavGraph.EdgeLinkType.LedgeDown,
                                                            crossed.Crosses(p.From, p.To)))
                          .OrderBy(l => l.From.Mesh.ToString(), StringComparer.Ordinal).ThenBy(l => l.From.Index).ThenBy(l => l.To.Index).ToList();
        return new(pairs.Count, links, from, places, needs)
        {
            Divides = divided.Count > 0, UsesAtMost = most, UsesAtMostFromAnywhere = divided.Count == 0 ? [] : at.Keys.Where(Could).ToList(),
            PairsNotAsked = unasked, PairsNotAskedThatCouldNeedOne = divided.Count == 0 ? 0 : unasked,
        };

        static HashSet<NavGraph.TriRef> Walk(NavGraph.TriRef seed, Func<NavGraph.TriRef, IEnumerable<NavGraph.TriRef>> step)
        {
            var seen = new HashSet<NavGraph.TriRef> { seed }; var q = new Queue<NavGraph.TriRef>(seen);
            while (q.TryDequeue(out var t)) foreach (var n in step(t)) if (seen.Add(n)) q.Enqueue(n);
            return seen;
        }

        static Dictionary<NavGraph.TriRef, int> Parts(IEnumerable<NavGraph.TriRef> all, Func<NavGraph.TriRef, IEnumerable<NavGraph.TriRef>> step)
        {
            var of = new Dictionary<NavGraph.TriRef, int>(); int next = 0;
            foreach (var t in all) if (!of.ContainsKey(t)) { foreach (var x in Walk(t, step)) of[x] = next; next++; }
            return of;
        }

        // the triangle a place is counted at, and all within its reach on its storey; or why there is none
        (AccessWayPlace Place, List<NavGraph.TriRef> Reach) Place(string name, Vector3 p, float beside)
        {
            NavGraph.TriRef? best = null; float least = float.MaxValue, off = float.MaxValue; bool near = false; var reach = new List<NavGraph.TriRef>();
            foreach (var (t, n) in nodes)
            {
                var (plan, height) = NearestOf(n.A, n.B, n.C, p); float dz = MathF.Abs(height - p.Z);
                if (dz > Storey) { near |= plan <= beside; continue; }
                if (plan <= beside) reach.Add(t);
                if (plan < least || plan == least && dz < off) { least = plan; off = dz; best = t; }
            }
            float? distance = best is null ? null : least;
            return best is not null && least <= beside ? (new(name, p, best, distance, null), reach)
                : (new(name, p, null, distance, nodes.Count == 0 ? AccessNoGround.NoNavmesh : near ? AccessNoGround.AnotherHeight : AccessNoGround.TooFar), reach);
        }
    }

    /// <summary>Whether a walk from a start to a use that passes no triangle twice can cross a link. It can when two ways with no
    /// triangle in common lead to the link's two ends, one from a start and one from a use: a flow of two through triangles that each
    /// carry one.</summary>
    sealed class Crossing
    {
        readonly Dictionary<NavGraph.TriRef, int> _index;
        readonly List<int> _to = new(); readonly List<int> _room = new(); readonly List<int>[] _out;
        readonly int _source;

        public Crossing(IEnumerable<NavGraph.TriRef> all, Func<NavGraph.TriRef, IEnumerable<NavGraph.TriRef>> beside, IEnumerable<NavGraph.TriRef> begins, IEnumerable<NavGraph.TriRef> ends)
        {
            _index = all.Select((t, i) => (t, i)).ToDictionary(x => x.t, x => x.i);
            int n = _index.Count, start = 2 * n, use = 2 * n + 1; _source = 2 * n + 2;
            _out = Enumerable.Range(0, 2 * n + 3).Select(_ => new List<int>()).ToArray();
            // a triangle is entered at 2 i and left at 2 i + 1
            foreach (var (t, i) in _index) { Edge(2 * i, 2 * i + 1); foreach (var o in beside(t).Distinct()) Edge(2 * i + 1, 2 * _index[o]); }
            Edge(_source, start); Edge(_source, use);
            foreach (var t in begins) Edge(start, 2 * _index[t]);
            foreach (var t in ends) Edge(use, 2 * _index[t]);
        }

        void Edge(int from, int to) { _out[from].Add(_to.Count); _to.Add(to); _room.Add(1); _out[to].Add(_to.Count); _to.Add(from); _room.Add(0); }

        public bool Crosses(NavGraph.TriRef a, NavGraph.TriRef b)
        {
            var room = _room.ToArray(); int ea = 2 * _index[a] + 1, eb = 2 * _index[b] + 1; bool usedA = false, usedB = false;
            for (int flow = 0; flow < 2; flow++)
            {
                var by = new int[_out.Length]; Array.Fill(by, -1); var q = new Queue<int>(); q.Enqueue(_source); int end = -1;
                while (end < 0 && q.TryDequeue(out int x))
                {
                    if (x == ea && !usedA || x == eb && !usedB) { end = x; break; }
                    foreach (int e in _out[x]) if (room[e] > 0 && by[_to[e]] < 0 && _to[e] != _source) { by[_to[e]] = e; q.Enqueue(_to[e]); }
                }
                if (end < 0) return false;
                if (end == ea) usedA = true; else usedB = true;
                for (int x = end; x != _source; x = _to[by[x] ^ 1]) { room[by[x]]--; room[by[x] ^ 1]++; }
            }
            return true;
        }
    }

    /// <summary>The point of a triangle nearest to <paramref name="p"/> in plan: how far it is (0 when the triangle lies under or over
    /// the point) and its height.</summary>
    static (float Plan, float Height) NearestOf(Vector3 a, Vector3 b, Vector3 c, Vector3 p)
    {
        if (AccessNpcGround.InPlan(a, b, c, p.X, p.Y)) return (0, RouteConnectivity.HeightAt(S(a), S(b), S(c), p.X, p.Y) ?? (a.Z + b.Z + c.Z) / 3);
        (float Plan, float Height) best = (float.MaxValue, 0);
        foreach (var (u, v) in new[] { (a, b), (b, c), (c, a) })
        {
            var d = new Vector2(v.X - u.X, v.Y - u.Y); var to = new Vector2(p.X - u.X, p.Y - u.Y);
            float t = d.LengthSquared() > 0 ? Math.Clamp(Vector2.Dot(to, d) / d.LengthSquared(), 0, 1) : 0, plan = Vector2.Distance(to, d * t);
            if (plan < best.Plan) best = (plan, u.Z + (v.Z - u.Z) * t);
        }
        return best;
        static Vec3 S(Vector3 v) => new(v.X, v.Y, v.Z);
    }
}
