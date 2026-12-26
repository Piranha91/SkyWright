namespace SkyWright.Engine;

/// <summary>Every reason an unsettled use waits for. A use counts once among the tried and once among the unsettled, however many reasons
/// it has; a count by reason says whether it goes by the use's first reason or by all of them.</summary>
public static class AccessReasons
{
    /// <summary>The outcome's own reason and then those that would also withhold it, in the order a walk meets them; empty for a settled outcome.</summary>
    public static IReadOnlyList<AccessWithheld> Of(AccessOutcome outcome) =>
        outcome.Reason is { } first ? [new AccessWithheld(outcome.Step, first), .. outcome.AlsoWithheldBy] : [];

    /// <summary>Per kind of reason, how many uses name it first and how many name it at all, most common first.</summary>
    public static IReadOnlyList<(NotAssessedCode Code, int First, int All)> Counts(IEnumerable<AccessUseResult> uses)
    {
        var said = uses.Select(u => Of(u.Outcome)).Where(r => r.Count > 0).ToList();
        return said.SelectMany(r => r.Select(x => x.Reason.Code)).Distinct()
            .Select(code => (code, said.Count(r => r[0].Reason.Code == code), said.Count(r => r.Any(x => x.Reason.Code == code))))
            .OrderByDescending(c => c.Item3).ThenByDescending(c => c.Item2).ThenBy(c => c.code.ToString(), StringComparer.Ordinal).ToList();
    }

    /// <summary>The counts on one line, for a run's summary; null where every use was settled.</summary>
    public static string? Line(IEnumerable<AccessUseResult> uses)
    {
        var counts = Counts(uses);
        return counts.Count == 0 ? null : "uses not settled, by first reason: " + Said(counts.Where(c => c.First > 0).OrderByDescending(c => c.First).Select(c => (c.Code, c.First)))
            + "; by all reasons, a use counted under each of its own: " + Said(counts.Select(c => (c.Code, c.All)));
        static string Said(IEnumerable<(NotAssessedCode Code, int Uses)> of) => string.Join(", ", of.Select(c => FormattableString.Invariant($"{c.Code} {c.Uses:N0}")));
    }

    /// <summary>The page's part: the two counts beside each other, then every unsettled use with each of its reasons on a line of its own.</summary>
    public static string Page(IReadOnlyList<AccessUseResult> uses)
    {
        var page = new System.Text.StringBuilder("## What each unsettled use waits for\n\n");
        var counts = Counts(uses);
        if (counts.Count == 0) return page.Append("Every use was settled.\n").ToString();
        page.Append("| reason | uses with it as first reason | uses with it among all reasons |\n|---|---|---|\n");
        foreach (var c in counts) page.Append(FormattableString.Invariant($"| {c.Code} | {c.First:N0} | {c.All:N0} |\n"));
        page.Append("\n| room | use | reason | step | said |\n|---|---|---|---|---|\n");
        foreach (var u in uses)
        {
            var all = Of(u.Outcome);
            for (int i = 0; i < all.Count; i++)
                page.Append(FormattableString.Invariant($"| {Cell(u.PlaceName ?? "")} {u.Cell} | {u.Use.Action} {Cell(u.TargetName ?? "")} {u.Use.Target} by {u.Use.ActorOrClass} | {i + 1} of {all.Count}: {all[i].Reason.Code} | {all[i].Step} | {Cell(all[i].Reason.Sentence)} |\n"));
        }
        return page.ToString();
        static string Cell(string text) => text.Replace("|", "\\|").Replace("\r", "").Replace("\n", " ");
    }
}
