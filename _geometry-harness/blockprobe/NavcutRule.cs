using System.Numerics;
using HarnessShared;
using SkyWright.Engine;

// THE NAVCUT RULE (item 46, 2026-12-08), the one owner of it. A navcut box is a placed reference whose XTRI collision layer
// is a COLL record flagged NavmeshObstacle (XTRI holds the layer's INDEX into the COLL table, not a form ID) and that
// carries an XPRM box. It is a navmesh edit, not an obstacle: the game takes the walkable ground under it away. So it is
// never judged as a blocker, and the ground it cuts is not walkable when a test path is found for any other object.
static class NavcutRule
{
    /// <summary>What the rows file says of a navcut box (its Judged entry), in plain words.</summary>
    public const string NeverObstacle = "a navcut box: the game takes the walkable ground under it away, so it is never an obstacle";

    /// <summary>The bit a removed triangle carries (NavTri.Flags 0x08, Deleted): every reader of the walkable ground —
    /// RouteConnectivity's raster and NavGraph — already leaves such a triangle out.</summary>
    public const int Removed = 0x08;

    /// <summary>Whether <paramref name="r"/> is a navcut box: its XTRI layer index names a NavmeshObstacle layer in the COLL
    /// table read by index (<paramref name="collByIndex"/>).</summary>
    public static bool IsNavcut(PlacedRef r, IReadOnlyDictionary<uint, (string? Edid, bool NavmeshObstacle)> collByIndex) =>
        NavcutLayers.IsNavcut(r.CollisionLayerIndex, cl => collByIndex.TryGetValue(cl, out var layer) && layer.NavmeshObstacle);

    /// <summary>Whether a placed reference is judged as an obstacle on the route: never a navcut box.</summary>
    public static bool Obstacle(PlacedRef r, Func<PlacedRef, bool> isNavcut) => !isNavcut(r);

    /// <summary>A navcut box's solid in world space: its columns (for the crossing and inside tests) and its world box; null
    /// when it carries no box.</summary>
    public static (MeshColumnIndex Columns, Aabb World)? Box(PlacedRef r)
    {
        if (r.Primitive is not { } prim) return null;
        var model = NavcutGeometry.ModelBox(prim);
        if (model.IsEmpty) return null;
        var soup = NavcutGeometry.Soup(prim);
        var columns = MeshColumnIndex.Build(NavcutGeometry.WorldVertices(soup, r.Position, r.Rotation, r.Scale), soup.Indices, triangleMaterials: soup.TriangleMaterials);
        return (columns, SpatialOverlap.ToWorld(model, r.Position, r.Rotation, r.Scale));
    }

    /// <summary>Whether the box cuts one navmesh triangle: a face of the box enters the column an actor standing on it fills
    /// (<paramref name="clearance"/> to <paramref name="top"/> above it, the triangle inset by <paramref name="inset"/>: the
    /// probe's own crossing test), or the box holds that column (the triangle's centre, at the step and at mid-band, lies
    /// inside the box), which no face crossing can see.</summary>
    public static bool Cuts(MeshColumnIndex box, Vector3 a, Vector3 b, Vector3 c, float clearance, float top, float inset)
    {
        if (box.CountSurfaceCrossings(a, b, c, clearance, top, inset, 1f, 0.5f, stopAfter: 1) > 0) return true;
        var m = (a + b + c) / 3f;
        foreach (var lift in new[] { clearance + 1f, (clearance + top) * 0.5f })
            if (box.Classify(m + new Vector3(0, 0, lift)) == ColumnPosition.Inside) return true;
        return false;
    }

    /// <summary>The navmeshes with every triangle a box cuts marked <see cref="Removed"/>, how many triangles each box cut,
    /// and which navmeshes (by their index in <paramref name="navs"/>) each box cut.</summary>
    public static (IReadOnlyList<NavmeshGeometry> Navs, int[] CutPerBox, HashSet<int>[] NavsPerBox) Cut(
        IReadOnlyList<NavmeshGeometry> navs, IReadOnlyList<(MeshColumnIndex Columns, Aabb World)> boxes, float clearance, float top, float inset)
    {
        var per = new int[boxes.Count];
        var navsPer = boxes.Select(_ => new HashSet<int>()).ToArray();
        if (boxes.Count == 0) return (navs, per, navsPer);
        var outNavs = new List<NavmeshGeometry>(navs.Count);
        for (int n = 0; n < navs.Count; n++)
        {
            var nav = navs[n];
            List<NavTri>? tris = null;
            for (int t = 0; t < nav.Triangles.Count; t++)
            {
                var tri = nav.Triangles[t];
                if ((tri.Flags & Removed) != 0) continue;
                if (tri.A < 0 || tri.A >= nav.Vertices.Count || tri.B < 0 || tri.B >= nav.Vertices.Count || tri.C < 0 || tri.C >= nav.Vertices.Count) continue;
                var pa = nav.Vertices[tri.A]; var pb = nav.Vertices[tri.B]; var pc = nav.Vertices[tri.C];
                var a = new Vector3(pa.X, pa.Y, pa.Z); var b = new Vector3(pb.X, pb.Y, pb.Z); var c = new Vector3(pc.X, pc.Y, pc.Z);
                float x0 = MathF.Min(a.X, MathF.Min(b.X, c.X)), x1 = MathF.Max(a.X, MathF.Max(b.X, c.X));
                float y0 = MathF.Min(a.Y, MathF.Min(b.Y, c.Y)), y1 = MathF.Max(a.Y, MathF.Max(b.Y, c.Y));
                float z0 = MathF.Min(a.Z, MathF.Min(b.Z, c.Z)), z1 = MathF.Max(a.Z, MathF.Max(b.Z, c.Z)) + top;
                for (int k = 0; k < boxes.Count; k++)
                {
                    var w = boxes[k].World;
                    if (x1 < w.Min.X || x0 > w.Max.X || y1 < w.Min.Y || y0 > w.Max.Y || z1 < w.Min.Z || z0 > w.Max.Z) continue;
                    if (!Cuts(boxes[k].Columns, a, b, c, clearance, top, inset)) continue;
                    tris ??= nav.Triangles.ToList();
                    tris[t] = tri with { Flags = tri.Flags | Removed };
                    per[k]++; navsPer[k].Add(n);
                    break;
                }
            }
            outNavs.Add(tris is null ? nav : nav with { Triangles = tris });
        }
        return (outNavs, per, navsPer);
    }
}
