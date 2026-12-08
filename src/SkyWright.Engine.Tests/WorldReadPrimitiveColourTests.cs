using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using Xunit;

namespace SkyWright.Engine.Tests;

/// <summary>Item 38: a placed primitive's colour (the colour the editor draws a trigger in) is read and kept by the prepared
/// file, so the 3D view's Markers layer draws a trigger in it.</summary>
public sealed class WorldReadPrimitiveColourTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "sw-prim-" + Guid.NewGuid().ToString("N"));
    static readonly ModKey M = new("PrimMaster", ModType.Master);
    static FormKey K(uint id) => new(M, id);

    [Fact]
    public void A_primitives_colour_is_read_and_kept_by_the_prepared_file()
    {
        var master = new SkyrimMod(M, WrPlugins.Rel);
        master.Activators.Add(new Mutagen.Bethesda.Skyrim.Activator(K(0x800), WrPlugins.Rel) { EditorID = "Trigger" });
        var cell = WrPlugins.Int(K(0x810));
        var trigger = WrPlugins.Ref(K(0xA01), K(0x800), 0, 0);
        trigger.Primitive = new PlacedPrimitive { Type = PlacedPrimitive.TypeEnum.Box, Bounds = new P3Float(256, 128, 64), Color = System.Drawing.Color.FromArgb(255, 255, 128, 0) };
        cell.Temporary.Add(trigger);
        WrPlugins.FileInterior(master, cell);
        var paths = new[] { WrPlugins.Save(dir, master) };
        var cache = Path.Combine(dir, "cache");

        var fresh = WorldRead.Open(paths, cache);
        var again = WorldRead.Open(paths, cache);
        Assert.Equal(1, again.Reused);                                        // the second answer comes from the prepared file
        foreach (var r in new[] { fresh, again })
        {
            var prim = r.PluginCell(0, K(0x810))!.Refs.Single().Primitive!.Value;
            Assert.Equal("Box", prim.Type);
            Assert.Equal(new Vec3(1f, 128 / 255f, 0f), prim.Colour);
        }
    }

    public void Dispose() { try { Directory.Delete(dir, recursive: true); } catch { } }
}
