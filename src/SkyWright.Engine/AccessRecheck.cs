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
/// that check is not measured. Only the plugins named as the fix may differ between the two selections.</item>
/// </list></summary>
public static class AccessRecheck
{
    public static AccessRecheckResult Of(AccessJoinResult before, AccessCheckResult? npcAfter, AccessCheckResult? playerAfter, AccessNames? names = null,
                                         IReadOnlyList<string>? fixPlugins = null)
    {
        var words = AccessWords.Of((names ?? AccessNames.None).WithEarlier(before), before.Warnings);
        AccessSentence? refusal = null;
        var notUsed = new Dictionary<AccessCheckKind, string>();
        AccessCheckResult? Usable(AccessCheckResult? after, AccessCheckKind kind, AccessConfigurationIdentity? earlier)
        {
            string check = kind == AccessCheckKind.NpcAccess ? "NPC check" : "player check";
            if (after is null || after.Kind != kind)
            {
                notUsed[kind] = $"The {check} left no later result to compare, so whether the approach is clear is still open.";
                return null;
            }
            if (earlier is not null && after.Configuration is not null && AccessConfigurationIdentity.RefuseComparison(earlier, after.Configuration, fixPlugins ?? []) is { } r)
            {
                refusal ??= r;
                notUsed[kind] = r.Text;
                return null;
            }
            return after;
        }
        var npc = Usable(npcAfter, AccessCheckKind.NpcAccess, before.NpcConfiguration);
        var player = Usable(playerAfter, AccessCheckKind.PlayerAccess, before.PlayerConfiguration);
        var afterResults = new[] { npc, player }.OfType<AccessCheckResult>().ToList();
        var afterRows = AccessCauses.Findings(afterResults).Rows;
        var afterRowIds = afterRows.Select(r => r.Identity).ToHashSet(AccessIdentity.Same);
        var afterUses = new Dictionary<string, AccessUseResult>(AccessIdentity.Same);
        foreach (var r in afterResults)
            foreach (var u in r.Uses.Where(u => u.Use.Kind == r.Kind)) afterUses.TryAdd(AccessIdentity.Use(u.Use), u);
        var answers = new Dictionary<string, AccessRow>(AccessIdentity.Same);
        foreach (var r in afterResults)
            foreach (var a in r.BaseAnswers.Where(a => a.Status is not null)) answers.TryAdd(a.Identity, a);

        var rows = new SortedDictionary<string, RowStatus>(StringComparer.Ordinal);
        var members = new Dictionary<string, AccessMemberRecheck>(StringComparer.Ordinal);
        foreach (var row in before.Rows)
        {
            var check = row.Use.Kind == AccessCheckKind.NpcAccess ? npc : player;
            string useKey = AccessIdentity.Use(row.Use);
            AccessUseResult? now = check is null ? null : afterUses.GetValueOrDefault(useKey);
            bool answered = false;
            RowStatus status;
            if (check is null) status = NotMeasured(row);
            else if (answers.TryGetValue(row.Identity, out var a)) { status = Proved(row, a.Status!); answered = true; }
            else status = now is null ? NotMeasured(row)
                : Answer(row, now, afterRowIds.Contains(row.Identity),
                         afterRows.Any(r => AccessIdentity.Same.Equals(AccessIdentity.Use(r.Use), useKey) && r.Cause != AccessIdentity.UnknownCause),
                         RestIsEnough(row, afterRows.Where(r => AccessIdentity.Same.Equals(AccessIdentity.Use(r.Use), useKey))), words);
            rows[row.Identity] = status;
            var state = status.Use switch
            {
                UseStatus.WorksAgain => AccessMemberState.ClearAgain,
                UseStatus.StillOutOfReach => AccessMemberState.StillBlocked,
                UseStatus.NoLongerPresent => AccessMemberState.NoLongerPresent,
                _ => check is not null && !answered && now is null ? AccessMemberState.MissingFromLaterScan : AccessMemberState.NotMeasured,
            };
            members[row.Identity] = new(row.Identity, state, words.Member(row, status, state, now is not null && AccessCauses.IsLoss(now) ? now.Outcome : null,
                                                                         notUsed.GetValueOrDefault(row.Use.Kind)));
        }

        var warnings = before.Warnings.Select(f => Warning(f, before.Rows, rows, members, words)).ToList();
        return new AccessRecheckResult(rows, warnings) { Refusal = refusal, FixPlugins = fixPlugins ?? [], Members = before.Rows.Select(r => members[r.Identity]).ToList() };
    }

    /// <summary>A check's own answer; "no longer present" without its proof is not measured.</summary>
    static RowStatus Proved(AccessRow row, RowStatus s) =>
        s.Use == UseStatus.NoLongerPresent && string.IsNullOrWhiteSpace(s.UseWhy) ? NotMeasured(row) with { Cause = s.Cause } : s;

    /// <summary>A recheck refused across configuration identities (plan 2.10): the two-part sentence of
    /// <see cref="AccessConfigurationIdentity.RefuseComparison"/>, or null when it may run. A result that names no
    /// configuration cannot be compared either.</summary>
    public static AccessSentence? Refusal(AccessCheckResult before, AccessCheckResult after, IReadOnlyList<string>? fixPlugins = null)
    {
        if (before.Kind != after.Kind)
            return new("The two results are of two different access checks.", AccessConfigurationIdentity.SideBySideOpen);
        if (before.Configuration is null || after.Configuration is null)
            return new($"The {(before.Configuration is null ? "earlier" : "later")} result does not name the configuration it ran on.", AccessConfigurationIdentity.SideBySideOpen);
        return AccessConfigurationIdentity.RefuseComparison(before.Configuration, after.Configuration, fixPlugins ?? []);
    }

