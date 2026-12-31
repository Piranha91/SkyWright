using System.Numerics;
using System.Text;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>Where the lost uses of a result are said, counted as distinct uses: each in a warning that names a proved change, in one that names only likely ones, or, where no change was found, in a row of its
/// own that says so. Never in two of the three and never in none.</summary>
static class LossPlaces
{
    public static (int Proved, int Likely, int None) Check(AccessFindings f, params AccessCheckResult[] results)
    {
        static HashSet<string> Uses(IEnumerable<AccessUse> uses) => uses.Select(AccessIdentity.Use).ToHashSet(StringComparer.Ordinal);
        var lost = Uses(results.SelectMany(r => r.Uses.Where(u => u.Use.Kind == r.Kind && AccessCauses.IsLoss(u))).Select(u => u.Use));
        var proved = Uses(f.Findings.Where(x => x.Shape != FindingShape.LikelyOnly).SelectMany(x => x.Impacts).Select(i => i.Use));
        var listed = f.Findings.Where(x => x.Shape == FindingShape.LikelyOnly).SelectMany(x => x.Impacts).Select(i => i.Use).ToList(); var likely = Uses(listed);
        var none = f.Rows.Where(r => r.FindingId is null).ToList(); var alone = Uses(none.Select(r => r.Use));
        Assert.Equal(listed.Count, likely.Count);
        Assert.All(none, r => Assert.True(r.Cause == AccessIdentity.UnknownCause && r.LikelyOnly is null && r.Likely is null, $"{r.Identity} is in no warning, and a change was found for it"));
        Assert.Equal(lost.Order(StringComparer.Ordinal), proved.Concat(likely).Concat(alone).Order(StringComparer.Ordinal));
        Assert.Equal(lost.Count, proved.Count + likely.Count + alone.Count);
        return (proved.Count, likely.Count, alone.Count);
    }
}

/// <summary>Hand-built access check results for the findings, the join and the recheck: each lost use with its repairs, each
/// repair with a valid proof in the result's own measurement table (every unit undone reaches the use in the strict pass; each
/// proper subset, in the generous pass, does not), and "needed" proved where asked.</summary>
sealed class ResultBuilder
{
    public const string Setup = MovementSetup.OrdinaryName;
    public static readonly string Baseline = AccessPreviousState.OfArm(AccessArms.WithoutSelection).Key;

    public static AccessConfigurationIdentity Cfg(string calibration = "aaaa") =>
        new(calibration, ActiveSetup.OrdinaryStated("test"), [], "markers", AccessConfigurationIdentity.CurrentModelVersion);

    public static RepairUnit Ref(string id, string plugin = "Mod.esp") => new(RepairUnitKind.PlacedReference, $"{id}:{plugin}", plugin, UndoKind.ReferenceRemoved);
    public static RepairUnit Nav(string id, string plugin = "Strip.esp") => new(RepairUnitKind.NavmeshRecord, $"{id}:{plugin}", plugin, UndoKind.NavmeshBackToBaseline);
    public static AccessUse Npc(string id, string origin = "") => new(AccessCheckKind.NpcAccess, "sit", $"{id}:Chairs.esp", AccessActors.NpcsInRoom, origin == "" ? null : origin);
    public static AccessUse Player(string id) => new(AccessCheckKind.PlayerAccess, "sit", $"{id}:Chairs.esp", AccessActors.Player);
    public static AccessConnection Edge(int from, int to, string navmesh = "000D01:Strip.esp") =>
        AccessConnections.NavmeshEdge(navmesh, from, to, new Vector3(512, from * 64, 0), new Vector3(512, from * 64 + 64, 0));

    /// <summary>The connection a placed object blocks.</summary>
    public static AccessConnection Blocks(RepairUnit wall) =>
        AccessConnections.Obstacle(wall.FormKey, new AccessTransition("000D01:Strip.esp", "1", "2", false));

    public static AccessOutcome LostAt(AccessStep step) => new(AccessOutcomeKind.Lost, step);

    /// <summary>A repair to build: its units (in the order the search undid them), whether it is only likely, which units are
    /// proved needed, and the lost connections it restores.</summary>
    public sealed record Rep(RepairUnit[] Units, bool Likely = false, RepairUnit[]? Needed = null, AccessConnection[]? Restores = null, bool BrokenProof = false);

