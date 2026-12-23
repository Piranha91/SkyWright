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
/// <item>A navmesh record's warning over several uses is one cause only when one lost connection is restored for every
/// impact; otherwise it is "causes not separated", its impacts kept distinct.</item>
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

        // warnings: a unit finding per unit of a one-repair class (merged by unit), a joint finding per class of alternatives
        var unitFindings = new SortedDictionary<string, UnitFinding>(StringComparer.Ordinal);
        var built = new List<Built>();
        foreach (var c in maximal)
        {
            if (c.Repairs.Count > 1) { built.Add(Alternatives(c, lost, partials)); continue; }
            var r = c.Repairs[0];
            foreach (var unit in r.Units)
            {
                if (!unitFindings.TryGetValue(unit.Identity, out var f)) unitFindings[unit.Identity] = f = new UnitFinding(unit);
                foreach (var use in c.Uses) f.Impacts[use] = r;
                f.Classes.Add(c);
            }
        }
        foreach (var f in unitFindings.Values) built.Add(OneUnit(f, lost, partials));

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
        public readonly SortedDictionary<string, RepairEntry> Impacts = new(StringComparer.Ordinal);
        public readonly List<RepairClass> Classes = new();
    }

    sealed record Built(AccessFinding Finding, IReadOnlySet<string> Uses);

    static Built OneUnit(UnitFinding f, SortedDictionary<string, LostUse> lost, List<RepairClass> partials)
    {
        var impacts = f.Impacts.Select(p => (Use: lost[p.Key], Repair: lost[p.Key].Repair(p.Value.Key))).ToList();
        var connections = Common(impacts.Select(i => i.Repair.Restores).ToList());
        var shape = f.Unit.Kind == RepairUnitKind.NavmeshRecord && impacts.Count > 1 && connections.Count == 0
            ? FindingShape.RecordLevelCausesNotSeparated : FindingShape.OneUnit;
        var finding = new AccessFinding(Id("unit", f.Unit.Identity), shape, [f.Unit],
            impacts.Select(i => Impact(i.Use, i.Repair.Combination,
                                       i.Repair.Units.Where(x => x.Identity != f.Unit.Identity && i.Use.Needed.Contains(x.Identity)))).ToList(),
            [], null, null)
        { LostConnections = connections, PartialRepairs = PartialsUnder(f.Classes, partials) };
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
        { LostConnections = connections, PartialRepairs = PartialsUnder([c], partials) };
        return new Built(finding, c.Uses);
    }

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
                rows[id] = new AccessRow(id, u.Result.Use, AccessIdentity.UnknownCause, null, u.Result.Outcome, null) { PreviousState = u.Result.PreviousState };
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
                    { PreviousState = u.Result.PreviousState, OtherUnits = Sorted(r.Units.Where(x => x.Identity != unit.Identity)) };
                }
        }
        return rows.Values.ToList();
    }

    static AccessImpact Impact(LostUse u, string repairedBy, IEnumerable<RepairUnit> alsoNeeds) =>
        new(u.Result.Use, u.Result.Outcome, repairedBy, Sorted(alsoNeeds), 1) { BySetup = u.Result.BySetup };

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
