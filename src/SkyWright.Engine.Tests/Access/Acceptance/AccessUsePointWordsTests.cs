using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine.Tests.Access.Findings;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>What stands where an object is used is said of that place, and a place an NPC starts from keeps its own words.</summary>
public class AccessUsePointWordsTests
{
    static readonly Vector3 At = new(205, 133, 0);

    /// <summary>An idle marker in a plain room, what <paramref name="put"/> places round it on a layer the calibration leaves open, and a guest beside it (or where <paramref name="guest"/> says).</summary>
    static (string Line, NotAssessedReason Why, NpcUseEnd End, string Marker, string Room) Marker(string prefix, Action<Scene, FixtureRoom> put, Vector3? guest = null)
    {
        using var s = new Scene(prefix);
        var room = RealShapes.Plain(s, "Room");
        put(s, room);
        var marker = s.L(s.F.Master.Place(room, s.F.IdleMarker("Idle"), At), "idle01"); s.Focus(marker);
        s.L(s.F.Master.Actor(room, s.F.Npc("Guest").Npc, guest ?? new Vector3(330, 60, 0)), "guest");
        var rug = s.F.Plugin("Rug"); s.L(rug.Solid(room, new Vector3(380, 20, 0), new Vector3(8, 8, 8)), "crate");
        var e = Assert.Single(NpcAccessUseEnds.Run(s.Input(Cal.Test, [s.F.Master, rug])).Ends, x => s.InFocus(x.Use.Use.Target) && x.Use.Use.OriginOrPackage is null);
        string line = AccessHeadRoomTests.Line(s, e.Use);
        Assert.True(e.Use.Outcome.Reason is not null, line);
        return (line, e.Use.Outcome.Reason!, e, s.Name(marker), e.Use.Outcome.Reason!.Parts.GetValueOrDefault("start") ?? "");
    }

    static void Post(Scene s, FixtureRoom room) => s.L(s.F.Master.Solid(room, At, new Vector3(24, 24, 100), layer: AccessFixture.Clutter), "post");
    static void Boards(Scene s, FixtureRoom room)
    {
        foreach (var (dx, dy, x, y) in new[] { (25f, 0f, 4f, 54f), (-25f, 0f, 4f, 54f), (0f, 25f, 54f, 4f), (0f, -25f, 54f, 4f) })
            s.L(s.F.Master.Solid(room, At + new Vector3(dx, dy, 0), new Vector3(x, y, 100), layer: AccessFixture.Clutter), "board");
    }

    /// <summary>A plate beside the marker: it reaches into the space of a body there, and the navmesh on its other side is walked to.</summary>
    static void Plate(Scene s, FixtureRoom room) => s.L(s.F.Master.Solid(room, At + new Vector3(27, 0, 0), new Vector3(16, 64, 100), layer: AccessFixture.Clutter), "plate");

    [Fact]
    public void An_object_on_the_place_a_marker_is_used_from_is_said_of_that_place_and_that_the_walk_reaches_it()
    {
        var x = Marker("Upa", Plate);
        Assert.True((x.End.Use.Outcome.Step, x.Why.Code) == (AccessStep.BodyRoomAtEntry, NotAssessedCode.NpcStartObstructed), x.Line);
        string plate = x.Why.Parts["object"], mod = x.Why.Parts["mod"];
        Assert.Equal($"{plate} from {mod} overlaps the space checked for an NPC at {x.Marker}, in {x.Room}; the walk reaches the navmesh there. "
                     + $"Whether an NPC can use {x.Marker} there depends on how the game brings an NPC past {plate}.", x.Why.Sentence);
        // nobody starts there: the search for what stands at an NPC's start finds nothing to look at
        Assert.Empty(x.End.AtStarts);
    }