    static RowStatus NotMeasured(AccessRow row) =>
        new(CauseStatus.NotMeasured, UseStatus.NotMeasured) { LastFailingStep = row.Outcome.Step };

    static RowStatus Answer(AccessRow row, AccessUseResult now, bool sameRowStill, bool nowHasIsolatedCause, bool restIsEnough, AccessWords words)
    {
        var o = now.Outcome;
        string? Why(AccessOutcome x) => x.Kind switch
        {
            AccessOutcomeKind.NotAssessed => x.Reason?.Sentence,
            AccessOutcomeKind.Accessible or AccessOutcomeKind.PreservedWithLostOption => null,
            _ => words.Now(now.Use, now.Cell, x.Step),
        };
        // the object itself changed: no change is credited with clearing the way
        if (o.Kind == AccessOutcomeKind.StateChanged) return new(CauseStatus.NotMeasured, UseStatus.NoLongerPresent, words.NotLost(now)) { LastFailingStep = row.Outcome.Step };
        if (o.Kind == AccessOutcomeKind.Accessible) return new(CauseStatus.Cleared, UseStatus.WorksAgain);
        if (sameRowStill) return new(CauseStatus.StillBlocks, UseStatus.StillOutOfReach, Why(o)) { LastFailingStep = o.Step };
        if (row.Cause == AccessIdentity.UnknownCause)
            return nowHasIsolatedCause ? new RowStatus(CauseStatus.Reclassified, UseState(o), Why(o)) { LastFailingStep = row.Outcome.Step }
                                       : Unanswered();
        // the use now passes the step it was lost at, and the row's cause alone repaired it: that cause no longer blocks
        if (row.OtherUnits.Count == 0 && Passed(row.Use, row.Outcome.Step, o.Step))
            return new RowStatus(CauseStatus.Cleared, UseState(o), Why(o)) { LastFailingStep = o.Kind == AccessOutcomeKind.NotAssessed ? row.Outcome.Step : o.Step };
        if (restIsEnough) return new RowStatus(CauseStatus.Cleared, UseState(o), Why(o)) { LastFailingStep = o.Step };
        return Unanswered();

        // the row's cause is not answered; the use is as measured now, with its reason
        RowStatus Unanswered() => new(CauseStatus.NotMeasured, UseState(o), Why(o)) { LastFailingStep = o.Kind == AccessOutcomeKind.NotAssessed ? row.Outcome.Step : o.Step };
    }

    /// <summary>Whether the later result proves that undoing only the other changes of the row's repair now clears the way: the
    /// row's own change is then no longer in it, whether or not the way is clear.</summary>
    static bool RestIsEnough(AccessRow row, IEnumerable<AccessRow> now)
    {
        var rest = row.OtherUnits.Select(u => u.Cause).ToHashSet(AccessIdentity.Same);
        return now.Any(r => rest.Contains(r.Cause) && r.OtherUnits.All(u => rest.Contains(u.Cause)));
    }

    static UseStatus UseState(AccessOutcome o) =>
        o.Kind is AccessOutcomeKind.Accessible or AccessOutcomeKind.PreservedWithLostOption ? UseStatus.WorksAgain
        : o.Kind == AccessOutcomeKind.NotAssessed ? UseStatus.NotMeasured
        : UseStatus.StillOutOfReach;

    static bool Passed(AccessUse use, AccessStep lostAt, AccessStep now)
    {
        var cls = AccessKinds.ClassOf(use.Kind);
        return AccessSteps.Belongs(cls, lostAt) && AccessSteps.Belongs(cls, now) && AccessSteps.Index(cls, now) > AccessSteps.Index(cls, lostAt);
    }

    /// <summary>One earlier warning: cleared only when every member row's cause is measured cleared; its members' uses counted
    /// once each, and the words give each use that did not come back with its own reason.</summary>
    static WarningRecheck Warning(AccessFinding f, IReadOnlyList<AccessRow> beforeRows, IReadOnlyDictionary<string, RowStatus> rows,
                                  IReadOnlyDictionary<string, AccessMemberRecheck> answers, AccessWords text)
    {
        var members = beforeRows.Where(r => r.FindingId == f.FindingId).ToList();
        bool cleared = members.Count > 0 && members.All(r => rows.TryGetValue(r.Identity, out var s) && s.Cause == CauseStatus.Cleared);
        // a use's state: the worst of its rows' use states (still out of reach, then not measured, no longer present, works again)
        var byUse = members.GroupBy(r => AccessIdentity.Use(r.Use), StringComparer.Ordinal)
                           .Select(g => g.Select(r => (r.Identity, State: rows.TryGetValue(r.Identity, out var s) ? s.Use : UseStatus.NotMeasured))
                                         .OrderBy(x => Rank(x.State)).ThenBy(x => x.Identity, StringComparer.Ordinal).First())
                           .OrderBy(x => x.Identity, StringComparer.Ordinal).ToList();
        int again = byUse.Count(x => x.State == UseStatus.WorksAgain), still = byUse.Count(x => x.State == UseStatus.StillOutOfReach),
            notMeasured = byUse.Count(x => x.State == UseStatus.NotMeasured);
        string words = text.Rechecked(f, cleared, again, byUse.Where(x => x.State != UseStatus.WorksAgain).OrderBy(x => Rank(x.State)).Select(x => answers[x.Identity].Words).ToList());
        return new WarningRecheck(f.FindingId, cleared, again, still, notMeasured, words) { UsesGone = byUse.Count(x => x.State == UseStatus.NoLongerPresent) };

        static int Rank(UseStatus s) => s switch { UseStatus.StillOutOfReach => 0, UseStatus.NotMeasured => 1, UseStatus.NoLongerPresent => 2, _ => 3 };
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
