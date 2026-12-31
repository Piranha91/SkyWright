using System.Numerics;
using HarnessShared;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;

// THE ROUTE RULE'S PER-REFERENCE STEP (R116): blockprobe's loop and its self-test (BN-R116) both call these, so the test runs
// the step a real run takes: the cell's cut from its navcut references (CutOf), the reference's columns (Columns), and the
// gate then the route measurement (Step). The loop keeps its lookups, counters and rows; Program.cs's CellCut keeps its cache
// and the navcut tallies.
static class BlockRoute
{
    /// <summary>The route walk's step along the path line, in units (the measurement's).</summary>
    public const float RouteStep = RouteGate.RouteStep;

    /// <summary>The cell's cut as the route gate reads it (R81): of the cell's navcut references, the boxes there when the
    /// cell loads (<see cref="NavcutRule.CuttingBoxes"/>, B17) and the present primitives the rule does not model, cut by the
    /// gate's one builder (<see cref="RouteGate.CellCut.Of"/>) at <paramref name="top"/> with the band's nominal top. Keys: the
    /// cutting boxes, in the order of the cut's per-box counts.</summary>
    public static (RouteGate.CellCut Cut, List<FormKey> Keys) CutOf(IReadOnlyList<NavmeshGeometry> navs, IReadOnlyList<PlacedRef> navcuts,
                                                                   Func<FormKey, bool>? enabledOf, float bandTop, bool controller)
    {
        var cutting = NavcutRule.CuttingBoxes(navcuts, enabledOf);
        var notModelled = NavcutRule.NotModelled(navcuts.Where(r => NavcutRule.PresentAtLoad(r, enabledOf)));
        return (RouteGate.CellCut.Of(navs, cutting.Select(c => c.Box).ToList(), notModelled, bandTop, controller), cutting.Select(c => c.Key).ToList());
    }

    /// <summary>A reference's solid in world space as columns: null when its soup has no triangles (its shape could not be
    /// read, which the gate says, R76).</summary>
    public static MeshColumnIndex? Columns(TriangleSoup soup, Vec3 pos, Vec3 rot, float scale)
    {
        if (soup.TriangleCount == 0) return null;
        var m = SpatialOverlap.RefrRotation(rot);
        var t = new Vector3(pos.X, pos.Y, pos.Z);
        var w = new Vector3[soup.Vertices.Length];
        for (int i = 0; i < w.Length; i++) w[i] = Vector3.Transform(soup.Vertices[i] * scale, m) + t;
        return MeshColumnIndex.Build(w, soup.Indices, triangleMaterials: soup.TriangleMaterials);
    }

    /// <summary>What <see cref="Step"/> decided: the gate's outcome, reason and stand; when the gate said Measure, the route
    /// facts and the cut rule's verdict.</summary>
    public sealed record StepResult(RouteGate.Outcome Gate, string Why, NavcutRule.CutStand Stand, RouteFacts? Facts,
                                    (RouteCutVerdict Verdict, string Why)? Cut);

    /// <summary>The one answer a run records for a step that was not set aside: its verdict, the reason, and, when the object
    /// could not be tested, that reason in a modder's words. An object in a dead end, or on ground a navcut box takes out, was
    /// read and has no route past it (<see cref="RouteCutVerdict.NoThroughRoute"/>); every other gap stays untested. Null
    /// when the gate set the object aside or it never enters an actor column.</summary>
    public static (RouteCutVerdict Verdict, string Why, string? NotTested)? Answer(StepResult s)
    {
        if (s.Gate == RouteGate.Outcome.NotTested)
            return s.Why == NavcutRule.UnderWhy ? (RouteCutVerdict.NoThroughRoute, s.Why, null) : (RouteCutVerdict.Unjudgeable, s.Why, s.Why);
        if (s.Cut is not { } c) return null;
        return c.Verdict == RouteCutVerdict.NoLine && s.Facts?.Line?.Status == LineStatus.DeadEnd
            ? (RouteCutVerdict.NoThroughRoute, c.Why, null) : (c.Verdict, c.Why, null);
    }

    /// <summary>The gate (<see cref="RouteGate.Decide"/>, R42, R81) on the cell's cut, then, when it says Measure, the route
    /// measurement on the cut's own index at the top the cell was cut with (<see cref="RouteGate.CellCut.Top"/>). RN0-2:
    /// the gate asks its questions at that top, so the step takes no top of its own: one value, or the gate could dismiss
    /// an object in a column shorter than the one measured. <paramref name="graphOf"/> gives the cut's walkable graph (the
    /// loop builds it once per cell); <paramref name="floorOf"/> gives the floor read, asked once, by the gate or by the
    /// measurement, whichever needs it first.</summary>
    public static StepResult Step(RouteGate.CellCut cut, string baseType, MeshColumnIndex? columns, Aabb world, float[] ladder,
                                  Func<NavmeshIndex, IReadOnlyDictionary<NavGraph.TriRef, NavGraph.Node>> graphOf,
                                  Func<Func<float, float, float, float>?>? floorOf = null, string? unreadWhy = null, bool heldFast = false)
    {
        // the floor read once, whether the gate (V1-1) or the measurement asks for it first: the same delegate for both
        var floor = new Lazy<Func<float, float, float, float>?>(() => floorOf?.Invoke());
        var gate = RouteGate.Decide(baseType, cut, columns, world, out var why, out var stand, unreadWhy, () => floor.Value, heldFast);
        if (gate is not (RouteGate.Outcome.Measure or RouteGate.Outcome.OverCut) || columns is null) return new(gate, why, stand, null, null);
        (RouteFacts Facts, (RouteCutVerdict Verdict, string Why) V) MeasureOn(NavmeshIndex ground, IReadOnlyDictionary<NavGraph.TriRef, NavGraph.Node>? graph)
        {
            var f = RouteConnectivity.Measure(ground, columns, world, RouteGate.RouteMargin, RouteStep, ActorBand.PhysicalStep, cut.Top, ladder,
                                              graph: graph, floorAt: floor.Value, isStairsMaterial: DetectorModel.IsStairsMaterial);
            return (f, DetectorModel.RouteCut(f));
        }
        var (facts, cutVerdict) = MeasureOn(cut.Index, graphOf(cut.Index));
        if (gate == RouteGate.Outcome.OverCut)
        {
            // R41's fallback, amended: measured again with the over-cut triangles kept whole; one answer stands (with its note),
            // two are Not tested
            var (keptFacts, keptVerdict) = MeasureOn(cut.Kept!.Value, cut.GraphOf(cut.Kept!.Value));   // A-10: built once per cell
            if (!RouteGate.Agree(cutVerdict.Verdict, facts.Line, keptVerdict.Verdict, keptFacts.Line))
                return new(RouteGate.Outcome.NotTested, NavcutRule.OverCutWhy, stand, null, null);
            gate = RouteGate.Outcome.Measure; why = "";
            cutVerdict = (cutVerdict.Verdict, cutVerdict.Why + RouteGate.BothWaysNote);
        }
        return new(gate, why, stand, facts, cutVerdict);
    }
}
