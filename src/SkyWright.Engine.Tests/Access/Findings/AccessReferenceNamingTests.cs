using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>An object's reference beside what is said of it: its plugin once, by the object's own record.</summary>
public class AccessReferenceNamingTests
{
    const string Chair = "000A01:Chairs.esp", Id = "reference 00000A01 in Chairs.esp", Short = "reference 00000A01";

    static AccessNames Names(string? name = null, string? mod = null) => new(name is null ? new Dictionary<string, AccessNamed>() : new Dictionary<string, AccessNamed> { [Chair] = new(name, null) },
        mod is null ? null : new Dictionary<string, string> { ["Chairs.esp"] = mod });

    [Theory]
    // the object has no name: the words call it by its plugin
    [InlineData(null, null, "NPCs can walk to an object from Chairs.esp again.", Id, null, "NPCs can walk to an object from Chairs.esp again. (" + Short + ")")]
    [InlineData(null, null, "An object from Chairs.esp", Id + ", NPC reference 00000D01 in People.esp", null, "An object from Chairs.esp (" + Short + ", NPC reference 00000D01 in People.esp)")]
    // the mod's name stands in the plugin's place
    [InlineData(null, "Own Chairs", "an object from Own Chairs", Id, null, "an object from Own Chairs (" + Id + ")")]
    // it has a name; the plugin in the words is a room's, or another object's
    [InlineData("Noble Chair", null, "Noble Chair in a room from Chairs.esp", Id, null, "Noble Chair in a room from Chairs.esp (" + Id + ")")]
    [InlineData("Noble Chair", null, "An object from Chairs.esp is in the way to Noble Chair.", Id, null, "An object from Chairs.esp is in the way to Noble Chair. (" + Id + ")")]
    // the words name the plugin that added it, or one that only changed it
    [InlineData("Crate", null, "Crate added by Chairs.esp", Id, "Chairs.esp", "Crate added by Chairs.esp (" + Short + ")")]
    [InlineData("Crate", null, "Crate changed by Move.esp", Id, "Move.esp", "Crate changed by Move.esp (" + Id + ")")]
    [InlineData("Crate", "Own Chairs", "Crate added by Own Chairs", Id, "Chairs.esp", "Crate added by Own Chairs (" + Id + ")")]
    // a mod's name that begins with the plugin's file name is still not the file name
    [InlineData("Crate", "Chairs.esp Extras", "Crate added by Chairs.esp Extras", Id, "Chairs.esp", "Crate added by Chairs.esp Extras (" + Id + ")")]
    // no reference, or a list that does not begin with one
    [InlineData(null, null, "an object from Chairs.esp", null, null, "an object from Chairs.esp")]
    [InlineData(null, null, "an object from Chairs.esp", "action Sit", null, "an object from Chairs.esp (action Sit)")]
    public void The_plugin_is_said_once_and_only_by_the_objects_own_record(string? name, string? mod, string words, string? reference, string? addedBy, string said) =>
        Assert.Equal(said, Names(name, mod).WithReference(words, reference, addedBy));

    /// <summary>A change that added an object is called by the object alone where the object is called by that very plugin. Its own name, its editor id, or another plugin that added it are said as before.</summary>
    [Theory]
    [InlineData(null, null, "Chairs.esp", "an object from Chairs.esp")]
    [InlineData(null, null, "CHAIRS.esp", "an object from Chairs.esp")]
    [InlineData(null, null, "Patch.esp", "an object from Chairs.esp added by Patch.esp")]
    [InlineData("Crate", null, "Chairs.esp", "Crate added by Chairs.esp")]
    [InlineData(null, "Crate01", "Chairs.esp", "Crate01 added by Chairs.esp")]
    public void An_added_object_called_by_its_plugin_does_not_say_that_plugin_twice(string? name, string? editorId, string plugin, string said) =>
        Assert.Equal(said, AccessWords.Of(new AccessNames(new Dictionary<string, AccessNamed> { [Chair] = new(name, editorId) }), []).Change(new RepairUnit(RepairUnitKind.PlacedReference, Chair, plugin, UndoKind.ReferenceRemoved)));

    /// <summary>Only a change that added its object leaves the plugin out of the reference: one that moved or removed it names another plugin than the object's own, and both are said.</summary>
    [Theory]
    [InlineData(UndoKind.ReferenceRemoved, "Chairs.esp", " An object from Chairs.esp (" + Short + ") is switched off when the room loads.")]
    [InlineData(UndoKind.ReferencePutBack, "Move.esp", " An object from Chairs.esp moved by Move.esp (" + Id + ") is switched off when the room loads.")]
    [InlineData(UndoKind.ReferenceRestored, "Move.esp", " Move.esp's removal of an object from Chairs.esp (" + Id + ") is switched off when the room loads.")]
    public void Only_an_added_object_leaves_its_plugin_out_of_its_reference(UndoKind undo, string plugin, string said)
    {
        var unit = new RepairUnit(RepairUnitKind.PlacedReference, Chair, plugin, undo);
        Assert.Equal(said, AccessWords.Of(Names(), []).SwitchedOff(new AccessFinding("f", FindingShape.Alternatives, [unit], [], [], null, null), [unit]));
    }
}
