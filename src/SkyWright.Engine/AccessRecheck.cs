namespace SkyWright.Engine;

/// <summary>A recheck of an earlier join (plan 2.10, 13.6): every earlier row answered with its cause and its use kept apart, and
/// every earlier warning cleared only when every member's cause is measured cleared, its members' uses reported beside it.
/// <list type="bullet">
/// <item>A row the later check answers itself (its base answers, per identity) takes that answer.</item>
/// <item>Otherwise: the use within reach now is cause cleared and works again. The same row still found is cause still blocks,
/// use still out of reach, with the step it stops at. A use that now passes the step it was lost at, where the cause alone
/// repaired it, is cause cleared and the use as measured now (works again, still out of reach and why, or not measured). A
/// row whose cause was not isolated and that now has isolated causes is reclassified and inherits no decision. Anything else,
/// and a use the later result does not hold, is not measured: a missing row is never a repair.</item>
/// <item>Two results of other configuration identities are never compared: the refusal says what differs, and every row of
/// that check is not measured.</item>
/// </list></summary>
public static class AccessRecheck
{
    public static AccessRecheckResult Of(AccessJoinResult before, AccessCheckResult? npcAfter, AccessCheckResult? playerAfter)
    {
        AccessSentence? refusal = null;
        AccessCheckResult? Usable(AccessCheckResult? after, AccessCheckKind kind, AccessConfigurationIdentity? earlier)
        {
            if (after is null || after.Kind != kind) return null;
            if (earlier is not null && after.Configuration is not null && AccessConfigurationIdentity.RefuseComparison(earlier, after.Configuration) is { } r)
            {
                refusal ??= r;
                return null;
            }
            return after;
        }
        var npc = Usable(npcAfter, AccessCheckKind.NpcAccess, before.NpcConfiguration);
        var player = Usable(playerAfter, AccessCheckKind.PlayerAccess, before.PlayerConfiguration);
        var afterResults = new[] { npc, player }.OfType<AccessCheckResult>().ToList();
        var afterRows = AccessCauses.Findings(afterResults).Rows;
        var afterUses = new Dictionary<string, AccessUseResult>(StringComparer.Ordinal);
        var repairs = new Dictionary<string, AccessRepairsFound>(StringComparer.Ordinal);
        foreach (var r in afterResults)
        {
            var check = new AccessRepairCheck(r);
            foreach (var u in r.Uses.Where(u => u.Use.Kind == r.Kind)) repairs.TryAdd(AccessIdentity.Use(u.Use), check.Of(u));
        }
        foreach (var r in afterResults)
            foreach (var u in r.Uses.Where(u => u.Use.Kind == r.Kind)) afterUses.TryAdd(AccessIdentity.Use(u.Use), u);
        var answers = new Dictionary<string, AccessRow>(StringComparer.Ordinal);
        foreach (var r in afterResults)
            foreach (var a in r.BaseAnswers.Where(a => a.Status is not null)) answers.TryAdd(a.Identity, a);

        var rows = new SortedDictionary<string, RowStatus>(StringComparer.Ordinal);
        foreach (var row in before.Rows)
        {
            var check = row.Use.Kind == AccessCheckKind.NpcAccess ? npc : player;
            if (check is null) { rows[row.Identity] = row.LikelyOnly is null ? NotMeasured(row) : Likely(row, null, null, refusal?.Text ?? "this check was not run again."); continue; }
            if (answers.TryGetValue(row.Identity, out var answered)) { rows[row.Identity] = answered.Status!; continue; }
            string useKey = AccessIdentity.Use(row.Use);
            rows[row.Identity] = !afterUses.TryGetValue(useKey, out var now) ? row.LikelyOnly is null ? NotMeasured(row) : Likely(row, null, null, UseMissing)
                : Answer(row, now, repairs[useKey], afterRows.FirstOrDefault(r => r.Identity == row.Identity), afterRows.Any(r => AccessIdentity.Use(r.Use) == useKey && r.Likely is null && r.Cause != AccessIdentity.UnknownCause));
        }

        var words = new AccessUseWords(before.Rows.Select(r => r.Use).Concat(afterUses.Values.Select(u => u.Use)));
        var warnings = before.Warnings.Select(f => Warning(f, before.Rows, rows, words)).ToList();
        return new AccessRecheckResult(rows, warnings) { Refusal = refusal };
    }

