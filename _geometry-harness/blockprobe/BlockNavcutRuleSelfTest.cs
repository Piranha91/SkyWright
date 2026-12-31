using System.Numerics;
using HarnessShared;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;

// blockprobe --self-test, item 46's part: the navcut rule (NavcutRule.cs) on a synthetic corridor. The corridor is a 128 u
// strip along X (Y 3..131, the path line at Y 67) made of 40 u squares, each two triangles linked to their neighbours, so
// removing a few triangles leaves the rest a walkable mesh. A navcut box (layer 49, a NavmeshObstacle layer in the COLL
// table below) stands across it at X 0; a post stands on the line beside it. Expectations are worked out by hand:
//   BN-C1  the box cuts every triangle under it, and only those (X -80..80 grown by one 40 u square either side at most);
//   BN-C2  control: measured as a solid on the uncut corridor the box would be Blocked (the verdict the old rule gave it);
//   BN-C3  the rule never judges the box as an obstacle, and still judges a box on an ordinary layer as one;
//   BN-C4  a post standing on the cut ground enters no walkable triangle, so it is judged against no path;
//   BN-C5  a post on the line beside the box is LikelyBlocked on the uncut corridor and neither Blocked nor LikelyBlocked
//          once the box has cut the path it stood on.
//   BN-C6  (B17) a box initially disabled, or whose enable parent starts disabled, cuts nothing (the route test's selection);
//   BN-C7  (B17) a box on the floor above leaves the floor below whole; BN-C8 a box's scale and rotation are applied;
//   BN-C9  (B17) a box on an ordinary layer is no navcut box, is an obstacle, and blocks the path on the cell's cut ground.
//   BN-D1..D7 the drawn test path (RouteDrape): on the triangles' heights, on its own floor across a gap (B16), never on a
//          removed triangle, not drawn (and said) over no ground or, at an end, over ground only on another level.
//   BN-B13 a box touching one corner of a 500 u triangle takes the whole triangle out; a fence at its far end then meets no
//          walkable ground and is told apart (Beside: listed as not tested) from a post under the box (Under: the ground is gone).
//   BN-B25 a wall partly on the triangle the cut took out whole beside the box and partly on kept ground is Beside (not
//          tested), though it meets walkable ground; BN-B29 a box in several cells is counted once, its triangles summed; BN-B26 a plank with its centre inside the box and most of it beside is Straddles, not Under.
static class BlockNavcutRuleSelfTest
{
    const float Width = 40f;
    const int Squares = 30;   // X -600..600

