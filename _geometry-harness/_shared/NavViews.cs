using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

namespace HarnessShared;

// NAVMESH VIEWS, one owner for the checks that judge an object or a door in its own plugin's view (Gate A review ruling 9,
// 2026-11-27; moved out of strandprobe's StrandScan unchanged): every plugin's navmesh sightings of a cell, kept in load
// order, and the navmesh a set of plugins resolves for that cell (the last sighting among them, a deletion taking the
// navmesh out). The WINNING view includes every plugin; an OWN view includes a plugin and its master closure
// (DetectorModel.MasterClosure). A navmesh is read in the cell it is filed in; one moved to another cell is not followed.

/// <summary>One plugin's navmesh sightings in one cell: its navmeshes with geometry and its records without.</summary>
public sealed record NavSighting(int Plugin, FormKey Cell, IReadOnlyList<NavmeshGeometry> Navs, IReadOnlyList<DeletedNavmesh> Dels);

/// <summary>A cell's navmesh as a set of plugins resolves it: each navmesh's plugin (<paramref name="Map"/>), its geometry,
/// the plugin whose sighting took a navmesh out (<paramref name="RemovedBy"/>), and the triangles.</summary>
public sealed record NavView(Dictionary<string, int> Map, Dictionary<string, NavmeshGeometry> Geo, Dictionary<string, int> RemovedBy, List<NavTriangle> Tris);

public sealed class NavViews
{
    readonly Dictionary<FormKey, List<NavSighting>> _obs = new();

    /// <summary>One cell of one plugin, in load order: kept when it carries a navmesh or a navmesh's deletion.</summary>
    public void Note(int plugin, CellPlacements cp)
    {
        if (cp.Navmeshes.Count == 0 && cp.DeletedNavmeshes is not { Count: > 0 }) return;
        if (!_obs.TryGetValue(cp.Cell, out var list)) _obs[cp.Cell] = list = new();
        list.Add(new NavSighting(plugin, cp.Cell, cp.Navmeshes, cp.DeletedNavmeshes ?? (IReadOnlyList<DeletedNavmesh>)Array.Empty<DeletedNavmesh>()));
    }

    /// <summary>The cells noted in which a plugin files <paramref name="navmesh"/> (or its deletion).</summary>
    public IReadOnlyList<FormKey> CellsHolding(FormKey navmesh) =>
        _obs.Where(c => c.Value.Any(o => o.Navs.Any(n => n.FormKey == navmesh) || o.Dels.Any(d => d.FormKey == navmesh))).Select(c => c.Key).ToList();

    /// <summary>The cell's navmesh as the plugins <paramref name="include"/> admits resolve it, without the versions
    /// <paramref name="without"/> names (a plugin and a navmesh: as if the plugin did not hold it; null: none).</summary>
    public NavView Make(FormKey cell, Func<int, bool> include, Func<int, FormKey, bool>? without = null)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal); var geo = new Dictionary<string, NavmeshGeometry>(StringComparer.Ordinal);
        var removed = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var o in _obs.GetValueOrDefault(cell) ?? new())
        {
            if (!include(o.Plugin)) continue;
            foreach (var n in o.Navs)
            {
                if (without?.Invoke(o.Plugin, n.FormKey) == true) continue;
                string key = n.FormKey.ToString();
                if (n.Deleted) { map.Remove(key); geo.Remove(key); removed[key] = o.Plugin; }
                else { map[key] = o.Plugin; geo[key] = n; removed.Remove(key); }
            }
            foreach (var d in o.Dels) { if (without?.Invoke(o.Plugin, d.FormKey) == true) continue; string key = d.FormKey.ToString(); map.Remove(key); geo.Remove(key); removed[key] = o.Plugin; }
        }
        var tris = new List<NavTriangle>();
        foreach (var nv in geo.Values)
            for (int t = 0; t < nv.Triangles.Count; t++)
            {
                var tr = nv.Triangles[t];
                if (tr.A < 0 || tr.B < 0 || tr.C < 0 || tr.A >= nv.Vertices.Count || tr.B >= nv.Vertices.Count || tr.C >= nv.Vertices.Count) continue;
                Vector3 V3(Vec3 v) => new(v.X, v.Y, v.Z);
                tris.Add(new NavTriangle(V3(nv.Vertices[tr.A]), V3(nv.Vertices[tr.B]), V3(nv.Vertices[tr.C]), (ushort)tr.Flags, nv.FormKey.ToString(), t));
            }
        return new NavView(map, geo, removed, tris);
    }

    /// <summary>The plugins whose sightings make the winning view differ from the own view: the plugin of each winning
    /// navmesh the own view holds from another plugin or not at all, and the plugin that took out a navmesh the own view
    /// still holds. Empty exactly when the two views hold the same records from the same plugins (an own view's plugins are
    /// a subset of the winning view's, so a record only the own view holds was taken out by a plugin named here).</summary>
    public static HashSet<int> Differing(NavView own, NavView winning)
    {
        var differ = new HashSet<int>();
        foreach (var (key, p) in winning.Map) if (!own.Map.TryGetValue(key, out var q) || q != p) differ.Add(p);
        foreach (var key in own.Map.Keys) if (!winning.Map.ContainsKey(key) && winning.RemovedBy.TryGetValue(key, out var rp)) differ.Add(rp);
        return differ;
    }
}
