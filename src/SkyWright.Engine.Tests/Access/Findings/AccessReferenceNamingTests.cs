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
    // no reference, or a list that does not begin with one
    [InlineData(null, null, "an object from Chairs.esp", null, null, "an object from Chairs.esp")]
    [InlineData(null, null, "an object from Chairs.esp", "action Sit", null, "an object from Chairs.esp (action Sit)")]
    public void The_plugin_is_said_once_and_only_by_the_objects_own_record(string? name, string? mod, string words, string? reference, string? addedBy, string said) =>
        Assert.Equal(said, Names(name, mod).WithReference(words, reference, addedBy));
}
