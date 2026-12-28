using System.Text.RegularExpressions;
using SkyWright.Engine;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>Plan 13.116 rulings 1 and 2, 13.117: the sentences the join writes about warnings, interactions and uses not
/// settled, on hand-built results.</summary>
public class AccessWordsTests
{
    static readonly RepairUnit Hall = Nav("000D01"), Wall = Ref("000B01", "Walls.esp"), Cupboard = Ref("000B07", "Cupboard.esp"),
                               BoxA = Ref("000B02", "BoxA.esp"), BoxB = Ref("000B03", "BoxB.esp");
    const string ThroughTheBox = "At the one chair tested in SkyWright's test game, an NPC sat down through a box standing in front of it; whether one does so here depends on the game.";

    public static readonly AccessNames Names = new(new Dictionary<string, AccessNamed>
    {
        ["000C01:Chairs.esp"] = new("Dengeir's Hall", "FalkreathDengeirsHall"), ["000A01:Chairs.esp"] = new("Noble Chair", "NobleChair01"),
        ["000A02:Chairs.esp"] = new("Bench", "CommonBench01"), ["000A07:Chairs.esp"] = new(null, "WinterholdStool"),
        ["000B01:Walls.esp"] = new(null, "ShackWall01"), ["000B07:Cupboard.esp"] = new("Cupboard", "CommonCupboard01"),
        ["000B02:BoxA.esp"] = new("Crate", "CrateSmall01"), ["000B03:BoxB.esp"] = new("Barrel", "Barrel01"), ["000E01:Skyrim.esm"] = new("Lydia", "HousecarlWhiterun"),
    }, new Dictionary<string, string> { ["Strip.esp"] = "Narrow Halls", ["Walls.esp"] = "More Walls" });

    static AccessJoinResult Join(ResultBuilder npc, ResultBuilder? player = null, AccessNames? names = null, params OtherCheckRow[] rows) =>
        AccessJoin.Join(Receipt(npc.Build()), Receipt((player ?? Players()).Build()), rows, names ?? Names);

    static AccessWarningWords Words(AccessJoinResult j, RepairUnit u) => Assert.Single(j.Warnings, w => w.Units.Any(x => x.Identity == u.Identity)).Words!;
    static AccessImpactWords Impact(AccessJoinResult j, AccessUse use) =>
        j.Warnings.SelectMany(w => w.Impacts).First(i => AccessIdentity.Use(i.Use) == AccessIdentity.Use(use)).Words!;

    [Fact]
    public void A_navmesh_edit_says_whose_it_is_what_it_blocks_and_what_clears_it()
    {
        var b = Npcs();
        for (int i = 1; i <= 20; i++) b.Lost(Npc($"000A{i:00}"), new Rep([Hall], Restores: [Edge(1, 2)]));
        var j = Join(b);
        var w = Words(j, Hall);
        Assert.Equal("Narrow Halls' navmesh edit blocks the walk to 20 NPC interactions.", w.Title);
        Assert.Equal("Narrow Halls' navmesh edit", w.Change);
        Assert.Equal("The approach is clear again once you undo Narrow Halls' navmesh edit.", w.Repair);
        Assert.Empty(w.Notes);
        var i1 = Impact(j, Npc("000A01"));
        Assert.Equal(("Noble Chair", "Dengeir's Hall", "NPCs", "NPCs' walk to Noble Chair in Dengeir's Hall is blocked.", "The approach is clear again once you undo Narrow Halls' navmesh edit."),
                     (i1.Target, i1.Place, i1.Who, i1.Now, i1.Repair));
        Assert.Empty(i1.Notes);
        // with no shared broken connection shown, the warning says it lists them under the whole edit
        var apart = Join(Npcs().Lost(Npc("000A01"), R(Hall)).Lost(Npc("000A02"), R(Hall)));
        Assert.Equal(["These interactions are listed under the whole edit, because no single broken connection was shown to be shared by all of them; whether separate parts of the edit block them is still open."],
                     Words(apart, Hall).Notes);
    }

