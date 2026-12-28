using SkyWright.Engine;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>Plan 13.117 (9): the four ways an interaction does not come back at a recheck, each with its own state and
/// sentence, and what a warning says of them.</summary>
public class AccessMemberTests
{
    static readonly RepairUnit Hall = Nav("000D01"), Box = Ref("000B02", "BoxA.esp");
    static readonly AccessUse Chair = Npc("000A01"), Bench = Npc("000A02");

    static AccessJoinResult Before() => AccessJoin.Join(Receipt(Npcs().Lost(Chair, R(Hall)).Lost(Bench, R(Hall)).Build()), Receipt(Players().Build()), [], AccessWordsTests.Names);

    static (AccessMemberRecheck Member, RowStatus Status, WarningRecheck Warning) Recheck(ResultBuilder? after, AccessRow? answer = null)
    {
        var r = AccessRecheck.Of(Before(), answer is null ? after?.Build() : after!.Build([answer]), Players().Build(), AccessWordsTests.Names);
        string id = AccessIdentity.Row(Chair, Hall.FormKey);
        return (Assert.Single(r.Members, m => m.Identity == id), r.Rows[id], Assert.Single(r.Warnings));
    }

    /// <summary>Two chairs that read the same, each lost to two changes, either of which clears it or only both together. In one row of the first chair its plugin's name is written in another case: it is still one interaction, counted and
    /// listed once, and the second chair is another one, though its line reads the same.</summary>
    [Theory]
    [InlineData(false, 1)] [InlineData(true, 2)]
    public void One_interaction_under_two_changes_is_one_in_any_case_of_its_plugin_and_two_that_read_the_same_are_two(bool together, int warnings)
    {
        AccessUse one = Npc("000A01"), two = Npc("000A02"), cased = one with { Target = "000A01:CHAIRS.esp" };
        var names = new AccessNames(new Dictionary<string, AccessNamed> { ["000C01:Chairs.esp"] = new("Dengeir's Hall", null), [one.Target] = new("Noble Chair", null), [two.Target] = new("Noble Chair", null) });
        Rep[] reps = together ? [new Rep([Hall, Box], Needed: [Hall, Box])] : [R(Hall), R(Box)];
        var scan = Npcs().Lost(one, reps).Lost(two, reps).Build();
        var before = AccessJoin.Join(Receipt(scan), Receipt(Players().Build()), [], names); Assert.Equal((warnings, 4), (before.Warnings.Count, before.Rows.Count));
        before = before with { Rows = [.. before.Rows.Select(r => r.Use.Equals(one) && r.Cause == Box.Cause ? r with { Use = cased, Identity = AccessIdentity.Row(cased, r.Cause) } : r)] };
        Assert.Equal(1, before.Rows.Count(r => r.Identity.Contains("CHAIRS.esp", StringComparison.Ordinal)));
        var r = AccessRecheck.Of(before, scan, Players().Build(), names);
        Assert.All(r.Warnings, w => Assert.Equal((0, 2, 0), (w.UsesWorkAgain, w.UsesStillOut, w.UsesNotMeasured)));
        const string line = "Still blocked: NPCs' walk to Noble Chair in Dengeir's Hall is blocked.";
        // as a recheck was saved before it kept the warning and the reference: nothing in the words tells the two chairs apart
        var older = r with { Members = [.. r.Members.Select(m => m with { FindingId = null, Reference = null, Identity = m.Identity.Replace("CHAIRS.esp", "CHAIRS.ESP") })] }; Assert.Equal((4, 1), (older.Members.Count, older.Members.Count(m => m.Identity.Contains("CHAIRS.ESP", StringComparison.Ordinal))));
        Assert.Equal([line, line], AccessObjects.Rechecked(older, null, AccessNames.None));
        // no whole identity: nothing shows that two lines are about one interaction, so each stays
        Assert.Equal([line, line, line, line], AccessObjects.Rechecked(older with { Members = [.. older.Members.Select(m => m with { Identity = m.Identity.Replace("|", "/") })] }, null, AccessNames.None));
    }

    /// <summary>A form key, or the six or eight digits of one.</summary>
    internal const string AnId = "[0-9A-Fa-f]{6}";

    /// <summary>What the saved recheck holds beside an interaction's sentence for a modder to find it by; null: nothing.</summary>
    internal static string? Beside(AccessMemberRecheck m) => (string?)System.Text.Json.Nodes.JsonNode.Parse(AccessJson.Write(m))!["reference"];

    static AccessRow Row(RowStatus s) => Before().Rows.Single(r => r.Use.Target == Chair.Target) with { Status = s };

    [Fact]
    public void Clear_again()
    {
        var (m, _, w) = Recheck(Npcs().Accessible(Chair).Accessible(Bench));
        Assert.Equal((AccessMemberState.ClearAgain, "NPCs can walk to Noble Chair in Dengeir's Hall again."), (m.State, m.Words));
        Assert.Equal("Narrow Halls' navmesh edit no longer blocks any of these interactions. Both interactions are clear again.", w.Words);
    }

    [Fact]
    public void Still_blocked_by_the_same_change()
    {
        var (m, _, w) = Recheck(Npcs().Lost(Chair, R(Hall)).Accessible(Bench));
        Assert.Equal((AccessMemberState.StillBlocked, "Still blocked: NPCs' walk to Noble Chair in Dengeir's Hall is blocked."), (m.State, m.Words));
        Assert.Equal("Narrow Halls' navmesh edit still blocks 1 of these 2 interactions. Of 2 interactions, 1 is clear again and 1 is still blocked. "
                     + "Still blocked: NPCs' walk to Noble Chair in Dengeir's Hall is blocked.", w.Words);
    }

    [Fact]
    public void Still_blocked_by_something_farther_on_says_the_earlier_change_no_longer_blocks()
    {
        var (m, s, w) = Recheck(Npcs().Add(Chair, LostAt(AccessStep.BodyRoomAtEntry), [R(Box)]).Accessible(Bench));
        Assert.Equal((CauseStatus.Cleared, UseStatus.StillOutOfReach), (s.Cause, s.Use));
        Assert.Equal((AccessMemberState.StillBlocked, "The earlier change no longer blocks Noble Chair in Dengeir's Hall, but another one does: "
                      + "There is no room left for NPCs to stand where they step up to Noble Chair in Dengeir's Hall."), (m.State, m.Words));
        Assert.True(w.Cleared);
    }

    [Fact]
    public void Not_measured_to_the_end_gives_the_reason()
    {
        var (m, _, _) = Recheck(Npcs().NotAssessedAt(Chair, AccessStep.WalkingGroundAtUsePoint).Accessible(Bench));
        Assert.Equal(AccessMemberState.NotMeasured, m.State);
        Assert.StartsWith("The later scan did not settle whether NPCs can walk to Noble Chair in Dengeir's Hall. ", m.Words);
        Assert.Contains("now has a break at ", m.Words);
        Assert.DoesNotContain("gives no reason", m.Words);
    }