    public static Rep R(params RepairUnit[] units) => new(units);

    readonly AccessCheckKind _kind;
    readonly AccessConfigurationIdentity? _cfg;
    readonly List<AccessUseResult> _uses = new();
    readonly SortedDictionary<string, AccessMeasurement> _m = new(StringComparer.Ordinal);

    public ResultBuilder(AccessCheckKind kind, AccessConfigurationIdentity? cfg = null, bool noConfiguration = false)
    { _kind = kind; _cfg = noConfiguration ? null : cfg ?? Cfg(); }

    public static ResultBuilder Npcs() => new(AccessCheckKind.NpcAccess);
    public static ResultBuilder Players() => new(AccessCheckKind.PlayerAccess);

    string CfgKey => (_cfg ?? Cfg()).Key;

    AccessMeasurement M(string useKey, AccessPass pass, AccessStep? last, IEnumerable<RepairUnit> undone)
    {
        var list = undone.OrderBy(u => u.Identity, StringComparer.Ordinal).ToList();
        string id = $"{useKey}#{pass}#{(last is { } l && l == AccessStep.Completion ? "reach" : "stop")}#{string.Join("+", list.Select(u => u.Identity))}";
        if (!_m.TryGetValue(id, out var m))
            _m[id] = m = new AccessMeasurement(id, useKey, Setup, CfgKey, AccessArms.Combined, Baseline, list, pass, AccessMeasurementStatus.Completed, last);
        return m;
    }

    /// <summary>A lost use with the given repairs.</summary>
    public ResultBuilder Lost(AccessUse use, params Rep[] repairs) => Add(use, LostAt(First(use.Kind)), repairs);

    public static AccessStep First(AccessCheckKind kind) => kind == AccessCheckKind.NpcAccess ? AccessStep.WalkingGroundAtUsePoint : AccessStep.StanceReached;

    public ResultBuilder Add(AccessUse use, AccessOutcome outcome, Rep[] repairs, AccessPreviousState? previous = null)
    {
        string key = AccessIdentity.Use(use);
        var built = new List<AccessRepair>();
        var needed = new List<NeededFact>();
        foreach (var rep in repairs)
        {
            var units = rep.Units;
            var subsets = new List<string>();
            for (int mask = 0; mask < (1 << units.Length) - 1; mask++)
            {
                // a smaller set that is a likely repair of the same use was reached in the generous pass and not in the strict one
                var some = Enumerable.Range(0, units.Length).Where(i => (mask & (1 << i)) != 0).Select(i => units[i]).ToList();
                bool likely = repairs.Any(o => o.Likely && o.Units.Select(u => u.Identity).ToHashSet().SetEquals(some.Select(u => u.Identity)));
                subsets.Add(M(key, AccessPass.Generous, likely ? AccessStep.Completion : AccessStep.Start, some).Id);
            }
            AccessRepair r;
            if (!rep.Likely)
                r = new AccessRepair(key, Setup, AccessStep.Completion, units, RepairStrength.Proved, M(key, AccessPass.Strict, AccessStep.Completion, units).Id, subsets);
            else
                r = new AccessRepair(key, Setup, AccessStep.Completion, units, RepairStrength.Likely, M(key, AccessPass.Generous, AccessStep.Completion, units).Id, subsets,
                                     NotAssessedReason.Of(NotAssessedCode.NpcShapeUnread, ("target", use.Target), ("why", "the model of the doorway in Hall holds no collision that can be read")),
                                     M(key, AccessPass.Strict, AccessStep.Start, units).Id);
            if (rep.BrokenProof) r = r with { ProperSubsets = [] };
            built.Add(r with { Restores = rep.Restores ?? [] });
            foreach (var n in rep.Needed ?? [])
            {
                var world = M(key, AccessPass.Generous, AccessStep.Start, units.Where(u => u.Identity != n.Identity));
                needed.Add(new NeededFact(key, Setup, AccessStep.Completion, n, world.Id,
                    Enum.GetValues<NeededDimension>().Select(d => new NeededCoverage(d, [], "fixed in this hand-built result")).ToList()));
            }
        }
        _uses.Add(new AccessUseResult(use, "000C01:Chairs.esp", outcome, [], built, needed, new RepairSearch(true, built.Count, null, []), "test", [])
        { PreviousState = previous ?? AccessPreviousState.OfArm(AccessArms.WithoutSelection) });
        return this;
    }

