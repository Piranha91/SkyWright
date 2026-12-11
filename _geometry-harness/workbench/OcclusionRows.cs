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
            !c.RecordInventoryKnown ? "Pair inventory is unknown; an empty result supplies no visibility conclusion"
                : c.PotentialPairs is { } total
                    ? $"Pairs: {c.CompletedPairs} of {total} visited, {c.UnassessedPairs} unassessed, {c.NotAttempted} not attempted"
                    // The records were read but the stop came while the search was still listing its pairs.
                    : "Pairs: the search stopped while it was still listing which plane and object pairs to look at, so no pair has been looked at yet",
            $"Views: {c.MeasuredViews} returned, {c.PendingViews} pending, {report.UnassessedViews.Count} unassessed",
            $"Unread records: {c.UnknownRecords}; missing dependencies: {c.MissingDependencies}",
            "Scope: " + report.ScopePolicy,
            ReachLine(report.PairsBeyondReach),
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
    /// The stop texts are occlprobe's (OcclDirectedSearch.cs, OcclCheck.cs; a test finds each there). A search with nowhere
    /// to look gets no Continue advice, which cannot help it.</summary>
    internal static string SearchLeft(string stop, bool checkpoint) => stop == NoFootprint
        ? "The search had nowhere to look: the ticked mods place nothing outdoors for it to search"
        : "The search stopped before it had searched everywhere: " + (Stops.TryGetValue(stop, out var why) ? why : $"it stopped early (its own words: {stop})")
          + (checkpoint ? "; Continue searches with one more allowance" : "; Continue prepares the search again");

    internal const string NoFootprint = "no exterior footprint";

    /// <summary>The search's distance limit, with the figure from the report contract and, when the report counted
    /// them, the pairs it left out (finding 8a).</summary>
    internal static string ReachLine(long? left)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string reach = "Scope limit: the search looks only at objects within "
            + OcclusionCheckReport.ContentReach.ToString("N0", inv) + " units of a plane, measured across the ground; ";
        return left switch
        {
            null => reach + "a plane can hide an object farther away, and the search would not find it",
            0 => reach + "no plane and object pair was left out by this limit",
            1 => reach + "1 plane and object pair farther apart was left out, and the search would not find a hiding in it",
            { } n => reach + n.ToString("N0", inv) + " plane and object pairs farther apart were left out, and the search would not find a hiding among them",
        };
    }

    /// <summary>Each stop text occlprobe writes for a search it did not end, in words.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Stops = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["render allowance exhausted"] = "it used up its allowance of views",
        ["time allowance reached"] = "it used up its time allowance",
        ["memory allowance reached"] = "it reached its memory allowance",
        ["cancelled"] = "it was stopped",
    };

    internal static WorklistShot Camera(OcclusionWitness w) => new(w.ViewId, w.Eye, Fov: w.Fov, Look: w.LookAt);
    internal static SceneRequest Request(OcclusionWitness w, LoadOrderSpec order, Action? shown = null) =>
        new(order, w.Cell, null, "the saved occlusion observer camera", ReadOnly: true) { Camera = Camera(w), Shown = shown };
}
