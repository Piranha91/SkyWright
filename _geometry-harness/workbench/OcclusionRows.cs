using System.Text.Json;
using System.Windows.Controls;
using HarnessShared;

namespace Workbench;

/// <summary>Review of the held probe contract. Pixel scoring and search coverage belong to the probe.</summary>
internal static class OcclusionRows
{
    internal const string CheckId = "environment.occlusion";

    internal static ContextMenu ViewMenu(IReadOnlyList<OcclusionWitness> views, Action<OcclusionWitness> open)
    {
        var menu = new ContextMenu();
        foreach (var view in views)
        {
            string unit = view.InBandPixels == 1 ? "pixel" : "pixels";
            var choice = new MenuItem { Header = $"View {menu.Items.Count + 1} · {view.InBandPixels:N0} affected {unit} · {view.Cell}" };
            choice.Click += (_, _) => open(view);
            menu.Items.Add(choice);
        }
        return menu;
    }

    /// <summary>The check's row on the Start tab after it was continued and the continuation stopped (time, memory, a
    /// stop) before it had its earlier results back: the scan kept those results as the check's own
    /// (<see cref="ScanPipeline"/> reads its record of the stop), so they are shown and Continue is offered again.</summary>
    internal static string StoppedKept(string title) => $"\"{title}\" stopped before it finished, so its earlier results are kept and still shown; Continue searches further.";

    internal static (List<ConflictRow> Rows, List<string> Lines, bool Pending) Read(string path, string strength)
    {
        var (rows, lines, pending, _) = ReadSearch(path, strength);
        return (rows, lines, pending);
    }

    /// <summary>The check's rows and lines, and how its search stands. Pending: it stopped before it had searched
    /// everywhere, and Continue searches further. Nowhere (O6-4): it had nowhere to look (the ticked mods place nothing
    /// outdoors), which is an end: it is not pending, since searching again finds the same.</summary>
    internal static (List<ConflictRow> Rows, List<string> Lines, bool Pending, bool Nowhere) ReadSearch(string path, string strength)
    {
        var report = OcclusionCheckReport.Read(path);
        var c = report.Coverage;
        // Geometry refusals never reached the renderer. Only a failed measurement is
        // included in the returned view count, and neither kind is a negative finding.
        int refused = report.UnassessedViews.Count(v => v.Phase == "measurement");
        int assessed = c.MeasuredViews - refused;
        bool gaps = !report.SearchFinished || c.UnassessedPairs > 0 || c.UnknownRecords > 0
            || c.MissingDependencies > 0 || report.UnassessedViews.Count > 0;
        var pairs = report.PossiblePairs().ToList();
        string result = pairs.Count > 0
            ? $"{pairs.Count} possible disappearance{(pairs.Count == 1 ? "" : "s")} across {report.Witnesses.Count} viewpoint{(report.Witnesses.Count == 1 ? "" : "s")}. Verify in game."
            : report.NowhereToLook ? "No outdoor area to check."
            : gaps ? "No possible disappearance recorded."
            : assessed == 0 ? "No view required a pixel check."
            : "No possible disappearance in the assessed views.";
        var lines = new List<string>
        {
            "Experimental visibility check · " + result + (gaps && !report.NowhereToLook ? " Coverage is incomplete." : ""),
            report.SearchFinished ? "The search has no more viewpoints to try. Other viewpoints may still show problems."
                : SearchLeft(report.Stop, report.Checkpoint is not null),
            !c.RecordInventoryKnown ? "The check could not count the plane and object pairs. It may have missed visibility issues."
                : c.PotentialPairs is { } total
                    ? $"Plane and object pairs: {c.CompletedPairs} of {total} visited, {c.UnassessedPairs} unassessed, {c.NotAttempted} not attempted"
                    // The records were read but the stop came while the search was still listing its pairs.
                    : "Pairs: the search stopped while it was still listing which plane and object pairs to look at, so no pair has been looked at yet",
            $"Views: {assessed} assessed, {c.PendingViews} pending, {report.UnassessedViews.Count} unassessed",
            $"Unread records: {c.UnknownRecords}; missing dependencies: {c.MissingDependencies}",
            report.ScopePolicy.StartsWith("selected-plugin-and-holder-worlds/1;", StringComparison.Ordinal)
                ? "The search covers outdoor areas and changes to placed objects. Base-record edits and loose meshes alone can be missed."
                : "Search scope: " + report.ScopePolicy,
            ReachLine(report.PairsBeyondReach),
        };
        lines.AddRange(report.ScopeLimits.Select(x => "Scope limit: " + x));
        lines.AddRange(report.UnassessedViews.GroupBy(x => x.Reason).Select(g => $"Unassessed views: {g.Count()} — {g.Key}"));
        var rows = new List<ConflictRow>();
        foreach (var pair in pairs)
        {
            var views = pair.OrderByDescending(v => v.InBandPixels).ThenBy(v => v.ViewId, StringComparer.Ordinal).ToArray();
            var w = views[0];
            // Keep existing single-view decisions. A new camera changes the evidence to review.
            string identity = views.Length == 1
                ? JsonSerializer.Serialize(new[] { w.ViewId, w.Plane, w.Content })
                : JsonSerializer.Serialize(new { w.Plane, w.Content, Cameras = views.Select(v => v.ViewId).Order(StringComparer.Ordinal) });
            string where = views.Length == 1 ? "this viewpoint" : $"{views.Length} viewpoints";
            rows.Add(new ConflictRow("occlusion:" + identity, CheckId, "OCCLUSION-POSSIBLE", w.PlaneMod, w.ContentMod,
                $"{w.PlaneMod}'s occlusion plane {w.Plane} may hide {w.ContentMod}'s object {w.Content} from {where}. "
                + $"The search counted {w.InBandPixels:N0} pixel{(w.InBandPixels == 1 ? "" : "s")} across the affected shapes in the measured part of the first view. "
                + "Check in game from the same viewpoint with and without the plane.",
                w.Content, w.Plane, null, w.Cell, null, null, null, null, strength, null) { Occlusion = w, ObserverViews = views });
        }
        return (rows, lines, !report.SearchFinished && !report.NowhereToLook, report.NowhereToLook);
    }

