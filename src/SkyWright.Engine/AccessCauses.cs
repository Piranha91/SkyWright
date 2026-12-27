using System.Security.Cryptography;
using System.Text;

namespace SkyWright.Engine;

/// <summary>The only code that turns assessed uses into findings (plan 2.9, with 9.4, 13.5 and 13.35 (6)): each probe calls it
/// for its own uses, the join for both. Grouping follows proven repairs only; distance, record, cell and mod never group
/// anything. The output is canonical: the same results given in any order give byte-identical findings and rows, and a use
/// that shares no repair with a finding never changes that finding's id.
/// <list type="bullet">
/// <item>A lost use is lost, closed by each of two mods alone, or "out of reach with its masters alone" without the stored
/// previous state that proves it (then a clash like any other loss). A proven masters-alone use is no loss and has no row.</item>
/// <item>A repair groups only when it is proved and its proof holds against the result's own measurement table, under the
/// result's configuration and movement setup. Where one is proved, a likely repair of the same uses is named beside it as an
/// alternative, in a list of its own. A likely repair merges no warnings and is no part of such a warning's id: the id is
/// made of the proved repairs, each of which belongs to one warning's class only.</item>
/// <item>A lost use with likely repairs and no proved one is a warning too, one for all the uses with the same likely repairs, that names no change as proved. Its id is of a kind of its own,
/// made of its uses and its likely repairs.</item>
/// <item>Repairs that reopen exactly the same uses form one class. A class whose uses are a strict subset of another class's is a
/// partial repair, listed under the warnings of that class. Every other class is a warning: one unit; a set of alternatives
/// named once; or, for one repair of several units, one warning per unit, each impact naming the others it also needs only
/// where "needed" is proved.</item>
/// <item>A navmesh record's warning over several uses is one cause only when one lost connection is restored for every
/// impact; otherwise it is "causes not separated", its impacts kept distinct.</item>
/// <item>Warnings that share a use and list different uses refer to each other; a use listed under several is counted once.</item>
/// <item>A lost use with no proved repair keeps one row with the cause "unknown"; with no likely one either it is grouped with nothing.</item>
/// </list></summary>
public static class AccessCauses
{
    public static AccessFindings Findings(IReadOnlyList<AccessCheckResult> results)
    {
        var lost = LostUses(results);

        // every proved repair by its canonical unit set, with the uses it reopens
        var repairs = new SortedDictionary<string, RepairEntry>(StringComparer.Ordinal);
        foreach (var u in lost.Values)
            foreach (var r in u.Proved)
            {
                string k = RepairKey(r.Units);
                if (!repairs.TryGetValue(k, out var e)) repairs[k] = e = new RepairEntry(k, Sorted(r.Units));
                e.Uses.Add(u.Key);
            }

        // classes: the repairs that reopen exactly the same uses
        var classes = repairs.Values.GroupBy(e => string.Join("\n", e.Uses), StringComparer.Ordinal)
                             .Select(g => new RepairClass(g.OrderBy(e => e.Key, StringComparer.Ordinal).ToList(), g.First().Uses))
                             .OrderBy(c => c.UsesKey, StringComparer.Ordinal).ToList();
        var maximal = classes.Where(c => !classes.Any(o => c.Uses.IsProperSubsetOf(o.Uses))).ToList();
        var partials = classes.Except(maximal).ToList();

        // warnings: a unit finding per unit of a one-repair class (merged by unit), a joint finding per class of alternatives
        var unitFindings = new SortedDictionary<string, UnitFinding>(StringComparer.Ordinal);
        var built = new List<Built>();
        foreach (var c in maximal)
        {
            // what is proved makes the warnings; what is likely for a use is said beside it and never splits or merges one. Several units of one repair are a warning each only where nothing less than all of them
            // was open to any use: with a likely change beside them, that each is needed is not shown
            if (c.Repairs.Count > 1 || c.Repairs[0].Units.Count > 1 && c.Uses.Any(u => lost[u].Likely.Count > 0)) { built.Add(Alternatives(c, lost, partials)); continue; }
            var r = c.Repairs[0];
            foreach (var unit in r.Units)
            {
                if (!unitFindings.TryGetValue(unit.Identity, out var f)) unitFindings[unit.Identity] = f = new UnitFinding(unit);
                foreach (var use in c.Uses) f.Impacts[use] = r;
                f.Classes.Add(c);
            }
        }
        foreach (var f in unitFindings.Values) built.Add(OneUnit(f, lost, partials));
        foreach (var g in lost.Values.Where(u => u.Proved.Count == 0 && u.Likely.Count > 0).GroupBy(LikelyKey, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)) built.Add(LikelyOnly(g.Key, [.. g]));

        // where a change that is only likely for one use is proved alone for another, each of the two warnings says so of the other: what they share is not proved, so they stay two
        var words = new AccessUseWords(results.SelectMany(r => r.Uses).Select(u => u.Use));
        var see = new Dictionary<string, List<AccessSeeAlso>>(StringComparer.Ordinal);
        void See(Built at, Built other, IEnumerable<string> sentences)
        {
            if (!see.TryGetValue(at.Finding.FindingId, out var l)) see[at.Finding.FindingId] = l = [];
            l.Add(new AccessSeeAlso(other.Finding.FindingId, string.Join(" ", sentences)));
        }
        foreach (var here in built)
            foreach (var there in built.Where(b => b != here))
            {
                var shared = new SortedDictionary<string, (AccessRepair Change, List<LostUse> Likely, List<LostUse> Proved)>(StringComparer.Ordinal);
                foreach (var u in here.Uses.Select(k => lost[k]))
                    foreach (var l in u.Likely.Where(l => u.Proved.Any(p => Inside(l.Units, p.Units))))
                    {
                        string key = RepairKey(l.Units);
                        var proved = there.Uses.Select(k => lost[k]).Where(o => o != u && o.Proved.Any(p => RepairKey(p.Units) == key)).ToList();
                        if (proved.Count == 0) continue;
                        if (!shared.TryGetValue(key, out var s)) shared[key] = s = (l, [], proved);
                        s.Likely.Add(u);
                    }
                if (shared.Count == 0) continue;
                // the changes that are about the same uses are one sentence
                static string Keys(IEnumerable<LostUse> uses) => string.Join("\n", uses.Select(u => u.Key));
                var groups = shared.Values.GroupBy(s => (Keys(s.Likely), Keys(s.Proved))).Select(g => g.ToList()).ToList();
                See(here, there, groups.Select(g => LikelyHere(g.ConvertAll(s => s.Change), g[0].Likely, g[0].Proved, words)));
                See(there, here, groups.Select(g => $"{Said(g[0].Likely, words)} may also be helped by {Changes(g.ConvertAll(s => s.Change), g[0].Likely[0])} alone; not confirmed."));
            }

        // listed under, refers to
        var listed = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var b in built) foreach (var u in b.Uses) listed[u] = listed.GetValueOrDefault(u) + 1;
        var findings = built.Select(b => b.Finding with
        {
            Impacts = b.Finding.Impacts.Select(i => i with { ListedUnder = listed[AccessIdentity.Use(i.Use)] })
                                       .OrderBy(i => AccessIdentity.Use(i.Use), StringComparer.Ordinal).ToList(),
            RefersTo = built.Where(o => o.Finding.FindingId != b.Finding.FindingId && o.Uses.Overlaps(b.Uses) && !o.Uses.SetEquals(b.Uses))
                            .Select(o => o.Finding.FindingId).Distinct().Order(StringComparer.Ordinal).ToList(),
            SeeAlso = see.TryGetValue(b.Finding.FindingId, out var also) ? [.. also.OrderBy(x => x.FindingId, StringComparer.Ordinal)] : null,
        }).OrderBy(f => f.FindingId, StringComparer.Ordinal).ToList();

