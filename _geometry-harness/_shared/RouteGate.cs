using System.Numerics;
using HarnessShared;
using SkyWright.Engine;

// THE ROUTE RULE'S GATE (R42, 2026-12-08), the one owner of its order AND of its inputs (R81, R82, 2026-12-09): what
// happens to an object before its route is measured. blockprobe's route test and stateprobe's oracle both call it with the
// cell's cut itself (CellCut, built by CellCut.Of, the one builder both probes use), so the same object near the same navcut
// box gets the same answer in both, at one top: the top the cell's ground was cut with. First the base record's type: a
// Door is passable by design (the navmesh runs through the doorway), a MoveableStatic is pushed aside (Part C's urn); both
// are set aside, whatever stands near them. Then, when the cell has a present navcut box and either a box meets the object's
// own query (what Stand reads: a box over a strip inside a triangle's inset cuts nothing, but an object under it stands
// Under, R112) or the object's route window holds a triangle the cut removed, where it stands against the boxes (NavcutRule.Stand):
// under, beside or across one, it is not tested, with the rule's reason; and (R41's fallback) when a removed triangle in
// that window is over-cut, the path left around it is not the game's, so it is not tested either. Then whether a navcut
// primitive the cut leaves out (not a box, B14) lies near it (R43). (R110, R114) After the stand and before over-cut ground
// or a sphere is asked: an object whose shape could not be read is not tested, wherever it stands; and one whose solid
// reaches the actor band over no ground at all, kept or cut away, cannot block a path and never enters (a lamp high on a
// wall near over-cut ground is not "not tested"; V1-1: asked of every navmesh height under it, on the measurement's own
// raster, floor and column: NothingInBand). Last, whether its solid enters an actor column over walkable ground. Only
// then is the route measured.
static class RouteGate
{
    /// <summary><see cref="Outcome.OverCut"/>: over-cut ground (R41) is in the window and the measurement finds the object on
    /// ground: measure it both ways (<see cref="CellCut.Kept"/>, <see cref="Agree"/>); a caller that does not is Not tested.</summary>
    public enum Outcome { Measure, Door, Movable, NotTested, NeverEnters, OverCut }

    /// <summary>R127: the gate's rule as one name, carried by blockprobe's route-cut rows so two emits made under different
    /// rules do not read as comparable. Bump it whenever a change to this gate changes an answer (R110 to R112, R124 and
    /// V1-1 did; v2, 2026-12-31: the passage measured on the geometry,
    /// headroom from people only, loose items set aside).</summary>
    public const string MeasurementPolicy = "route-gate/v2";

    /// <summary>The note a verdict measured both ways carries (R41's fallback, amended).</summary>
    public const string BothWaysNote = " (measured with the over-cut ground taken away and kept whole: the same answer)";

    public const string DoorWhy = "a Door: passable by design, set aside";
    public const string MovableWhy = "a MoveableStatic: pushed aside, set aside";
    public const string LooseWhy = "a loose item: pushed aside, set aside";
    public const string NeverEntersWhy = "never enters an actor column over walkable ground";
    /// <summary>R76: an object whose shape could not be read (no triangles to build its columns from), wherever it stands.</summary>
    public const string ShapeUnreadWhy = NavcutRule.ShapeUnreadWhy;

    /// <summary>How far round an object its route is measured, in plan: the window both probes' route rule and this gate read.</summary>
    public const float RouteMargin = 256f;

    /// <summary>The route measurement's raster step in plan, in units: both probes' (blockprobe's BlockRoute.RouteStep) and
    /// this gate's (R124).</summary>
    public const float RouteStep = 16f;

