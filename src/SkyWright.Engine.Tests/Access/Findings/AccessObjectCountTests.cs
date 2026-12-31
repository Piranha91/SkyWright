using SkyWright.Engine;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>A sentence that says "N objects" counts placed objects, each by its own key, and not the interactions with them or the names they have.</summary>
public class AccessObjectCountTests
{
    const string Hall = "000C01:Chairs.esp";
    static readonly AccessNames Names = new(new Dictionary<string, AccessNamed> { [Hall] = new("Dengeir's Hall", null), ["000A01:Chairs.esp"] = new("Noble Chair", null), ["000A02:Chairs.esp"] = new("Noble Chair", null), ["000A03:Chairs.esp"] = new("Bench", null) });

    static AccessUseResult Open(AccessUse use, string target) => new(use, Hall, new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.WalkingGroundAtUsePoint,
        NotAssessedReason.Of(NotAssessedCode.NpcSeatEntryUnread, ("target", target), ("why", "its model names no side"))), [], [], [], null, "test", []);
    static string Sides(string who, string have, string which) => $"{who} {have} entry flags for the sides an NPC approaches from (Behind). Whether those are the sides the game uses depends on which side of {which} object the game reads each flag as.";

    /// <summary>The one group of a joined file written and read again, and the line of its objects.</summary>
    static (AccessNotSettledGroup Group, string Objects, string? Count) Saved(params AccessUseResult[] uses)
    {
        var b = Npcs(); foreach (var u in uses) b.Use(u);
        var file = AccessJoinFile.Read(AccessJoinFile.Write(AccessJoinStep.Make(AccessNamedWalkCase.File(b.Build()), AccessNamedWalkCase.NoPlayer, [], Names))).Saved!.Join;
        var g = Assert.Single(file.NotSettledGroups);
        return (g, AccessObjects.NotSettled(file, g, Names)!, file.Words!.NotSettled);
    }

    /// <summary>The room's NPCs and a named NPC use the first chair: three interactions with two objects, and each interaction stays in the group.</summary>
    [Fact]
    public void An_object_used_by_the_room_and_by_a_named_npc_is_one_object()
    {
        AccessUse room = Npc("000A01"), named = room with { ActorOrClass = "000E01:People.esp" }, bench = Npc("000A03");
        var (g, objects, count) = Saved(Open(room, "Noble Chair (000A01:Chairs.esp)"), Open(named, "Noble Chair (000A01:Chairs.esp)"), Open(bench, "Bench (000A03:Chairs.esp)"));
        Assert.Equal(Sides("These 2 objects", "have", "each"), g.Words.Text);
        Assert.Equal(new[] { room, named, bench }.Select(AccessIdentity.Use).Order(StringComparer.Ordinal), g.Uses);
        Assert.Equal("2 objects: Noble Chair in Dengeir's Hall (reference 00000A01 in Chairs.esp); Bench in Dengeir's Hall (reference 00000A03 in Chairs.esp).", objects);
        Assert.Equal("3 NPC interactions could not be settled, for 1 reason listed with them.", count);
    }

    /// <summary>Two chairs of one name are two objects, also where the reason names them by the name alone; one chair with two interactions is that chair, however each names it.</summary>
    [Fact]
    public void Objects_are_told_apart_by_their_key_and_not_by_their_name()
    {
        var (two, objects, _) = Saved(Open(Npc("000A01"), "Noble Chair"), Open(Npc("000A02"), "Noble Chair"));
        Assert.Equal(Sides("These 2 objects", "have", "each"), two.Words.Text);
        Assert.StartsWith("2 objects: Noble Chair in Dengeir's Hall (reference 00000A01 in Chairs.esp); Noble Chair in Dengeir's Hall (reference 00000A02 in Chairs.esp).", objects);
        var (one, _, _) = Saved(Open(Npc("000A01"), "Noble Chair"), Open(Npc("000A01", "000F01:Chairs.esp"), "Noble Chair (000A01:Chairs.esp)"));
        Assert.Equal(Sides("Noble Chair", "has", "the"), one.Words.Text);
        Assert.Equal(2, one.Uses.Count);
    }

    /// <summary>A file this version wrote whose saved sentence names another number of objects than its results hold is damaged: a defect, never accepted. Unchanged it agrees.</summary>
    [Fact]
    public void A_saved_sentence_with_a_wrong_number_of_objects_is_a_defect()
    {
        var npc = AccessNamedWalkCase.File(Npcs().Use(Open(Npc("000A01"), "Noble Chair (000A01:Chairs.esp)")).Use(Open(Npc("000A01") with { ActorOrClass = "000E01:People.esp" }, "Noble Chair (000A01:Chairs.esp)")).Use(Open(Npc("000A03"), "Bench (000A03:Chairs.esp)")).Build());
        var made = AccessJoinStep.Make(npc, AccessNamedWalkCase.NoPlayer, [], Names); string file = AccessJoinFile.Write(made), wrong = file.Replace("These 2 objects have entry flags", "These 41 objects have entry flags", StringComparison.Ordinal);
        Assert.NotEqual(file, wrong);
        string? Said(string text) => AccessJoinCheck.Disagreement(text, made, new Dictionary<AccessCheckKind, string?> { [npc.Kind] = npc.ResultText }, Names, AccessWriter.Same);
        Assert.Null(Said(file)); Assert.Equal("a sentence in it is not the one this version writes for the same results", Said(wrong));
    }
}