    /// <summary>A recheck gives the later scan's reason in full: an NPC of it with neither a name nor an editor id is an NPC there too.</summary>
    [Fact]
    public void The_later_scans_reason_calls_an_npc_without_a_name_an_npc()
    {
        var why = NotAssessedReason.Of(NotAssessedCode.NpcWayClosedUnmeasured, ("object", "000B09:Walls.esp"), ("mod", "Walls.esp"), ("depth", "65"), ("target", "NobleChair01 (000A01:Chairs.esp)"), ("actor", "000801:CbaMaster.esm"));
        var (m, _, _) = Recheck(Npcs().Add(Chair, new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.OnTheWay, why), []).Accessible(Bench));
        Assert.Contains("An object from More Walls from Walls.esp, about 65 units deep, stands across", m.Words);
        Assert.Contains("Whether it stops an NPC from CbaMaster.esm depends on how the game moves a body of that race and sex", m.Words);
    }

    [Fact]
    public void Missing_from_the_later_scan_proves_nothing()
    {
        var (m, s, w) = Recheck(Npcs().Accessible(Bench));
        Assert.Equal((AccessMemberState.MissingFromLaterScan, "The later scan holds no result for Noble Chair in Dengeir's Hall, which does not show that its approach was cleared."), (m.State, m.Words));
        Assert.Equal(CauseStatus.NotMeasured, s.Cause);
        Assert.False(w.Cleared);
        // a check that left no later result at all is another thing than a use missing from one
        var none = Recheck(null);
        Assert.Equal(AccessMemberState.NotMeasured, none.Member.State);
        Assert.Contains("The NPC check left no later result to compare", none.Member.Words);
    }

    /// <summary>One chair, one warning: what the warning says of its change is what was measured of that change. Proved again it still blocks; lost at the same step to something else, or with no result, it may still block;
    /// a chair that is gone shows nothing of it.</summary>
    [Theory]
    [InlineData("clear", true, "Narrow Halls' navmesh edit no longer blocks this interaction. It is clear again.")]
    [InlineData("blocked", false, "Narrow Halls' navmesh edit still blocks this interaction. Still blocked: NPCs' walk to Noble Chair in Dengeir's Hall is blocked.")]
    [InlineData("another loss", false, "Narrow Halls' navmesh edit may still block this interaction. Still blocked: NPCs' walk to Noble Chair in Dengeir's Hall is blocked. "
                                       + "Whether this change still blocks it is not known: the use is still stopped no further on, and this scan found no repair with this change.")]
    [InlineData("missing", false, "Narrow Halls' navmesh edit may still block this interaction. The later scan holds no result for Noble Chair in Dengeir's Hall, which does not show that its approach was cleared.")]
    [InlineData("another way", false, "Narrow Halls' navmesh edit still blocks this interaction. It is clear again by another way.")]
    [InlineData("gone", false, "Narrow Halls' navmesh edit is not shown to block this interaction now. Noble Chair in Dengeir's Hall is no longer there to use in the same way: Strip.esp deletes the chair.")]
    public void A_warning_of_one_chair_says_only_what_was_measured_of_its_change(string later, bool cleared, string said)
    {
        var before = AccessJoin.Join(Receipt(Npcs().Lost(Chair, R(Hall)).Build()), Receipt(Players().Build()), [], AccessWordsTests.Names);
        var after = later switch
        {
            "clear" => Npcs().Accessible(Chair).Build(), "blocked" => Npcs().Lost(Chair, R(Hall)).Build(), "another loss" => Npcs().Lost(Chair, R(Box)).Build(), "missing" => Npcs().Accessible(Bench).Build(),
            "another way" => Npcs().Add(Chair, new AccessOutcome(AccessOutcomeKind.PreservedWithLostOption, AccessStep.WalkingGroundAtUsePoint), [R(Hall)]).Build(),
            _ => Npcs().Build([Assert.Single(before.Rows) with { Status = new RowStatus(CauseStatus.NotMeasured, UseStatus.NoLongerPresent, "Strip.esp deletes the chair") }]),
        };
        var w = Assert.Single(AccessRecheck.Of(before, after, null, AccessWordsTests.Names).Warnings);
        Assert.Equal((cleared, said), (w.Cleared, w.Words));
    }

    /// <summary>A chair a mod switched off is gone with proof whether its earlier cause was proved or only likely, and whether the later scan measured that or saved it as its own answer; without the proof it is open. No case
    /// clears or confirms the cause.</summary>
    [Theory]
    [InlineData(false, "measured", "Narrow Halls' navmesh edit is not shown to block this interaction now. Noble Chair in Dengeir's Hall is no longer there to use in the same way: Narrow Halls switches Noble Chair in Dengeir's Hall off or changes what switches it on, so this is not a blocked approach.",
                "Noble Chair in Dengeir's Hall is no longer there to use in the same way: Narrow Halls switches Noble Chair in Dengeir's Hall off or changes what switches it on, so this is not a blocked approach.")]
    [InlineData(true, "measured", "1 no longer there to use in the same way: Noble Chair in Dengeir's Hall for NPCs.",
                "Noble Chair in Dengeir's Hall is no longer there to use in the same way: Narrow Halls switches Noble Chair in Dengeir's Hall off or changes what switches it on, so this is not a blocked approach. Which change had closed its way was never confirmed.")]
    [InlineData(false, "saved", "Narrow Halls' navmesh edit is not shown to block this interaction now. Noble Chair in Dengeir's Hall is no longer there to use in the same way: Strip.esp deletes the chair.",
                "Noble Chair in Dengeir's Hall is no longer there to use in the same way: Strip.esp deletes the chair.")]
    [InlineData(true, "saved", "1 no longer there to use in the same way: Noble Chair in Dengeir's Hall for NPCs.",
                "Noble Chair in Dengeir's Hall is no longer there to use in the same way: Strip.esp deletes the chair. Which change had closed its way was never confirmed.")]
    [InlineData(false, "saved without proof", "Narrow Halls' navmesh edit may still block this interaction. The later scan did not settle whether NPCs can walk to Noble Chair in Dengeir's Hall. This run's own answer for the use holds no result that can be read.",
                "The later scan did not settle whether NPCs can walk to Noble Chair in Dengeir's Hall. This run's own answer for the use holds no result that can be read.")]
    [InlineData(true, "saved without proof", "1 not known whether still lost: Noble Chair in Dengeir's Hall for NPCs.",
                "Noble Chair in Dengeir's Hall: Whether it is still lost is not known: This run's own answer for the use holds no result that can be read.")]
    public void A_chair_that_is_gone_with_proof_is_counted_so_whether_its_cause_was_proved_or_only_likely(bool likely, string how, string warning, string member)
    {
        var before = AccessJoin.Join(Receipt(Npcs().Lost(Chair, likely ? new Rep([Hall], Likely: true) : R(Hall)).Build()), Receipt(Players().Build()), [], AccessWordsTests.Names);
        var row = Assert.Single(before.Rows); Assert.Equal(likely, row.LikelyOnly is not null);
        var after = how == "measured" ? Npcs().Use(new AccessUseResult(Chair, "000C01:Chairs.esp", new AccessOutcome(AccessOutcomeKind.StateChanged, AccessStep.Start, Mod: "Strip.esp"), [], [], [], null, "test", [])).Build()
                                      : Npcs().Build([row with { Status = new RowStatus(CauseStatus.NotMeasured, UseStatus.NoLongerPresent, how == "saved" ? "Strip.esp deletes the chair" : null) }]);
        var r = AccessJson.Read<AccessRecheckResult>(AccessJson.Write(AccessRecheck.Of(before, after, null, AccessWordsTests.Names))); var w = Assert.Single(r.Warnings); var m = Assert.Single(r.Members); bool gone = how != "saved without proof";
        Assert.Equal((false, 0, 0, gone ? 0 : 1, gone ? 1 : 0), (w.Cleared, w.UsesWorkAgain, w.UsesStillOut, w.UsesNotMeasured, w.UsesGone));
        Assert.Equal((CauseStatus.NotMeasured, gone ? UseStatus.NoLongerPresent : UseStatus.NotMeasured), (Assert.Single(r.Rows).Value.Cause, Assert.Single(r.Rows).Value.Use));
        Assert.Equal(warning, w.Words); Assert.Equal(member, m.Words);
    }

    /// <summary>A chair lost with only a likely repair, and what an older scan had saved of it when a mod had switched it off: that it is not counted as lost, and nothing measured. Alone that answer stays open. Where the same scan's own
    /// result for that very use holds the change with its proof, the chair is gone; a refusal or a switch that could not be read is kept even then. The cause is confirmed in none, and the earlier row keeps what it was.</summary>
    [Theory]
    [InlineData("other outcome", false, false, "It is not counted as lost to these mods now, and its way was not measured open: StateChanged by Strip.esp.")]
    [InlineData("other outcome", true, true, "Which change had closed its way was never confirmed.")]
    [InlineData("refusal", true, false, "Whether it is still lost is not known: The earlier result does not name the configuration it ran on.")]
    [InlineData("unread switch", true, false, "Whether it is still lost is not known: whether Chair01 is switched on when the room loads could not be read.")]
    public void An_older_likely_answer_takes_the_proof_that_the_object_is_gone_only_from_the_same_scans_own_result(string saved, bool held, bool gone, string why)
    {
        var before = AccessJoin.Join(Receipt(Npcs().Lost(Chair, new Rep([Hall], Likely: true)).Build()), Receipt(Players().Build()), [], AccessWordsTests.Names); var row = Assert.Single(before.Rows); string history = AccessJson.Write(before);
        const string open = "Whether it is still lost is not known: ";
        var old = new RowStatus(CauseStatus.NotMeasured, UseStatus.NotMeasured) { LastFailingStep = row.Outcome.Step, Likely = saved == "other outcome" ? LikelyAgain.OtherOutcome : LikelyAgain.NotKnown, CauseWhy = saved switch
        {
            "refusal" => open + "The earlier result does not name the configuration it ran on.", "unread switch" => open + "whether Chair01 is switched on when the room loads could not be read.",
            _ => "It is not counted as lost to these mods now, and its way was not measured open: StateChanged by Strip.esp.",
        } };
        var after = Npcs().Accessible(Bench);
        if (held) after.Use(new AccessUseResult(Chair, "000C01:Chairs.esp", new AccessOutcome(AccessOutcomeKind.StateChanged, AccessStep.Start, Mod: "Strip.esp"), [], [], [], null, "test", []));
        var r = AccessRecheck.Of(before, after.Build([row with { Status = old }]), null, AccessWordsTests.Names); var s = Assert.Single(r.Rows).Value; var w = Assert.Single(r.Warnings);
        Assert.Equal((CauseStatus.NotMeasured, gone ? UseStatus.NoLongerPresent : UseStatus.NotMeasured, why, row.Outcome.Step), (s.Cause, s.Use, s.CauseWhy, s.LastFailingStep!.Value));
        Assert.Equal((false, 0, 0, gone ? 0 : 1, gone ? 1 : 0), (w.Cleared, w.UsesWorkAgain, w.UsesStillOut, w.UsesNotMeasured, w.UsesGone));
        if (gone) Assert.Equal("Noble Chair in Dengeir's Hall is no longer there to use in the same way: Narrow Halls switches Noble Chair in Dengeir's Hall off or changes what switches it on, so this is not a blocked approach. "
                               + "Which change had closed its way was never confirmed.", Assert.Single(r.Members).Words);
        else Assert.Equal(old, s);
        Assert.Equal(history, AccessJson.Write(before));
    }

    /// <summary>Interactions of one warning that read the same are one answer with their number, counted by what they are; those that are missing and those that are blocked stay apart, and the three answers a warning gives are three
    /// different ones. Each interaction still has its own line and reference.</summary>
    [Theory]
    [InlineData("four chairs missing", "Narrow Halls' navmesh edit may still block these interactions. None of the 4 interactions is settled. "
                + "The later scan has no result for 4 objects named Noble Chair in Dengeir's Hall. Whether the approaches are clear is still open.")]
    [InlineData("four guards at one chair missing", "Narrow Halls' navmesh edit may still block these interactions. None of the 4 interactions is settled. "
                + "The later scan has no result for 4 NPCs named Guard at Noble Chair in Dengeir's Hall. Whether the approaches are clear is still open.")]
    [InlineData("four guards at one chair missing, its plugin in capitals for two", "Narrow Halls' navmesh edit may still block these interactions. None of the 4 interactions is settled. "
                + "The later scan has no result for 4 NPCs named Guard at Noble Chair in Dengeir's Hall. Whether the approaches are clear is still open.")]
    [InlineData("two packages at each of two chairs missing", "Narrow Halls' navmesh edit may still block these interactions. None of the 4 interactions is settled. "
                + "The later scan has no result for 4 interactions with 2 objects named Noble Chair in Dengeir's Hall. Whether the approaches are clear is still open.")]
    [InlineData("two blocked, two missing", "Narrow Halls' navmesh edit still blocks 2 of these 4 interactions and may still block 2 more. Of 4 interactions, 2 are still blocked and 2 are not settled. "
                + "Still blocked: NPCs' walk to Noble Chair in Dengeir's Hall is blocked. This is so for 2 objects named Noble Chair in Dengeir's Hall. "
                + "The later scan has no result for 2 objects named Noble Chair in Dengeir's Hall. Whether the approaches are clear is still open.")]
    [InlineData("four chairs and three others missing", "Narrow Halls' navmesh edit may still block these interactions. None of the 7 interactions is settled. "
                + "The later scan has no result for 4 objects named Noble Chair in Dengeir's Hall. Whether the approaches are clear is still open. "
                + "The later scan holds no result for Bench in Dengeir's Hall, which does not show that its approach was cleared. The later scan holds no result for Stool in Dengeir's Hall, which does not show that its approach was cleared. "
                + "The reason for 1 more interaction is listed with it.")]
    public void Interactions_that_read_the_same_are_one_answer_with_their_number(string what, string said)
    {
        AccessUse Guard(int chair, int npc, int package) => new(AccessCheckKind.NpcAccess, "sit", $"000A0{chair}:Chairs.esp", $"000E0{npc}:People.esp", $"000F0{package}:People.esp");
        AccessUse[] uses = what switch
        {
            "four guards at one chair missing" => [.. Enumerable.Range(1, 4).Select(i => Guard(1, i, 1))],
            "four guards at one chair missing, its plugin in capitals for two" => [.. Enumerable.Range(1, 4).Select(i => i > 2 ? Guard(1, i, 1) with { Target = "000A01:CHAIRS.ESP" } : Guard(1, i, 1))],
            "two packages at each of two chairs missing" => [Guard(1, 1, 1), Guard(1, 1, 2), Guard(2, 1, 1), Guard(2, 1, 2)],
            "four chairs and three others missing" => [.. Enumerable.Range(1, 7).Select(i => Npc($"000A0{i}"))], _ => [.. Enumerable.Range(1, 4).Select(i => Npc($"000A0{i}"))],
        };
        var names = new AccessNames(new[] { ("000C01:Chairs.esp", "Dengeir's Hall"), ("000A01:Chairs.esp", "Noble Chair"), ("000A02:Chairs.esp", "Noble Chair"), ("000A03:Chairs.esp", "Noble Chair"), ("000A04:Chairs.esp", "Noble Chair"),
                                            ("000A05:Chairs.esp", "Bench"), ("000A06:Chairs.esp", "Stool"), ("000A07:Chairs.esp", "Throne"), ("000E01:People.esp", "Guard"), ("000E02:People.esp", "Guard"), ("000E03:People.esp", "Guard"),
                                            ("000E04:People.esp", "Guard") }.ToDictionary(x => x.Item1, x => new AccessNamed(x.Item2, null)), new Dictionary<string, string> { ["Strip.esp"] = "Narrow Halls" });
        var was = Npcs(); foreach (var u in uses) was.Lost(u, R(Hall));
        var after = Npcs(); if (what == "two blocked, two missing") after.Lost(uses[0], R(Hall)).Lost(uses[1], R(Hall));
        var r = AccessRecheck.Of(AccessJoin.Join(Receipt(was.Build()), Receipt(Players().Build()), [], names), after.Build(), null, names);
        Assert.Equal(said, Assert.Single(r.Warnings).Words);
        Assert.Equal(uses.Length, r.Members.Select(m => m.Words + Beside(m)).Distinct().Count());
    }

    /// <summary>Two people whose way to one chair, and to one load door, is told in one sentence: the object is one, however its plugin is spelled for either.</summary>
    [Theory]
    [InlineData("Chairs.esp")] [InlineData("CHAIRS.ESP")]
    public void One_object_is_counted_once_however_its_plugin_is_spelled(string plugin)
    {
        var names = new AccessNames(new Dictionary<string, AccessNamed> { ["000C01:Chairs.esp"] = new("Dengeir's Hall", null), ["000A01:Chairs.esp"] = new("Noble Chair", null) });
        AccessUse one = Npc("000A01") with { ActorOrClass = "000E01:People.esp" }, two = one with { ActorOrClass = "000E02:People.esp", Target = "000A01:" + plugin };
        AccessUseResult Open(AccessUse u) => new(u, "000C01:Chairs.esp", new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.OnTheWay, NotAssessedReason.Of(NotAssessedCode.NpcHeadRoomUnmeasured,
            ("object", "a beam"), ("height", "368"), ("mod", "Skyrim.esm"), ("target", "Noble Chair"), ("actor", "Guard"), (NotAssessedReason.ChosenPart, nameof(AccessNpcGround.HeadRoomChoice.OnlyHeadRoom)))), [], [], [], null, "test", []);
        var j = AccessJoin.Join(Receipt(Npcs().Use(Open(one)).Use(Open(two)).Build()), Receipt(Players().Build()), [], names);
        var group = Assert.Single(j.NotSettledGroups); Assert.Equal(2, group.Uses.Count);
        Assert.StartsWith("Object: Noble Chair in Dengeir's Hall (reference 00000A01 in ", AccessObjects.NotSettled(j, group, names));
        AccessUse door = one with { Action = AccessActions.Open }, other = two with { Action = AccessActions.Open }; Assert.True(AccessActions.IsLoadDoor(door));
        var lost = AccessJoin.Join(Receipt(Npcs().Lost(door, R(Hall)).Lost(other, R(Hall)).Build()), Receipt(Players().Build()), [], names);
        Assert.EndsWith(" blocks the walk to the load door Noble Chair (2 interactions).", Assert.Single(lost.Warnings).Words!.Title);
    }

    /// <summary>Two chairs the one edit had blocked, both blocked now, only the first shown to be by that edit: the warning says the edit is proved for one and open for the other, and gives both reasons.</summary>
    [Fact]
    public void A_later_failure_that_does_not_show_the_earlier_change_is_counted_apart_from_a_proved_one()
    {
        var (_, _, w) = Recheck(Npcs().Lost(Chair, R(Hall)).Lost(Bench, R(Box)));
        Assert.Equal((false, 0, 2, 0, 0), (w.Cleared, w.UsesWorkAgain, w.UsesStillOut, w.UsesNotMeasured, w.UsesGone));
        Assert.Equal("Narrow Halls' navmesh edit still blocks 1 of these 2 interactions and may still block 1 more. Of 2 interactions, 1 is still blocked and 1 is still blocked without proof that the earlier change does it. "
                     + "Still blocked: NPCs' walk to Noble Chair in Dengeir's Hall is blocked. Still blocked: NPCs' walk to Bench in Dengeir's Hall is blocked. "
                     + "Whether this change still blocks it is not known: the use is still stopped no further on, and this scan found no repair with this change.", w.Words);
    }

    /// <summary>Four chairs that come out in the four ways: each is counted once and in its own way, and the change is said to block only the one it was proved for again.</summary>
    [Fact]
    public void A_warning_counts_what_came_back_what_is_blocked_what_is_open_and_what_is_gone_apart()
    {
        var chairs = Enumerable.Range(1, 4).Select(i => Npc($"000A0{i}")).ToArray(); var was = Npcs(); foreach (var c in chairs) was.Lost(c, R(Hall));
        var names = new AccessNames(new Dictionary<string, AccessNamed> { ["000C01:Chairs.esp"] = new("Dengeir's Hall", null), ["000A01:Chairs.esp"] = new("Chair", null), ["000A02:Chairs.esp"] = new("Bench", null),
                                                                          ["000A03:Chairs.esp"] = new("Stool", null), ["000A04:Chairs.esp"] = new("Throne", null) }, new Dictionary<string, string> { ["Strip.esp"] = "Narrow Halls" });
        var before = AccessJoin.Join(Receipt(was.Build()), Receipt(Players().Build()), [], names);
        var gone = before.Rows.Single(r => r.Use.Equals(chairs[3])) with { Status = new RowStatus(CauseStatus.NotMeasured, UseStatus.NoLongerPresent, "Strip.esp deletes the throne") };
        var w = Assert.Single(AccessRecheck.Of(before, Npcs().Accessible(chairs[0]).Lost(chairs[1], R(Hall)).Build([gone]), null, names).Warnings);
        Assert.Equal((false, 1, 1, 1, 1), (w.Cleared, w.UsesWorkAgain, w.UsesStillOut, w.UsesNotMeasured, w.UsesGone));
        Assert.Equal("Narrow Halls' navmesh edit still blocks 1 of these 4 interactions and may still block 1 more. Of 4 interactions, 1 is clear again, 1 is still blocked, 1 is not settled and 1 is no longer there to use in the same way. "
                     + "Still blocked: NPCs' walk to Bench in Dengeir's Hall is blocked. The later scan holds no result for Stool in Dengeir's Hall, which does not show that its approach was cleared. "
                     + "Throne in Dengeir's Hall is no longer there to use in the same way: Strip.esp deletes the throne.", w.Words);
    }

    /// <summary>A use missing from the later scan, a check that is missing, an answer that cannot be read and a target a mod changed are four things, each in its own words, and none clears the warning.</summary>
    [Fact]
    public void A_missing_check_an_unread_answer_and_a_changed_target_are_told_apart()
    {
        var changed = new AccessUseResult(Chair, "000C01:Chairs.esp", new AccessOutcome(AccessOutcomeKind.StateChanged, AccessStep.Start, Mod: "Strip.esp"), [], [], [], null, "test", []);
        var said = new[]
        {
            (Recheck(Npcs().Accessible(Bench)), AccessMemberState.MissingFromLaterScan, "The later scan holds no result for "),
            (Recheck(null), AccessMemberState.NotMeasured, "The NPC check left no later result to compare"),
            (Recheck(Npcs().Accessible(Bench), Before().Rows.Single(r => r.Use.Target == Chair.Target) with { Status = null }), AccessMemberState.NotMeasured, AccessRecheck.AnswerUnread),
            (Recheck(Npcs().Accessible(Bench).Use(changed)), AccessMemberState.NoLongerPresent, "Narrow Halls switches Noble Chair"),
        };
        for (int i = 0; i < said.Length; i++)
        {
            var ((m, s, w), state, words) = said[i];
            Assert.Equal((state, CauseStatus.NotMeasured, false), (m.State, s.Cause, w.Cleared));
            for (int k = 0; k < said.Length; k++) if (k == i) Assert.Contains(words, m.Words); else Assert.DoesNotContain(said[k].Item3, m.Words);
        }
    }

    /// <summary>An answer an older scan saved with a list of guessed causes is read as what the later result shows: no result, and nothing of why.</summary>
    [Fact]
    public void An_older_saved_answer_that_guessed_why_a_use_is_missing_is_not_repeated()
    {
        var (m, s, w) = Recheck(Npcs().Accessible(Bench), Row(new RowStatus(CauseStatus.NotMeasured, UseStatus.NotMeasured, "This run does not hold the use: its target or its NPC is no longer placed, or its room was not scanned.")));
        Assert.Equal((AccessMemberState.MissingFromLaterScan, CauseStatus.NotMeasured, UseStatus.NotMeasured, "The later scan has no result for this use, which does not show that its way was cleared."), (m.State, s.Cause, s.Use, s.UseWhy));
        Assert.Equal("The later scan holds no result for Noble Chair in Dengeir's Hall, which does not show that its approach was cleared.", m.Words);
        Assert.False(w.Cleared);
    }

    /// <summary>An earlier result that names no configuration: the scan refuses to answer its row, the recheck holds no such use, and the refusal is what the row and the interaction say.</summary>
    [Fact]
    public void A_refusal_for_an_earlier_result_without_a_configuration_is_kept_where_the_uses_lack_the_row()
    {
        const string refused = "The earlier result does not name the configuration it ran on.";
        var earlier = new ResultBuilder(AccessCheckKind.NpcAccess, noConfiguration: true).Lost(Chair, R(Hall)).Build(); Assert.Null(earlier.Configuration);
        var before = AccessJoin.Join(Receipt(earlier), Receipt(Players().Build()), [], AccessWordsTests.Names); Assert.Null(before.NpcConfiguration);
        var own = Assert.Single(before.Rows) with { Status = new RowStatus(CauseStatus.NotMeasured, UseStatus.NotMeasured, refused) };
        var r = AccessRecheck.Of(before, Npcs().Accessible(Bench).Build([own]), null, AccessWordsTests.Names); var m = Assert.Single(r.Members);
        Assert.Null(r.Refusal); Assert.Equal(own.Status, Assert.Single(r.Rows).Value);
        Assert.Equal((AccessMemberState.NotMeasured, "The later scan did not settle whether NPCs can walk to Noble Chair in Dengeir's Hall. " + refused), (m.State, m.Words));
        Assert.All(r.Warnings, w => Assert.False(w.Cleared));
    }

    /// <summary>The same for a use that was lost with only a likely repair, whose answer is one sentence of its own.</summary>
    [Fact]
    public void An_older_saved_answer_of_a_likely_repair_that_guessed_why_is_not_repeated()
    {
        const string open = "Whether it is still lost is not known: ";
        var before = AccessJoin.Join(Receipt(Npcs().Lost(Chair, new Rep([Hall], Likely: true)).Build()), Receipt(Players().Build()), [], AccessWordsTests.Names);
        var row = Assert.Single(before.Rows); Assert.NotNull(row.LikelyOnly);
        var old = new RowStatus(CauseStatus.NotMeasured, UseStatus.NotMeasured) { Likely = LikelyAgain.NotKnown, CauseWhy = open + "This run does not hold the use: its target or its NPC is no longer placed, or its room was not scanned." };
        var r = AccessRecheck.Of(before, Npcs().Accessible(Bench).Build([row with { Status = old }]), null, AccessWordsTests.Names); var s = Assert.Single(r.Rows).Value;
        Assert.Equal((CauseStatus.NotMeasured, UseStatus.NotMeasured, LikelyAgain.NotKnown, open + "The later scan has no result for this use, which does not show that its way was cleared."), (s.Cause, s.Use, s.Likely!.Value, s.CauseWhy));
        Assert.Equal(AccessMemberState.MissingFromLaterScan, Assert.Single(r.Members).State);
    }

    /// <summary>The later result holds no such use, but its own answer says something definite of it: a refusal to compare (null here: the real one of two calibrations), a switch that could not be read, a proof
    /// that the object is gone beside a use not measured, or a proof that is not there. The reason and the status of the cause reach the row, the interaction and the warning; only a guess is not repeated.</summary>
    [Theory]
    [InlineData(CauseStatus.NotMeasured, UseStatus.NotMeasured, null, null, null)]
    [InlineData(CauseStatus.NotMeasured, UseStatus.NotMeasured, "The way was measured open as if that object were not there.", "Whether the object it had placed is gone was not looked up: whether BoxA is switched on when the room loads could not be read.",
                "The way was measured open as if that object were not there. Whether the object it had placed is gone was not looked up: whether BoxA is switched on when the room loads could not be read.")]
    [InlineData(CauseStatus.Cleared, UseStatus.NotMeasured, "The scan gives no reason why the use was not measured.", "The object it had placed is no longer there.", "The scan gives no reason why the use was not measured. " + NoEvidence)]
    [InlineData(CauseStatus.NotMeasured, UseStatus.NoLongerPresent, null, null, "This run's own answer for the use holds no result that can be read.")]
    public void A_definite_answer_of_the_scan_itself_is_kept_where_its_uses_lack_the_row(CauseStatus cause, UseStatus use, string? useWhy, string? causeWhy, string? said)
    {
        if (said is null) said = useWhy = AccessConfigurationIdentity.RefuseComparison(Cfg("aaaa"), Cfg("bbbb"))!.Text;
        var before = Before(); string id = AccessIdentity.Row(Chair, Hall.FormKey);
        var own = before.Rows.Single(x => x.Identity == id) with { Status = new RowStatus(cause, use, useWhy) { CauseWhy = causeWhy } };
        var r = AccessRecheck.Of(before, Npcs().Accessible(Bench).Build([own]), null, AccessWordsTests.Names);
        Assert.Null(r.Refusal); var s = r.Rows[id]; var m = Assert.Single(r.Members, x => x.Identity == id); var w = Assert.Single(r.Warnings);
        // the change is a navmesh edit, so a sentence about an object it had placed is no evidence of it
        Assert.Equal((CauseStatus.NotMeasured, UseStatus.NotMeasured, useWhy ?? AccessRecheck.AnswerUnread, cause == CauseStatus.Cleared ? NoEvidence : causeWhy), (s.Cause, s.Use, s.UseWhy, s.CauseWhy));
        string words = "The later scan did not settle whether NPCs can walk to Noble Chair in Dengeir's Hall. " + said;
        Assert.Equal((AccessMemberState.NotMeasured, words), (m.State, m.Words));
        Assert.Equal("Narrow Halls' navmesh edit may still block 1 of these 2 interactions. Of 2 interactions, 1 is clear again and 1 is not settled. " + words, w.Words);
        Assert.Equal((false, 1, 0, 1), (w.Cleared, w.UsesWorkAgain, w.UsesStillOut, w.UsesNotMeasured));
    }

    const string NoEvidence = "Whether this change still blocks it is not known: the later scan did not settle this interaction, and its result does not show that the change is gone.";

    /// <summary>A later result says of its own that the change no longer blocks, for a chair it did not settle or that is no longer there. That is believed only where the records of an object the change had added say that it is deleted
    /// or switched off, and its switch could be read; otherwise it is not known, in the interaction's line, in the warning's heading and in its counts. What it says of the chair itself stays. The same after the result and the recheck are saved and read again.</summary>
    [Theory]
    [InlineData("a navmesh edit, nothing shown", "edit", "", false, false)]
    [InlineData("a navmesh edit, and a sentence about a placed object", "edit", "The object it had placed is no longer there.", false, false)]
    [InlineData("an added object, nothing shown", "added", "", false, false)]
    [InlineData("a moved object, and the sentence of an added one", "moved", "The object it had placed is no longer there.", false, false)]
    [InlineData("an added object whose own switch was not read", "added", "The object it had placed is switched off when the room loads.", true, false)]
    [InlineData("an added object that is deleted", "added", "The object it had placed is no longer there.", false, true)]
    [InlineData("an added object that is switched off", "added", "The object it had placed is switched off when the room loads.", false, true)]
    [InlineData("an added object that is deleted, once only likely", "added", "The object it had placed is no longer there. The earlier scan found it only likely to block the use.", false, true)]
    public void A_saved_clearance_of_a_chair_not_settled_counts_only_with_the_records_of_the_added_object(string which, string kind, string shown, bool unread, bool cleared)
    {
        Assert.NotEmpty(which);
        const string why = "The scan gives no reason why the use was not measured.", said = "Whether Crate is there when the room loads is not known: it is switched on and off by a lever nobody could read.";
        var unit = kind switch { "edit" => Hall, "added" => Box, _ => Box with { Undo = UndoKind.ReferencePutBack } };
        var (status, member, warning) = SavedAnswer(unit, new RowStatus(CauseStatus.Cleared, UseStatus.NotMeasured, why) { CauseWhy = shown == "" ? null : shown }, unread ? [new(Box.FormKey, "Crate", "a lever nobody could read")] : []);
        string open = unread ? "Whether this change still blocks it is not known. " + said : NoEvidence;
        Assert.Equal((cleared ? CauseStatus.Cleared : CauseStatus.NotMeasured, UseStatus.NotMeasured, why, cleared ? shown : open), (status.Cause, status.Use, status.UseWhy, status.CauseWhy));
        string line = "The later scan did not settle whether NPCs can walk to Noble Chair in Dengeir's Hall. " + (cleared ? $"The earlier change no longer blocks the way there. {why} {shown}" : $"{why} {open}");
        Assert.Equal((AccessMemberState.NotMeasured, line), (member.State, member.Words));
        string change = kind switch { "edit" => "Narrow Halls' navmesh edit", "added" => "Crate added by BoxA.esp", _ => "Crate moved by BoxA.esp" };
        Assert.Equal($"{change} {(cleared ? "no longer blocks" : "may still block")} this interaction. {line}", warning.Words);
        Assert.Equal((cleared, 0, 0, 1, 0), (warning.Cleared, warning.UsesWorkAgain, warning.UsesStillOut, warning.UsesNotMeasured, warning.UsesGone));
    }

    /// <summary>That the chair is gone does not show that the change is: with its proof the chair is gone and nothing is said of the change, without it neither is known. An answer that says the change is cleared is not believed in either.</summary>
    [Theory]
    [InlineData("Strip.esp deletes the chair", "Crate added by BoxA.esp is not shown to block this interaction now. ", "Noble Chair in Dengeir's Hall is no longer there to use in the same way: Strip.esp deletes the chair.")]
    [InlineData(null, "Crate added by BoxA.esp may still block this interaction. ", "The later scan did not settle whether NPCs can walk to Noble Chair in Dengeir's Hall. This run's own answer for the use holds no result that can be read.")]
    public void A_saved_clearance_of_a_chair_that_is_gone_is_not_believed(string? proof, string heading, string line)
    {
        var (status, member, warning) = SavedAnswer(Box, new RowStatus(CauseStatus.Cleared, UseStatus.NoLongerPresent, proof) { CauseWhy = "The object it had placed is no longer there." }, []); bool gone = proof is not null;
        Assert.Equal((CauseStatus.NotMeasured, gone ? UseStatus.NoLongerPresent : UseStatus.NotMeasured, null), (status.Cause, status.Use, status.CauseWhy));
        Assert.Equal((gone ? AccessMemberState.NoLongerPresent : AccessMemberState.NotMeasured, line), (member.State, member.Words)); Assert.Equal(heading + line, warning.Words);
        Assert.Equal((false, 0, 0, gone ? 0 : 1, gone ? 1 : 0), (warning.Cleared, warning.UsesWorkAgain, warning.UsesStillOut, warning.UsesNotMeasured, warning.UsesGone));
    }

    /// <summary>The recheck of one chair lost to one change against a later result that holds its own answer, both read back from their text.</summary>
    static (RowStatus Status, AccessMemberRecheck Member, WarningRecheck Warning) SavedAnswer(RepairUnit unit, RowStatus answer, IReadOnlyList<AccessSwitchNotRead> notRead)
    {
        var before = AccessJoin.Join(Receipt(Npcs().Lost(Chair, R(unit)).Build()), Receipt(Players().Build()), [], AccessWordsTests.Names); var row = Assert.Single(before.Rows); Assert.Equal(unit.Cause, row.Cause);
        var later = AccessJson.Read<AccessCheckResult>(AccessJson.Write(Npcs().Accessible(Bench).Build([row with { Status = answer }]) with { SwitchesNotRead = notRead })); Assert.Equal(answer, Assert.Single(later.BaseAnswers).Status);
        var made = AccessRecheck.Of(before, later, null, AccessWordsTests.Names); var r = AccessJson.Read<AccessRecheckResult>(AccessJson.Write(made)); Assert.Equal(AccessJson.Write(made), AccessJson.Write(r));
        return (Assert.Single(r.Rows).Value, Assert.Single(r.Members), Assert.Single(r.Warnings));
    }

    /// <summary>A different package is named only where the later scan lists that very NPC doing the same thing at that very object under one.</summary>
    [Theory]
    [InlineData("same NPC and chair", true)] [InlineData("another NPC", false)] [InlineData("another chair", false)] [InlineData("another action", false)] [InlineData("no package", false)]
    public void A_different_package_is_named_only_for_the_same_npc_at_the_same_object(string later, bool named)
    {
        AccessUse was = new(AccessCheckKind.NpcAccess, "sit", Chair.Target, "000D01:People.esp", "000E01:People.esp"), other = was with { OriginOrPackage = "000E02:People.esp" };
        var use = later switch
        {
            "another NPC" => other with { ActorOrClass = "000D02:People.esp" }, "another chair" => other with { Target = Bench.Target }, "another action" => other with { Action = "sleep" },
            "no package" => was with { OriginOrPackage = null }, _ => other,
        };
        var before = AccessJoin.Join(Receipt(Npcs().Lost(was, R(Hall)).Build()), Receipt(Players().Build()), []);
        var r = AccessRecheck.Of(before, Npcs().Accessible(use).Build(), null); var row = Assert.Single(r.Rows).Value; var m = Assert.Single(r.Members);
        string more = named ? " It lists this interaction's NPC at the same object under a different package." : "";
        Assert.Equal((CauseStatus.NotMeasured, UseStatus.NotMeasured, "The later scan has no result for this use, which does not show that its way was cleared." + more), (row.Cause, row.Use, row.UseWhy));
        Assert.Equal(AccessMemberState.MissingFromLaterScan, m.State); Assert.EndsWith("which does not show that its approach was cleared." + more, m.Words);
        Assert.False(Assert.Single(r.Warnings).Cleared);
    }

    [Fact]
    public void No_longer_there_needs_the_proof_and_clears_no_cause()
    {
        // the check's own answer, with its proof
        var (m, _, w) = Recheck(Npcs().Accessible(Bench), Row(new RowStatus(CauseStatus.NotMeasured, UseStatus.NoLongerPresent, "Strip.esp deletes the chair")));
        Assert.Equal((AccessMemberState.NoLongerPresent, "Noble Chair in Dengeir's Hall is no longer there to use in the same way: Strip.esp deletes the chair."), (m.State, m.Words));
        Assert.Equal((1, 0, 0, 1), (w.UsesWorkAgain, w.UsesStillOut, w.UsesNotMeasured, w.UsesGone));
        Assert.False(w.Cleared);
        // without a proof it is only not measured
        Assert.Equal(AccessMemberState.NotMeasured, Recheck(Npcs().Accessible(Bench), Row(new RowStatus(CauseStatus.NotMeasured, UseStatus.NoLongerPresent))).Member.State);
        // a later result that says a mod switched it off is such a proof
        var off = Recheck(Npcs().Accessible(Bench).Use(new AccessUseResult(Chair, "000C01:Chairs.esp", new AccessOutcome(AccessOutcomeKind.StateChanged, AccessStep.Start, Mod: "Strip.esp"), [], [], [], null, "test", [])));
        Assert.Equal((AccessMemberState.NoLongerPresent, CauseStatus.NotMeasured), (off.Member.State, off.Status.Cause));
        Assert.Contains("Narrow Halls switches Noble Chair", off.Member.Words);
    }

    [Fact]
    public void A_recheck_without_names_uses_the_names_the_earlier_join_was_saved_with()
    {
        var r = AccessRecheck.Of(Before(), Npcs().Accessible(Bench).Build(), Players().Build());
        Assert.Contains(r.Members, m => m.Words.Contains("Noble Chair in Dengeir's Hall", StringComparison.Ordinal));
        Assert.All(r.Members.Select(m => m.Words).Concat(r.Warnings.Select(w => w.Words)), t => Assert.DoesNotMatch(AnId, t));
    }

    /// <summary>Two chairs the names say the same of: their sentences read alike and hold no id, and each has its own reference beside it. Chairs with names of their own have none; a chair with only an editor id has one.</summary>
    [Fact]
    public void Two_chairs_of_one_name_are_told_apart_by_a_reference_beside_the_sentence()
    {
        string?[] Of(string? first, string? second, out AccessRecheckResult r)
        {
            var names = new AccessNames(new Dictionary<string, AccessNamed> { ["000C01:Chairs.esp"] = new("Dengeir's Hall", null), ["000A01:Chairs.esp"] = new(first, "Chair01"), ["000A02:Chairs.esp"] = new(second, "Chair02") });
            r = AccessRecheck.Of(Before(), Npcs().Build(), Players().Build(), names);
            Assert.All(r.Members.Select(m => m.Words).Concat(r.Warnings.Select(w => w.Words)), t => Assert.DoesNotMatch(AnId, t));
            return [.. r.Members.OrderBy(m => m.Identity, StringComparer.Ordinal).Select(Beside)];
        }
        Assert.Equal(["reference 00000A01 in Chairs.esp", "reference 00000A02 in Chairs.esp"], Of("Noble Chair", "Noble Chair", out var alike));
        Assert.Equal(Enumerable.Repeat("The later scan holds no result for Noble Chair in Dengeir's Hall, which does not show that its approach was cleared.", 2), alike.Members.Select(m => m.Words));
        Assert.Equal([null, null], Of("Noble Chair", "Bench", out _));
        Assert.Equal([null, "reference 00000A02 in Chairs.esp"], Of("Noble Chair", null, out _));
    }

    /// <summary>Lydia and Sven at the very same chair: every sentence that is not both's says whose it is, and since the names tell them apart no id stands beside it.</summary>
    [Theory]
    [InlineData("both missing", "The later scan holds no result for Lydia at Noble Chair in Dengeir's Hall, which does not show that its approach was cleared.", "The later scan holds no result for Sven at Noble Chair in Dengeir's Hall, which does not show that its approach was cleared.")]
    [InlineData("one missing", "The later scan holds no result for Lydia at Noble Chair in Dengeir's Hall, which does not show that its approach was cleared.", "Sven can walk to Noble Chair in Dengeir's Hall again.")]
    [InlineData("not measured", "The later scan did not settle whether Lydia can walk to Noble Chair in Dengeir's Hall. The chair could not be read.", "The later scan did not settle whether Sven can walk to Noble Chair in Dengeir's Hall. The chair could not be read.")]
    [InlineData("gone", "Noble Chair in Dengeir's Hall is no longer there for Lydia to use in the same way: Strip.esp deletes the chair.", "Noble Chair in Dengeir's Hall is no longer there for Sven to use in the same way: Strip.esp deletes the chair.")]
    [InlineData("another change", "The earlier change no longer blocks Lydia at Noble Chair in Dengeir's Hall, but another one does: There is no room left for Lydia to stand where they step up to Noble Chair in Dengeir's Hall.",
                "The earlier change no longer blocks Sven at Noble Chair in Dengeir's Hall, but another one does: There is no room left for Sven to stand where they step up to Noble Chair in Dengeir's Hall.")]
    [InlineData("likely", "Lydia at Noble Chair in Dengeir's Hall: Whether it is still lost is not known: The later scan has no result for this use, which does not show that its way was cleared.",
                "Sven at Noble Chair in Dengeir's Hall: Whether it is still lost is not known: The later scan has no result for this use, which does not show that its way was cleared.")]
    public void Two_named_npcs_at_one_chair_are_told_apart_in_every_outcome(string later, string lydiaSaid, string svenSaid)
    {
        var names = new AccessNames(new Dictionary<string, AccessNamed> { ["000C01:Chairs.esp"] = new("Dengeir's Hall", null), ["000A01:Chairs.esp"] = new("Noble Chair", null), ["000E01:Skyrim.esm"] = new("Lydia", null), ["000E02:Skyrim.esm"] = new("Sven", null) });
        AccessUse lydia = Chair with { ActorOrClass = "000E01:Skyrim.esm" }, sven = Chair with { ActorOrClass = "000E02:Skyrim.esm" };
        var rep = later == "likely" ? new Rep([Hall], Likely: true) : R(Hall);
        var before = AccessJoin.Join(Receipt(Npcs().Lost(lydia, rep).Lost(sven, rep).Build()), Receipt(Players().Build()), [], names); Assert.Equal([lydia, sven], before.Rows.Select(x => x.Use));
        AccessCheckResult Own(UseStatus use, string why) => Npcs().Build([.. before.Rows.Select(x => x with { Status = new RowStatus(CauseStatus.NotMeasured, use, why) })]);
        var after = later switch
        {
            "one missing" => Npcs().Accessible(sven).Build(), "not measured" => Own(UseStatus.NotMeasured, "The chair could not be read."), "gone" => Own(UseStatus.NoLongerPresent, "Strip.esp deletes the chair."),
            "another change" => Npcs().Add(lydia, LostAt(AccessStep.BodyRoomAtEntry), [R(Box)]).Add(sven, LostAt(AccessStep.BodyRoomAtEntry), [R(Box)]).Build(), _ => Npcs().Build(),
        };
        var r = AccessRecheck.Of(before, after, Players().Build(), names);
        Assert.Equal([lydiaSaid, svenSaid], r.Members.Select(m => m.Words)); Assert.All(r.Members, m => Assert.Null(Beside(m)));
    }

    /// <summary>An interaction the later scan did not settle says whose it is, a walk or the player's reach, then why; where the check was not run again that is why. Nothing is said of the change where nothing is known of it.</summary>
    [Theory]
    [InlineData("NPCs", false, "The later scan did not settle whether NPCs can walk to Noble Chair in Dengeir's Hall. The chair could not be read.")]
    [InlineData("Lydia", false, "The later scan did not settle whether Lydia can walk to Noble Chair in Dengeir's Hall. The chair could not be read.")]
    [InlineData("player", false, "The later scan did not settle whether the player can reach Noble Chair in Dengeir's Hall. The chair could not be read.")]
    [InlineData("NPCs", true, "The later scan did not settle whether NPCs can walk to Noble Chair in Dengeir's Hall. The NPC check left no later result to compare, so whether the approach is clear is still open.")]
    [InlineData("player", true, "The later scan did not settle whether the player can reach Noble Chair in Dengeir's Hall. The player check left no later result to compare, so whether the approach is clear is still open.")]
    public void An_interaction_not_settled_says_whose_it_is_and_why(string who, bool notRun, string said)
    {
        bool player = who == "player"; var use = player ? Player("000A01") : who == "Lydia" ? Chair with { ActorOrClass = "000E01:Skyrim.esm" } : Chair;
        ResultBuilder Side(bool mine) => new(player == mine ? AccessCheckKind.PlayerAccess : AccessCheckKind.NpcAccess);
        var lost = Side(true).Lost(use, R(Hall)).Build(); var other = Side(false).Build();
        var before = AccessJoin.Join(Receipt(player ? other : lost), Receipt(player ? lost : other), [], AccessWordsTests.Names); var row = Assert.Single(before.Rows);
        var later = notRun ? null : Side(true).Build([row with { Status = new RowStatus(CauseStatus.NotMeasured, UseStatus.NotMeasured, "The chair could not be read.") }]);
        var r = AccessRecheck.Of(before, player ? null : later, player ? later : null, AccessWordsTests.Names); var m = Assert.Single(r.Members);
        Assert.Equal((AccessMemberState.NotMeasured, said), (m.State, m.Words)); Assert.EndsWith(said, Assert.Single(r.Warnings).Words, StringComparison.Ordinal);
    }

    /// <summary>A recheck saved before an interaction had anything beside its sentence reads as having nothing there.</summary>
    [Fact]
    public void A_member_saved_without_a_reference_is_read()
    {
        var m = AccessJson.Read<AccessMemberRecheck>("""{"identity":"row","state":"clearAgain","words":"Clear."}""");
        Assert.Equal(new AccessMemberRecheck("row", AccessMemberState.ClearAgain, "Clear."), m); Assert.Null(Beside(m!));
    }

    /// <summary>What a recheck calls the chair, from the names of the earlier join and those of the later scan: an earlier name is kept where the later scan has none, a later name goes before it, and an earlier
    /// join that knew no name (it says "an object from Chairs.esp") never stands in for the editor id the later scan gives. Every expected text is written out here.</summary>
    [Theory]
    [InlineData(true, "none", "The later scan did not settle whether NPCs can walk to Noble Chair in Dengeir's Hall. Noble Chair could not be read.")]
    [InlineData(true, "listed without a name", "The later scan did not settle whether NPCs can walk to Noble Chair in Dengeir's Hall. Noble Chair could not be read.")]
    [InlineData(true, "Carved Chair", "The later scan did not settle whether NPCs can walk to Carved Chair in Dengeir's Hall. Carved Chair could not be read.")]
    [InlineData(false, "none", "The later scan did not settle whether NPCs can walk to an object from Chairs.esp in a room from Chairs.esp. HallChair03 could not be read.")]
    [InlineData(false, "editor id", "The later scan did not settle whether NPCs can walk to HallChair03 in a room from Chairs.esp. HallChair03 could not be read.")]
    public void A_recheck_calls_an_object_by_the_best_name_either_scan_knows(bool namedBefore, string later, string said)
    {
        var before = AccessJoin.Join(Receipt(Npcs().Lost(Chair, R(Hall)).Build()), Receipt(Players().Build()), [], namedBefore ? AccessWordsTests.Names : null);
        var names = later == "none" ? null : new AccessNames(new Dictionary<string, AccessNamed>
            { [Chair.Target] = later switch { "listed without a name" => new(null, null), "editor id" => new(null, "HallChair03"), _ => new(later, "HallChair03") } });
        var own = Assert.Single(before.Rows) with { Status = new RowStatus(CauseStatus.NotMeasured, UseStatus.NotMeasured, "HallChair03 (000A01:Chairs.esp) could not be read.") };
        Assert.Equal(said, Assert.Single(AccessRecheck.Of(before, Npcs().Accessible(Bench).Build([own]), null, names).Members).Words);
    }

    [Fact]
    public void A_later_result_that_spells_the_plugin_in_other_case_answers_the_same_row()
    {
        // the later result spells the plugin in capitals and finds the chair clear
        var later = Npcs().Accessible(new AccessUse(AccessCheckKind.NpcAccess, "sit", "000A01:CHAIRS.ESP", AccessActors.NpcsInRoom)).Build();
        var before = AccessJoin.Join(Receipt(Npcs().Lost(Npc("000A01"), R(Box)).Build()), Receipt(Players().Build()), []);
        Assert.Equal(new RowStatus(CauseStatus.Cleared, UseStatus.WorksAgain), Assert.Single(AccessRecheck.Of(before, later, Players().Build()).Rows).Value);
    }
}