    /// <summary>A cell's walkable ground as one state's present navcut boxes leave it: the cut navmeshes' index, which
    /// triangles the cut (not the record) removed, the boxes, the navcut primitives the cut leaves out, and the top it was
    /// cut with, with how many triangles each box cut and which navmeshes (by index) it cut. <see cref="FilterTop"/> is the
    /// top of the cheap test before the route measurement: the band's nominal top, never below <see cref="Top"/>. The cheap
    /// test reads the band from the navmesh, the measurement stands it on the physical floor, so at the controller's top
    /// the filter would be narrower than what is measured and drop objects the measurement judges (the run of 2026-12-09:
    /// 27 LikelyBlocked and 2 Blocked rows in one blockprobe run).</summary>
    public sealed record CellCut(NavmeshIndex Index, Func<int, int, bool> RemovedByCut, IReadOnlyList<(MeshColumnIndex Columns, Aabb World)> Boxes,
                                 IReadOnlyList<(PlacedRef Ref, Aabb Reach)> NotModelled, float Top, float FilterTop, IReadOnlyList<int> CutPerBox, IReadOnlyList<HashSet<int>> NavsPerBox)
    {
        /// <summary>R124: the cell's navmeshes as the records have them, before any navcut box (the ground kept and the ground
        /// the cut took away), built when first asked.</summary>
        public Lazy<NavmeshIndex>? Whole { get; init; }

        /// <summary>R41's fallback, amended: the cut with every over-cut triangle (<see cref="NavcutRule.OverCut"/>) kept
        /// whole, the triangles the boxes cover whole still taken away; built when first asked.</summary>
        public Lazy<NavmeshIndex>? Kept { get; init; }

        /// <summary>A-10: the path graph of one of this cell's grounds (<see cref="Index"/>, <see cref="Kept"/> or
        /// <see cref="Whole"/>), built once per cell when first asked. The measurement builds a whole-cell graph per call when
        /// given none, so without this an over-cut object cost up to two cell-wide graph builds of its own.</summary>
        public IReadOnlyDictionary<NavGraph.TriRef, NavGraph.Node> GraphOf(NavmeshIndex ground)
            => _graphs.GetOrAdd(ground, g => new Lazy<IReadOnlyDictionary<NavGraph.TriRef, NavGraph.Node>>(() => NavGraph.Build(g).Nodes)).Value;

        readonly System.Collections.Concurrent.ConcurrentDictionary<NavmeshIndex, Lazy<IReadOnlyDictionary<NavGraph.TriRef, NavGraph.Node>>> _graphs
            = new(ReferenceEqualityComparer.Instance);

        /// <summary>R119: the top the cell's ground is cut with, from the band's nominal top and its mode: the controller's
        /// physical top (<see cref="ActorBand.PhysicalControllerTop"/>) under the controller band, else the nominal top. The
        /// one derivation; a probe asks it here instead of working it out itself.</summary>
        public static float TopOf(float bandTop, bool controller) => controller ? ActorBand.PhysicalControllerTop(bandTop) : bandTop;

        /// <summary>The one builder (R47): <see cref="NavcutRule.Cut"/> at the cut's top, and a triangle removed by the cut when
        /// its copy here is removed and the record's is not. R119: it takes the band's nominal top and its mode and derives
        /// both tops itself, the cut's (<see cref="TopOf"/>) and the cheap test's (<see cref="FilterTop"/>).</summary>
        public static CellCut Of(IReadOnlyList<NavmeshGeometry> navs, IReadOnlyList<(MeshColumnIndex Columns, Aabb World)> boxes,
                                 IReadOnlyList<(PlacedRef Ref, Aabb Reach)> notModelled, float bandTop, bool controller)
        {
            float top = TopOf(bandTop, controller), nominalTop = bandTop;
            var (cutNavs, per, navsPer) = NavcutRule.Cut(navs, boxes, NavcutRule.CutClearance, top, NavcutRule.CutInset);
            var index = NavmeshIndex.Build(cutNavs.ToList(), out _);
            bool Removed(int n, int ti) => (index.NavAt(n).Triangles[ti].Flags & NavcutRule.Removed) != 0 && (navs[n].Triangles[ti].Flags & NavcutRule.Removed) == 0;
            return new CellCut(index, Removed, boxes, notModelled, top, MathF.Max(top, nominalTop), per, navsPer)
            {
                Whole = new Lazy<NavmeshIndex>(() => NavmeshIndex.Build(navs.ToList(), out _)),
                Kept = new Lazy<NavmeshIndex>(() => NavmeshIndex.Build(cutNavs.Select((nav, n) => nav with
                {
                    Triangles = nav.Triangles.Select((t, ti) => Removed(n, ti) && NavcutRule.OverCut(index, n, ti, boxes, top)
                                                        ? t with { Flags = t.Flags & ~NavcutRule.Removed } : t).ToList()
                }).ToList(), out _)),
            };
        }
    }

