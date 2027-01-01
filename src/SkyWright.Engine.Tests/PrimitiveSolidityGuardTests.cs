using System.Numerics;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Xunit;

namespace SkyWright.Engine.Tests;

/// <summary>The two measured acoustic spaces: the measurement answers for a live base on a reference with no layer, and for nothing else.</summary>
public sealed class PrimitiveSolidityGuardTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "sw-solid-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(dir, recursive: true); } catch { } }

    [Theory]
    [InlineData("02B961:Skyrim.esm", "AcousticSpace")]
    [InlineData("02B961:Skyrim.esm", null)]
    [InlineData("0FF495:Skyrim.esm", "AcousticSpace")]
    [InlineData("0FF495:Skyrim.esm", null)]
    public void An_acoustic_space_is_decided_only_live_and_without_a_layer(string key, string? type)
    {
        var table = PrimitiveSolidity.Read($$"""
            [{"kind":"base","value":"{{key}}","layer":"none","verdict":"not_solid","stops":[],"evidence":"Q"},
             {"kind":"baseType","value":"AcousticSpace","layer":"none","verdict":"not_solid","stops":[],"evidence":"Q"}]
            """);
        var live = new PrimitiveFacts(key, type, null, "Box", new Vector3(50, 50, 40), default, default);
        string Status(PrimitiveFacts f) => PrimitiveSolidity.Decide(f, table, "REFUSAL").Status;
        Assert.Equal("no_geometry", Status(live));
        Assert.Equal("refused", Status(live with { BaseDeleted = true }));
        Assert.Equal("refused", Status(live with { LayerName = "None" }));
        var layers = CollisionLayerTable.Of(Array.Empty<ISkyrimModGetter>());
        var unread = PrimitiveSolidity.ForPlacement(live, 1f, 99, layers, table, out var measured);
        Assert.Equal("refused", unread.Status);
        Assert.Contains("collision layer 99 could not be read", unread.Reason);
        Assert.Null(measured);
        Assert.Equal("no_geometry", PrimitiveSolidity.ForPlacement(live, 1f, null, layers, table, out _).Status);
    }

    [Fact]
    public void An_item_surface_is_not_taken_from_a_deleted_base_or_a_layer_named_None()
    {
        const string key = "000021:Skyrim.esm";
        var table = new[] { new PrimitiveMeasurement("base", key, "none", "solid", ["items"], "Q") { ItemSurface = new("PortalBox", [40, 120, 20], [0, 0, 0], "level-top") } };
        var facts = new PrimitiveFacts(key, "Static", null, "PortalBox", new Vector3(20, 60, 10), default, default);
        var layers = CollisionLayerTable.Of(Array.Empty<ISkyrimModGetter>());
        Assert.NotNull(PrimitiveSolidity.ForItemSurface(facts, 1, null, layers, table));
        Assert.Null(PrimitiveSolidity.ForItemSurface(facts with { BaseDeleted = true }, 1, null, layers, table));
        Assert.Null(PrimitiveSolidity.ForItemSurface(facts, 1, 99, layers, table));
    }
}