        return new AccessFindings(findings, Rows(lost, findings));
    }

    /// <summary>Whether a use's outcome is a loss the findings own: lost, closed by each of two mods alone, or a claim of "out of
    /// reach with its masters alone" that lacks its proof (<see cref="InsideOneMod"/>), which is a clash like any other loss.</summary>
    public static bool IsLoss(AccessUseResult u) =>
        u.Outcome.Kind is AccessOutcomeKind.Lost or AccessOutcomeKind.ClosedByEachAlone
        || u.Outcome.Kind == AccessOutcomeKind.OutOfReachWithItsMastersAlone && !InsideOneMod(u);

    /// <summary>Plan 2.9 "blocked inside one mod" as 10R.5 (c), 10R.11 and 13.27 restate it: the outcome names the mod and the
    /// use's row stores that it was decided against that mod with its masters alone (setup (ii)). Counted and listed, never a
    /// warning. A claim without that stored state is a clash.</summary>
    public static bool InsideOneMod(AccessUseResult u) =>
        u.Outcome.Kind == AccessOutcomeKind.OutOfReachWithItsMastersAlone && u.Outcome.Problem() is null
        && u.PreviousState is { Kind: AccessPreviousKind.MastersAlone } ps && ps.Problem() is null
        && string.Equals(ps.Mods[0].Trim(), u.Outcome.Mod!.Trim(), StringComparison.OrdinalIgnoreCase);

    // ---- inputs --------------------------------------------------------------------------------------------------------

    sealed class LostUse(string key, AccessUseResult result)
    {
        public readonly string Key = key;
        public readonly AccessUseResult Result = result;
        public readonly List<AccessRepair> Proved = new();
        public readonly List<AccessRepair> Likely = new();
        public readonly HashSet<string> Needed = new(StringComparer.Ordinal);
        public readonly List<string> Unusable = new();
        /// <summary>The sets that brought the use back together without being proved the smallest change, each whose saved measurement holds.</summary>
        public readonly List<IReadOnlyList<RepairUnit>> Together = new();
        public AccessRepair? Find(string repairKey) => Proved.Concat(Likely).FirstOrDefault(r => RepairKey(r.Units) == repairKey);
        public AccessRepair Repair(string repairKey) => Find(repairKey)!;

        public IEnumerable<AccessRepair> Own => Singly(Proved, Likely);
    }

    static SortedDictionary<string, LostUse> LostUses(IReadOnlyList<AccessCheckResult> results)
    {
        var lost = new SortedDictionary<string, LostUse>(StringComparer.Ordinal);
        foreach (var result in results)
        {
            var check = new AccessRepairCheck(result);
            foreach (var u in result.Uses)
            {
                if (u.Use.Kind != result.Kind || !IsLoss(u)) continue;
                string key = AccessIdentity.Use(u.Use);
                if (!lost.TryGetValue(key, out var l)) lost[key] = l = new LostUse(key, u);
                var found = check.Of(u);
                foreach (var r in found.Proved) if (l.Find(RepairKey(r.Units)) is null) l.Proved.Add(r);
                foreach (var r in found.Likely) if (l.Find(RepairKey(r.Units)) is null) l.Likely.Add(r);
                l.Unusable.AddRange(found.Unusable.Select(x => x.Said(u.Use.Target)).Where(x => !l.Unusable.Contains(x)));
                foreach (var w in u.WorkedTogether)
                    if (check.Setup is { } at && check.Table is { } saved && w.UseKey == key && w.Setup == at && w.ProofProblem(saved) is null) l.Together.Add(Sorted(w.Units));
                foreach (var n in u.Needed)
                    if (check.Setup is { } setup && check.Table is { } table && n.UseKey == key && n.Setup == setup && n.ProofProblem(table) is null) l.Needed.Add(n.Unit.Identity);
            }
        }
        return lost;
    }

    // ---- shapes --------------------------------------------------------------------------------------------------------

    sealed class RepairEntry(string key, IReadOnlyList<RepairUnit> units)
    {
        public readonly string Key = key;
        public readonly IReadOnlyList<RepairUnit> Units = units;
        public readonly SortedSet<string> Uses = new(StringComparer.Ordinal);
    }

    sealed class RepairClass(IReadOnlyList<RepairEntry> repairs, SortedSet<string> uses)
    {
        public readonly IReadOnlyList<RepairEntry> Repairs = repairs;
        public readonly SortedSet<string> Uses = uses;
        public string UsesKey => string.Join("\n", Uses);
    }

    sealed class UnitFinding(RepairUnit unit)
    {
        public readonly RepairUnit Unit = unit;
        public readonly SortedDictionary<string, RepairEntry> Impacts = new(StringComparer.Ordinal);
        public readonly List<RepairClass> Classes = new();
    }

    sealed record Built(AccessFinding Finding, IReadOnlySet<string> Uses);

    static Built OneUnit(UnitFinding f, SortedDictionary<string, LostUse> lost, List<RepairClass> partials)
    {
        var impacts = f.Impacts.Select(p => (Use: lost[p.Key], Repair: lost[p.Key].Repair(p.Value.Key))).ToList();
        var connections = Common(impacts.Select(i => i.Repair.Restores).ToList());
        // a change that is likely for every one of the uses is another way to help them all
        bool other = impacts[0].Use.Likely.Any(l => impacts.All(i => i.Use.Likely.Any(x => RepairKey(x.Units) == RepairKey(l.Units))));
        var shape = other ? FindingShape.Alternatives : f.Unit.Kind == RepairUnitKind.NavmeshRecord && impacts.Count > 1 && connections.Count == 0
            ? FindingShape.RecordLevelCausesNotSeparated : FindingShape.OneUnit;
        var finding = new AccessFinding(Id("unit", f.Unit.Identity), shape, [f.Unit],
            impacts.Select(i => Impact(i.Use, other ? $"[{i.Repair.Combination}]" : i.Repair.Combination,
                                       i.Repair.Units.Where(x => x.Identity != f.Unit.Identity && i.Use.Needed.Contains(x.Identity)))).ToList(),
            [], null, null)
        { LostConnections = connections, PartialRepairs = PartialsUnder(f.Classes, partials), LikelyRepairs = LikelyOf([.. impacts.Select(i => i.Use)]) };
        return new Built(finding, f.Impacts.Keys.ToHashSet(StringComparer.Ordinal));
    }

    static Built Alternatives(RepairClass c, SortedDictionary<string, LostUse> lost, List<RepairClass> partials)
    {
        var units = Sorted(c.Repairs.SelectMany(r => r.Units).GroupBy(u => u.Identity).Select(g => g.First()));
        var impacts = c.Uses.Select(k => lost[k]).ToList();
        var connections = Common(impacts.Select(u => (IReadOnlyList<AccessConnection>)c.Repairs.SelectMany(r => u.Repair(r.Key).Restores).ToList()).ToList());
        var finding = new AccessFinding(Id("alternatives", string.Join("\n--\n", c.Repairs.Select(r => r.Key))), FindingShape.Alternatives, units,
            impacts.Select(u => Impact(u, string.Join(" or ", c.Repairs.Select(r => "[" + u.Repair(r.Key).Combination + "]")), [])).ToList(),
            [], null, null)
        { LostConnections = connections, PartialRepairs = PartialsUnder([c], partials), LikelyRepairs = LikelyOf(impacts) };
        return new Built(finding, c.Uses);
    }

    static string Said(IReadOnlyList<LostUse> uses, AccessUseWords words) => AccessUseWords.Listed([.. uses.Select(u => words.Of(u.Result.Use, u.Result.TargetName, u.Result.OriginName))]);
    static string Changes(IEnumerable<AccessRepair> changes, LostUse of) => string.Join(" or ", changes.Select(r => AccessRepairWords.Undoing(r, of.Result.Use.Target, AccessRepairWords.Name)));

    /// <summary>What stands in the warning of the uses a change is only likely for, about the warning whose uses it is proved for: with the reason where there is one, and what does open their way.</summary>
    static string LikelyHere(IReadOnlyList<AccessRepair> changes, IReadOnlyList<LostUse> likely, IReadOnlyList<LostUse> proved, AccessUseWords words)
    {
        string change = Changes(changes, likely[0]);
        string why = changes.Count == 1 && likely.Count == 1 ? $", because: {changes[0].Unknown!.Sentence.TrimEnd('.')}" : ", and why is said beside each";
        var opens = likely.Select(u => Changes(u.Proved.Where(p => changes.Any(c => Inside(c.Units, p.Units))).OrderBy(p => RepairKey(p.Units), StringComparer.Ordinal), u)).Distinct(StringComparer.Ordinal).ToList();
        return $"{char.ToUpperInvariant(change[0])}{change[1..]} alone is proved for {Said(proved, words)}; for {Said(likely, words)} it is only likely{why}; "
             + (opens.Count == 1 ? $"{opens[0]} opens {(likely.Count == 1 ? "its" : "their")} way." : "what opens the way of each is said beside it.");
    }

    static string LikelyKey(LostUse u) => string.Join("\n--\n", u.Likely.Select(r => RepairKey(r.Units)).Order(StringComparer.Ordinal));

    static Built LikelyOnly(string likely, IReadOnlyList<LostUse> uses) =>
        new(new AccessFinding(Id("likely", string.Join("\n", uses.Select(u => u.Key)) + "\n==\n" + likely), FindingShape.LikelyOnly, [],
                [.. uses.Select(u => Impact(u, "", []) with { NotUndone = u.Result.Search?.UntestedUndos is { Count: > 0 } not ? not : null })], [], null, null) { LikelyRepairs = LikelyOf(uses) },
            uses.Select(u => u.Key).ToHashSet(StringComparer.Ordinal));

    /// <summary>Plan 13.35 (6): a class whose uses are a strict subset of a warning's class is listed under that warning.</summary>
    static IReadOnlyList<AccessPartialRepair> PartialsUnder(IReadOnlyList<RepairClass> hosts, List<RepairClass> partials) =>
        partials.Where(p => hosts.Any(h => p.Uses.IsProperSubsetOf(h.Uses)))
                .SelectMany(p => p.Repairs.Select(r => new AccessPartialRepair(r.Units, p.Uses.ToList())))
                .OrderBy(p => RepairKey(p.Units), StringComparer.Ordinal).ToList();

    static IReadOnlyList<AccessRow> Rows(SortedDictionary<string, LostUse> lost, IReadOnlyList<AccessFinding> findings)
    {
        var rows = new SortedDictionary<string, AccessRow>(StringComparer.Ordinal);
        foreach (var u in lost.Values)
        {
            if (u.Proved.Count == 0)
            {
                string id = AccessIdentity.Row(u.Result.Use, null);
                rows[id] = new AccessRow(id, u.Result.Use, AccessIdentity.UnknownCause, findings.FirstOrDefault(f => f.Shape == FindingShape.LikelyOnly && f.Impacts.Any(i => AccessIdentity.Use(i.Use) == u.Key))?.FindingId, u.Result.Outcome, null)
                {
                    PreviousState = u.Result.PreviousState, NotUndone = Leaving(u), Together = Together(u),
                    Unusable = u.Unusable.Count == 0 ? null : [.. u.Unusable.Distinct(StringComparer.Ordinal)],
                    LikelyOnly = u.Likely.Count == 0 ? null : [.. u.Likely.OrderBy(r => RepairKey(r.Units), StringComparer.Ordinal).Select(r => Sorted(r.Units))],
                };
                continue;
            }
            // the likely repairs beside a proved one are causes too, said to be likely; a proved set round a likely one adds no cause of its own
            foreach (var r in u.Own.OrderBy(r => RepairKey(r.Units), StringComparer.Ordinal).Concat(u.Likely.OrderBy(r => RepairKey(r.Units), StringComparer.Ordinal)))
                foreach (var unit in Sorted(r.Units))
                {
                    string id = AccessIdentity.Row(u.Result.Use, unit.Cause);
                    if (rows.ContainsKey(id)) continue;
                    string? finding = findings.FirstOrDefault(f => f.Units.Any(x => x.Identity == unit.Identity) && f.Impacts.Any(i => AccessIdentity.Use(i.Use) == u.Key))?.FindingId
                                      ?? findings.FirstOrDefault(f => f.PartialRepairs.Any(p => p.Uses.Contains(u.Key) && p.Units.Any(x => x.Identity == unit.Identity)))?.FindingId
                                      ?? findings.FirstOrDefault(f => f.LikelyRepairs?.Any(l => l.Uses.Contains(u.Key) && l.Units.Any(x => x.Identity == unit.Identity)) == true)?.FindingId;
                    rows[id] = new AccessRow(id, u.Result.Use, unit.Cause, finding, u.Result.Outcome, null)
                    { PreviousState = u.Result.PreviousState, OtherUnits = Sorted(r.Units.Where(x => x.Identity != unit.Identity)), Likely = r.Strength == RepairStrength.Likely ? r.Unknown : null,
                      ProvedTogether = r.Strength == RepairStrength.Likely && u.Proved.Where(p => Inside(r.Units, p.Units)).OrderBy(p => RepairKey(p.Units), StringComparer.Ordinal).Select(p => Sorted(p.Units)).ToList() is { Count: > 0 } with ? with : null };
                }
        }
        return rows.Values.ToList();
    }

    static AccessImpact Impact(LostUse u, string repairedBy, IEnumerable<RepairUnit> alsoNeeds) =>
        new(u.Result.Use, u.Result.Outcome, repairedBy, Sorted(alsoNeeds), 1) { BySetup = u.Result.BySetup, NotTried = u.Result.Search?.LeftUntried, NotUndone = Leaving(u), Together = Together(u) };

    /// <summary>The changes not undone because objects hang on them, said beside whatever else was found; null: none.</summary>
    static IReadOnlyList<NotAssessedReason>? Leaving(LostUse u) => u.Result.Search?.UntestedUndos.Where(x => x.Code == NotAssessedCode.UndoLeavesObjects).ToList() is { Count: > 0 } left ? left : null;
    static IReadOnlyList<IReadOnlyList<RepairUnit>>? Together(LostUse u) => u.Together.Count > 0 ? u.Together : null;

    /// <summary>The likely repairs of a warning's uses, each with the uses it is likely for and why; null: none.</summary>
    static IReadOnlyList<AccessLikelyRepair>? LikelyOf(IReadOnlyList<LostUse> uses) =>
        uses.SelectMany(u => u.Likely.Select(r => (Key: RepairKey(r.Units), Use: u.Key, Repair: r)))
            .GroupBy(x => (x.Key, x.Repair.Unknown!.Sentence)).OrderBy(g => g.Key.Key, StringComparer.Ordinal).ThenBy(g => g.Key.Sentence, StringComparer.Ordinal)
            .Select(g => new AccessLikelyRepair(Sorted(g.First().Repair.Units), [.. g.Select(x => x.Use).Order(StringComparer.Ordinal)], g.First().Repair.Unknown!)).ToList() is { Count: > 0 } l ? l : null;

    /// <summary>The proved repairs of which no smaller part is a likely one: only those say what each of their changes does.</summary>
    static IEnumerable<AccessRepair> Singly(IReadOnlyList<AccessRepair> proved, IReadOnlyList<AccessRepair> likely) => proved.Where(p => !likely.Any(l => Inside(l.Units, p.Units)));

    /// <summary>What a scan shows of one change (null: of any) for a use it finds lost: that it blocks, where a repair with it is proved; else why that is not shown, where putting it back is only
    /// likely to help or the proof of it does not hold. Neither: the scan found no repair with it.</summary>
    public static (bool Blocks, string? Why) Standing(AccessRepairsFound found, string target, string? cause)
    {
        bool With(AccessRepair? r) => cause is null || r?.Units?.Any(u => u is not null && u.Cause == cause) == true;
        return Singly(found.Proved, found.Likely).Any(With) ? (true, null)
            : (false, found.Likely.FirstOrDefault(With)?.Unknown!.Sentence ?? found.Unusable.Where(x => With(x.Repair)).Select(x => x.Said(target)).FirstOrDefault());
    }

    static bool Inside(IReadOnlyList<RepairUnit> part, IReadOnlyList<RepairUnit> whole) => part.Count < whole.Count && part.All(u => whole.Any(x => x.Identity == u.Identity));

    /// <summary>The valid lost connections every list holds (by <see cref="AccessConnection.Same"/>), in key order.</summary>
    static IReadOnlyList<AccessConnection> Common(IReadOnlyList<IReadOnlyList<AccessConnection>> lists)
    {
        if (lists.Count == 0) return [];
        return lists[0].Where(c => c.Problem() is null && lists.All(l => l.Any(o => o.Problem() is null && o.Same(c))))
                       .GroupBy(c => c.Key).Select(g => g.First()).OrderBy(c => c.Key, StringComparer.Ordinal).ToList();
    }

    static IReadOnlyList<RepairUnit> Sorted(IEnumerable<RepairUnit> units) => units.OrderBy(u => u.Identity, StringComparer.Ordinal).ToList();

    internal static string RepairKey(IEnumerable<RepairUnit> units) => string.Join("\n", units.Select(u => u.Identity).Order(StringComparer.Ordinal));

    /// <summary>A finding id: the kind of grouping and its canonical units, hashed; never the impacts, so a use added elsewhere
    /// does not change it.</summary>
    static string Id(string kind, string canonical) =>
        "access-finding:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(kind + "\n" + canonical)))[..20];
}

