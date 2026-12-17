using System.Numerics;
using HarnessShared;
using SkyWright.Engine;

// THE NAVCUT RULE (item 46, 2026-12-08), the one owner of it. A navcut box is a placed reference whose XTRI collision layer
// is a COLL record flagged NavmeshObstacle (XTRI holds the layer's INDEX into the COLL table, not a form ID) and that
// carries an XPRM box. SkyWright treats it as a navmesh edit. The mill walks show a route change with the boxes on,
// but do not distinguish planning from physical obstruction or measure the exact cut. The box is
// never judged as a blocker, and the ground it cuts is not walkable when a test path is found for any other object.
// Shared (B11, B12): blockprobe's route test and stateprobe's (the switch check's) both call it; proofprobe links it with
// the state classifier. Which references are navcut boxes is SkyWright.Engine.NavcutLayers'.
static class NavcutRule
{
    /// <summary>The actor column a box must reach into to cut a triangle: from one step above the triangle (lower is
    /// stepped over), the triangle inset by the probes' edge-graze forgiveness.</summary>
    public const float CutClearance = ActorBand.StepHeight;
    public const float CutInset = 12f;

    /// <summary>What the rows file says of a navcut box (its Judged entry), in plain words.</summary>
    public const string NeverObstacle = "SkyWright uses this navcut box to adjust the walking area and excludes it from the list of obstacles";

    /// <summary>The bit a removed triangle carries (NavTri.Flags 0x08, Deleted): every reader of the walkable ground —
    /// RouteConnectivity's raster and NavGraph — already leaves such a triangle out.</summary>
    public const int Removed = 0x08;

    /// <summary>Whether <paramref name="r"/> is a navcut box: its XTRI layer index names a NavmeshObstacle layer in the COLL
    /// table read by index (<paramref name="collByIndex"/>).</summary>
    public static bool IsNavcut(PlacedRef r, CollisionLayerTable layers) => layers.IsNavcut(r.CollisionLayerIndex);

    /// <summary>Whether a placed reference is judged as an obstacle on the route: never a navcut box.</summary>
    public static bool Obstacle(PlacedRef r, Func<PlacedRef, bool> isNavcut) => Obstacle(isNavcut(r));

    /// <summary>The same, for a reference already known to be a navcut box or not.</summary>
    public static bool Obstacle(bool isNavcut) => !isNavcut;

    /// <summary>Whether a navcut primitive placed anywhere in a cell's 3x3 reaches into the cell's square (<paramref name="grid"/>,
    /// an exterior's grid; an interior's own primitives always do): a box by its placed box, any other kind (a sphere, which
    /// the cut leaves out, R43, R74) by its <see cref="Reach"/>, overlapping the square in plan.</summary>
    public static bool ReachesCell(PlacedRef r, (int X, int Y)? grid)
    {
        if (grid is not { } g) return true;
        if (r.Primitive is not { } prim) return false;
        var box = NavcutGeometry.Modelled(prim) ? SpatialOverlap.ToWorld(NavcutGeometry.ModelBox(prim), r.Position, r.Rotation, r.Scale) : Reach(r);
        float x0 = g.X * 4096f, y0 = g.Y * 4096f, x1 = x0 + 4096f, y1 = y0 + 4096f;
        return !box.IsEmpty && box.Max.X >= x0 && box.Min.X <= x1 && box.Max.Y >= y0 && box.Min.Y <= y1;
    }

    /// <summary>The navcut boxes that cut a cell's navmesh in one state (B11): among <paramref name="around"/> (the cell's
    /// references, or an exterior's 3x3), every undeleted navcut box carrying a box that is present in that state and
    /// reaches into the cell's square (<paramref name="grid"/>, null for an interior); each once, in FormKey order.</summary>
    public static List<PlacedRef> Present(IEnumerable<PlacedRef> around, Func<PlacedRef, bool> isNavcut, Func<PlacedRef, bool> present, (int X, int Y)? grid) =>
        around.Where(r => !r.Deleted && r.Primitive is not null && isNavcut(r) && present(r) && ReachesCell(r, grid))
              .GroupBy(r => r.FormKey).Select(g => g.First()).OrderBy(r => r.FormKey.ToString(), StringComparer.Ordinal).ToList();

    /// <summary>Whether a navcut box is there when the cell loads (B17): by the run's population (<paramref name="enabledOf"/>,
    /// the enable chain: a box whose enable parent starts off is not there), or, in flags mode (null), by its own flag.</summary>
    public static bool PresentAtLoad(PlacedRef r, Func<Mutagen.Bethesda.Plugins.FormKey, bool>? enabledOf) =>
        enabledOf is null ? !r.InitiallyDisabled : enabledOf(r.FormKey);

