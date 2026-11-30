using SkyWright.Engine;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;

namespace WorkbenchTests;

/// <summary>A synthetic MO2 instance: one master holding an interior cell with one placed reference, tilted on all three
/// axes; one profile loading it. Built with Mutagen in a temp folder, deleted after.</summary>
public sealed class TiltedRefWorld : IDisposable
{
    internal static readonly ModKey Master = new("HcWbWorld", ModType.Master);
    internal static readonly FormKey Ref = new(Master, 0x810);
    internal static readonly Vec3 Pos = new(512f, -256f, 64f);
    internal static readonly Vec3 Rot = new(0.25f, -0.4f, 4.78319f);

    public string Root { get; }
    public string Instance => Path.Combine(Root, "instance");
    public string DataDir => Path.Combine(Root, "game", "Data");

    public TiltedRefWorld() : this(withMesh: false) { }

    /// <summary>The model file the static names, when the world carries one: loose in the world's mod folder.</summary>
    internal string MeshFile => Path.Combine(Instance, "mods", "WorldMod", "meshes", "hcwb", "box.nif");

    internal TiltedRefWorld(bool withMesh, string? root = null)
    {
        Root = root ?? Path.Combine(Path.GetTempPath(), "hc-wb-world-" + Guid.NewGuid().ToString("N"));
        var profile = Path.Combine(Instance, "profiles", "Default");
        var mods = Path.Combine(Instance, "mods");
        Directory.CreateDirectory(profile); Directory.CreateDirectory(mods); Directory.CreateDirectory(DataDir);
        var m = new SkyrimMod(Master, SkyrimRelease.SkyrimSE);
        var stat = new Static(new FormKey(Master, 0x801), SkyrimRelease.SkyrimSE) { EditorID = "HcWbStatic" };
        if (withMesh) stat.Model = new Model { File = @"hcwb\box.nif" };
        m.Statics.Add(stat);
        var cell = new Cell(new FormKey(Master, 0x802), SkyrimRelease.SkyrimSE) { EditorID = "HcWbCell", Flags = Cell.Flag.IsInteriorCell };
        cell.Temporary.Add(new PlacedObject(Ref, SkyrimRelease.SkyrimSE)
        {
            EditorID = "HcWbRef",
            Base = stat.ToNullableLink<IPlaceableObjectGetter>(),
            Placement = new Placement { Position = new P3Float(Pos.X, Pos.Y, Pos.Z), Rotation = new P3Float(Rot.X, Rot.Y, Rot.Z) },
        });
        var block = new CellBlock { BlockNumber = 2, GroupType = GroupTypeEnum.InteriorCellBlock };
        var sub = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        sub.Cells.Add(cell); block.SubBlocks.Add(sub); m.Cells.Records.Add(block);
        var dir = Path.Combine(mods, "WorldMod"); Directory.CreateDirectory(dir);
        m.BeginWrite.ToPath(Path.Combine(dir, Master.FileName.String)).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();
        if (withMesh) { Directory.CreateDirectory(Path.GetDirectoryName(MeshFile)!); File.WriteAllText(MeshFile, "nif bytes, version one"); }
        File.WriteAllText(Path.Combine(profile, "loadorder.txt"), "# header\r\n" + Master.FileName + "\r\n");
        File.WriteAllText(Path.Combine(profile, "plugins.txt"), "*" + Master.FileName + "\r\n");
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), "# header\r\n+WorldMod\r\n");
    }

    public void Dispose() { try { Directory.Delete(Root, true); } catch { /* best effort */ } }
}

/// <summary>The rulebook the server reads, generated once per test run by the generator's own entry point, as the
/// houseCARL suite's TestCorpus does.</summary>
public static class TestCorpus
{
    static readonly Lazy<string> Generated = new(() =>
    {
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hc-wb-corpus-" + Guid.NewGuid().ToString("N"));
        HousecarlGenerator.CorpusGenerator.GenerateAll(System.IO.Path.Combine(dir, "gen"), System.IO.Path.Combine(dir, "ref"));
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { Directory.Delete(dir, true); } catch { } };
        return System.IO.Path.Combine(dir, "gen", "corpus.json");
    });
    public static string Path => Generated.Value;
}