/// <summary>A repair saved with a use whose proof does not hold, and why.</summary>
public sealed record AccessUnusableRepair(AccessRepair? Repair, string Problem)
{
    public string Said(string target)
    {
        string what = Repair?.Units is { Count: > 0 } units && units.All(u => u is not null) ? AccessRepairWords.Undoing(units, target, AccessRepairWords.Name) : "a change";
        return $"{what} was tried; its result could not be used, because {char.ToLowerInvariant(Problem[0])}{Problem[1..].TrimEnd('.')}.";
    }
}

/// <summary>The repairs of one use whose proof holds, by strength, and the others. An entry whose changes cannot be read, or a likely one that names nothing unknown, is never among the first two, whoever
/// put it there: it is an unusable one of this use.</summary>
public sealed record AccessRepairsFound(IReadOnlyList<AccessRepair> Proved, IReadOnlyList<AccessRepair> Likely, IReadOnlyList<AccessUnusableRepair> Unusable)
{
    internal const string Unread = "Its saved record could not be read.";
    public IReadOnlyList<AccessRepair> Proved { get; } = [.. Proved.Where(Readable)];
    public IReadOnlyList<AccessRepair> Likely { get; } = [.. Likely.Where(Readable)];
    public IReadOnlyList<AccessUnusableRepair> Unusable { get; } = [.. Unusable, .. Proved.Concat(Likely).Where(r => !Readable(r)).Select(r => new AccessUnusableRepair(r, Unread))];
    static bool Readable(AccessRepair? r) => r?.Units is { } units && units.All(u => u is not null) && (r.Strength != RepairStrength.Likely || r.Unknown is not null);