    static NavmeshGeometry Corridor()
    {
        var v = new List<Vec3>();
        for (int i = 0; i <= Squares; i++) { float x = -600 + i * Width; v.Add(new Vec3(x, 3, 0)); v.Add(new Vec3(x, 131, 0)); }
        var t = new List<NavTri>();
        for (int i = 0; i < Squares; i++)
        {
            short b0 = (short)(2 * i), t0 = (short)(2 * i + 1), b1 = (short)(2 * i + 2), t1 = (short)(2 * i + 3);
            // T0 (b_i, b_i+1, t_i+1): edge b_i+1..t_i+1 is the next square's T1; the diagonal is this square's T1.
            t.Add(new NavTri(b0, b1, t1, 0, -1, (short)(i + 1 < Squares ? 2 * (i + 1) + 1 : -1), (short)(2 * i + 1)));
            // T1 (b_i, t_i+1, t_i): the diagonal is T0; edge t_i..b_i is the previous square's T0.
            t.Add(new NavTri(b0, t1, t0, 0, (short)(2 * i), -1, (short)(i > 0 ? 2 * (i - 1) : -1)));
        }
        return new NavmeshGeometry(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), 0x800), v, t,
                                   new Vec3(-600, 3, 0), new Vec3(600, 131, 0), Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());
    }

    static readonly ModKey BoxMod = ModKey.FromNameAndExtension("Boxes.esp");

    /// <summary>A placed XPRM box of half extent <paramref name="h"/> about (x, y, 0), on collision layer <paramref name="layer"/>.</summary>
    static PlacedRef Box(uint id, float x, float y, float h, uint layer) =>
        new(new FormKey(BoxMod, id), "PlacedObject", null, new Vec3(x, y, 0), new Vec3(0, 0, 0), 1f, null, false, false, false,
            Primitive: new PlacedPrimitiveInfo("Box", new Vec3(2 * h, 2 * h, 2 * h)), CollisionLayerIndex: layer);

    /// <summary>A navcut primitive of another kind than a box (R43), of full extents (e, e, e), at (x, y).</summary>
    static PlacedRef Primitive(uint id, string kind, float x, float y, float e, uint layer) =>
        new(new FormKey(BoxMod, id), "PlacedObject", null, new Vec3(x, y, 0), new Vec3(0, 0, 0), 1f, null, false, false, false,
            Primitive: new PlacedPrimitiveInfo(kind, new Vec3(e, e, e)), CollisionLayerIndex: layer);

    /// <summary>A 20 u post, 100 u tall, standing at (x, y): its columns and world box.</summary>
    static (MeshColumnIndex Columns, Aabb World) Post(float x, float y) => Solid(x, y, 10, 10, 100);

    /// <summary>An upright block of half widths (hx, hy) and height h standing at (x, y): its columns and world box.</summary>
    static (MeshColumnIndex Columns, Aabb World) Solid(float x, float y, float hx, float hy, float h)
    {
        var lo = new Vector3(-hx, -hy, 0); var hi = new Vector3(hx, hy, h);
        var v = new[] { new Vector3(lo.X, lo.Y, lo.Z), new Vector3(hi.X, lo.Y, lo.Z), new Vector3(hi.X, hi.Y, lo.Z), new Vector3(lo.X, hi.Y, lo.Z),
                        new Vector3(lo.X, lo.Y, hi.Z), new Vector3(hi.X, lo.Y, hi.Z), new Vector3(hi.X, hi.Y, hi.Z), new Vector3(lo.X, hi.Y, hi.Z) };
        var idx = new[] { 0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 2, 3, 7, 2, 7, 6, 1, 2, 6, 1, 6, 5, 3, 0, 4, 3, 4, 7 };
        var at = new Vector3(x, y, 0);
        return (MeshColumnIndex.Build(v.Select(p => p + at).ToArray(), idx),
                new Aabb(new Vec3(x - hx, y - hy, 0), new Vec3(x + hx, y + hy, h), false));
    }

    /// <summary>A wall of vertical faces only, with no top or bottom (R40: a fence or invisible wall with no cap), from (x0, y0)
    /// to (x1, y1) and h tall: its columns and world box.</summary>
    static (MeshColumnIndex Columns, Aabb World) Plane(float x0, float y0, float x1, float y1, float h)
    {
        var v = new[] { new Vector3(x0, y0, 0), new Vector3(x1, y1, 0), new Vector3(x1, y1, h), new Vector3(x0, y0, h) };
        return (MeshColumnIndex.Build(v, new[] { 0, 1, 2, 0, 2, 3 }),
                new Aabb(new Vec3(MathF.Min(x0, x1), MathF.Min(y0, y1), 0), new Vec3(MathF.Max(x0, x1), MathF.Max(y0, y1), h), false));
    }

    const float Top = 112f;
    static readonly float[] Ladder = { 0f, 32f, 64f, 96f, 128f };

    static RouteCutVerdict Judge(NavmeshIndex index, MeshColumnIndex columns, Aabb world)
    {
        var facts = RouteConnectivity.Measure(index, columns, world, 256f, 16f, ActorBand.PhysicalStep, Top, Ladder);
        return DetectorModel.RouteCut(facts).Verdict;
    }

    /// <summary>How many walkable (not removed) triangles of <paramref name="index"/> a solid's face enters the actor column of:
    /// the probe's own gate before it measures a path for an object.</summary>
    static int Crossings(NavmeshIndex index, MeshColumnIndex columns, Aabb world)
    {
        int n = 0;
        foreach (var t in index.Query(SpatialOverlap.GrowDown(world, Top)))
        {
            if ((t.Flags & NavcutRule.Removed) != 0) continue;
            var nav = index.NavAt(t.NavIndex); var tri = nav.Triangles[t.TriangleIndex];
            var pa = nav.Vertices[tri.A]; var pb = nav.Vertices[tri.B]; var pc = nav.Vertices[tri.C];
            if (columns.CountSurfaceCrossings(new Vector3(pa.X, pa.Y, pa.Z), new Vector3(pb.X, pb.Y, pb.Z), new Vector3(pc.X, pc.Y, pc.Z), ActorBand.StepHeight, Top, 12f, 1f, 0.5f, stopAfter: 1) > 0) n++;
        }
        return n;
    }

    public static void Checks(ProbeSelfTest t)
    {
        var coll = new CollisionLayerTable();
        coll.Note(new CollisionLayerTable.Layer(49, FormKey.Null, "L_NAVCUT", (uint)Mutagen.Bethesda.Skyrim.CollisionLayer.Flag.NavmeshObstacle, Array.Empty<FormKey>()));
        coll.Note(new CollisionLayerTable.Layer(7, FormKey.Null, "L_STATIC", 0, Array.Empty<FormKey>()));
        bool IsNavcut(PlacedRef r) => NavcutRule.IsNavcut(r, coll);
        var corridor = Corridor();
        var navcut = Box(0x900, 0, 67, 80, 49);
        var plain = Box(0x901, 0, 67, 80, 7);
        var box = NavcutRule.Box(navcut)!.Value;

        // BN-C1: the cut
        var (cut, per, navsPer) = NavcutRule.Cut(new[] { corridor }, new[] { box }, ActorBand.StepHeight, Top, 12f);
        var removed = Enumerable.Range(0, cut[0].Triangles.Count).Where(i => (cut[0].Triangles[i].Flags & NavcutRule.Removed) != 0).ToList();
        float Cx(int i) { var tr = corridor.Triangles[i]; return (corridor.Vertices[tr.A].X + corridor.Vertices[tr.B].X + corridor.Vertices[tr.C].X) / 3f; }
        // every triangle wholly under the box (all three corners within X -80..80) is removed (B17: not merely "at least 8")
        var underBox = Enumerable.Range(0, corridor.Triangles.Count).Where(i =>
        {
            var tr = corridor.Triangles[i];
            return new[] { tr.A, tr.B, tr.C }.All(v => MathF.Abs(corridor.Vertices[v].X) <= 80f);
        }).ToList();
        t.Check("BN-C1 the navcut box removes every corridor triangle under it (X -80..80), and none further than one square away",
                underBox.Count == 8 && underBox.All(removed.Contains) && per[0] == removed.Count && navsPer[0].SetEquals(new[] { 0 }) && removed.All(i => MathF.Abs(Cx(i)) <= 80 + Width)
                && corridor.Triangles.All(tr => (tr.Flags & NavcutRule.Removed) == 0),
                $"{removed.Count} removed, centres x {string.Join(",", removed.Select(i => Cx(i).ToString("0")))}");

        var whole = NavmeshIndex.Build(new[] { corridor }, out _);
        var holed = NavmeshIndex.Build(cut.ToList(), out _);

        // BN-C2: the control — the old rule's verdict for the box as a solid
        var asSolid = Judge(whole, box.Columns, box.World);
        t.Check("BN-C2 control: measured as a solid on the uncut corridor, the box would be Blocked", asSolid == RouteCutVerdict.Blocked, asSolid.ToString());

        // BN-C3: never an obstacle
        t.Check("BN-C3 the rule never judges a navcut box as an obstacle; a box on an ordinary layer still is one",
                NavcutRule.NeverObstacle == "SkyWright uses this navcut box to adjust the walking area and excludes it from the list of obstacles"
                && !NavcutRule.Obstacle(navcut, IsNavcut) && NavcutRule.Obstacle(plain, IsNavcut) && IsNavcut(navcut) && !IsNavcut(plain),
                $"navcut obstacle {NavcutRule.Obstacle(navcut, IsNavcut)}, plain obstacle {NavcutRule.Obstacle(plain, IsNavcut)}");

        // the triangles a set of boxes removes from a navmesh, by index
        List<int> RemovedBy(NavmeshGeometry nav, IEnumerable<(MeshColumnIndex Columns, Aabb World)> boxes)
        {
            var (c, _, _) = NavcutRule.Cut(new[] { nav }, boxes.ToList(), ActorBand.StepHeight, Top, 12f);
            return Enumerable.Range(0, c[0].Triangles.Count).Where(i => (c[0].Triangles[i].Flags & NavcutRule.Removed) != 0).ToList();
        }

        // BN-C6 (B17): a navcut box that is not there when the cell loads cuts nothing: one initially disabled, and one whose
        // enable parent starts disabled, through the selection blockprobe's route test makes (CuttingBoxes) with the run's
        // population (the enable chain). A third box, there, cuts. In flags mode (no chain) only the box's own flag counts.
        var parentKey = new FormKey(BoxMod, 0x93F);
        var offFlag = Box(0x930, -400, 67, 80, 49) with { InitiallyDisabled = true };
        var parentOff = Box(0x931, -200, 67, 80, 49) with { EnableParent = parentKey };
        var there = Box(0x932, 200, 67, 80, 49);
        var facts = new Dictionary<FormKey, EnableFacts>
        {
            [offFlag.FormKey] = new(true, null, false), [parentOff.FormKey] = new(false, parentKey, false),
            [parentKey] = new(true, null, false), [there.FormKey] = new(false, null, false),
        };
        var loadTime = EnablePopulation.Of(k => facts.TryGetValue(k, out var f) ? f : null, "load");
        var atLoad = NavcutRule.CuttingBoxes(new[] { offFlag, parentOff, there }, loadTime.Predicate);
        var byFlag = NavcutRule.CuttingBoxes(new[] { offFlag, parentOff, there }, null);
        var loadRemoved = RemovedBy(corridor, atLoad.Select(c => c.Box));
        t.Check("BN-C6 a navcut box initially disabled, or whose enable parent starts disabled, cuts nothing; one that is there cuts under itself",
                atLoad.Select(c => c.Key).SequenceEqual(new[] { there.FormKey }) && byFlag.Select(c => c.Key).SequenceEqual(new[] { parentOff.FormKey, there.FormKey })
                && loadRemoved.Count > 0 && loadRemoved.All(i => MathF.Abs(Cx(i) - 200f) <= 80f + Width),
                $"at load {string.Join(",", atLoad.Select(c => c.Key.ToString()))}; by flag {string.Join(",", byFlag.Select(c => c.Key.ToString()))}; removed centres x {string.Join(",", loadRemoved.Select(i => Cx(i).ToString("0")))}");

        // BN-C7 (B17): a box on an upper floor (z 120..280) leaves the floor below whole and cuts the floor it stands on (z 200)
        var upperBox = Box(0x940, 0, 67, 80, 49) with { Position = new Vec3(0, 67, 200) };
        var floorAbove = corridor with { Vertices = corridor.Vertices.Select(p => new Vec3(p.X, p.Y, 200)).ToList() };
        var belowRemoved = RemovedBy(corridor, new[] { NavcutRule.Box(upperBox)!.Value });
        var aboveRemoved = RemovedBy(floorAbove, new[] { NavcutRule.Box(upperBox)!.Value });
        t.Check("BN-C7 a navcut box on the floor above cuts nothing on the floor below, and cuts the floor it stands on",
                belowRemoved.Count == 0 && aboveRemoved.Count > 0 && aboveRemoved.All(i => MathF.Abs(Cx(i)) <= 80f + Width),
                $"floor below {belowRemoved.Count} removed; floor above {aboveRemoved.Count} removed");

        // BN-C8 (B17): a box's rotation and scale are applied. Half scale of a 320 u cube cuts what a 160 u cube cuts; a 160 x 40
        // box turned 90 degrees about Z cuts what a 40 x 160 box cuts, and not what it cuts unturned; turned about X it lies flat
        var scaled = RemovedBy(corridor, new[] { NavcutRule.Box(Box(0x950, 0, 67, 160, 49) with { Scale = 0.5f })!.Value });
        var small = RemovedBy(corridor, new[] { NavcutRule.Box(Box(0x951, 0, 67, 80, 49))!.Value });
        PlacedRef Slab(uint id, float sx, float sy, float rz) => Box(id, 0, 67, 40, 49) with { Primitive = new PlacedPrimitiveInfo("Box", new Vec3(sx, sy, 160)), Rotation = new Vec3(0, 0, rz) };
        var turned = RemovedBy(corridor, new[] { NavcutRule.Box(Slab(0x952, 160, 40, MathF.PI / 2))!.Value });
        var tall = RemovedBy(corridor, new[] { NavcutRule.Box(Slab(0x953, 40, 160, 0))!.Value });
        var wide = RemovedBy(corridor, new[] { NavcutRule.Box(Slab(0x954, 160, 40, 0))!.Value });
        // the same 160 x 40 x 160 box turned 90 degrees about X lies flat (40 u tall, under the actor's band): it cuts nothing
        var flat = RemovedBy(corridor, new[] { NavcutRule.Box(Slab(0x956, 160, 40, 0) with { Rotation = new Vec3(MathF.PI / 2, 0, 0) })!.Value });
        t.Check("BN-C8 a navcut box's scale and rotation are applied to what it cuts",
                scaled.Count > 0 && scaled.SequenceEqual(small) && !scaled.SequenceEqual(RemovedBy(corridor, new[] { NavcutRule.Box(Box(0x955, 0, 67, 160, 49))!.Value })) && turned.Count > 0 && turned.SequenceEqual(tall) && !turned.SequenceEqual(wide) && wide.Count > 0 && flat.Count == 0,
                $"half-scale 320 {scaled.Count} vs 160 {small.Count}; turned {string.Join(",", turned)} vs 40x160 {string.Join(",", tall)} vs 160x40 {string.Join(",", wide)}; laid flat {flat.Count}");

        // BN-C9 (B17): a box on an ordinary collision layer, through the route test's own path: it is not taken as a navcut
        // box (so it cuts nothing), it is judged as an obstacle, and measured on the cell's ground as the navcut boxes leave it
        // (one far off at x -400) it blocks the corridor
        var cellRefs = new[] { Box(0x960, -400, 67, 40, 49), plain };
        var cellCut = NavcutRule.CuttingBoxes(cellRefs.Where(IsNavcut), null);
        var (cellNavs, _, _) = NavcutRule.Cut(new[] { corridor }, cellCut.Select(c => c.Box).ToList(), NavcutRule.CutClearance, Top, NavcutRule.CutInset);
        var plainBox = NavcutRule.Box(plain)!.Value;
        var plainVerdict = Judge(NavmeshIndex.Build(cellNavs.ToList(), out _), plainBox.Columns, plainBox.World);
        t.Check("BN-C9 a box on an ordinary collision layer is no navcut box, is judged as an obstacle, and blocks the path on the cell's cut ground",
                cellCut.Select(c => c.Key).SequenceEqual(new[] { cellRefs[0].FormKey }) && NavcutRule.Obstacle(plain, IsNavcut) && plainVerdict == RouteCutVerdict.Blocked,
                $"cutting {string.Join(",", cellCut.Select(c => c.Key.ToString()))}; obstacle {NavcutRule.Obstacle(plain, IsNavcut)}; verdict {plainVerdict}");

        // Hold the corridor and obstacle fixed. Mark just the central join in the test graph as a
        // ledge in either traversal direction to exercise the selected line, independent of raster height.
        var (ledgeStrip, _) = BlockRoute.CutOf(new[] { corridor }, Array.Empty<PlacedRef>(), null, Top, false);
        var pathGraph = ledgeStrip.GraphOf(ledgeStrip.Index);
        var ordinary = BlockRoute.Step(ledgeStrip, "Static", plainBox.Columns, plainBox.World, Ladder, ledgeStrip.GraphOf);
        foreach (var (_, node) in pathGraph)
            foreach (var link in node.Links)
                if ((node.Centroid.X < 0) != (pathGraph[link.To].Centroid.X < 0))
                    node.LinkTypes[link.To] = (int)NavGraph.EdgeLinkType.LedgeDown;
        var descent = BlockRoute.Step(ledgeStrip, "Static", plainBox.Columns, plainBox.World, Ladder, ledgeStrip.GraphOf);
        t.Check("An NPC may stop on a route through a ledge, with the same passage and blockage verdict",
                ordinary.Cut is { } beforeLink && descent.Cut is { } afterLink && beforeLink.Verdict == RouteCutVerdict.Blocked
                && beforeLink.Verdict == afterLink.Verdict && ordinary.Facts?.Line?.Passage == descent.Facts?.Line?.Passage
                && afterLink.Why == beforeLink.Why + ". This route uses a ledge link. An NPC may stop at the edge or partway down.",
                $"ordinary {ordinary.Cut}, descent {descent.Cut}");

        // No cut means no decisive route. The order of uncut candidates must not supply a warning.
        var uncutLine = DetectorModel.RouteCut(true, 1, true, "", false, float.NaN, ledgeNote: descent.Facts?.Line?.LedgeNote);
        t.Check("An uncut line never assigns a descent to the object",
                descent.Facts?.Line?.LedgeNote is not null && uncutLine.Verdict == RouteCutVerdict.Clipped
                && uncutLine == DetectorModel.RouteCut(true, 1, true, "", false, float.NaN), uncutLine.Why);

        // BN-B14 (B14): only a box primitive is a navcut solid. A navcut sphere (its X the size, Y and Z zero) was read as a box
        // and became a flat slab; it is now left out and said, as is any other kind that is not a box
        var sphere = navcut with { Primitive = new PlacedPrimitiveInfo("Sphere", new Vec3(160, 0, 0)) };
        var portal = navcut with { Primitive = new PlacedPrimitiveInfo("PortalBox", new Vec3(160, 160, 160)) };
        t.Check("BN-B14 a navcut sphere or portal box is not modelled (no box, no cut) and says so; a box is, by its kind in any case",
                NavcutRule.Box(sphere) is null && NavcutRule.Box(portal) is null && NavcutGeometry.ModelBox(sphere.Primitive!.Value).IsEmpty
                && NavcutRule.Box(navcut) is not null && NavcutGeometry.Modelled(new PlacedPrimitiveInfo("box", new Vec3(1, 1, 1)))
                && NavcutGeometry.NotModelledWhy(sphere.Primitive!.Value) == "its collision primitive is a sphere, and SkyWright models only boxes, so it was left out",
                $"sphere box {NavcutRule.Box(sphere) is not null}, portal box {NavcutRule.Box(portal) is not null}, navcut box {NavcutRule.Box(navcut) is not null}");

        // BN-S1 (B11): the boxes that cut a cell in one state, as stateprobe takes them for the switch check: present in the
        // state, a navcut box, undeleted, reaching into the cell's square (grid 0,0 is x 0..4096, y 0..4096)
        var inState = Box(0x910, 100, 100, 40, 49); var offInState = Box(0x911, 300, 100, 40, 49); var notNavcut = Box(0x912, 500, 100, 40, 7);
        var outside = Box(0x913, -200, 100, 40, 49);          // in the 3x3, but its box stays west of x 0
        var straddles = Box(0x914, -20, 100, 40, 49);         // anchored west of the square, its box reaches in
        var gone = Box(0x915, 700, 100, 40, 49) with { Deleted = true };
        var picked = NavcutRule.Present(new[] { straddles, offInState, inState, notNavcut, outside, gone, inState }, IsNavcut, r => r.FormKey != offInState.FormKey, (0, 0));
        t.Check("BN-S1 the boxes that cut a cell in a state: present, navcut, undeleted and reaching into the square, each once",
                picked.Select(r => r.FormKey).SequenceEqual(new[] { inState.FormKey, straddles.FormKey }),
                string.Join(", ", picked.Select(r => r.FormKey.ToString())));

        // BN-C4: an object on the cut ground meets no walkable triangle
        var onCut = Post(24, 40);   // inside square X 0..40, under the box (a vertex column would meet only inset corners)
        int before4 = Crossings(whole, onCut.Columns, onCut.World), after4 = Crossings(holed, onCut.Columns, onCut.World);
        t.Check("BN-C4 a post on the ground the box cuts enters walkable triangles on the uncut corridor and none once it is cut",
                before4 > 0 && after4 == 0, $"crossings {before4} -> {after4}");

        // BN-C5: an object beside the box is not judged against the path the box removed
        var beside = Post(200, 67);
        var v5a = Judge(whole, beside.Columns, beside.World); var v5b = Judge(holed, beside.Columns, beside.World);
        t.Check("BN-C5 a post on the line beside the box: LikelyBlocked on the uncut corridor, neither Blocked nor LikelyBlocked once the box cuts the path",
                v5a == RouteCutVerdict.LikelyBlocked && v5b is not (RouteCutVerdict.Blocked or RouteCutVerdict.LikelyBlocked), $"{v5a} -> {v5b}");

        // BN-B13 (B13): the cut takes a triangle out whole, so an object beside the box on the same triangle meets no walkable
        // ground; it is never left out without a word. One 500 u triangle T0 (0,0)-(500,0)-(0,500) and its neighbour T1 across
        // the long edge; a navcut box (half extent 80, the corridor's) at (-40,-40) reaches 40 u into T0's corner at the origin and nothing more; a fence (10 x 80,
        // 100 u tall) stands at (380, 60), the far end of T0; a post stands at (15, 15), under the box; a post on T1 at (400, 400).
        {
            var big = new NavmeshGeometry(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), 0x801),
                new[] { new Vec3(0, 0, 0), new Vec3(500, 0, 0), new Vec3(0, 500, 0), new Vec3(500, 500, 0) },
                new[] { new NavTri(0, 1, 2, 0, -1, 1, -1), new NavTri(1, 3, 2, 0, -1, -1, 0) },
                new Vec3(0, 0, 0), new Vec3(500, 500, 0), Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());
            var cornerBox = NavcutRule.Box(Box(0x920, -40, -40, 80, 49))!.Value;
            var (bigCut, bigPer, _) = NavcutRule.Cut(new[] { big }, new[] { cornerBox }, ActorBand.StepHeight, Top, 12f);
            var bigWhole = NavmeshIndex.Build(new[] { big }, out _);
            var bigHoled = NavmeshIndex.Build(bigCut.ToList(), out _);
            bool RemovedByCut(int n, int ti) => (bigHoled.NavAt(n).Triangles[ti].Flags & NavcutRule.Removed) != 0 && (big.Triangles[ti].Flags & NavcutRule.Removed) == 0;
            var fence = Solid(380, 60, 5, 40, 100);
            var under = Post(15, 15);
            var onT1 = Post(400, 400);
            NavcutRule.CutStand Stand((MeshColumnIndex Columns, Aabb World) o) =>
                NavcutRule.Stand(bigHoled, RemovedByCut, o.Columns, o.World, new[] { cornerBox }, ActorBand.StepHeight, Top, 12f);
            int fenceWhole = Crossings(bigWhole, fence.Columns, fence.World), fenceHoled = Crossings(bigHoled, fence.Columns, fence.World);
            t.Check("BN-B13 a box touching one corner of a 500 u triangle takes the whole triangle; the fence at its far end then meets no walkable ground and stands Beside (listed as not tested), the post under the box stands Under, a post on the kept triangle stands None",
                    bigPer[0] == 1 && (bigCut[0].Triangles[0].Flags & NavcutRule.Removed) != 0 && (bigCut[0].Triangles[1].Flags & NavcutRule.Removed) == 0
                    && fenceWhole > 0 && fenceHoled == 0 && Stand(fence) == NavcutRule.CutStand.Beside
                    && Stand(under) == NavcutRule.CutStand.Under && Stand(onT1) == NavcutRule.CutStand.None,
                    $"cut {bigPer[0]} (T0 {(bigCut[0].Triangles[0].Flags & NavcutRule.Removed) != 0}, T1 {(bigCut[0].Triangles[1].Flags & NavcutRule.Removed) != 0}); fence crossings {fenceWhole} -> {fenceHoled}, stands {Stand(fence)}; post under the box {Stand(under)}; post on T1 {Stand(onT1)}");
            // BN-R42, R41, R76, R81: the route gate (_shared/RouteGate.cs), called as both probes call it: with the cell's cut,
            // built by the one builder (RouteGate.CellCut.Of) that blockprobe's cell cut and stateprobe's NavCell.Cut use, and the
            // object's columns and world box; no lambdas, no top of the caller's own
            var none = Array.Empty<(PlacedRef, Aabb)>();
            var bigCell = RouteGate.CellCut.Of(new[] { big }, new[] { cornerBox }, none, Top, false);
            var bigUncut = RouteGate.CellCut.Of(new[] { big }, Array.Empty<(MeshColumnIndex, Aabb)>(), none, Top, false);
            var corridorCell = RouteGate.CellCut.Of(new[] { corridor }, new[] { box }, none, Top, false);
            (RouteGate.Outcome G, string Why, NavcutRule.CutStand S) Gate(RouteGate.CellCut c, MeshColumnIndex? columns, Aabb world, string type = "Static")
                => (RouteGate.Decide(type, c, columns, world, out var w, out var s), w, s);   // no floor read, as BlockRoute.Step given none
            var offWalk = Post(500, 300);   // beside the corridor (y 3..131), on no navmesh, far from its cut
            var gDoor = Gate(bigCell, fence.Columns, fence.World, "Door");
            var gWall = Gate(bigCell, fence.Columns, fence.World);
            var gOff = Gate(corridorCell, offWalk.Columns, offWalk.World);
            t.Check("BN-R42 the route gate sets a door beside the navcut box aside as passable by design (its stand never asked); a static in its place is not tested as Beside; a static on no walkable ground, far from the cut, never enters",
                    gDoor == (RouteGate.Outcome.Door, "a Door: passable by design, set aside", NavcutRule.CutStand.None)
                    && gWall == (RouteGate.Outcome.NotTested, NavcutRule.BesideWhy, NavcutRule.CutStand.Beside)
                    && gOff == (RouteGate.Outcome.NeverEnters, "never enters an actor column over walkable ground", NavcutRule.CutStand.None),
                    $"door {gDoor}; static {gWall}; off the walkable ground {gOff}");
            // BN-R41 (acceptance, R41's fallback): a post on the kept T1, its nearest corner 7 u from the T0/T1 edge, stands None
            // (no part of it over removed ground), but T0, which the cut took out whole though the box covers only its corner,
            // lies in its route window: the path left round it is not the game's, so it is not tested, with the over-cut reason
            // and its own coverage key; so is the post at (400, 400). Controls: with the box not present the near post is
            // measured; on the corridor a wall across it at x 470..530, whose window (214..786) holds no removed triangle, is measured
            var nearEdge = Post(265, 265);
            var gNear = Gate(bigCell, nearEdge.Columns, nearEdge.World);
            var gT1 = Gate(bigCell, onT1.Columns, onT1.World);
            var gNearUncut = Gate(bigUncut, nearEdge.Columns, nearEdge.World);
            var onCorridor = Solid(500, 67, 30, 80, 100);   // a wall across the corridor at x 470..530 (a 20 u post fits inside one inset triangle and crosses none)
            var gCorr = Gate(corridorCell, onCorridor.Columns, onCorridor.World);
            t.Check("BN-R41 a post on kept ground with an over-cut triangle in its route window is not tested, with the over-cut reason (7 u from the edge and at (400, 400)); with the box not present it is measured; a wall across the corridor whose window holds no removed triangle is measured",
                    gNear == (RouteGate.Outcome.OverCut, NavcutRule.OverCutWhy, NavcutRule.CutStand.None)
                    && NavcutRule.OverCutWhy == "SkyWright couldn't test this object reliably because the two navcut checks disagree, so check the path beside the box in game."
                    && NavcutRule.CoverageKey(gNear.Why) == "NavcutOverCutNear"
                    && gT1 == (RouteGate.Outcome.OverCut, NavcutRule.OverCutWhy, NavcutRule.CutStand.None)
                    && gNearUncut.G == RouteGate.Outcome.Measure && gCorr.G == RouteGate.Outcome.Measure,
                    $"near the edge {gNear} ({NavcutRule.CoverageKey(gNear.Why)}); at (400, 400) {gT1}; box not present {gNearUncut}; corridor x 500 {gCorr}");
            // BN-R110: a rug in BN-R41's place, 4 u high, under the step: its route window holds the over-cut triangle, but it
            // reaches the actor band over no ground, kept or cut away, so it cannot block a path and never enters, where the
            // over-cut test, asked first, called it not tested. (Over flat ground the window and the band agree in height, so
            // what the band test adds there is what lies under the step or off the ground in plan.)
            var rug = Solid(265, 265, 10, 10, 4);
            var gRug = Gate(bigCell, rug.Columns, rug.World);
            t.Check("BN-R110 a rug under the step, with an over-cut triangle in its route window, never enters (the band test comes before the over-cut test)",
                    gRug == (RouteGate.Outcome.NeverEnters, RouteGate.NeverEntersWhy, NavcutRule.CutStand.None), $"{gRug}");
            // BN-R112: a box over a strip inside T1's 12 u inset along its edge x = 500 (x 492..510, y 300..340) cuts nothing,
            // so no removed triangle is in any window; a post under it (x 494..498) stands Under and is not tested, as stateprobe
            // asked before the gate had its trigger. With the box not present the cheap test calls it "never enters": it lies
            // within the 12 u inset by the edge (R120, step 5: the cheap test's inset, not this gate's trigger).
            var strip = Solid(501, 320, 9, 20, 120);
            var stripCell = RouteGate.CellCut.Of(new[] { big }, new[] { strip }, none, Top, false);
            var underStrip = Solid(496, 320, 2, 10, 100);
            var gStrip = Gate(stripCell, underStrip.Columns, underStrip.World);
            var gStripUncut = Gate(bigUncut, underStrip.Columns, underStrip.World);
            t.Check("BN-R112 a post under a navcut box that cuts no triangle (a strip inside the inset) stands Under and is not tested; with no box the cheap test says never enters (R120)",
                    stripCell.CutPerBox[0] == 0 && gStrip.G == RouteGate.Outcome.NotTested && gStrip.S == NavcutRule.CutStand.Under
                    && gStripUncut.G == RouteGate.Outcome.NeverEnters,
                    $"box cut {stripCell.CutPerBox[0]}; under it {gStrip}; no box {gStripUncut}");
            // BN-R111: the gate's window in height is the measurement's (RouteConnectivity.ProbeRange). A post standing on a
            // second navmesh at z 200 (z 200..300), 7 u in plan from T0, which the corner box over-cuts at z 0: the measurement
            // reads ground from 200 - 112 - 128 = -40, so T0 is in its range and the post is not tested; the old window (from
            // 200 - 112 = 88) did not see T0, and the post was measured over a hole it reads
            var hill = new NavmeshGeometry(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), 0x803),
                new[] { new Vec3(200, 200, 200), new Vec3(400, 200, 200), new Vec3(200, 400, 200) },
                new[] { new NavTri(0, 1, 2, 0, -1, -1, -1) },
                new Vec3(200, 200, 200), new Vec3(400, 400, 200), Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());
            var hillCell = RouteGate.CellCut.Of(new[] { big, hill }, new[] { cornerBox }, none, Top, false);
            var hillCols = MeshColumnIndex.Build(new[] {
                    new Vector3(255, 255, 200), new Vector3(275, 255, 200), new Vector3(275, 275, 200), new Vector3(255, 275, 200),
                    new Vector3(255, 255, 300), new Vector3(275, 255, 300), new Vector3(275, 275, 300), new Vector3(255, 275, 300) },
                new[] { 0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 2, 3, 7, 2, 7, 6, 1, 2, 6, 1, 6, 5, 3, 0, 4, 3, 4, 7 });
            var gHill = Gate(hillCell, hillCols, new Aabb(new Vec3(255, 255, 200), new Vec3(275, 275, 300), false));
            t.Check("BN-R111 a post on ground 200 above an over-cut triangle 7 u away in plan is not tested: the gate's window in height is the measurement's probe range",
                    gHill == (RouteGate.Outcome.OverCut, NavcutRule.OverCutWhy, NavcutRule.CutStand.None), $"{gHill}");
            // BN-R81b: the gate's cheap test runs at the band's nominal top (CellCut.FilterTop), not the cut's (the controller's,
            // lower): it reads from the navmesh while the measurement stands the band on the physical floor. A wall across the
            // corridor at x 500 whose solid spans z 130..200 is inside the band only between the cut's top (the controller's, 127.7 for a band of 138; R119) and
            // the nominal (138): it goes on to the measurement; with the filter at the cut's top it would never enter.
            var corridorNominal = RouteGate.CellCut.Of(new[] { corridor }, new[] { box }, none, 138f, true);
            var raisedCols = MeshColumnIndex.Build(new[] {
                    new Vector3(470, -13, 130), new Vector3(530, -13, 130), new Vector3(530, 147, 130), new Vector3(470, 147, 130),
                    new Vector3(470, -13, 200), new Vector3(530, -13, 200), new Vector3(530, 147, 200), new Vector3(470, 147, 200) },
                new[] { 0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 2, 3, 7, 2, 7, 6, 1, 2, 6, 1, 6, 5, 3, 0, 4, 3, 4, 7 });
            var raisedWorld = new Aabb(new Vec3(470, -13, 130), new Vec3(530, 147, 200), false);
            var gRaised = Gate(corridorNominal, raisedCols, raisedWorld);
            var gRaisedAtCut = Gate(corridorCell, raisedCols, raisedWorld);
            t.Check("BN-R81b the gate's cheap test runs at the band's nominal top: a wall across the corridor spanning z 130..200 (inside the band only above the cut's top of 127.7, below the nominal 138) goes on to the measurement; with the filter at the cut's top it never enters",
                    corridorNominal.FilterTop == 138f && corridorNominal.Top == RouteGate.CellCut.TopOf(138f, true) && gRaised.G == RouteGate.Outcome.Measure && gRaisedAtCut.G == RouteGate.Outcome.NeverEnters,
                    $"filter top {corridorNominal.FilterTop}, cut top {corridorNominal.Top}; with the nominal {gRaised}; at the cut's top {gRaisedAtCut}");
            // BN-R76: an object whose shape could not be read (no columns) on the corridor far from the cut is not tested with
            // that reason, where the old call site read "never enters"; over the ground the cut removed it stays Unreadable
            var gUnread = Gate(corridorCell, null, onCorridor.World);
            var gUnreadCut = Gate(bigCell, null, fence.World);
            t.Check("BN-R76 an object whose shape could not be read is not tested, saying so, far from any cut; over the removed ground it is Unreadable with the navcut reason",
                    gUnread == (RouteGate.Outcome.NotTested, "SkyWright could not read its shape, so it was not tested", NavcutRule.CutStand.None)
                    && NavcutRule.CoverageKey(gUnread.Why) == "ShapeUnread"
                    && gUnreadCut == (RouteGate.Outcome.NotTested, NavcutRule.UnreadableWhy, NavcutRule.CutStand.Unreadable),
                    $"far {gUnread}; over the cut {gUnreadCut}");
            // BN-R116: the loop's own step (BlockRoute), not the gate alone: the cell's cut built by BlockRoute.CutOf from its
            // placed navcut references on the corridor (the box at x 0, and one at x 500 that is not there when the cell loads; the
            // corner box on `big` takes T0 whole, so everything near it is over-cut, R41), the reference's
            // columns by BlockRoute.Columns from its soup, then BlockRoute.Step with its type. RN0-2: the step measures at the
            // top the cell was cut with (127.7 here, the controller's under a nominal 138) and takes no top of its own; this
            // case passed it 112 beside a cell cut at 127.7. The raised block (z 120..200 over a floor at 0) is in the column
            // 58.4..127.7 and out of 58.4..112, so its touched cells show which top the step measured at
            static (TriangleSoup Soup, Aabb Model) BoxSoup(float hx, float hy, float z0, float z1)
            {
                var v = new Vector3[8];
                for (int i = 0; i < 8; i++) v[i] = new((i & 1) == 0 ? -hx : hx, (i & 2) == 0 ? -hy : hy, (i & 4) == 0 ? z0 : z1);
                return (new TriangleSoup(v, new[] { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 }),
                        new Aabb(new Vec3(-hx, -hy, z0), new Vec3(hx, hy, z1), false));
            }
            var placedCuts = new[] { navcut, Box(0x921, 500, 67, 80, 49) };
            Func<FormKey, bool> loaded = k => k.ID != 0x921;
            var (stepCut, stepKeys) = BlockRoute.CutOf(new[] { corridor }, placedCuts, loaded, 138f, true);
            BlockRoute.StepResult StepAt(float x, float y, (TriangleSoup Soup, Aabb Model) o, string type = "Static")
            {
                var at = new Vec3(x, y, 0);
                return BlockRoute.Step(stepCut, type, BlockRoute.Columns(o.Soup, at, new Vec3(0, 0, 0), 1f), SpatialOverlap.ToWorld(o.Model, at, new Vec3(0, 0, 0), 1f),
                                       Ladder, ix => NavGraph.Build(ix).Nodes);
            }
            var post = BoxSoup(10, 10, 0, 100);
            var sUnderBox = StepAt(0, 67, post);
            var sDoorStep = StepAt(0, 67, post, "Door");
            var sOnT1 = StepAt(500, 67, BoxSoup(30, 80, 0, 100));   // a wall across the corridor where the absent box would stand
            var sRaisedStep = StepAt(500, 67, BoxSoup(30, 80, 120, 200));
            var sEmptySoup = StepAt(500, 67, (new TriangleSoup(Array.Empty<Vector3>(), Array.Empty<int>()), post.Model));
            t.Check("BN-R116 the loop's own step: the cut from the placed navcut boxes keeps only the one there at load; a post under it is not tested, Under; a Door there is set aside; a wall where the absent box would stand is measured; a block in the band only above 112 is measured at the cut's top (127.7), which finds it; a soup with no triangles is not tested as unread",
                    stepKeys.Count == 1 && stepKeys[0].ID == 0x900 && stepCut.FilterTop == 138f
                    && sUnderBox.Gate == RouteGate.Outcome.NotTested && sUnderBox.Stand == NavcutRule.CutStand.Under && sUnderBox.Facts is null
                    && sDoorStep.Gate == RouteGate.Outcome.Door && sDoorStep.Why == RouteGate.DoorWhy
                    && sOnT1.Gate == RouteGate.Outcome.Measure && sOnT1.Stand == NavcutRule.CutStand.None && sOnT1.Facts is not null && sOnT1.Cut is not null
                    && sRaisedStep.Gate == RouteGate.Outcome.Measure && sRaisedStep.Facts is { Touched: > 0 } raisedFacts
                    && raisedFacts.BandTop == stepCut.Top && stepCut.Top == RouteGate.CellCut.TopOf(138f, true) && MathF.Abs(stepCut.Top - 127.7f) < 0.01f
                    && sEmptySoup.Gate == RouteGate.Outcome.NotTested && sEmptySoup.Why == RouteGate.ShapeUnreadWhy,
                    $"keys {string.Join(",", stepKeys)}, filter top {stepCut.FilterTop}; under ({sUnderBox.Gate}, {sUnderBox.Stand}); door ({sDoorStep.Gate}); wall where the absent box would be ({sOnT1.Gate}, {sOnT1.Stand}, {sOnT1.Cut}); raised ({sRaisedStep.Gate}, {sRaisedStep.Why}, measured at {sRaisedStep.Facts?.BandTop} with the cell cut at {stepCut.Top}, touched {sRaisedStep.Facts?.Touched}); empty ({sEmptySoup.Gate}, {sEmptySoup.Why})");
            // BN-R124: R110's band test was the cheap test (12 u inset, a navmesh-relative band) in front of the fallback. R112's
            // post (x 494..498, inside T1's inset by its edge x = 500) with the corner box's over-cut T0 in its window: the
            // cheap test reads it on no ground, the measurement reads it; it is Not tested, over-cut, never a silent "never
            // enters". R110's rug (4 u, under the step) still never enters. Through the gate and through the loop's own step.
            var g124 = Gate(bigCell, underStrip.Columns, underStrip.World);
            bool cheapSees = RouteGate.EntersActorColumn(bigCell.Index, underStrip.Columns, SpatialOverlap.GrowDown(underStrip.World, bigCell.FilterTop), bigCell.FilterTop, bigCell.RemovedByCut);
            var (cornerCut, _) = BlockRoute.CutOf(new[] { big }, new[] { Box(0x920, -40, -40, 80, 49) }, null, Top, false);
            BlockRoute.StepResult StepOn(float x, float y, (TriangleSoup Soup, Aabb Model) o)
            {
                var at = new Vec3(x, y, 0);
                return BlockRoute.Step(cornerCut, "Static", BlockRoute.Columns(o.Soup, at, new Vec3(0, 0, 0), 1f), SpatialOverlap.ToWorld(o.Model, at, new Vec3(0, 0, 0), 1f),
                                       Ladder, ix => NavGraph.Build(ix).Nodes);
            }
            var s124Post = StepOn(496, 320, BoxSoup(2, 10, 0, 100));
            var s124Rug = StepOn(265, 265, BoxSoup(10, 10, 0, 4));
            t.Check("BN-R124 a post inside a triangle's 12 u inset with an over-cut triangle in its window is not tested, over-cut (the cheap test reads it on no ground); a rug under the step never enters; both through the gate and through the loop's step",
                    !cheapSees && g124 == (RouteGate.Outcome.OverCut, NavcutRule.OverCutWhy, NavcutRule.CutStand.None)
                    && s124Post.Gate == RouteGate.Outcome.NotTested && s124Post.Why == NavcutRule.OverCutWhy
                    && s124Rug.Gate == RouteGate.Outcome.NeverEnters,
                    $"cheap test sees it {cheapSees}; gate {g124}; step: post ({s124Post.Gate}, {s124Post.Why}), rug ({s124Rug.Gate}, {s124Rug.Why})");
            // BN-R41b (R41's fallback, amended): over-cut ground in the window, the loop's step measures twice, as cut and with
            // the over-cut triangle kept whole. A wall across the corridor at x 0 (BN-C2's place) with a small navmesh island in
            // its window (x 100..180, y 200..260), whose triangle a box 80 x 80 at its corner over-cuts: the island does not shape the corridor's
            // path, the two agree and the verdict stands with the note. R124's inset post on `big`, where T0 cut away or kept
            // changes the ground the path runs on: the two differ (BN-R124), Not tested with the over-cut sentence.
            var island = new NavmeshGeometry(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), 0x804),
                new[] { new Vec3(100, 200, 0), new Vec3(180, 200, 0), new Vec3(100, 260, 0) },
                new[] { new NavTri(0, 1, 2, 0, -1, -1, -1) },
                new Vec3(100, 200, 0), new Vec3(180, 260, 0), Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());
            var islandBox = new PlacedRef(new FormKey(BoxMod, 0x922), "PlacedObject", null, new Vec3(100, 200, 0), new Vec3(0, 0, 0), 1f, null, false, false, false,
                                          Primitive: new PlacedPrimitiveInfo("Box", new Vec3(80, 80, 160)), CollisionLayerIndex: 49);
            var (islandCut, _) = BlockRoute.CutOf(new[] { corridor, island }, new[] { islandBox }, null, Top, false);
            var wallAt = new Vec3(0, 67, 0); var agreeWall = BoxSoup(30, 80, 0, 100);
            var agreeCols = BlockRoute.Columns(agreeWall.Soup, wallAt, new Vec3(0, 0, 0), 1f)!; var agreeWorld = SpatialOverlap.ToWorld(agreeWall.Model, wallAt, new Vec3(0, 0, 0), 1f);
            var sAgree = BlockRoute.Step(islandCut, "Static", agreeCols, agreeWorld, Ladder, ix => NavGraph.Build(ix).Nodes);
            var gAgree = Gate(islandCut, agreeCols, agreeWorld);
            string Both(RouteGate.CellCut c, MeshColumnIndex cols, Aabb w) => string.Join(" / ", new[] { c.Index, c.Kept!.Value }.Select(ix =>
            {
                var f = RouteConnectivity.Measure(ix, cols, w, 256f, 16f, ActorBand.PhysicalStep, Top, Ladder);
                return $"{f.Judged} touched {f.Touched} line {f.Line?.Found} cut {f.Line?.Cut} pts {f.Line?.Points.Length} {(f.Line?.Points is { Length: > 0 } pp ? $"{pp[0]}..{pp[^1]}" : "")} {f.Line?.Why}";
            }));
            t.Check("BN-R41b the loop's step measures an object near over-cut ground twice: where the two agree the verdict stands, noted as measured both ways",
                    gAgree.G == RouteGate.Outcome.OverCut && sAgree.Gate == RouteGate.Outcome.Measure && sAgree.Cut is { } ca && ca.Why.EndsWith(RouteGate.BothWaysNote, StringComparison.Ordinal)
                    && ca.Verdict is not (RouteCutVerdict.NoLine or RouteCutVerdict.Unjudgeable)
                    && s124Post.Gate == RouteGate.Outcome.NotTested && s124Post.Why == NavcutRule.OverCutWhy,
                    $"gate {gAgree.G}; both ways: {Both(islandCut, agreeCols, agreeWorld)}; agree: ({sAgree.Gate}, {sAgree.Cut}); differ: ({s124Post.Gate}, {s124Post.Why})");
            // BN-A1: a navcut sphere the cut leaves out, inside the same wall's window as well as the over-cut island: neither of
            // the over-cut path's measurements models the sphere's cut, so the shape not modelled is asked first: Not tested with
            // the sphere's own sentence, no verdict (before, the two measurements agreed and the row stood, noted)
            var a1Sphere = Primitive(0x923, "Sphere", 120, 67, 40, 49);
            var (a1Cut, _) = BlockRoute.CutOf(new[] { corridor, island }, new[] { islandBox, a1Sphere }, null, Top, false);
            var sA1 = BlockRoute.Step(a1Cut, "Static", agreeCols, agreeWorld, Ladder, ix => NavGraph.Build(ix).Nodes);
            t.Check("BN-A1 an object near both over-cut ground and a navcut sphere is not tested, the sphere named, through the loop's step (without the sphere, measured both ways)",
                    sA1.Gate == RouteGate.Outcome.NotTested && sA1.Cut is null && sA1.Why == "a navcut sphere is nearby. SkyWright models only navcut boxes, so it could not test this object"
                    && sAgree.Gate == RouteGate.Outcome.Measure && sAgree.Cut is { } a1c && a1c.Why.EndsWith(RouteGate.BothWaysNote, StringComparison.Ordinal),
                    $"with the sphere ({sA1.Gate}, {sA1.Why}, {sA1.Cut}); without ({sAgree.Gate}, {sAgree.Cut})");
            // BN-A5: a post in a 2000 u plaza (open ground: no line, both ways, for the same reason) with a ledge triangle 50 u
            // past the plaza's edge, inside its window, over-cut by a box at its corner: one answer, NoLine with the note (before,
            // Not tested with "the answer depends on it")
            var a5Plaza = new NavmeshGeometry(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), 0x806),
                new[] { new Vec3(0, 0, 0), new Vec3(2000, 0, 0), new Vec3(2000, 2000, 0), new Vec3(0, 2000, 0) },
                new[] { new NavTri(0, 1, 2, 0, -1, -1, 1), new NavTri(0, 2, 3, 0, 0, -1, -1) },
                new Vec3(0, 0, 0), new Vec3(2000, 2000, 0), Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());
            var a5Ledge = new NavmeshGeometry(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), 0x807),
                new[] { new Vec3(1000, 2050, 0), new Vec3(1080, 2050, 0), new Vec3(1000, 2110, 0) },
                new[] { new NavTri(0, 1, 2, 0, -1, -1, -1) },
                new Vec3(1000, 2050, 0), new Vec3(1080, 2110, 0), Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());
            var a5Box = new PlacedRef(new FormKey(BoxMod, 0x924), "PlacedObject", null, new Vec3(1000, 2050, 0), new Vec3(0, 0, 0), 1f, null, false, false, false,
                                      Primitive: new PlacedPrimitiveInfo("Box", new Vec3(80, 80, 160)), CollisionLayerIndex: 49);
            var (a5Cut, _) = BlockRoute.CutOf(new[] { a5Plaza, a5Ledge }, new[] { a5Box }, null, Top, false);
            var a5Post = BoxSoup(10, 10, 0, 100); var a5At = new Vec3(1000, 1900, 0);
            var a5Cols = BlockRoute.Columns(a5Post.Soup, a5At, new Vec3(0, 0, 0), 1f)!; var a5World = SpatialOverlap.ToWorld(a5Post.Model, a5At, new Vec3(0, 0, 0), 1f);
            var gA5 = Gate(a5Cut, a5Cols, a5World);
            var sA5 = BlockRoute.Step(a5Cut, "Static", a5Cols, a5World, Ladder, ix => NavGraph.Build(ix).Nodes);
            t.Check("BN-A5 a post in open ground near over-cut ground gives NoLine both ways for the same reason: one answer, NoLine with the note, through the loop's step",
                    gA5.G == RouteGate.Outcome.OverCut && sA5.Gate == RouteGate.Outcome.Measure && sA5.Cut is { } a5c && a5c.Verdict == RouteCutVerdict.NoLine
                    && a5c.Why.EndsWith(RouteGate.BothWaysNote, StringComparison.Ordinal),
                    $"gate {gA5.G}; step ({sA5.Gate}, {sA5.Why}, {sA5.Cut}); both ways: {Both(a5Cut, a5Cols, a5World)}");
            // BN-A4 (the reviewer's cell, its heights inside the probe range: up to 95 - 58.4 + 128): floor z 0, a balcony
            // z 100 over a crate z 0..95, low ground z -30 and a raised triangle z 150 over-cut by a box at its corner. On the
            // cut (150 removed) the storey is -30..100, middle 35, and the crate's cells take the floor at 0, so it touches
            // cells; on the whole navmesh the storey is -30..150, middle 60, they take the balcony, and nothing is touched. Asked on the whole navmesh alone, the gate said "never enters"
            NavmeshGeometry Quad(uint id, float x0, float y0, float x1, float y1, float z) => new(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), id),
                new[] { new Vec3(x0, y0, z), new Vec3(x1, y0, z), new Vec3(x1, y1, z), new Vec3(x0, y1, z) },
                new[] { new NavTri(0, 1, 2, 0, -1, -1, 1), new NavTri(0, 2, 3, 0, 0, -1, -1) },
                new Vec3(x0, y0, z), new Vec3(x1, y1, z), Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());
            var a4Raised = new NavmeshGeometry(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), 0x80C),
                new[] { new Vec3(100, 100, 150), new Vec3(250, 100, 150), new Vec3(100, 250, 150) },
                new[] { new NavTri(0, 1, 2, 0, -1, -1, -1) },
                new Vec3(100, 100, 150), new Vec3(250, 250, 150), Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());
            var a4Box = new PlacedRef(new FormKey(BoxMod, 0x925), "PlacedObject", null, new Vec3(100, 100, 150), new Vec3(0, 0, 0), 1f, null, false, false, false,
                                      Primitive: new PlacedPrimitiveInfo("Box", new Vec3(40, 40, 200)), CollisionLayerIndex: 49);
            var (a4Cut, _) = BlockRoute.CutOf(new[] { Quad(0x809, 0, 260, 600, 600, 0), Quad(0x80A, 280, 280, 360, 360, 100), Quad(0x80B, 400, 400, 500, 500, -30), a4Raised },
                                              new[] { a4Box }, null, Top, false);
            var a4Crate = BoxSoup(10, 10, 0, 95); var a4At = new Vec3(320, 320, 0);
            var a4Cols = BlockRoute.Columns(a4Crate.Soup, a4At, new Vec3(0, 0, 0), 1f)!; var a4World = SpatialOverlap.ToWorld(a4Crate.Model, a4At, new Vec3(0, 0, 0), 1f);
            var gA4 = Gate(a4Cut, a4Cols, a4World);
            var a4Whole = RouteConnectivity.Measure(a4Cut.Whole!.Value, a4Cols, a4World, RouteGate.RouteMargin, RouteGate.RouteStep, ActorBand.PhysicalStep, Top, Ladder);
            var a4AsCut = RouteConnectivity.Measure(a4Cut.Index, a4Cols, a4World, RouteGate.RouteMargin, RouteGate.RouteStep, ActorBand.PhysicalStep, Top, Ladder);
            // V1-4: through the loop's own step, not the gate alone: the crate is measured both ways (touched as cut, under
            // the balcony with the raised triangle kept), two answers, so Not tested with the over-cut sentence
            var sA4 = BlockRoute.Step(a4Cut, "Static", a4Cols, a4World, Ladder, ix => NavGraph.Build(ix).Nodes);
            t.Check("BN-A4 a crate the measurement on the cut touches is not 'never enters' though the whole navmesh's one storey puts it under a balcony: through the loop's step it is Not tested, over-cut (two answers)",
                    a4Cut.CutPerBox[0] > 0 && a4Whole.Judged && a4Whole.Storeys == 1 && a4Whole.Touched == 0 && a4AsCut.Touched > 0
                    && gA4.G == RouteGate.Outcome.OverCut
                    && sA4.Gate == RouteGate.Outcome.NotTested && sA4.Why == "SkyWright couldn't test this object reliably because the two navcut checks disagree, so check the path beside the box in game." && sA4.Facts is null,
                    $"cut {a4Cut.CutPerBox[0]}; crate {a4World.Min}..{a4World.Max}; whole judged {a4Whole.Judged} storeys {a4Whole.Storeys} touched {a4Whole.Touched}; as cut judged {a4AsCut.Judged} storeys {a4AsCut.Storeys} touched {a4AsCut.Touched}; gate {gA4}; step ({sA4.Gate}, {sA4.Why})");
            // BN-V1-1 (the reviewer's three heights, all inside the crate's probe range, which ends at 65 - 58.4 + 128 = 134.6):
            // a crate z 0..65 on a floor at z 0 under a balcony at z 70; elsewhere in its window ground at z 100, a triangle
            // at z -40 that a box at its corner over-cuts (removed by the cut, kept whole in the upper bound) and a triangle
            // at z 120 that one box holds whole (removed in both). The window is one storey each way: 0..100 as cut (middle
            // 50: the crate's cells take the balcony, nothing touched), -40..100 kept (middle 30: they take the floor,
            // touched), -40..120 whole (middle 40: the balcony again, nothing touched). Asked on the whole navmesh and the
            // cut, the gate said "never enters"; the crate stands in the band over the floor at 0, so it goes on to be
            // measured both ways, which gives two answers: Not tested, with the over-cut sentence
            NavmeshGeometry Tri(uint id, float x, float y, float leg, float z) => new(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), id),
                new[] { new Vec3(x, y, z), new Vec3(x + leg, y, z), new Vec3(x, y + leg, z) },
                new[] { new NavTri(0, 1, 2, 0, -1, -1, -1) },
                new Vec3(x, y, z), new Vec3(x + leg, y + leg, z), Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());
            PlacedRef BoxAt(uint id, float x, float y, float z, float ex, float ey, float ez) => new(new FormKey(BoxMod, id), "PlacedObject", null, new Vec3(x, y, z), new Vec3(0, 0, 0), 1f, null, false, false, false,
                Primitive: new PlacedPrimitiveInfo("Box", new Vec3(ex, ey, ez)), CollisionLayerIndex: 49);
            RouteFacts On(NavmeshIndex ground, MeshColumnIndex cols, Aabb w) =>
                RouteConnectivity.Measure(ground, cols, w, RouteGate.RouteMargin, RouteGate.RouteStep, ActorBand.PhysicalStep, Top, Ladder);
            string Said(RouteFacts f) => $"judged {f.Judged} storeys {f.Storeys} middle {f.StoreyZ:0.#} touched {f.Touched}";
            bool Removed(RouteGate.CellCut c, int nav, bool kept) => ((kept ? c.Kept!.Value : c.Index).NavAt(nav).Triangles[0].Flags & NavcutRule.Removed) != 0;
            var (v11Cut, _) = BlockRoute.CutOf(new[] { Quad(0x810, 0, 260, 600, 600, 0), Quad(0x811, 280, 280, 360, 360, 70), Quad(0x812, 300, 100, 400, 200, 100),
                                                       Tri(0x813, 100, 100, 150, -40), Tri(0x814, 440, 100, 80, 120) },
                                               new[] { BoxAt(0x926, 100, 100, -40, 40, 40, 200), BoxAt(0x927, 480, 140, 120, 120, 120, 200) }, null, Top, false);
            var v11Crate = BoxSoup(10, 10, 0, 65); var v11At = new Vec3(320, 320, 0);
            var v11Cols = BlockRoute.Columns(v11Crate.Soup, v11At, new Vec3(0, 0, 0), 1f)!; var v11World = SpatialOverlap.ToWorld(v11Crate.Model, v11At, new Vec3(0, 0, 0), 1f);
            var (v11AsCut, v11Kept, v11Whole) = (On(v11Cut.Index, v11Cols, v11World), On(v11Cut.Kept!.Value, v11Cols, v11World), On(v11Cut.Whole!.Value, v11Cols, v11World));
            // what the fixture builds: each box cuts its one triangle; the low one is over-cut and back in the kept ground,
            // the high one is held whole and gone from it; the three storey middles and what each measurement touches
            bool v11Built = v11Cut.CutPerBox[0] == 1 && v11Cut.CutPerBox[1] == 1
                && Removed(v11Cut, 3, false) && NavcutRule.OverCut(v11Cut.Index, 3, 0, v11Cut.Boxes, Top) && !Removed(v11Cut, 3, true)
                && Removed(v11Cut, 4, false) && !NavcutRule.OverCut(v11Cut.Index, 4, 0, v11Cut.Boxes, Top) && Removed(v11Cut, 4, true)
                && v11AsCut is { Judged: true, Storeys: 1, Touched: 0 } && MathF.Abs(v11AsCut.StoreyZ - 50f) < 0.01f
                && v11Kept is { Judged: true, Storeys: 1, Touched: > 0 } && MathF.Abs(v11Kept.StoreyZ - 30f) < 0.01f
                && v11Whole is { Judged: true, Storeys: 1, Touched: 0 } && MathF.Abs(v11Whole.StoreyZ - 40f) < 0.01f;
            var sV11 = BlockRoute.Step(v11Cut, "Static", v11Cols, v11World, Ladder, ix => NavGraph.Build(ix).Nodes);
            t.Check("BN-V1-1 a crate on a floor under a balcony, which only the measurement with the over-cut ground kept finds on ground, is not 'never enters': through the loop's step it is measured both ways and Not tested, over-cut (two answers)",
                    v11Built && sV11.Gate == RouteGate.Outcome.NotTested && sV11.Why == "SkyWright couldn't test this object reliably because the two navcut checks disagree, so check the path beside the box in game." && sV11.Facts is null,
                    $"boxes cut {v11Cut.CutPerBox[0]} and {v11Cut.CutPerBox[1]}; crate {v11World.Min}..{v11World.Max}; as cut {Said(v11AsCut)}; kept {Said(v11Kept)}; whole {Said(v11Whole)}; step ({sV11.Gate}, {sV11.Why})");
            // BN-V1-1b (the one-storey guard, gone): a rug 4 u high, under the step, 115 u from a navcut sphere the cut
            // leaves out, in a window with a second storey 200 u below. The old test said "never enters" only when the whole
            // navmesh judged ONE storey, so here it could not say and the rug was Not tested, the sphere named. The rug
            // stands in the band over no floor on either storey, so it never enters; a 100 u post in its place does stand
            // in the band and is still Not tested, the sphere named
            var (v11bCut, _) = BlockRoute.CutOf(new[] { big, Quad(0x815, 0, 0, 500, 500, -200) }, new[] { Primitive(0x928, "Sphere", 380, 265, 40, 49) }, null, Top, false);
            BlockRoute.StepResult StepNearSphere((TriangleSoup Soup, Aabb Model) o)
            {
                var at = new Vec3(265, 265, 0);
                return BlockRoute.Step(v11bCut, "Static", BlockRoute.Columns(o.Soup, at, new Vec3(0, 0, 0), 1f), SpatialOverlap.ToWorld(o.Model, at, new Vec3(0, 0, 0), 1f),
                                       Ladder, ix => NavGraph.Build(ix).Nodes);
            }
            var v11bRug = BoxSoup(10, 10, 0, 4);
            var v11bWhole = On(v11bCut.Whole!.Value, BlockRoute.Columns(v11bRug.Soup, new Vec3(265, 265, 0), new Vec3(0, 0, 0), 1f)!, SpatialOverlap.ToWorld(v11bRug.Model, new Vec3(265, 265, 0), new Vec3(0, 0, 0), 1f));
            var sV11bRug = StepNearSphere(v11bRug); var sV11bPost = StepNearSphere(BoxSoup(10, 10, 0, 100));
            const string SphereWhy = "a navcut sphere is nearby. SkyWright models only navcut boxes, so it could not test this object";
            t.Check("BN-V1-1b a rug under the step near a navcut sphere, in a window with two storeys, never enters (it stands in the band over no floor); a post in its place is Not tested, the sphere named; both through the loop's step",
                    v11bCut.Boxes.Count == 0 && v11bCut.NotModelled.Count == 1 && v11bWhole.Storeys == 2
                    && sV11bRug.Gate == RouteGate.Outcome.NeverEnters && sV11bRug.Why == "never enters an actor column over walkable ground"
                    && sV11bPost.Gate == RouteGate.Outcome.NotTested && sV11bPost.Why == SphereWhy,
                    $"boxes {v11bCut.Boxes.Count}, not modelled {v11bCut.NotModelled.Count}; whole {Said(v11bWhole)}; rug ({sV11bRug.Gate}, {sV11bRug.Why}); post ({sV11bPost.Gate}, {sV11bPost.Why})");
            // BN-V1-1c (all three grounds agree): BN-V1-1's crate, the over-cut triangle now at z 50 and no triangle at z 120,
            // so the storey is 0..100 with its middle at 50 as cut, kept and whole, and every measurement gives the crate's
            // cells the balcony. The crate still stands in the band over the floor at 0, so the gate does not call it "never
            // enters": it goes to the measurement, which says None both ways, one answer, noted
            var (v11cCut, _) = BlockRoute.CutOf(new[] { Quad(0x816, 0, 260, 600, 600, 0), Quad(0x817, 280, 280, 360, 360, 70), Quad(0x818, 300, 100, 400, 200, 100),
                                                        Tri(0x819, 100, 100, 150, 50) },
                                                new[] { BoxAt(0x929, 100, 100, 50, 40, 40, 200) }, null, Top, false);
            var (v11cAsCut, v11cKept, v11cWhole) = (On(v11cCut.Index, v11Cols, v11World), On(v11cCut.Kept!.Value, v11Cols, v11World), On(v11cCut.Whole!.Value, v11Cols, v11World));
            var sV11c = BlockRoute.Step(v11cCut, "Static", v11Cols, v11World, Ladder, ix => NavGraph.Build(ix).Nodes);
            t.Check("BN-V1-1c the same crate where the cut, the kept and the whole ground all put it under the balcony goes on to the measurement (it stands in the band over the floor) and gets None both ways, noted",
                    v11cCut.CutPerBox[0] == 1 && Removed(v11cCut, 3, false) && !Removed(v11cCut, 3, true)
                    && new[] { v11cAsCut, v11cKept, v11cWhole }.All(f => f is { Judged: true, Storeys: 1, Touched: 0 } && MathF.Abs(f.StoreyZ - 50f) < 0.01f)
                    && sV11c.Gate == RouteGate.Outcome.Measure && sV11c.Cut is { } v11cv && v11cv.Verdict == RouteCutVerdict.None
                    && v11cv.Why == "the object never enters an actor column over walkable ground (measured with the over-cut ground taken away and kept whole: the same answer)",
                    $"box cut {v11cCut.CutPerBox[0]}; as cut {Said(v11cAsCut)}; kept {Said(v11cKept)}; whole {Said(v11cWhole)}; step ({sV11c.Gate}, {sV11c.Why}, {sV11c.Cut})");
            // BN-RN0-2 (the gate's column is the step's): a cell cut at the controller's top under a nominal 138 (127.7), a
            // navcut sphere 115 u away, and a post z 115..125 on the floor at 0. The step measures the column 58.4..127.7,
            // which the post enters; the gate asks the same column, so the post is not dismissed: Not tested, the sphere
            // named. Asked at 112 (a column 58.4..112) the gate would call it "never enters"
            var (rn2Cut, _) = BlockRoute.CutOf(new[] { big }, new[] { Primitive(0x92A, "Sphere", 380, 265, 40, 49) }, null, 138f, true);
            var rn2Post = BoxSoup(10, 10, 115, 125); var rn2At = new Vec3(265, 265, 0);
            var rn2World = SpatialOverlap.ToWorld(rn2Post.Model, rn2At, new Vec3(0, 0, 0), 1f);
            var sRn2 = BlockRoute.Step(rn2Cut, "Static", BlockRoute.Columns(rn2Post.Soup, rn2At, new Vec3(0, 0, 0), 1f), rn2World, Ladder, ix => NavGraph.Build(ix).Nodes);
            t.Check("BN-RN0-2 a post in the band only between 112 and the top the cell was cut with (127.7), near a navcut sphere, is not dismissed: the gate asks the column the step measures; Not tested, the sphere named",
                    MathF.Abs(rn2Cut.Top - 127.7f) < 0.01f && rn2Cut.NotModelled.Count == 1 && rn2World.Min.Z == 115f && rn2World.Max.Z == 125f
                    && sRn2.Gate == RouteGate.Outcome.NotTested && sRn2.Why == SphereWhy,
                    $"cut top {rn2Cut.Top}; post {rn2World.Min}..{rn2World.Max}; step ({sRn2.Gate}, {sRn2.Why})");
            // BN-RN0-5 (the gate's floor is the step's): the navmesh at 0, the physical floor read 20 u above it, the cell cut
            // at 112, the same sphere, and the post z 115..125. Over the floor at 20 the column is 78.4..132, which the post
            // enters; over the navmesh it is 58.4..112, which it does not. The gate reads the step's floor, so the post is
            // not dismissed: Not tested, the sphere named. The floor is asked for once, by the gate
            var (rn5Cut, _) = BlockRoute.CutOf(new[] { big }, new[] { Primitive(0x92B, "Sphere", 380, 265, 40, 49) }, null, Top, false);
            int rn5FloorsMade = 0, rn5Reads = 0;
            var sRn5 = BlockRoute.Step(rn5Cut, "Static", BlockRoute.Columns(rn2Post.Soup, rn2At, new Vec3(0, 0, 0), 1f), rn2World, Ladder, ix => NavGraph.Build(ix).Nodes,
                                       () => { rn5FloorsMade++; return (x, y, z) => { rn5Reads++; return z + 20f; }; });
            var sRn5NoFloor = BlockRoute.Step(rn5Cut, "Static", BlockRoute.Columns(rn2Post.Soup, rn2At, new Vec3(0, 0, 0), 1f), rn2World, Ladder, ix => NavGraph.Build(ix).Nodes);
            t.Check("BN-RN0-5 a post in the band only over the physical floor (20 u above the navmesh), near a navcut sphere, is not dismissed: the gate reads the step's own floor; Not tested, the sphere named. With no floor read it never enters",
                    rn5Cut.Top == Top && rn5FloorsMade == 1 && rn5Reads > 0
                    && sRn5.Gate == RouteGate.Outcome.NotTested && sRn5.Why == SphereWhy
                    && sRn5NoFloor.Gate == RouteGate.Outcome.NeverEnters && sRn5NoFloor.Why == RouteGate.NeverEntersWhy,
                    $"cut top {rn5Cut.Top}; floor delegates made {rn5FloorsMade}, floor reads {rn5Reads}; step ({sRn5.Gate}, {sRn5.Why}); with no floor ({sRn5NoFloor.Gate}, {sRn5NoFloor.Why})");
            // BN-RN0-6 (no whole navmesh is no licence): R110's rug on the corner cell, whose cut is given no whole navmesh.
            // The gate cannot ask, so it does not dismiss: the over-cut fallback stands (the cut built by CellCut.Of always
            // has one, where the rug never enters: BN-R110)
            var gRugNoWhole = Gate(bigCell with { Whole = null }, rug.Columns, rug.World);
            t.Check("BN-RN0-6 with no whole navmesh to ask, the gate does not say 'never enters': R110's rug takes the over-cut fallback",
                    gRug.G == RouteGate.Outcome.NeverEnters && gRugNoWhole.G == RouteGate.Outcome.OverCut && gRugNoWhole.Why == NavcutRule.OverCutWhy,
                    $"with the whole navmesh {gRug}; without {gRugNoWhole}");
            // BN-A3 (the reviewer's triangle): (0,0), (900,0), (0,900), one box over y -10..130 and one over y 190..900, both
            // across its width. Each of the seven pulled samples is held by one box or the other, so it was "not over-cut",
            // removed in both measurements, though the y 130..190 strip between the boxes is walkable in game. A 60 u corridor
            // of kept ground (x -300..0, y 130..190) leads into the strip, and a post across it has its way on through the
            // strip only in the upper bound: no single box holds the whole triangle, so it is over-cut, kept whole in the upper
            // bound, and the post gets two answers
            var a3Tri = new NavmeshGeometry(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), 0x80D),
                new[] { new Vec3(0, 0, 0), new Vec3(900, 0, 0), new Vec3(0, 900, 0) },
                new[] { new NavTri(0, 1, 2, 0, -1, -1, -1) },
                new Vec3(0, 0, 0), new Vec3(900, 900, 0), Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());
            var a3Cell = RouteGate.CellCut.Of(new[] { Quad(0x80E, -300, 130, 0, 190, 0), a3Tri },
                                              new[] { Solid(450, 60, 460, 70, 200), Solid(450, 545, 460, 355, 200) }, none, Top, false);
            var a3Post = BoxSoup(10, 30, 0, 100); var a3At = new Vec3(-100, 160, 0);
            var a3Cols = BlockRoute.Columns(a3Post.Soup, a3At, new Vec3(0, 0, 0), 1f)!; var a3World = SpatialOverlap.ToWorld(a3Post.Model, a3At, new Vec3(0, 0, 0), 1f);
            var gA3 = Gate(a3Cell, a3Cols, a3World);
            var sA3 = BlockRoute.Step(a3Cell, "Static", a3Cols, a3World, Ladder, ix => NavGraph.Build(ix).Nodes);
            bool a3Removed = a3Cell.RemovedByCut(1, 0), a3KeptWhole = (a3Cell.Kept!.Value.NavAt(1).Triangles[0].Flags & NavcutRule.Removed) == 0;
            t.Check("BN-A3 a triangle two boxes hold between them, with a walkable strip in the gap, is over-cut and kept whole in the upper bound; a post whose way on runs through the strip gets two answers",
                    a3Removed && NavcutRule.OverCut(a3Cell.Index, 1, 0, a3Cell.Boxes, Top) && a3KeptWhole
                    && gA3.G == RouteGate.Outcome.OverCut && sA3.Gate == RouteGate.Outcome.NotTested && sA3.Why == NavcutRule.OverCutWhy,
                    $"removed {a3Removed}, kept whole {a3KeptWhole}; gate {gA3}; step ({sA3.Gate}, {sA3.Why}, {sA3.Cut}); both ways: {Both(a3Cell, a3Cols, a3World)}");
            // BN-R41c: R41's post on T1 at (400, 400), with T0 over-cut in its window: whether T0 is walkable moves the path line
            // and with it the class (Clipped on the as-cut line, NoLine kept whole; A-6: not the same class on two lines, which
            // BN-R41d asks of Agree directly)
            var pathPost = BoxSoup(10, 10, 0, 100); var pathAt = new Vec3(400, 400, 0);
            var pathCols = BlockRoute.Columns(pathPost.Soup, pathAt, new Vec3(0, 0, 0), 1f)!; var pathWorld = SpatialOverlap.ToWorld(pathPost.Model, pathAt, new Vec3(0, 0, 0), 1f);
            var sPath = StepOn(400, 400, pathPost);
            t.Check("BN-R41c an object whose two measurements give two different classes (the over-cut triangle moves its path line) is not tested, over-cut",
                    sPath.Gate == RouteGate.Outcome.NotTested && sPath.Why == NavcutRule.OverCutWhy,
                    $"step ({sPath.Gate}, {sPath.Why}); both ways: {Both(cornerCut, pathCols, pathWorld)}");
            // BN-A10: each ground's path graph is built once per cell: asked twice it is the same graph; the kept ground's and
            // the cut's are their own; and the over-cut step above (BN-R41c) measured with them
            var gKept1 = cornerCut.GraphOf(cornerCut.Kept!.Value); var gKept2 = cornerCut.GraphOf(cornerCut.Kept!.Value);
            var gCut = cornerCut.GraphOf(cornerCut.Index);
            t.Check("BN-A10 a cell's path graphs are built once: the kept ground's graph asked twice is one graph, the cut's is another",
                    ReferenceEquals(gKept1, gKept2) && !ReferenceEquals(gKept1, gCut) && gKept1.Count > 0 && gCut.Count > 0,
                    $"kept {gKept1.Count} nodes, same {ReferenceEquals(gKept1, gKept2)}; cut {gCut.Count} nodes");
            // BN-R114: blockprobe's own unread shapes take the gate's route through the loop's step, with no columns: on a cell
            // no box cuts, a model too large to read is not tested with its own reason, and as a Door it is set aside; in the
            // fence's place on T0, which the corner box removed, the stand comes first (Unreadable, as BN-R76). The labels: unparsed and collision
            // unread are the unread reason, too large its own, a file not found none (its old row stays)
            var (plainCut, _) = BlockRoute.CutOf(new[] { corridor }, Array.Empty<PlacedRef>(), null, Top, false);
            var largeWorld = new Aabb(new Vec3(-30, -13, 0), new Vec3(30, 147, 100), false);
            var uLarge = BlockRoute.Step(plainCut, "Static", null, largeWorld, Ladder, ix => NavGraph.Build(ix).Nodes, unreadWhy: RouteGate.UnreadWhy(RouteGate.Oversized));
            var uDoor = BlockRoute.Step(plainCut, "Door", null, largeWorld, Ladder, ix => NavGraph.Build(ix).Nodes, unreadWhy: RouteGate.UnreadWhy(RouteGate.Oversized));
            var uNear = BlockRoute.Step(cornerCut, "Static", null, fence.World, Ladder, ix => NavGraph.Build(ix).Nodes,
                                        unreadWhy: RouteGate.UnreadWhy(RouteGate.Unreadable));
            t.Check("BN-R114 the loop's step takes an unread model to the gate: too large, not tested with its own reason (key ShapeTooLarge); as a Door, set aside; near the cut, its stand first; the labels map to their reasons, a missing file to its own (A-8, key ModelNotFound)",
                    uLarge.Gate == RouteGate.Outcome.NotTested && uLarge.Why == NavcutRule.ShapeTooLargeWhy && NavcutRule.CoverageKey(uLarge.Why) == "ShapeTooLarge"
                    && uDoor.Gate == RouteGate.Outcome.Door
                    && uNear.Gate == RouteGate.Outcome.NotTested && uNear.Stand == NavcutRule.CutStand.Unreadable && uNear.Why == NavcutRule.UnreadableWhy
                    && RouteGate.UnreadWhy(RouteGate.Unreadable) == NavcutRule.ShapeUnreadWhy && RouteGate.UnreadWhy(RouteGate.CollisionUnread) == NavcutRule.ShapeUnreadWhy
                    && RouteGate.UnreadWhy(RouteGate.Oversized) == NavcutRule.ShapeTooLargeWhy && RouteGate.UnreadWhy(RouteGate.Unresolved) == NavcutRule.ModelNotFoundWhy && NavcutRule.CoverageKey(NavcutRule.ModelNotFoundWhy) == "ModelNotFound",
                    $"large ({uLarge.Gate}, {uLarge.Why}); door ({uDoor.Gate}); near ({uNear.Gate}, {uNear.Stand}, {uNear.Why})");
            // BN-R41d: the agreement rule both steps call (RouteGate.Agree): one verdict on two path lines 2 u apart is two
            // answers; one verdict on one line is one; NoLine is never one answer
            var lineA = RouteLine.None(LineStatus.NotAsked, "", 2, 22f) with { Points = new[] { new Vector2(0, 0), new Vector2(300, 0) } };
            var lineB = lineA with { Points = new[] { new Vector2(0, 2), new Vector2(300, 2) } };
            var openA = RouteLine.None(LineStatus.OpenGround, "", 0, 22f); var deadA = RouteLine.None(LineStatus.DeadEnd, "", 1, 22f);
            t.Check("BN-R41d agreement is the same verdict on the same path line: Blocked on lines 2 u apart disagree, Blocked on one line agree; A-5: NoLine for one reason agrees, for two does not; Unjudgeable both ways agrees",
                    !RouteGate.Agree(RouteCutVerdict.Blocked, lineA, RouteCutVerdict.Blocked, lineB) && RouteGate.Agree(RouteCutVerdict.Blocked, lineA, RouteCutVerdict.Blocked, lineA)
                    && RouteGate.Agree(RouteCutVerdict.NoLine, openA, RouteCutVerdict.NoLine, openA) && !RouteGate.Agree(RouteCutVerdict.NoLine, openA, RouteCutVerdict.NoLine, deadA)
                    && RouteGate.Agree(RouteCutVerdict.Unjudgeable, null, RouteCutVerdict.Unjudgeable, null)
                    && !RouteGate.Agree(RouteCutVerdict.NoLine, openA, RouteCutVerdict.Unjudgeable, null), "");
            // BN-R40: a wall of vertical faces only (no cap, so no surface span) is placed by its faces in the actor band: in the
            // fence's place on T0 it stands Beside, under the box it stands Under (the old rule read no column and said None for
            // both). With its shape unread (no columns) over the ground the cut removed it is Unreadable, never None; over
            // kept ground only, None.
            var sheet = Plane(380, 20, 380, 100, 100);
            var sheetUnder = Plane(5, 15, 25, 15, 100);
            var unreadT0 = NavcutRule.Stand(bigHoled, RemovedByCut, null, fence.World, new[] { cornerBox }, ActorBand.StepHeight, Top, 12f);
            var unreadT1 = NavcutRule.Stand(bigHoled, RemovedByCut, null, onT1.World, new[] { cornerBox }, ActorBand.StepHeight, Top, 12f);
            t.Check("BN-R40 a wall of vertical faces only stands Beside in the fence's place and Under beneath the box; with its shape unread it is Unreadable over the cut ground and None over kept ground",
                    Stand(sheet) == NavcutRule.CutStand.Beside && Stand(sheetUnder) == NavcutRule.CutStand.Under
                    && unreadT0 == NavcutRule.CutStand.Unreadable && unreadT1 == NavcutRule.CutStand.None
                    && NavcutRule.UnreadableWhy == "SkyWright could not read the object's shape to tell whether it stands under the navcut box, so it was not tested"
                    && NavcutRule.NotTested(unreadT0) == NavcutRule.UnreadableWhy && NavcutRule.CoverageKey(NavcutRule.UnreadableWhy) == "NavcutUnreadable",
                    $"sheet {Stand(sheet)}, sheet under the box {Stand(sheetUnder)}; unread over T0 {unreadT0}, over T1 {unreadT1}");
            // BN-R40b: a second storey over T0 at 150 u (kept: the box reaches 129 u) listed first; a 300 u fence in the fence's
            // place reaches into the band over both storeys. Every ground under a column is asked, so the removed lower storey
            // makes it Beside (the old rule took the first triangle in query order, the kept upper one, and said None).
            var storeyUp = new NavmeshGeometry(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), 0x802),
                new[] { new Vec3(0, 0, 150), new Vec3(500, 0, 150), new Vec3(0, 500, 150) },
                new[] { new NavTri(0, 1, 2, 0, -1, -1, -1) },
                new Vec3(0, 0, 150), new Vec3(500, 500, 150), Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());
            var storeys = new[] { storeyUp, big };
            var (twoCut, _, _) = NavcutRule.Cut(storeys, new[] { cornerBox }, ActorBand.StepHeight, Top, 12f);
            var two = NavmeshIndex.Build(twoCut.ToList(), out _);
            bool TwoRemoved(int n, int ti) => (two.NavAt(n).Triangles[ti].Flags & NavcutRule.Removed) != 0 && (storeys[n].Triangles[ti].Flags & NavcutRule.Removed) == 0;
            var tallFence = Solid(380, 60, 5, 40, 300);
            var tallStand = NavcutRule.Stand(two, TwoRemoved, tallFence.Columns, tallFence.World, new[] { cornerBox }, ActorBand.StepHeight, Top, 12f);
            var firstAt = two.Query(SpatialOverlap.GrowDown(tallFence.World, Top)).Select(q => q.NavIndex).FirstOrDefault(-1);
            t.Check("BN-R40b a 300 u fence over two storeys (the upper kept and listed first, the lower taken out whole by the cut) stands Beside",
                    (twoCut[0].Triangles[0].Flags & NavcutRule.Removed) == 0 && (twoCut[1].Triangles[0].Flags & NavcutRule.Removed) != 0
                    && tallStand == NavcutRule.CutStand.Beside,
                    $"storeyUp cut {(twoCut[0].Triangles[0].Flags & NavcutRule.Removed) != 0}, lower T0 cut {(twoCut[1].Triangles[0].Flags & NavcutRule.Removed) != 0}; the query lists navmesh {firstAt} first; stands {tallStand}");
            // BN-R43: a navcut sphere (not a box, so the cut leaves it out) 140 u from the fence; the fence's route window (256 u)
            // meets its reach, so the gate says it is not tested, with the sphere named; a wall across the corridor at x -500 goes on
            var navSphere = Primitive(0x921, "Sphere", 380, 200, 40, 49);
            var left = NavcutRule.NotModelled(new[] { Box(0x920, -40, -40, 80, 49), navSphere });
            var sphereCell = RouteGate.CellCut.Of(new[] { big }, Array.Empty<(MeshColumnIndex, Aabb)>(), left, Top, false);
            var corridorSphere = RouteGate.CellCut.Of(new[] { corridor }, Array.Empty<(MeshColumnIndex, Aabb)>(), left, Top, false);
            var far = Solid(-500, 67, 30, 80, 100);   // a wall across the corridor at x -530..-470
            var gNearSphere = Gate(sphereCell, fence.Columns, fence.World);
            var gAway = Gate(corridorSphere, far.Columns, far.World);
            t.Check("BN-R43 a navcut sphere the cut leaves out lies within the fence's route window: the gate says it is not tested, naming the sphere, counted as NavcutNotModelled; a wall across the corridor 850 u away is measured",
                    left.Count == 1 && left[0].Ref.FormKey == navSphere.FormKey
                    && gNearSphere.G == RouteGate.Outcome.NotTested && gNearSphere.Why == "a navcut sphere is nearby. SkyWright models only navcut boxes, so it could not test this object"
                    && NavcutRule.CoverageKey(gNearSphere.Why) == "NavcutNotModelled" && gAway.G == RouteGate.Outcome.Measure,
                    $"left out {left.Count}; near {gNearSphere} ({NavcutRule.CoverageKey(gNearSphere.Why)}); away {gAway}");
            // BN-B25: a wall across T0's long edge (x + y = 500) stands partly on T0, which the cut took out whole beside the box,
            // and partly on the kept T1: it meets walkable ground, so the old gate (only an object meeting none) sent it to the
            // route rule on a path missing the over-cut part; it now stands Beside, not tested
            var wall = Solid(250, 250, 10, 60, 100);
            var wallOld = Judge(bigHoled, wall.Columns, wall.World);
            int wallX = Crossings(bigHoled, wall.Columns, wall.World);
            t.Check("BN-B25 a wall partly on the triangle the cut took out whole beside the box and partly on kept ground meets walkable ground (the old gate sent it to the route rule), and now stands Beside: not tested",
                    wallX > 0 && Stand(wall) == NavcutRule.CutStand.Beside,
                    $"crossings on the cut navmesh {wallX}, stands {Stand(wall)}; the route rule on the cut navmesh said {wallOld} (the verdict the old gate would have listed)");
        }

        // BN-B26: where an object stands is read from its own columns (NavcutRule.Stand), never from its centre. On the corridor
        // the box covers X -80..80 and the cut takes out exactly the triangles under it.
        {
            bool CutOnly(int n, int ti) => (holed.NavAt(n).Triangles[ti].Flags & NavcutRule.Removed) != 0 && (corridor.Triangles[ti].Flags & NavcutRule.Removed) == 0;
            NavcutRule.CutStand Stand((MeshColumnIndex Columns, Aabb World) o) =>
                NavcutRule.Stand(holed, CutOnly, o.Columns, o.World, new[] { box }, ActorBand.StepHeight, Top, 12f);
            var plank = Solid(70, 67, 110, 5, 100);          // X -40..180: its centre (X 70) is inside the box, most of it beside
            var deep = Post(0, 67);                          // wholly inside the box
            t.Check("BN-B26 a plank whose centre is inside the box but most of it beside stands Straddles (by its columns, never its centre: the old rule said Under); a post wholly inside stands Under",
                    Stand(plank) == NavcutRule.CutStand.Straddles && Stand(deep) == NavcutRule.CutStand.Under,
                    $"plank {Stand(plank)}, post inside {Stand(deep)}");
            // BN-B25b: a box of half extent 60 ends mid-square, so the cut takes the square X 40..80 out whole; a wall at X 62..110
            // stands partly on that over-cut ground and partly on kept ground. The old gate sent it to the route rule on the cut
            // corridor, which reads the over-cut square as a hole beside it; it now stands Beside, not tested.
            var mid = NavcutRule.Box(Box(0x930, 0, 67, 60, 49))!.Value;
            var (midCut, _, _) = NavcutRule.Cut(new[] { corridor }, new[] { mid }, ActorBand.StepHeight, Top, 12f);
            var midHoled = NavmeshIndex.Build(midCut.ToList(), out _);
            bool MidOnly(int n, int ti) => (midHoled.NavAt(n).Triangles[ti].Flags & NavcutRule.Removed) != 0 && (corridor.Triangles[ti].Flags & NavcutRule.Removed) == 0;
            var midWall = Solid(86, 67, 24, 30, 100);
            var midOld = Judge(midHoled, midWall.Columns, midWall.World);
            var midStand = NavcutRule.Stand(midHoled, MidOnly, midWall.Columns, midWall.World, new[] { mid }, ActorBand.StepHeight, Top, 12f);
            int midX = Crossings(midHoled, midWall.Columns, midWall.World);
            t.Check("BN-B25b a wall partly on a square the cut took out whole beside a box that ends mid-square, and partly on kept ground: the old gate's route verdict on the cut corridor was NoLine or Blocked; it now stands Beside, not tested",
                    midX > 0 && midOld is RouteCutVerdict.NoLine or RouteCutVerdict.Blocked && midStand == NavcutRule.CutStand.Beside,
                    $"crossings {midX}; the old gate's route verdict {midOld}; stands {midStand}");
        }

        // BN-B29: a box reaching into several target cells is counted once, by what it did anywhere, and the triangles it
        // removed are summed over every cell. B1 is over no walkable ground in cell B and cuts 3 in A and 2 in C (noted in that
        // order); B2 stands in a cell with no navmesh and over no walkable ground in another; B3 only in cells with no navmesh.
        {
            var tally = new NavcutTally();
            FormKey b1 = new(BoxMod, 0x940), b2 = new(BoxMod, 0x941), b3 = new(BoxMod, 0x942);
            tally.Note("B", b1, NavcutTally.Outcome.NoCross); tally.Note("A", b1, NavcutTally.Outcome.Cut, 3); tally.Note("C", b1, NavcutTally.Outcome.Cut, 2);
            tally.Note("A", b2, NavcutTally.Outcome.NoNavmesh); tally.Note("B", b2, NavcutTally.Outcome.NoCross);
            tally.Note("A", b3, NavcutTally.Outcome.NoNavmesh); tally.Note("B", b3, NavcutTally.Outcome.NoNavmesh);
            int nCut = tally.Count(NavcutTally.Outcome.Cut), noCross = tally.Count(NavcutTally.Outcome.NoCross), noNav = tally.Count(NavcutTally.Outcome.NoNavmesh);
            t.Check("BN-B29 each navcut box is counted once, by what it did in any cell (1 cut, 1 over no walkable ground, 1 only where there is no navmesh), and its triangles are summed over every cell it cut (5)",
                    tally.Boxes == 3 && nCut == 1 && noCross == 1 && noNav == 1 && nCut + noCross + noNav == tally.Boxes && tally.TrianglesRemoved == 5 && tally.Cuts().Count == 2,
                    $"boxes {tally.Boxes}: cut {nCut}, no cross {noCross}, no navmesh {noNav}; triangles {tally.TrianglesRemoved} in {tally.Cuts().Count} cell(s)");
        }

        // BN-D1: the drawn test path lies on the navmesh (RouteDrape). The corridor tilted to z = x / 4 (the bottom edge) and
        // z = x / 4 + 20 (the top edge), so each triangle has its own slope; a line from (-100, 30) to (100, 100) is laid on it.
        var slope = corridor with { Vertices = corridor.Vertices.Select(p => new Vec3(p.X, p.Y, p.X / 4f + (p.Y > 67 ? 20f : 0f))).ToList() };
        var sIndex = NavmeshIndex.Build(new[] { slope }, out _);
        var draped = RouteDrape.OnGround(sIndex, new[] { new Vector2(-100, 30), new Vector2(100, 100) }, 0f);
        float Truth(Vector2 xy)   // the plane of the triangle holding xy, worked out from the corridor's own layout
        {
            int i = (int)MathF.Floor((xy.X + 600) / Width); float x0 = -600 + i * Width;
            var b0 = new Vector3(x0, 3, x0 / 4f); var b1 = new Vector3(x0 + Width, 3, (x0 + Width) / 4f); var t1 = new Vector3(x0 + Width, 131, (x0 + Width) / 4f + 20); var t0 = new Vector3(x0, 131, x0 / 4f + 20);
            bool lower = (xy.Y - 3) * Width <= (xy.X - x0) * 128;   // below the diagonal b0 -> t1: T0 (b0, b1, t1), else T1 (b0, t1, t0)
            var (a, b, c) = lower ? (b0, b1, t1) : (b0, t1, t0);
            var n = Vector3.Cross(b - a, c - a);
            return a.Z - (n.X * (xy.X - a.X) + n.Y * (xy.Y - a.Y)) / n.Z;
        }
        float worst = draped.Count == 0 ? float.NaN : draped.Max(p => MathF.Abs(p.Z - Truth(new Vector2(p.X, p.Y))));
        // BN-D2: the line keeps to its own floor. The flat corridor with squares X 0..80 missing (a gap), and the same corridor
        // 200 u above: points over the gap take the lower floor's height between its grounded neighbours, never the floor above.
        var lower = corridor with { Triangles = corridor.Triangles.Where((_, i) => i < 30 || i > 33).ToList() };
        var upper = corridor with { FormKey = new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), 0x801), Vertices = corridor.Vertices.Select(p => new Vec3(p.X, p.Y, 200)).ToList() };
        var twoFloors = RouteDrape.OnGround(NavmeshIndex.Build(new[] { lower, upper }, out _), new[] { new Vector2(-200, 67), new Vector2(200, 67) }, 0f);
        float high = twoFloors.Count == 0 ? float.NaN : twoFloors.Max(p => MathF.Abs(p.Z));
        t.Check("BN-D2 the drawn test path keeps to its own floor across a gap, never taking the height of the floor 200 u above",
                twoFloors.Count > 2 && high < 0.05f, $"{twoFloors.Count} points, highest {high:0.0} u");

        // BN-D3 (B16): a 200 u gap with only the floor above past it. The lower floor stops at x 0 and comes back at x 400; the
        // floor 200 u above runs the whole way. The line from x -200 to 500 must not climb to the floor above across the gap
        // and stay there: past the gap it takes nothing until the lower floor comes back, and every point stays at 0.
        var lowerStops = corridor with { Triangles = corridor.Triangles.Where((_, i) => i < 30 || i >= 50).ToList() };   // squares x 0..400 gone
        var hop = RouteDrape.OnGround(NavmeshIndex.Build(new[] { lowerStops, upper }, out _), new[] { new Vector2(-200, 67), new Vector2(500, 67) }, 0f);
        float hopHigh = hop.Count == 0 ? float.NaN : hop.Max(p => MathF.Abs(p.Z));
        // the lower floor never comes back (x 0 on): past its edge only the floor above lies under the line, so that end is
        // left out and the line says so, ending at the lower floor's edge, never on the floor above nor drawn at a guessed height
        var stopsFor = corridor with { Triangles = corridor.Triangles.Where((_, i) => i < 30).ToList() };
        var hop200 = RouteDrape.OnGround(NavmeshIndex.Build(new[] { stopsFor, upper }, out _), new[] { new Vector2(-200, 67), new Vector2(400, 67) }, 0f);
        float narrowHigh = hop200.Count == 0 ? float.NaN : hop200.Max(p => MathF.Abs(p.Z)), narrowEnd = hop200.Count == 0 ? float.NaN : hop200[^1].X;
        t.Check("BN-D3 across a 400 u gap with the floor 200 u above under it, the drawn test path never changes floor; where only the floor above lies under its end, that end is left out and said",
                hop.Count > 2 && hopHigh < 0.05f && !hop.Partly && hop200.Count > 2 && narrowHigh < 0.05f && hop200.Partly && MathF.Abs(narrowEnd) < 0.5f,
                $"{hop.Count} points, highest {hopHigh:0.0} u, partly {hop.Partly}; over the floor above to the end: {hop200.Count} points, highest {narrowHigh:0.0} u, ends at x {narrowEnd:0.0}, partly {hop200.Partly}");

        // BN-D6 (B16): a long stair ramp still rises more than a storey's tolerance from one point to the next. One 600 x 200 u
        // square rising 300 u along X (two triangles, as stair navmesh is laid): the line along it ends 295 u up, on the ramp.
        var rampNav = new NavmeshGeometry(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), 0x802),
            new[] { new Vec3(0, 0, 0), new Vec3(600, 0, 300), new Vec3(600, 200, 300), new Vec3(0, 200, 0) },
            new[] { new NavTri(0, 1, 2, 0, -1, -1, 1), new NavTri(0, 2, 3, 0, 0, -1, -1) },
            new Vec3(0, 0, 0), new Vec3(600, 200, 300), Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());
        var up = RouteDrape.OnGround(NavmeshIndex.Build(new[] { rampNav }, out _), new[] { new Vector2(10, 100), new Vector2(590, 100) }, 0f);
        float rampWorst = up.Count == 0 ? float.NaN : up.Max(p => MathF.Abs(p.Z - p.X / 2f));
        t.Check("BN-D6 along one long stair ramp the drawn test path keeps rising with the ground, more than a storey's tolerance between two points",
                up.Count == 3 && rampWorst < 0.05f && up[^1].Z > 290f, $"{up.Count} points, last at {(up.Count > 0 ? up[^1].Z : float.NaN):0.0} u, worst height error {rampWorst:0.000} u");

        // BN-D7 (B16): the line's start lies on ground outside the storey's tolerance (the ramp's foot, 245 u under a storey
        // at 250): the line anchors where it first meets ground near the storey (the ramp's middle) and walks back to its
        // start on the ramp, never drawing the start flat at the anchor's height nor leaving it out.
        var back = RouteDrape.OnGround(NavmeshIndex.Build(new[] { rampNav }, out _), new[] { new Vector2(10, 100), new Vector2(590, 100) }, 250f);
        float backWorst = back.Count == 0 ? float.NaN : back.Max(p => MathF.Abs(p.Z - p.X / 2f));
        t.Check("BN-D7 a test path whose start lies below the storey's tolerance is laid back to its start on the ground",
                back.Count == 3 && backWorst < 0.05f && !back.Partly && back[0].Z < 10f, $"{back.Count} points, first at {(back.Count > 0 ? back[0].Z : float.NaN):0.0} u, worst height error {backWorst:0.000} u, partly {back.Partly}");

        // BN-D4 (B16): a removed triangle (a navcut box cut it, or the record deletes it) is not ground. Squares x 0..80 raised
        // to 30 u and marked removed: the line takes the height between the kept squares beside them (0), never 30.
        var raised = corridor with
        {
            Vertices = corridor.Vertices.Select(p => p.X is > 0 and < 80 ? new Vec3(p.X, p.Y, 30) : p).ToList(),
            Triangles = corridor.Triangles.Select((tr, i) => i is >= 30 and <= 33 ? tr with { Flags = tr.Flags | NavcutRule.Removed } : tr).ToList(),
        };
        var overRemoved = RouteDrape.OnGround(NavmeshIndex.Build(new[] { raised }, out _), new[] { new Vector2(-100, 67), new Vector2(200, 67) }, 0f);
        float removedHigh = overRemoved.Count == 0 ? float.NaN : overRemoved.Max(p => MathF.Abs(p.Z));
        t.Check("BN-D4 the drawn test path takes no height from a removed triangle",
                overRemoved.Count > 2 && removedHigh < 0.05f, $"{overRemoved.Count} points, highest {removedHigh:0.0} u");

        // BN-D5 (B16): a line over no walkable ground at all is not drawn, and the row says why instead of drawing it flat at the
        // storey's height. The line runs beside the corridor (y 300); the row the rows file writes for it has no Route and the
        // note; a row whose line does lie on the ground has its Route and no note.
        var nowhere = RouteDrape.OnGround(sIndex, new[] { new Vector2(-100, 300), new Vector2(100, 300) }, 0f);
        var lineOf = RouteLine.None(LineStatus.Line, "", 2, 20f) with { Points = new[] { new Vector2(-100, 300), new Vector2(100, 300) } };
        var noGroundRow = RouteCutRows.Of(RouteCutVerdict.Blocked, "Cell", null, new FormKey(BoxMod, 0x950), new List<string>(), 1, lineOf, "why", false, null, 0f, nowhere);
        var groundRow = RouteCutRows.Of(RouteCutVerdict.Blocked, "Cell", null, new FormKey(BoxMod, 0x951), new List<string>(), 1, lineOf, "why", false, null, 0f, draped);
        var partRow = RouteCutRows.Of(RouteCutVerdict.Blocked, "Cell", null, new FormKey(BoxMod, 0x952), new List<string>(), 1, lineOf, "why", false, null, 0f, hop200);
        t.Check("BN-D5 a test path over no walkable ground is not drawn flat: no points, the row has no line and says why; a grounded one keeps its line; one left out in part says so",
                nowhere.Count == 0 && noGroundRow.Route is null && noGroundRow.RouteNote == RouteDrape.NotDrawn
                && groundRow.Route is { Count: >= 2 } && groundRow.RouteNote is null
                && partRow.Route is { Count: >= 2 } && partRow.RouteNote == RouteDrape.PartlyDrawn,
                $"{nowhere.Count} points; row line {(noGroundRow.Route is null ? "none" : noGroundRow.Route.Count + " points")}, note '{noGroundRow.RouteNote}'; grounded row line {groundRow.Route?.Count}, note '{groundRow.RouteNote}'");

        // BN-D8 (C5): the place the check found the path closed, on the drawn path. The sloped line from (-100, 30) to (100, 100)
        // cut from 50 to 120 u along it: the row's Closed runs from the point 50 u along to the point 120 u along, each on the
        // ground (the slope's own height), with every drawn point between; on the line left out past x 0 (hop200, from x -200),
        // a cut from 150 to 300 u is clipped at the drawn end (x 0), and one wholly past it (250 to 300) gives none.
        var slopePts = new[] { new Vector2(-100, 30), new Vector2(100, 100) };
        var dir = Vector2.Normalize(slopePts[1] - slopePts[0]);
        var cutLine = RouteLine.None(LineStatus.Line, "", 2, 20f) with { Points = slopePts, Cut = true, CutFrom = 50f, CutTo = 120f };
        var cutRow = RouteCutRows.Of(RouteCutVerdict.Blocked, "Cell", null, new FormKey(BoxMod, 0x953), new List<string>(), 1, cutLine, "why", false, null, 0f, draped);
        Vector2 Along(float a) => slopePts[0] + dir * a;
        bool OnPoint(int[] p, Vector2 xy) => MathF.Abs(p[0] - xy.X) <= 0.5f && MathF.Abs(p[1] - xy.Y) <= 0.5f && MathF.Abs(p[2] - Truth(xy)) <= 1f;
        int between = draped.Count(p => Vector2.Dot(new Vector2(p.X, p.Y) - slopePts[0], dir) is > 50f and < 120f);
        var hopLine = new[] { new Vector2(-200, 67), new Vector2(400, 67) };
        var clipped = RouteDrape.Stretch(hop200, hopLine, 150f, 300f);
        var past = RouteDrape.Stretch(hop200, hopLine, 250f, 300f);
        t.Check("BN-D8 a cut row says where on its drawn path the check found the path closed: from the sweep's first meeting to its last, on the ground, clipped to what is drawn",
                cutRow.Closed is { Count: >= 2 } c && OnPoint(c[0], Along(50f)) && OnPoint(c[^1], Along(120f)) && c.Count == between + 2
                && groundRow.Closed is null
                && clipped is { Count: >= 2 } && MathF.Abs(clipped[0].X + 50f) < 0.5f && MathF.Abs(clipped[^1].X - hop200[^1].X) < 0.5f && past is null,
                $"closed {(cutRow.Closed is { } cc ? string.Join(" ", cc.Select(p => $"({p[0]},{p[1]},{p[2]})")) : "none")}, {between} drawn point(s) between; uncut row {(groundRow.Closed is null ? "none" : "has one")}; clipped x {clipped?[0].X:0.0}..{clipped?[^1].X:0.0}, past the end {(past is null ? "none" : past.Count + " points")}");

        // what a run records for a step: a dead end and ground under a navcut box are answers; every other gap is untested, with its reason
        static BlockRoute.StepResult Refused(string why, NavcutRule.CutStand stand) => new(RouteGate.Outcome.NotTested, why, stand, null, null);
        BlockRoute.StepResult Lineless(LineStatus status) => new(RouteGate.Outcome.Measure, "", NavcutRule.CutStand.None,
            new RouteFacts(true, "", 3, 9, 9, new bool[1], new bool[1], new[] { 0f }, 1, 16f, 0, 0, 1, 0) with { Line = RouteLine.None(status, "why", 1, 20f) }, (RouteCutVerdict.NoLine, "no line"));
        var underAns = BlockRoute.Answer(Refused(NavcutRule.UnderWhy, NavcutRule.CutStand.Under));
        var besideAns = BlockRoute.Answer(Refused(NavcutRule.BesideWhy, NavcutRule.CutStand.Beside));
        var goneAns = BlockRoute.Answer(Refused(NavcutRule.ModelNotFoundWhy, NavcutRule.CutStand.None));
        var deadAns = BlockRoute.Answer(Lineless(LineStatus.DeadEnd));
        var others = Enum.GetValues<LineStatus>().Where(l => l is not (LineStatus.DeadEnd or LineStatus.Line or LineStatus.JunctionLine or LineStatus.Supplied)).Select(l => BlockRoute.Answer(Lineless(l))?.Verdict).ToList();
        t.Check("BN-B1 a dead end and ground under a navcut box read No through route; a missing model, a box beside it and every other line gap stay untested",
                underAns is { Verdict: RouteCutVerdict.NoThroughRoute, NotTested: null } && deadAns is { Verdict: RouteCutVerdict.NoThroughRoute, NotTested: null }
                && besideAns is { Verdict: RouteCutVerdict.Unjudgeable, NotTested: NavcutRule.BesideWhy } && goneAns is { Verdict: RouteCutVerdict.Unjudgeable, NotTested: NavcutRule.ModelNotFoundWhy }
                && others.Count > 3 && others.All(v => v == RouteCutVerdict.NoLine), $"{underAns} / {deadAns} / {besideAns} / {goneAns} / {string.Join(",", others)}");

        t.Check("BN-D1 the drawn test path lies on the navmesh: every point at the triangle's height, a point at each triangle edge it crosses",
                draped.Count == 11 /* 2 ends, 5 square edges (x -80..80), the diagonals of the 4 whole squares between them */ && worst < 0.05f, $"{draped.Count} points, worst height error {worst:0.000} u");
    }
}
