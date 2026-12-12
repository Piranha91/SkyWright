using System.Text.Json;
using HarnessShared;

namespace Workbench;

/// <summary>Review of the held probe contract. Pixel scoring and search coverage belong to the probe.</summary>
internal static class OcclusionRows
{
    internal const string CheckId = "environment.occlusion";

    internal static (List<ConflictRow> Rows, List<string> Lines, bool Pending) Read(string path, string strength)
    {
        var report = OcclusionCheckReport.Read(path);
        var c = report.Coverage;
        var lines = new List<string>
        {
            $"Experimental visibility check · Possible cases of objects disappearing: {report.Witnesses.Count}. Verify in game.",
            report.SearchFinished ? "Finished checking the selected views. Other viewpoints may still show problems."
                : SearchLeft(report.Stop, report.Checkpoint is not null),
            c.RecordInventoryKnown
                ? $"Plane and object pairs: {c.CompletedPairs} of {c.PotentialPairs} visited, {c.UnassessedPairs} unassessed, {c.NotAttempted} not attempted"
                : "The check could not count the plane and object pairs. It may have missed visibility issues.",
            $"Views: {c.MeasuredViews} returned, {c.PendingViews} pending, {report.UnassessedViews.Count} unassessed",
            $"Unread records: {c.UnknownRecords}; missing dependencies: {c.MissingDependencies}",
            report.ScopePolicy.StartsWith("selected-plugin-and-holder-worlds/1;", StringComparison.Ordinal)
                ? "The search covers outdoor areas and changes to placed objects. Base-record edits and loose meshes alone can be missed."
                : "Search scope: " + report.ScopePolicy,
        };
        lines.AddRange(report.ScopeLimits.Select(x => "Scope limit: " + x));
        lines.AddRange(report.UnassessedViews.GroupBy(x => x.Reason).Select(g => $"Unassessed views: {g.Count()} — {g.Key}"));
        var rows = report.Witnesses.Select(w => new ConflictRow(
            "occlusion:" + JsonSerializer.Serialize(new[] { w.ViewId, w.Plane, w.Content }), CheckId, "OCCLUSION-POSSIBLE",
            w.PlaneMod, w.ContentMod,
            $"{w.PlaneMod}'s occlusion plane {w.Plane} may hide {w.ContentMod}'s object {w.Content} from this viewpoint. Check in game.",
            w.Content, w.Plane, null, w.Cell, null, null, null, null, strength, null) { Occlusion = w }).ToList();
        return (rows, lines, !report.SearchFinished);
    }

    /// <summary>What an unfinished search says: why it stopped, in words (the probe's own stop text only when it has no plain
    /// words here), and what Continue does (review of round 6, should-fix 8: never "Partial search" with a raw stop text).
    /// The stop texts are occlprobe's (OcclDirectedSearch.cs, OcclCheck.cs; a test finds each there). A search with nowhere
    /// to look gets no Continue advice, which cannot help it.</summary>
    internal static string SearchLeft(string stop, bool checkpoint) => stop == NoFootprint
        ? "The check found no outdoor placements to search for the selected mods."
        : (Stops.TryGetValue(stop, out var why) ? why : $"The check stopped early ({stop}).")
          + (checkpoint ? " Choose Continue to check more viewpoints." : " Choose Continue to find the outdoor areas to check again.");

    internal const string NoFootprint = "no exterior footprint";

    /// <summary>Each stop text occlprobe writes for a search it did not end, in words.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Stops = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["render allowance exhausted"] = "The check reached its limit for viewpoints.",
        ["time allowance reached"] = "The check reached its time limit.",
        ["memory allowance reached"] = "The check reached its memory limit.",
        ["cancelled"] = "The check stopped.",
    };

    internal static WorklistShot Camera(OcclusionWitness w) => new(w.ViewId, w.Eye, Fov: w.Fov, Look: w.LookAt);
    internal static SceneRequest Request(OcclusionWitness w, LoadOrderSpec order, Action? shown = null) =>
        new(order, w.Cell, null, "the viewpoint where the object may disappear", ReadOnly: true) { Camera = Camera(w), Shown = shown };
}
