namespace SkyWright.Engine;

/// <summary>The bundle-time join (plan 2.9 "The join"): NPC and player impacts of one repair under one warning, hosting by
/// another check's row only with evidence of the same lost connection, and the only source of warning totals.
/// <list type="bullet">
/// <item>(a) Both receipts must be of their own kind and agree on the candidate arm, the arms and selection, the inputs, the
/// previous state, the movement setup and the evidence version; otherwise nothing is joined and the refusal says what differs.
/// A program that was skipped, stopped, stale, absent or failed leaves the other's impacts in a view labelled as one check
/// only; a combined count comes only from a verified join.</item>
/// <item>(b) A finding is hosted by another check's row only when that row names exactly one of the finding's lost connections
/// (<see cref="AccessConnections.Resolve"/>) and is about the same repair: every change of the finding is a navmesh the row's
/// repair edits, or the object its connection names. A row that fits more than one of the connections found, in whichever
/// findings they are, hosts none of them. A warning whose repair restores the connection with something else as
/// well keeps that something as its own warning. A row about another edit of the same navmesh record is a cross-reference,
/// never a merge, and where the two could not be compared the finding says why. A lead is hosted under a proven finding and
/// never hosts one; an absent host hides nothing.</item>
/// <item>Totals: warnings by distinct finding id, each lost use once, NPC and player impacts apart.</item>
/// </list></summary>
public static class AccessJoin
{
    public const string OneCheckOnly = "one check only";

    public static AccessJoinResult Join(AccessReceipt npc, AccessReceipt player, IReadOnlyList<OtherCheckRow> otherRows, AccessNames? names = null)
    {
        names ??= AccessNames.None;
        if (KindRefusal(npc, player) is { } kind) return Refused(kind);

        bool npcRan = npc.State == AccessProgramState.Ran, playerRan = player.State == AccessProgramState.Ran;
        if (npcRan && playerRan)
        {
            // 13.117 B: a refused join never reads as zero: each check's own findings stand in a view of that check only
            if (AccessReceipt.Disagreement(npc, player) is { } d)
                return Refused(d) with
                {
                    CheckViews = [OwnView(npc, player, d, otherRows, names), OwnView(player, npc, d, otherRows, names)],
                };
            return Build(true, "NPC and player checks joined.", [npc.Result!, player.Result!], otherRows, names, []);
        }
        if (!npcRan && !playerRan)
            return Build(false, $"Neither access check is in this view: the NPC check {StateWords(npc)} and the player check {StateWords(player)}.",
                         [], otherRows, names, [Gone(npc), Gone(player)]);
        var (ran, other) = npcRan ? (npc, player) : (player, npc);
        string view = $"This view holds the {Name(ran.Kind)}'s results, {OneCheckOnly}: the {Name(other.Kind)} {StateWords(other)}. "
                    + $"Whether its uses here are lost, and whether they share a warning with these, depends on a result of the {Name(other.Kind)} that this view does not hold.";
        return Build(false, view, [ran.Result!], otherRows, names, [Gone(other)]);
    }

    static AccessJoinResult OwnView(AccessReceipt mine, AccessReceipt other, AccessSentence why, IReadOnlyList<OtherCheckRow> otherRows, AccessNames names) =>
        Build(false, $"This view holds the {Name(mine.Kind)}'s results, {OneCheckOnly}: they were not joined with the {Name(other.Kind)}'s because "
                   + char.ToLowerInvariant(why.Text[0]) + why.Text[1..], [mine.Result!], otherRows, names, [$"the {Name(other.Kind)}'s results were not joined with these"]);

    /// <summary>What stands where a number of a check without a result in the view would.</summary>
    static string Gone(AccessReceipt r) => $"the {Name(r.Kind)} {StateWords(r)}";