    /// <summary>A second guest stands inside a post, and the first walks to the plate at the marker: the reason is about the marker, so nothing at a guest's start is given beside it.</summary>
    [Fact]
    public void What_stands_at_another_NPCs_start_is_not_given_beside_a_reason_about_the_use_point()
    {
        var x = Marker("Upj", (s, room) =>
        {
            Plate(s, room);
            var second = new Vector3(60, 60, 0);
            s.L(s.F.Master.Actor(room, s.F.Npc("Second").Npc, second), "second"); s.L(s.F.Master.Solid(room, second, new Vector3(24, 24, 100), layer: AccessFixture.Clutter), "post");
        });
        Assert.True(x.Why.Code == NotAssessedCode.NpcStartObstructed && x.Why.Parts["start"] == x.Room && x.Why.Parts.GetValueOrDefault("at") == "the use, its navmesh reached", x.Line);
        Assert.True(x.End.AtStarts.Count == 0, "given beside it: " + string.Join(", ", x.End.AtStarts.Select(o => $"{o.StartKind} {o.Start} {o.Object}")));
    }

    [Fact]
    public void Where_the_walk_does_not_reach_that_place_it_is_not_said_to()
    {
        var x = Marker("Upb", Post);
        Assert.True((x.End.Use.Outcome.Step, x.Why.Code) == (AccessStep.WalkingGroundAtUsePoint, NotAssessedCode.NpcStartObstructed), x.Line);
        Assert.StartsWith($"{x.Why.Parts["object"]} from {x.Why.Parts["mod"]} overlaps the space checked for an NPC at {x.Marker}, in {x.Room}. Whether an NPC can use", x.Why.Sentence, StringComparison.Ordinal);
        Assert.DoesNotContain("the walk reaches", x.Why.Sentence, StringComparison.Ordinal);
    }

    [Fact]
    public void Of_several_objects_round_the_place_one_is_named_on_one_approach_and_never_said_to_shut_it_off_alone()
    {
        var x = Marker("Upc", Boards);
        Assert.True(x.Why.Code == NotAssessedCode.NpcStartShutOff, x.Line);
        Assert.Equal($"The check found no clear way between where {x.Marker} is used and the walking ground near it, in {x.Room}. {x.Why.Parts["object"]} from {x.Why.Parts["mod"]} gets in the way on one approach. "
                     + $"Whether an NPC gets to {x.Marker} depends on how the game brings an NPC to a place with no clear way onto its navmesh.", x.Why.Sentence);
        Assert.Empty(x.End.AtStarts);
    }

    /// <summary>The same post on the place the guest starts at: today's words, and the search for what stands there.</summary>
    [Fact]
    public void An_NPC_placed_inside_the_object_keeps_the_words_of_a_start()
    {
        var x = Marker("Upd", (s, room) => s.L(s.F.Master.Solid(room, new Vector3(330, 60, 0), new Vector3(24, 24, 100), layer: AccessFixture.Clutter), "post"));
        Assert.True(x.Why.Code == NotAssessedCode.NpcStartObstructed, x.Line);
        Assert.Contains($" starts at {x.Room} with its body reaching into {x.Why.Parts["object"]} from {x.Why.Parts["mod"]}, on navmesh that is still there.", x.Why.Sentence, StringComparison.Ordinal);
        Assert.False(x.Why.Parts.ContainsKey("at")); Assert.Single(x.End.AtStarts);
    }

