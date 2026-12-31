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
        Assert.Contains("these 6 objects", Reason(v, null), StringComparison.Ordinal);
        var two = Reason(v, AccessSaved.TwoSeatsRoom);
        Assert.Contains("these 2 objects", two, StringComparison.Ordinal);
        Assert.Contains(two, Said(v, AccessSaved.TwoSeatsRoom));
        Assert.DoesNotContain(Said(v, AccessSaved.TwoSeatsRoom), t => t.Contains("6 objects", StringComparison.Ordinal));
        Assert.Contains("these 6 objects", Reason(v, null), StringComparison.Ordinal);
        Assert.Equal(6, AccessTally.NotSettled(v, AccessFilter.None).Groups.Single().Uses.Count);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void A_room_with_one_of_them_names_that_object(bool reopened)
    {
        var one = Reason(View(reopened), AccessSaved.OneSeatRoom);
        Assert.StartsWith("Where NPCs enter UpperChair01LR could not be read", one);
        Assert.DoesNotContain("these", one, StringComparison.OrdinalIgnoreCase);
        Assert.Single(AccessTally.NotSettled(View(reopened), new(AccessSaved.OneSeatRoom, null)).Groups.Single().Uses);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Objects_are_counted_apart_from_the_interactions_with_them(bool reopened)
    {
        var v = View(reopened, again: true);
        // the first seat is asked about twice: seven interactions with six objects, three with two in its room
        Assert.StartsWith("7 ", AccessTally.NotSettled(v, AccessFilter.None).Words);
        Assert.Contains("these 6 objects", Reason(v, null), StringComparison.Ordinal);
        Assert.StartsWith("3 ", AccessTally.NotSettled(v, new(AccessSaved.TwoSeatsRoom, null)).Words);
        Assert.Contains("these 2 objects", Reason(v, AccessSaved.TwoSeatsRoom), StringComparison.Ordinal);
        Assert.Equal(3, AccessTally.NotSettled(v, new(AccessSaved.TwoSeatsRoom, null)).Groups.Single().Uses.Count);
    }

    /// <summary>The sentence the scan saved and the one the list shows count the same objects: the seat that is asked about twice is one of them.</summary>
    [Fact]
    public void The_saved_sentence_and_the_list_give_one_number_of_objects()
    {
        var v = View(reopened: true, again: true);
        var saved = Assert.Single(v.Source!.NotSettledGroups);
        Assert.Contains("these 6 objects", saved.Words.Text, StringComparison.Ordinal);
        Assert.Equal(Reason(v, null), saved.Words.Text);
        Assert.Equal(7, saved.Uses.Count);
        Assert.Contains(Said(v, null), t => t.StartsWith("6 objects: ", StringComparison.Ordinal));
    }

    /// <summary>Two chairs of one name in one room and a third in another, the first asked about twice: the room box and the whole list count the chairs, not the names and not the interactions.</summary>
    [Theory]
    [InlineData(null, "these 3 objects", 4)] [InlineData(AccessSaved.TwoSeatsRoom, "these 2 objects", 3)] [InlineData(AccessSaved.OneSeatRoom, "Chair", 1)]
    public void Objects_of_one_name_are_counted_by_their_key_under_every_room(string? room, string who, int uses)
    {
        static AccessUseResult Open(AccessUse use, string cell) => new(use, cell, new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.WalkingGroundAtUsePoint,
            NotAssessedReason.Of(NotAssessedCode.NpcSeatEntryUnread, ("target", "Chair"), ("why", "its model names no side"))), [], [], [], null, "test", []);
        var r = new ResultBuilder(AccessCheckKind.NpcAccess, AccessSaved.Config()).Use(Open(ResultBuilder.Npc("000A05"), AccessSaved.TwoSeatsRoom)).Use(Open(ResultBuilder.Npc("000A05") with { ActorOrClass = "000E01:People.esp" }, AccessSaved.TwoSeatsRoom))
            .Use(Open(ResultBuilder.Npc("000A06"), AccessSaved.TwoSeatsRoom)).Use(Open(ResultBuilder.Npc("000A07"), AccessSaved.OneSeatRoom)).Build();
        var v = AccessRows.Of(AccessJoinFile.Read(AccessJoinFile.Write(AccessJoinStep.Make(AccessSaved.File(AccessCheckKind.NpcAccess, r), AccessSaved.NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped), []))).Saved!);
        Assert.StartsWith($"Where NPCs enter {who} could not be read", Reason(v, room), StringComparison.Ordinal);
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
        string Sentence(string setup, string id) => $"{setup} could not be used to judge the way to Chair{id}, because its plugins could not be read (Gone.esp is missing). Whether Chair{id} was within reach before depends on that load order.";
        Assert.Equal(Sentence("The load order with Wall.esp and its masters alone", "000A06") + "\n" + Sentence("The load order without the selected mods", "000A05"),
                     string.Join("\n", said.Where(t => t.Contains("could not be used to judge", StringComparison.Ordinal)).Order(StringComparer.Ordinal)));
        Assert.Contains(said, t => t.StartsWith("2 NPC interactions could not be settled", StringComparison.Ordinal));
        Assert.Contains(said, t => t.StartsWith("The approach was measured clear for 1 NPC interaction", StringComparison.Ordinal));
    }

    [Fact]
    public void A_name_the_scan_read_is_said_when_the_reason_is_said_of_part_of_the_objects()
    {
        // only the first seat of the room is kept: the sentence names it as the scan's names do
        var v = AccessSaved.SeatsReopened();
        var one = v with { Source = v.Source! with { NotSettled = v.Source.NotSettled.Where(u => u.Use.Target != "0821E2:Skyrim.esm").ToList() } };
        Assert.StartsWith("Where NPCs enter Oak Chair could not be read", Reason(one, AccessSaved.TwoSeatsRoom));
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