    /// <summary><paramref name="saved"/> with the check <paramref name="kind"/>, which left no result, said to have ended as
    /// <paramref name="state"/>: its receipt, and the view's sentences that name how it ended. No use, row or number changes.</summary>
    public static AccessJoinSaved WithEnd(AccessJoinSaved saved, AccessCheckKind kind, AccessProgramState state, string why)
    {
        var was = saved.Receipts.Single(r => r.Kind == kind);
        string Said(string s) => s.Replace($"the {Name(kind)} {StateWords(was.State)}", $"the {Name(kind)} {StateWords(state)}", StringComparison.Ordinal)
                                  .Replace($"The {Name(kind)} {StateWords(was.State)}", $"The {Name(kind)} {StateWords(state)}", StringComparison.Ordinal);
        var j = saved.Join;
        return saved with
        {
            Receipts = saved.Receipts.Select(r => r.Kind == kind ? r with { State = state, Why = why } : r).ToList(),
            Join = j with
            {
                View = Said(j.View), WithoutNumber = j.WithoutNumber.Select(Said).ToList(),
                Words = j.Words is { } w ? w with { Warnings = Said(w.Warnings), KeepAccess = Said(w.KeepAccess), NotSettled = Said(w.NotSettled) } : null,
            },
        };
    }

    static string Name(AccessCheckKind k) => k == AccessCheckKind.NpcAccess ? "NPC check" : "player check";

    static string StateWords(AccessReceipt r) => r.NotInThisVersion ? "is not part of this version of SkyWright" : StateWords(r.State);

    static string StateWords(AccessProgramState state) => state switch
    {
        AccessProgramState.Skipped => "did not run",
        AccessProgramState.Stopped => "was stopped before it finished",
        AccessProgramState.NotStarted => "had not started when the scan ended",
        AccessProgramState.Stale => "holds a result saved for other inputs",
        AccessProgramState.Incompatible => "left a result this version of SkyWright cannot use",
        AccessProgramState.Absent => "left no result",
        AccessProgramState.Failed => "failed",
        _ => "ran",
    };

    /// <summary>A receipt in the wrong place, or one whose result is of another kind or missing although it ran.</summary>
    static AccessSentence? KindRefusal(AccessReceipt npc, AccessReceipt player)
    {
        string? what =
            npc.Kind != AccessCheckKind.NpcAccess || player.Kind != AccessCheckKind.PlayerAccess
                ? $"The join was given the {Name(npc.Kind)}'s receipt where the NPC check's belongs and the {Name(player.Kind)}'s where the player check's belongs"
            : npc.Result is { } n && n.Kind != AccessCheckKind.NpcAccess ? "The NPC check's receipt holds a result of the player check"
            : player.Result is { } p && p.Kind != AccessCheckKind.PlayerAccess ? "The player check's receipt holds a result of the NPC check"
            : npc.State == AccessProgramState.Ran && npc.Result is null ? "The NPC check's receipt says it ran but holds no result"
            : player.State == AccessProgramState.Ran && player.Result is null ? "The player check's receipt says it ran but holds no result"
            : null;
        return what is null ? null
            : new(what + ".", "Which of the two results each use belongs to was not established, so no warning from either is shown or counted.");
    }

    static AccessJoinResult Refused(AccessSentence why) =>
        new(false, why.Text, [], Totals([], [], [], [], []), [], [why.Text]);

