using SkyWright.Engine;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>Plan 2.9 "The join" on hand-built results.</summary>
public class AccessJoinTests
{
    static readonly RepairUnit Hall = Nav("000D01"), Wall = Ref("000B01", "Wall.esp");

    static (AccessReceipt Npc, AccessReceipt Player) OneCut() =>
        (Receipt(Npcs().Lost(Npc("000A01"), new Rep([Hall], Restores: [Edge(1, 2)])).Build()),
         Receipt(Players().Lost(Player("000A01"), new Rep([Hall], Restores: [Edge(1, 2)])).Build()));

    static string Summary(AccessJoinResult j) =>
        $"verified {j.Verified}; one check only {j.View.Contains(AccessJoin.OneCheckOnly, StringComparison.Ordinal)}; warnings {j.Warnings.Count}; " +
        $"npc {j.Totals.NpcImpacts?.ToString() ?? "none"}; player {j.Totals.PlayerImpacts?.ToString() ?? "none"}; lost {j.Totals.LostUses}; refusals {j.Refusals.Count}";

    [Fact]
    public void Two_receipts_that_ran_and_agree_give_one_warning_with_npc_and_player_impacts_and_a_combined_count()
    {
        var (n, p) = OneCut();
        var j = AccessJoin.Join(n, p, []);
        Assert.Equal("verified True; one check only False; warnings 1; npc 1; player 1; lost 2; refusals 0", Summary(j));
        Assert.Equal(2, Assert.Single(j.Warnings).Impacts.Count);
        Assert.Equal(2, j.Rows.Count);
        Assert.NotNull(j.NpcConfiguration);
    }

    [Theory]
    [InlineData(AccessProgramState.Skipped)] [InlineData(AccessProgramState.Stopped)] [InlineData(AccessProgramState.Stale)]
    [InlineData(AccessProgramState.Absent)] [InlineData(AccessProgramState.Failed)]
    public void A_program_that_did_not_run_cleanly_leaves_the_others_impacts_in_a_view_of_one_check_only(AccessProgramState state)
    {
        var (n, p) = OneCut();
        Assert.Equal("verified False; one check only True; warnings 1; npc none; player 1; lost 1; refusals 0", Summary(AccessJoin.Join(n with { State = state }, p, [])));
        Assert.Equal("verified False; one check only True; warnings 1; npc 1; player none; lost 1; refusals 0", Summary(AccessJoin.Join(n, p with { State = state }, [])));
        // with the other result absent altogether
        Assert.Equal("verified False; one check only True; warnings 1; npc 1; player none; lost 1; refusals 0",
                     Summary(AccessJoin.Join(n, p with { State = state, Result = null }, [])));
        Assert.Contains("player check", AccessJoin.Join(n, p with { State = state }, []).View);
    }

    [Theory]
    [InlineData("arm")] [InlineData("inputs")] [InlineData("baseline")] [InlineData("setup")] [InlineData("version")]
    public void Receipts_that_disagree_are_refused_with_one_sentence_saying_what_differs(string field)
    {
        var (n, p) = OneCut();
        AccessReceipt Change(AccessReceipt r) => field switch
        {
            "arm" => r with { Arm = AccessArms.Dependencies },
            "inputs" => r with { InputDigest = "inputs-2" },
            "baseline" => r with { Baseline = "baseline-2" },
            "setup" => r with { Setup = "C1" },
            _ => r with { EvidenceVersion = "access-model-0" },
        };
        foreach (var j in new[] { AccessJoin.Join(Change(n), p, []), AccessJoin.Join(n, Change(p), []) })
        {
            Assert.Equal("verified False; one check only False; warnings 0; npc none; player none; lost 0; refusals 1", Summary(j));
            Assert.EndsWith(AccessConfigurationIdentity.SideBySideOpen, Assert.Single(j.Refusals));
            Assert.Equal(Assert.Single(j.Refusals), j.View);
        }
    }

    [Fact]
    public void Receipts_of_the_wrong_kind_are_refused()
    {
        var (n, p) = OneCut();
        foreach (var j in new[] { AccessJoin.Join(p, n, []), AccessJoin.Join(n, n, []), AccessJoin.Join(p, p, []),
                                  AccessJoin.Join(n with { Result = p.Result }, p, []), AccessJoin.Join(n, p with { Result = null }, []),
                                  AccessJoin.Join(p with { State = AccessProgramState.Absent, Result = null }, p, []),
                                  AccessJoin.Join(n, n with { State = AccessProgramState.Skipped, Result = null }, []) })
            Assert.Equal("verified False; one check only False; warnings 0; npc none; player none; lost 0; refusals 1", Summary(j));
    }

