namespace SkyWright.Engine;

/// <summary>A recheck of an earlier join (plan 2.10, 13.6): every earlier row answered with its cause and its use kept apart, and
/// every earlier warning cleared only when every member's cause is measured cleared, its members' uses reported beside it.
/// <list type="bullet">
/// <item>One rule answers a row (<see cref="Answer"/>), for the later check itself (its base answers) and for a check that holds no answer for it; how many rows had none is said
/// (<see cref="AccessRecheckResult.Unanswered"/>). Only the check itself can look up whether an object a mod had placed is gone.</item>
/// <item>The use within reach now is cause cleared and works again. A cause proved again is cause still blocks, use still out of reach, with the step it stops at. A use now measured to fail
/// at a step past the one it was lost at, with its way there shown and where the cause alone repaired it, is cause cleared, use still out of reach. A use withheld at any step proves nothing of
/// the way before it. A row whose cause was not isolated and that now has isolated causes is reclassified and inherits no decision. Anything else, and a use the later result does not hold,
/// is not measured, with why: a missing row is never a repair.</item>
/// <item>Two results of other configuration identities are never compared: the refusal says what differs, and every row of
/// that check is not measured. Only the plugins named as the fix may differ between the two selections.</item>
/// </list></summary>
/// <summary>What a scan's own records say now of the object a cause had placed: that it is gone, in a sentence, or why that was not looked up. <c>Switch</c>: it is placed, and whether it is switched on is not known.</summary>
readonly record struct AccessCauseNow(string? Gone, string? NotLooked) { public bool Switch { get; init; } }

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
        var afterUses = new Dictionary<string, AccessUseResult>(AccessIdentity.Same);
        var repairs = new Dictionary<string, AccessRepairsFound>(AccessIdentity.Same);
        foreach (var r in afterResults)
        {
            var check = new AccessRepairCheck(r);
            foreach (var u in r.Uses.Where(u => u.Use.Kind == r.Kind)) repairs.TryAdd(AccessIdentity.Use(u.Use), check.Of(u));
        }
        foreach (var r in afterResults)
            foreach (var u in r.Uses.Where(u => u.Use.Kind == r.Kind)) afterUses.TryAdd(AccessIdentity.Use(u.Use), u);
        var answers = new Dictionary<string, AccessRow>(AccessIdentity.Same);
        foreach (var r in afterResults)
            foreach (var a in r.BaseAnswers) answers.TryAdd(a.Identity, a);
        int unanswered = 0;

        var rows = new SortedDictionary<string, RowStatus>(StringComparer.Ordinal);
        var members = new Dictionary<string, AccessMemberRecheck>(StringComparer.Ordinal);
        var handles = words.Handles(before.Rows); var sayWho = words.SaysWho(before.Rows);
        foreach (var row in before.Rows)
        {
            var check = row.Use.Kind == AccessCheckKind.NpcAccess ? npc : player;
            string useKey = AccessIdentity.Use(row.Use);
            AccessUseResult? now = check is null ? null : afterUses.GetValueOrDefault(useKey);
            bool other = check is not null && now is null && UnderAnotherPackage(row.Use, afterUses.Values);
            RowStatus? missing = check is not null && now is null ? Answer(row, null, null, Missing(other)) : null;
            RowStatus status;
            if (check is null) status = Answer(row, null, null, refusal?.Text ?? NotRun);
            // an answer that is there and holds no status is not one that is missing
            else if (answers.TryGetValue(row.Identity, out var a))
            {
                status = a.Status is not { } own ? Answer(row, null, null, AnswerUnread)
                       : MissedTheProof(own) && now is not null && Changed(row, now, words) is not null ? Answer(row, now, null, words: words) : Proved(row, own);
                // an older scan saved a list of guessed causes for a use it did not hold; every other reason of its own (a refusal, a switch that could not be read, a proof) stands
                if (missing is not null && SaysTheSame(status, Answer(row, null, null, GuessedMissing))) status = missing;
            }
            else { status = missing ?? Answer(row, now, repairs.GetValueOrDefault(useKey), words: words); unanswered++; }
            rows[row.Identity] = status;
            var state = status.Use switch
            {
                UseStatus.WorksAgain => AccessMemberState.ClearAgain,
                UseStatus.StillOutOfReach => AccessMemberState.StillBlocked,
                UseStatus.NoLongerPresent => AccessMemberState.NoLongerPresent,
                _ => missing is not null && SaysTheSame(status, missing) ? AccessMemberState.MissingFromLaterScan : AccessMemberState.NotMeasured,
            };
            // why nothing was measured where the check gave no later result is said once, in the check's words
            members[row.Identity] = new(row.Identity, state, words.Member(row, check is null && row.LikelyOnly is null ? status with { UseWhy = null } : status, state, now is { Outcome.Kind: not (AccessOutcomeKind.NotAssessed or AccessOutcomeKind.Accessible) } ? now.Outcome : null,
                                                                         notUsed.GetValueOrDefault(row.Use.Kind), other, sayWho.Contains(useKey))) { Reference = handles.GetValueOrDefault(useKey), FindingId = row.FindingId };
        }

        var warnings = before.Warnings.Select(f => Warning(f, before.Rows, rows, members, words, sayWho)).ToList();
        return new AccessRecheckResult(rows, warnings) { Refusal = refusal, FixPlugins = fixPlugins ?? [], Members = before.Rows.Select(r => members[r.Identity]).ToList(), Unanswered = unanswered };
    }

    /// <summary>A check's own answer; "no longer present" without its proof is not measured.</summary>
    static RowStatus Proved(AccessRow row, RowStatus s) =>
        s.Use == UseStatus.NoLongerPresent && string.IsNullOrWhiteSpace(s.UseWhy) ? Answer(row, null, null, AnswerUnread) with { Cause = s.Cause } : s;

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

    /// <summary>Why a use has no later answer where the later scan holds no result for it: only what is known, since a result that is not there shows no cause.</summary>
    internal static string Missing(bool otherPackage) => otherPackage ? $"{UseMissing} {OtherPackage}" : UseMissing;

    /// <summary>Whether the later scan lists the very NPC of this use doing the same at the same object under another package. A use that names no NPC or no package has none to compare.</summary>
    internal static bool UnderAnotherPackage(AccessUse use, IEnumerable<AccessUseResult> later) =>
        use is { Kind: AccessCheckKind.NpcAccess, OriginOrPackage: { } own } && !AccessActors.IsToken(use.ActorOrClass)
        && later.Any(u => u.Use.OriginOrPackage is { } its && !AccessIdentity.Same.Equals(its, own)
                          && AccessIdentity.Same.Equals(AccessIdentity.Use(u.Use with { OriginOrPackage = own }), AccessIdentity.Use(use)));

    /// <summary>What an older scan saved for a use with only likely repairs whose object a mod had changed, before that counted as gone. The answer alone does not say which other outcome it was; the scan's own result for the use does.</summary>
    static bool MissedTheProof(RowStatus s) => s is { Likely: LikelyAgain.OtherOutcome, Use: UseStatus.NotMeasured };

    static bool SaysTheSame(RowStatus a, RowStatus b) => a with { LastFailingStep = null } == b with { LastFailingStep = null };

    /// <summary>What a scan saved for a use it did not hold before the reason named only what is known.</summary>
    const string GuessedMissing = "This run does not hold the use: its target or its NPC is no longer placed, or its room was not scanned.";

    public const string UseMissing = "The later scan has no result for this use, which does not show that its way was cleared.",
                        OtherPackage = "It lists this interaction's NPC at the same object under a different package.",
                        NotRun = "This check was not run again.", AnswerUnread = "This run's own answer for the use holds no result that can be read.";

    /// <summary>A use that was lost with only likely repairs, by the use itself, whatever warning it is in now: each outcome in its own sentence; what a repair is worth is <paramref name="found"/>'s to say. It is no longer lost only where its way was measured
    /// open, and no change is said to block it still or to block it no longer, since none was shown to. <paramref name="missing"/>: why there is no later answer for it.</summary>
    public static RowStatus Likely(AccessRow row, AccessUseResult? now, AccessRepairsFound? found, string? missing = null, AccessWords? words = null)
    {
        RowStatus Said(LikelyAgain a, UseStatus use, string said, CauseStatus cause = CauseStatus.NotMeasured) =>
            new(cause, use) { Likely = a, CauseWhy = said, LastFailingStep = use == UseStatus.StillOutOfReach ? now!.Outcome.Step : row.Outcome.Step };
        const string NotKnown = "Whether it is still lost is not known: ";
        if (now is null) return Said(LikelyAgain.NotKnown, UseStatus.NotMeasured, NotKnown + missing);
        var o = now.Outcome;
        if (o.Kind == AccessOutcomeKind.Accessible) return Said(LikelyAgain.Open, UseStatus.WorksAgain, "No longer lost: its way was measured open. Which change had closed it was never confirmed.");
        if (o.Kind == AccessOutcomeKind.NotAssessed) return Said(LikelyAgain.NotKnown, UseStatus.NotMeasured, NotKnown + (o.Reason?.Sentence ?? "it was not settled."));
        // the object itself changed, as for a use with a proved cause: that says nothing of what had closed its way
        if (Changed(row, now, words) is { } changed) return Said(LikelyAgain.Gone, UseStatus.NoLongerPresent, NeverConfirmed) with { UseWhy = changed };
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

    /// <summary>What is said of the changes beside a use that was lost with only likely repairs and is gone now.</summary>
    internal const string NeverConfirmed = "Which change had closed its way was never confirmed.";

    /// <summary>How a mod changed the object itself, where that is what the later scan found; null: it found something else, or does not say what.</summary>
    static string? Changed(AccessRow row, AccessUseResult now, AccessWords? words) =>
        now.Outcome.Kind != AccessOutcomeKind.StateChanged ? null : words is null ? now.Outcome.Words(row.Use.Target) : words.NotLost(now);

    /// <summary>What a later scan says of an earlier row: the one rule, whoever asks. <paramref name="now"/> null: the scan holds no such use, and <paramref name="missing"/> says why. <paramref name="gone"/>
    /// looks up whether the object the cause had placed is no longer in its room, or says why it could not; null: nobody could look. <paramref name="words"/>: the modder's names, where the caller has them.</summary>
    internal static RowStatus Answer(AccessRow row, AccessUseResult? now, AccessRepairsFound? found, string? missing = null, Func<AccessCauseNow>? gone = null, AccessWords? words = null)
    {
        if (now is null) missing ??= UseMissing;
        if (row.LikelyOnly is not null) return Likely(row, now, found, missing, words);
        if (now is null) return new(CauseStatus.NotMeasured, UseStatus.NotMeasured, missing) { LastFailingStep = row.Outcome.Step };
        var o = now.Outcome;
        // the object itself changed: no change is credited with clearing the way
        if (Changed(row, now, words) is { } changed)
            return new(CauseStatus.NotMeasured, UseStatus.NoLongerPresent, changed) { LastFailingStep = row.Outcome.Step };
        var look = row.Cause != AccessIdentity.UnknownCause && gone is not null ? gone() : default;
        string? looked = look.NotLooked is null ? null : $"Whether the object it had placed is gone was not looked up: {look.NotLooked}.";
        // an object that may stand there is not in the way that was measured, so that way shows nothing of it
        if (o.Kind == AccessOutcomeKind.Accessible)
            return look.Switch ? new(CauseStatus.NotMeasured, UseStatus.NotMeasured, "The way was measured open as if that object were not there.") { CauseWhy = looked, LastFailingStep = row.Outcome.Step } : new(CauseStatus.Cleared, UseStatus.WorksAgain);
        bool settled = o.Kind != AccessOutcomeKind.NotAssessed, lost = AccessCauses.IsLoss(now), past = Passed(row.Use, row.Outcome.Step, o.Step);
        // one way to use it lost and another still open is a use that works
        bool works = o.Kind == AccessOutcomeKind.PreservedWithLostOption;
        // the row says the same whoever asks; a warning puts the step in the modder's words (AccessWords.Member)
        string stops = $"it now stops at {o.Step}";
        RowStatus As(CauseStatus cause, string? why = null) =>
            new(cause, works ? UseStatus.WorksAgain : settled ? UseStatus.StillOutOfReach : UseStatus.NotMeasured, works ? null : settled ? stops : o.Reason?.Sentence ?? "The scan gives no reason why the use was not measured.")
            { LastFailingStep = settled && cause != CauseStatus.NotMeasured ? o.Step : row.Outcome.Step, CauseWhy = why };
        bool known = row.Cause != AccessIdentity.UnknownCause;
        var (blocks, likely) = settled && found is not null ? AccessCauses.Standing(found, row.Use.Target, known ? row.Cause : null) : (false, null);
        if (!known) return As(blocks ? CauseStatus.Reclassified : lost ? CauseStatus.StillBlocks : CauseStatus.NotMeasured, row.Unusable is { Count: > 0 } bad ? "In the earlier result, " + string.Join(" Also, ", bad) : null);
        if (blocks) return As(CauseStatus.StillBlocks, look.Switch ? $"This scan took the object it had placed as there: {look.NotLooked}." : null);
        if (lost && likely is not null) return RowStatus.NotShown(row, likely, UseStatus.StillOutOfReach, stops, o.Step);
        // what the earlier scan had shown of the change by itself
        string? alone = row.Likely is null ? null
            : row.ProvedTogether is { Count: > 0 } sets ? $"The earlier scan proved only that it blocks the use together with {string.Join(", or with ", sets.Select(set => string.Join(" and ", set.Where(x => x.Cause != row.Cause).Select(AccessRepairWords.Name))))}; alone it was only likely to."
            : "The earlier scan found it only likely to block the use.";
        // a measured absence, whatever became of the use
        if (look.Gone is not null) return As(CauseStatus.Cleared, alone is null ? look.Gone : $"{look.Gone} {alone}");
        const string open = "Whether this change still blocks it is not known: ";
        if (!settled) return As(CauseStatus.NotMeasured, Both(past ? $"{open}this scan could not tell {Place(o.Step)}, and getting that far does not show the way before it open." : null));
        if (row.Likely is not null) return As(CauseStatus.NotMeasured, Both(null));
        // the later scan proves that undoing only the other changes of the row's repair now clears the way: the row's own change is no longer in it
        var rest = row.OtherUnits.Select(u => u.Cause).ToHashSet(AccessIdentity.Same);
        if (known && rest.Count > 0 && found?.Proved.Any(r => r.Units.All(u => rest.Contains(u.Cause))) == true) return As(CauseStatus.Cleared);
        if (row.OtherUnits.Count > 0) return As(CauseStatus.NotMeasured, Both(open + "the earlier scan showed it to block only together with other changes."));
        if (!past) return As(CauseStatus.NotMeasured, Both(open + "the use is still stopped no further on, and this scan found no repair with this change."));
        // the use now fails past the step it was lost at, on a way that is shown, and the row's cause alone repaired it: that cause no longer blocks
        return now.WayNotProved is { } held ? As(CauseStatus.NotMeasured, Both(open + held.Sentence)) : As(CauseStatus.Cleared);

        string? Both(string? why) => string.Join(" ", new[] { why, alone, looked }.OfType<string>()) is { Length: > 0 } all ? all : null;
    }

    public const string Absent = "The object it had placed is no longer there.", SwitchedOff = "The object it had placed is switched off when the room loads.";

    static string Place(AccessStep step) => step switch
    {
        AccessStep.OnTheWay => "whether the way there is open",
        AccessStep.WalkingGroundAtUsePoint => "whether there is navmesh to stand on at the target",
        AccessStep.BodyRoomAtEntry => "whether there is room to stand at the target",
        AccessStep.SweepIntoSeat => "whether the way into the seat is clear",
        AccessStep.StanceReached => "whether there is a place to use it from",
        AccessStep.AimLine => "whether it can be aimed at",
        AccessStep.Completion => "whether the use completes",
        _ => "where the walk starts",
    };

    static bool Passed(AccessUse use, AccessStep lostAt, AccessStep now)
    {
        var cls = AccessKinds.ClassOf(use.Kind);
        return AccessSteps.Belongs(cls, lostAt) && AccessSteps.Belongs(cls, now) && AccessSteps.Past(cls, lostAt, now);
    }

    /// <summary>An earlier warning that named no proved change: never cleared; each outcome once, with its uses.</summary>
    static WarningRecheck LikelyWarning(AccessFinding f, IReadOnlyList<AccessRow> members, IReadOnlyDictionary<string, RowStatus> rows, AccessWords text)
    {
        var said = members.Select(r => (Row: r, S: rows.TryGetValue(r.Identity, out var s) ? s : Likely(r, null, null, UseMissing))).ToList();
        int Uses(UseStatus u) => said.Count(x => x.S.Use == u);
        static string Phrase(LikelyAgain a) => a switch
        {
            LikelyAgain.StillUnconfirmed => "still lost, the likely repair still unconfirmed",
            LikelyAgain.NowProved => "still lost, a repair now proved",
            LikelyAgain.Unusable => "still lost, what was tried could not be used",
            LikelyAgain.NoneNow => "still lost, no likely repair found now",
            LikelyAgain.AnotherNow => "still lost, another repair likely now",
            LikelyAgain.Open => "no longer lost",
            LikelyAgain.Gone => "no longer there to use in the same way",
            LikelyAgain.OtherOutcome => "not counted as lost to these mods now, and not measured open",
            _ => "not known whether still lost",
        };
        string words = string.Join("; ", said.GroupBy(x => x.S.Use == UseStatus.NoLongerPresent ? LikelyAgain.Gone : x.S.Likely ?? LikelyAgain.NotKnown).OrderBy(g => g.Key)
            .Select(g => $"{g.Count()} {Phrase(g.Key)}: {text.Listed(g.Select(x => x.Row))}")) + ".";
        return new WarningRecheck(f.FindingId, false, Uses(UseStatus.WorksAgain), Uses(UseStatus.StillOutOfReach), Uses(UseStatus.NotMeasured), words) { UsesGone = Uses(UseStatus.NoLongerPresent) };
    }

    /// <summary>One earlier warning: cleared only when every member row's cause is measured cleared; its members' uses counted
    /// once each, and the words give each use that did not come back with its own reason.</summary>
    static WarningRecheck Warning(AccessFinding f, IReadOnlyList<AccessRow> beforeRows, IReadOnlyDictionary<string, RowStatus> rows,
                                  IReadOnlyDictionary<string, AccessMemberRecheck> answers, AccessWords text, IReadOnlySet<string> sayWho)
    {
        var members = beforeRows.Where(r => r.FindingId == f.FindingId).ToList();
        // a cause that was only ever likely is not what the warning named; a warning whose changes are proved only together has no other rows
        var named = members.Any(r => r.Likely is null) ? members.Where(r => r.Likely is null).ToList() : members;
        if (f.Shape == FindingShape.LikelyOnly) return LikelyWarning(f, members, rows, text);
        bool cleared = members.Count > 0 && named.All(r => rows.TryGetValue(r.Identity, out var s) && s.Cause == CauseStatus.Cleared);
        // a use's state: the worst of its rows' use states (still out of reach, then not measured, no longer present, works again)
        var byUse = members.GroupBy(r => AccessIdentity.Use(r.Use), StringComparer.Ordinal)
                           .Select(g => g.Select(r => (r.Identity, Row: r, Use: g.Key, State: rows.TryGetValue(r.Identity, out var s) ? s.Use : UseStatus.NotMeasured))
                                         .OrderBy(x => Rank(x.State)).ThenBy(x => x.Identity, StringComparer.Ordinal).First())
                           .OrderBy(x => x.Identity, StringComparer.Ordinal).ToList();
        int again = byUse.Count(x => x.State == UseStatus.WorksAgain), still = byUse.Count(x => x.State == UseStatus.StillOutOfReach),
            notMeasured = byUse.Count(x => x.State == UseStatus.NotMeasured);
        // what is known of the change for each of them: proved to block again for one of its rows, or measured cleared for all, or neither; null: it was never proved for this one
        var changes = named.GroupBy(r => AccessIdentity.Use(r.Use), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(r => rows.GetValueOrDefault(r.Identity)?.Cause ?? CauseStatus.NotMeasured).ToList(), StringComparer.Ordinal);
        CauseStatus? Of(string use) => !changes.TryGetValue(use, out var s) ? null : s.Contains(CauseStatus.StillBlocks) ? CauseStatus.StillBlocks : s.All(x => x == CauseStatus.Cleared) ? CauseStatus.Cleared : CauseStatus.NotMeasured;
        var blocking = f.Units.Where(u => named.Any(r => AccessIdentity.Same.Equals(r.Identity, AccessIdentity.Row(r.Use, u.Cause)) && rows.GetValueOrDefault(r.Identity)?.Cause == CauseStatus.StillBlocks)).ToList();
        string words = text.Rechecked(f, cleared, blocking, byUse.Select(x => (x.State, Of(x.Use))).ToList(), byUse.Where(x => x.State != UseStatus.WorksAgain).OrderBy(x => Rank(x.State)).Select(x => (x.Row, answers[x.Identity], sayWho.Contains(x.Use))).ToList());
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