    static AccessJoinResult Build(bool verified, string view, IReadOnlyList<AccessCheckResult> results, IReadOnlyList<OtherCheckRow> otherRows, AccessNames names,
                                  IReadOnlyList<string> withoutNumber)
    {
        var grouped = AccessCauses.Findings(results);
        var others = otherRows.OrderBy(r => r.CheckId, StringComparer.Ordinal).ThenBy(r => r.Identity, StringComparer.Ordinal)
                              .ThenBy(r => r.LostConnection?.Key, StringComparer.Ordinal).Select(r => (Row: r, FitsSeveral: FitsSeveral(r, grouped.Proved))).ToList();
        var warnings = grouped.Findings.Select(f => Attach(f, others)).ToList();
        var uses = results.SelectMany(r => r.Uses.Where(u => u.Use.Kind == r.Kind)).ToList();
        // a way that is blocked or risky now is said whatever it was before; a loss is said by its own warning
        var current = uses.Where(u => u.Now is { Warns: true } && !AccessCauses.IsLoss(u)).OrderBy(u => AccessIdentity.Use(u.Use), StringComparer.Ordinal).ToList();
        var notLost = uses.Where(u => !AccessCauses.IsLoss(u) && u.Now is not { Warns: true } && u.Outcome.Kind is not (AccessOutcomeKind.Accessible or AccessOutcomeKind.NotAssessed or AccessOutcomeKind.OnlyCreatures))
                          .OrderBy(u => AccessIdentity.Use(u.Use), StringComparer.Ordinal).ToList();
        // plan 2.10, 13.116 ruling 3: every assessed use is in the file: lost (rows), not lost (above), not settled (listed
        // with room and reason), keeping access (counted, NPC and player apart in Totals)
        var notSettled = uses.Where(u => u.Outcome.Kind == AccessOutcomeKind.NotAssessed)
                             .OrderBy(u => AccessIdentity.Use(u.Use), StringComparer.Ordinal).ToList();
        var creatures = uses.Where(u => u.Outcome.Kind == AccessOutcomeKind.OnlyCreatures).OrderBy(u => AccessIdentity.Use(u.Use), StringComparer.Ordinal).ToList();
        var keeps = uses.Where(u => u.Outcome.Kind == AccessOutcomeKind.Accessible).Select(u => AccessIdentity.Use(u.Use)).Order(StringComparer.Ordinal).ToList();
        // plan 13.116 ruling 1: every sentence is written here, once, from the joined fields and the names
        var words = AccessWords.Of(names, warnings, results.FirstOrDefault(r => r.Kind == AccessCheckKind.NpcAccess)?.GameMove);
        warnings = warnings.Select(f => f with { Words = words.Warning(f, warnings), Impacts = f.Impacts.Select(i => i with { Words = words.Impact(i) }).ToList() }).ToList();
        var byUse = uses.DistinctBy(u => AccessIdentity.Use(u.Use)).ToDictionary(u => AccessIdentity.Use(u.Use));
        var rows = grouped.Rows.Select(r => r.FindingId is null ? r with { Words = words.Unattributed(byUse[AccessIdentity.Use(r.Use)]) } : r).ToList();
        var checks = results.Select(r => r.Kind).Distinct().Order().ToList();
        var joined = new AccessJoinResult(verified, view, warnings, Totals(warnings, rows, uses, keeps, checks), notLost, [])
        {
            Rows = rows,
            NotSettled = notSettled,
            NotSettledGroups = AccessWords.NotSettled(notSettled, names),
            NotLostWords = notLost.Select(u => (u, words.NotLost(u))).Where(x => x.Item2 is not null).Select(x => new AccessNotLostWords(AccessIdentity.Use(x.u.Use), x.Item2!)).ToList(),
            KeepsAccess = keeps,
            OnlyCreatures = creatures,
            CurrentWarnings = [.. current.Select(u => new AccessCurrentWarning(u, words.Current(u)))],
            OnlyCreaturesGroups = AccessWords.OnlyCreatures(creatures, names),
            ClearInRoom = [.. uses.OrderBy(u => AccessIdentity.Use(u.Use), StringComparer.Ordinal).Select(u => AccessClearInRoom.Of(u, words)).OfType<AccessClearInRoom>()],
            Checks = checks,
            WithoutNumber = withoutNumber,
            NpcCoverage = results.FirstOrDefault(r => r.Kind == AccessCheckKind.NpcAccess)?.Coverage ?? [],
            PlayerCoverage = results.FirstOrDefault(r => r.Kind == AccessCheckKind.PlayerAccess)?.Coverage ?? [],
            NpcConfiguration = results.FirstOrDefault(r => r.Kind == AccessCheckKind.NpcAccess)?.Configuration,
            PlayerConfiguration = results.FirstOrDefault(r => r.Kind == AccessCheckKind.PlayerAccess)?.Configuration,
        };
        var npcs = results.FirstOrDefault(r => r.Kind == AccessCheckKind.NpcAccess);
        return joined with { Words = AccessWords.View(joined) with { Pace = npcs?.PaceClaim } };
    }

