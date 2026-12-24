using System.Text.Json.Nodes;
using SkyWright.Engine;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>Plan 13.129 rulings 2 and 3, 13.117 (3) and (8): one counting function for whole and filtered views, the uses that
/// keep access in the saved file, and the target's plugin on each impact.</summary>
public class AccessCountsTests
{
    static readonly RepairUnit Wall = Ref("000B01", "Walls.esp"), Box = Ref("000B02", "Box.esp"), Crate = Ref("000B03", "Crate.esp");

    static AccessConfigurationIdentity Config() => Cfg() with { Arms = AccessArmSelection.InPlace(new AccessSelectedMod("Walls", ["Walls.esp"], [])) };
    static Rep Cut => new([Wall], Restores: [Blocks(Wall)]);
    static ResultBuilder NpcSide() => new ResultBuilder(AccessCheckKind.NpcAccess, Config()).Lost(Npc("000A01"), Cut).Lost(Npc("000A02"), Cut)
        .Lost(Npc("000A03"), new Rep([Box, Crate], Needed: [Box, Crate])).Lost(Npc("000A04")).Accessible(Npc("000A05")).Accessible(Npc("000A06"));
    static ResultBuilder PlayerSide() => new ResultBuilder(AccessCheckKind.PlayerAccess, Config()).Lost(Player("000A01"), Cut).Accessible(Player("000A02"));

    static AccessJoinResult Joined(params OtherCheckRow[] rows) => AccessJoin.Join(Of(NpcSide()), Of(PlayerSide()), rows);
    static AccessReceipt Of(ResultBuilder b) => Receipt(b.Build()) with { Arms = Config().Arms };

    [Fact]
    public void A_whole_view_counts_each_interaction_once_and_the_warnings_both_checks_share()
    {
        var j = Joined();
        Assert.Equal(new AccessCounts(3, 3, 1, 1, 0, 4, 3, 1, 1, 1, 0, 0) { NpcLoadDoors = 0 }, AccessCounting.Of(j));
        Assert.Equal("3 warnings list 4 interactions: 3 by NPCs and 1 by the player. 3 of the warnings list NPC interactions and 1 lists player interactions; 1 is in both numbers. "
                     + "1 interaction is listed under more than one warning and counted once. 1 more is blocked with no single change found for it.", j.Words!.Warnings);
        Assert.Equal("The approach was measured clear for 2 NPC interactions and 1 player interaction.", j.Words.KeepAccess);
        Assert.Equal((j.Totals.Warnings, j.Totals.NpcImpacts, j.Totals.PlayerImpacts), (3, 3, 1));
    }

    [Fact]
    public void A_filtered_view_counts_with_the_same_function_and_says_what_lies_outside()
    {
        var j = Joined();
        Assert.Equal(new AccessCounts(1, 1, 0, 0, 0, 1, 1, 0, 0, 0, 0, 2) { NpcLoadDoors = 0 }, AccessCounting.Of(j, (u, _) => u.Target == "000A02:Chairs.esp"));
        Assert.Equal(AccessCounting.Of(j), AccessCounting.Of(j, (_, cell) => cell == "000C01:Chairs.esp"));
        Assert.Equal(new AccessCounts(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0) { NpcLoadDoors = 0 }, AccessCounting.Of(j, (_, _) => false));
    }

    [Fact]
    public void A_finding_blocked_inside_one_mod_is_no_warning_and_its_interactions_are_not_counted()
    {
        var j = Joined();
        var inside = j.Warnings.Single(w => w.Impacts.Any(i => i.Use.Target == "000A02:Chairs.esp"));
        var changed = j with { Warnings = j.Warnings.Select(w => w == inside ? w with { InsideOneMod = "Walls.esp" } : w).ToList() };
        Assert.Equal(AccessCounting.Of(j with { Warnings = j.Warnings.Where(w => w != inside).ToList() }), AccessCounting.Of(changed));
        Assert.Equal((2, 1), (AccessCounting.Of(changed)!.Warnings, AccessCounting.Of(changed)!.Interactions));
        // one that another check's row also hosts is not counted there either
        Assert.Equal(0, AccessCounting.Of(j with { Warnings = [inside with { InsideOneMod = "Walls.esp", HostedBy = "route-1" }] })!.HostedElsewhere);
    }

    [Fact]
    public void A_warning_counted_elsewhere_is_not_in_the_warnings_and_its_interactions_are_counted()
    {
        var c = AccessCounting.Of(Joined(new OtherCheckRow("route", "route-1", Blocks(Wall), null)))!;
        Assert.Equal((2, 1, 4), (c.Warnings, c.HostedElsewhere, c.Interactions));
        Assert.StartsWith("2 warnings and 1 counted under other checks list 4 interactions", AccessWords.Counts(c));
    }

