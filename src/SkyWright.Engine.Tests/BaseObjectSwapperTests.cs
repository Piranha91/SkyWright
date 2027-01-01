using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests;

/// <summary>Whether swap files are applied at all (Base Object Swapper installed, missing, or not to be told), and a
/// [Transforms] line whose chance is 0.</summary>
public sealed class BaseObjectSwapperTests : IDisposable
{
    static readonly ModKey M = ModKey.FromNameAndExtension("Base.esm");
    static readonly FormKey Bench = new(M, 0x801), Box = new(M, 0x802), Ref = new(M, 0x900), Cell = new(M, 0xA00);
    readonly string _dir = Directory.CreateTempSubdirectory("sw-bos-").FullName;

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    (string Name, string Dir) Folder(string name, string? ini = null, bool swapper = false)
    {
        var d = Path.Combine(_dir, name);
        Directory.CreateDirectory(d);
        if (ini is not null) File.WriteAllText(Path.Combine(d, name + "_SWAP.ini"), ini);
        if (swapper)
        {
            Directory.CreateDirectory(Path.Combine(d, "SKSE", "Plugins"));
            File.WriteAllText(Path.Combine(d, BosRuntime.RelativePath), "stub");
        }
        return (name, d);
    }

    static BosFormIndex Index()
    {
        var index = new BosFormIndex();
        index.Note(new Static(Bench, SkyrimRelease.SkyrimSE) { EditorID = "Bench" });
        index.Note(new Static(Box, SkyrimRelease.SkyrimSE) { EditorID = "Box" });
        index.SetLoadOrder(new[] { (M, false) });
        return index;
    }

    static BaseObjectSwaps.BosResolution Resolve(BosLayer layer, BosFormIndex index) =>
        BaseObjectSwaps.Resolve(layer, index, Ref, "PlacedObject", Bench, Cell);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Swaps_apply_only_with_Base_Object_Swapper_in_some_folder(bool installed)
    {
        var setup = BosSetup.Read(new[] { Folder("Swaps", "[Forms]\nBench|Box\n"), Folder("Other", swapper: installed) });
        Assert.Single(setup.Found);
        Assert.Equal(installed ? BosRuntimeState.Present : BosRuntimeState.Absent, setup.Runtime.State);
        Assert.Equal(!installed, setup.Skipped);
        var index = Index();
        Assert.Equal(installed ? Box : Bench, Resolve(BaseObjectSwaps.Load(setup, index), index).EffectiveBase);
        if (installed) Assert.Null(setup.Warning);
        else
        {
            Assert.Contains("Base Object Swapper is not installed", setup.Warning);
            Assert.Contains("applied none of them", setup.Warning);
        }
        Assert.True(setup.Certain);
    }

    [Fact]
    public void A_setup_with_no_swap_file_needs_no_swapper_and_no_warning()
    {
        var setup = BosSetup.Read(new[] { Folder("Plain") });
        Assert.False(setup.Skipped);
        Assert.Null(setup.Warning);
    }

    // A folder SkyWright may not open: neither "missing" nor "no swap files there" may be said of it.
    [Fact]
    public void A_folder_that_cannot_be_looked_in_is_named_and_the_swaps_still_apply()
    {
        var locked = Folder("Locked");
        var info = new DirectoryInfo(locked.Dir);
        var rule = new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User!,
            System.Security.AccessControl.FileSystemRights.ListDirectory | System.Security.AccessControl.FileSystemRights.ReadAttributes | System.Security.AccessControl.FileSystemRights.Traverse,
            System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
            System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Deny);
        Directory.CreateDirectory(Path.Combine(locked.Dir, "SKSE", "Plugins"));
        File.WriteAllText(Path.Combine(locked.Dir, BosRuntime.RelativePath), "stub");
        var acl = info.GetAccessControl();
        acl.AddAccessRule(rule);
        info.SetAccessControl(acl);
        try
        {
            var setup = BosSetup.Read(new[] { Folder("Swaps", "[Forms]\nBench|Box\n"), locked });
            Assert.Contains("Locked", setup.UnreadFolders);
            Assert.Contains("Locked", setup.Warning);
            Assert.False(setup.Certain);
            Assert.False(setup.Skipped);
            Assert.Single(setup.Applied);
        }
        finally { acl.RemoveAccessRule(rule); info.SetAccessControl(acl); }
    }

    BosLayer Layer(BosFormIndex index, string ini) =>
        BaseObjectSwaps.Load(BosSetup.Read(new[] { Folder("Swaps", ini, swapper: true) }), index);

    [Fact]
    public void A_move_at_chance_0_does_not_move_the_object()
    {
        var index = Index();
        var layer = Layer(index, "[Transforms]\nBench|posR(300,0,0)|chance(0)\n");
        Assert.Equal(0, layer.LinesFailed);
        Assert.Null(Resolve(layer, index).Properties);
        // control: the same line without the chance does
        var sure = Resolve(Layer(index, "[Transforms]\nBench|posR(300,0,0)\n"), index);
        Assert.NotNull(sure.Properties);
        Assert.False(sure.PropertiesRandom);
    }

    [Fact]
    public void A_move_at_chance_0_leaves_the_next_line_to_apply()
    {
        var index = Index();
        var r = Resolve(Layer(index, "[Transforms]\nBench|posR(0,40,0)\nBench|posR(300,0,0)|chance(0)\n"), index);
        Assert.NotNull(r.Properties);
        Assert.Equal(2, r.PropertiesFrom!.Line);
        Assert.False(r.PropertiesRandom);
    }

    [Fact]
    public void A_refused_line_is_kept_with_its_place_and_reason()
    {
        var index = Index();
        var layer = Layer(index, "[Forms]\nBench|Box\nNoSuchThing|Box\nBench|NoSuchThing\n");
        Assert.Equal(2, layer.LinesFailed);
        Assert.Equal(new[] { (3, "the object it changes is not in this load order"), (4, "none of its replacements is in this load order") },
                     layer.FailedLines.Select(f => (f.Where.Line, f.Reason)));
    }
}
