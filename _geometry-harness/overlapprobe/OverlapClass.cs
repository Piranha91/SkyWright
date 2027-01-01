using HarnessShared;

// THE CLASS DECISIONS over the judged rows (Program.cs): which actual-surface intersections have an assessed provenance, and
// of those which are the class (Introduced + Blind, the Bethesda floor withheld), the floor, the knowing and the inherited.
// Held in their own class so --self-test runs exactly the decisions a real run makes; the console text stays in Program.cs.
static class OverlapClass
{
    /// <summary>The rows split by provenance and class. Every list keeps the rows' order.</summary>
    public sealed record Split(List<SurfaceOverlapRow> ProvenanceUnknown, List<SurfaceOverlapRow> Provenance,
                               List<SurfaceOverlapRow> Class, List<SurfaceOverlapRow> Floor,
                               List<SurfaceOverlapRow> Knowing, List<SurfaceOverlapRow> Inherited);

    /// <summary>An unknown counterfactual is counted, never classed; the class is Introduced + Blind and not Bethesda on
    /// Bethesda (<paramref name="popOf"/>, the probe's population split).</summary>
    public static Split Of(IReadOnlyList<SurfaceOverlapRow> rows, Func<SurfaceOverlapHit, OverlapPopulation> popOf)
    {
        var provenanceUnknown = rows.Where(r => r.CounterfactualStatus == "unknown").ToList();
        var provenanceRows = rows.Where(r => r.CounterfactualStatus != "unknown").ToList();
        var cls = provenanceRows.Where(r => r.Origin == OverlapOrigin.Introduced && r.Sight == OverlapSight.Blind
            && popOf(r.Hit) != OverlapPopulation.BethesdaFloor).ToList();
        var floorRows = provenanceRows.Where(r => popOf(r.Hit) == OverlapPopulation.BethesdaFloor).ToList();
        var knowing = provenanceRows.Where(r => r.Origin == OverlapOrigin.Introduced && r.Sight == OverlapSight.Seen).ToList();
        var inherited = provenanceRows.Where(r => r.Origin == OverlapOrigin.Inherited).ToList();
        return new(provenanceUnknown, provenanceRows, cls, floorRows, knowing, inherited);
    }

    /// <summary>How deep a listed overlap goes, in the row's own words. Without a depth it says only what the surface test
    /// established: a crossing, a touch, or (surfaces apart, yet an intersection) one object inside the other.</summary>
    public static string DepthWords(SurfaceOverlapRow r, string later) => r.Depth is not { } deep
        ? r.Hit.Query.SurfaceRelation switch
        {
            "crossing" => "they go through each other, how deep was not measured",
            "separated" => "one is inside the other, how deep was not measured",
            _ => "their surfaces touch, how deep they go into each other was not measured"
        }
        : deep <= SkyWright.Engine.OverlapDepth.Thin ? $"barely touching, {deep:0.#} u deep"
        : r.Deepened ? $"{deep:0.#} u deep, {r.WithoutDepth:0.#} u before {later}" : $"{deep:0.#} u deep";

    /// <summary>The candidate filter on the responsible plugin: a scene capture excludes nothing; a responsible-pair run
    /// excludes every plugin outside its pairs; the default excludes the core masters (vanilla-vs-mod pairs are declared
    /// anyway, so hashing them would only add same-source pairs).</summary>
    public static bool ExcludeResponsible(bool sceneCapture, bool scoped, bool inScope, bool isCoreMaster)
        => sceneCapture ? false : scoped ? !inScope : isCoreMaster;
}