    /// <summary>What an unfinished search says: why it stopped, in words (the probe's own stop text only when it has no plain
    /// words here), and what Continue does (review of round 6, should-fix 8: never "Partial search" with a raw stop text).
    /// The stop texts are occlprobe's (OcclDirectedSearch.cs, OcclCheck.cs; a test finds each there). A search with nowhere
    /// to look gets no Continue advice, which cannot help it.</summary>
    internal static string SearchLeft(string stop, bool checkpoint) => stop == NoFootprint
        ? "The check found no outdoor placements to search for the selected mods."
        : (Stops.TryGetValue(stop, out var why) ? why : $"Check stopped early ({stop})")
          + (checkpoint ? " — choose Continue to check more viewpoints." : " — choose Continue to find outdoor areas again.");

    internal const string NoFootprint = OcclusionCheckReport.NoFootprint;

    /// <summary>The search's distance limit, with the figure from the report contract and, when the report counted
    /// them, the pairs it left out (finding 8a).</summary>
    internal static string ReachLine(long? left)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string reach = "Scope limit: the search can leave out objects more than "
            + OcclusionCheckReport.ContentReach.ToString("N0", inv) + " units across the ground from a plane's viewing places; ";
        return left switch
        {
            null => reach + "a plane can hide such an object, and the search might not find it",
            0 => reach + "no plane and object pair was left out this way",
            1 => reach + "1 plane and object pair was left out this way, and a hiding in it would not be found",
            { } n => reach + n.ToString("N0", inv) + " plane and object pairs were left out this way, and a hiding among them would not be found",
        };
    }

    /// <summary>Each stop text occlprobe writes for a search it did not end, in words.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Stops = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["render allowance exhausted"] = "Viewpoint limit reached",
        ["time allowance reached"] = "Time limit reached",
        ["memory allowance reached"] = "Memory limit reached",
        ["cancelled"] = "Check stopped",
    };

    internal static WorklistShot Camera(OcclusionWitness w) => new(w.ViewId, w.Eye, Fov: w.Fov, Look: w.LookAt);
    internal static SceneRequest Request(OcclusionWitness w, LoadOrderSpec order, Action? shown = null) =>
        new(order, w.Cell, null, "the viewpoint where the object may disappear", ReadOnly: true) { Camera = Camera(w), Shown = shown };
}
