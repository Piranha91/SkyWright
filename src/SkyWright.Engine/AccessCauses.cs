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
/// result's configuration and movement setup. A likely repair is a lead and groups nothing.</item>
/// <item>Repairs that reopen exactly the same uses form one class. A class whose uses are a strict subset of another class's is a
/// partial repair, listed under the warnings of that class. Every other class is a warning: one unit; a set of alternatives
/// named once; or, for one repair of several units, one warning per unit, each impact naming the others it also needs only
/// where "needed" is proved.</item>
/// <item>A navmesh record is no cause by itself: each separate break in it is a warning, holding the uses whose repairs restore
/// a lost connection of that break (a load door and the uses behind it are one break's impacts). Where a use came without a
/// connection, or breaks share one, they were not shown apart: one warning, "causes not separated", its impacts distinct.</item>
/// <item>Warnings that share a use and list different uses refer to each other; a use listed under several is counted once.</item>
/// <item>A lost use with no proved repair keeps one row with the cause "unknown", grouped with nothing.</item>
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
            var common = c.Repairs.Skip(1).Aggregate(c.Repairs[0].Units.Select(u => u.Identity).ToHashSet(StringComparer.Ordinal),
                                                      (s, r) => { s.IntersectWith(r.Units.Select(u => u.Identity)); return s; });
            foreach (var unit in c.Repairs[0].Units.Where(u => common.Contains(u.Identity)))
            {
                if (!unitFindings.TryGetValue(unit.Identity, out var f)) unitFindings[unit.Identity] = f = new UnitFinding(unit);
                foreach (var use in c.Uses) f.Impacts[use] = c;
                f.Classes.Add(c);
            }
            var rest = c.Repairs.Select(r => Sorted(r.Units.Where(u => !common.Contains(u.Identity)))).ToList();
            if (c.Repairs.Count < 2 || rest.Any(x => x.Count == 0)) continue;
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

        // listed under, refers to
        var listed = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var b in built) foreach (var u in b.Uses) listed[u] = listed.GetValueOrDefault(u) + 1;
        var findings = built.Select(b => b.Finding with
        {
            Impacts = b.Finding.Impacts.Select(i => i with { ListedUnder = listed[AccessIdentity.Use(i.Use)] })
                                       .OrderBy(i => AccessIdentity.Use(i.Use), StringComparer.Ordinal).ToList(),
            RefersTo = built.Where(o => o.Finding.FindingId != b.Finding.FindingId && o.Uses.Overlaps(b.Uses) && !o.Uses.SetEquals(b.Uses))
                            .Select(o => o.Finding.FindingId).Distinct().Order(StringComparer.Ordinal).ToList(),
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
        public readonly HashSet<string> Needed = new(StringComparer.Ordinal);
        public AccessRepair Repair(string repairKey) => Proved.First(r => RepairKey(r.Units) == repairKey);
    }

    static SortedDictionary<string, LostUse> LostUses(IReadOnlyList<AccessCheckResult> results)
    {
        var lost = new SortedDictionary<string, LostUse>(StringComparer.Ordinal);
        foreach (var result in results)
        {
            // a proof binds to the result's own table, configuration and identified movement setup; without them nothing is proved
            var table = result.Configuration is { } cfg ? new AccessMeasurementTable(cfg.Key, result.Measurements) : null;
            string? setup = result.Configuration?.Setup.Setup?.Name;
            foreach (var u in result.Uses)
            {
                if (u.Use.Kind != result.Kind || !IsLoss(u)) continue;
                string key = AccessIdentity.Use(u.Use);
                if (!lost.TryGetValue(key, out var l)) lost[key] = l = new LostUse(key, u);
                if (table is null || setup is null) continue;
                foreach (var r in u.Repairs)
                    if (r.Strength == RepairStrength.Proved && r.UseKey == key && r.Setup == setup && r.ProofProblem(table) is null
                        && !l.Proved.Any(p => RepairKey(p.Units) == RepairKey(r.Units)))
                        l.Proved.Add(r);
                foreach (var n in u.Needed)
                    if (n.UseKey == key && n.Setup == setup && n.ProofProblem(table) is null) l.Needed.Add(n.Unit.Identity);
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
        var shape = f.Unit.Kind == RepairUnitKind.NavmeshRecord && impacts.Count > 1 && connections.Count == 0
            ? FindingShape.RecordLevelCausesNotSeparated : FindingShape.OneUnit;
        var finding = new AccessFinding(id, shape, [f.Unit],
            impacts.Select(i => Impact(i.Use, RepairedBy(i.Repairs),
                                       i.Repairs.SelectMany(r => r.Units).DistinctBy(x => x.Identity)
                                                .Where(x => x.Identity != f.Unit.Identity && i.Use.Needed.Contains(x.Identity)))).ToList(),
            [], null, null)
        { LostConnections = connections, PartialRepairs = PartialsUnder(f.Classes, partials, uses.Keys), LoadDoors = LoadDoors(impacts.Select(i => i.Use)) };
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
        { LostConnections = connections, PartialRepairs = PartialsUnder(j.Classes, partials, j.Impacts.Keys), Alternatives = j.Choice, LoadDoors = LoadDoors(impacts.Select(i => i.Use)) };
        return new Built(finding, j.Impacts.Keys.ToHashSet(StringComparer.Ordinal), j.Impacts);
    }

    static IReadOnlyList<string> LoadDoors(IEnumerable<LostUse> uses) => uses.Where(u => AccessActions.IsLoadDoor(u.Result.Use)).Select(u => u.Key).ToList();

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
                rows[id] = new AccessRow(id, u.Result.Use, AccessIdentity.UnknownCause, null, u.Result.Outcome, null) { PreviousState = u.Result.PreviousState, Cell = u.Result.Cell };
                continue;
            }
            foreach (var r in u.Proved.OrderBy(r => RepairKey(r.Units), StringComparer.Ordinal))
                foreach (var unit in Sorted(r.Units))
                {
                    string id = AccessIdentity.Row(u.Result.Use, unit.Cause);
                    if (rows.ContainsKey(id)) continue;
                    string? finding = findings.FirstOrDefault(f => f.Units.Any(x => x.Identity == unit.Identity) && f.Impacts.Any(i => AccessIdentity.Use(i.Use) == u.Key))?.FindingId
                                      ?? findings.FirstOrDefault(f => f.PartialRepairs.Any(p => p.Uses.Contains(u.Key) && p.Units.Any(x => x.Identity == unit.Identity)))?.FindingId;
                    rows[id] = new AccessRow(id, u.Result.Use, unit.Cause, finding, u.Result.Outcome, null)
                    { PreviousState = u.Result.PreviousState, Cell = u.Result.Cell, OtherUnits = Sorted(r.Units.Where(x => x.Identity != unit.Identity)) };
                }
        }
        return rows.Values.ToList();
    }

    static AccessImpact Impact(LostUse u, string repairedBy, IEnumerable<RepairUnit> alsoNeeds) =>
        new(u.Result.Use, u.Result.Outcome, repairedBy, Sorted(alsoNeeds), 1)
        {
            BySetup = u.Result.BySetup, Cell = u.Result.Cell, ObstacleDepth = u.Result.ObstacleDepth, SeenBeside = u.Result.Notes ?? [], TargetPlugin = u.Result.TargetPlugin,
            Repairs = u.Proved.OrderBy(r => RepairKey(r.Units), StringComparer.Ordinal).Select(r => Sorted(r.Units)).ToList(),
        };

    /// <summary>The valid lost connections every list holds (by <see cref="AccessConnection.Same"/>), in key order.</summary>
    static IReadOnlyList<AccessConnection> Common(IReadOnlyList<IReadOnlyList<AccessConnection>> lists)
    {
        if (lists.Count == 0) return [];
        return lists[0].Where(c => c.Problem() is null && lists.All(l => l.Any(o => o.Problem() is null && o.Same(c))))
                       .GroupBy(c => c.Key).Select(g => g.First()).OrderBy(c => c.Key, StringComparer.Ordinal).ToList();
    }

    static IReadOnlyList<RepairUnit> Sorted(IEnumerable<RepairUnit> units) => units.OrderBy(u => u.Identity, StringComparer.Ordinal).ToList();

    static string RepairKey(IEnumerable<RepairUnit> units) => string.Join("\n", units.Select(u => u.Identity).Order(StringComparer.Ordinal));

    /// <summary>A finding id: the kind of grouping and its canonical units, hashed; never the impacts, so a use added elsewhere
    /// does not change it.</summary>
    static string Id(string kind, string canonical) =>
        "access-finding:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(kind + "\n" + canonical)))[..20];
}