    /// <summary>A recheck refused across configuration identities (plan 2.10): the two-part sentence of
    /// <see cref="AccessConfigurationIdentity.RefuseComparison"/>, or null when it may run. A result that names no
    /// configuration cannot be compared either.</summary>
    public static AccessSentence? Refusal(AccessCheckResult before, AccessCheckResult after)
    {
        if (before.Kind != after.Kind)
            return new("The two results are of two different access checks.", AccessConfigurationIdentity.SideBySideOpen);
        if (before.Configuration is null || after.Configuration is null)
            return new($"The {(before.Configuration is null ? "earlier" : "later")} result does not name the configuration it ran on.", AccessConfigurationIdentity.SideBySideOpen);
        return AccessConfigurationIdentity.RefuseComparison(before.Configuration, after.Configuration);
    }

    static RowStatus NotMeasured(AccessRow row) =>
        new(CauseStatus.NotMeasured, UseStatus.NotMeasured) { LastFailingStep = row.Outcome.Step };

    public const string UseMissing = "This run does not hold the use: its target or its NPC is no longer placed, or its room was not scanned.";

    /// <summary>A use that was lost with only likely repairs, by the use itself, whatever warning it is in now: each outcome in its own sentence; what a repair is worth is <paramref name="found"/>'s to say. It is no longer lost only where its way was measured
    /// open, and no change is said to block it still or to block it no longer, since none was shown to. <paramref name="missing"/>: why there is no later answer for it.</summary>
    public static RowStatus Likely(AccessRow row, AccessUseResult? now, AccessRepairsFound? found, string? missing = null)
    {
        RowStatus Said(LikelyAgain a, UseStatus use, string words, CauseStatus cause = CauseStatus.NotMeasured) =>
            new(cause, use) { Likely = a, CauseWhy = words, LastFailingStep = use == UseStatus.StillOutOfReach ? now!.Outcome.Step : row.Outcome.Step };
        const string NotKnown = "Whether it is still lost is not known: ";
        if (now is null) return Said(LikelyAgain.NotKnown, UseStatus.NotMeasured, NotKnown + missing);
        var o = now.Outcome;
        if (o.Kind == AccessOutcomeKind.Accessible) return Said(LikelyAgain.Open, UseStatus.WorksAgain, "No longer lost: its way was measured open. Which change had closed it was never confirmed.");
        if (o.Kind == AccessOutcomeKind.NotAssessed) return Said(LikelyAgain.NotKnown, UseStatus.NotMeasured, NotKnown + (o.Reason?.Sentence ?? "it was not settled."));
        if (!AccessCauses.IsLoss(now))
            return Said(LikelyAgain.OtherOutcome, o.Kind == AccessOutcomeKind.StateChanged ? UseStatus.NotMeasured : UseStatus.StillOutOfReach,
                        "It is not counted as lost to these mods now, and its way was not measured open: " + (o.Words(row.Use.Target) ?? $"{o.Kind}{(o.Mod is null ? "" : " by " + o.Mod)}."));
        string Undoing(AccessRepair r) => AccessRepairWords.Undoing(r, row.Use.Target, AccessRepairWords.Name);
        var likely = (found?.Likely ?? []).OrderBy(r => AccessCauses.RepairKey(r.Units), StringComparer.Ordinal).ToList();
        if (found is { Proved: { Count: > 0 } proved }) return Said(LikelyAgain.NowProved, UseStatus.StillOutOfReach, $"Still lost; a repair is now proved: {string.Join(", or ", proved.Select(Undoing))} opens its way.", CauseStatus.Reclassified);
        if (likely.Count == 0 && found is { Unusable: { Count: > 0 } not }) return Said(LikelyAgain.Unusable, UseStatus.StillOutOfReach, "Still lost; " + string.Join(" Also, ", not.Select(x => x.Said(row.Use.Target))));
        if (likely.Count == 0)
            return Said(LikelyAgain.NoneNow, UseStatus.StillOutOfReach, "Still lost; this scan found no change that is likely to repair it." + (now.Search?.StoppedAt is { } at ? " " + at.Sentence : ""));
        bool same = likely.Select(r => AccessCauses.RepairKey(r.Units)).SequenceEqual((row.LikelyOnly ?? []).Select(AccessCauses.RepairKey));
        return Said(same ? LikelyAgain.StillUnconfirmed : LikelyAgain.AnotherNow, UseStatus.StillOutOfReach, (same ? "Still lost; the likely repair is still unconfirmed: " : "Still lost; another repair is likely now: ")
                    + string.Join(" Or ", likely.Select(r => AccessRepairWords.Unconfirmed(r.Units, r.Unknown!, row.Use.Target, AccessRepairWords.Name))));
    }

