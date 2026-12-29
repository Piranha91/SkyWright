using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Findings;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The interactions not settled, under the room box: the reason is said of the objects the room holds, and a room that
/// holds nothing else can still be found and never reads as clear.</summary>
[Collection("Shell")]
public sealed class AccessNotSettledTests
{
    static readonly HashSet<string> Nothing = [];

    /// <summary>The one reason's sentence as the list prints it under <paramref name="room"/> (null: every room).</summary>
    static string Reason(AccessView v, string? room) => Assert.Single(AccessTally.NotSettled(v, new(room, null)).Groups).Words.Text;
    static List<string> Said(AccessView v, string? room) => AccessLines.Of(v, Nothing, null, new(room, null)).Select(l => l.Text).ToList();
    static AccessView View(bool reopened, bool again = false) => reopened ? AccessSaved.SeatsReopened(again) : AccessRows.Of(AccessSaved.Seats(again: again));

    [Theory, InlineData(false), InlineData(true)]
    public void Under_a_room_the_reason_is_said_of_that_rooms_objects_and_of_all_six_again_when_the_room_is_let_go(bool reopened)
    {
        var v = View(reopened);
        Assert.StartsWith("These 6 objects", Reason(v, null), StringComparison.OrdinalIgnoreCase);
        var two = Reason(v, AccessSaved.TwoSeatsRoom);
        Assert.StartsWith("These 2 objects", two, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(two, Said(v, AccessSaved.TwoSeatsRoom));
        Assert.DoesNotContain(Said(v, AccessSaved.TwoSeatsRoom), t => t.Contains("6 objects", StringComparison.Ordinal));
        Assert.StartsWith("These 6 objects", Reason(v, null), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(6, AccessTally.NotSettled(v, AccessFilter.None).Groups.Single().Uses.Count);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void A_room_with_one_of_them_names_that_object(bool reopened)
    {
        var one = Reason(View(reopened), AccessSaved.OneSeatRoom);
        Assert.StartsWith("UpperChair01LR has entry flags for the sides an NPC approaches from", one);
        Assert.DoesNotContain("these", one, StringComparison.OrdinalIgnoreCase);
        Assert.Single(AccessTally.NotSettled(View(reopened), new(AccessSaved.OneSeatRoom, null)).Groups.Single().Uses);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Objects_are_counted_apart_from_the_interactions_with_them(bool reopened)
    {
        var v = View(reopened, again: true);
        // the first seat is asked about twice: seven interactions with six objects, three with two in its room
        Assert.StartsWith("7 ", AccessTally.NotSettled(v, AccessFilter.None).Words);
        Assert.StartsWith("These 6 objects", Reason(v, null), StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("3 ", AccessTally.NotSettled(v, new(AccessSaved.TwoSeatsRoom, null)).Words);
        Assert.StartsWith("These 2 objects", Reason(v, AccessSaved.TwoSeatsRoom), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, AccessTally.NotSettled(v, new(AccessSaved.TwoSeatsRoom, null)).Groups.Single().Uses.Count);
    }

    /// <summary>The sentence the scan saved and the one the list shows count the same objects: the seat that is asked about twice is one of them.</summary>
    [Fact]
    public void The_saved_sentence_and_the_list_give_one_number_of_objects()
    {
        var v = View(reopened: true, again: true);
        var saved = Assert.Single(v.Source!.NotSettledGroups);
        Assert.StartsWith("These 6 objects", saved.Words.Text, StringComparison.Ordinal);
        Assert.Equal(Reason(v, null), saved.Words.Text);
        Assert.Equal(7, saved.Uses.Count);
        Assert.Contains(Said(v, null), t => t.StartsWith("6 objects: ", StringComparison.Ordinal));
    }

    /// <summary>Two chairs of one name in one room and a third in another, the first asked about twice: the room box and the whole list count the chairs, not the names and not the interactions.</summary>
    [Theory]
    [InlineData(null, "These 3 objects", 4)] [InlineData(AccessSaved.TwoSeatsRoom, "These 2 objects", 3)] [InlineData(AccessSaved.OneSeatRoom, "Chair", 1)]
    public void Objects_of_one_name_are_counted_by_their_key_under_every_room(string? room, string who, int uses)
    {
        static AccessUseResult Open(AccessUse use, string cell) => new(use, cell, new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.WalkingGroundAtUsePoint,
            NotAssessedReason.Of(NotAssessedCode.EntrySideSenseUnmeasured, ("sides", "Behind"), ("target", "Chair"))), [], [], [], null, "test", []);
        var r = new ResultBuilder(AccessCheckKind.NpcAccess, AccessSaved.Config()).Use(Open(ResultBuilder.Npc("000A05"), AccessSaved.TwoSeatsRoom)).Use(Open(ResultBuilder.Npc("000A05") with { ActorOrClass = "000E01:People.esp" }, AccessSaved.TwoSeatsRoom))
            .Use(Open(ResultBuilder.Npc("000A06"), AccessSaved.TwoSeatsRoom)).Use(Open(ResultBuilder.Npc("000A07"), AccessSaved.OneSeatRoom)).Build();
        var v = AccessRows.Of(AccessJoinFile.Read(AccessJoinFile.Write(AccessJoinStep.Make(AccessSaved.File(AccessCheckKind.NpcAccess, r), AccessSaved.NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped), []))).Saved!);
        Assert.StartsWith(who + (uses == 1 ? " has" : " have") + " entry flags", Reason(v, room), StringComparison.Ordinal);
        Assert.Equal(uses, AccessTally.NotSettled(v, new(room, null)).Groups.Single().Uses.Count);
    }

    /// <summary>A use left open because an earlier load order could not be opened: the list says which load order that was and why, for the
    /// load order without the selected mods and for a mod with its masters alone, and the clear use beside it stays clear.</summary>
    [Fact]
    public void An_earlier_load_order_that_could_not_be_opened_is_named_in_the_list()
    {
        static AccessUseResult Open(string id, AccessPreviousState setup) => new(ResultBuilder.Npc(id), AccessSaved.Hall, new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.WalkingGroundAtUsePoint,
            NotAssessedReason.Of(NotAssessedCode.BaselineNotMeasured, ("setup", setup.Words), ("target", $"Chair{id} ({ResultBuilder.Npc(id).Target})"), ("why", "its plugins could not be read (Gone.esp is missing)"))), [], [], [], null, "test", []);
        var r = new ResultBuilder(AccessCheckKind.NpcAccess, AccessSaved.Config()).Accessible(ResultBuilder.Npc("000A04"))
            .Use(Open("000A05", AccessPreviousState.OfArm(AccessArms.WithoutSelection))).Use(Open("000A06", AccessPreviousState.MastersAlone("Wall.esp"))).Build();
        var said = Said(AccessRows.Of(AccessJoinStep.Make(AccessSaved.File(AccessCheckKind.NpcAccess, r), AccessSaved.NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped), [])), null);
        string Sentence(string setup, string id) => $"{setup} could not be built: its plugins could not be read (Gone.esp is missing). Whether Chair{id} was within reach before depends on that load order.";
        Assert.Equal(Sentence("The load order with Wall.esp and its masters alone", "000A06") + "\n" + Sentence("The load order without the selected mods", "000A05"),
                     string.Join("\n", said.Where(t => t.Contains("could not be built", StringComparison.Ordinal)).Order(StringComparer.Ordinal)));
        Assert.Contains(said, t => t.StartsWith("2 NPC interactions could not be settled", StringComparison.Ordinal));
        Assert.Contains(said, t => t.StartsWith("The approach was measured clear for 1 NPC interaction", StringComparison.Ordinal));
    }

    /// <summary>An older file saved one reason for a chair and a bed in one room and a bench in another: the same shelf, with a width of 0, which that version also wrote where it had measured nothing. As it is read now each reason
    /// names its own object, so they are three; no filter and each room list and count just those they keep.</summary>
    [Theory]
    [InlineData(null, "Bed, Bench, Chair", "3 NPC interactions could not be settled, for 3 reasons listed with them.")]
    [InlineData(AccessSaved.TwoSeatsRoom, "Bed, Chair", "2 NPC interactions could not be settled, for 2 reasons listed with them.")]
    [InlineData(AccessSaved.OneSeatRoom, "Bench", "1 NPC interaction could not be settled, for 1 reason listed with it.")]
    public void Reasons_an_older_file_saved_as_one_are_listed_apart_when_each_names_its_own_object(string? room, string objects, string count)
    {
        static AccessUseResult Open(string id, string cell, string target) => new(ResultBuilder.Npc(id), cell, new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.WalkingGroundAtUsePoint,
            NotAssessedReason.Of(NotAssessedCode.NpcWallUnmeasured, ("object", "Shelf"), ("mod", "A.esp"), ("width", "3"), ("target", target))), [], [], [], null, "test", []);
        var r = new ResultBuilder(AccessCheckKind.NpcAccess, AccessSaved.Config()).Accessible(ResultBuilder.Npc("000A04")).Use(Open("000A05", AccessSaved.TwoSeatsRoom, "Chair"))
            .Use(Open("000A06", AccessSaved.TwoSeatsRoom, "Bed")).Use(Open("000A07", AccessSaved.OneSeatRoom, "Bench")).Build();
        var file = System.Text.Json.Nodes.JsonNode.Parse(AccessJoinFile.Write(AccessJoinStep.Make(AccessSaved.File(AccessCheckKind.NpcAccess, r), AccessSaved.NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped), [])))!;
        Assert.Single(file["join"]!["notSettledGroups"]!.AsArray());
        foreach (var u in file["join"]!["notSettled"]!.AsArray()) u!["outcome"]!["reason"]!["parts"]!["width"] = "0";
        var v = AccessRows.Of(AccessJoinFile.Read(file.ToJsonString()).Saved!); (string? Words, IReadOnlyList<AccessNotSettledGroup> Groups) got = default;
        Assert.Null(Record.Exception(() => got = AccessTally.NotSettled(v, new(room, null))));
        Assert.Equal(objects.Split(", ").Select(o => $"The earlier scan recorded Shelf in the way to {o}. It saved no established width, so it cannot show how much of the navmesh it covers."), got.Groups.Select(g => g.Words.Text).Order(StringComparer.Ordinal));
        Assert.All(got.Groups, g => Assert.Single(g.Uses)); Assert.StartsWith(count, got.Words);
    }

    [Fact]
    public void A_name_the_scan_read_is_said_when_the_reason_is_said_of_part_of_the_objects()
    {
        // only the first seat of the room is kept: the sentence names it as the scan's names do
        var v = AccessSaved.SeatsReopened();
        var one = v with { Source = v.Source! with { NotSettled = v.Source.NotSettled.Where(u => u.Use.Target != "0821E2:Skyrim.esm").ToList() } };
        Assert.StartsWith("Oak Chair has entry flags for the sides an NPC approaches from", Reason(one, AccessSaved.TwoSeatsRoom));
    }

    [Theory, InlineData(false), InlineData(true)]
    public void A_room_with_nothing_but_interactions_not_settled_can_be_chosen_and_does_not_read_as_clear(bool reopened)
    {
        var v = View(reopened);
        var rooms = AccessTally.Rooms(v);
        Assert.Equal(new[] { AccessSaved.TwoSeatsRoom, AccessSaved.OneSeatRoom, AccessSaved.OpenOnlyRoom, AccessSaved.TwoOpenOnlyRoom }.Order(), rooms.Skip(1).Select(r => r.Key).Order());
        foreach (var r in rooms.Skip(1))
            Assert.Equal(r.Key is AccessSaved.OpenOnlyRoom or AccessSaved.TwoOpenOnlyRoom, r.Words.EndsWith(" (not settled)", StringComparison.Ordinal));
        if (reopened) Assert.Contains("Falkreath Barracks (not settled)", rooms.Select(r => r.Words));
        var said = Said(v, AccessSaved.OpenOnlyRoom);
        Assert.Contains(said, t => t.StartsWith("1 NPC interaction could not be settled", StringComparison.Ordinal));
        Assert.Contains(Reason(v, AccessSaved.OpenOnlyRoom), said);
        Assert.DoesNotContain(said, t => t.Contains("clear", StringComparison.OrdinalIgnoreCase));
    }
}