    /// <summary>The set-aside by what the object is: <see cref="Outcome.Door"/>, <see cref="Outcome.Movable"/>, or
    /// <see cref="Outcome.Measure"/> (with an empty reason) for everything else. Movable is a MoveableStatic or an item
    /// (<see cref="DetectorModel.ClassifyMotion"/>: a bottle, a goblet, a broom), which physics pushes out of the way, unless the
    /// item's own collision is <paramref name="heldFast"/> (<see cref="HeldFast"/>): then it is as solid as a wall.</summary>
    public static Outcome SetAside(string baseType, out string why, bool heldFast = false)
    {
        if (baseType == "Door") { why = DoorWhy; return Outcome.Door; }
        if (baseType == "MoveableStatic") { why = MovableWhy; return Outcome.Movable; }
        if (!heldFast && DetectorModel.ClassifyMotion(baseType, null) == DependentMotion.Movable) { why = LooseWhy; return Outcome.Movable; }
        why = "";
        return Outcome.Measure;
    }

    /// <summary>Does the mesh hold any of its actor-solid collision still (a fixed or keyframed body)? Physics moves none of that,
    /// whatever the record's type says.</summary>
    public static bool HeldFast(NifGeometryModel mesh) => mesh.CollisionBodies?.Any(b => b.Solid && CollisionLayers.IsActorSolid(b.Layer)
                                                                                         && (b.MotionSystem is "MO_SYS_FIXED" or "MO_SYS_KEYFRAMED")) == true;

    /// <summary>The gate, in its one order, on the cell's cut. <paramref name="columns"/> is the object's solid, null when its
    /// shape could not be read; <paramref name="world"/> its world box. <paramref name="standing"/> is where it stands (None
    /// when not asked).</summary>
    /// <paramref name="unreadWhy"/> (R114) says why the shape is unknown when <paramref name="columns"/> is null; the default
    /// is <see cref="ShapeUnreadWhy"/>.
    /// <paramref name="floorOf"/> gives the floor the caller's route measurement stands the band on (null: the navmesh
    /// itself). It must be the measurement's own, since an object the over-cut or sphere fallback would leave Not tested is
    /// asked first whether it stands in the band over any floor at all (<see cref="NothingInBand"/>, V1-1); it is asked
    /// for only then.
    public static Outcome Decide(string baseType, CellCut cut, MeshColumnIndex? columns, Aabb world, out string why, out NavcutRule.CutStand standing,
                                 string? unreadWhy = null, Func<Func<float, float, float, float>?>? floorOf = null, bool heldFast = false)
    {
        standing = NavcutRule.CutStand.None;
        var aside = SetAside(baseType, out why, heldFast);
        if (aside != Outcome.Measure) return aside;
        var removed = cut.Boxes.Count > 0 ? RemovedInWindow(cut, world) : new List<(int Nav, int Tri)>();
        if (removed.Count > 0 || cut.Boxes.Count > 0 && BoxMeetsQuery(cut, world))
        {
            standing = NavcutRule.Stand(cut.Index, cut.RemovedByCut, columns, world, cut.Boxes, NavcutRule.CutClearance, cut.Top, NavcutRule.CutInset);
            if (NavcutRule.NotTested(standing) is { } notTested) { why = notTested; return Outcome.NotTested; }
        }
        if (columns is null) { why = unreadWhy ?? ShapeUnreadWhy; return Outcome.NotTested; }
        // the fallbacks: a navcut shape SkyWright does not model (R43) or over-cut ground (R41) near it. A-1: the shape not
        // modelled is asked first: neither of the over-cut path's two measurements models its cut, so their agreeing says
        // nothing about it. R110, R124, V1-1: one that stands in the actor band over no floor under it, kept or cut away,
        // cannot block a path, so it never enters; every other takes the fallback's outcome
        string? notModelled = NavcutRule.NearNotModelled(world, RouteMargin, cut.Top, cut.NotModelled);
        bool overCut = notModelled is null && removed.Any(r => NavcutRule.OverCut(cut.Index, r.Nav, r.Tri, cut.Boxes, cut.Top));
        string? fallback = notModelled ?? (overCut ? NavcutRule.OverCutWhy : null);
        if (fallback is not null)
        {
            // V1-1: "never enters" only when it stands in the band over none of the navmesh heights under it, so that no
            // measurement, on the cut or on the kept ground, could touch a cell (R110's rug under the step still never enters)
            if (NothingInBand(cut, columns, world, floorOf?.Invoke())) { why = NeverEntersWhy; return Outcome.NeverEnters; }
            why = fallback;
            return overCut ? Outcome.OverCut : Outcome.NotTested;   // over-cut: the caller measures both ways (Agree)
        }
        if (!EntersActorColumn(cut.Index, columns, SpatialOverlap.GrowDown(world, cut.FilterTop), cut.FilterTop)) { why = NeverEntersWhy; return Outcome.NeverEnters; }
        why = "";
        return Outcome.Measure;
    }

