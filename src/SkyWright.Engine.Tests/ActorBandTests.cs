using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests;

/// <summary>The headroom of a cell: the tallest playable adult's, or a taller placed person's, and never a creature's
/// (Batch 1A, R2: Riften's hares gave 166 u and a fox 154 u, so an arch and a tower roof everyone walks under were warned of).</summary>
[Trait("tier", "unit")]
public sealed class ActorBandTests
{
    const float Baseline = 138.24f;   // the High Elf, 128 u x 1.08
    static FormKey K(uint id) => new(ModKey.FromNameAndExtension("Band.esp"), id);
    static readonly ControllerShapeFact Custom = new(true, "custom");

    static readonly Dictionary<FormKey, ActorBand.RaceFacts> Races = new()
    {
        [K(1)] = Race(1.08f, playable: true, "HighElfRace"),
        [K(2)] = Race(1.3f, playable: false, "HareRace"),
        [K(3)] = Race(1.2f, playable: false, "TallPersonRace", person: true),
        [K(4)] = Race(0.8f, playable: false, "ChildRace", person: true),
        [K(5)] = Race(1.15f, playable: false, "UnclassifiedRace", person: true) with { MaleController = null, FemaleController = null },
        [K(6)] = Race(0.8f, playable: false, "ShortUnclassifiedRace", person: true) with { MaleController = null, FemaleController = null },
    };
    static ActorBand.RaceFacts Race(float h, bool playable, string id, bool person = false) =>
        new(h, h, playable, id, MaleController: Custom, FemaleController: Custom) { ActorTypeNpc = person };

    static readonly Dictionary<FormKey, ActorBand.NpcFacts> Npcs = new()
    {
        [K(0x11)] = new(K(1), false, 1f, false),
        [K(0x12)] = new(K(2), false, 1f, false),
        [K(0x13)] = new(K(3), false, 1f, false),
        [K(0x14)] = new(K(4), false, 1f, false),
        [K(0x15)] = new(K(5), false, 1f, false),
        [K(0x16)] = new(K(6), false, 1f, false),
        [K(0x21)] = new(K(4), false, 1f, true, K(0x13), TraitsTemplated: true),    // looks a child in its own record; its template is the tall one
        [K(0x22)] = new(K(3), false, 1f, true, K(0x14), TraitsTemplated: false),   // has a template, but its race is its own
        [K(0x23)] = new(K(3), false, 1f, true, K(0x99), TraitsTemplated: true),    // a leveled list: nobody in particular
    };

    static (float Top, int Actors, int Templated, string Source) Cell(float scale, params uint[] npcs) =>
        ActorBand.ForCell(npcs.Select((n, i) => new PlacedRef(K((uint)(0x100 + i)), "PlacedNpc", null, new Vec3(0, 0, 0), new Vec3(0, 0, 0), scale, K(n), false, false, false)),
                          Npcs, Races, Baseline, "tallest playable race");

    [Theory]
    [InlineData(0x12u, "creature")]
    [InlineData(0x14u, "no placed actor is taller")]
    [InlineData(0x11u, "tallest playable race")]
    [InlineData(0x23u, "leveled or unread template")]
    public void TheBaselineStands(uint npc, string says)
    {
        var b = Cell(1f, npc);
        Assert.Equal(Baseline, b.Top);
        Assert.Contains(says, b.Source);
    }

    [Theory]
    [InlineData(0x13u)]   // their own height
    [InlineData(0x21u)]   // the template's, when the template gives the traits
    [InlineData(0x22u)]   // their own, when it does not
    public void ATallerPersonRaisesIt(uint npc) => Assert.Equal(128f * 1.2f, Cell(1f, npc, 0x12, 0x14).Top, 2);

    [Fact]
    public void ACreatureOfAnyScaleIsNotAsked() => Assert.Equal(Baseline, Cell(3f, 0x12).Top);

    [Fact]
    public void AnUnknownBodyWithholdsTheAnswerOnlyWhenItCouldBeTheTallest()
    {
        Assert.Equal(Baseline, Cell(1.2f, 0x16).Top);
        Assert.True(float.IsNaN(Cell(1.5f, 0x15).Top));
        Assert.Equal(128f * 1.15f, Cell(1f, 0x15).Top, 2);
    }
}
