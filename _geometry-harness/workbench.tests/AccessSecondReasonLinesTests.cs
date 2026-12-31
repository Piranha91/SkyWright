using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Findings;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>An interaction not settled for more than one reason stands in the group of its first; the list says each further one under that group, with the object it belongs to.</summary>
[Collection("Shell")]
public sealed class AccessSecondReasonLinesTests
{
    const string Inn = "0138CE:Skyrim.esm", Cellar = "000C02:Chairs.esp", Attic = "000C03:Chairs.esp", Jonna = "000E01:People.esp", Also = "Also not settled for ";
    static readonly AccessNames Names = new(new Dictionary<string, AccessNamed>
    {
        [Inn] = new("Moorside Inn", "MorthalMoorsideInn"), [Cellar] = new(null, "InnCellar"), [Jonna] = new("Jonna", "Jonna"), ["000E02:People.esp"] = new("Guard", null), ["000E03:People.esp"] = new("Guard", null), ["000A01:Chairs.esp"] = new("Bed", "CommonBedDouble01"), ["000A02:Chairs.esp"] = new("Bench", null),
        ["000A03:Chairs.esp"] = new(null, "BrowseIdleMarker"), ["000A04:Chairs.esp"] = new("Bed", "CommonBed01"), ["000A05:Chairs.esp"] = new("Throne", null), ["000A06:Chairs.esp"] = new("Bed", "CommonBedDouble01"),
    });

    static NotAssessedReason Gap(string id) => NotAssessedReason.Of(NotAssessedCode.NpcShapeUnread, ("target", $"{id}:Chairs.esp"), ("why", "the model of the doorway holds no collision that can be read"));
    static NotAssessedReason Sides(string id, string sides) => NotAssessedReason.Of(NotAssessedCode.NpcSeatEntryUnread, ("target", $"CommonBed ({id}:Chairs.esp)"), ("why", $"which of its sides {sides} is used could not be read"));
    static NotAssessedReason OffGround(string id, string place) => NotAssessedReason.Of(NotAssessedCode.NpcHeightsUnread, ("target", $"{id}:Chairs.esp"), ("why", $"the race of an NPC in {place} could not be read"));