    [Fact]
    public void A_finding_is_hosted_only_by_a_row_naming_the_same_lost_connection()
    {
        var (n, p) = OneCut();
        Assert.Equal("route-1", Assert.Single(AccessJoin.Join(n, p, [new OtherCheckRow("route", "route-1", Edge(1, 2), Hall.FormKey)]).Warnings).HostedBy);
        var other = Assert.Single(AccessJoin.Join(n, p, [new OtherCheckRow("route", "route-2", Edge(3, 4), Hall.FormKey)]).Warnings);
        Assert.Null(other.HostedBy);
        Assert.Equal(["route-2"], other.RefersTo);                             // the same navmesh, another connection
        // an absent host hides nothing: the warning and its impacts stay
        var none = AccessJoin.Join(n, p, []);
        Assert.Null(Assert.Single(none.Warnings).HostedBy);
        Assert.Equal(1, none.Totals.Warnings);
    }

    [Fact]
    public void Several_rows_naming_the_same_lost_connection_leave_one_warning_hosted_by_the_first_and_list_the_others_on_it()
    {
        // plan 13.110 ruling 5: the first by check and identity hosts; the others are cross-references on the finding
        var (n, p) = OneCut();
        OtherCheckRow[] rows =
        [
            new("route", "route-9", Edge(1, 2), Hall.FormKey),
            new("geometry.route-cut", "cut-2", Edge(1, 2), Hall.FormKey),
            new("route", "route-1", Edge(1, 2), Hall.FormKey),
            new("route", "route-5", Edge(3, 4), Hall.FormKey),
        ];
        foreach (var order in new[] { rows, rows.Reverse().ToArray() })
        {
            var j = AccessJoin.Join(n, p, order);
            var w = Assert.Single(j.Warnings);
            Assert.Equal(1, j.Totals.Warnings);
            Assert.Equal("cut-2", w.HostedBy);
            Assert.Equal(["route-1", "route-9"], w.SameConnectionRows);
            Assert.Equal(["route-5"], w.RefersTo);
            Assert.Empty(w.Hosts);
        }
        // a single row naming it: it hosts and nothing else is listed
        Assert.Empty(Assert.Single(AccessJoin.Join(n, p, [rows[2]]).Warnings).SameConnectionRows);
    }

    [Fact]
    public void A_finding_without_a_shared_lost_connection_is_never_hosted()
    {
        var n = Receipt(Npcs().Lost(Npc("000A01"), R(Wall)).Build());
        var j = AccessJoin.Join(n, Receipt(Players().Build()), [new OtherCheckRow("route", "route-1", Edge(1, 2), Hall.FormKey)]);
        Assert.Null(Assert.Single(j.Warnings).HostedBy);
    }

    [Fact]
    public void A_lead_is_hosted_under_the_proven_finding_and_never_hosts_it()
    {
        var (n, p) = OneCut();
        var w = Assert.Single(AccessJoin.Join(n, p, [new OtherCheckRow("geometry.route-cut", "lead-1", Edge(1, 2), Hall.FormKey) { IsLead = true }]).Warnings);
        Assert.Null(w.HostedBy);
        Assert.Equal(["lead-1"], w.Hosts);
    }

    [Fact]
    public void Another_edit_of_the_same_navmesh_record_is_a_cross_reference_never_a_merge()
    {
        var n = Receipt(Npcs().Lost(Npc("000A01"), new Rep([Hall], Restores: [Edge(1, 2)])).Lost(Npc("000A02"), new Rep([Hall], Restores: [Edge(1, 2)])).Build());
        var j = AccessJoin.Join(n, Receipt(Players().Build()), [new OtherCheckRow("record.navmesh-override", "override-1", null, Hall.FormKey)]);
        var w = Assert.Single(j.Warnings);
        Assert.Equal(["override-1"], w.RefersTo);
        Assert.Null(w.HostedBy);
        Assert.Equal(2, w.Impacts.Count);
    }

    [Fact]
    public void Totals_count_warnings_by_distinct_finding_id_each_use_once_and_npc_and_player_impacts_apart()
    {
        var a = Ref("000B01", "Boxes.esp");
        var b = Ref("000B02", "Boxes.esp");
        var n = Receipt(Npcs().Lost(Npc("000A01"), new Rep([a, b], Needed: [a, b])).Lost(Npc("000A02"), R(a)).NotAssessedAt(Npc("000A03"), AccessStep.WalkingGroundAtUsePoint).Build());
        var p = Receipt(Players().Lost(Player("000A01"), new Rep([a, b], Needed: [a, b])).Build());
        var t = AccessJoin.Join(n, p, []).Totals;
        Assert.Equal((2, 3, 2, 1, 2), (t.Warnings, t.LostUses, t.NpcImpacts, t.PlayerImpacts, t.ListedUnderSeveral));
        Assert.Equal(1, t.NotAssessed[NotAssessedCode.NpcGapUnmeasured]);
    }
}
