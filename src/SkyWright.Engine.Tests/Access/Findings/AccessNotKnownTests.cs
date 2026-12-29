using SkyWright.Engine;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>The sentences for what is not known of an NPC's walk: each names the one outcome still open and why, and none calls the
/// way good or tells the modder to do anything.</summary>
public class AccessNotKnownTests
{
    static readonly (string, string) Object = ("object", "Table (000B01:Walls.esp)"), By = ("mod", "Walls.esp"), Chair = ("target", "NobleChair01 (000A01:Chairs.esp)"), Room = ("place", "000C01:Chairs.esp");

    /// <summary>The reason as the joined file shows it.</summary>
    static string Shown(NotAssessedReason why, AccessNames? names = null)
    {
        var npc = Npcs().Use(new AccessUseResult(Npc("000A01"), "000C01:Chairs.esp", new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.WalkingGroundAtUsePoint, why), [], [], [], null, "test", []));
        var j = AccessJoin.Join(Receipt(npc.Build()), new AccessReceipt(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, null, "", "", "", "", ""), [], names ?? AccessWordsTests.Names);
        string text = Assert.Single(j.NotSettledGroups).Words.Text;
        Holds(why.Words); Holds(Assert.Single(j.NotSettledGroups).Words);
        return text;
    }

    static void Holds(AccessSentence s)
    {
        Assert.Null(AccessWording.Problem(s));
        foreach (var praise in new[] { "accessible", "clear", "fine", "safe" }) Assert.DoesNotContain(praise, s.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(@"(?i)\b(you|your|test it|in game)\b", s.Text);
        Assert.Contains("hether ", s.StillOpen);
    }

    [Fact]
    public void Each_reason_names_what_is_open_and_why()
    {
        Assert.Equal("Neither the record nor the model of Noble Chair names a side an NPC approaches from. "
                     + "Whether NPCs reach it depends on where the game sends an NPC to use such an object.",
                     Shown(NotAssessedReason.Of(NotAssessedCode.SeatNamesNoEntrySide, Chair)));
        Assert.Equal("Table from Walls.esp stands 40 units high on the navmesh on the way to Noble Chair, and its top is too deep to step across. "
                     + "Whether an NPC climbs it is not known, because the steps NPCs walked over in SkyWright's test game were all shallow.",
                     Shown(NotAssessedReason.Of(NotAssessedCode.NpcDeepTopUnmeasured, Object, By, ("height", "40"), Chair)));
        Assert.Equal("Table from Walls.esp now stands on the way to Noble Chair, and another way round it remains. "
                     + "Whether an NPC takes the other way is not known, because that depends on whether the game leads NPCs round an object standing on navmesh that is still whole.",
                     Shown(NotAssessedReason.Of(NotAssessedCode.NpcOtherWayUnmeasured, Object, By, Chair)));
        Assert.Equal("No NPC is placed in Dengeir's Hall or comes into it through a load door, and no record names an NPC for Noble Chair. "
                     + "Whether an NPC ever gets to Noble Chair is not known, because that depends on how one gets into Dengeir's Hall, for instance by a script.",
                     Shown(NotAssessedReason.Of(NotAssessedCode.NpcNoStart, Chair, Room)));
        Assert.Equal("Table from Walls.esp is 130 units above the navmesh on the way to Noble Chair, and no NPC of this load order is tied to Noble Chair. "
                     + "Whether an NPC walks under it is not known, because that depends on how tall the NPCs are who come to Noble Chair.",
                     Shown(NotAssessedReason.Of(NotAssessedCode.NpcNoneTiedToUse, Object, By, ("height", "130"), Chair, (NotAssessedReason.ChosenPart, nameof(AccessNpcGround.HeadRoomChoice.OnlyHeadRoom)))));
    }

    [Fact]
    public void Something_no_NPC_is_tied_to_says_so_beside_its_blocked_walk()
    {
        var said = AccessSentences.NoNpcTied("NobleChair01 (000A01:Chairs.esp)");
        Holds(said);
        Assert.Equal("No NPC is tied to NobleChair01 (000A01:Chairs.esp) in the records read. Whether any NPC comes to NobleChair01 (000A01:Chairs.esp) is not known, because no record of this load order says who does.", said.Text);
        var wall = Ref("000B01", "Walls.esp");
        var npc = Npcs().Add(Npc("000A01"), LostAt(AccessStep.WalkingGroundAtUsePoint) with { TiedToNobody = said.Text }, [R(wall)]).Lost(Npc("000A02"), R(wall));
        var j = AccessJoin.Join(Receipt(npc.Build()), new AccessReceipt(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, null, "", "", "", "", ""), [], AccessWordsTests.Names);
        var impacts = Assert.Single(j.Warnings).Impacts;
        Assert.Equal(["No NPC is tied to Noble Chair in the records read. Whether any NPC comes to Noble Chair is not known, because no record of this load order says who does."], impacts[0].Words!.Notes);
        Assert.Equal("NPCs' walk to Noble Chair in Dengeir's Hall is blocked.", impacts[0].Words!.Now);
        Assert.Empty(impacts[1].Words!.Notes);
    }

    // ---- head room for a body the lab did not measure ----

    static AccessActorScope Body(float own, float race = 1, AccessNpcBodyKind kind = AccessNpcBodyKind.Adult, AccessGait gait = AccessGait.Walk) => new(kind, race, own, 1, AccessUnderside.Flat, gait);
    static readonly AccessVerdictBand OpenBand = AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath).HeadRoomFor(new AccessScopeClaim()).Verdict;
    static AccessHeadRoomReading Near(AccessActorScope[] shorter, AccessActorScope[] taller) => new(OpenBand, false, "open", shorter, taller);
    static NotAssessedReason? Head(AccessActorScope body, AccessHeadRoomReading r) =>
        AccessSentences.HeadRoomBodyUnmeasured("Table (000B01:Walls.esp)", "Walls.esp", "130", "NobleChair01 (000A01:Chairs.esp)", "Lydia (000E01:Skyrim.esm)", body, r, AccessNpcGround.HeadRoomChoice.OnlyHeadRoom);

    [Fact]
    public void Head_room_for_a_body_not_measured_names_the_nearest_measured_ones_and_takes_nothing_from_them()
    {
        const string lead = "Table from Walls.esp is 130 units above the navmesh on Lydia's way to Noble Chair. Whether Lydia walks under it is not known, because ";
        const string none = "no NPC of that height was measured in SkyWright's test game; the nearest in height there were ";
        const string height = " (1 is the usual height, race and own height together).";
        string Says(AccessActorScope body, AccessHeadRoomReading r) { var why = Head(body, r)!; Assert.Equal(NotAssessedCode.NpcHeadRoomUnmeasured, why.Code); return Shown(why).Replace(lead, ""); }
        Assert.Equal(none + "a shorter one of 1 and a taller one of 1.08" + height, Says(Body(1.03f), Near([Body(1), Body(0.5f, 2)], [Body(1.08f)])));
        Assert.Equal(none + "a taller one of 1" + height, Says(Body(0.9f), Near([], [Body(1)])));
        Assert.Equal(none + "a shorter one of 1.08" + height, Says(Body(1.2f), Near([Body(1.08f)], [])));
        Assert.Equal("that height, 1.08, was measured in SkyWright's test game only on an NPC of another race height or own height setting.", Says(Body(1.08f), Near([Body(1, 1.08f)], [Body(1, 1.08f)])));
        Assert.Equal("no child was measured in SkyWright's test game.", Says(Body(1, kind: AccessNpcBodyKind.Child), Near([], [])));
        Assert.Equal("no creature was measured in SkyWright's test game.", Says(Body(1, kind: AccessNpcBodyKind.Creature), Near([], [])));
        Assert.Equal("no running NPC was measured in SkyWright's test game.", Says(Body(1, gait: AccessGait.Run), Near([], [])));
        Assert.Null(Head(Body(1), Near([], []) with { BodyMeasured = true }));
    }

    [Fact]
    public void The_nearest_bodies_are_the_shipped_calibrations()
    {
        var cal = AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath);
        var measured = cal.Entry(AccessBehaviours.NpcHeadRoom).AppliesTo!.Actors;
        var tall = measured[0] with { OwnHeight = measured.Max(a => a.LoadScale) + 0.5f, RaceHeight = 1, PlacedScale = 1 };
        var r = cal.HeadRoomFor(new AccessScopeClaim { Actor = tall });
        Assert.False(r.BodyMeasured);
        Assert.NotEmpty(r.NearestShorter);
        string top = r.NearestShorter[0].LoadScale.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains($"the nearest in height there were a shorter one of {top} (", Shown(Head(tall, r)!));
    }
}