    static RowStatus Answer(AccessRow row, AccessUseResult now, AccessRepairsFound found, AccessRow? same, bool nowHasIsolatedCause)
    {
        if (row.LikelyOnly is not null) return Likely(row, now, found);
        var o = now.Outcome;
        if (o.Kind == AccessOutcomeKind.Accessible) return new(CauseStatus.Cleared, UseStatus.WorksAgain);
        // also where nothing is proved for the use now, whose own row then names no cause
        if ((same is null or { Likely: not null }) && AccessCauses.IsLoss(now) && row.Cause != AccessIdentity.UnknownCause && AccessCauses.Standing(found, row.Use.Target, row.Cause).Why is { } open) return RowStatus.NotShown(row, open, UseStatus.StillOutOfReach, Why(o), o.Step);
        if (same is not null) return new(CauseStatus.StillBlocks, UseStatus.StillOutOfReach, Why(o)) { LastFailingStep = o.Step };
        if (row.Cause == AccessIdentity.UnknownCause)
            return nowHasIsolatedCause ? new RowStatus(CauseStatus.Reclassified, UseState(o), Why(o)) { LastFailingStep = row.Outcome.Step }
                                       : NotMeasured(row);
        // the use now passes the step it was lost at, and the row's cause alone repaired it: that cause no longer blocks
        if (row.OtherUnits.Count == 0 && row.Likely is null && now.WayNotProved is null && Passed(row.Use, row.Outcome.Step, o.Step))
            return new RowStatus(CauseStatus.Cleared, UseState(o), Why(o)) { LastFailingStep = o.Kind == AccessOutcomeKind.NotAssessed ? row.Outcome.Step : o.Step };
        return NotMeasured(row);
    }

    static UseStatus UseState(AccessOutcome o) =>
        o.Kind == AccessOutcomeKind.Accessible ? UseStatus.WorksAgain
        : o.Kind == AccessOutcomeKind.NotAssessed ? UseStatus.NotMeasured
        : UseStatus.StillOutOfReach;

    static string? Why(AccessOutcome o) =>
        o.Kind == AccessOutcomeKind.NotAssessed ? o.Reason?.Sentence
        : o.Kind == AccessOutcomeKind.Accessible ? null
        : $"it now stops at {o.Step}";

    static bool Passed(AccessUse use, AccessStep lostAt, AccessStep now)
    {
        var cls = AccessKinds.ClassOf(use.Kind);
        return AccessSteps.Belongs(cls, lostAt) && AccessSteps.Belongs(cls, now) && AccessSteps.Past(cls, lostAt, now);
    }

    /// <summary>An earlier warning that named no proved change: never cleared; each outcome once, with its uses.</summary>
    static WarningRecheck LikelyWarning(AccessFinding f, IReadOnlyList<AccessRow> members, IReadOnlyDictionary<string, RowStatus> rows, AccessUseWords names)
    {
        var said = members.Select(r => (r.Use, S: rows.TryGetValue(r.Identity, out var s) ? s : Likely(r, null, null, UseMissing))).ToList();
        int Uses(UseStatus u) => said.Count(x => x.S.Use == u);
        static string Phrase(LikelyAgain a) => a switch
        {
            LikelyAgain.StillUnconfirmed => "still lost, the likely repair still unconfirmed",
            LikelyAgain.NowProved => "still lost, a repair now proved",
            LikelyAgain.Unusable => "still lost, what was tried could not be used",
            LikelyAgain.NoneNow => "still lost, no likely repair found now",
            LikelyAgain.AnotherNow => "still lost, another repair likely now",
            LikelyAgain.Open => "no longer lost",
            LikelyAgain.OtherOutcome => "not counted as lost to these mods now, and not measured open",
            _ => "not known whether still lost",
        };
        string words = string.Join("; ", said.GroupBy(x => x.S.Likely ?? LikelyAgain.NotKnown).OrderBy(g => g.Key)
            .Select(g => $"{g.Count()} {Phrase(g.Key)}: {string.Join(", ", g.OrderBy(x => AccessIdentity.Use(x.Use), StringComparer.Ordinal).Select(x => names.Of(x.Use)))}")) + ".";
        return new WarningRecheck(f.FindingId, false, Uses(UseStatus.WorksAgain), Uses(UseStatus.StillOutOfReach), Uses(UseStatus.NotMeasured), words);
    }

