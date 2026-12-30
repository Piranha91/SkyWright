namespace SkyWright.Engine;

/// <summary>Every reason an unsettled use waits for. A use counts once among the tried and once among the unsettled, however many reasons
/// it has; a count by reason says whether it goes by the use's first reason or by all of them.</summary>
public static class AccessReasons
{
    /// <summary>The outcome's own reason and then those that would also withhold it, in the order a walk meets them; empty for a settled outcome. The door positions they were found in are no reason (<see cref="Limit"/>).</summary>
    public static IReadOnlyList<AccessWithheld> Of(AccessOutcome outcome) =>
        outcome.Reason is { } first ? [new AccessWithheld(outcome.Step, first), .. outcome.AlsoWithheldBy.Where(w => !AccessDoorPoseWords.IsLimit(w.Reason))] : [];

    /// <summary>What the outcome says of the door positions its reasons were found in (<see cref="AccessDoorPoseWords.IsLimit"/>): a note on them and no further reason, so it is in no count; null where it says nothing.</summary>
    public static NotAssessedReason? Limit(AccessOutcome outcome) => outcome.AlsoWithheldBy.Select(w => w.Reason).FirstOrDefault(AccessDoorPoseWords.IsLimit);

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

    /// <summary>For how many of these uses the check left out the walk past unmeasured head room (<see cref="AccessUseResult.WalkedPastHeadRoom"/>), in words;
    /// null where it left out none. A result that does not say how it was made says that, where a use of it stopped at such head room.</summary>
    public static string? NotLookedPast(IReadOnlyList<AccessUseResult> uses, AccessConfigurationIdentity? made)
    {
        if (made is { PastHeadRoom: null })
            return uses.SelectMany(u => Of(u.Outcome)).Any(r => r.Reason.Code is NotAssessedCode.NpcHeadRoomUnmeasured or NotAssessedCode.NpcHeightUnread or NotAssessedCode.NpcNoneTiedToUse or NotAssessedCode.NpcDefaultHeightMissing)
                ? "This result does not record whether the check also looked for obstacles past head room the lab has not measured." : null;
        int n = uses.Count(u => u.WalkedPastHeadRoom == false);
        return n == 0 ? null : FormattableString.Invariant($"For {n:N0} of them the check skipped the extra walk past the head room, so what else blocks the way there was not looked for.");
    }

    /// <summary>What one use left without that walk says of it on its own row.</summary>
    public const string SkippedPast = "What else blocks the way was not looked for: the check stopped at the head room.";

    /// <summary>The page's part: the two counts beside each other, then every unsettled use with each of its reasons on a line of its own.
    /// <paramref name="made"/>: how the check was made, where the result says.</summary>
    public static string Page(IReadOnlyList<AccessUseResult> uses, AccessConfigurationIdentity? made = null)
    {
        var page = new System.Text.StringBuilder("## What each unsettled use waits for\n\n");
        var counts = Counts(uses);
        if (counts.Count == 0) return page.Append("Every use was settled.\n").ToString();
        page.Append("| reason | uses with it as first reason | uses with it among all reasons |\n|---|---|---|\n");
        foreach (var c in counts) page.Append(FormattableString.Invariant($"| {c.Code} | {c.First:N0} | {c.All:N0} |\n"));
        if (NotLookedPast(uses, made) is { } past) page.Append(FormattableString.Invariant($"\nNot settled: {uses.Count(u => Of(u.Outcome).Count > 0):N0} uses. {past}\n"));
        page.Append("\n| room | use | reason | step | said |\n|---|---|---|---|---|\n");
        // one actor's packages for one place are one thing to mend: where they are answered alike they are said once, with every package's name
        foreach (var same in uses.GroupBy(u => (u.Cell, u.Use.Action, u.Use.Target, u.Use.ActorOrClass, u.WalkedPastHeadRoom, Said: string.Join("\n", Of(u.Outcome).Select(r => $"{r.Reason.Code} {r.Step} {r.Reason.Sentence}").Append(Limit(u.Outcome)?.Sentence)))))
        {
            var u = same.First();
            string by = By(same);
            var all = Of(u.Outcome);
            for (int i = 0; i < all.Count; i++)
                page.Append(FormattableString.Invariant($"| {Cell(u.PlaceName ?? "")} {u.Cell} | {u.Use.Action} {Cell(u.TargetName ?? "")} {u.Use.Target} by {by} | {i + 1} of {all.Count}: {all[i].Reason.Code} | {all[i].Step} | {Cell(all[i].Reason.Sentence)}{(i == all.Count - 1 && Limit(u.Outcome) is { } limit ? " " + Cell(limit.Sentence) : "")}{(i == all.Count - 1 && u.WalkedPastHeadRoom == false ? " " + SkippedPast : "")} |\n"));
        }
        return page.ToString();
    }

    /// <summary>The page's part on what was seen beside a use that is lost, or that one mod alone puts out of reach, and explains none of it; null where nothing was.</summary>
    public static string? Beside(IReadOnlyList<AccessUseResult> uses)
    {
        var beside = uses.Where(u => u.Outcome.Kind is AccessOutcomeKind.Lost or AccessOutcomeKind.OutOfReachWithItsMastersAlone && u.Notes is { Count: > 0 }).ToList();
        if (beside.Count == 0) return null;
        var page = new System.Text.StringBuilder("## Seen beside a lost use\n\nThat the use is out of reach was measured without these, and they are no repair of it.\n\n| room | use | seen |\n|---|---|---|\n");
        foreach (var same in beside.GroupBy(u => (u.Cell, u.Use.Action, u.Use.Target, u.Use.ActorOrClass, Said: string.Join(" ", u.Notes))))
            page.Append($"| {same.Key.Cell} | {same.Key.Action} {same.Key.Target} by {By(same)} | {Cell(same.Key.Said)} |\n");
        return page.ToString();
    }

    /// <summary>Whom uses of one actor are by, with the name and the key of every package that names them.</summary>
    public static string By(IEnumerable<AccessUseResult> same)
    {
        var all = same.ToList();
        var from = all.Select(x => x.Use.OriginOrPackage is { } p ? x.OriginName is { } n ? $"{n} ({p})" : p : null).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        return from.Count == 0 ? all[0].Use.ActorOrClass : $"{all[0].Use.ActorOrClass} for {Cell(string.Join(" and ", from))}";
    }

    static string Cell(string text) => text.Replace("|", "\\|").Replace("\r", "").Replace("\n", " ");
}