    /// <summary>R112: does any of the cell's present navcut boxes meet the object's own query (its world box grown down by
    /// the cut's top), the ground <see cref="NavcutRule.Stand"/> reads? Under and Straddles need such a box.</summary>
    static bool BoxMeetsQuery(CellCut cut, Aabb world)
    {
        if (world.IsEmpty) return false;
        var q = SpatialOverlap.GrowDown(world, cut.Top);
        return cut.Boxes.Any(b => !b.World.IsEmpty && b.World.Min.X <= q.Max.X && b.World.Max.X >= q.Min.X && b.World.Min.Y <= q.Max.Y
                                  && b.World.Max.Y >= q.Min.Y && b.World.Min.Z <= q.Max.Z && b.World.Max.Z >= q.Min.Z);
    }

    /// <summary>The triangles the cut removed within the object's route window: in plan its world box grown by
    /// <see cref="RouteMargin"/>, in height the ground the route measurement itself reads (R111:
    /// <see cref="RouteConnectivity.ProbeRange"/>, with the measurement's clearance and the top the cell was cut with, which
    /// both probes measure at), so a hole the measurement reads on a slope below the object is one the gate sees.</summary>
    static List<(int Nav, int Tri)> RemovedInWindow(CellCut cut, Aabb world)
    {
        var res = new List<(int, int)>();
        if (world.IsEmpty) return res;
        var (lo, hi) = RouteConnectivity.ProbeRange(world, ActorBand.PhysicalStep, cut.Top);
        var window = new Aabb(new Vec3(world.Min.X - RouteMargin, world.Min.Y - RouteMargin, lo), new Vec3(world.Max.X + RouteMargin, world.Max.Y + RouteMargin, hi), false);
        foreach (var t in cut.Index.Query(window))
            if (cut.RemovedByCut(t.NavIndex, t.TriangleIndex)) res.Add((t.NavIndex, t.TriangleIndex));
        return res;
    }

    /// <summary>R114: the labels a probe (stateprobe's ReadObstacle, blockprobe's Geometry)'s model read gives a model whose shape it could not read: the NIF did not parse
    /// (<see cref="Unreadable"/>); its actor-solid collision was not read whole and its model has no triangles
    /// (<see cref="CollisionUnread"/>) or more than a probe reads (<see cref="Oversized"/>). Each goes to the gate with no
    /// columns, so the gate's order and reason apply; any other label without a soup has no actor-solid geometry.</summary>
    public const string Unreadable = "unreadable", CollisionUnread = "collision unread", Oversized = "oversized";

    /// <summary>A-8: the label both probes' model reads give a model file they could not find.</summary>
    public const string Unresolved = "unresolved";

    /// <summary>The gate's reason for a shape the model read could not give, by its label; null for any other label.</summary>
    public static string? UnreadWhy(string source) => source switch
    {
        Unreadable or CollisionUnread => NavcutRule.ShapeUnreadWhy,
        Oversized => NavcutRule.ShapeTooLargeWhy,
        Unresolved => NavcutRule.ModelNotFoundWhy,   // A-8: its geometry is unknown, not absent
        _ => null,
    };

    /// <summary>R41's fallback, amended: do the route measured as cut and measured with the over-cut triangles kept whole give
    /// one answer? The two models approximate a range of possible cuts. The mill trials did not establish either
    /// bound in game. A-2: the cut (<see cref="NavcutRule.Cut"/>) removes a triangle only when a box face enters its
    /// 12 u-inset actor column between the step and the top, or a box holds its centre, so a box that meets a triangle only
    /// in that rim or outside that band cuts nothing in either measurement, and two that agree can both keep ground the game
    /// removes (ST-R112's strip). The true lower bound needs the game's cut height, which is undecided: it is on the docket
    /// with R118 and the R41 root fix. A-3, the upper bound: the kept ground
    /// restores every removed triangle that no single box holds whole (<see cref="NavcutRule.OverCut"/>, its three true
    /// corners at one of the cut's lifts), and its limits all keep ground (two boxes' union, a corner on a face). Along one
    /// path line the passage beside the
    /// object only widens as ground is added, so a class (Blocked, LikelyBlocked: by the passage; Clipped: the line not cut;
    /// None: no cell touched, which more ground can only add to; or the stairs None, a contact on stairs material below the
    /// step band, which has a line and touched cells and is decided by the contact's rise, which more ground does not
    /// change) reached at both ends is reached in between. The path line
    /// is the graph's shortest path, which is not monotone in ground, so the two lines must be the same (point for point
    /// within 1 u, or neither measured one): that is a condition, not a proof. A-5: NoLine and Unjudgeable are not bounded
    /// this way, but neither is "clear", so letting one stand costs no safety: NoLine both ways for the same reason (its
    /// <see cref="LineStatus"/>) is one answer, and so is Unjudgeable both ways (the row keeps the as-cut reason); NoLine
    /// for two reasons is two.</summary>
    public static bool Agree(RouteCutVerdict asCut, RouteLine? asCutLine, RouteCutVerdict kept, RouteLine? keptLine)
    {
        if (asCut != kept) return false;
        if (asCut == RouteCutVerdict.Unjudgeable) return true;
        if (asCut == RouteCutVerdict.NoLine) return asCutLine?.Status == keptLine?.Status;
        var a = asCutLine?.Points ?? Array.Empty<Vector2>(); var b = keptLine?.Points ?? Array.Empty<Vector2>();
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (Vector2.Distance(a[i], b[i]) > 1f) return false;
        return true;
    }

