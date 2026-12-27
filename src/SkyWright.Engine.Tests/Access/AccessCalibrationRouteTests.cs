using System.Text.Json.Nodes;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>Games R1 and R2 (turn 18): what a walking NPC does where a way round exists, at two low boxes and under a mesh beam, each
/// lane its own count for exactly what was built.</summary>
public partial class AccessCalibrationTests
{
    [Fact]
    public void A_way_round_is_answered_for_each_layout_as_built_and_for_no_other()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.NpcWallFreeEnds;
        // lane, its layout, how many walked round, the depth of the solid, whether the game's move landed past it
        (string Lane, string Layout, int Round, float? Depth, bool? Past)[] lanes =
        [
            ("RW128", AccessScopeConditions.WayBox128Free576, 0, 90, false),
            ("RW256", AccessScopeConditions.WayBox256Free512, 0, 90, false),
            ("RW600", AccessScopeConditions.WayBox600Free340, 0, 90, false),
            ("RPost", AccessScopeConditions.WayPostCentred, 0, 48, true),
            ("RPostSide", AccessScopeConditions.WayPostBeside, 4, 48, null),
            ("RWayW", AccessScopeConditions.TwoEqualWaysUsedOneClosed, 0, 32, true),
            ("RWayE", AccessScopeConditions.TwoEqualWaysOtherClosed, 4, 32, null),
            ("RWayLong", AccessScopeConditions.TwoWaysShortClosed, 0, 32, true),
            ("RHole", AccessScopeConditions.HoleAcrossTheWay, 4, null, null),
            ("RHoleBox", AccessScopeConditions.HoleWithBoxAcrossTheWay, 4, 90, null)
        ];
        Assert.Equal("cases", cal.Entry(id).Status);
        Assert.Equal(lanes.Select(l => l.Lane), cal.Entry(id).Counts.Where(c => c.Lane is not null).Select(c => c.Lane!));
        foreach (var l in lanes)
        {
            var c = Lane(cal, id, l.Lane);
            Assert.Equal((l.Round, 4, 4, l.Depth, true, (string?)null), (c.Numerator, c.Denominator, c.Attempts.Count, c.Depth, c.Scored, c.HeldOpen));
            Assert.Equal([("R1", 2), ("R2", 2)], c.Games.Select(g => (g.Game, g.Trials)));
            Assert.Equal([l.Layout, StdWalker], c.Conditions);
            // every solid was an invisible collision box, and the condition says so
            if (l.Depth is not null) Assert.Contains("an invisible collision box with no collision layer, ", l.Layout, StringComparison.Ordinal);
            var r = cal.WalkFor(id, new AccessScopeClaim(Holds: Holding(l.Layout, StdWalker)));
            Assert.Equal((l.Round == 0 ? AccessWalkAnswer.Blocked : AccessWalkAnswer.Clear, (string?)null), (r.Walk, r.Open));
            Assert.Equal([c], r.Counts);
            // held, then moved by the game: blocked, and the move is told beside it
            var after = Assert.Single(cal.AfterWalk(r));
            Assert.Equal((4, l.Past == true ? 4 : 0, l.Past == false ? 4 : 0, 4, 2), (after.Attempts, after.MovedPastAfterHold, after.LandedInside, after.Sat, after.Games));
            // without the body, or with the body alone, nothing is answered
            Assert.Equal(AccessWalkAnswer.Open, cal.WalkFor(id, new AccessScopeClaim(Holds: Holding(l.Layout))).Walk);
        }
        foreach (var holds in new[] { NoConditions, Holding(StdWalker), Holding(AccessScopeConditions.FullWidthMeshWall, StdWalker), Holding(AccessScopeConditions.FullWidthBoxNoLayer, StdWalker) })
        {
            var r = cal.WalkFor(id, new AccessScopeClaim(Holds: holds));
            Assert.Equal((AccessWalkAnswer.Open, 0), (r.Walk, r.Counts.Count));
            Assert.Contains("that was not stated for this use, so it is open here", r.Open!.Replace("none of these was stated", "that was not stated", StringComparison.Ordinal), StringComparison.Ordinal);
        }
        // one layout lends another nothing: stated together, a blocked and a clear one leave the use open
        Assert.Equal(AccessWalkAnswer.Open, cal.WalkFor(id, new AccessScopeClaim(Holds: Holding(AccessScopeConditions.WayPostCentred, AccessScopeConditions.WayPostBeside, StdWalker))).Walk);
        // the game R1 alone settles nothing any more, because no count rests on it alone
        Assert.DoesNotContain(cal.Entries.Values.SelectMany(e => e.Counts), c => c.HeldOpen is { } why && why.StartsWith("One game only", StringComparison.Ordinal));
        string known = cal.Entry(id).Known;
        foreach (var says in new[] { "met by a walking NPC does not show by itself that its walk is blocked", "Whether it could not find the longer way or preferred the shorter one is not known", "No object with a mesh was tried in these lanes",
                                     "No game has placed a solid on the spot where the NPC enters its seat" })
            Assert.Contains(says, known, StringComparison.Ordinal);
    }

    [Fact]
    public void An_attempt_of_the_route_games_keeps_the_numbers_the_lab_recorded()
    {
        var a = Lane(AccessCalibration.ReadFile(ShippedPath), AccessBehaviours.NpcWallFreeEnds, "RW128").Attempts[0];
        Assert.Equal(("R1", "1", 2, AccessAttemptWalk.Blocked, (float?)82.497f, (float?)14.641f, (float?)59.08594f, (int?)0, (float?)30.963f),
                     (a.Game, a.Round, a.Guest, a.Walk, a.ApproachSpeed, a.ContactToMove, a.FarthestFromFace, a.SkippedInWatch, a.SatAt));
        Assert.Equal(new AccessGameStep(21.658f, 100.781f, 16, -0.01f, -23.25f, 77.531f, false, false), Assert.Single(a.Moves));
    }

    [Fact]
    public void A_low_box_stops_the_walk_or_is_walked_over_as_built_and_no_height_limit_follows()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.NpcWallOnWalkingGround;
        AccessWalkReading For(params string[] holds) => cal.WalkFor(id, new AccessScopeClaim(Holds: Holding(holds)));
        AccessCount high = Lane(cal, id, "RLow48"), low = Lane(cal, id, "RLow20");
        Assert.Equal((4, 4, 0, 4), (high.Numerator, high.Denominator, low.Numerator, low.Denominator));
        Assert.Equal((AccessWalkAnswer.Blocked, AccessWalkAnswer.Clear), (For(AccessScopeConditions.LowBox48High128Deep, StdWalker).Walk, For(AccessScopeConditions.LowBox20High100Deep, StdWalker).Walk));
        // the game's move landed in the box at floor height, and the NPC then sat
        Assert.Equal((0, 4, 4), Assert.Single(cal.AfterWalk(For(AccessScopeConditions.LowBox48High128Deep, StdWalker))) is var a ? (a.MovedPastAfterHold, a.LandedInside, a.Sat) : default);
        // both height and depth differ between the two: no count of the row gives a height, no depth across the way is read from them, and it says so
        Assert.All(new[] { high, low }, c => Assert.Equal((0, (float?)null), (c.At.Count, c.Depth)));
        Assert.Equal(AccessGameMoveSeen.NotTested, cal.GameMove.ForDepth(128));
        Assert.Contains("differ in depth as well as in height, so no height limit follows", cal.Entry(id).Known, StringComparison.Ordinal);
        Assert.Equal(AccessWalkAnswer.Open, For(StdWalker).Walk);
        // the controls join the lanes they repeat
        Assert.Equal((6, 6, 0, 6), (Lane(cal, id, "RBox").Numerator, Lane(cal, id, "RBox").Denominator, Lane(cal, id, "ROpen").Numerator, Lane(cal, id, "ROpen").Denominator));
        Assert.Equal((AccessWalkAnswer.Blocked, AccessWalkAnswer.Clear), (For(AccessScopeConditions.FullWidthBoxNoLayer, StdWalker).Walk, For(AccessScopeConditions.NothingAcrossTheWay, StdWalker).Walk));
    }

    /// <summary>TEST DATA: the standard record placed at a scale whose loaded value is stated beside it, with four attempts at each end.</summary>
    static AccessCalibration WithLoadedScale(float placed, float loaded)
    {
        var body = LadderNpc with { PlacedScale = placed };
        (string, int)[] two = [("R1", 2), ("R2", 2)];
        var doc = JsonNode.Parse(HeadRoomListing([LadderNpc, body], (body, 136f, 4, 4, two), (body, 128f, 0, 4, two)))!;
        var row = doc["behaviours"]!.AsArray().Select(n => n!.AsObject()).Single(o => (string?)o["id"] == AccessBehaviours.NpcHeadRoom);
        row["appliesTo"]!["actor"]![1]!["loadedScale"] = loaded;
        return ReadOrFail(doc.ToJsonString());
    }

    [Fact]
    public void The_scale_the_game_loaded_stands_beside_the_plugin_numbers_and_joins_no_two_bodies()
    {
        var cal = WithLoadedScale(1.0485f, 1.0815f);
        AccessHeadRoomReading For(float placed) => cal.HeadRoomFor(new AccessScopeClaim(LadderNpc with { PlacedScale = placed }, Pace: AccessPace.Walk));
        var body = cal.Entry(AccessBehaviours.NpcHeadRoom).AppliesTo!.Actors[1];
        Assert.Equal((1.0485f, 1.0815f), (body.PlacedScale, body.LoadedScale));
        Assert.Equal(1.079955f, body.LoadScale, 1e-6f);
        Assert.True(For(1.0485f).BodyMeasured);
        // the plugin holds 1.0485 as 1.04849994, which is the same placement
        Assert.True(For(BitConverter.UInt32BitsToSingle(0x3f86353f)).BodyMeasured);
        // a placement that only rounds to it, and one that would give the loaded scale by the numbers, are other bodies and get no end
        foreach (float other in new[] { 1.048f, 1.049f, 1.05f })
        {
            var r = For(other);
            Assert.Equal((NoEnd, false), (r.Verdict.Band, r.BodyMeasured));
            Assert.EndsWith(".", r.Open, StringComparison.Ordinal);
        }
        Assert.Contains("its height, load-time scale 1.0815, was measured only on a body built up another way (an adult male of NordRace, race height 1.03, own height setting 1 and placed scale 1.0485, so load-time scale 1.07996 by these numbers and 1.0815 as the game loaded it, under a flat underside, walking), and one body lends another nothing.",
                        For(1.05f).Open, StringComparison.Ordinal);
        Assert.Contains("no body of this height was measured", For(1.049f).Open, StringComparison.Ordinal);
        Assert.Contains("does not state its actor's loadedScale as a positive number", Assert.ThrowsAny<Exception>(() => WithLoadedScale(1.0485f, 0)).Message, StringComparison.Ordinal);
    }

    static AccessActorScope WoodElf => LadderNpc with { RaceHeight = 0.98f, Race = RaceOf(0x013749), RaceName = "WoodElfRace" };
    static AccessActorScope HighElf => LadderNpc with { RaceHeight = 1.08f, Race = RaceOf(0x013743), RaceName = "HighElfRace" };
    static AccessActorScope PlacedLarger => LadderNpc with { PlacedScale = 1.0485f };
    // the same bodies as the row lists them, with the scale the game loaded
    static AccessActorScope WoodElfRead => WoodElf with { LoadedScale = 0.98f };
    static AccessActorScope HighElfRead => HighElf with { LoadedScale = 1.08f };
    static AccessActorScope PlacedLargerRead => PlacedLarger with { LoadedScale = 1.081499934f };

    [Fact]
    public void A_measured_body_is_answered_at_any_clearance_from_its_own_attempts()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.NpcHeadRoom;
        AccessWalkReading At(AccessActorScope body, float u) => cal.WalkFor(id, new AccessScopeClaim(body, Pace: AccessPace.Walk, Value: u));
        foreach (var (body, low, high) in new[] { (LadderNpc, "RNo128", "RNo136"), (WoodElf, "RSh128", "RSh136"), (HighElf, "RTa128", "RTa136") })
        {
            foreach (float u in new[] { 1f, 60, 100, 127.9f, 128 }) Assert.True(At(body, u).Walk == AccessWalkAnswer.Blocked, $"{low} at {u} u reads as {At(body, u).Walk}");
            foreach (float u in new[] { 136f, 137, 200, 886, 5000 }) Assert.True(At(body, u).Walk == AccessWalkAnswer.Clear, $"{high} at {u} u reads as {At(body, u).Walk}");
            // the head-room series settled 131 u for the Nord man
            float strict = body == LadderNpc ? 131 : 136;
            foreach (float u in new[] { 128.1f, 130, strict - 0.1f })
            {
                Assert.Equal(AccessWalkAnswer.Open, At(body, u).Walk);
                Assert.EndsWith("it lies between the values its trials settled.", At(body, u).Open, StringComparison.Ordinal);
            }
            Assert.Contains(Lane(cal, id, low), At(body, 128).Counts); Assert.Contains(Lane(cal, id, high), At(body, 136).Counts);
            Assert.Equal((0, 4, 4, 4), (Lane(cal, id, low).Numerator, Lane(cal, id, low).Denominator, Lane(cal, id, high).Numerator, Lane(cal, id, high).Denominator));
            Assert.All(Lane(cal, id, low).Attempts, a => Assert.True(a is { Walk: AccessAttemptWalk.Blocked, SatAt: not null } && Assert.Single(a.Moves).Past));
            Assert.Equal((new AccessBand(128, false, strict, true), true), cal.HeadRoomFor(new AccessScopeClaim(body, Pace: AccessPace.Walk)) is var r ? (r.Verdict.Band, r.BodyMeasured) : default);
        }
        // the Nord placed larger has one lane: 136 u is enough for it, and nothing says where it is stopped
        foreach (float u in new[] { 136f, 137, 886 }) Assert.Equal(AccessWalkAnswer.Clear, At(PlacedLarger, u).Walk);
        foreach (float u in new[] { 1f, 100, 128, 132, 135.9f }) Assert.Equal(AccessWalkAnswer.Open, At(PlacedLarger, u).Walk);
        Assert.Contains("no count of this lab's games holds attempts at that value alone", cal.HeadRoomFor(new AccessScopeClaim(PlacedLarger, Pace: AccessPace.Walk)).Verdict.GenerousHeldOpen, StringComparison.Ordinal);
        // another placement, race or clearance without the body gets nothing from these
        foreach (var other in new[] { PlacedLarger with { PlacedScale = 1.05f }, PlacedLarger with { PlacedScale = 1.049f }, HighElf with { RaceHeight = 1.0815f }, HighElf with { PlacedScale = 1.0485f }, WoodElf with { OwnHeight = 1.05f } })
            foreach (float u in new[] { 100f, 128, 136, 886 }) Assert.Equal((AccessWalkAnswer.Open, 0), (At(other, u).Walk, At(other, u).Counts.Count));
    }

    [Fact]
    public void The_three_bodies_keep_the_scale_the_game_loaded_and_the_short_count_says_both_numbers()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        var e = cal.Entry(AccessBehaviours.NpcHeadRoom);
        Assert.Equal([WoodElfRead, HighElfRead, PlacedLargerRead], e.AppliesTo!.Actors.Skip(4).Take(3));
        var wood = Lane(cal, e.Id, "RSh128");
        foreach (var says in new[] { wood.Class, e.Known })
            Assert.Contains("4 attempts; 3 if every attempt with a skipped frame number is left out", says, StringComparison.Ordinal);
        Assert.Equal((1, 1), (wood.Attempts.Count(a => a.SkippedInWatch > 0), wood.Attempts.Sum(a => a.SkippedInWatch)));
        foreach (var says in new[] { "17518", "18 ms and 0.013 u", "a reading of the numbers and not a measurement", "Guests placed at 1.0485 and 1.05", "1.04849994" })
            Assert.Contains(says, e.Known, StringComparison.Ordinal);
        Assert.All(new[] { "RSh128", "RSh136", "RNo128", "RNo136", "RTa128", "RTa136", "RNs136" }, l => Assert.StartsWith("a static mesh beam", Lane(cal, e.Id, l).Scope!.Target, StringComparison.Ordinal));
    }

    [Fact]
    public void Equal_numbers_on_the_other_sex_or_another_race_are_no_measured_body()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.NpcHeadRoom;
        void Open(AccessActorScope body, string reason)
        {
            var claim = new AccessScopeClaim(body, Pace: AccessPace.Walk);
            var v = cal.ForScope(id, claim);
            Assert.True(NoEnd == v.Band, $"{body} reads as {v.Band}");
            var r = cal.HeadRoomFor(claim);
            Assert.Equal((NoEnd, false), (r.Verdict.Band, r.BodyMeasured));
            foreach (var why in new[] { v.StrictHeldOpen, v.GenerousHeldOpen, r.Open }) Assert.Contains(reason, why, StringComparison.Ordinal);
            foreach (float u in new[] { 100f, 128, 136, 886 })
                Assert.Equal((AccessWalkAnswer.Open, 0), cal.WalkFor(id, claim with { Value = u }) is var w ? (w.Walk, w.Counts.Count) : default);
        }
        var measured = cal.Entry(id).AppliesTo!.Actors;
        // seven men of the earlier games and the six bodies the head-room series added
        Assert.Equal(13, measured.Count);
        Assert.Equal(["BretonRace", "DarkElfRace", "NordRace"], measured.Where(m => m.Sex == AccessNpcSex.Female).Select(m => m.RaceName!).Order(StringComparer.Ordinal));
        foreach (var m in measured)
        {
            Assert.True(cal.HeadRoomFor(new AccessScopeClaim(m, Pace: AccessPace.Walk)).BodyMeasured, $"{m} is not read as measured");
            var other = m with { Sex = m.Sex == AccessNpcSex.Male ? AccessNpcSex.Female : AccessNpcSex.Male };
            if (!measured.Any(x => x.Matches(other))) Open(other, $"this body was not measured: the lab measured the {(m.Sex == AccessNpcSex.Male ? "male" : "female")} of this race");
            // the Redguards were not tried
            Open(m with { Race = RaceOf(0x013748), RaceName = null }, "this body was not measured: the lab measured these numbers on "
                 + string.Join(" and ", measured.Where(x => (x.RaceHeight, x.OwnHeight, x.PlacedScale) == (m.RaceHeight, m.OwnHeight, m.PlacedScale)).Select(x => x.RaceName).Distinct()) + " only");
        }
        // the 22 uses of the reviewer's note: a High Elf man and a High Elf woman with equal numbers
        Assert.Equal(136f, cal.ForScope(id, new AccessScopeClaim(HighElf, Pace: AccessPace.Walk)).Band.Strict);
        Open(HighElf with { Sex = AccessNpcSex.Female }, "this body was not measured: the lab measured the male of this race");
        // the same race number in another plugin is another race
        Open(HighElf with { Race = new Mutagen.Bethesda.Plugins.FormKey(Mutagen.Bethesda.Plugins.ModKey.FromNameAndExtension("Races.esp"), 0x013743) }, "the lab measured these numbers on HighElfRace only");
        // the opening's row names its body the same way
        var gap = cal.Entry(AccessBehaviours.NpcCorridorGap).AppliesTo!;
        Assert.Equal((AccessNpcSex.Male, NordRace), (gap.Actors.Single().Sex, gap.Actors.Single().Race));
        var through = new AccessScopeClaim(LadderNpc, Holds: gap.Conditions.ToHashSet(), Pace: AccessPace.Walk);
        Assert.Equal(48f, cal.ForScope(AccessBehaviours.NpcCorridorGap, through).Band.Strict);
        Assert.Null(cal.ForScope(AccessBehaviours.NpcCorridorGap, through with { Actor = LadderNpc with { Sex = AccessNpcSex.Female } }).Band.Strict);
        foreach (var row in new[] { cal.Entry(id), cal.Entry(AccessBehaviours.NpcCorridorGap) })
            Assert.Contains(row.Id == id ? "Every NPC tried in these games was a man" : "Every NPC tried was a man", row.Known, StringComparison.Ordinal);
    }

    [Fact]
    public void A_claim_or_a_saved_key_without_race_or_sex_matches_no_measured_body()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.NpcHeadRoom;
        foreach (var (body, words) in new[] { (LadderNpc with { Race = null }, "this NPC's race was not stated"), (LadderNpc with { Sex = null }, "this NPC's sex was not stated"),
                                              (LadderNpc with { Race = null, Sex = null }, "this NPC's race and sex were not stated") })
        {
            var claim = new AccessScopeClaim(body, Pace: AccessPace.Walk);
            var v = cal.ForScope(id, claim);
            Assert.True(NoEnd == v.Band, $"{words}: reads as {v.Band}");
            Assert.Contains(words, v.StrictHeldOpen, StringComparison.Ordinal);
            Assert.Contains(words, cal.HeadRoomFor(claim).Open, StringComparison.Ordinal);
            Assert.False(cal.HeadRoomFor(claim).BodyMeasured);
            Assert.False(body.Matches(body));
            Assert.False(LadderNpc.Matches(body)); Assert.False(body.Matches(LadderNpc));
        }
        // a saved line keeps the race and the sex; one saved without them gives a body that matches nothing
        foreach (var m in cal.Entry(id).AppliesTo!.Actors)
        {
            Assert.True(m.Matches(AccessActorScope.FromKey(m.Key)!), m.Key);
            Assert.NotEqual(m.Key, (m with { Sex = m.Sex == AccessNpcSex.Male ? AccessNpcSex.Female : AccessNpcSex.Male }).Key);
            Assert.NotEqual(m.Key, (m with { Race = RaceOf(0x013748) }).Key);
        }
        const string older = "body=Adult;raceHeight=1.08;ownHeight=1;placedScale=1;underside=Flat;gait=Walk";
        Assert.StartsWith(older + ";", HighElf.Key, StringComparison.Ordinal);
        foreach (var (line, words) in new[] { (older, "race and sex were not stated"), (older + ";sex=Male", "race was not stated"), (older + ";race=013743:Skyrim.esm", "sex was not stated"),
                                              (older + ";race=High Elf;sex=man", "race and sex were not stated") })
        {
            var read = AccessActorScope.FromKey(line)!;
            var r = cal.HeadRoomFor(new AccessScopeClaim(read, Pace: AccessPace.Walk));
            Assert.Equal((NoEnd, false), (r.Verdict.Band, r.BodyMeasured));
            Assert.Contains(words, r.Open, StringComparison.Ordinal);
        }
        Assert.Null(AccessActorScope.FromKey("Adult 1.08/1/1"));
    }

    [Fact]
    public void A_row_that_names_a_body_without_its_race_or_sex_is_refused()
    {
        string Without(string field) => ShippedWith(AccessBehaviours.NpcHeadRoom, o => FirstBody(o["appliesTo"]!["actor"]!).Remove(field));
        Assert.Equal(Because("the behaviour 'npc.head-room' does not state its actor's race as a record, such as 013746:Skyrim.esm"), Refused(Without("race")));
        Assert.Equal(Because("the behaviour 'npc.head-room' does not state its actor's sex"), Refused(Without("sex")));
    }
}