    /// <summary>Whether a link row saved without its source triangle fits more than one distinct connection that a repair of the
    /// row's navmeshes restores: it could then be about any of them, so it hosts no finding.</summary>
    static bool FitsSeveral(OtherCheckRow row, IReadOnlyList<AccessRepair> proved) =>
        row.LostConnection is { } named && named.Transition.From == AccessConnections.TriangleNotNamed
        && proved.Where(r => r.Units.Any(u => Repairs(row, u))).SelectMany(r => r.Restores).Where(c => c.Problem() is null && c.Same(named))
                 .Select(c => c.Key).Distinct(StringComparer.Ordinal).Count() > 1;

    /// <summary>Plan 2.9 "The join" (b) for one finding.</summary>
    static AccessFinding Attach(AccessFinding f, IReadOnlyList<(OtherCheckRow Row, bool FitsSeveral)> others)
    {
        string? host = null;
        var hosts = new List<string>();
        var sameConnection = new List<string>();
        var refers = new List<string>(f.RefersTo);
        var open = new List<AccessNotCompared>();
        string? hostTitle = null;
        AccessConnection? hostConnection = null;
        foreach (var (row, fitsSeveral) in others)
        {
            bool fits = row.LostConnection is { } named && f.LostConnections.Count > 0 && AccessConnections.Resolve(named, f.LostConnections).Match is not null;
            // a break that is not shown to be new with the selected mods is not counted among the new ones, so nothing is hidden under it
            bool same = fits && !fitsSeveral && row.Standing is (AccessRowStanding.New or AccessRowStanding.NotCompared);
            if (same && f.Units.All(u => Repairs(row, u)))
            {
                // a lead is hosted under the proven finding; a proven row of another check hosts it (the first in order, only one)
                // 13.110 ruling 5: further proven rows naming the same connection are listed on it as cross-references
                if (row.IsLead) hosts.Add(row.Identity);
                else if (host is null) (host, hostTitle, hostConnection) = (row.Identity, row.Title, row.LostConnection);
                else sameConnection.Add(row.Identity);
                continue;
            }
            // another edit of the same navmesh record: a cross-reference, never a merge
            if (!f.Units.Any(u => u.Kind == RepairUnitKind.NavmeshRecord && Repairs(row, u))) continue;
            refers.Add(row.Identity);
            if (!same && !row.IsLead && (NotCompared(row, f, fitsSeveral) ?? (fits ? row.StandingWhy : null)) is { } why) open.Add(new(row.Identity, row.Title, why));
        }
        // two links can share one row identity (the navmesh check leaves the source triangle out of it): the host is not also a cross-reference
        foreach (var ids in new[] { hosts, sameConnection, refers }) ids.RemoveAll(id => id == host);
        open.RemoveAll(o => o.Row == host);
        return f with
        {
            HostedBy = host,
            HostTitle = hostTitle,
            HostConnection = hostConnection,
            NotCompared = open.DistinctBy(o => o.Row).OrderBy(o => o.Row, StringComparer.Ordinal).ToList(),
            Hosts = hosts.Distinct().Order(StringComparer.Ordinal).ToList(),
            RefersTo = refers.Distinct().Order(StringComparer.Ordinal).ToList(),
            SameConnectionRows = sameConnection.Distinct().Order(StringComparer.Ordinal).ToList(),
        };
    }

    /// <summary>Whether undoing <paramref name="unit"/> is a repair of what <paramref name="row"/> reports: an edit of a navmesh the
    /// row's link joins, or the object the row's connection names.</summary>
    static bool Repairs(OtherCheckRow row, RepairUnit unit) => unit.Kind switch
    {
        RepairUnitKind.NavmeshRecord => row.NavmeshRecord is { } own && SameRecord(unit.FormKey, own) || row.LinkedNavmesh is { } linked && SameRecord(unit.FormKey, linked),
        RepairUnitKind.PlacedReference => row.LostConnection is { Kind: AccessConnectionKind.Obstacle } o && SameRecord(unit.FormKey, o.Record),
        _ => false,
    };