    public static readonly AccessRepairsFound None = new([], [], []);
}

/// <summary>Which of the repairs a result saved count: the one place this is decided, for the warnings and for a recheck. A repair binds to its own use and to the result's own measurements, configuration
/// and identified movement setup, and its proof holds there. An entry that cannot be read is one use's unusable repair, never a failure of the whole.</summary>
public sealed class AccessRepairCheck(AccessCheckResult result)
{
    public AccessMeasurementTable? Table { get; } = result.Configuration is { } cfg ? new(cfg.Key, result.Measurements) : null;
    public string? Setup { get; } = result.Configuration?.Setup.Setup?.Name;

    public AccessRepairsFound Of(AccessUseResult use)
    {
        if (use.Repairs is not { Count: > 0 }) return AccessRepairsFound.None;
        string key = AccessIdentity.Use(use.Use);
        List<AccessRepair> proved = [], likely = []; List<AccessUnusableRepair> not = [];
        foreach (var r in use.Repairs)
            if (Problem(r, key) is { } why) not.Add(new(r, why)); else (r.Strength == RepairStrength.Proved ? proved : likely).Add(r);
        return new(proved, likely, not);
    }

    string? Problem(AccessRepair? r, string key)
    {
        const string unread = AccessRepairsFound.Unread;
        if (r?.Units is null || r.ProperSubsets is null || r.WithAll is null || r.Units.Any(u => u is null)) return unread;
        if (Table is null || Setup is null) return "The scan does not name the configuration or the movement setup it ran with.";
        if (r.UseKey != key) return "It was measured for another use.";
        if (r.Setup != Setup) return "It was measured with another movement setup.";
        try { return r.ProofProblem(Table); }
        catch (Exception ex) when (ex is NullReferenceException or ArgumentException or FormatException or InvalidOperationException) { return unread; }
    }
}
