using System.Numerics;
using HarnessShared;
using SkyWright.Engine;

// THE ROUTE ORACLE'S PER-OBSTACLE DECISIONS (Program.cs's oracle): whether an obstacle is set aside by its base type before
// any measurement, and whether its solid enters an actor column over a walkable (not Deleted-flagged) navmesh triangle at
// all. Held in their own class so --self-test runs exactly the decisions a real run makes; the counters, the floor field
// and the route measurement stay in Program.cs.
static class RouteObstacle
{
    /// <summary>The cheap test before the route measurement: does the obstacle's solid (<paramref name="columns"/>) cross
    /// the actor band (step height to <paramref name="top"/>) over any navmesh triangle under <paramref name="query"/>? A
    /// Deleted-flagged triangle (0x08) is no walkable ground.</summary>
    public static bool EntersActorColumn(NavmeshIndex index, MeshColumnIndex columns, Aabb query, float top)
    {
        bool crosses = false;
        foreach (var t in index.Query(query))
        {
            if ((t.Flags & 0x08) != 0) continue;
            var nav = index.NavAt(t.NavIndex); var tri = nav.Triangles[t.TriangleIndex];
            var pa = nav.Vertices[tri.A]; var pb = nav.Vertices[tri.B]; var pc = nav.Vertices[tri.C];
            int x = columns.CountSurfaceCrossings(new Vector3(pa.X, pa.Y, pa.Z), new Vector3(pb.X, pb.Y, pb.Z), new Vector3(pc.X, pc.Y, pc.Z), ActorBand.StepHeight, top, 12f, 1f, 0.5f, stopAfter: 1);
            if (x > 0) { crosses = true; break; }
        }
        return crosses;
    }

    /// <summary>How far round an obstacle its route is measured (the oracle's window, as blockprobe's).</summary>
    public const float RouteMargin = 256f;

    /// <summary>The oracle's gate before the route measurement (B24, R42): the route gate blockprobe calls too
    /// (_shared/RouteGate.cs), on this state's cut: a Door or a MoveableStatic is set aside; then where the obstacle stands
    /// against the state's navcut boxes (NavcutRule.Stand): under a box, beside one on a triangle the cut took out whole, or
    /// partly in and partly beside, it is not tested with that reason, never a silent None; then the cheap test
    /// (<see cref="EntersActorColumn"/>). <see cref="RouteGate.Outcome.Measure"/>: measure the route. An object whose route
    /// window meets a navcut primitive the cut leaves out (<paramref name="notModelled"/>, R43) is not tested.</summary>
    public static RouteGate.Outcome Gate(NavCell cell, MeshColumnIndex columns, Aabb world, float top, string baseType,
                                         IReadOnlyList<(PlacedRef Ref, Aabb Reach)> notModelled, out string why)
        => RouteGate.Decide(baseType,
            cell.Boxes.Count > 0 ? () => NavcutRule.Stand(cell.Index, cell.RemovedByCut, columns, world, cell.Boxes, NavcutRule.CutClearance, top, NavcutRule.CutInset) : null,
            () => NavcutRule.NearNotModelled(world, RouteMargin, top, notModelled),
            () => EntersActorColumn(cell.Index, columns, SpatialOverlap.GrowDown(world, top), top), out why, out _);
}