    /// <summary>A guest off the navmesh: a start, whatever step the use is saved at. The step is no sign of a use point.</summary>
    [Theory]
    [InlineData(AccessStep.Start)] [InlineData(AccessStep.WalkingGroundAtUsePoint)] [InlineData(AccessStep.BodyRoomAtEntry)]
    public void A_start_keeps_its_words_at_whatever_step_it_is_saved(AccessStep step)
    {
        var why = NotAssessedReason.Of(NotAssessedCode.NpcStartOffWalkingGround, ("actor", "Thadgeir (000F01:Up.esp)"), ("start", "Hall"), ("target", "Bench"), ("searched", "at any height"));
        var use = new AccessUseResult(Findings.ResultBuilder.Npc("000A01"), "000C01:Chairs.esp", new AccessOutcome(AccessOutcomeKind.NotAssessed, step, why), [], [], [], null, "test", []);
        const string says = "Thadgeir (000F01:Up.esp) starts at Hall, at a spot with no navmesh at any height above or below it.";
        Assert.StartsWith(says, use.Outcome.Reason!.Sentence, StringComparison.Ordinal);
        Assert.Contains(" starts at Hall, at a spot with no navmesh at any height", Assert.Single(AccessWords.NotSettled([use], AccessNames.None)).Words.Text, StringComparison.Ordinal);
        Assert.StartsWith(says, AccessJson.Read<AccessUseResult>(AccessJson.Write(use)).Outcome.Reason!.Sentence, StringComparison.Ordinal);
    }