    /// <summary>The boxes that cut a cell's navmesh, as blockprobe's route test takes them (B17): each of the cell's navcut
    /// boxes that is there when the cell loads (<see cref="PresentAtLoad"/>) and carries a box it models (<see cref="Box"/>),
    /// in the order given.</summary>
    public static List<(Mutagen.Bethesda.Plugins.FormKey Key, (MeshColumnIndex Columns, Aabb World) Box)> CuttingBoxes(
        IEnumerable<PlacedRef> navcuts, Func<Mutagen.Bethesda.Plugins.FormKey, bool>? enabledOf)
    {
        var res = new List<(Mutagen.Bethesda.Plugins.FormKey, (MeshColumnIndex, Aabb))>();
        foreach (var r in navcuts)
            if (PresentAtLoad(r, enabledOf) && Box(r) is { } b) res.Add((r.FormKey, b));
        return res;
    }

    /// <summary>R43: the navcut primitives among <paramref name="navcuts"/> that are not boxes (B14), so the cut leaves them out:
    /// each with how far it may reach (<see cref="Reach"/>), in the order given.</summary>
    public static List<(PlacedRef Ref, Aabb Reach)> NotModelled(IEnumerable<PlacedRef> navcuts) =>
        navcuts.Where(r => r.Primitive is { } p && !NavcutGeometry.Modelled(p)).Select(r => (r, Reach(r))).ToList();

    /// <summary>How far a navcut primitive that is not modelled may reach. Nothing in the corpus settles how the game shapes a
    /// sphere's or another kind's extents, so the bound is the length of its full extents, scaled, in every direction about
    /// its position: never smaller than the shape under any reading of them.</summary>
    public static Aabb Reach(PlacedRef r)
    {
        var b = r.Primitive?.Bounds ?? new Vec3(0, 0, 0);
        float rad = MathF.Sqrt(b.X * b.X + b.Y * b.Y + b.Z * b.Z) * MathF.Max(r.Scale, 0f);
        return new Aabb(new Vec3(r.Position.X - rad, r.Position.Y - rad, r.Position.Z - rad), new Vec3(r.Position.X + rad, r.Position.Y + rad, r.Position.Z + rad), false);
    }

    /// <summary>R43: why an object is not tested when the window its route is measured in (its world box grown by
    /// <paramref name="margin"/> in plan and down by <paramref name="top"/> to the ground under it) meets the reach of a
    /// navcut primitive the cut leaves out (<see cref="NotModelled"/>): the ground the route would be found on may not be
    /// the game's. Null when none does.</summary>
    public static string? NearNotModelled(Aabb world, float margin, float top, IReadOnlyList<(PlacedRef Ref, Aabb Reach)> notModelled)
    {
        if (world.IsEmpty || notModelled.Count == 0) return null;
        var q = SpatialOverlap.GrowDown(world, top);
        foreach (var (r, reach) in notModelled)
            if (q.Min.X - margin <= reach.Max.X && q.Max.X + margin >= reach.Min.X && q.Min.Y - margin <= reach.Max.Y && q.Max.Y + margin >= reach.Min.Y
                && q.Min.Z <= reach.Max.Z && q.Max.Z >= reach.Min.Z)
                return NavcutGeometry.NotModelledNearWhy(r.Primitive!.Value);
        return null;
    }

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

    /// <summary>What the rows say of an object under a navcut box: SkyWright excludes the ground under it (B13).</summary>
    public const string UnderWhy = "it stands on ground SkyWright excludes under a navcut box";

    /// <summary>Why an object beside a navcut box, on a triangle the box cuts only part of, was not tested (B13), in a
    /// modder's words: the cut is taken a whole triangle at a time, so the ground it stands on was taken out with it.</summary>
    public const string BesideWhy = "a navcut box cuts part of the navmesh triangle it stands on, and SkyWright takes that whole triangle out, so it was not tested";

    /// <summary>Why an object standing partly inside a navcut box and partly beside it was not tested (B25, B26), in a modder's
    /// words: the part beside the box may stand on ground the cut took out with a whole triangle, so the path left beside it
    /// may differ from the path in game.</summary>
    public const string StraddlesWhy = "it stands partly under a navcut box and partly beside it on a triangle SkyWright removes, so it was not tested";

    /// <summary>Why an object over ground SkyWright excludes was not tested when its shape could not be read (R40).</summary>
    public const string UnreadableWhy = "SkyWright could not read the object's shape to tell whether it stands under the navcut box, so it was not tested";

    /// <summary>R76: an object whose shape could not be read (no triangles to build its columns from), wherever it stands. Kept
    /// here beside the other Not tested reasons, so their coverage keys have one owner (R115); the route gate says it as
    /// RouteGate.ShapeUnreadWhy.</summary>
    public const string ShapeUnreadWhy = "SkyWright could not read its shape, so it was not tested";

