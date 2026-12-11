using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>M3b: the window's record index of a load order (<see cref="LoadOrderIndexes.For"/>) follows the order's files.
/// Every case goes through the public <c>For</c> on a hand-built MO2 instance, with nothing between two calls but a change to
/// a file; nothing clears or reads the kept indexes. Base.esm holds the contested static 000800; A.esp and C.esp both
/// override it, so the winner is whichever of the two loads last. What stands in: the instance is a temp folder and the
/// plugins are small ones Mutagen writes.</summary>
[Trait("tier", "unit")]
public sealed class LoadOrderIndexesTests : IDisposable
{
    static readonly SkyrimRelease Rel = SkyrimRelease.SkyrimSE;
    const string Profile = "P", Contested = "000800:Base.esm";
    readonly string _root = Path.Combine(Path.GetTempPath(), "m3b-indexes-" + Guid.NewGuid().ToString("N"));
    readonly string _instance, _game, _data;
    readonly SkyrimMod _base;

    public LoadOrderIndexesTests()
    {
        _instance = Directory.CreateDirectory(Path.Combine(_root, "instance")).FullName;
        _game = Directory.CreateDirectory(Path.Combine(_root, "game")).FullName;
        _data = Directory.CreateDirectory(Path.Combine(_game, "Data")).FullName;
        Directory.CreateDirectory(Path.Combine(_instance, "mods"));
        Directory.CreateDirectory(Path.Combine(_instance, "overwrite"));
        var prof = Directory.CreateDirectory(Path.Combine(_instance, "profiles", Profile)).FullName;
        _base = new SkyrimMod(new ModKey("Base", ModType.Master), Rel);
        _base.Statics.Add(new Static(new FormKey(_base.ModKey, 0x800), Rel) { EditorID = "Contested" });
        _base.BeginWrite.ToPath(Path.Combine(_data, "Base.esm")).WithNoLoadOrder().Write();
        WritePlugin("A", overrideBase: true);
        WritePlugin("C", overrideBase: true);
        File.WriteAllLines(Path.Combine(prof, "plugins.txt"), new[] { "*Base.esm", "*A.esp", "*C.esp" });
        File.WriteAllLines(Path.Combine(prof, "loadorder.txt"), new[] { "Base.esm", "A.esp", "C.esp" });
        File.WriteAllText(Path.Combine(prof, "modlist.txt"), "");
    }

    /// <summary>A plugin with its own static and, when <paramref name="overrideBase"/>, its version of the contested static.
    /// Written again on an IOException: the window's world-read preparation that <c>For</c> starts may still be reading it.</summary>
    void WritePlugin(string name, bool overrideBase)
    {
        var key = new ModKey(name, ModType.Plugin);
        var m = new SkyrimMod(key, Rel);
        if (overrideBase) m.Statics.Add(new Static(new FormKey(_base.ModKey, 0x800), Rel) { EditorID = "Contested" + name });
        m.Statics.Add(new Static(new FormKey(key, 0x800), Rel) { EditorID = "Own" + name });
        Retry(() => m.BeginWrite.ToPath(Path.Combine(_data, key.FileName)).WithLoadOrder(_base).Write());
    }

    static void Retry(Action write)
    {
        for (int i = 0; ; i++)
        {
            try { write(); return; }
            catch (IOException) when (i < 100) { Thread.Sleep(100); }
        }
    }

    LoadOrderSpec Spec(string? orderFile) => new(_instance, Profile, _game, orderFile, "test order");

    string Candidate(params string[] plugins)
    {
        var path = Path.Combine(_root, "candidate.json");
        Retry(() => new CandidateFile(ConfigurationIdentity.CurrentSchema, "test", Profile, plugins, null, Array.Empty<string>(), null).Write(path));
        return path;
    }

    /// <summary>The plugin whose version of the contested static wins in <paramref name="x"/>.</summary>
    static string? Winner(WorldIndex x) => x.VersionWithout(Contested, new HashSet<string>(StringComparer.OrdinalIgnoreCase)).Plugin;

    [Fact]
    public async Task M3b_3a_an_order_file_rewritten_with_another_order_is_a_new_index_with_the_new_winner()
    {
        var spec = Spec(Candidate("Base.esm", "A.esp", "C.esp"));
        var first = LoadOrderIndexes.For(spec);
        Assert.Equal("C.esp", Winner(await first));

        Candidate("Base.esm", "C.esp", "A.esp");
        var second = LoadOrderIndexes.For(spec);
        Assert.NotSame(first, second);
        Assert.Equal("A.esp", Winner(await second));
    }

    [Fact]
    public async Task M3b_3b_a_plugin_rewritten_at_the_same_path_is_a_new_index_with_the_new_winner()
    {
        var spec = Spec(null);
        var first = LoadOrderIndexes.For(spec);
        Assert.Equal("C.esp", Winner(await first));

        WritePlugin("C", overrideBase: false);
        var second = LoadOrderIndexes.For(spec);
        Assert.NotSame(first, second);
        Assert.Equal("A.esp", Winner(await second));
    }

    /// <summary>CONTROL (green before and after the fix): an unchanged order is the same index.</summary>
    [Fact]
    public async Task M3b_3c_control_an_unchanged_order_is_the_same_index()
    {
        var spec = Spec(Candidate("Base.esm", "A.esp", "C.esp"));
        var first = LoadOrderIndexes.For(spec);
        await first;
        Assert.Same(first, LoadOrderIndexes.For(spec));
        var profile = LoadOrderIndexes.For(Spec(null));
        await profile;
        Assert.Same(profile, LoadOrderIndexes.For(Spec(null)));
    }

    /// <summary>A reader that asked before the order file was rewritten, and has not had its answer yet, gets the old order's
    /// answer (before M3b the build read the order file when it ran, so it could read the rewritten one).</summary>
    [Fact]
    public async Task M3b_3d_a_reader_holding_the_old_index_gets_the_old_answer()
    {
        var spec = Spec(Candidate("Base.esm", "A.esp", "C.esp"));
        var held = LoadOrderIndexes.For(spec);
        Candidate("Base.esm", "C.esp", "A.esp");
        _ = LoadOrderIndexes.For(spec);
        Assert.Equal("C.esp", Winner(await held));
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}