    /// <summary>One earlier warning: cleared only when every member row's cause is measured cleared; its members' uses counted
    /// once each, and the words name the uses still out of reach or not measured.</summary>
    static WarningRecheck Warning(AccessFinding f, IReadOnlyList<AccessRow> beforeRows, IReadOnlyDictionary<string, RowStatus> rows, AccessUseWords names)
    {
        var members = beforeRows.Where(r => r.FindingId == f.FindingId).ToList();
        // a cause that was only ever likely is not what the warning named; a warning whose changes are proved only together has no other rows
        var named = members.Any(r => r.Likely is null) ? members.Where(r => r.Likely is null).ToList() : members;
        if (f.Shape == FindingShape.LikelyOnly) return LikelyWarning(f, members, rows, names);
        bool cleared = members.Count > 0 && named.All(r => rows.TryGetValue(r.Identity, out var s) && s.Cause == CauseStatus.Cleared);
        // a use's state: the worst of its rows' use states (still out of reach, then not measured, then works again)
        var byUse = members.GroupBy(r => AccessIdentity.Use(r.Use), StringComparer.Ordinal)
                           .Select(g => (Use: g.First().Use, State: g.Select(r => rows.TryGetValue(r.Identity, out var s) ? s.Use : UseStatus.NotMeasured)
                                                                .OrderBy(Rank).First()))
                           .OrderBy(x => AccessIdentity.Use(x.Use), StringComparer.Ordinal).ToList();
        int again = byUse.Count(x => x.State == UseStatus.WorksAgain), still = byUse.Count(x => x.State == UseStatus.StillOutOfReach),
            notMeasured = byUse.Count(x => x.State == UseStatus.NotMeasured);
        var parts = new List<string>();
        if (again > 0) parts.Add($"{again} work again");
        if (still > 0) parts.Add($"{still} still out of reach: {string.Join(", ", byUse.Where(x => x.State == UseStatus.StillOutOfReach).Select(x => names.Of(x.Use)))}");
        if (notMeasured > 0) parts.Add($"{notMeasured} not measured again: {string.Join(", ", byUse.Where(x => x.State == UseStatus.NotMeasured).Select(x => names.Of(x.Use)))}");
        string words = (cleared ? "This change no longer blocks any of its uses" : "This change still blocks, or was not measured again for, some of its uses")
                       + (parts.Count > 0 ? "; " + string.Join("; ", parts) : "") + ".";
        return new WarningRecheck(f.FindingId, cleared, again, still, notMeasured, words);

        static int Rank(UseStatus s) => s switch { UseStatus.StillOutOfReach => 0, UseStatus.NotMeasured => 1, _ => 2 };
    }
}

/// <summary>How an older saved result of another kind reads when reopened beside the access checks (plan 2.10): a result saved
/// by the distance check (strandprobe's STRANDED) is distance evidence only and is never rechecked by the access programs.</summary>
public static class AccessOlderResults
{
    /// <summary>The saved kinds that measured distances between objects only.</summary>
    public static readonly IReadOnlyList<string> DistanceKinds = ["STRANDED"];

    public static OlderResultLabel Label(string savedKind)
    {
        string kind = (savedKind ?? "").Split('@', '|')[0].Trim();
        if (DistanceKinds.Contains(kind, StringComparer.OrdinalIgnoreCase))
            return new(true, false, AccessSentences.OlderDistanceOnly.Text);
        if (AccessKinds.Parse(kind.ToUpperInvariant()) is not null)
            return new(false, true, "This result was saved by the access checks, which answer it row by row.");
        return new(false, false, $"This result was saved by a check of the kind {kind}, which does not measure whether a use can be reached.");
    }
}