    /// <summary>R114: an object whose collision could not be read whole and whose model, read in its place, is larger than a
    /// probe reads (over 200,000 triangles): its shape is unknown, like an unread one, but for its size. A key of its own.</summary>
    public const string ShapeTooLargeWhy = "its model has too many triangles for SkyWright to read, so it was not tested";

    /// <summary>A-8: an object whose model file was not found (neither loose nor in an archive the load order holds): its
    /// shape is unknown, not absent, so it is not tested, with a key of its own.</summary>
    public const string ModelNotFoundWhy = "its model file was not found, so it was not tested";

    /// <summary>R41's fallback: why an object was not tested when a triangle the cut removed within its route window is
    /// over-cut (<see cref="OverCut"/>). The exact area removed in the game is unknown. Use this reason
    /// only when the route measured with the over-cut ground taken away and with it kept whole
    /// gives two answers (RouteGate.Agree).</summary>
    public const string OverCutWhy = "SkyWright couldn't test this object reliably because the two navcut checks disagree, so check the path beside the box in game.";

    /// <summary>Whether a triangle the cut removed is over-cut (R41): the game may keep some of it. A-3: it is not over-cut
    /// only when one present box holds the whole triangle, its three true corners inside that box (<see cref="Stand"/>'s own
    /// inside test) at one of the cut's two lifts, just above the step or at mid-band; a box is convex, so it then holds
    /// the whole lifted triangle. This is the upper bound's rule too (<see cref="RouteGate.CellCut.Kept"/> restores every
    /// triangle called over-cut), so its limits all err toward keeping ground: the union of two boxes is not modelled (a
    /// triangle they hold between them is over-cut and kept whole), a corner exactly on a face reads as outside, and only
    /// the boxes the cut models count (a sphere or an unread shape is <see cref="NearNotModelled"/>'s).</summary>
    public static bool OverCut(NavmeshIndex cut, int navIndex, int triIndex, IReadOnlyList<(MeshColumnIndex Columns, Aabb World)> boxes, float top)
    {
        var nav = cut.NavAt(navIndex); var tri = nav.Triangles[triIndex];
        var pa = nav.Vertices[tri.A]; var pb = nav.Vertices[tri.B]; var pc = nav.Vertices[tri.C];
        Vector3 a = new(pa.X, pa.Y, pa.Z), b = new(pb.X, pb.Y, pb.Z), c = new(pc.X, pc.Y, pc.Z);
        foreach (var lift in new[] { CutClearance + 1f, (CutClearance + top) * 0.5f })
        {
            var up = new Vector3(0, 0, lift);
            if (boxes.Any(x => x.Columns.Classify(a + up) == ColumnPosition.Inside && x.Columns.Classify(b + up) == ColumnPosition.Inside
                               && x.Columns.Classify(c + up) == ColumnPosition.Inside)) return false;
        }
        return true;
    }

    /// <summary>The coverage key a check counts one of the route gate's Not tested reasons under (under, beside, partly in and
    /// partly beside a box, over-cut ground or a navcut sphere near it, its shape unread); null for any other reason.</summary>
    public static string? CoverageKey(string? why) => why switch
    {
        UnderWhy => "NavcutUnder",
        BesideWhy => "NavcutBeside",
        StraddlesWhy => "NavcutStraddles",
        UnreadableWhy => "NavcutUnreadable",
        OverCutWhy => "NavcutOverCutNear",
        ShapeUnreadWhy => "ShapeUnread",   // R115: the gate's unread-shape reason has a key of its own, not "Unjudged"
        ShapeTooLargeWhy => "ShapeTooLarge",   // R114: a model too large to read, likewise
        ModelNotFoundWhy => "ModelNotFound",   // A-8: a model file not found, likewise
        string w when w.EndsWith(NavcutGeometry.NotModelledNearTail, StringComparison.Ordinal) => "NavcutNotModelled",
        _ => null,
    };

    /// <summary>The Not tested reason for where an object stands (blockprobe and stateprobe both ask here); null for
    /// <see cref="CutStand.None"/>: the object is judged on the ground the cut left.</summary>
    public static string? NotTested(CutStand stand) => stand switch
    {
        CutStand.Under => UnderWhy,
        CutStand.Beside => BesideWhy,
        CutStand.Straddles => StraddlesWhy,
        CutStand.Unreadable => UnreadableWhy,
        _ => null,
    };

