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

    static JsonNode Older(string file, string code, params (string Name, string Value)[] parts)
    {
        var node = JsonNode.Parse(file)!; var held = new JsonObject(); foreach (var (name, value) in parts) held[name] = value;
        foreach (var u in node["join"]!["notSettled"]!.AsArray()) u!["outcome"]!["reason"] = new JsonObject { ["code"] = code, ["parts"] = held.DeepClone() };
        node["join"]!["totals"]!["notAssessed"] = new JsonObject { [code] = node["join"]!["notSettled"]!.AsArray().Count };
        node["join"]!["npcCoverage"] = new JsonArray(new JsonObject { ["population"] = "hall", ["judged"] = 1, ["notAssessed"] = new JsonObject { [code] = 2 }, ["setAside"] = new JsonObject() }); return node;
    }

    static AccessJoinSaved TwoOpen()
    {
        var config = Cfg("aaaa") with { Arms = AccessArmSelection.InPlace(new AccessSelectedMod("Walls", ["Wall.esp"], [])) };
        var npc = new ResultBuilder(AccessCheckKind.NpcAccess, config).NotAssessedAt(Npc("000A01"), AccessStep.WalkingGroundAtUsePoint).NotAssessedAt(Npc("000A02"), AccessStep.WalkingGroundAtUsePoint).Accessible(Npc("000A03")).Build();
        AccessCheckFile File(AccessCheckResult r) => new(r.Kind, AccessProgramState.Ran, AccessArms.Combined, "inputs-1") { ReceiptId = "r", Program = "p", ProgramSha256 = "11", ResultPath = "a.json", ResultSha256 = "aa", ResultText = AccessJson.Write(r) };
        var saved = AccessJoinStep.Make(File(npc), File(new ResultBuilder(AccessCheckKind.PlayerAccess, config).Accessible(Player("000A01")).Build()), []);
        Assert.Empty(saved.Join.Refusals); Assert.Equal(2, saved.Join.NotSettled.Count); return saved;
    }

    /// <summary>An older joined file with two interactions whose reason is read under another code now: a width of 0, which that version also wrote where it had measured nothing, and a gap whose width it did not save (a solid is named without a width too, so that one stays). The file's counts were those of
    /// its uses, so they still are, and written again they are too. With a width that can be used the reason and the count stay. A file whose counts were wrong is off by as much as it was, in either direction.</summary>
    [Theory]
    [InlineData("NpcWallUnmeasured", "0", true)] [InlineData("NpcWallUnmeasured", null, false)] [InlineData("NpcWallUnmeasured", "3", false)] [InlineData("NpcGapUnmeasured", null, true)] [InlineData("NpcGapUnmeasured", "0", false)] [InlineData("EntryBandUnmeasured", "0", false)]
    public void An_older_joined_files_counts_follow_its_uses_and_a_wrong_count_stays_wrong(string code, string? width, bool reread)
    {
        (string, string)[] parts = [("target", "Chair"), .. code switch { "NpcGapUnmeasured" => new[] { ("place", "Hall") }, "EntryBandUnmeasured" => [("side", "Front")], _ => [("object", "Shelf"), ("mod", "A.esp")] },
                                   .. width is { } w ? new[] { (code == "EntryBandUnmeasured" ? "distance" : "width", w) } : []];
        var file = Older(AccessJoinFile.Write(TwoOpen()), code, parts); var read = AccessJoinFile.Read(file.ToJsonString()).Saved!;
        var now = reread ? NotAssessedCode.EarlierScanWithoutValues : Enum.Parse<NotAssessedCode>(code);
        Assert.All(read.Join.NotSettled, u => Assert.Equal(now, u.Outcome.Reason!.Code));
        Assert.Null(AccessJoinFile.TotalsDisagreement(read)); Assert.Equal([KeyValuePair.Create(now, 2)], read.Join.Totals.NotAssessed); Assert.Equal([KeyValuePair.Create(now, 2)], Assert.Single(read.Join.NpcCoverage).NotAssessed);
        Assert.Null(AccessJoinFile.TotalsDisagreement(AccessJoinFile.Read(AccessJoinFile.Write(read)).Saved!));
        if (width == "0" && !reread) Assert.All(read.Join.NotSettled, u => Assert.Contains(" 0 units", u.Outcome.Reason!.Sentence));
        // counts that were wrong: one more than the uses, one less, and all of them under the code they are read with now, which no version saved; and a reason counted 0 times
        string? Wrong(params (string Code, int N)[] counts)
        {
            var wrong = file.DeepClone(); var held = new JsonObject(); foreach (var (c, n) in counts) held[c] = n;
            wrong["join"]!["totals"]!["notAssessed"] = held; var off = AccessJoinFile.Read(wrong.ToJsonString()); return off.Refusal ?? AccessJoinFile.TotalsDisagreement(off.Saved!);
        }
        Assert.StartsWith("The joined file counts [", Wrong((code, 3)));
        string few = $"The joined access file counts 1 interactions not settled for the reason {code} and lists at least 2, so its counts are wrong; run the scan again.";
        if (reread) Assert.Equal(few, Wrong((code, 1))); else Assert.StartsWith("The joined file counts [", Wrong((code, 1)));
        if (reread) Assert.StartsWith("The joined access file counts 0 ", Wrong((nameof(NotAssessedCode.EarlierScanWithoutValues), 2)));
        Assert.StartsWith("The joined file counts [", Wrong((code, 2), (nameof(NotAssessedCode.SearchLimit), 0)));
    }

    /// <summary>A joined file that leaves out what an interaction not settled is counted by is refused, each gap in its own sentence, and never read as a smaller count.</summary>
    [Theory]
    [InlineData("interaction", "Interaction 2 of the 2 not settled in the saved access findings file is empty")]
    [InlineData("use", "Interaction 2 of the 2 not settled in the saved access findings file does not say which object it is with")]
    [InlineData("outcome", "Interaction 2 of the 2 not settled in the saved access findings file has no result")]
    [InlineData("reason", "Interaction 2 of the 2 not settled in the saved access findings file gives no reason")]
    [InlineData("coverage", "The NPC check's counts of interactions not settled are missing from the saved access findings file")]
    [InlineData("coverage line", "The NPC check's counts of interactions not settled are missing from the saved access findings file")]
    [InlineData("coverage counts", "The NPC check's counts of interactions not settled are missing from the saved access findings file")]
    [InlineData("player coverage", "The player check's counts of interactions not settled are missing from the saved access findings file")]
    public void A_joined_file_that_leaves_out_what_is_counted_is_refused_in_one_sentence(string gone, string says)
    {
        var node = Older(AccessJoinFile.Write(TwoOpen()), "NpcWallUnmeasured", ("target", "Chair"), ("object", "Shelf"), ("mod", "A.esp"), ("width", "0")); var join = node["join"]!; var second = join["notSettled"]![1]!;
        Assert.Null(AccessJoinFile.Read(node.ToJsonString()).Refusal);
        switch (gone)
        {
            case "interaction": join["notSettled"]![1] = null; break;
            case "use": second["use"] = null; break;
            case "outcome": second["outcome"] = null; break;
            case "reason": second["outcome"]!["reason"] = null; break;
            case "coverage": join["npcCoverage"] = null; break;
            case "coverage line": join["npcCoverage"]![0] = null; break;
            case "coverage counts": join["npcCoverage"]![0]!["notAssessed"] = null; break;
            case "player coverage": join["playerCoverage"] = null; break;
        }
        var read = AccessJoinFile.Read(node.ToJsonString());
        Assert.Equal(says + ", so nothing in the file is read; make the bundle again to write it.", read.Refusal); Assert.Null(read.Saved);
    }

    /// <summary>Counts too large to add up are damage: the file is refused as damaged, also where only a view of a refused join holds them, and never read as another number.</summary>
    [Theory]
    [InlineData("coverage", false)] [InlineData("coverage", true)] [InlineData("totals", false)] [InlineData("totals", true)]
    public void Counts_too_large_to_add_up_are_refused_as_damage(string where, bool inView)
    {
        var node = Older(AccessJoinFile.Write(TwoOpen()), "NpcWallUnmeasured", ("target", "Chair"), ("object", "Shelf"), ("mod", "A.esp"), ("width", "0")); var join = node["join"]!;
        if (inView) join["checkViews"] = new JsonArray(join.DeepClone());
        var held = inView ? join["checkViews"]![0]! : join;
        if (where == "coverage") held["npcCoverage"]![0]!["notAssessed"] = new JsonObject { ["NpcWallUnmeasured"] = int.MaxValue, ["SearchLimit"] = 1 };
        else held["totals"]!["notAssessed"] = new JsonObject { ["NpcWallUnmeasured"] = 2, ["EarlierScanWithoutValues"] = int.MaxValue };
        AccessJoinRead? read = null;
        Assert.Null(Record.Exception(() => read = AccessJoinFile.Read(node.ToJsonString())));
        Assert.Equal((AccessJoinFile.Damaged, true), (read!.Refusal, read.Saved is null));
    }

    /// <summary>Two reasons this version does not know are counted as one, so their counts are added while the file is read: too large together, they are damage as well.</summary>
    [Theory]
    [InlineData("coverage", false)] [InlineData("coverage", true)] [InlineData("totals", false)] [InlineData("totals", true)]
    public void Counts_of_two_unknown_reasons_too_large_to_add_up_are_refused_as_damage(string where, bool inView)
    {
        var saved = TwoOpen(); var code = saved.Join.NotSettled[0].Outcome.Reason!.Code; var node = JsonNode.Parse(AccessJoinFile.Write(saved))!; var join = node["join"]!;
        join["npcCoverage"] = new JsonArray(new JsonObject { ["population"] = "hall", ["judged"] = 1, ["notAssessed"] = new JsonObject { [code.ToString()] = 2 }, ["setAside"] = new JsonObject() });
        if (inView) join["checkViews"] = new JsonArray(join.DeepClone());
        // with counts that add up, the counts this case spoils are read from where it spoils them
        var good = AccessJoinFile.Read(node.ToJsonString()); Assert.Null(good.Refusal); var part = inView ? Assert.Single(good.Saved!.Join.CheckViews) : good.Saved!.Join;
        Assert.Equal([KeyValuePair.Create(code, 2)], Assert.Single(part.NpcCoverage).NotAssessed); Assert.Equal([KeyValuePair.Create(code, 2)], part.Totals.NotAssessed);
        var held = inView ? join["checkViews"]![0]! : join;
        (where == "coverage" ? held["npcCoverage"]![0]! : held["totals"]!)["notAssessed"] = new JsonObject { ["AReasonOfAnotherVersion"] = int.MaxValue, ["AnotherSuchReason"] = 1 };
        AccessJoinRead? read = null;
        Assert.Null(Record.Exception(() => read = AccessJoinFile.Read(node.ToJsonString())));
        Assert.Equal((AccessJoinFile.Damaged, true), (read!.Refusal, read.Saved is null));
    }

    /// <summary>A check's own result whose counts are too large to add up is a result that could not be read: the join step says so in its one sentence and goes on with the other check. Counts that can be added up are recounted from the uses.</summary>
    [Theory]
    [InlineData("two reasons", 0, "SearchLimit", "NpcWallUnmeasured", 0)]
    [InlineData("judged and a reason", int.MaxValue, "SearchLimit", null, 0)]
    [InlineData("two unknown reasons", 0, "AReasonOfAnotherVersion", "AnotherSuchReason", 0)]
    [InlineData("a sum that comes round to the number of uses", int.MaxValue, "SearchLimit", null, int.MaxValue)]
    [InlineData("valid", 1, null, null, 0)]
    public void The_join_step_refuses_a_checks_result_whose_counts_are_too_large_to_add_up(string which, int judged, string? huge, string? one, int setAside)
    {
        var config = Cfg("aaaa") with { Arms = AccessArmSelection.InPlace(new AccessSelectedMod("Walls", ["Wall.esp"], [])) };
        var node = JsonNode.Parse(AccessJson.Write(new ResultBuilder(AccessCheckKind.NpcAccess, config).NotAssessedAt(Npc("000A01"), AccessStep.WalkingGroundAtUsePoint).NotAssessedAt(Npc("000A02"), AccessStep.WalkingGroundAtUsePoint).Accessible(Npc("000A03")).Build()))!;
        bool valid = which == "valid"; var counts = new JsonObject();
        if (valid) counts["AReasonOfAnotherVersion"] = 2;
        else if (one is null) counts[huge!] = setAside == 0 ? 1 : 5; else { counts[huge!] = int.MaxValue; counts[one] = 1; }
        node["coverage"] = new JsonArray(new JsonObject { ["population"] = "hall", ["judged"] = judged, ["notAssessed"] = counts, ["setAside"] = setAside == 0 ? new JsonObject() : new JsonObject { ["Mannequin"] = setAside } });
        AccessCheckFile File(AccessCheckKind kind, string text) => new(kind, AccessProgramState.Ran, AccessArms.Combined, "inputs-1") { ReceiptId = "r", Program = "p", ProgramSha256 = "11", ResultPath = "npc-access.json", ResultSha256 = "aa", ResultText = text };
        AccessJoinSaved? made = null;
        Assert.Null(Record.Exception(() => made = AccessJoinStep.Make(File(AccessCheckKind.NpcAccess, node.ToJsonString()), File(AccessCheckKind.PlayerAccess, AccessJson.Write(new ResultBuilder(AccessCheckKind.PlayerAccess, config).Accessible(Player("000A01")).Build())), [])));
        var npc = Assert.Single(made!.Receipts, r => r.Kind == AccessCheckKind.NpcAccess);
        if (valid)
        {
            Assert.Equal((AccessProgramState.Ran, null), (npc.State, npc.Why)); Assert.Equal(2, made.Join.NotSettled.Count);
            Assert.Equal([KeyValuePair.Create(made.Join.NotSettled[0].Outcome.Reason!.Code, 2)], Assert.Single(made.Join.NpcCoverage).NotAssessed); return;
        }
        Assert.Equal((AccessProgramState.Failed, "The NPC check's result file npc-access.json could not be read as an access result, so its uses are not in this view."), (npc.State, npc.Why));
        Assert.Empty(made.Join.NotSettled); Assert.Equal(AccessProgramState.Ran, Assert.Single(made.Receipts, r => r.Kind == AccessCheckKind.PlayerAccess).State);
    }

    /// <summary>The valid line's three uses, one judged and two of one reason, with one count below nought that another count makes up for: every sum stays right, so only the counts as saved show the damage.</summary>
    static JsonObject Spoiled(string which) => new()
    {
        ["population"] = "hall", ["judged"] = which switch { "judged" => -1, "set aside" => 3, _ => 1 },
        ["notAssessed"] = which == "reasons" ? new JsonObject { ["AReasonOfAnotherVersion"] = 3, ["AnotherSuchReason"] = -1 } : new JsonObject { ["AReasonOfAnotherVersion"] = 2 },
        ["setAside"] = which switch { "judged" => new JsonObject { ["Mannequin"] = 2 }, "set aside" => new JsonObject { ["Mannequin"] = -2 }, _ => new JsonObject() },
    };

    [Theory]
    [InlineData("reasons", false)] [InlineData("judged", false)] [InlineData("set aside", false)] [InlineData("totals", false)]
    [InlineData("reasons", true)] [InlineData("judged", true)] [InlineData("set aside", true)] [InlineData("totals", true)]
    public void A_joined_file_with_a_count_below_nought_that_another_makes_up_for_is_damaged(string which, bool inView)
    {
        var node = JsonNode.Parse(AccessJoinFile.Write(TwoOpen()))!; var join = node["join"]!; join["npcCoverage"] = new JsonArray(Spoiled("valid"));
        if (inView) join["checkViews"] = new JsonArray(join.DeepClone());
        var good = AccessJoinFile.Read(node.ToJsonString()); Assert.Null(good.Refusal); var line = Assert.Single((inView ? Assert.Single(good.Saved!.Join.CheckViews) : good.Saved!.Join).NpcCoverage);
        Assert.Equal((1, 2, 0), (line.Judged, line.NotAssessed.Values.Sum(), line.SetAside.Count));
        var held = inView ? join["checkViews"]![0]! : join;
        if (which == "totals") held["totals"]!["notAssessed"] = Spoiled("reasons")["notAssessed"]!.DeepClone(); else held["npcCoverage"] = new JsonArray(Spoiled(which));
        var read = AccessJoinFile.Read(node.ToJsonString());
        Assert.Equal((AccessJoinFile.Damaged, true), (read.Refusal, read.Saved is null));
    }

    [Theory]
    [InlineData("reasons")] [InlineData("judged")] [InlineData("set aside")] [InlineData("valid")]
    public void The_join_step_refuses_a_checks_result_with_a_count_below_nought_that_another_makes_up_for(string which)
    {
        var config = Cfg("aaaa") with { Arms = AccessArmSelection.InPlace(new AccessSelectedMod("Walls", ["Wall.esp"], [])) };
        var node = JsonNode.Parse(AccessJson.Write(new ResultBuilder(AccessCheckKind.NpcAccess, config).NotAssessedAt(Npc("000A01"), AccessStep.WalkingGroundAtUsePoint).NotAssessedAt(Npc("000A02"), AccessStep.WalkingGroundAtUsePoint).Accessible(Npc("000A03")).Build()))!;
        node["coverage"] = new JsonArray(Spoiled(which));
        AccessCheckFile File(AccessCheckKind kind, string text) => new(kind, AccessProgramState.Ran, AccessArms.Combined, "inputs-1") { ReceiptId = "r", Program = "p", ProgramSha256 = "11", ResultPath = "npc-access.json", ResultSha256 = "aa", ResultText = text };
        var made = AccessJoinStep.Make(File(AccessCheckKind.NpcAccess, node.ToJsonString()), File(AccessCheckKind.PlayerAccess, AccessJson.Write(new ResultBuilder(AccessCheckKind.PlayerAccess, config).Accessible(Player("000A01")).Build())), []);
        var npc = Assert.Single(made.Receipts, r => r.Kind == AccessCheckKind.NpcAccess);
        Assert.Equal(which == "valid" ? (AccessProgramState.Ran, null, 2) : (AccessProgramState.Failed, "The NPC check's result file npc-access.json could not be read as an access result, so its uses are not in this view.", 0), (npc.State, npc.Why, made.Join.NotSettled.Count));
        Assert.Equal(AccessProgramState.Ran, Assert.Single(made.Receipts, r => r.Kind == AccessCheckKind.PlayerAccess).State);
    }

    /// <summary>Two results that were not joined: each side's counts follow its own uses.</summary>
    [Fact]
    public void An_older_refused_joins_views_each_keep_their_own_counts()
    {
        AccessCheckFile File(AccessCheckResult r, string inputs) => new(r.Kind, AccessProgramState.Ran, AccessArms.Combined, inputs) { ReceiptId = "r", Program = "p", ProgramSha256 = "11", ResultPath = "a.json", ResultSha256 = "aa", ResultText = AccessJson.Write(r) };
        var saved = AccessJoinStep.Make(File(Npcs().NotAssessedAt(Npc("000A01"), AccessStep.WalkingGroundAtUsePoint).Accessible(Npc("000A03")).Build(), "one"), File(Players().Accessible(Player("000A01")).Build(), "two"), []);
        var node = JsonNode.Parse(AccessJoinFile.Write(saved))!; var view = Assert.Single(node["join"]!["checkViews"]!.AsArray(), v => v!["notSettled"]!.AsArray().Count > 0)!;
        view["notSettled"]![0]!["outcome"]!["reason"] = new JsonObject { ["code"] = "NpcWallUnmeasured", ["parts"] = new JsonObject { ["target"] = "Chair", ["object"] = "Shelf", ["mod"] = "A.esp", ["width"] = "0" } };
        view["totals"]!["notAssessed"] = new JsonObject { ["NpcWallUnmeasured"] = 1 };
        var read = AccessJoinFile.Read(node.ToJsonString()).Saved!; Assert.Null(AccessJoinFile.TotalsDisagreement(read));
        Assert.Equal(["EarlierScanWithoutValues 1", ""], read.Join.CheckViews.Select(v => string.Join(",", v.Totals.NotAssessed.Select(p => $"{p.Key} {p.Value}"))));
        view["totals"]!["notAssessed"]!["NpcWallUnmeasured"] = 2; Assert.StartsWith("The joined file counts [", AccessJoinFile.TotalsDisagreement(AccessJoinFile.Read(node.ToJsonString()).Saved!));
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
