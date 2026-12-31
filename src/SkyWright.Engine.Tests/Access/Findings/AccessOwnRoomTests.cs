using System.Text.Json.Nodes;
using SkyWright.Engine;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>A reason not settled calls the room of its own interactions by the room's name, as the line of its objects does. The check saves that room by its editor id; whether it is their own room is read from the room each interaction was saved with, and never from the id alone.</summary>
public class AccessOwnRoomTests
{
    const string Hall = "000C01:Chairs.esp", Cellar = "000C02:Chairs.esp", Loft = "000C03:Chairs.esp", Katria = "Katria (000E01:People.esp)", Also = "Also not settled for ";
    static readonly AccessNames Names = new(new Dictionary<string, AccessNamed>
    {
        [Hall] = new("Dengeir's Hall", "FalkreathDengeirsHall"), [Cellar] = new("Dengeir's Cellar", "FalkreathDengeirsHallCellar"), [Loft] = new(null, "FalkreathDengeirsLoft"), ["000E01:People.esp"] = new("Katria", null),
        ["000A01:Chairs.esp"] = new("Noble Chair", null), ["000A02:Chairs.esp"] = new("Bench", null),
    });

    static NotAssessedReason Off(string id, string place) => NotAssessedReason.Of(NotAssessedCode.NpcSeatEntryUnread, ("target", $"{id}:Chairs.esp"), ("why", $"its model in {place} names no side"));
    static NotAssessedReason Away(string id, string start) => NotAssessedReason.Of(NotAssessedCode.NpcPresenceUnread, ("target", $"{id}:Chairs.esp"), ("why", $"whether {Katria} is in {start} could not be read"));
    static AccessUseResult Open(string id, string cell, string? savedAs, NotAssessedReason why, params NotAssessedReason[] also) => new(Npc(id), cell,
        new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.WalkingGroundAtUsePoint, why) { AlsoWithheldBy = [.. also.Select(r => new AccessWithheld(AccessStep.WalkingGroundAtUsePoint, r))] }, [], [], [], null, "test", []) { PlaceName = savedAs };

    static AccessCheckResult Of(params AccessUseResult[] uses) { var b = Npcs(); foreach (var u in uses) b.Use(u); return b.Build(); }
    static AccessJoinSaved Make(AccessCheckResult r) => AccessJoinStep.Make(AccessNamedWalkCase.File(r), AccessNamedWalkCase.NoPlayer, [], Names);
    static AccessJoinResult Saved(params AccessUseResult[] uses) => AccessJoinFile.Read(AccessJoinFile.Write(Make(Of(uses)))).Saved!.Join;

    static string OffGround(string what, string place) => $"{what} stands at a spot with no navmesh near its height, in {place}. Whether an NPC uses it from the navmesh nearby depends on how far from its navmesh the game lets an NPC go to use it.";
    static string Placed(string start) => $"Katria is placed in {start} and is switched off there when the room loads, so there is no walk to ";

    /// <summary>The room's own name where the reason speaks of that room. Another room whose id begins alike, a room without a name in the game and an interaction saved without its room's id keep what was saved.</summary>
    [Theory]
    [InlineData(Hall, "FalkreathDengeirsHall", "FalkreathDengeirsHall", "Dengeir's Hall")] [InlineData(Hall, "FalkreathDengeirsHall", "FalkreathDengeirsHallCellar", "FalkreathDengeirsHallCellar")] [InlineData(Cellar, "FalkreathDengeirsHallCellar", "FalkreathDengeirsHall", "FalkreathDengeirsHall")]
    [InlineData(Loft, "FalkreathDengeirsLoft", "FalkreathDengeirsLoft", "FalkreathDengeirsLoft")] [InlineData(Hall, null, "FalkreathDengeirsHall", "FalkreathDengeirsHall")]
    public void The_room_of_the_interaction_is_called_by_its_name(string cell, string? savedAs, string inReason, string said)
    {
        Assert.Equal(OffGround("Noble Chair", said), Assert.Single(Saved(Open("000A01", cell, savedAs, Off("000A01", inReason))).NotSettledGroups).Words.Text);
        Assert.StartsWith(Placed(said), Assert.Single(Saved(Open("000A01", cell, savedAs, Away("000A01", inReason))).NotSettledGroups).Words.Text, StringComparison.Ordinal);
    }

    /// <summary>One sentence for several interactions takes the name only where it is the own room of every one of them: with one in another room, or two rooms of one id, the saved id stays.</summary>
    [Theory]
    [InlineData(Hall, "FalkreathDengeirsHall", "Dengeir's Hall")] [InlineData(Cellar, "FalkreathDengeirsHallCellar", "FalkreathDengeirsHall")] [InlineData(Cellar, "FalkreathDengeirsHall", "FalkreathDengeirsHall")] [InlineData(Hall, null, "FalkreathDengeirsHall")]
    public void A_start_that_is_the_room_of_only_some_keeps_its_saved_id(string second, string? savedAs, string said)
    {
        var g = Assert.Single(Saved(Open("000A01", Hall, "FalkreathDengeirsHall", Away("000A01", "FalkreathDengeirsHall")), Open("000A02", second, savedAs, Away("000A02", "FalkreathDengeirsHall"))).NotSettledGroups);
        Assert.Equal(2, g.Uses.Count); Assert.StartsWith(Placed(said) + "these 2 objects ", g.Words.Text, StringComparison.Ordinal);
    }

    /// <summary>Groups are made from the saved reasons: two that only read alike stay two.</summary>
    [Fact]
    public void Reasons_that_read_alike_once_named_stay_two_groups() =>
        Assert.Equal([OffGround("Noble Chair", "Dengeir's Hall"), OffGround("Bench", "Dengeir's Hall")],
            Saved(Open("000A01", Hall, "FalkreathDengeirsHall", Off("000A01", "FalkreathDengeirsHall")), Open("000A02", Hall, "FalkreathDengeirsHall", Off("000A02", "Dengeir's Hall"))).NotSettledGroups.Select(g => g.Words.Text));

    /// <summary>A further reason is said as the first would be.</summary>
    [Theory, InlineData(Hall, "FalkreathDengeirsHall", "Dengeir's Hall", "Dengeir's Hall"), InlineData(Loft, "FalkreathDengeirsLoft", "FalkreathDengeirsLoft", "FalkreathDengeirsLoft")]
    public void A_further_reason_calls_the_room_as_its_object_line_does(string cell, string savedAs, string at, string said)
    {
        var j = Saved(Open("000A01", cell, savedAs, Away("000A01", "Elsewhere"), Off("000A01", savedAs)));
        Assert.Equal([$"{Also}Noble Chair in {at} (reference 00000A01 in Chairs.esp): {OffGround("Noble Chair", said)}"], AccessObjects.Under(j, Assert.Single(j.NotSettledGroups), Names).Skip(1));
    }

    /// <summary>A file of another version that says the editor id still matches, and is shown with this version's sentence; one this version wrote does not say that.</summary>
    [Theory]
    [InlineData(AccessWriter.Another, null)] [InlineData(AccessWriter.Unknown, null)] [InlineData(AccessWriter.Same, "a sentence in it is not the one this version writes for the same results")]
    public void A_sentence_with_the_editor_id_is_accepted_from_another_version_only(AccessWriter writer, string? said)
    {
        var npc = AccessNamedWalkCase.File(Of(Open("000A01", Hall, "FalkreathDengeirsHall", Off("000A01", "FalkreathDengeirsHall")))); var saved = AccessJoinStep.Make(npc, AccessNamedWalkCase.NoPlayer, [], Names);
        var node = JsonNode.Parse(AccessJoinFile.Write(saved))!; var words = node["join"]!["notSettledGroups"]!.AsArray().Single()!["words"]!.AsObject();
        foreach (var (name, text) in words.ToList()) if (text is JsonValue v && v.TryGetValue<string>(out var s)) words[name] = s.Replace("Dengeir's Hall", "FalkreathDengeirsHall", StringComparison.Ordinal);
        Assert.Equal(said, AccessJoinCheck.Disagreement(node.ToJsonString(), saved, new Dictionary<AccessCheckKind, string?> { [npc.Kind] = npc.ResultText }, Names, writer));
    }
}