    public const string NoConnectionShown = "which broken connection this repair restores was not shown";
    public const string NoLinkShown = "which links to other navmeshes this repair restores was not shown";
    public const string SeveralFit = "it fits more than one of the connections this repair restores";
    public const string SeveralWarningsFit = "that warning was saved without the triangle its link starts from, and more than one of the broken links found here fits it";

    /// <summary>Why a row about the same navmesh could not be compared with the finding, or null when it was compared and is
    /// about another connection.</summary>
    static string? NotCompared(OtherCheckRow row, AccessFinding f, bool fitsSeveral) =>
        row.LostConnection is not { } named ? row.NotComparable
        : f.LostConnections.Count == 0 ? NoConnectionShown
        // edges inside one navmesh only: whether the repair restores a link to another navmesh too was left out, not answered
        : named.Kind == AccessConnectionKind.NavmeshLink && f.LostConnections.All(l => l.Kind != AccessConnectionKind.NavmeshLink) ? NoLinkShown
        : f.LostConnections.Count(l => l.Problem() is null && l.Same(named)) switch { 0 => null, 1 => fitsSeveral ? SeveralWarningsFit : null, _ => SeveralFit };

    static bool SameRecord(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>The totals of a view: warnings by distinct finding id, lost uses from the rows, impacts per class, uses listed
    /// under several, and from <paramref name="uses"/> those blocked inside one mod and those not assessed by code. The saved
    /// file's check (<see cref="AccessJoinFile.TotalsDisagreement"/>) recomputes them here, from the warnings, rows and uses
    /// not lost it holds; <paramref name="keeps"/> are the use keys that keep access; a check not among
    /// <paramref name="checks"/> gets no number. Warnings and interactions are counted by
    /// <see cref="AccessCounting"/>.</summary>
    internal static AccessTotals Totals(IReadOnlyList<AccessFinding> warnings, IReadOnlyList<AccessRow> rows, IReadOnlyList<AccessUseResult> uses, IReadOnlyList<string> keeps,
                                        IReadOnlyList<AccessCheckKind> checks)
    {
        var t = AccessCounting.Tally(warnings, (_, _) => true);
        int? Of(AccessCheckKind k, int n) => checks.Contains(k) ? n : null;
        int? Keeps(AccessCheckKind k) => Of(k, keeps.Where(u => u.StartsWith(AccessKinds.Of(k) + "|", StringComparison.Ordinal)).Distinct(AccessIdentity.Same).Count());
        var notAssessed = new SortedDictionary<NotAssessedCode, int>();
        foreach (var u in uses)
            if (u.Outcome.Kind == AccessOutcomeKind.NotAssessed && u.Outcome.Reason is { } r) notAssessed[r.Code] = notAssessed.GetValueOrDefault(r.Code) + 1;
        return new AccessTotals(
            Warnings: t.Warnings + t.Hosted,
            LostUses: AccessCounting.Distinct(rows.Select(r => r.Use)),
            NpcImpacts: Of(AccessCheckKind.NpcAccess, t.Npc),
            PlayerImpacts: Of(AccessCheckKind.PlayerAccess, t.Player),
            ListedUnderSeveral: t.Several,
            InsideOneMod: uses.Count(AccessCauses.InsideOneMod),
            NotAssessed: notAssessed)
        {
            NpcAccessible = Keeps(AccessCheckKind.NpcAccess),
            NpcOnlyCreatures = Of(AccessCheckKind.NpcAccess, uses.Count(u => u.Outcome.Kind == AccessOutcomeKind.OnlyCreatures)),
            NpcCurrentWarnings = Of(AccessCheckKind.NpcAccess, uses.Count(u => u.Now is { Warns: true } && !AccessCauses.IsLoss(u))),
            PlayerAccessible = Keeps(AccessCheckKind.PlayerAccess),
            NpcLoadDoors = Of(AccessCheckKind.NpcAccess, t.Doors),
            // plan 2.9 (b): a finding hosted by another check's proven row is counted by that row
            HostedElsewhere = t.Hosted,
        };
    }
}