    /// <summary>What was seen beside a loss is said beside it, by the names a modder knows, whether or not a change was proved to clear it, and
    /// it adds no warning and no repair. A result saved without such a note is read as one that has none.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void What_was_seen_beside_a_loss_is_said_beside_it_and_is_no_repair(bool repaired)
    {
        const string seen = "An NPC coming through CommonBench01 (000A02:Chairs.esp) starts inside CrateSmall01 (000B02:BoxA.esp).";
        var built = (repaired ? Npcs().Lost(Npc("000A01"), R(Hall)) : Npcs().Lost(Npc("000A01"))).Build();
        AccessCheckResult With(params string[] notes) => built with { Uses = [.. built.Uses.Select(u => u with { Notes = notes })] };
        AccessImpactWords Said(AccessCheckResult r)
        {
            var j = AccessJoin.Join(Receipt(r), Receipt(Players().Build()), [], Names);
            Assert.Equal(repaired ? 1 : 0, j.Warnings.Count);
            return repaired ? Assert.Single(Assert.Single(j.Warnings).Impacts).Words! : Assert.Single(j.Rows, x => x.FindingId is null).Words!;
        }
        var noted = Said(With(seen)); var plain = Said(With());
        Assert.Equal(["An NPC coming through Bench starts inside Crate."], noted.Notes);
        Assert.Empty(plain.Notes);
        Assert.Equal(plain with { Notes = [] }, noted with { Notes = [] });
        // saved and read again it says the same; a file with no place for the note says none
        string saved = AccessJson.Write(With(seen));
        Assert.Equal(noted.Notes, Said(AccessJson.Read<AccessCheckResult>(saved)!).Notes);
        var older = System.Text.Json.Nodes.JsonNode.Parse(saved)!;
        foreach (var u in older["uses"]!.AsArray()) Assert.True(u!.AsObject().Remove("notes"));
        Assert.Empty(Said(AccessJson.Read<AccessCheckResult>(older.ToJsonString())!).Notes);
    }

    [Fact]
    public void A_walk_an_object_stops_is_blocked_and_nothing_is_said_of_the_game_moving_an_npc_past_it()
    {
        var j = Join(Npcs().Lost(Npc("000A01"), R(Wall)), Players().Lost(Player("000A01"), R(Wall)));
        Assert.Equal("ShackWall01 added by More Walls blocks the walk to 1 NPC interaction and blocks 1 player interaction.", Words(j, Wall).Title);
        Assert.Equal("The approach is clear again once you remove ShackWall01 added by More Walls.", Words(j, Wall).Repair);
        var npc = Impact(j, Npc("000A01"));
        Assert.Equal("NPCs' walk to Noble Chair in Dengeir's Hall is blocked.", npc.Now);
        Assert.Empty(npc.Notes);
        var player = Impact(j, Player("000A01"));
        Assert.Equal("There is nowhere left to stand within the player's reach of Noble Chair in Dengeir's Hall.", player.Now);
        Assert.Empty(player.Notes);
    }