    public ResultBuilder Use(AccessUseResult u) { _uses.Add(u); return this; }

    public ResultBuilder Accessible(AccessUse use) =>
        Use(new AccessUseResult(use, "000C01:Chairs.esp", new AccessOutcome(AccessOutcomeKind.Accessible, AccessStep.Completion), [], [], [], null, "test", []));

    public ResultBuilder NotAssessedAt(AccessUse use, AccessStep step) =>
        Use(new AccessUseResult(use, "000C01:Chairs.esp",
            new AccessOutcome(AccessOutcomeKind.NotAssessed, step, NotAssessedReason.Of(NotAssessedCode.NpcShapeUnread, ("target", use.Target), ("why", "the model of the doorway in Hall holds no collision that can be read"))),
            [], [], [], null, "test", []));

    public AccessCheckResult Build() => new(_kind, true, _cfg, _uses.Select(NpcStands.Of).ToList(), [], []) { Measurements = _m.Values.ToList(), SwitchesNotRead = [] };

    public AccessCheckResult Build(IEnumerable<AccessRow> baseAnswers) => Build() with { BaseAnswers = baseAnswers.ToList() };

    public static AccessReceipt Receipt(AccessCheckResult r, AccessProgramState state = AccessProgramState.Ran) =>
        new(r.Kind, state, r, AccessArms.Combined, "inputs-1", Baseline, Setup, AccessConfigurationIdentity.CurrentModelVersion);

    /// <summary>Every field of the findings and rows that a modder or a recheck reads, one line each: equal text is equal output.</summary>
    public static string Dump(AccessFindings f)
    {
        var sb = new StringBuilder();
        foreach (var x in f.Findings) sb.Append(Dump(x));
        foreach (var r in f.Rows)
            sb.Append($"row {r.Identity} finding {r.FindingId ?? "none"} cause {r.Cause} outcome {r.Outcome.Kind}@{r.Outcome.Step} with [{string.Join(", ", r.OtherUnits.Select(u => u.Identity))}] prev {r.PreviousState?.Key}{(r.Likely is { } why ? " likely " + why.Code + (r.ProvedTogether is { } all ? $" proved with [{string.Join(" | ", all.Select(l => string.Join(", ", l.Select(u => u.Identity))))}]" : "") : "")}\n");
        return sb.ToString();
    }

    public static string Dump(AccessFinding x)
    {
        var sb = new StringBuilder();
        sb.Append($"finding {x.FindingId} {x.Shape} [{string.Join(", ", x.Units.Select(u => u.Identity))}] refers [{string.Join(", ", x.RefersTo)}] hosted {x.HostedBy} hosts [{string.Join(", ", x.Hosts)}] same-connection [{string.Join(", ", x.SameConnectionRows)}] inside {x.InsideOneMod}\n");
        foreach (var c in x.LostConnections) sb.Append($"  connection {c.Key}\n");
        foreach (var l in x.LikelyRepairs ?? []) sb.Append($"  likely [{string.Join(", ", l.Units.Select(u => u.Identity))}] for [{string.Join(", ", l.Uses)}]: {l.Why.Code}\n");
        foreach (var p in x.PartialRepairs) sb.Append($"  partial [{string.Join(", ", p.Units.Select(u => u.Identity))}] reopens [{string.Join(", ", p.Uses)}]\n");
        foreach (var i in x.Impacts)
            sb.Append($"  impact {AccessIdentity.Use(i.Use)} {i.Outcome.Kind}@{i.Outcome.Step} by {i.RepairedBy} also [{string.Join(", ", i.AlsoNeeds.Select(u => u.Identity))}] also-findings [{string.Join(", ", i.AlsoNeedsFindings)}] with [{string.Join(", ", i.RepairedWith)}] listed {i.ListedUnder}\n");
        return sb.ToString();
    }

    /// <summary>The finding listing <paramref name="unit"/>.</summary>
    public static AccessFinding Of(AccessFindings f, RepairUnit unit) => Assert.Single(f.Findings.Where(x => x.Units.Any(u => u.Identity == unit.Identity)));
}
