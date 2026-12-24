using SkyWright.Engine;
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
        Assert.StartsWith("UpperChair01LR lets a sitter in", one);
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

    [Fact]
    public void A_name_the_scan_read_is_said_when_the_reason_is_said_of_part_of_the_objects()
    {
        // only the first seat of the room is kept: the sentence names it as the scan's names do
        var v = AccessSaved.SeatsReopened();
        var one = v with { Source = v.Source! with { NotSettled = v.Source.NotSettled.Where(u => u.Use.Target != "0821E2:Skyrim.esm").ToList() } };
        Assert.StartsWith("Oak Chair lets a sitter in", Reason(one, AccessSaved.TwoSeatsRoom));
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
