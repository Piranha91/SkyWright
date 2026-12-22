using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>Repair proofs against a saved measurement table (Codex's S0 review item 1): valid proofs are accepted and each
/// fault is refused with its own sentence. The four "Codex reproduction" tests were accepted by the S0 contracts
/// (impl/S0fix/repro-old/console-old.txt) and are refused now.</summary>
public class AccessRepairProofTests
{
    const string Cfg = "cfg-1", Base = "baseline:Master.esm", Ord = "ordinary";
    const string U1 = "000B01:AxC.esp", U2 = "000B02:AxC.esp", U3 = "000B03:AxC.esp";
    static readonly string Use = AccessIdentity.Use(new AccessUse(AccessCheckKind.NpcAccess, "sit", "000801:AxMaster.esm", AccessActors.NpcsInRoom));
    static readonly string PlayerUse = AccessIdentity.Use(new AccessUse(AccessCheckKind.PlayerAccess, "sit", "000801:AxMaster.esm", AccessActors.Player));
    static RepairUnit Ref(string k) => new(RepairUnitKind.PlacedReference, k, "AxC.esp", UndoKind.ReferenceRemoved);

    static AccessMeasurement M(string id, AccessPass pass, AccessStep? last, params string[] undone) =>
        new(id, Use, Ord, Cfg, Base, undone, pass, AccessMeasurementStatus.Completed, last);

    /// <summary>A valid proved pair: both undone reaches Completion strictly; each single and nothing undone stop early.</summary>
    static List<AccessMeasurement> PairTable() =>
    [
        M("all", AccessPass.Strict, AccessStep.Completion, U1, U2),
        M("none", AccessPass.Generous, AccessStep.Start),
        M("s1", AccessPass.Generous, AccessStep.WalkingGroundAtUsePoint, U1),
        M("s2", AccessPass.Generous, null, U2),
    ];
    static AccessRepair Pair(params string[] subsets) =>
        new(Use, Ord, AccessStep.Completion, [Ref(U1), Ref(U2)], RepairStrength.Proved, "all", subsets.Length > 0 ? subsets : ["none", "s1", "s2"]);
    static string? Check(AccessRepair r, IEnumerable<AccessMeasurement> t) => r.ProofProblem(new AccessMeasurementTable(Cfg, t));

    [Fact]
    public void A_valid_proved_pair_is_accepted()
    {
        Assert.Null(Check(Pair(), PairTable()));
        Assert.Null(Check(new AccessRepair(Use, Ord, AccessStep.Completion, [Ref(U1)], RepairStrength.Proved, "all1", ["none"]),
                          [M("all1", AccessPass.Strict, AccessStep.Completion, U1), M("none", AccessPass.Generous, AccessStep.Start)]));
    }

    [Fact]
    public void A_valid_likely_repair_is_accepted_and_names_its_unknown()
    {
        var unknown = NotAssessedReason.Of(NotAssessedCode.NpcGapUnmeasured);
        var t = PairTable();
        t[0] = M("all", AccessPass.Generous, AccessStep.Completion, U1, U2);
        t.Add(M("allStrict", AccessPass.Strict, AccessStep.WalkingGroundAtUsePoint, U1, U2));
        var likely = Pair() with { Strength = RepairStrength.Likely, Unknown = unknown, StrictWithAll = "allStrict" };
        Assert.Null(Check(likely, t));
        Assert.Equal("A likely repair names what is unknown.", Check(likely with { Unknown = null }, t));
        Assert.Equal("A likely repair needs the strict measurement of the same units that did not reach the use.", Check(likely with { StrictWithAll = null }, t));
        t[^1] = M("allStrict", AccessPass.Strict, AccessStep.Completion, U1, U2);
        Assert.Equal("The strict measurement allStrict reached the use, so the repair is proved, not likely.", Check(likely, t));
        Assert.Equal("A proved repair needs the use reached in the strict pass.", Check(Pair(), PairTable().Select(m => m.Id == "all" ? m with { Pass = AccessPass.Generous } : m)));
        Assert.Equal("A proved repair names no unknown and no failed strict measurement.", Check(Pair() with { Unknown = unknown }, PairTable()));
    }

    [Fact]
    public void Codex_reproduction_credit_under_a_switched_setup_is_refused()
    {
        var t = PairTable();
        t[2] = t[2] with { Setup = "C1" };
        Assert.Equal("The repair's subset measurement s1 was measured with the setup C1, not ordinary; every measurement of a proof uses one setup.", Check(Pair(), t));
        Assert.Equal("The repair's measurement with every unit undone all was measured with the setup ordinary, not C1; every measurement of a proof uses one setup.",
                     Check(Pair() with { Setup = "C1" }, PairTable()));
    }

    [Fact]
    public void Codex_reproduction_a_success_that_only_reached_the_start_is_refused()
    {
        var t = PairTable();
        t[0] = M("all", AccessPass.Strict, AccessStep.Start, U1, U2);
        Assert.Equal("The measurement all established only Start, short of the claimed step Completion.", Check(Pair(), t));
        t[0] = M("all", AccessPass.Strict, null, U1, U2);
        Assert.Equal("The measurement all established only nothing, short of the claimed step Completion.", Check(Pair(), t));
    }

    [Fact]
    public void A_comparison_may_fail_earlier_than_the_claimed_step()
    {
        // a subset that failed at the very start still counts as not reaching
        var t = PairTable();
        t[2] = M("s1", AccessPass.Generous, null, U1);
        Assert.Null(Check(Pair(), t));
        // a subset that got past the claimed step reached it: the set is not minimal
        var shallow = Pair() with { ClaimedStep = AccessStep.WalkingGroundAtUsePoint };
        Assert.Equal("The use was reached with 000B01:AxC.esp, so the set is not minimal.", Check(shallow, PairTable()));
    }

    [Fact]
    public void Codex_reproduction_contradictory_results_for_one_subset_are_refused()
    {
        var t = PairTable();
        t.Add(M("s1b", AccessPass.Generous, AccessStep.Completion, U1));
        Assert.Equal("The measurements s1 and s1b with 000B01:AxC.esp contradict each other.", Check(Pair("none", "s1", "s1b", "s2"), t));
        t[^1] = M("s1b", AccessPass.Generous, AccessStep.Start, U1);
        Assert.Equal("The measurements s1 and s1b measure 000B01:AxC.esp twice.", Check(Pair("none", "s1", "s1b", "s2"), t));
    }

    [Fact]
    public void Codex_reproduction_an_empty_necessity_proof_is_refused()
    {
        var unit = Ref(U1);
        var t = new AccessMeasurementTable(Cfg, [M("world", AccessPass.Generous, AccessStep.Start, U2)]);
        var empty = new NeededFact(Use, Ord, AccessStep.Completion, unit, "world", []);
        Assert.Equal("The needed proof does not cover the dimension BaseRecord.", empty.ProofProblem(t));
    }

    [Fact]
    public void Thirty_two_units_are_refused_before_any_subset_is_formed()
    {
        var units = Enumerable.Range(1, 32).Select(i => Ref($"{0xB00 + i:X6}:AxC.esp")).ToList();
        var r = new AccessRepair(Use, Ord, AccessStep.Completion, units, RepairStrength.Proved, "all", []);
        Assert.Equal("A repair of 32 units is larger than the 3 the search proves; it can only be shown as worked together.", Check(r, []));
        Assert.Equal("A repair of 4 units is larger than the 3 the search proves; it can only be shown as worked together.", Check(r with { Units = units.Take(4).ToList() }, []));
    }

    [Fact]
    public void Each_other_fault_has_its_own_sentence()
    {
        var t = PairTable();
        Assert.Equal("A repair needs at least one unit.", Check(Pair() with { Units = [] }, t));
        Assert.Equal("A repair names one unit twice.", Check(Pair() with { Units = [Ref(U1), Ref(U1.ToLowerInvariant())] }, t));
        Assert.Equal("The unit 000B01:AxC.esp is a PlacedReference, which cannot be undone by NavmeshRemoved.",
                     Check(Pair() with { Units = [Ref(U1) with { Undo = UndoKind.NavmeshRemoved }, Ref(U2)] }, t));
        Assert.Equal("The measurement table holds the id s1 twice.", Check(Pair(), t.Append(t[2])));
        Assert.Equal("The repair claims the step AimLine, which is not a step of a Npc use.", Check(Pair() with { ClaimedStep = AccessStep.AimLine }, t));
        Assert.Equal("The repair's measurement with every unit undone names the measurement 'missing', which is not in the saved measurement table.",
                     Check(Pair() with { WithAll = "missing" }, t));
        Assert.Equal("The measurement all does not undo exactly the repair's units.", Check(Pair() with { Units = [Ref(U1), Ref(U2), Ref(U3)] }, t));
        Assert.Equal("No saved measurement with 000B02:AxC.esp.", Check(Pair("none", "s1"), t));
        Assert.Equal("The repair lists the measurement s1 twice.", Check(Pair("none", "s1", "s1", "s2"), t));
        t.Add(M("stray", AccessPass.Generous, AccessStep.Start, U3));
        Assert.Equal("The measurement stray undoes 000B03:AxC.esp, which is not a proper subset of the repair's units.", Check(Pair("none", "s1", "s2", "stray"), t));
        t[^1] = M("strict1", AccessPass.Strict, AccessStep.Start, U1);
        Assert.Equal("The measurement strict1 with 000B01:AxC.esp was not the generous pass.", Check(Pair("none", "strict1", "s2"), t));
    }

    [Fact]
    public void Measurements_are_bound_to_the_use_configuration_and_baseline_and_an_aborted_one_proves_nothing()
    {
        var t = PairTable();
        t[1] = t[1] with { UseKey = PlayerUse, LastStep = AccessStep.Start };
        Assert.Equal($"The repair's subset measurement none measured another use ({PlayerUse}), not {Use}.", Check(Pair(), t));
        t = PairTable(); t[1] = t[1] with { ConfigurationKey = "cfg-2" };
        Assert.Equal("The repair's subset measurement none was measured under another configuration than this run's.", Check(Pair(), t));
        t = PairTable(); t[1] = t[1] with { Baseline = "baseline:Other.esm" };
        Assert.Equal("The repair's subset measurement none compared against the baseline baseline:Other.esm, not baseline:Master.esm.", Check(Pair(), t));
        t = PairTable(); t[3] = t[3] with { Status = AccessMeasurementStatus.Aborted, AbortReason = "the undo of the navmesh could not be written" };
        Assert.Equal("The repair's subset measurement s2 was aborted (the undo of the navmesh could not be written), so it proves nothing.", Check(Pair(), t));
        t[3] = t[3] with { AbortReason = null };
        Assert.Equal("The measurement s2 was aborted without saying why.", Check(Pair(), t));
        Assert.Equal("The measurement table names no configuration.", Pair().ProofProblem(new AccessMeasurementTable("", PairTable())));
    }

    [Fact]
    public void Worked_together_is_its_own_label_never_a_repair()
    {
        var units = new[] { U1, U2, U3, "000B04:AxC.esp" }.Select(Ref).ToList();
        var t = new AccessMeasurementTable(Cfg, [M("all4", AccessPass.Generous, AccessStep.Completion, units.Select(u => u.FormKey).ToArray())]);
        var w = new AccessWorkedTogether(Use, Ord, AccessStep.Completion, units, "all4");
        Assert.Null(w.ProofProblem(t));
        Assert.Equal("worked together, not proved to be the smallest change", AccessWorkedTogether.Words);
        Assert.Equal("The measurement all4 did not reach the claimed step Completion.",
                     new AccessWorkedTogether(Use, Ord, AccessStep.Completion, units, "all4").ProofProblem(
                         new AccessMeasurementTable(Cfg, [M("all4", AccessPass.Generous, AccessStep.BodyRoomAtEntry, units.Select(u => u.FormKey).ToArray())])));
        // the same four units as a repair are refused
        Assert.StartsWith("A repair of 4 units", new AccessRepair(Use, Ord, AccessStep.Completion, units, RepairStrength.Proved, "all4", []).ProofProblem(t));
    }

    static AccessMeasurement V(string id, NeededDimension d, AccessStep? last = AccessStep.Start, params string[] undone) =>
        M(id, AccessPass.Generous, last, undone) with { Varied = [d] };

    static (NeededFact Fact, List<AccessMeasurement> Table) Needed()
    {
        var t = new List<AccessMeasurement> { M("world", AccessPass.Generous, AccessStep.WalkingGroundAtUsePoint, U2, U3) };
        var cov = new List<NeededCoverage>();
        foreach (var d in Enum.GetValues<NeededDimension>())
        {
            if (d == NeededDimension.EntryFlags) { cov.Add(new NeededCoverage(d, [], "the chair's base record is not changed by any plugin in the order")); continue; }
            t.Add(V("v-" + d, d, AccessStep.Start, U2));
            cov.Add(new NeededCoverage(d, ["v-" + d]));
        }
        return (new NeededFact(Use, Ord, AccessStep.Completion, Ref(U1), "world", cov), t);
    }

    [Fact]
    public void A_needed_proof_covering_all_six_dimensions_is_accepted()
    {
        var (f, t) = Needed();
        Assert.Null(f.ProofProblem(new AccessMeasurementTable(Cfg, t)));
    }

    [Fact]
    public void A_needed_proof_refuses_each_gap_with_its_own_sentence()
    {
        var (f, t) = Needed();
        var table = new AccessMeasurementTable(Cfg, t);
        NeededFact With(NeededDimension d, NeededCoverage c) => f with { Coverage = f.Coverage.Select(x => x.Dimension == d ? c : x).ToList() };
        Assert.Equal("The needed proof does not cover the dimension Roots.", (f with { Coverage = f.Coverage.Where(c => c.Dimension != NeededDimension.Roots).ToList() }).ProofProblem(table));
        Assert.Equal("The needed proof covers the dimension Roots twice.", (f with { Coverage = [.. f.Coverage, new NeededCoverage(NeededDimension.Roots, ["v-Roots"])] }).ProofProblem(table));
        Assert.Equal("The dimension EntryFlags is marked inapplicable without a reason.", With(NeededDimension.EntryFlags, new(NeededDimension.EntryFlags, [], " ")).ProofProblem(table));
        Assert.Equal("The dimension Roots is both measured and marked inapplicable.", With(NeededDimension.Roots, new(NeededDimension.Roots, ["v-Roots"], "no roots")).ProofProblem(table));
        Assert.Equal("The dimension Roots names no measurement and no reason it does not apply.", With(NeededDimension.Roots, new(NeededDimension.Roots, [])).ProofProblem(table));
        Assert.Equal("The measurement for Roots names the measurement 'v-x', which is not in the saved measurement table.", With(NeededDimension.Roots, new(NeededDimension.Roots, ["v-x"])).ProofProblem(table));
        Assert.Equal("The measurement v-Support did not vary Roots.", With(NeededDimension.Roots, new(NeededDimension.Roots, ["v-Support"])).ProofProblem(table));
        var t2 = t.Select(m => m.Id == "v-Roots" ? m with { LastStep = AccessStep.Completion } : m).ToList();
        Assert.Equal("The use was reached in the measurement v-Roots without 000B01:AxC.esp, so the unit is not needed.", f.ProofProblem(new AccessMeasurementTable(Cfg, t2)));
        t2 = t.Select(m => m.Id == "v-Roots" ? m with { Undone = [U1] } : m).ToList();
        Assert.Equal("The measurement v-Roots undoes 000B01:AxC.esp, which the most generous world must leave alone.", f.ProofProblem(new AccessMeasurementTable(Cfg, t2)));
        t2 = t.Select(m => m.Id == "world" ? m with { Pass = AccessPass.Strict } : m).ToList();
        Assert.Equal("The measurement world was not the generous pass; needed is proved only there.", f.ProofProblem(new AccessMeasurementTable(Cfg, t2)));
    }
}