    [Fact]
    public void A_view_of_one_check_has_no_number_for_the_other_and_names_it()
    {
        var j = AccessJoin.Join(Of(NpcSide()), Of(PlayerSide()) with { State = AccessProgramState.Skipped }, []);
        Assert.Equal([AccessCheckKind.NpcAccess], j.Checks);
        var c = AccessCounting.Of(j)!;
        Assert.Equal((3, null, 3, null), (c.WithNpc, c.WithPlayer, c.Npc, c.Player));
        Assert.StartsWith("3 warnings list 3 interactions by NPCs; the player check did not run.", j.Words!.Warnings);
        Assert.Equal("The approach was measured clear for 2 NPC interactions; the player check did not run.", j.Words.KeepAccess);
        // a refused join has no count at all; each check's own view has its own
        var refused = AccessJoin.Join(Of(NpcSide()), Of(PlayerSide()) with { InputDigest = "inputs-2" }, []);
        Assert.Null(AccessCounting.Of(refused));
        Assert.Equal([3, 1], refused.CheckViews.Select(v => AccessCounting.Of(v)!.Warnings));
    }

    // ---- the saved file ----

    static AccessJoinSaved Saved()
    {
        static AccessCheckFile File(AccessCheckResult r, string name) => new(r.Kind, AccessProgramState.Ran, AccessArms.Combined, "inputs-1")
        { ReceiptId = "receipt-" + name, Program = name, ProgramSha256 = "11", ResultPath = name + ".json", ResultSha256 = "aa", ResultText = AccessJson.Write(r) };
        return AccessJoinStep.Make(File(NpcSide().Build(), "npc"), File(PlayerSide().Build(), "player"), []);
    }

    [Fact]
    public void The_uses_that_keep_access_are_listed_so_the_file_alone_shows_a_wrong_count()
    {
        var s = Saved();
        Assert.Equal(new[] { Npc("000A05"), Npc("000A06"), Player("000A02") }.Select(AccessIdentity.Use).Order(StringComparer.Ordinal), s.Join.KeepsAccess);
        Assert.Null(AccessJoinFile.TotalsDisagreement(s));
        Assert.NotNull(AccessJoinFile.TotalsDisagreement(s with { Join = s.Join with { Totals = s.Join.Totals with { NpcAccessible = 1 } } }));
        Assert.NotNull(AccessJoinFile.TotalsDisagreement(s with { Join = s.Join with { KeepsAccess = s.Join.KeepsAccess.Skip(1).ToList() } }));
        Assert.Contains("2 times", AccessJoinFile.TotalsDisagreement(s with { Join = s.Join with { KeepsAccess = [.. s.Join.KeepsAccess, s.Join.KeepsAccess[0].Replace("Chairs", "CHAIRS")] } }));
        var node = JsonNode.Parse(AccessJoinFile.Write(s))!;
        node["join"]!.AsObject().Remove("keepsAccess");
        Assert.Equal(AccessJoinFile.Damaged, AccessJoinFile.Read(node.ToJsonString()).Refusal);
    }

    [Fact]
    public void The_verifier_finds_a_row_listed_twice_with_its_plugin_in_other_case()
    {
        var s = Saved();
        var first = s.Join.Rows[0];
        var twice = s with { Join = s.Join with { Rows = [.. s.Join.Rows, first with { Identity = first.Identity.Replace("Chairs.esp", "CHAIRS.esp") }] } };
        Assert.Contains("2 times", AccessJoinFile.TotalsDisagreement(twice));
    }

    // ---- the target's plugin ----

    [Fact]
    public void An_impact_names_the_plugin_whose_version_of_the_target_is_used_and_nothing_when_the_check_gave_none()
    {
        var given = NpcSide().Build();
        given = given with { Uses = given.Uses.Select(u => u.Use.Target == "000A01:Chairs.esp" ? u with { TargetPlugin = "Moved Chairs.esp" } : u).ToList() };
        var j = AccessJoin.Join(Receipt(given) with { Arms = Config().Arms }, Of(PlayerSide()), []);
        var impacts = j.Warnings.SelectMany(w => w.Impacts).ToList();
        Assert.Equal("Moved Chairs.esp", Assert.Single(impacts, i => i.Use == Npc("000A01")).TargetPlugin);
        Assert.All(impacts.Where(i => i.Use != Npc("000A01")), i => Assert.Null(i.TargetPlugin));
    }
}
