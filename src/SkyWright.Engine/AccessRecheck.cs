namespace SkyWright.Engine;

/// <summary>A recheck of an earlier join (plan 2.10, 13.6): every earlier row answered with its cause and its use kept apart, and
/// every earlier warning cleared only when every member's cause is measured cleared, its members' uses reported beside it. Changes that were proved only together are cleared only together (<see cref="Joint"/>).
/// <list type="bullet">
/// <item>One rule answers a row (<see cref="Answer"/>), for the later check itself (its base answers) and for a check that holds no answer for it; how many rows had none is said
/// (<see cref="AccessRecheckResult.Unanswered"/>). Only the check itself can look up whether an object a mod had placed is gone. That an object hangs on a switch
/// that could not be read is kept in the later result (<see cref="AccessCheckResult.SwitchesNotRead"/>), and no way measured open repairs anything of such an object, whoever asks.</item>
/// <item>The use within reach now is cause cleared and works again. A cause proved again is cause still blocks, use still out of reach, with the step it stops at. A use now measured to fail
/// at a step past the one it was lost at, with its way there shown and where the cause alone repaired it, is cause cleared, use still out of reach. A use withheld at any step proves nothing of
/// the way before it. A row whose cause was not isolated and that now has isolated causes is reclassified and inherits no decision. Anything else, and a use the later result does not hold,
/// is not measured, with why: a missing row is never a repair.</item>
/// <item>Two results of other configuration identities are never compared: the refusal says what differs, and every row of
/// that check is not measured. Only the plugins named as the fix may differ between the two selections.</item>
/// </list></summary>
/// <summary>What a scan's own records say now of the object a cause had placed: that it is gone, in a sentence, or why that was not looked up. <c>Unknown</c>: the sentence that says it may be there and why that is not known. <c>Beside</c>: the same of a change the row names beside its cause.</summary>
readonly record struct AccessCauseNow(string? Gone, string? NotLooked) { public string? Unknown { get; init; } public string? Beside { get; init; }
    /// <summary>Of a navmesh edit: the evidence that it was put back, or the sentence that says why that is not shown.</summary>
    public AccessNavmeshMatch? Navmesh { get; init; } public string? NotShown { get; init; } }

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
                       : MissedTheProof(own) && now is not null && Changed(row, now, words) is not null ? Answer(row, now, null, words: words) : WithEvidence(before, row, check, Saved(before, row, check, Proved(row, own)));
                // an older scan saved a list of guessed causes for a use it did not hold; every other reason of its own (a refusal, a switch that could not be read, a proof) stands
                if (missing is not null && SaysTheSame(status, Answer(row, null, null, GuessedMissing))) status = missing;
            }
            else
            {
                bool credited = now is not null && now.Outcome.Kind is not (AccessOutcomeKind.NotAssessed or AccessOutcomeKind.OnlyCreatures) && (now.Outcome.Kind == AccessOutcomeKind.Accessible || Passed(row.Use, row.Outcome.Step, now.Outcome.Step) || RestRepairs(row, repairs.GetValueOrDefault(useKey)));
                status = missing ?? Answer(row, now, repairs.GetValueOrDefault(useKey), gone: () => Kept(before, row, check, credited), words: words); unanswered++;
            }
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
                                                                         notUsed.GetValueOrDefault(row.Use.Kind), other, sayWho.Contains(useKey), now?.Outcome.Reason) + words.AlsoInRoomOnly(now, state)) { Reference = handles.GetValueOrDefault(useKey), FindingId = row.FindingId };
        }

        var warnings = before.Warnings.Select(f => Warning(f, before.Rows, rows, members, words, sayWho, u => (afterUses.GetValueOrDefault(u), repairs.GetValueOrDefault(u)),
            k => afterResults.FirstOrDefault(r => r.Kind == k)?.SwitchesNotRead ?? [])).ToList();
        // a warning about how a way stands now is answered by how the same way stands in the later scan, and by nothing else
        var current = before.CurrentWarnings.Select(w => words.CurrentAgain(w, afterUses.GetValueOrDefault(AccessIdentity.Use(w.Result.Use)), npc is null ? refusal?.Text ?? notUsed.GetValueOrDefault(AccessCheckKind.NpcAccess) ?? NotRun : null)).ToList();
        return new AccessRecheckResult(rows, warnings) { Current = current, Refusal = refusal, NotCompared = refusal is null ? null : Unused(npc, player), FixPlugins = fixPlugins ?? [], Members = before.Rows.Select(r => members[r.Identity]).ToList(), Unanswered = unanswered };
    }

    /// <summary>The checks that gave a comparison no later result.</summary>
    internal static IReadOnlyList<AccessCheckKind> Unused(AccessCheckResult? npc, AccessCheckResult? player) => [.. npc is null ? new[] { AccessCheckKind.NpcAccess } : [], .. player is null ? new[] { AccessCheckKind.PlayerAccess } : []];

    /// <summary>A check's own answer; "no longer present" without its proof is not measured.</summary>
    static RowStatus Proved(AccessRow row, RowStatus s) =>
        s.Use == UseStatus.NoLongerPresent && string.IsNullOrWhiteSpace(s.UseWhy) ? Answer(row, null, null, AnswerUnread) with { Cause = s.Cause == CauseStatus.Cleared ? CauseStatus.NotMeasured : s.Cause } : s;

    /// <summary>The later result's own answer, with its word that the change no longer blocks taken only where something shows it. An interaction that works again or is still out of reach was measured. One that was not settled shows nothing of the change:
    /// only the records do, for an object the change had added, whose switch could be read. One whose object is gone shows nothing of the change either way.</summary>
    static RowStatus WithEvidence(AccessJoinResult before, AccessRow row, AccessCheckResult later, RowStatus s)
    {
        // a navmesh called put back is one only by the state this row itself kept: two states of the later result that agree with each other show nothing
        if (s.Units?.Any(u => u is { State: AccessUnitState.PutBack } && !AccessNavmeshProof.Holds(before.Warnings, row, u.Unit, u.Navmesh)) == true)
            s = s with { Units = [.. s.Units.Select(u => u is { State: AccessUnitState.PutBack } && !AccessNavmeshProof.Holds(before.Warnings, row, u.Unit, u.Navmesh) ? new AccessUnitNow(u.Unit, AccessUnitState.NotKnown) { Why = AccessNavmeshProof.NotTheEarlier } : u)] };
        if (SaysPutBack(s))
        {
            var edit = before.Warnings.FirstOrDefault(w => w.FindingId == row.FindingId)?.Impacts.Where(i => AccessIdentity.Same.Equals(AccessIdentity.Use(i.Use), AccessIdentity.Use(row.Use))).SelectMany(i => i.Repairs).SelectMany(r => r)
                             .FirstOrDefault(u => AccessNavmeshProof.IsEdit(u) && AccessIdentity.SameSlot.Equals(u.Cause, row.Cause));
            if (s is { Cause: CauseStatus.Cleared, Use: not UseStatus.NoLongerPresent } && edit is not null && AccessNavmeshProof.Holds(before.Warnings, row, edit.Identity, s.Navmesh)) return s;
            return s with { Cause = s.Cause == CauseStatus.Cleared ? CauseStatus.NotMeasured : s.Cause, CauseWhy = AccessNavmeshProof.NotTheEarlier, Navmesh = null };
        }
        if (s.Cause != CauseStatus.Cleared || s.Use is UseStatus.WorksAgain or UseStatus.StillOutOfReach) return s;
        if (s.Use == UseStatus.NoLongerPresent) return s with { Cause = CauseStatus.NotMeasured, CauseWhy = null };
        string? unread = later.SwitchesNotRead?.FirstOrDefault(x => AccessIdentity.SameSlot.Equals(x.Reference, row.Cause))?.Said;
        if (unread is null && FromRecords(s) && Earlier(before, row).FirstOrDefault(u => AccessIdentity.SameSlot.Equals(u.Cause, row.Cause)) is { Kind: RepairUnitKind.PlacedReference, Undo: UndoKind.ReferenceRemoved }) return s;
        return s with { Cause = CauseStatus.NotMeasured, CauseWhy = $"{ChangeNotKnown}{(unread is null ? ": the later scan did not settle this interaction, and its result does not show that the change is gone." : ". " + unread)}" };
    }

    /// <summary>Whether the answer rests on the records of the object the change had placed: deleted, or switched off when its room loads.</summary>
    static bool FromRecords(RowStatus s) => s.CauseWhy is { } why && (why.StartsWith(Absent, StringComparison.Ordinal) || why.StartsWith(SwitchedOff, StringComparison.Ordinal) || why.StartsWith(AccessNavmeshProof.PutBack, StringComparison.Ordinal));

    /// <summary>Whether the answer says that a navmesh edit was put back, by its sentence or by the evidence beside it.</summary>
    internal static bool SaysPutBack(RowStatus s) => s.Navmesh is not null || s.CauseWhy?.StartsWith(AccessNavmeshProof.PutBack, StringComparison.Ordinal) == true;

    /// <summary>The changes the earlier warnings name, those of the row's own warning first.</summary>
    static IEnumerable<RepairUnit> Earlier(AccessJoinResult before, AccessRow row) =>
        before.Warnings.Where(w => w.FindingId == row.FindingId).Concat(before.Warnings).SelectMany(w => w.Units.Concat((w.LikelyRepairs ?? []).SelectMany(r => r.Units)));

    const string ChangeNotKnown = "Whether this change still blocks it is not known";

    /// <summary>What a later result keeps of the objects a row names, where the scan gave no answer for the row: which of them hang on a switch that could not be read. A result that does not say which switches could not
    /// be read leaves that open for every placed object it would credit (<paramref name="credited"/>).</summary>
    static AccessCauseNow Kept(AccessJoinResult before, AccessRow row, AccessCheckResult later, bool credited)
    {
        var known = Earlier(before, row).ToList();
        string? Unknown(string cause)
        {
            if (later.SwitchesNotRead is { } list) return list.FirstOrDefault(x => AccessIdentity.SameSlot.Equals(x.Reference, cause))?.Said;
            if (!credited || cause == AccessIdentity.UnknownCause || cause.StartsWith(AccessIdentity.MeshCausePrefix, StringComparison.Ordinal)) return null;
            var unit = known.Concat(Beside(row)).FirstOrDefault(u => AccessIdentity.SameSlot.Equals(u.Cause, cause));
            return unit is { Kind: not RepairUnitKind.PlacedReference } ? null
                : $"Whether {(unit is null ? cause : AccessRepairWords.Name(unit))} is there when the room loads is not known: that result does not say which switches could not be read. Scan again to find out.";
        }
        return new() { Unknown = Unknown(row.Cause), Beside = Beside(row).Select(u => Unknown(u.Cause)).FirstOrDefault(x => x is not null) };
    }

    /// <summary>The changes a row names besides its own: those it was proved with, and for a use with no proved repair the likely ones.</summary>
    internal static IEnumerable<RepairUnit> Beside(AccessRow row) =>
        row.OtherUnits.Concat((row.ProvedTogether ?? []).SelectMany(x => x)).Concat((row.LikelyOnly ?? []).SelectMany(x => x)).Where(u => !AccessIdentity.SameSlot.Equals(u.Cause, row.Cause));

    /// <summary>The answer a later result was saved with. One that does not say which switches could not be read was not asked, so its word that a use works again, or that a placed object no longer blocks because the
    /// way was measured, is not repeated; that an object is deleted or switched off was read from the records and stands, and so does everything that still blocks.</summary>
    static RowStatus Saved(AccessJoinResult before, AccessRow row, AccessCheckResult later, RowStatus said)
    {
        bool again = said.Use == UseStatus.WorksAgain, cleared = said.Cause == CauseStatus.Cleared && !FromRecords(said);
        if (later.SwitchesNotRead is not null || !again && !cleared) return said;
        var kept = Kept(before, row, later, credited: true);
        if ((kept.Unknown ?? kept.Beside) is not { } unknown) return said;
        return said with { Cause = cleared ? CauseStatus.NotMeasured : said.Cause, Use = again ? UseStatus.NotMeasured : said.Use, UseWhy = again ? OpenNotKnown : said.UseWhy, CauseWhy = unknown,
                           LastFailingStep = again ? row.Outcome.Step : said.LastFailingStep, Likely = again && said.Likely is not null ? LikelyAgain.NotKnown : said.Likely };
    }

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
        && later.Any(u => u.Use.OriginOrPackage is { } its && !AccessIdentity.SameSlot.Equals(its, own)
                          && AccessIdentity.Same.Equals(AccessIdentity.Use(u.Use with { OriginOrPackage = own }), AccessIdentity.Use(use)));

    /// <summary>What an older scan saved for a use with only likely repairs whose object a mod had changed, before that counted as gone. The answer alone does not say which other outcome it was; the scan's own result for the use does.</summary>
    static bool MissedTheProof(RowStatus s) => s is { Likely: LikelyAgain.OtherOutcome, Use: UseStatus.NotMeasured };

    static bool SaysTheSame(RowStatus a, RowStatus b) => a with { LastFailingStep = null } == b with { LastFailingStep = null };

    /// <summary>What a scan saved for a use it did not hold before the reason named only what is known.</summary>
    const string GuessedMissing = "This run does not hold the use: its target or its NPC is no longer placed, or its room was not scanned.";

    /// <summary>Why a later answer without a readable state of its own clears nothing.</summary>
    public const string StateUnread = "The later scan does not say how the way stands now, which does not show that it was cleared.";

    public const string UseMissing = "The later scan has no result for this use, which does not show that its way was cleared.",
                        OtherPackage = "It lists this interaction's NPC at the same object under a different package.",
                        NotRun = "This check was not run again.", OpenNotKnown = "The way was measured open, and whether that object stands in it is not known.", AnswerUnread = "This run's own answer for the use holds no result that can be read.";

    /// <summary>A use that was lost with only likely repairs, by the use itself, whatever warning it is in now: each outcome in its own sentence; what a repair is worth is <paramref name="found"/>'s to say. It is no longer lost only where its way was measured
    /// open, and no change is said to block it still or to block it no longer, since none was shown to. <paramref name="missing"/>: why there is no later answer for it. <paramref name="unknown"/>: that one of the likely changes may be there, and why that is not known.</summary>
    public static RowStatus Likely(AccessRow row, AccessUseResult? now, AccessRepairsFound? found, string? missing = null, AccessWords? words = null, string? unknown = null)
    {
        RowStatus Said(LikelyAgain a, UseStatus use, string said, CauseStatus cause = CauseStatus.NotMeasured) =>
            new(cause, use) { Likely = a, CauseWhy = said, LastFailingStep = use == UseStatus.StillOutOfReach ? now!.Outcome.Step : row.Outcome.Step };
        const string NotKnown = "Whether it is still lost is not known: ";
        if (now is null) return Said(LikelyAgain.NotKnown, UseStatus.NotMeasured, NotKnown + missing);
        var o = now.Outcome;
        if (o.Kind == AccessOutcomeKind.Accessible && unknown is not null) return Said(LikelyAgain.NotKnown, UseStatus.NotMeasured, $"{NotKnown}its way was measured open, and an object that may close it may be there. {unknown}");
        if (o.Kind == AccessOutcomeKind.Accessible) return Said(LikelyAgain.Open, UseStatus.WorksAgain, "No longer lost: its way was measured open. Which change had closed it was never confirmed.");
        if (o.Kind == AccessOutcomeKind.NotAssessed) return Said(LikelyAgain.NotKnown, UseStatus.NotMeasured, NotKnown + ((o.Kind == AccessOutcomeKind.NotAssessed ? o.Reason?.Sentence : null) ?? "it was not settled."));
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
        // each repair by its changes, a plugin's file name in any case
        bool same = likely.Select(r => AccessCauses.RepairKey(r.Units)).Order(StringComparer.OrdinalIgnoreCase).SequenceEqual((row.LikelyOnly ?? []).Select(AccessCauses.RepairKey).Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        return Said(same ? LikelyAgain.StillUnconfirmed : LikelyAgain.AnotherNow, UseStatus.StillOutOfReach, (same ? "Still lost; the likely repair is still unconfirmed: " : "Still lost; another repair is likely now: ")
                    + string.Join(" Or ", likely.Select(r => AccessRepairWords.Unconfirmed(r.Units, r.Unknown!, row.Use.Target, AccessRepairWords.Name))));
    }

    /// <summary>What is said of the changes beside a use that was lost with only likely repairs and is gone now.</summary>
    internal const string NeverConfirmed = "Which change had closed its way was never confirmed.";

    /// <summary>How a mod changed the object itself, where that is what the later scan found; null: it found something else, or does not say what.</summary>
    static string? Changed(AccessRow row, AccessUseResult now, AccessWords? words) =>
        now.Outcome.Kind == AccessOutcomeKind.OnlyCreatures ? "The records now identify only animals or monsters as its users, so no person's way to it was measured again." : now.Outcome.Kind != AccessOutcomeKind.StateChanged ? null : words is null ? now.Outcome.Words(row.Use.Target) : words.NotLost(now);

    /// <summary>What a later scan says of an earlier row: the one rule, whoever asks. <paramref name="now"/> null: the scan holds no such use, and <paramref name="missing"/> says why. <paramref name="gone"/>
    /// looks up whether the object the cause had placed is no longer in its room, or says why it could not; null: nobody could look. <paramref name="words"/>: the modder's names, where the caller has them.</summary>
    internal static RowStatus Answer(AccessRow row, AccessUseResult? now, AccessRepairsFound? found, string? missing = null, Func<AccessCauseNow>? gone = null, AccessWords? words = null)
    {
        if (now is null) missing ??= UseMissing;
        var look = now is not null && gone is not null ? gone() : default;
        if (row.LikelyOnly is not null) return Likely(row, now, found, missing, words, look.Beside);
        if (now is null) return new(CauseStatus.NotMeasured, UseStatus.NotMeasured, missing) { LastFailingStep = row.Outcome.Step };
        var o = now.Outcome;
        // the object itself changed: no change is credited with clearing the way
        if (Changed(row, now, words) is { } changed)
            return new(CauseStatus.NotMeasured, UseStatus.NoLongerPresent, changed) { LastFailingStep = row.Outcome.Step };
        // an NPC's way is open again only where the later scan judged it clear: a way that is risky, or whose state is not there to read, shows no repair
        if (row.Use.Kind == AccessCheckKind.NpcAccess && !NpcAccessNow.ProvesClear(now.Now) && (o.Kind == AccessOutcomeKind.Accessible || now.Now?.State == NpcAccessState.PotentiallyProblematic))
            return new(look.Gone is not null ? CauseStatus.Cleared : CauseStatus.NotMeasured, UseStatus.NotMeasured, now.Now?.State == NpcAccessState.PotentiallyProblematic ? $"It is not blocked any more, and may still be a problem: {now.Now.Words}" : StateUnread)
            { CauseWhy = look.Gone, Navmesh = look.Gone is null ? null : look.Navmesh, LastFailingStep = row.Outcome.Step };
        string? looked = look.Unknown ?? (look.NotLooked is null ? null : $"Whether the object it had placed is gone was not looked up: {look.NotLooked}.") ?? look.NotShown;
        // an object that may stand there is not in the way that was measured, so that way shows nothing of it
        if (o.Kind == AccessOutcomeKind.Accessible)
            return (look.Unknown ?? look.Beside) is { } there ? new(CauseStatus.NotMeasured, UseStatus.NotMeasured, OpenNotKnown) { CauseWhy = there, LastFailingStep = row.Outcome.Step } : new(CauseStatus.Cleared, UseStatus.WorksAgain);
        bool settled = o.Kind != AccessOutcomeKind.NotAssessed, lost = AccessCauses.IsLoss(now), past = Passed(row.Use, row.Outcome.Step, o.Step);
        // one way to use it lost and another still open is a use that works
        bool works = o.Kind == AccessOutcomeKind.PreservedWithLostOption;
        // the row says the same whoever asks; a warning puts the step in the modder's words (AccessWords.Member)
        string stops = $"it now stops at {o.Step}";
        RowStatus As(CauseStatus cause, string? why = null) =>
            new(cause, works ? UseStatus.WorksAgain : settled ? UseStatus.StillOutOfReach : UseStatus.NotMeasured, works ? null : settled ? stops : (o.Kind == AccessOutcomeKind.NotAssessed ? o.Reason?.Sentence : null) ?? "The scan gives no reason why the use was not measured.")
            { LastFailingStep = settled && cause != CauseStatus.NotMeasured ? o.Step : row.Outcome.Step, CauseWhy = why };
        bool known = row.Cause != AccessIdentity.UnknownCause;
        var (blocks, likely) = settled && found is not null ? AccessCauses.Standing(found, row.Use.Target, known ? row.Cause : null) : (false, null);
        if (!known) return As(blocks ? CauseStatus.Reclassified : lost ? CauseStatus.StillBlocks : CauseStatus.NotMeasured, row.Unusable is { Count: > 0 } bad ? "In the earlier result, " + string.Join(" Also, ", bad) : null);
        if (blocks) return As(CauseStatus.StillBlocks, look.Unknown is { } unknown ? $"This scan took that object as there. {unknown}" : null);
        if (lost && likely is not null) return RowStatus.NotShown(row, likely, UseStatus.StillOutOfReach, stops, o.Step);
        // what the earlier scan had shown of the change by itself
        string? alone = row.Likely is null ? null
            : row.ProvedTogether is { Count: > 0 } sets ? $"The earlier scan proved only that it blocks the use together with {string.Join(", or with ", sets.Select(set => string.Join(" and ", set.Where(x => !AccessIdentity.SameSlot.Equals(x.Cause, row.Cause)).Select(x => AccessRepairWords.Name(x, set)))))}; alone it was only likely to."
            : "The earlier scan found it only likely to block the use.";
        // a measured absence, whatever became of the use
        if (look.Gone is not null) return As(CauseStatus.Cleared, alone is null ? look.Gone : $"{look.Gone} {alone}") with { Navmesh = look.Navmesh };
        const string open = ChangeNotKnown + ": ";
        if (!settled) return As(CauseStatus.NotMeasured, Both(past ? $"{open}this scan could not tell {Place(o.Step)}, and getting that far does not show the way before it open." : null));
        if (row.Likely is not null) return As(CauseStatus.NotMeasured, Both(null));
        // the later scan proves that undoing only the other changes of the row's repair now clears the way: the row's own change is no longer in it
        if (known && RestRepairs(row, found)) return look.Unknown is null ? As(CauseStatus.Cleared) : As(CauseStatus.NotMeasured, Both(open + "the way was measured without knowing whether it stands there."));
        if (row.OtherUnits.Count > 0) return As(CauseStatus.NotMeasured, Both(open + "the earlier scan showed it to block only together with other changes."));
        if (!past) return As(CauseStatus.NotMeasured, Both(open + "the use is still stopped no further on, and this scan found no repair with this change."));
        if (look.Unknown is not null) return As(CauseStatus.NotMeasured, Both(open + "the way was measured without knowing whether it stands there."));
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

    /// <summary>Whether undoing only the other changes of the row's repair is proved to clear the way now.</summary>
    static bool RestRepairs(AccessRow row, AccessRepairsFound? found)
    {
        var rest = row.OtherUnits.Select(u => u.Cause).ToHashSet(AccessIdentity.SameSlot);
        return rest.Count > 0 && found?.Proved.Any(r => r.Units.All(u => rest.Contains(u.Cause))) == true;
    }

    static bool Passed(AccessUse use, AccessStep lostAt, AccessStep now)
    {
        var cls = AccessKinds.ClassOf(use.Kind);
        return AccessSteps.Belongs(cls, lostAt) && AccessSteps.Belongs(cls, now) && AccessSteps.Past(cls, lostAt, now);
    }

    /// <summary>An earlier warning that named no proved change: never cleared; each outcome once, with its uses.</summary>
    static WarningRecheck LikelyWarning(AccessFinding f, IReadOnlyList<AccessRow> members, IReadOnlyDictionary<string, RowStatus> rows, AccessWords text, Func<string, AccessUseResult?> inRoomOnly)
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
            .Select(g => $"{g.Count()} {Phrase(g.Key)}: {text.Listed(g.Select(x => x.Row))}")) + "."
            + AccessWords.AgainInRoomOnly(said.Where(x => x.S.Use == UseStatus.WorksAgain).Select(x => AccessIdentity.Use(x.Row.Use)).Distinct(AccessIdentity.Same).Select(inRoomOnly).OfType<AccessUseResult>().ToList(), said.DistinctBy(x => AccessIdentity.Use(x.Row.Use), AccessIdentity.Same).Count());
        return new WarningRecheck(f.FindingId, false, Uses(UseStatus.WorksAgain), Uses(UseStatus.StillOutOfReach), Uses(UseStatus.NotMeasured), words) { UsesGone = Uses(UseStatus.NoLongerPresent) };
    }

    /// <summary>One use of an earlier warning whose changes were proved only together: the proved sets the warning names for it, and what the later scan shows of them.</summary>
    /// <param name="Status">The use's own state: the worst of its rows.</param>
    /// <param name="Records">What the later scan's records say of a change; not known where they hold nothing of it, or two different things.</param>
    /// <param name="Now">The repairs the later scan proved for it, whose proof holds, and the likely ones beside them.</param>
    internal sealed record Joint(AccessRow Row, IReadOnlyList<IReadOnlyList<RepairUnit>> Sets, AccessTogetherState State, RowStatus Status, Func<RepairUnit, AccessUnitNow> Records, AccessRepairsFound Now, bool InLater)
    {
        public IReadOnlyList<RepairUnit> Units { get; } = [.. Sets.SelectMany(s => s).DistinctBy(u => u.Identity).OrderBy(u => u.Identity, StringComparer.Ordinal)];
        public bool Cleared => State is AccessTogetherState.OpenAgain or AccessTogetherState.AllGone;
    }

    /// <summary>The proved sets a warning names for one of its uses, where a smaller part of one is only likely: such a set has no row for each of its changes, so the list is the warning's own and never what its rows still hold. Null: every change has its row.</summary>
    static IReadOnlyList<IReadOnlyList<RepairUnit>>? Together(AccessFinding f, string use)
    {
        if (f.Impacts.FirstOrDefault(i => AccessIdentity.Same.Equals(AccessIdentity.Use(i.Use), use)) is not { } impact) return null;
        var sets = impact.Repairs.Where(p => p.All(u => f.Units.Any(x => x.Identity == u.Identity))).ToList();
        var likely = (f.LikelyRepairs ?? []).Where(l => l.Uses.Contains(use, AccessIdentity.Same)).ToList();
        return sets.Any(p => likely.Any(l => AccessCauses.Inside(l.Units, p))) ? sets : null;
    }

    /// <summary>Whether a change (<see cref="RepairUnit.Identity"/>) is shown gone for a use: only by its own record, an added object's that is deleted or switched off or a navmesh's that is put back, which no answer of the use's rows contradicts.</summary>
    internal static bool Gone(string change, IReadOnlyList<(string Identity, RowStatus Status)> rows) => RecordOf(change, rows).State is AccessUnitState.Deleted or AccessUnitState.SwitchedOff or AccessUnitState.PutBack;

    /// <summary>Why a record is not taken: another, or the change's own answer, says something else.</summary>
    internal const string TwoThings = "the later result says two different things of it";

    static AccessUnitNow RecordOf(string change, IReadOnlyList<(string Identity, RowStatus Status)> rows)
    {
        var said = rows.SelectMany(r => r.Status.Units ?? []).Where(u => string.Equals(u?.Unit, change, StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
        bool navmesh = AccessNavmeshProof.IsEdit(change);
        if (said.Count == 0 || !navmesh && (!change.StartsWith(RepairUnitKind.PlacedReference + "|", StringComparison.Ordinal) || !change.EndsWith("|" + UndoKind.ReferenceRemoved, StringComparison.Ordinal))) return new(change, AccessUnitState.NotKnown);
        // the change's own row: one that calls it gone, by its records, says which of the two ways; any other answer than cleared does not go with a change that is gone
        var own = rows.Where(r => r.Identity.EndsWith("|" + change.Split('|')[1], StringComparison.OrdinalIgnoreCase)).Select(r => r.Status).ToList(); var one = said[0];
        bool Agrees(RowStatus s) => one.State switch
        {
            AccessUnitState.Deleted => s.Cause == CauseStatus.Cleared && (!FromRecords(s) || s.CauseWhy!.StartsWith(Absent, StringComparison.Ordinal)),
            AccessUnitState.SwitchedOff => s.Cause == CauseStatus.Cleared && (!FromRecords(s) || s.CauseWhy!.StartsWith(SwitchedOff, StringComparison.Ordinal)),
            AccessUnitState.PutBack => s.Cause == CauseStatus.Cleared && (!FromRecords(s) || s.CauseWhy!.StartsWith(AccessNavmeshProof.PutBack, StringComparison.Ordinal)),
            _ => s.Cause != CauseStatus.Cleared || !FromRecords(s),
        };
        // each kind of change has its own ways to be gone, and one that is put back brings its evidence
        bool fits = one.State == AccessUnitState.NotKnown || navmesh == (one.State == AccessUnitState.PutBack) && (!navmesh || AccessNavmeshProof.Agrees(change, one.Navmesh));
        return fits && said.Count == 1 && own.All(Agrees) ? one : new(change, AccessUnitState.NotKnown) { Why = TwoThings };
    }

    /// <summary>What a later scan shows of changes proved only together, for one use. The same set proved again blocks still; another one is another repair. The loss is cleared where the use is measured open, whichever of the changes still stands, or where each
    /// of them is gone by its own record; a use that works by another way alone is neither.</summary>
    static Joint Of(IReadOnlyList<IReadOnlyList<RepairUnit>> sets, IReadOnlyList<(AccessRow Row, RowStatus Status)> rows, AccessUseResult? now, AccessRepairsFound? found, IReadOnlyList<AccessSwitchNotRead> unread)
    {
        var own = rows.Select(r => (r.Row.Identity, r.Status)).ToList(); var worst = rows.OrderBy(r => Rank(r.Status.Use)).First(); found ??= AccessRepairsFound.None;
        AccessSwitchNotRead? Unread(RepairUnit u) => unread.FirstOrDefault(x => AccessIdentity.SameSlot.Equals(x.Reference, u.Cause));
        AccessUnitNow Record(RepairUnit u) => Unread(u) is { } x ? new(u.Identity, AccessUnitState.NotKnown) { Why = x.Said } : RecordOf(u.Identity, own);
        static string Key(IReadOnlyList<RepairUnit> units) => AccessCauses.RepairKey(units);
        bool lost = now is not null && AccessCauses.IsLoss(now);
        var state = now is null || own.Any(r => r.Status.Use == UseStatus.NoLongerPresent) ? AccessTogetherState.NotShown
            : lost && found.Proved.Any(p => sets.Any(s => Key(s) == Key(p.Units))) ? AccessTogetherState.StillBlocked
            : sets.SelectMany(s => s).All(u => Unread(u) is null && Gone(u.Identity, own)) ? AccessTogetherState.AllGone
            : now.Outcome.Kind == AccessOutcomeKind.Accessible && own.All(r => r.Status is { Cause: CauseStatus.Cleared, Use: UseStatus.WorksAgain }) ? AccessTogetherState.OpenAgain
            : lost && found.Proved.Count > 0 ? AccessTogetherState.AnotherRepair
            : now.Outcome.Kind == AccessOutcomeKind.PreservedWithLostOption ? AccessTogetherState.OneWayOnly : AccessTogetherState.NotShown;
        return new(worst.Row, sets, state, worst.Status, Record, found, now is not null);
    }

    static int Rank(UseStatus s) => s switch { UseStatus.StillOutOfReach => 0, UseStatus.NotMeasured => 1, UseStatus.NoLongerPresent => 2, _ => 3 };

    /// <summary>One earlier warning: cleared only when every member row's cause is measured cleared, and of changes proved only together every one (<see cref="Joint"/>); its members' uses counted
    /// once each, and the words give each use that did not come back with its own reason.</summary>
    static WarningRecheck Warning(AccessFinding f, IReadOnlyList<AccessRow> beforeRows, IReadOnlyDictionary<string, RowStatus> rows,
                                  Dictionary<string, AccessMemberRecheck> answers, AccessWords text, IReadOnlySet<string> sayWho,
                                  Func<string, (AccessUseResult? Now, AccessRepairsFound? Found)> later, Func<AccessCheckKind, IReadOnlyList<AccessSwitchNotRead>> unread)
    {
        var members = beforeRows.Where(r => r.FindingId == f.FindingId).ToList();
        // the later result of a use that is clear with something said beside it: a named NPC's walk, or a user who was not judged or did not get there
        AccessUseResult? InRoomOnly(string use) => later(use).Now is { } now && AccessStanding.Said(now).Count > 0 ? now : null;
        if (f.Shape == FindingShape.LikelyOnly) return LikelyWarning(f, members, rows, text, InRoomOnly);
        var joint = members.GroupBy(r => AccessIdentity.Use(r.Use), AccessIdentity.Same).Select(g => (Use: g.Key, Rows: g.Select(r => (r, rows.GetValueOrDefault(r.Identity) ?? new(CauseStatus.NotMeasured, UseStatus.NotMeasured))).ToList(), Sets: Together(f, g.Key)))
                           .Where(x => x.Sets is not null).ToDictionary(x => x.Use, x => Of(x.Sets!, x.Rows, later(x.Use).Now, later(x.Use).Found, unread(x.Rows[0].r.Use.Kind)), AccessIdentity.Same);
        // a cause that was only ever likely is not what the warning named, but for changes proved only together, which have no other rows
        var single = members.Where(r => !joint.ContainsKey(AccessIdentity.Use(r.Use))).ToList(); if (single.Any(r => r.Likely is null)) single.RemoveAll(r => r.Likely is not null);
        var named = members.Where(r => single.Contains(r) || joint.ContainsKey(AccessIdentity.Use(r.Use))).ToList();
        bool cleared = members.Count > 0 && joint.Values.All(j => j.Cleared) && single.All(r => rows.TryGetValue(r.Identity, out var s) && s.Cause == CauseStatus.Cleared)
            // and every NPC of it gets there: a change that is gone from a way still stopped or risky has cleared nothing for a modder
            && members.Where(r => r.Use.Kind == AccessCheckKind.NpcAccess).All(r => NpcAccessNow.ProvesClear(later(AccessIdentity.Use(r.Use)).Now?.Now));
        // a use's state: the worst of its rows' use states (still out of reach, then not measured, no longer present, works again)
        var byUse = members.GroupBy(r => AccessIdentity.Use(r.Use), AccessIdentity.Same)
                           .Select(g => g.Select(r => (r.Identity, Row: r, Use: g.Key, State: rows.TryGetValue(r.Identity, out var s) ? s.Use : UseStatus.NotMeasured))
                                         .OrderBy(x => Rank(x.State)).ThenBy(x => x.Identity, StringComparer.Ordinal).First())
                           .OrderBy(x => x.Identity, StringComparer.Ordinal).ToList();
        int again = byUse.Count(x => x.State == UseStatus.WorksAgain), still = byUse.Count(x => x.State == UseStatus.StillOutOfReach),
            notMeasured = byUse.Count(x => x.State == UseStatus.NotMeasured);
        // what is known of the change for each of them: proved to block again for one of its rows, or measured cleared for all, or neither; null: it was never proved for this one
        var changes = named.GroupBy(r => AccessIdentity.Use(r.Use), AccessIdentity.Same).ToDictionary(g => g.Key, g => g.Select(r => rows.GetValueOrDefault(r.Identity)?.Cause ?? CauseStatus.NotMeasured).ToList(), AccessIdentity.Same);
        CauseStatus? Change(string use) => joint.TryGetValue(use, out var j) && (j.Cleared || j.State == AccessTogetherState.StillBlocked) ? j.Cleared ? CauseStatus.Cleared : CauseStatus.StillBlocks : !changes.TryGetValue(use, out var s) ? null : s.Contains(CauseStatus.StillBlocks) ? CauseStatus.StillBlocks : s.All(x => x == CauseStatus.Cleared) && !joint.ContainsKey(use) ? CauseStatus.Cleared : CauseStatus.NotMeasured;
        var blocking = f.Units.Where(u => named.Any(r => AccessIdentity.Same.Equals(r.Identity, AccessIdentity.Row(r.Use, u.Cause)) && rows.GetValueOrDefault(r.Identity)?.Cause == CauseStatus.StillBlocks)).ToList();
        var became = byUse.Select(x => (x.State, Change(x.Use))).ToList();
        // the sentences of a warning speak of all its changes at once, which is so of changes proved only together where each is gone, or where one with its own proof blocks still
        bool Whole((string Identity, AccessRow Row, string Use, UseStatus State) x) => !joint.TryGetValue(x.Use, out var j) || j.State == AccessTogetherState.AllGone || !j.InLater || x.State == UseStatus.NoLongerPresent
            || j.State == AccessTogetherState.AnotherRepair && Change(x.Use) == CauseStatus.StillBlocks;
        string words = !byUse.All(Whole) ? text.RecheckedTogether(f, became, byUse.OrderBy(x => Rank(x.State)).Select(x => (joint.GetValueOrDefault(x.Use), answers[x.Identity], sayWho.Contains(x.Use))).ToList())
            : text.Rechecked(f, cleared, blocking, became, byUse.Where(x => x.State != UseStatus.WorksAgain).OrderBy(x => Rank(x.State)).Select(x => (x.Row, answers[x.Identity], sayWho.Contains(x.Use))).ToList())
              + (cleared ? text.SwitchedOff(f, joint.Values.SelectMany(j => j.Units.Where(u => j.Records(u).State == AccessUnitState.SwitchedOff && !members.Any(r => AccessIdentity.SameSlot.Equals(r.Cause, u.Cause))))) : "");
        words += AccessWords.AgainInRoomOnly(byUse.Where(x => x.State == UseStatus.WorksAgain).Select(x => InRoomOnly(x.Use)).OfType<AccessUseResult>().ToList(), byUse.Count);
        // the line of one such change speaks of that change alone: whether the way is open is the warning's to say while another of them may stand. One this scan proved to block alone keeps its own line
        foreach (var row in members)
            if (joint.TryGetValue(AccessIdentity.Use(row.Use), out var j) && j is { InLater: true, Cleared: false } && rows.GetValueOrDefault(row.Identity) is { Use: not UseStatus.NoLongerPresent, Cause: not CauseStatus.StillBlocks } && text.MemberTogether(f, j, row, sayWho.Contains(AccessIdentity.Use(row.Use))) is { } own)
                answers[row.Identity] = answers[row.Identity] with { Words = own };
        return new WarningRecheck(f.FindingId, cleared, again, still, notMeasured, words)
        {
            UsesGone = byUse.Count(x => x.State == UseStatus.NoLongerPresent),
            Together = joint.Count == 0 ? null : [.. joint.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => new AccessTogether(x.Key, [.. x.Value.Units.Select(u => u.Identity)], x.Value.State))],
        };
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
