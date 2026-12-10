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
    public static RouteGate.Outcome Gate(NavCell cell, MeshColumnIndex? columns, Aabb world, string baseType, out string why, string? unreadWhy = null,
                                         float[]? ladder = null, Func<float, float, float, float>? floorAt = null)
        => RouteGate.Decide(baseType, cell.Ground, columns, world, out why, out _, unreadWhy, ladder, () => floorAt);


    /// <summary>The state's cut of the cell (NavCell.Cut): the present navcut primitives' boxes and the ones not modelled, at
    /// the cut's top and the band's nominal top. <see cref="Step"/> calls it, and so does the oracle for its empty-navmesh
    /// test before it reads the obstacle; through the same <paramref name="memo"/> the second call is the first's cut.</summary>
    /// R119: stateprobe's band is always the controller's: the cut's top is derived from <paramref name="bandTop"/> by the
    /// gate's owner (<see cref="RouteGate.CellCut.TopOf"/>), never passed in.
    public static NavCell CutOf(IReadOnlyList<NavmeshGeometry> navs, IReadOnlyList<PlacedRef> cuts, float bandTop,
                                Func<string, Func<NavCell>, NavCell>? memo = null)
    {
        NavCell Make() => NavCell.Cut(navs.ToList(), cuts.Select(NavcutRule.Box).Where(b => b is not null).Select(b => b!.Value).ToList(),
                                      NavcutRule.NotModelled(cuts), bandTop, controller: true);
        return memo is null ? Make() : memo($"{bandTop:0.###}|{string.Join(",", cuts.Select(r => r.FormKey.ToString()))}", Make);
    }

    public enum StepOutcome { NoGeometry, SetAside, NeverEnters, NotTested, Measured }

    /// <summary>What <see cref="Step"/> decided: the outcome (the oracle counts it), the verdict and the reason.</summary>
    public readonly record struct StepResult(StepOutcome Outcome, RouteCutVerdict? Verdict, string Why);

    /// <summary>R116: the oracle's per-obstacle step, the one function Program.cs's oracle and the self-test both call. From
    /// the state's cell (its navmeshes and the navcut primitives present in the state) and the obstacle (its placement, its
    /// model box and soup, the soup's source, its base record's type) to the verdict: the cell's cut (NavCell.Cut at the
    /// cut's top and the band's nominal top), the world box and columns, the gate (<see cref="Gate"/>), then the route
    /// measurement at the cut's top. <paramref name="memo"/> keeps one cut per cell, state and boxes (the oracle's cache);
    /// null builds it here. The oracle's lookups (the winning placement, the field, which primitives are present, reading
    /// the model) stay in Program.cs.</summary>
    public static StepResult Step(IReadOnlyList<NavmeshGeometry> navs, IReadOnlyList<PlacedRef> cuts, float bandTop,
                                  Func<float, float, float, float>? floorAt, Vec3 pos, Vec3 rot, float scale, Aabb model,
                                  TriangleSoup? soup, string soupSource, string type, float[] ladder,
                                  Func<string, Func<NavCell>, NavCell>? memo = null)
    {
        var ni = CutOf(navs, cuts, bandTop, memo);
        float cutTop = ni.Ground.Top;   // RN0-2: the top the cell was cut with (R119 derives it), the one the gate asks at
        // R114: a shape the model read could not give goes to the gate (its set-aside and stand first, then its reason)
        var unread = RouteGate.UnreadWhy(soupSource);
        if (unread is null && (soup is null || model.IsEmpty)) return new(StepOutcome.NoGeometry, null, $"no actor-solid geometry ({soupSource})");
        var world = SpatialOverlap.ToWorld(model, pos, rot, scale);
        // no triangles: its shape could not be read, which the gate says wherever it stands (R76)
        MeshColumnIndex? columns = soup is null || soup.TriangleCount == 0 ? null
            : MeshColumnIndex.Build(NavcutGeometry.WorldVertices(soup, pos, rot, scale), soup.Indices, triangleMaterials: soup.TriangleMaterials);
        // the route gate blockprobe calls too (R42, R81, _shared/RouteGate.cs), on this state's cut at the top it was cut with
        var gated = Gate(ni, columns, world, type, out var gateWhy, unread, ladder, floorAt);   // R124: the measurement's ladder and floor
        if (gated is RouteGate.Outcome.Door or RouteGate.Outcome.Movable) return new(StepOutcome.SetAside, null, gateWhy);
        if (gated == RouteGate.Outcome.NeverEnters) return new(StepOutcome.NeverEnters, RouteCutVerdict.None, gateWhy);
        if (gated == RouteGate.Outcome.NotTested) return new(StepOutcome.NotTested, RouteCutVerdict.Unjudgeable, gateWhy);
        ((RouteCutVerdict Verdict, string Why) V, RouteLine? Line) MeasureOn(NavmeshIndex ground, IReadOnlyDictionary<NavGraph.TriRef, NavGraph.Node>? graph)
        {
            var facts = RouteConnectivity.Measure(ground, columns!, world, RouteGate.RouteMargin, RouteGate.RouteStep, ActorBand.PhysicalStep, cutTop, ladder,
                                                  graph: graph, floorAt: floorAt, isStairsMaterial: DetectorModel.IsStairsMaterial);
            var line = facts.Line;
            return (DetectorModel.RouteCut(facts.Judged, facts.Touched, line?.Found ?? false, line?.Why ?? "", line?.Cut ?? false, line?.Passage ?? float.NaN,
                                           cutRise: line?.CutRise ?? float.NaN, cutFloat: line?.CutFloat ?? float.NaN, cutOnStairs: line?.CutOnStairs ?? false), line);
        }
        var (vc, cutLine) = MeasureOn(ni.Index, ni.Graph.Value);
        if (gated == RouteGate.Outcome.OverCut)
        {
            // R41's fallback, amended: measured again with the over-cut triangles kept whole; one answer stands, two are Not tested
            var (vk, keptLine) = MeasureOn(ni.Ground.Kept!.Value, ni.Ground.GraphOf(ni.Ground.Kept!.Value));   // A-10: built once per cell
            if (!RouteGate.Agree(vc.Verdict, cutLine, vk.Verdict, keptLine)) return new(StepOutcome.NotTested, RouteCutVerdict.Unjudgeable, NavcutRule.OverCutWhy);
            return new(StepOutcome.Measured, vc.Verdict, vc.Why + RouteGate.BothWaysNote);
        }
        return new(StepOutcome.Measured, vc.Verdict, vc.Why);
    }
}
