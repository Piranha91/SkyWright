using System.Text.Json.Nodes;
using SkyWright.Engine;
using Workbench;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.AccessNamedWalkCase;

namespace WorkbenchTests;

/// <summary>The list keeps "a named NPC's walk is open" and "is blocked" beside the interactions it calls clear, for a result just made and for one opened again.</summary>
[Collection("Shell")]
public sealed class AccessNamedWalkLinesTests
{
    static List<AccessLine> Lines(bool reopened, AccessFilter filter)
    {
        var saved = Saved(); if (reopened) saved = AccessJoinFile.Read(AccessJoinFile.Write(saved)).Saved!;
        return [.. AccessLines.Of(AccessRows.Of(saved) with { Names = Names }, new HashSet<string>(), null, filter)];
    }
    static List<AccessLine> InRoomOnly(IEnumerable<AccessLine> lines) => lines.Where(l => l.Text.Contains(": Accessible ", StringComparison.Ordinal)).ToList();

    [Theory, InlineData(false), InlineData(true)]
    public void The_list_says_for_whom_each_is_clear_and_whose_walk_is_open_or_blocked(bool reopened)
    {
        var lines = Lines(reopened, AccessFilter.None);
        Assert.Equal([CountLine], lines.Select(l => l.Text).Where(t => t.Contains("measured clear", StringComparison.Ordinal)));
        Assert.Equal(Rows, InRoomOnly(lines).Select(l => l.Text));
        // a click on one opens its object, and her own interaction stays the one that is not settled
        Assert.Equal([Own, Alone, Blocked, Before, Both], InRoomOnly(lines).Select(l => l.Target)); Assert.Single(lines, l => l.Text.StartsWith("Object: ", StringComparison.Ordinal));
    }

    [Fact]
    public void A_room_shows_its_own_and_another_room_none()
    {
        Assert.Equal(Rows, InRoomOnly(Lines(true, new(Inn, null))).Select(l => l.Text));
        Assert.Empty(InRoomOnly(Lines(true, new("0AAAAA:Skyrim.esm", null))));
    }

    /// <summary>A joined file without the list is never shown as if it had none: no count line stands without what belongs beside it.</summary>
    [Fact]
    public void A_joined_file_without_the_list_is_not_shown_as_one_with_none()
    {
        var node = JsonNode.Parse(AccessJoinFile.Write(Saved()))!; node["join"]!.AsObject().Remove("clearInRoom");
        using var f = AccessSaved.Bundle(node.ToJsonString()); var v = AccessSaved.Open(f).In(ReportMode.LoadOrder).Access!;
        Assert.Equal((AccessBanner.Unreadable, "These results do not record whether another NPC's walk is open or blocked beside the interactions they call clear, so SkyWright hid the NPC and player access findings. Scan the same mods again."), (v.Banner, v.Reason));
    }
}