    /// <summary>A slab at 130 units over the marker, or over the place an NPC comes in at, in a hall where nobody is known to use the marker. The height is asked for the tallest playable adult, whose name takes the place
    /// of the NPC's in both, and both are saved with the same rule: neither tells a use point from a start. (The real use: 00D850:HearthFires.esm in 016DFA.)</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void Low_head_room_is_said_of_the_place_it_was_asked_of_where_both_name_the_default_adult(bool atMarker)
    {
        using var s = new Scene(atMarker ? "Uph" : "Upi");
        var hall = s.BuildHall(); var m = s.F.Master;   // its door brings an NPC in at (64, 256)
        s.PlayableHeights = new(new(FormKey.Factory("000901:Races.esp"), "SmallRace", AccessNpcSex.Female, 0.95f, "Races.esp"), new(FormKey.Factory("013743:Skyrim.esm"), "HighElfRace", AccessNpcSex.Male, 1.08f, "Skyrim.esm"), null);
        s.UseHook = u => u with { Actors = [] };   // no NPC is tied to the marker in the records
        Vector3 place = new(960, 256, 0), start = new(64, 256, 0);
        var marker = s.L(m.Place(hall, s.F.IdleMarker("Idle"), place), "idle01"); s.Focus(marker);
        s.L(m.Solid(hall, (atMarker ? place : start) with { Z = 130 }, new Vector3(64, 64, 16)), "slab");
        var mod = s.F.Plugin("Mod"); s.L(mod.Solid(hall, new Vector3(1500, 100, 0), new Vector3(16, 16, 16)), "crate");
        var u = NpcAccessCheck.Run(s.Input(Cal.Shipped, [m, mod])).Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.OriginOrPackage is null);
        string line = AccessHeadRoomTests.Line(s, u); var why = u.Outcome.Reason;
        Assert.True(why is { Code: NotAssessedCode.NpcHeadRoomUnmeasured } && why.Parts["chosen"] == "StartOnWay" && why.Parts["actor"].StartsWith("an NPC as tall as the tallest playable adult", StringComparison.Ordinal), line);
        string low = $" over an NPC's width is 130 units above the navmesh ";
        Assert.Contains(low + (atMarker ? $"where {s.Name(marker)} is used." : $"on {why!.Parts["actor"]}'s way to {s.Name(marker)}."), why!.Established, StringComparison.Ordinal);
        Assert.Equal(atMarker, why.Parts.ContainsKey("at"));
        foreach (var c in u.Comparisons.Where(c => c.Open is not null)) Assert.Equal(why.Sentence, c.Open!.Sentence);
    }

    /// <summary>Each reason that names a height, so that none meets a scan without words for a use point.</summary>
    [Fact]
    public void Every_reason_about_head_room_has_words_for_a_use_point()
    {
        Assert.All(NotAssessedReason.HeadRoomCodes, code =>
        {
            (string, string)[] own = code switch { NotAssessedCode.NpcHeadRoomUnmeasured or NotAssessedCode.NpcHeightUnread => [("actor", "Guest")], NotAssessedCode.NpcListUnread => [("actor", "Guest"), ("why", "it is empty")],
                                                   NotAssessedCode.NpcDefaultHeightMissing => [("unread", "no playable race could be read")], _ => [] };
            NotAssessedReason? why = null;
            var thrown = Record.Exception(() => why = NotAssessedReason.Of(code, [("object", "Beam"), ("mod", "Up.esp"), ("height", "129"), ("target", "Sign"), ("chosen", "StartOnWay"), ("at", "the use"), .. own]));
            Assert.True(thrown is null, code + ": " + thrown?.Message);
            Assert.Contains("above the navmesh where Sign is used", why!.Established, StringComparison.Ordinal);
        });
    }

    static NotAssessedReason Used(NotAssessedCode code, params (string, string)[] parts)
    {
        NotAssessedReason? made = null;
        var thrown = Record.Exception(() => made = NotAssessedReason.Of(code, [("actor", "an NPC at Sign"), ("start", "Hall"), ("target", "Sign"), ("at", "the use"), .. parts]));
        Assert.True(thrown is null, "a use point is not taken: " + thrown?.Message);
        return made!;
    }

    [Fact]
    public void Every_other_thing_found_at_a_use_point_is_said_of_it_and_of_no_start()
    {
        (NotAssessedReason Why, string Says)[] all =
        [
            (Used(NotAssessedCode.NpcStartOffWalkingGround, ("searched", "at any height")), "There is no navmesh at any height above or below the spot where Sign is used, in Hall."),
            (Used(NotAssessedCode.NpcStartOffWalkingGround, ("distance", "90"), ("side", "below"), ("mod", "Up.esp")), "The navmesh nearest to where Sign is used, in Hall, is 90 units below that spot, in Up.esp."),
            (Used(NotAssessedCode.NpcStartOffWalkingGround, ("distance", "90"), ("above", "A.esp"), ("below", "B.esp")), "The navmesh nearest to where Sign is used, in Hall, lies 90 units above that spot, in A.esp, and as far below it, in B.esp."),
            (Used(NotAssessedCode.NpcStartBetweenFloors, ("apart", "100")), "The spot where Sign is used, in Hall, is halfway between two floors of navmesh that lie 100 units apart."),
            (Used(NotAssessedCode.NpcStartOnNarrowNavmesh, ("across", "12")), "The navmesh where Sign is used, in Hall, is only 12 units across, and nothing stands over it."),
            (Used(NotAssessedCode.NpcStartNoPlace, ("why", NotAssessedReason.WhyNoPlaceOnTriangle)), "There is navmesh where Sign is used, in Hall, and nothing stands over it, but none of the places"),
        ];
        Assert.All(all, x => { Assert.StartsWith(x.Says, x.Why.Sentence, StringComparison.Ordinal); Assert.DoesNotContain("starts", x.Why.Sentence, StringComparison.Ordinal); Assert.DoesNotContain("an NPC at Sign", x.Why.Sentence, StringComparison.Ordinal);
                               Assert.Null(AccessWording.Problem(x.Why.Words)); });
    }

    [Fact]
    public void Low_head_room_where_an_object_is_used_is_said_of_that_place()
    {
        NotAssessedReason? why = null;
        var thrown = Record.Exception(() => why = NotAssessedReason.Of(NotAssessedCode.NpcHeadRoomUnmeasured, ("object", "Beam (000B01:Up.esp)"), ("mod", "Up.esp"), ("height", "129"), ("target", "Sign"), ("actor", "Guest"),
            ("chosen", "StartOnWay"), ("at", "the use")));
        Assert.True(thrown is null, "a use point is not taken: " + thrown?.Message);
        Assert.StartsWith("The lowest part of Beam (000B01:Up.esp) from Up.esp over an NPC's width is 129 units above the navmesh where Sign is used.", why!.Sentence, StringComparison.Ordinal);
        Assert.Contains("Whether an NPC walking there gets under it depends on how much head room the game's NPCs need", why.Sentence, StringComparison.Ordinal);
        Assert.Equal(why.Sentence, NotAssessedReason.FromSaved(why.Code.ToString(), why.Parts).Sentence);
    }

    static NotAssessedReason Obstructed(string? at) => NotAssessedReason.Of(NotAssessedCode.NpcStartObstructed, [("actor", "an NPC at Marker"), ("start", "Room"), ("object", "Post"), ("mod", "Upk.esp"), ("target", "Marker"),
        .. at is null ? Array.Empty<(string, string)>() : [("at", at)]]);
    static NotAssessedReason Wall() => NotAssessedReason.Of(NotAssessedCode.NpcWallUnmeasured, ("object", "Post"), ("mod", "Upk.esp"), ("width", "20"), ("target", "Marker"), ("at", "the use"));
    static NotAssessedReason Closed() => NotAssessedReason.Of(NotAssessedCode.NpcNavmeshMissing, ("target", "Marker"), ("place", "Room"));

    static AccessJoinRead Read(NotAssessedReason why, Func<string, string>? edit = null)
    {
        var u = new AccessUseResult(ResultBuilder.Npc("000A01"), "000C01:Chairs.esp", new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.WalkingGroundAtUsePoint, why), [], [], [], null, "test", []);
        string file = AccessJoinFile.Write(AccessNamedWalkCase.Saved(AccessNamedWalkCase.Of(u))), edited = edit is null ? file : edit(file);
        Assert.True(edit is null || edited != file, "the file was not altered");
        return AccessJoinFile.Read(edited);
    }

    /// <summary>What the check writes is read back with the sentence it was saved with: a start, which has no such part, both values at a use point, and the object that stands in the way right where the use is entered.</summary>
    [Fact]
    public void What_the_check_writes_of_the_place_is_read_back_as_it_was_saved()
    {
        foreach (var why in new[] { Obstructed(null), Obstructed("the use"), Obstructed("the use, its navmesh reached"), Wall(), Closed() })
        {
            var read = Read(why);
            Assert.True(read.Refusal is null, $"refused: {why.Code} at '{why.Parts.GetValueOrDefault("at")}'");
            var got = Assert.Single(read.Saved!.Join.NotSettled).Outcome.Reason!;
            Assert.Equal((why.Code, why.Sentence, why.Parts.GetValueOrDefault("at")), (got.Code, got.Sentence, got.Parts.GetValueOrDefault("at")));
        }
    }

    /// <summary>A place that no scan writes is damage. Read on, it would become an NPC's start that an earlier scan had recorded, which nobody saw.</summary>
    [Theory]
    [InlineData("a value nobody writes at a use point")]
    [InlineData("a value nobody writes on an object in the way")]
    [InlineData("a use point's own value on an object in the way")]
    [InlineData("the part on a reason that has none")]
    public void A_saved_place_that_no_scan_writes_is_a_damaged_result(string what)
    {
        static Func<string, string> At(string to) => f => System.Text.RegularExpressions.Regex.Replace(f, "\"at\":(\\s*)\"the use\"", "\"at\":$1\"" + to + "\"");
        var read = what switch
        {
            "a value nobody writes at a use point" => Read(Obstructed("the use"), At("nowhere")),
            "a value nobody writes on an object in the way" => Read(Wall(), At("nowhere")),
            "a use point's own value on an object in the way" => Read(Wall(), At("the use, its navmesh reached")),
            _ => Read(Closed(), f => System.Text.RegularExpressions.Regex.Replace(f, "\"place\":(\\s*)\"Room\"", "\"at\": \"the use\", \"place\":$1\"Room\"")),
        };
        Assert.True(read.Saved is null, what + ": read as it stands");
        Assert.Equal(AccessJoinFile.Damaged, read.Refusal);
    }
}
