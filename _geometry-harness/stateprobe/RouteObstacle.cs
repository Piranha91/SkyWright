using HarnessShared;
using SkyWright.Engine;

// THE ROUTE ORACLE'S PER-OBSTACLE DECISION (Program.cs's oracle): the route gate blockprobe calls too (_shared/RouteGate.cs,
// R42, R81), on the state's cut. Held in its own class so --self-test runs exactly the decision a real run makes; the
// counters, the floor field and the route measurement stay in Program.cs.
static class RouteObstacle
{
    /// <summary>The oracle's gate before the route measurement (B24, R42, R81): <see cref="RouteGate.Decide"/> on the state's
    /// cut (<paramref name="cell"/>), at the top the cell was cut with, with the obstacle's columns (null when its shape could
    /// not be read: R76) and world box. <see cref="RouteGate.Outcome.Measure"/>: measure the route.</summary>
    public static RouteGate.Outcome Gate(NavCell cell, MeshColumnIndex? columns, Aabb world, string baseType, out string why)
        => RouteGate.Decide(baseType, cell.Ground, columns, world, out why, out _);
}