    /// <summary>Where an object stands against the cut (B13, B25, B26), decided by its own columns.</summary>
    public enum CutStand
    {
        /// <summary>No column of it stands inside a box or on ground the cut took away: the cut changes nothing for it.</summary>
        None,
        /// <summary>Every column of it stands inside a navcut box: SkyWright excludes the ground under it.</summary>
        Under,
        /// <summary>No column of it stands inside a box, but one stands on a triangle the cut took out whole.</summary>
        Beside,
        /// <summary>Some of its columns stand inside a box and some outside every box.</summary>
        Straddles,
        /// <summary>Ground the cut removed lies under it, but its shape could not be read, so where it stands is not known (R40).</summary>
        Unreadable,
    }

    /// <summary>Where an object stands against the cut, by its own columns (B26: never by the centre of its world box). Its
    /// plan footprint (<paramref name="world"/>) is sampled on a grid (16 u, coarser on a large object so a side has at most
    /// 64 samples); a sample is one of its columns over a navmesh triangle of <paramref name="cut"/> under it (one the record
    /// deletes is no ground) when its solid (<paramref name="columns"/>) reaches into the actor band above that triangle, at
    /// the gate's own settings: its surfaces span the band there, or one of its faces lies in the band within the sample's
    /// half diagonal (R40: a fence or invisible wall of vertical faces only has no span). Every ground under a column is
    /// asked (R40: never only the first in query order, so a column over two storeys counts on each it reaches into). Each
    /// column is inside a box when one of the cell's present navcut boxes holds the point just above the step or at
    /// mid-band over that ground. All columns inside: <see cref="CutStand.Under"/>; some: <see cref="CutStand.Straddles"/>;
    /// none, with one on a triangle the cut removed (<paramref name="removedByCut"/>): <see cref="CutStand.Beside"/>. The
    /// face test is the route rule's own capsule test (IntersectsDiscInSlab), so a wall is placed by the boxes as any solid
    /// is. No columns to read (<paramref name="columns"/> null) with ground the cut removed under its footprint:
    /// <see cref="CutStand.Unreadable"/>. Whole-triangle removal has no game source, so the caller lists every case but None
    /// as not tested, never leaving one out silently. <paramref name="inset"/> is kept for the callers' settings.</summary>
    public static CutStand Stand(NavmeshIndex cut, Func<int, int, bool> removedByCut, MeshColumnIndex? columns, Aabb world,
                                 IReadOnlyList<(MeshColumnIndex Columns, Aabb World)> boxes, float clearance, float top, float inset)
    {
        if (world.IsEmpty) return CutStand.None;
        var tris = cut.Query(SpatialOverlap.GrowDown(world, top)).ToList();
        if (tris.Count == 0) return CutStand.None;
        if (columns is null) return tris.Any(t => removedByCut(t.NavIndex, t.TriangleIndex)) ? CutStand.Unreadable : CutStand.None;
        float sx = world.Max.X - world.Min.X, sy = world.Max.Y - world.Min.Y;
        float step = MathF.Max(16f, MathF.Max(sx, sy) / 64f);
        int nx = Math.Max(1, (int)MathF.Ceiling(sx / step)), ny = Math.Max(1, (int)MathF.Ceiling(sy / step));
        float reach = 0.5f * MathF.Sqrt((sx / nx) * (sx / nx) + (sy / ny) * (sy / ny));   // a sample's half diagonal
        int inBox = 0, outBox = 0, overCut = 0;
        for (int i = 0; i < nx; i++)
            for (int j = 0; j < ny; j++)
            {
                float x = world.Min.X + (i + 0.5f) * sx / nx, y = world.Min.Y + (j + 0.5f) * sy / ny;
                var span = columns.SurfaceSpan(x, y);
                foreach (var t in tris)
                {
                    bool removed = removedByCut(t.NavIndex, t.TriangleIndex);
                    if ((t.Flags & Removed) != 0 && !removed) continue;   // deleted by the record: no ground in game either
                    var nav = cut.NavAt(t.NavIndex); var tri = nav.Triangles[t.TriangleIndex];
                    if (RouteConnectivity.HeightAt(nav.Vertices[tri.A], nav.Vertices[tri.B], nav.Vertices[tri.C], x, y) is not { } g) continue;
                    bool spans = span.Any && span.Lo < g + top && span.Hi > g + clearance;
                    if (!spans && !columns.IntersectsDiscInSlab(x, y, reach, g + clearance, g + top)) continue;   // its solid is not in the actor band over this ground
                    bool inside = boxes.Any(b => b.Columns.Classify(new Vector3(x, y, g + clearance + 1f)) == ColumnPosition.Inside
                                              || b.Columns.Classify(new Vector3(x, y, g + (clearance + top) * 0.5f)) == ColumnPosition.Inside);
                    if (inside) inBox++;
                    else { outBox++; if (removed) overCut++; }
                }
            }
        if (inBox > 0) return outBox == 0 ? CutStand.Under : CutStand.Straddles;
        return overCut > 0 ? CutStand.Beside : CutStand.None;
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
