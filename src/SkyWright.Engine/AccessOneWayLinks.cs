using System.Numerics;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// NAVMESH LINKS WITH NO WAY BACK. A triangle stores its links to its neighbours one by one, so a link may have no return link.
// What the game does with one on level ground is not measured; this counts them, and how many matter to a use of the room.

/// <summary>One stored link with no return link. <see cref="BetweenNavmeshes"/>: it joins two navmesh records. <see cref="Ledge"/>:
/// it is stored as a drop, which is one way by design. <see cref="OnAWay"/>: the triangles it joins lie on a way from a place NPCs
/// start at to a use, taken forward or backward.</summary>
public sealed record AccessOneWayLink(NavGraph.TriRef From, NavGraph.TriRef To, string Plugin, bool BetweenNavmeshes, bool Ledge, bool OnAWay);

/// <summary>The one-way links of a room, how many links it stores, and the uses that depend on them: reached only along one of
/// them (<see cref="UsesReachedOnlyAlong"/>), and reached only if one is walked backwards (<see cref="UsesReachedOnlyBackwards"/>).</summary>
public sealed record AccessOneWayLinksOfRoom(int LinksStored, IReadOnlyList<AccessOneWayLink> Links, IReadOnlyList<string> UsesReachedOnlyAlong, IReadOnlyList<string> UsesReachedOnlyBackwards);

public static class AccessOneWayLinks
{
    /// <summary>How far above or below a place its walking ground may lie: the same storey, as the NPC check takes a start's.</summary>
    const float Storey = AccessNpcGround.Step * 4;
    /// <summary>How far a use may stand off the walking ground and still be counted at the nearest triangle.</summary>
    const float Beside = 128;

    /// <param name="starts">Where NPCs start in the room: its load doors' arrivals and the actors placed in it.</param>
    /// <param name="uses">The room's uses, by name, with the place of each target.</param>
    public static AccessOneWayLinksOfRoom Of(IReadOnlyList<AccessViewNavmesh> navmeshes, IReadOnlyList<Vector3> starts, IReadOnlyList<(string Use, Vector3 At)> uses)
    {
        var navs = navmeshes.Where(n => !n.Geometry.Deleted).ToDictionary(n => n.Geometry.FormKey, n => n.Geometry);
        var plugin = navmeshes.ToDictionary(n => n.Geometry.FormKey, n => n.Plugin);
        // every stored link of any type, a ledge up included: a drop whose far side stores the climb has a return link
        var nodes = NavGraph.Build(navs, NavGraph.LinkPolicy.AllLinks).Nodes;
        var pairs = nodes.SelectMany(n => n.Value.Links.Select(l => (From: n.Key, l.To))).Where(p => p.From != p.To).ToHashSet();
        var oneWay = pairs.Where(p => !pairs.Contains((p.To, p.From))).ToHashSet();

        var next = pairs.ToLookup(p => p.From, p => p.To); var back = pairs.ToLookup(p => p.To, p => p.From);
        var from = starts.Select(p => Triangle(p, 0)).OfType<NavGraph.TriRef>().ToHashSet();
        var at = uses.Select(u => (u.Use, Tri: Triangle(u.At, Beside))).Where(u => u.Tri is not null).Select(u => (u.Use, Tri: u.Tri!.Value)).ToList();
        HashSet<NavGraph.TriRef> Walk(IEnumerable<NavGraph.TriRef> seeds, Func<NavGraph.TriRef, IEnumerable<NavGraph.TriRef>> step)
        {
            var seen = seeds.ToHashSet(); var q = new Queue<NavGraph.TriRef>(seen);
            while (q.TryDequeue(out var t)) foreach (var n in step(t)) if (seen.Add(n)) q.Enqueue(n);
            return seen;
        }
        IEnumerable<NavGraph.TriRef> Either(NavGraph.TriRef t) => next[t].Concat(back[t]);
        var stored = Walk(from, t => next[t]);
        var both = Walk(from, Either);
        var twoWayOnly = Walk(from, t => next[t].Where(n => !oneWay.Contains((t, n))));
        var toUse = Walk(at.Select(u => u.Tri), Either);
        var links = oneWay.Select(p => new AccessOneWayLink(p.From, p.To, plugin[p.From.Mesh], p.From.Mesh != p.To.Mesh,
                                                            nodes[p.From].LinkTypes.GetValueOrDefault(p.To) is (int)NavGraph.EdgeLinkType.LedgeUp or (int)NavGraph.EdgeLinkType.LedgeDown,
                                                            both.Contains(p.From) && toUse.Contains(p.From)))
                          .OrderBy(l => l.From.Mesh.ToString(), StringComparer.Ordinal).ThenBy(l => l.From.Index).ThenBy(l => l.To.Index).ToList();
        return new(pairs.Count, links, at.Where(u => stored.Contains(u.Tri) && !twoWayOnly.Contains(u.Tri)).Select(u => u.Use).ToList(),
                   at.Where(u => both.Contains(u.Tri) && !stored.Contains(u.Tri)).Select(u => u.Use).ToList());

        // the triangle under a place on its storey; for a use beside the walking ground, the nearest within reach
        NavGraph.TriRef? Triangle(Vector3 p, float beside)
        {
            NavGraph.TriRef? best = null; float least = float.MaxValue;
            foreach (var (t, n) in nodes)
            {
                bool under = AccessNpcGround.InPlan(n.A, n.B, n.C, p.X, p.Y);
                float z = under ? RouteConnectivity.HeightAt(S(n.A), S(n.B), S(n.C), p.X, p.Y) ?? n.Centroid.Z : n.Centroid.Z;
                if (MathF.Abs(z - p.Z) > Storey) continue;
                float d = under ? MathF.Abs(z - p.Z) / Storey : 1 + Vector2.Distance(new(n.Centroid.X, n.Centroid.Y), new(p.X, p.Y));
                if (!under && d - 1 > beside) continue;
                if (d < least) { least = d; best = t; }
            }
            return best;
        }
        static Vec3 S(Vector3 v) => new(v.X, v.Y, v.Z);
    }
}