    [Fact]
    public void A_walk_cut_by_a_narrow_strip_is_blocked_whatever_clears_it_and_says_nothing_of_a_move_by_the_game()
    {
        // the strip is a cut in the navmesh; beside it the same walk stopped by an object, by both, and with no change singled out
        foreach (var npc in new[] { Npcs().Lost(Npc("000A01"), R(Hall)), Npcs().Lost(Npc("000A01"), R(Wall)), Npcs().Lost(Npc("000A01"), new Rep([Hall, Wall])), Npcs().Lost(Npc("000A01")) })
        {
            var j = Join(npc);
            var words = j.Warnings.SelectMany(w => w.Impacts).Select(i => i.Words!).Concat(j.Rows.Select(r => r.Words).OfType<AccessImpactWords>()).ToList();
            Assert.NotEmpty(words);
            Assert.All(words, w => Assert.Equal("NPCs' walk to Noble Chair in Dengeir's Hall is blocked.", w.Now));
            Assert.All(Visible(j), t => Assert.DoesNotContain("moved", t, StringComparison.Ordinal));
            Assert.All(Visible(j), t => Assert.DoesNotContain("test game", t, StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(AccessStep.BodyRoomAtEntry, "There is no room left for NPCs to stand where they step up to Noble Chair in Dengeir's Hall.")]
    [InlineData(AccessStep.SweepIntoSeat, "There is no room left for NPCs to move into Noble Chair in Dengeir's Hall from where they step up to it.")]
    public void A_box_at_the_seat_says_the_step_measured_and_what_the_one_tested_chair_showed(AccessStep step, string now)
    {
        var j = Join(Npcs().Add(Npc("000A01"), LostAt(step), [R(BoxA)]));
        var w = Impact(j, Npc("000A01"));
        Assert.Equal(now, w.Now);
        Assert.Equal([ThroughTheBox], w.Notes);
        Assert.Equal("Crate added by BoxA.esp blocks 1 NPC interaction.", Words(j, BoxA).Title);
    }

    [Fact]
    public void Player_interactions_behind_one_barrier_are_one_warning_and_each_is_a_loss_only_by_its_own_comparison()
    {
        // plan 13.149 decision 4: one cause, one warning; a use not lost against the order without the mod is not under it
        var b = Players();
        for (int i = 1; i <= 12; i++) b.Lost(Player($"000A{i:00}"), R(Wall));
        b.Accessible(Player("000A13"));
        var j = Join(Npcs(), b);
        var w = Assert.Single(j.Warnings);
        Assert.Equal((12, "ShackWall01 added by More Walls blocks 12 player interactions."), (w.Impacts.Count, w.Words!.Title));
        Assert.DoesNotContain(w.Impacts, i => i.Use.Target == "000A13:Chairs.esp");
    }

    [Fact]
    public void A_named_actor_is_named()
    {
        var use = new AccessUse(AccessCheckKind.NpcAccess, "sit", "000A01:Chairs.esp", "000E01:Skyrim.esm");
        var w = Impact(Join(Npcs().Lost(use, R(Wall))), use);
        Assert.Equal(("Lydia", "Lydia's walk to Noble Chair in Dengeir's Hall is blocked."), (w.Who, w.Now));
    }

    [Fact]
    public void The_whole_condition_of_every_interaction_is_shown()
    {
        // chair 7 needs the cupboard gone too: the hall's warning says so for that chair, and both of its entries show both
        var j = Join(Npcs().Lost(Npc("000A01"), R(Hall)).Lost(Npc("000A07"), new Rep([Hall, Cupboard], Needed: [Hall, Cupboard])));
        const string both = "The approach is clear again once you undo Narrow Halls' navmesh edit and remove Cupboard added by Cupboard.esp.";
        Assert.Equal("The approach is clear again once you undo Narrow Halls' navmesh edit. For WinterholdStool, also remove Cupboard added by Cupboard.esp.", Words(j, Hall).Repair);
        Assert.Equal("The approach is clear again once you remove Cupboard added by Cupboard.esp, and also undo Narrow Halls' navmesh edit.", Words(j, Cupboard).Repair);
        Assert.All(j.Warnings.SelectMany(w => w.Impacts).Where(i => i.Use.Target == "000A07:Chairs.esp"), i =>
        {
            Assert.Equal(both, i.Words!.Repair);
            Assert.Equal(["Listed under 2 changes and counted once."], i.Words.Notes);
        });
    }

    [Fact]
    public void A_choice_of_repairs_is_said_as_a_choice()
    {
        var j = Join(Npcs().Lost(Npc("000A01"), R(BoxA), R(BoxB)));
        var w = Assert.Single(j.Warnings).Words!;
        Assert.Equal("Crate added by BoxA.esp and Barrel added by BoxB.esp together block the walk to 1 NPC interaction.", w.Title);
        Assert.Equal("The approach is clear again once you either remove Crate added by BoxA.esp or remove Barrel added by BoxB.esp.", w.Repair);
        Assert.Equal(w.Repair, Impact(j, Npc("000A01")).Repair);
        // three ways, with a change in all of them said once
        var three = Join(Npcs().Lost(Npc("000A01"), new Rep([Hall, BoxA]), new Rep([Hall, BoxB]), new Rep([Hall, Cupboard])));
        Assert.Equal("The approach is clear again once you undo Narrow Halls' navmesh edit, and also do one of these: (1) remove Crate added by BoxA.esp; (2) remove Barrel added by BoxB.esp; (3) remove Cupboard added by Cupboard.esp.",
                     Impact(three, Npc("000A01")).Repair);
    }

    [Fact]
    public void Two_changes_that_read_the_same_are_told_apart()
    {
        var j = Join(Npcs().Lost(Npc("000A01"), R(Nav("000D01"))).Lost(Npc("000A02"), R(Nav("000D02"))));
        Assert.Equal(["Narrow Halls' navmesh edit (1 of 2)", "Narrow Halls' navmesh edit (2 of 2)"], j.Warnings.Select(w => w.Words!.Change).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_loss_with_no_change_singled_out_is_listed_with_the_reason()
    {
        var j = Join(Npcs().Lost(Npc("000A01")));
        Assert.Empty(j.Warnings);
        var w = Assert.Single(j.Rows).Words!;
        Assert.Equal("NPCs' walk to Noble Chair in Dengeir's Hall is blocked.", w.Now);
        Assert.Equal("Which change blocks it is still open, because undoing changes one by one and together gave no set that was measured to clear it.", w.Repair);
        // a repair that is only likely says what it rests on
        var likely = Assert.Single(Join(Npcs().Lost(Npc("000A01"), new Rep([BoxA], Likely: true))).Rows).Words!;
        Assert.StartsWith("The approach may be clear again once you remove Crate added by BoxA.esp. ", likely.Repair);
        Assert.Contains("64", likely.Repair);
    }

    [Fact]
    public void A_warning_counted_under_another_checks_row_names_that_row()
    {
        var npc = Npcs().Lost(Npc("000A01"), new Rep([Wall], Restores: [Blocks(Wall)]));
        var j = Join(npc, null, null, new OtherCheckRow("route", "route-1", Blocks(Wall), null) { Title = "The way across the hall is cut." });
        Assert.Contains("Counted under another check's warning about the same broken connection: The way across the hall is cut.", Assert.Single(j.Warnings).Words!.Notes);
    }

    [Fact]
    public void An_interaction_switched_off_by_a_mod_is_not_called_blocked()
    {
        var use = Npc("000A01");
        var j = Join(Npcs().Use(new AccessUseResult(use, "000C01:Chairs.esp", new AccessOutcome(AccessOutcomeKind.StateChanged, AccessStep.Start, Mod: "Strip.esp"), [], [], [], null, "test", [])));
        Assert.Equal(new AccessNotLostWords(AccessIdentity.Use(use), "Narrow Halls switches Noble Chair in Dengeir's Hall off or changes what switches it on, so this is not a blocked approach."),
                     Assert.Single(j.NotLostWords));
    }

    // ---- uses not settled, grouped (13.116 ruling 3) ----

    static ResultBuilder Open(ResultBuilder b, string id, NotAssessedReason why) =>
        b.Use(new AccessUseResult(Npc(id), "000C01:Chairs.esp", new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.WalkingGroundAtUsePoint, why), [], [], [], null, "test", []));
    static NotAssessedReason Gap(string target, string place) => NotAssessedReason.Of(NotAssessedCode.NpcGapUnmeasured, ("target", target), ("width", "64"), ("place", place));

    [Fact]
    public void Uses_not_settled_for_one_shared_reason_are_one_group_said_once()
    {
        var b = Npcs();
        for (int i = 1; i <= 5; i++) Open(b, $"000A{i:00}", Gap($"NobleChair{i:00} (000A{i:00}:Chairs.esp)", "the cellar door"));
        Open(b, "000A07", Gap("WinterholdStool (000A07:Chairs.esp)", "the pantry"));
        var j = Join(b);
        Assert.Equal(6, j.NotSettled.Count);
        Assert.Equal([5, 1], j.NotSettledGroups.Select(g => g.Uses.Count));
        Assert.Equal(j.NotSettled.Select(u => AccessIdentity.Use(u.Use)).Order(StringComparer.Ordinal), j.NotSettledGroups.SelectMany(g => g.Uses).Order(StringComparer.Ordinal));
        var five = j.NotSettledGroups[0];
        Assert.Equal((NotAssessedCode.NpcGapUnmeasured, "the cellar door"), (five.Code, five.Shared));
        Assert.Contains("these 5 objects", five.Words.Text);
        var one = j.NotSettledGroups[1];
        Assert.Equal("the pantry", one.Shared);
        Assert.Contains("WinterholdStool", one.Words.Text);
        Assert.Equal("6 interactions could not be settled, for 2 reasons listed with them.", j.Words!.NotSettled);
    }

    /// <summary>What is said of a chair behind a cupboard on the way of <paramref name="who"/>, as the group of uses not settled says it.</summary>
    static string BehindTheCupboard(string who) =>
        Assert.Single(Join(Open(Npcs(), "000A01", NotAssessedReason.Of(NotAssessedCode.NpcWayClosedUnmeasured, ("object", "000B09:Walls.esp"), ("mod", "Walls.esp"), ("depth", "65"), ("target", "NobleChair01 (000A01:Chairs.esp)"), ("actor", who)))).NotSettledGroups).Words.Text;

    /// <summary>An NPC the load order gives neither a name nor an editor id is an NPC, alone or among others; an object without either stays an object, and one with a name or an editor id reads as it did.</summary>
    [Theory]
    [InlineData("000801:CbaMaster.esm", "an NPC from CbaMaster.esm")]
    [InlineData("000801:CbaMaster.esm (000801:CbaMaster.esm)", "an NPC from CbaMaster.esm")]
    [InlineData("000801:CbaMaster.esm, Guard01 (000802:People.esp) or 000803:Walls.esp", "an NPC from CbaMaster.esm, Guard01 or an NPC from More Walls")]
    [InlineData("000E01:Skyrim.esm", "Lydia")]
    [InlineData("HousecarlWhiterun (000E01:Skyrim.esm)", "Lydia")]
    [InlineData("Guard01 (000802:People.esp)", "Guard01")]
    public void An_npc_without_a_name_or_an_editor_id_is_called_an_npc(string who, string said)
    {
        string text = BehindTheCupboard(who);
        Assert.Contains($"Whether it stops {said} depends on how the game moves a body of that race and sex", text);
        Assert.Contains("an object from More Walls from Walls.esp", text);
    }

    [Fact]
    public void An_npc_without_a_name_begins_its_sentence_with_a_capital()
    {
        var j = Join(Open(Npcs(), "000A01", NotAssessedReason.Of(NotAssessedCode.NpcNotThereAtLoad, ("actor", "00082F:bow.esl"), ("start", "WhiterunDragonsreach"), ("target", "NobleChair01 (000A01:Chairs.esp)"))));
        Assert.Equal("An NPC from bow.esl is placed in WhiterunDragonsreach and is switched off there when the room loads, so there is no walk to Noble Chair to measure yet.", Assert.Single(j.NotSettledGroups).Words.Established);
    }

    // ---- names (13.116 ruling 1) ----

    static readonly Regex RawKey = new(@"[0-9A-Fa-f]{6}:[^|]+\.es[pml]", RegexOptions.CultureInvariant);
    static readonly string[] Internal = [.. Enum.GetNames<AccessStep>(), .. Enum.GetNames<AccessOutcomeKind>().Where(k => k is not ("Lost" or "Accessible")),
        .. Enum.GetNames<NotAssessedCode>(), .. Enum.GetNames<UndoKind>(), "navcut", "XESP", "the lab", "can never", " use ", " uses "];

    /// <summary>Every text a modder reads of a view.</summary>
    static IEnumerable<string> Visible(AccessJoinResult j) =>
    [
        .. j.Warnings.SelectMany(w => new[] { w.Words!.Title, w.Words.Change, w.Words.Repair }.Concat(w.Words.Notes)),
        .. j.Warnings.SelectMany(w => w.Impacts).Select(i => i.Words!).Concat(j.Rows.Select(r => r.Words).OfType<AccessImpactWords>())
            .SelectMany(w => new[] { w.Target, w.Place, w.Who, w.Now, w.Repair }.Concat(w.Notes)),
        .. j.NotLostWords.Select(w => w.Words), .. j.NotSettledGroups.SelectMany(g => new[] { g.Shared, g.Words.Text }),
        j.Words!.Warnings, j.Words.KeepAccess, j.Words.NotSettled,
    ];

    [Fact]
    public void No_sentence_shows_a_form_key_an_internal_name_or_a_bare_phrase_with_or_without_names()
    {
        foreach (var names in new[] { Names, AccessNames.None })
        {
            var npc = Npcs().Lost(Npc("000A01"), R(Hall)).Lost(Npc("000A02"), R(BoxA), R(BoxB)).Lost(Npc("000A07"), new Rep([Hall, Cupboard], Needed: [Hall, Cupboard]))
                            .Lost(Npc("000A08")).Lost(Npc("000A09"), new Rep([BoxA], Likely: true)).Accessible(Npc("000A10"));
            Open(npc, "000A11", Gap("NobleChair01 (000A11:Chairs.esp)", "000B09:Walls.esp"));
            var j = Join(npc, Players().Lost(Player("000A01"), R(Hall)), names);
            var texts = Visible(j).ToList();
            Assert.True(texts.Count > 30);
            Assert.All(texts, t =>
            {
                Assert.DoesNotMatch(RawKey, t);
                Assert.DoesNotContain(Internal, w => t.Contains(w, StringComparison.Ordinal));
                Assert.DoesNotContain(AccessWording.BarePhrases, w => t.Contains(w, StringComparison.OrdinalIgnoreCase));
            });
        }
    }

    [Fact]
    public void A_record_without_a_name_is_called_by_its_editor_id_then_by_the_plugin_that_adds_it()
    {
        Assert.Equal("Noble Chair", Names.Object("000a01:chairs.ESP"));
        Assert.Equal("WinterholdStool", Names.Object("000A07:Chairs.esp"));
        Assert.Equal("an object from More Walls", Names.Object("000FFF:Walls.esp"));
        Assert.Equal("a room from Chairs.esp", Names.Place("000FFF:Chairs.esp"));
        Assert.Equal("Noble Chair is open; WinterholdStool and CrateX too, and Cupboard. In SkyWright's test game it sat.",
                     Names.Plain("NobleChair01 (000A01:Chairs.esp) is open; WinterholdStool (000A07:Chairs.esp) and CrateX (000FFE:Walls.esp) too, and 000B07:Cupboard.esp. In the lab it sat."));
    }
}