    /// <summary>V1-1: does the object stand in the actor band over NO floor under it? Asked on the cell's whole navmesh
    /// (<see cref="CellCut.Whole"/>: the ground kept and the ground the cut took away) with the route measurement's own
    /// raster, ground read, floor and column (<see cref="RouteConnectivity.FloorsTouched"/>), at every navmesh height under
    /// each raster cell the object is over. The cut and the kept ground only flag triangles of the whole navmesh as taken
    /// away, and the measurement gives a raster cell one of the heights under it, so when this is true no measurement on
    /// either ground touches a cell, whatever storeys they form and whether or not they are judged: the object cannot block
    /// a path and "never enters" is true of it. False says only that a measurement may touch one. It replaces R124's and
    /// A-4's test, which ran the measurement on the whole navmesh and on the cut and trusted the one floor each storey gave
    /// a cell: more ground can move a cell to another floor, so the kept ground could find an object on ground that
    /// neither did (BN-V1-1). No whole navmesh is no licence to dismiss.
    /// RN0-2, the condition the argument holds under: the column asked here must be the one measured. So the top is the
    /// cut's (<see cref="CellCut.Top"/>, which both probes' steps measure at), the margin, raster step and clearance are
    /// the steps' own, and <paramref name="floorAt"/> must be the floor the step measures on (RN0-5: through the step's
    /// own delegate, so blockprobe's near-drop bookkeeping sees these reads too).</summary>
    public static bool NothingInBand(CellCut cut, MeshColumnIndex columns, Aabb world, Func<float, float, float, float>? floorAt)
    {
        if (cut.Whole is not { } whole) return false;
        return RouteConnectivity.FloorsTouched(whole.Value, columns, world, RouteMargin, RouteStep, ActorBand.PhysicalStep, cut.Top, floorAt: floorAt).Touched == 0;
    }

    /// <summary>The cheap test before the route measurement: does the solid (<paramref name="columns"/>) cross the actor band
    /// (step height to <paramref name="top"/>) over any walkable navmesh triangle under <paramref name="query"/>? A
    /// Deleted-flagged triangle (0x08, by the record or the cut) is no walkable ground, except, given
    /// <paramref name="cutAway"/>, one the cut removed (R110: the band at all, over kept and cut-away ground).</summary>
    public static bool EntersActorColumn(NavmeshIndex index, MeshColumnIndex columns, Aabb query, float top, Func<int, int, bool>? cutAway = null)
    {
        foreach (var t in index.Query(query))
        {
            if ((t.Flags & NavcutRule.Removed) != 0 && !(cutAway?.Invoke(t.NavIndex, t.TriangleIndex) ?? false)) continue;
            var nav = index.NavAt(t.NavIndex); var tri = nav.Triangles[t.TriangleIndex];
            var pa = nav.Vertices[tri.A]; var pb = nav.Vertices[tri.B]; var pc = nav.Vertices[tri.C];
            if (columns.CountSurfaceCrossings(new Vector3(pa.X, pa.Y, pa.Z), new Vector3(pb.X, pb.Y, pb.Z), new Vector3(pc.X, pc.Y, pc.Z),
                                              NavcutRule.CutClearance, top, NavcutRule.CutInset, 1f, 0.5f, stopAfter: 1) > 0) return true;
        }
        return false;
    }
}
