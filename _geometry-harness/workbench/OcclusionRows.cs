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
            $"Experimental: {report.Witnesses.Count} possible visible witness(es); game behavior is not confirmed",
            report.SearchFinished ? "The finite search finished; this does not establish that the world is clear"
                : SearchLeft(report.Stop, report.Checkpoint is not null),
            c.RecordInventoryKnown
                ? $"Pairs: {c.CompletedPairs} of {c.PotentialPairs} visited, {c.UnassessedPairs} unassessed, {c.NotAttempted} not attempted"
                : "Pair inventory is unknown; an empty result supplies no visibility conclusion",
            $"Views: {c.MeasuredViews} returned, {c.PendingViews} pending, {report.UnassessedViews.Count} unassessed",
            $"Unread records: {c.UnknownRecords}; missing dependencies: {c.MissingDependencies}",
            "Scope: " + report.ScopePolicy,
        };
        lines.AddRange(report.ScopeLimits.Select(x => "Scope limit: " + x));
        lines.AddRange(report.UnassessedViews.GroupBy(x => x.Reason).Select(g => $"Unassessed views: {g.Count()} — {g.Key}"));
        var rows = report.Witnesses.Select(w => new ConflictRow(
            "occlusion:" + JsonSerializer.Serialize(new[] { w.ViewId, w.Plane, w.Content }), CheckId, "OCCLUSION-POSSIBLE",
            w.PlaneMod, w.ContentMod,
            $"Possible visible hiding: {w.PlaneMod}'s plane {w.Plane} hides {w.ContentMod}'s object {w.Content} at saved view {w.ViewId} "
                + $"({w.InBandPixels} in-band pixels, {w.NativePixels} native pixels); game behavior is not confirmed.",
            w.Content, w.Plane, null, w.Cell, null, null, null, null, strength, null) { Occlusion = w }).ToList();
        return (rows, lines, !report.SearchFinished);
    }

    /// <summary>What an unfinished search says: why it stopped, in words (the probe's own stop text only when it has no plain
    /// words here), and what Continue does (review of round 6, should-fix 8: never "Partial search" with a raw stop text).
    /// The stop texts are occlprobe's (OcclDirectedSearch.cs, OcclCheck.cs).</summary>
    internal static string SearchLeft(string stop, bool checkpoint) =>
        "The search stopped before it had searched everywhere: " + (stop switch
        {
            "render allowance exhausted" => "it used up its allowance of views",
            "no exterior footprint" => "the ticked mods place nothing outdoors for it to search",
            _ => $"it stopped early (its own words: {stop})",
        }) + (checkpoint ? "; Continue searches with one more allowance" : "; Continue prepares the search again");

    internal static WorklistShot Camera(OcclusionWitness w) => new(w.ViewId, w.Eye, Fov: w.Fov, Look: w.LookAt);
    internal static SceneRequest Request(OcclusionWitness w, LoadOrderSpec order, Action? shown = null) =>
        new(order, w.Cell, null, "the saved occlusion observer camera", ReadOnly: true) { Camera = Camera(w), Shown = shown };
}
