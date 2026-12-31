using System.Numerics;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

/// <summary>Which broken connections of a navmesh an undo gives back to one use. A warning is split by them where one record holds separate edits, and by them another check's row about the same break is known to be the same problem.</summary>
static class NpcRestoredWays
{
    /// <summary>The edges and links of the undone navmeshes that lead from ground still reached now to ground that is reached only with the change undone and from which the object is used.
    /// An edge is numbered as in the undone navmesh; a link between two navmeshes as the finished setup stores it, found again by the edge it leaves over, since a navmesh cut anew numbers its triangles anew.</summary>
    public static IReadOnlyList<AccessConnection> Of(IReadOnlyList<RepairUnit> units, NpcRoomNow undone, NpcRoomNow now, NpcAccessResult works)
    {
        var records = units.Where(u => u.Kind == RepairUnitKind.NavmeshRecord).Select(u => FormKey.Factory(u.FormKey)).ToHashSet();
        if (records.Count == 0 || works.By is not { To: { } to } by || undone.Graph is not { } was || now.Graph is not { } left) return [];
        if (was.Nearest(by.Start.Point, 160, 128) is not { } start || was.Nearest(to, 1, 8) is not { } end) return [];
        var ways = was.From(start); var still = left.Nearest(by.Start.Point, 160, 128) is { } s ? left.From(s) : null;
        // a triangle is the same ground where it lies in the same place, whatever its number is now
        bool Reached(int t) => still is not null && left.Nearest(was.Middle(t), 1, 8) is { } p && still.Reaches(p.Tri);
        var lost = Enumerable.Range(0, was.Count).Where(t => ways.Reaches(t) && !Reached(t)).ToHashSet();
        if (!lost.Contains(end.Tri)) return [];

        // back from the object over the lost ground, to every edge the ground still reached leads in by
        var into = Enumerable.Range(0, was.Count).Where(ways.Reaches).SelectMany(t => Enumerable.Range(0, 3).Select(e => (From: t, Edge: e, was.LinkOf(t, e).To))).Where(x => x.To >= 0 && lost.Contains(x.To)).ToLookup(x => x.To);
        var res = new SortedDictionary<string, AccessConnection>(StringComparer.Ordinal); var seen = new HashSet<int> { end.Tri }; var todo = new Stack<int>([end.Tri]);
        while (todo.TryPop(out int t))
            foreach (var (from, edge, _) in into[t])
            {
                if (lost.Contains(from)) { if (seen.Add(from)) todo.Push(from); continue; }
                var (a, b) = (was.Of(from), was.Of(t)); Vector3 p = was.Corner(from, edge), q = was.Corner(from, (edge + 1) % 3);
                if (a.Mesh == b.Mesh) { if (records.Contains(a.Mesh) && a.Index != b.Index) Add(AccessConnections.NavmeshEdge(a.Mesh.ToString(), a.Index, b.Index, p, q)); }
                else if (records.Contains(a.Mesh) || records.Contains(b.Mesh))
                    foreach (var l in Stored(now.Scene!, a.Mesh, b.Mesh, p, q).Concat(Stored(now.Scene!, b.Mesh, a.Mesh, p, q))) Add(l);
            }
        return [.. res.Values];
        void Add(AccessConnection c) => res.TryAdd(c.Key, c);
    }

    /// <summary>The links one navmesh stores to another over an edge.</summary>
    static IEnumerable<AccessConnection> Stored(AccessScene scene, FormKey from, FormKey to, Vector3 p, Vector3 q)
    {
        if (scene.Navmeshes.FirstOrDefault(n => n.Geometry.FormKey == from)?.Geometry is not { EdgeLinks: { } table } m) yield break;
        Vector3 V(int k) => new(m.Vertices[k].X, m.Vertices[k].Y, m.Vertices[k].Z);
        static bool Near(Vector3 x, Vector3 y) => Vector3.DistanceSquared(x, y) < 0.01f;
        for (int i = 0; i < m.Triangles.Count; i++)
        {
            var t = m.Triangles[i]; if (new[] { t.A, t.B, t.C }.Any(v => v < 0 || v >= m.Vertices.Count)) continue;
            foreach (var (link, bit, a, b) in new[] { (t.EdgeLink01, 1, V(t.A), V(t.B)), (t.EdgeLink12, 2, V(t.B), V(t.C)), (t.EdgeLink20, 4, V(t.C), V(t.A)) })
                if ((t.Flags & bit) != 0 && link >= 0 && link < table.Count && table[link].Mesh == to && (Near(a, p) && Near(b, q) || Near(a, q) && Near(b, p)))
                    yield return AccessConnections.NavmeshLink(from.ToString(), to.ToString(), table[link].TriangleIndex, i);
        }
    }
}
