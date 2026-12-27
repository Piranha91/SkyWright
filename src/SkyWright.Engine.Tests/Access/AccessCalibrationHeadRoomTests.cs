using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>The head room asked by the NPC's own height (turn 15 item 4): no rule between bodies.</summary>
public partial class AccessCalibrationTests
{
    [Fact]
    public void An_NPC_of_a_height_not_measured_reads_open_and_names_the_nearest_measured_bodies()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        AccessHeadRoomReading For(AccessActorScope? body) => cal.HeadRoomFor(new AccessScopeClaim(body, Pace: AccessPace.Walk));
        foreach (var body in new[] { LadderNpc, OwnHeight13, PlacedScale13, OwnHeight09 })
        {
            var r = For(body);
            Assert.Equal((new AccessBand(128, false, body == LadderNpc ? 131 : 136, true), true, (string?)null, 0, 0), (r.Verdict.Band, r.BodyMeasured, r.Open, r.NearestShorter.Count, r.NearestTaller.Count));
        }
        // between, below and above the measured heights, also between two that agree: open, with the nearest named
        foreach (var (own, shorter, taller) in new (float, AccessActorScope[], AccessActorScope[])[]
                 {
                     (0.95f, [Read("BrF")], [WoodElfRead]), (0.96f, [WoodElfRead], [Read("ImM"), Read("BrM"), Read("DeF")]), (1.03f, [LadderNpc, Read("NoF")], [HighElfRead]), (1.1f, [PlacedLargerRead], [OwnHeight13, PlacedScale13]), (0.5f, [], [OwnHeight09]), (1.5f, [OwnHeight13, PlacedScale13], []),
                 })
        {
            var r = For(LadderNpc with { OwnHeight = own });
            Assert.Equal((NoEnd, false), (r.Verdict.Band, r.BodyMeasured));
            Assert.Equal(shorter, r.NearestShorter);
            Assert.Equal(taller, r.NearestTaller);
            Assert.Contains("no body of this height was measured", r.Open, StringComparison.Ordinal);
            Assert.Equal((r.Open, r.Open), (r.Verdict.GenerousHeldOpen, r.Verdict.StrictHeldOpen));
            Assert.DoesNotContain("npc.head-room", r.Open, StringComparison.Ordinal);
        }
        Assert.EndsWith("The nearest shorter: none. The nearest taller: an adult male of NordRace, race height 1.03, own height setting 0.9 and placed scale 1, so load-time scale 0.927, under a flat underside, walking.",
                        For(LadderNpc with { OwnHeight = 0.5f }).Open, StringComparison.Ordinal);
        // the same height from other factors is another body
        var other = For(LadderNpc with { RaceHeight = 1.339f });
        Assert.Equal(NoEnd, other.Verdict.Band);
        Assert.Contains("was measured only on a body built up another way", other.Open, StringComparison.Ordinal);
        // no body stated, a child, a running NPC: open for the scope's own reason, and no adult walker is offered as near
        foreach (var body in new[] { null, LadderNpc with { Body = AccessNpcBodyKind.Child }, LadderNpc with { Gait = AccessGait.Run } })
        {
            var r = For(body);
            Assert.Equal((NoEnd, false, 0, 0), (r.Verdict.Band, r.BodyMeasured, r.NearestShorter.Count, r.NearestTaller.Count));
            Assert.Equal(cal.ForScope(AccessBehaviours.NpcHeadRoom, new AccessScopeClaim(body, Pace: AccessPace.Walk)).StrictHeldOpen, r.Open);
        }
    }

    static AccessActorScope Of(float height, uint race, string kin, AccessNpcSex sex) => LadderNpc with { RaceHeight = height, Race = RaceOf(race), RaceName = kin, Sex = sex };

    /// <summary>A body the series added, as the file states it: the scale the game loaded is its race height.</summary>
    static AccessActorScope Read(string lane) => Series.Single(b => b.Lane == lane).Body is var b ? b with { LoadedScale = b.RaceHeight } : throw new ArgumentException(lane);

    /// <summary>lab/phaseD/SERIES-RESULT.md, counted attempts: stopped at 128, walked under 131, walked under 136 (0: not tried).</summary>
    static (AccessActorScope Body, string Lane, int At128, int At131, int At136)[] Series =>
    [
        (Of(1.03f, 0x013746, "NordRace", AccessNpcSex.Male), "NoM", 7, 7, 9), (Of(1.03f, 0x013746, "NordRace", AccessNpcSex.Female), "NoF", 8, 8, 8),
        (Of(1f, 0x013744, "ImperialRace", AccessNpcSex.Male), "ImM", 9, 0, 10), (Of(1f, 0x013741, "BretonRace", AccessNpcSex.Male), "BrM", 0, 0, 10),
        (Of(0.95f, 0x013741, "BretonRace", AccessNpcSex.Female), "BrF", 0, 0, 7), (Of(1f, 0x013742, "DarkElfRace", AccessNpcSex.Female), "DeF", 0, 0, 9),
        (Of(1.01f, 0x013740, "ArgonianRace", AccessNpcSex.Male), "ArM", 0, 0, 8), (Of(0.98f, 0x013749, "WoodElfRace", AccessNpcSex.Male), "WeM", 10, 0, 8),
        (Of(1.08f, 0x013743, "HighElfRace", AccessNpcSex.Male), "HeM", 10, 0, 9),
    ];

    [Fact]
    public void Each_body_of_the_head_room_series_has_its_own_ends_and_no_other()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath); const string id = AccessBehaviours.NpcHeadRoom;
        foreach (var (body, lane, at128, at131, at136) in Series)
        {
            var claim = new AccessScopeClaim(body, Pace: AccessPace.Walk);
            float strict = at131 > 0 ? 131 : 136;
            Assert.Equal((lane, new AccessBand(at128 > 0 ? 128 : null, false, strict, true)), (lane, cal.ForScope(id, claim).Band));
            AccessWalkAnswer At(float u) => cal.WalkFor(id, claim with { Value = u }).Walk;
            var under = at128 > 0 ? AccessWalkAnswer.Blocked : AccessWalkAnswer.Open;
            Assert.Equal((lane, under, under, AccessWalkAnswer.Open, AccessWalkAnswer.Open, AccessWalkAnswer.Clear, AccessWalkAnswer.Clear),
                         (lane, At(100), At(128), At(128.1f), At(strict - 0.1f), At(strict), At(5000)));
            // the lanes: how many attempts over how many games, one outcome, and what was not tried has no count
            foreach (var (u, n) in new[] { (128, at128), (131, at131), (136, at136) })
            {
                var c = cal.Entry(id).Counts.SingleOrDefault(k => k.Lane == $"H1{lane}{u}");
                Assert.Equal((lane, u, n), (lane, u, c?.Denominator ?? 0));
                if (c is null) continue;
                Assert.Equal((u == 128 ? 0 : n, true, true, 54.103f), (c.Numerator, c.Scored, c.Actor!.Matches(body), c.Depth));
                Assert.True(c.Games.Count >= 4 && c.At.Single() == u, c.Class);
            }
        }
        Assert.Equal(137, cal.Entry(id).Counts.Where(k => k.Lane?.StartsWith("H1", StringComparison.Ordinal) == true).Sum(k => k.Denominator));
        // nothing for the same bodies at another placed scale or own height, for the sex or the race that was not tried
        foreach (var (body, _, _, _, _) in Series)
            foreach (var other in new[] { body with { PlacedScale = 1.05f }, body with { OwnHeight = 1.05f }, body with { Race = RaceOf(0x013748) }, body with { Body = AccessNpcBodyKind.Child } })
                Assert.Equal(NoEnd, cal.ForScope(id, new AccessScopeClaim(other, Pace: AccessPace.Walk)).Band);
        foreach (var (race, kin, sex) in new[] { (0x013744u, "ImperialRace", AccessNpcSex.Female), (0x013742u, "DarkElfRace", AccessNpcSex.Male), (0x013740u, "ArgonianRace", AccessNpcSex.Female) })
            Assert.Equal(NoEnd, cal.ForScope(id, new AccessScopeClaim(Of(1f, race, kin, sex), Pace: AccessPace.Walk)).Band);
    }

    /// <summary>TEST DATA: the standard body and one of own height 1.3, which has 4 of 4 at 136 u and 0 of 4 at 128 u, a strict end of its own
    /// (<paramref name="strict"/>, inclusive) and the counts <paramref name="extra"/>; every count at a walk.</summary>
    static string WithOwnStrict(System.Text.Json.Nodes.JsonNode? strict, params (float At, int N, int D, (string, int)[] Games)[] extra)
    {
        (string, int)[] two = [("V4H1", 2), ("V4H2", 2)];
        var doc = System.Text.Json.Nodes.JsonNode.Parse(HeadRoomListing([LadderNpc, OwnHeight13],
            [(OwnHeight13, 136f, 4, 4, two), (OwnHeight13, 128f, 0, 4, two), .. extra.Select(x => ((AccessActorScope?)OwnHeight13, x.At, x.N, x.D, x.Games))]))!;
        var row = doc["behaviours"]!.AsArray().Select(n => n!.AsObject()).Single(o => (string?)o["id"] == AccessBehaviours.NpcHeadRoom);
        foreach (var c in row["counts"]!.AsArray()) c!["pace"] = "walk";
        var body = row["appliesTo"]!["actor"]![1]!.AsObject();
        body["strict"] = strict; body["strictInclusive"] = true;
        return doc.ToJsonString();
    }

    [Fact]
    public void A_body_may_have_a_strict_end_of_its_own_that_no_other_body_reads()
    {
        (string, int)[] two = [("V4H1", 2), ("V4H2", 2)];
        var cal = ReadOrFail(WithOwnStrict(131, (131, 4, 4, two)));
        AccessBand Band(AccessActorScope b) => cal.ForScope(AccessBehaviours.NpcHeadRoom, new AccessScopeClaim(b, Pace: AccessPace.Walk)).Band;
        AccessWalkAnswer At(AccessActorScope b, float u) => cal.WalkFor(AccessBehaviours.NpcHeadRoom, new AccessScopeClaim(b, Pace: AccessPace.Walk, Value: u)).Walk;
        Assert.Equal(new AccessBand(128, false, 131, true), Band(OwnHeight13));
        Assert.Equal(new AccessBand(128, false, 136, true), Band(LadderNpc));
        Assert.Equal(new AccessBand(128, false, 136, true), cal.Entry(AccessBehaviours.NpcHeadRoom).Band);
        Assert.Equal([AccessWalkAnswer.Blocked, AccessWalkAnswer.Open, AccessWalkAnswer.Clear, AccessWalkAnswer.Clear], new[] { 128, 130.9f, 131, 136 }.Select(u => At(OwnHeight13, u)));
        Assert.Equal([AccessWalkAnswer.Blocked, AccessWalkAnswer.Open, AccessWalkAnswer.Open, AccessWalkAnswer.Clear], new[] { 128, 131, 135.9f, 136 }.Select(u => At(LadderNpc, u)));
        // at another pace the end is open for this body like any other
        Assert.Null(cal.ForScope(AccessBehaviours.NpcHeadRoom, new AccessScopeClaim(OwnHeight13, Pace: AccessPace.Run)).Band.Strict);
        // two NPCs of one use: the end that holds for both, whichever is named first
        AccessUseActor Of(AccessActorScope b) => new(Mutagen.Bethesda.Plugins.FormKey.Null, "guest", b.RaceHeight, b.OwnHeight, b.PlacedScale, AccessActorTie.Named) { Race = b.Race, Sex = b.Sex };
        foreach (var (who, strict) in new (AccessActorScope[], float)[] { ([OwnHeight13], 131), ([LadderNpc], 136), ([OwnHeight13, LadderNpc], 136), ([LadderNpc, OwnHeight13], 136) })
            Assert.Equal(new AccessBand(128, false, strict, true), AccessNpcBody.HeadRoomSpeaksFor(cal, who.Select(Of).ToList()).Band.Band);
        // no end stated: the row's own
        Assert.Equal(new AccessBand(128, false, 136, true), ReadOrFail(WithOwnStrict(null, (131, 4, 4, two))).ForScope(AccessBehaviours.NpcHeadRoom, new AccessScopeClaim(OwnHeight13, Pace: AccessPace.Walk)).Band);
    }

    [Fact]
    public void A_strict_end_of_a_bodys_own_that_its_counts_do_not_carry_is_refused()
    {
        (string, int)[] two = [("V4H1", 2), ("V4H2", 2)];
        const string who = "an adult male of NordRace, race height 1.03, own height setting 1.3 and placed scale 1, so load-time scale 1.339, under a flat underside, walking";
        string own = $"'npc.head-room' states a strict end 131 of its own for one NPC body ({who}), and ";
        // no count at the value; too few attempts; one game; another body's count lends nothing (the standard body has 8 of 8 at 136)
        string none = own + "that body's counts do not settle it by the lab's rule: at least four attempts across at least two games at that value, every one passed";
        Assert.Equal(Because(none), Refused(WithOwnStrict(131)));
        Assert.Equal(Because(none), Refused(WithOwnStrict(131, (131, 3, 3, [("V4H1", 2), ("V4H2", 1)]))));
        Assert.Equal(Because(none), Refused(WithOwnStrict(131, (131, 4, 4, [("V4H1", 4)]))));
        Assert.Equal(Because(none), Refused(WithOwnStrict(131, (132, 4, 4, two))));
        // a failed attempt of the same body at that value or above it
        string failed = own + "a scored attempt of that body failed at that value or at an easier one";
        Assert.Equal(Because(failed), Refused(WithOwnStrict(131, (131, 4, 4, two), (131, 3, 4, two))));
        Assert.Equal(Because(failed), Refused(WithOwnStrict(131, (131, 4, 4, two), (134, 1, 2, [("V4H1", 2)]))));
        // an end that says nothing the row's own ends do not say, or stands beyond the end every attempt failed at
        string outside = "of its own for one NPC body (" + who + "), and it does not lie between the row's two ends";
        foreach (float at in new[] { 128f, 120, 136, 144 })
            Assert.Equal(Because($"'npc.head-room' states a strict end {at} {outside}"), Refused(WithOwnStrict(at, (at, 4, 4, two))));
        Assert.Equal(Because("the strict end of 'npc.head-room' is not a number"), Refused(WithOwnStrict("131")));
    }
}
