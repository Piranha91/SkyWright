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
/// <item>A navmesh record is no cause by itself: each separate break in it is a warning, holding the uses whose repairs restore
/// a lost connection of that break (a load door and the uses behind it are one break's impacts). Where a use came without a
/// connection, or breaks share one, they were not shown apart: one warning, "causes not separated", its impacts distinct.</item>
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

        // warnings (plan 2.9; codex 18:20): each unit common to every repair of a class gets a unit finding (merged by unit);
        // what remains of each repair once those are taken out is the class's choice, and classes left with the same choice
        // share one joint finding. A class of one repair, or whose repairs leave nothing once the common units are out, has none.
        var unitFindings = new SortedDictionary<string, UnitFinding>(StringComparer.Ordinal);
        var joints = new SortedDictionary<string, JointFinding>(StringComparer.Ordinal);
        foreach (var c in maximal)
        {
            // what is proved makes the warnings; what is likely for a use is said beside it and never splits or merges one. Several units of one repair are a warning each only where nothing less than all of them
            // was open to any use: with a likely change beside them, that each is needed is not shown, and the repairs stay one warning
            bool whole = c.Repairs.Any(r => r.Units.Count > 1) && c.Uses.Any(u => lost[u].Likely.Count > 0);
            var common = whole ? [] : c.Repairs.Skip(1).Aggregate(c.Repairs[0].Units.Select(u => u.Identity).ToHashSet(StringComparer.Ordinal),
                                                      (s, r) => { s.IntersectWith(r.Units.Select(u => u.Identity)); return s; });
            foreach (var unit in c.Repairs[0].Units.Where(u => common.Contains(u.Identity)))
            {
                if (!unitFindings.TryGetValue(unit.Identity, out var f)) unitFindings[unit.Identity] = f = new UnitFinding(unit);
                foreach (var use in c.Uses) f.Impacts[use] = c;
                f.Classes.Add(c);
            }
            var rest = c.Repairs.Select(r => Sorted(r.Units.Where(u => !common.Contains(u.Identity)))).ToList();
            if (!whole && c.Repairs.Count < 2 || rest.Any(x => x.Count == 0)) continue;
            var choice = rest.Select(x => (Key: RepairKey(x), Units: x)).DistinctBy(x => x.Key).OrderBy(x => x.Key, StringComparer.Ordinal).ToList();
            string key = string.Join("\n--\n", choice.Select(x => x.Key));
            if (!joints.TryGetValue(key, out var j))
                joints[key] = j = new JointFinding(key, Sorted(choice.SelectMany(x => x.Units).DistinctBy(u => u.Identity)), choice.Select(x => x.Units).ToList());
            foreach (var use in c.Uses) j.Impacts[use] = c;
            j.Classes.Add(c);
        }
        var built = new List<Built>();
        foreach (var f in unitFindings.Values) built.AddRange(OneUnit(f, lost, partials));
        foreach (var j in joints.Values) built.Add(Alternatives(j, lost, partials));

        // links (codex 18:20): an impact names every other warning holding part of the same repairs of its use, and, among them,
        // the warnings of what it also needs: each unit proved needed, and for a common unit the choice that remains
        built = built.Select(b => b with
        {
            Finding = b.Finding with
            {
                Impacts = b.Finding.Impacts.Select(i =>
                {
                    string use = AccessIdentity.Use(i.Use);
                    var c = b.ClassOf[use];
                    var with = built.Where(o => o.Finding.FindingId != b.Finding.FindingId && o.ClassOf.TryGetValue(use, out var oc) && oc == c).ToList();
                    var needs = with.Where(o => o.Finding.Units.Any(u => i.AlsoNeeds.Any(x => x.Identity == u.Identity))
                                                || b.Finding.Shape != FindingShape.Alternatives && o.Finding.Shape == FindingShape.Alternatives);
                    return i with
                    {
                        RepairedWith = with.Select(o => o.Finding.FindingId).Order(StringComparer.Ordinal).ToList(),
                        AlsoNeedsFindings = needs.Select(o => o.Finding.FindingId).Order(StringComparer.Ordinal).ToList(),
                    };
                }).ToList(),
            },
        }).ToList();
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

        return new AccessFindings(findings, Rows(lost, findings)) { Proved = lost.Values.SelectMany(u => u.Proved).ToList() };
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
        public readonly SortedDictionary<string, RepairClass> Impacts = new(StringComparer.Ordinal);
        public readonly List<RepairClass> Classes = new();
    }

    /// <summary>A choice of repairs left once the common units are out: its canonical key, its units, the uses and their classes.</summary>
    sealed class JointFinding(string key, IReadOnlyList<RepairUnit> units, IReadOnlyList<IReadOnlyList<RepairUnit>> choice)
    {
        public readonly string Key = key;
        public readonly IReadOnlyList<RepairUnit> Units = units;
        public readonly IReadOnlyList<IReadOnlyList<RepairUnit>> Choice = choice;
        public readonly SortedDictionary<string, RepairClass> Impacts = new(StringComparer.Ordinal);
        public readonly List<RepairClass> Classes = new();
    }

    sealed record Built(AccessFinding Finding, IReadOnlySet<string> Uses, IReadOnlyDictionary<string, RepairClass> ClassOf);

    // a use's repairs in its class: what repaired it, the lost connections they restore, the units they hold
    static IReadOnlyList<AccessRepair> RepairsOf(LostUse u, RepairClass c) => c.Repairs.Select(r => u.Repair(r.Key)).ToList();

    static string RepairedBy(IReadOnlyList<AccessRepair> repairs) =>
        repairs.Count == 1 ? repairs[0].Combination : string.Join(" or ", repairs.Select(r => "[" + r.Combination + "]"));

    static IEnumerable<Built> OneUnit(UnitFinding f, SortedDictionary<string, LostUse> lost, List<RepairClass> partials)
    {
        var breaks = Breaks(f, lost);
        if (breaks.Count < 2) return [OneBreak(f, f.Impacts, Id("unit", f.Unit.Identity), lost, partials)];
        return breaks.Select(b => OneBreak(f, new SortedDictionary<string, RepairClass>(f.Impacts.Where(p => b.Uses.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value), StringComparer.Ordinal),
                                           Id("break", f.Unit.Identity + "\n" + b.Connections.Select(c => c.Key).Min(StringComparer.Ordinal)), lost, partials));
    }

    /// <summary>The separate breaks of one navmesh record: its uses parted so that no use of one part restores a connection of
    /// another part. Only connections of that navmesh count, never an object two ways share. Empty when a use came with none,
    /// because which break it belongs to is then open.</summary>
    static List<(List<AccessConnection> Connections, HashSet<string> Uses)> Breaks(UnitFinding f, SortedDictionary<string, LostUse> lost)
    {
        if (f.Unit.Kind != RepairUnitKind.NavmeshRecord) return [];
        bool Own(string record) => string.Equals(record.Trim(), f.Unit.FormKey.Trim(), StringComparison.OrdinalIgnoreCase);
        var parts = new List<(List<AccessConnection> Connections, HashSet<string> Uses)>();
        foreach (var (use, c) in f.Impacts)
        {
            var at = RepairsOf(lost[use], c).SelectMany(r => r.Restores).Where(x => x.Problem() is null
                         && (x.Kind == AccessConnectionKind.NavmeshEdge && Own(x.Record) || x.Kind == AccessConnectionKind.NavmeshLink && (Own(x.Record) || Own(x.Transition.Space)))).ToList();
            if (at.Count == 0) return [];
            var met = parts.Where(p => p.Connections.Any(x => at.Any(y => y.Same(x)))).ToList();
            parts.RemoveAll(met.Contains);
            parts.Add(([.. met.SelectMany(p => p.Connections), .. at], [.. met.SelectMany(p => p.Uses), use]));
        }
        return parts;
    }

    static Built OneBreak(UnitFinding f, SortedDictionary<string, RepairClass> uses, string id, SortedDictionary<string, LostUse> lost, List<RepairClass> partials)
    {
        var impacts = uses.Select(p => (Use: lost[p.Key], Repairs: RepairsOf(lost[p.Key], p.Value))).ToList();
        var connections = Common(impacts.Select(i => (IReadOnlyList<AccessConnection>)i.Repairs.SelectMany(r => r.Restores).ToList()).ToList());
        // a change that is likely for every one of the uses is another way to help them all
        bool other = impacts[0].Use.Likely.Any(l => impacts.All(i => i.Use.Likely.Any(x => RepairKey(x.Units) == RepairKey(l.Units))));
        var shape = other ? FindingShape.Alternatives : f.Unit.Kind == RepairUnitKind.NavmeshRecord && impacts.Count > 1 && connections.Count == 0
            ? FindingShape.RecordLevelCausesNotSeparated : FindingShape.OneUnit;
        var finding = new AccessFinding(id, shape, [f.Unit],
            impacts.Select(i => Impact(i.Use, other && i.Repairs.Count == 1 ? $"[{RepairedBy(i.Repairs)}]" : RepairedBy(i.Repairs),
                                       i.Repairs.SelectMany(r => r.Units).DistinctBy(x => x.Identity)
                                                .Where(x => x.Identity != f.Unit.Identity && i.Use.Needed.Contains(x.Identity)))).ToList(),
            [], null, null)
        { LostConnections = connections, PartialRepairs = PartialsUnder(f.Classes, partials, uses.Keys), Alternatives = other ? [[f.Unit]] : [], LikelyRepairs = LikelyOf([.. impacts.Select(i => i.Use)]), LoadDoors = LoadDoors(impacts.Select(i => i.Use)) };
        return new Built(finding, uses.Keys.ToHashSet(StringComparer.Ordinal), uses);
    }

    static Built Alternatives(JointFinding j, SortedDictionary<string, LostUse> lost, List<RepairClass> partials)
    {
        var impacts = j.Impacts.Select(p => (Use: lost[p.Key], Repairs: RepairsOf(lost[p.Key], p.Value))).ToList();
        var connections = Common(impacts.Select(i => (IReadOnlyList<AccessConnection>)i.Repairs.SelectMany(r => r.Restores).ToList()).ToList());
        var mine = j.Units.Select(u => u.Identity).ToHashSet(StringComparer.Ordinal);
        var finding = new AccessFinding(Id("alternatives", j.Key), FindingShape.Alternatives, j.Units,
            // a unit common to every repair of the choice is named as also needed only where the check proved it
            impacts.Select(i => Impact(i.Use, RepairedBy(i.Repairs),
                                       i.Repairs.SelectMany(r => r.Units).DistinctBy(x => x.Identity)
                                                .Where(x => !mine.Contains(x.Identity) && i.Use.Needed.Contains(x.Identity)))).ToList(),
            [], null, null)
        { LostConnections = connections, PartialRepairs = PartialsUnder(j.Classes, partials, j.Impacts.Keys), Alternatives = j.Choice, LikelyRepairs = LikelyOf([.. impacts.Select(i => i.Use)]), LoadDoors = LoadDoors(impacts.Select(i => i.Use)) };
        return new Built(finding, j.Impacts.Keys.ToHashSet(StringComparer.Ordinal), j.Impacts);
    }

    static IReadOnlyList<string> LoadDoors(IEnumerable<LostUse> uses) => uses.Where(u => AccessActions.IsLoadDoor(u.Result.Use)).Select(u => u.Key).ToList();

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
            uses.Select(u => u.Key).ToHashSet(StringComparer.Ordinal), new Dictionary<string, RepairClass>());

    /// <summary>Plan 13.35 (6): a class whose uses are a strict subset of a warning's class is listed under that warning, with those
    /// of its uses the warning lists.</summary>
    static IReadOnlyList<AccessPartialRepair> PartialsUnder(IReadOnlyList<RepairClass> hosts, List<RepairClass> partials, ICollection<string> listed) =>
        partials.Where(p => hosts.Any(h => p.Uses.IsProperSubsetOf(h.Uses)) && p.Uses.Any(listed.Contains))
                .SelectMany(p => p.Repairs.Select(r => new AccessPartialRepair(r.Units, p.Uses.Where(listed.Contains).ToList())))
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
                    PreviousState = u.Result.PreviousState, Cell = u.Result.Cell, NotUndone = Leaving(u), Together = Together(u),
                    Unusable = u.Unusable.Count == 0 ? null : [.. u.Unusable.Distinct(StringComparer.Ordinal)],
                    LikelyOnly = u.Likely.Count == 0 ? null : [.. u.Likely.OrderBy(r => RepairKey(r.Units), StringComparer.Ordinal).Select(r => Sorted(r.Units))],
                };
                continue;
            }
            foreach (var (r, unit, _) in CausesOf(u.Proved, u.Likely, r => r.Units))
            {
                string id = AccessIdentity.Row(u.Result.Use, unit.Cause);
                if (rows.ContainsKey(id)) continue;
                rows[id] = new AccessRow(id, u.Result.Use, unit.Cause, UnderOf(findings, u.Key, unit), u.Result.Outcome, null)
                { PreviousState = u.Result.PreviousState, Cell = u.Result.Cell, NavmeshesBefore = AccessNavmeshProof.Of(u.Proved), OtherUnits = Sorted(r.Units.Where(x => x.Identity != unit.Identity)), Likely = r.Strength == RepairStrength.Likely ? r.Unknown : null,
                  ProvedTogether = r.Strength == RepairStrength.Likely && u.Proved.Where(p => Inside(r.Units, p.Units)).OrderBy(p => RepairKey(p.Units), StringComparer.Ordinal).Select(p => Sorted(p.Units)).ToList() is { Count: > 0 } with ? with : null };
            }
        }
        return rows.Values.ToList();
    }

    /// <summary>The changes a use with a proved repair has a row for, in the order the rows are made, each with its repair. The likely repairs beside a proved one are causes too, said to be likely; a proved set round a
    /// likely one adds no cause of its own.</summary>
    static IEnumerable<(T Repair, RepairUnit Unit, bool Likely)> CausesOf<T>(IReadOnlyList<T> proved, IReadOnlyList<T> likely, Func<T, IReadOnlyList<RepairUnit>> units) =>
        proved.Where(p => !likely.Any(l => Inside(units(l), units(p)))).OrderBy(r => RepairKey(units(r)), StringComparer.Ordinal).Select(r => (Repair: r, Likely: false))
              .Concat(likely.OrderBy(r => RepairKey(units(r)), StringComparer.Ordinal).Select(r => (Repair: r, Likely: true))).SelectMany(x => Sorted(units(x.Repair)).Select(u => (x.Repair, u, x.Likely)));

    /// <summary>The warning a row of this use and change stands under, or null.</summary>
    static string? UnderOf(IReadOnlyList<AccessFinding> findings, string use, RepairUnit unit) =>
        (findings.FirstOrDefault(f => f.Units.Any(x => x.Identity == unit.Identity) && f.Impacts.Any(i => AccessIdentity.Use(i.Use) == use))
         ?? findings.FirstOrDefault(f => f.PartialRepairs.Any(p => p.Uses.Contains(use) && p.Units.Any(x => x.Identity == unit.Identity)))
         ?? findings.FirstOrDefault(f => f.LikelyRepairs?.Any(l => l.Uses.Contains(use) && l.Units.Any(x => x.Identity == unit.Identity)) == true))?.FindingId;

    /// <summary>What of a saved join's rows is not what its warnings give, in one sentence, or null: every interaction under a warning has the rows <see cref="Rows"/> writes for its repairs, each of the interaction and change its identity names, under the same warning,
    /// with the changes it was proved together with, as proved or only likely, and lost at the same step; and no other row names a change or a warning. A row of no known cause under no warning is an interaction for which no change was singled out.</summary>
    internal static string? RowsDisagreement(IReadOnlyList<AccessFinding> warnings, IReadOnlyList<AccessRow> rows)
    {
        var expected = new SortedDictionary<string, (string? Under, string Others, bool Likely, AccessOutcome Outcome)>(StringComparer.Ordinal);
        foreach (var g in warnings.SelectMany(f => f.Impacts.Select(i => (Finding: f, Impact: i, Use: AccessIdentity.Use(i.Use)))).GroupBy(x => x.Use, StringComparer.Ordinal))
        {
            var (finding, impact, use) = g.First();
            if (impact.Repairs.Count == 0) { expected[AccessIdentity.Row(impact.Use, null)] = (finding.FindingId, "", false, impact.Outcome); continue; }
            var likely = (finding.LikelyRepairs ?? []).Where(l => l.Uses.Contains(use)).Select(l => l.Units).ToList();
            foreach (var (repair, unit, only) in CausesOf(impact.Repairs, likely, r => r))
                expected.TryAdd(AccessIdentity.Row(impact.Use, unit.Cause), (UnderOf(warnings, use, unit), RepairKey(repair.Where(x => x.Identity != unit.Identity)), only, impact.Outcome));
        }
        if (rows.FirstOrDefault(r => r.Identity != AccessIdentity.Row(r.Use, r.Cause == AccessIdentity.UnknownCause ? null : r.Cause)) is { } renamed)
            return $"The joined file's row {renamed.Identity} is about another interaction or change, {AccessIdentity.Use(renamed.Use)} and {renamed.Cause}.";
        var got = rows.ToDictionary(r => r.Identity, StringComparer.Ordinal);
        foreach (var (id, want) in expected)
            if (!got.TryGetValue(id, out var row)) return $"The joined file has no row {id}, which its warning {want.Under} rests on.";
            else if (row.FindingId != want.Under) return $"The joined file puts the row {id} under {row.FindingId ?? "no warning"} and its warnings put it under {want.Under ?? "none"}.";
            else if (RepairKey(row.OtherUnits) != want.Others) return $"The joined file's row {id} does not name the changes that its warning proves together with it.";
            else if (row.Likely is not null != want.Likely) return $"The joined file's row {id} and its warning do not agree on whether its change is proved or only likely.";
            else if (row.Outcome.Kind != want.Outcome.Kind || row.Outcome.Step != want.Outcome.Step) return $"The joined file's row {id} ends at {row.Outcome.Step} and its warning says {want.Outcome.Step}.";
        return rows.FirstOrDefault(r => !expected.ContainsKey(r.Identity) && (r.FindingId is not null || r.Cause != AccessIdentity.UnknownCause)) is { } stray
             ? $"The joined file has the row {stray.Identity}, which none of its warnings gives." : null;
    }

    static AccessImpact Impact(LostUse u, string repairedBy, IEnumerable<RepairUnit> alsoNeeds) =>
        new(u.Result.Use, u.Result.Outcome, repairedBy, Sorted(alsoNeeds), 1)
        {
            BySetup = u.Result.BySetup, Cell = u.Result.Cell, ObstacleDepth = u.Result.ObstacleDepth, SeenBeside = u.Result.Notes ?? [], TargetPlugin = u.Result.TargetPlugin,
            Repairs = u.Proved.OrderBy(r => RepairKey(r.Units), StringComparer.Ordinal).Select(r => Sorted(r.Units)).ToList(),
            NotTried = u.Result.Search?.LeftUntried, NotUndone = Leaving(u), Together = Together(u),
        };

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
        bool With(AccessRepair? r) => cause is null || r?.Units?.Any(u => u is not null && AccessIdentity.SameSlot.Equals(u.Cause, cause)) == true;
        return Singly(found.Proved, found.Likely).Any(With) ? (true, null)
            : (false, found.Likely.FirstOrDefault(With)?.Unknown!.Sentence ?? found.Unusable.Where(x => With(x.Repair)).Select(x => x.Said(target)).FirstOrDefault());
    }

    internal static bool Inside(IReadOnlyList<RepairUnit> part, IReadOnlyList<RepairUnit> whole) => part.Count < whole.Count && part.All(u => whole.Any(x => x.Identity == u.Identity));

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