    static AccessUseResult Open(string id, string cell, string? npc, string? package, NotAssessedReason first, params NotAssessedReason[] also)
    {
        var u = ResultBuilder.Npc(id, package ?? "");
        return new(npc is null ? u : u with { ActorOrClass = npc }, cell, new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.OnTheWay, first)
            { AlsoWithheldBy = [.. also.Select(r => new AccessWithheld(AccessStep.WalkingGroundAtUsePoint, r))] }, [], [], [], null, "test", []);
    }

    static AccessView View(params AccessUseResult[] uses)
    {
        var b = new ResultBuilder(AccessCheckKind.NpcAccess, AccessSaved.Config()); foreach (var u in uses) b.Use(u);
        var saved = AccessJoinStep.Make(AccessSaved.File(AccessCheckKind.NpcAccess, b.Build()), AccessSaved.NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped), [], Names);
        return AccessRows.Of(AccessJoinFile.Read(AccessJoinFile.Write(saved)).Saved!) with { Names = Names };
    }

    /// <summary>One reason for all: a bed with one more, a bench with none, a marker with the same one for two packages, a bed where only Jonna's interaction has one, a bed that reads as the first does, in the cellar a throne with two, and in the attic a bench with none.</summary>
    static AccessView Rooms() => View(
        Open("000A01", Inn, null, null, Gap("000A01"), Sides("000A01", "Left, Right")), Open("000A02", Inn, null, null, Gap("000A02")),
        Open("000A03", Inn, null, "000F01:Chairs.esp", Gap("000A03"), OffGround("000A03", "the yard")), Open("000A03", Inn, null, "000F02:Chairs.esp", Gap("000A03"), OffGround("000A03", "the yard")),
        Open("000A04", Inn, null, null, Gap("000A04")), Open("000A04", Inn, Jonna, null, Gap("000A04"), Sides("000A04", "Left")), Open("000A06", Inn, null, null, Gap("000A06"), Sides("000A06", "Left, Right")),
        Open("000A05", Cellar, null, null, Gap("000A05"), OffGround("000A05", "InnCellar"), OffGround("000A05", "SomewhereElse")), Open("000A07", Attic, null, null, Gap("000A07")));

    static string Bed(string sides) => $"Where NPCs enter Bed could not be read: which of its sides {sides} is used could not be read. Whether an NPC gets into Bed depends on the side it is entered from.";
    static string Off(string what, string place) => $"The height of the NPCs who use {what} could not be read: the race of an NPC in {place} could not be read. Whether an NPC gets to {what} depends on how tall they are.";
    static readonly string[] InTheInn =
    [
        Also + "Bed in Moorside Inn (reference 00000A01 in Chairs.esp): " + Bed("Left, Right"),
        Also + "BrowseIdleMarker in Moorside Inn (reference 00000A03 in Chairs.esp): " + Off("BrowseIdleMarker", "the yard"),
        Also + "Jonna at Bed in Moorside Inn (reference 00000A04 in Chairs.esp): " + Bed("Left"),
        Also + "Bed in Moorside Inn (reference 00000A06 in Chairs.esp): " + Bed("Left, Right"),
    ], InTheCellar =
    [
        Also + "Throne in InnCellar (reference 00000A05 in Chairs.esp): " + Off("Throne", "InnCellar"),
        Also + "Throne in InnCellar (reference 00000A05 in Chairs.esp): " + Off("Throne", "SomewhereElse"),
    ];
    static List<string> Further(AccessView v, string? room = null) => [.. AccessLines.Of(v, new HashSet<string>(), null, new(room, null)).Select(l => l.Text).Where(t => t.StartsWith(Also, StringComparison.Ordinal))];

    /// <summary>The number of reasons counts the first of each interaction, and says so where one has more.</summary>
    [Theory]
    [InlineData(null, "These 7 objects", 9, "9 NPC interactions could not be settled, for 1 main reason listed with them. Any further reason is listed with its object.")]
    [InlineData(Inn, "These 5 objects", 7, "7 NPC interactions could not be settled, for 1 main reason listed with them. Any further reason is listed with its object.")]
    [InlineData(Cellar, "Throne", 1, "1 NPC interaction could not be settled, for 1 main reason listed with it. Any further reason is listed with its object.")]
    [InlineData(Attic, "An object from Chairs.esp", 1, "1 NPC interaction could not be settled, for 1 reason listed with it.")]
    public void Each_further_reason_stands_under_its_group_with_the_object_it_belongs_to(string? room, string who, int uses, string total)
    {
        var v = Rooms(); var lines = AccessLines.Of(v, new HashSet<string>(), null, new(room, null)).ToList();
        string[] also = (room is null ? InTheInn.Concat(InTheCellar) : room == Inn ? InTheInn : room == Cellar ? InTheCellar : []).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(also, Further(v, room).Order(StringComparer.Ordinal));
        Assert.Contains(total, lines.Select(l => l.Text));
        // directly under the objects of the one group, whose own sentence and number stay
        int objects = lines.FindIndex(l => l.Text.StartsWith(uses == 1 ? "Object: " : who[6..] + ": ", StringComparison.Ordinal)); Assert.True(objects > 0);
        Assert.All(lines.Skip(objects + 1).Take(also.Length), l => Assert.True(l.Kind == AccessLineKind.Detail && l.Text.StartsWith(Also, StringComparison.Ordinal), l.Text));
        // each names its object as the line of objects does
        Assert.All(also.Where(t => !t.Contains("Jonna", StringComparison.Ordinal)), t => Assert.Contains(t[Also.Length..(t.IndexOf("):", StringComparison.Ordinal) + 1)], lines[objects].Text, StringComparison.Ordinal));
        var group = Assert.Single(AccessTally.NotSettled(v, new(room, null)).Groups); Assert.Equal(uses, group.Uses.Count);
        Assert.Contains(who, group.Words.Text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A further reason that only some of an object's interactions have says which: by the NPC, and by the NPC's own reference, the action or the package where the name is not enough. One that all have names the object alone.</summary>
    [Theory]
    [InlineData("one package of Jonna's two", "Jonna at Bed in Moorside Inn (reference 00000A01 in Chairs.esp, package 00000F01 in Chairs.esp): ")]
    [InlineData("one package of the room's two", "NPCs at Bed in Moorside Inn (reference 00000A01 in Chairs.esp, package 00000F01 in Chairs.esp): ")]
    [InlineData("one of two NPCs called Guard", "Guard at Bed in Moorside Inn (reference 00000A01 in Chairs.esp, NPC reference 00000E02 in People.esp): ")]
    [InlineData("both packages", "Bed in Moorside Inn (reference 00000A01 in Chairs.esp): ")]
    [InlineData("both guards", "Bed in Moorside Inn (reference 00000A01 in Chairs.esp): ")]
    public void A_further_reason_of_some_interactions_says_which(string what, string who)
    {
        const string Guard = "000E02:People.esp", Other = "000E03:People.esp", One = "000F01:Chairs.esp", Two = "000F02:Chairs.esp";
        AccessUseResult Use(string? npc, string? package, bool also) => Open("000A01", Inn, npc, package, Gap("000A01"), also ? [Sides("000A01", "Left")] : []);
        AccessUseResult[] uses = what switch
        {
            "one package of Jonna's two" => [Use(Jonna, One, true), Use(Jonna, Two, false)], "one package of the room's two" => [Use(null, One, true), Use(null, Two, false)],
            "one of two NPCs called Guard" => [Use(Guard, null, true), Use(Other, null, false)], "both packages" => [Use(Jonna, One, true), Use(Jonna, Two, true)], _ => [Use(Guard, null, true), Use(Other, null, true)],
        };
        Assert.Equal([Also + who + Bed("Left")], Further(View(uses)));
    }

    /// <summary>The sentence of a further reason is the one the engine gives the same reason where it is the first.</summary>
    [Theory, InlineData("sides"), InlineData("off the ground")]
    public void A_further_reason_reads_as_it_does_where_it_is_the_first(string which)
    {
        var why = which == "sides" ? Sides("000A01", "Behind") : OffGround("000A01", "InnCellar");
        string first = Assert.Single(AccessWords.NotSettled([Open("000A01", Cellar, null, null, why)], Names)).Words.Text;
        string line = Assert.Single(Further(View(Open("000A01", Cellar, null, null, Gap("000A01"), why))));
        Assert.Equal($"{Also}Bed in InnCellar (reference 00000A01 in Chairs.esp): {first}", line);
    }

    [Fact]
    public void A_further_reason_that_reads_as_the_first_is_not_repeated() =>
        Assert.Equal([InTheCellar[0]], Further(View(Open("000A05", Cellar, null, null, Gap("000A05"), Gap("000A05"), OffGround("000A05", "InnCellar")))));
}
