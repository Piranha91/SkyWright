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
// "Shell": the kept indexes are one list for the whole process, so a test that asserts a hit cannot run beside others that fill it.
[Collection("Shell"), Trait("tier", "unit")]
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

    string ProfileFile(string name) => Path.Combine(_instance, "profiles", Profile, name);

    /// <summary>M3c test 2: the mod list changed, so a mod folder's copy of C.esp (without its override of the contested
    /// static) now wins over the game folder's: a miss, and the rebuilt index's winner is A.esp. The mod folder's copy is on
    /// disk before the first ask; between the two asks only modlist.txt changes.</summary>
    [Fact]
    public async Task M3c_2_a_mod_list_change_is_a_new_index_with_the_new_winner()
    {
        var modC = new SkyrimMod(new ModKey("C", ModType.Plugin), Rel);
        modC.Statics.Add(new Static(new FormKey(modC.ModKey, 0x800), Rel) { EditorID = "OwnC" });
        var modDir = Directory.CreateDirectory(Path.Combine(_instance, "mods", "M")).FullName;
        modC.BeginWrite.ToPath(Path.Combine(modDir, "C.esp")).WithLoadOrder(_base).Write();
        var spec = Spec(null);
        var first = LoadOrderIndexes.For(spec);
        Assert.Equal("C.esp", Winner(await first));

        Retry(() => File.WriteAllText(ProfileFile("modlist.txt"), "+M\r\n"));
        var second = LoadOrderIndexes.For(spec);
        Assert.NotSame(first, second);
        Assert.Equal("A.esp", Winner(await second));
    }

    /// <summary>M3c test 3: the profile's plugins reordered in MO2 (plugins.txt and loadorder.txt rewritten, same names,
    /// same sizes): a miss, and the rebuilt index holds the new order and its winner.</summary>
    [Fact]
    public async Task M3c_3_a_reordered_profile_is_a_new_index_in_the_new_order()
    {
        var spec = Spec(null);
        var first = LoadOrderIndexes.For(spec);
        Assert.Equal("C.esp", Winner(await first));

        Retry(() => File.WriteAllLines(ProfileFile("plugins.txt"), new[] { "*Base.esm", "*C.esp", "*A.esp" }));
        Retry(() => File.WriteAllLines(ProfileFile("loadorder.txt"), new[] { "Base.esm", "C.esp", "A.esp" }));
        var second = LoadOrderIndexes.For(spec);
        Assert.NotSame(first, second);
        var index = await second;
        Assert.Equal(new[] { "Base.esm", "C.esp", "A.esp" }, index.Plugins);
        Assert.Equal("A.esp", Winner(index));
    }

    /// <summary>M3c test 5: a hit does not read the load order: <see cref="LoadOrderIndexes.OrderReadsHere"/> (the count of
    /// <c>PathsOf</c> calls <c>For</c> made on this thread) does not move across a lookup that returns the kept index.</summary>
    [Fact]
    public async Task M3c_5_a_hit_does_not_read_the_order()
    {
        foreach (var spec in new[] { Spec(Candidate("Base.esm", "A.esp", "C.esp")), Spec(null) })
        {
            var first = LoadOrderIndexes.For(spec);
            await first;
            int before = LoadOrderIndexes.OrderReadsHere;
            var again = LoadOrderIndexes.For(spec);
            int reads = LoadOrderIndexes.OrderReadsHere - before;
            Assert.Same(first, again);
            Assert.Equal(0, reads);
        }
    }

    /// <summary>M3d test 1 (RM3c-2): the first lookup of a candidate order hashes no plugin on the calling thread
    /// (<see cref="HarnessOrderCli.HashesHere"/>, the count of plugin files the order reader hashed on this thread, does not
    /// move across the call; the three plugins are new files, so the reader's store holds none of them), and the index it
    /// hands back is the same answer as before: C.esp wins the contested static.</summary>
    [Fact]
    public async Task M3d_1_a_first_candidate_lookup_hashes_nothing_on_the_calling_thread()
    {
        var spec = Spec(Candidate("Base.esm", "A.esp", "C.esp"));
        int before = HarnessOrderCli.HashesHere;
        var first = LoadOrderIndexes.For(spec);
        int hashed = HarnessOrderCli.HashesHere - before;
        Assert.Equal(0, hashed);
        Assert.Equal("C.esp", Winner(await first));
    }

    /// <summary>M3d test 2a (RM3c-1 a): the profile's lists name D.esp, ticked, and no folder has it when the index is built;
    /// then D.esp (with its own version of the contested static) appears in the game's Data folder and no list file changes:
    /// a miss, and the rebuilt index loads D.esp last, so D.esp wins.</summary>
    [Fact]
    public async Task M3d_2a_a_named_plugin_that_appears_later_is_a_new_index_with_it()
    {
        Retry(() => File.WriteAllLines(ProfileFile("plugins.txt"), new[] { "*Base.esm", "*A.esp", "*C.esp", "*D.esp" }));
        Retry(() => File.WriteAllLines(ProfileFile("loadorder.txt"), new[] { "Base.esm", "A.esp", "C.esp", "D.esp" }));
        var spec = Spec(null);
        var first = LoadOrderIndexes.For(spec);
        Assert.Equal("C.esp", Winner(await first));

        WritePlugin("D", overrideBase: true);
        var second = LoadOrderIndexes.For(spec);
        Assert.NotSame(first, second);
        var index = await second;
        Assert.Equal(new[] { "Base.esm", "A.esp", "C.esp", "D.esp" }, index.Plugins);
        Assert.Equal("D.esp", Winner(index));
    }

    /// <summary>M3d test 2b (RM3c-1 b): MO2's folder settings changed. The mod list enables M from the start, but with no
    /// ModOrganizer.ini the mods folder is the instance's own, which has no M, so the Data copy of C.esp wins. Then
    /// ModOrganizer.ini moves the mods folder to one whose M holds a C.esp without the override, and nothing else changes: a
    /// miss, and the rebuilt index's winner is A.esp.</summary>
    [Fact]
    public async Task M3d_2b_moved_mod_folder_settings_are_a_new_index_with_the_new_winner()
    {
        var modC = new SkyrimMod(new ModKey("C", ModType.Plugin), Rel);
        modC.Statics.Add(new Static(new FormKey(modC.ModKey, 0x800), Rel) { EditorID = "OwnC" });
        var mods2 = Directory.CreateDirectory(Path.Combine(_root, "mods2")).FullName;
        var modDir = Directory.CreateDirectory(Path.Combine(mods2, "M")).FullName;
        modC.BeginWrite.ToPath(Path.Combine(modDir, "C.esp")).WithLoadOrder(_base).Write();
        Retry(() => File.WriteAllText(ProfileFile("modlist.txt"), "+M\r\n"));
        var spec = Spec(null);
        var first = LoadOrderIndexes.For(spec);
        Assert.Equal("C.esp", Winner(await first));

        Retry(() => File.WriteAllText(Path.Combine(_instance, "ModOrganizer.ini"), "[Settings]\r\nmod_directory=" + mods2.Replace('\\', '/') + "\r\n"));
        var second = LoadOrderIndexes.For(spec);
        Assert.NotSame(first, second);
        Assert.Equal("A.esp", Winner(await second));
    }

    /// <summary>M3d test 3a (RM3c-3): C.esp switched off in MO2, which rewrites only plugins.txt: a miss, and the rebuilt index
    /// holds Base.esm and A.esp, so A.esp wins.</summary>
    [Fact]
    public async Task M3d_3a_a_plugin_switched_off_in_plugins_txt_alone_is_a_new_index_without_it()
    {
        var spec = Spec(null);
        var first = LoadOrderIndexes.For(spec);
        Assert.Equal("C.esp", Winner(await first));

        Retry(() => File.WriteAllLines(ProfileFile("plugins.txt"), new[] { "*Base.esm", "*A.esp", "C.esp" }));
        var second = LoadOrderIndexes.For(spec);
        Assert.NotSame(first, second);
        var index = await second;
        Assert.Equal(new[] { "Base.esm", "A.esp" }, index.Plugins);
        Assert.Equal("A.esp", Winner(index));
    }

    /// <summary>M3d test 3b (RM3c-3): the plugins reordered in loadorder.txt alone (plugins.txt unchanged): a miss, and the
    /// rebuilt index holds Base.esm, C.esp, A.esp, so A.esp wins.</summary>
    [Fact]
    public async Task M3d_3b_a_reorder_in_loadorder_txt_alone_is_a_new_index_in_the_new_order()
    {
        var spec = Spec(null);
        var first = LoadOrderIndexes.For(spec);
        Assert.Equal("C.esp", Winner(await first));

        Retry(() => File.WriteAllLines(ProfileFile("loadorder.txt"), new[] { "Base.esm", "C.esp", "A.esp" }));
        var second = LoadOrderIndexes.For(spec);
        Assert.NotSame(first, second);
        var index = await second;
        Assert.Equal(new[] { "Base.esm", "C.esp", "A.esp" }, index.Plugins);
        Assert.Equal("A.esp", Winner(index));
    }

    /// <summary>CB1-1: the candidate [Base.esm, A.esp, C.esp] is warmed through <c>For</c>; then the SAME file is rewritten by
    /// <paramref name="rewrite"/> and its write time advanced 5 s, so its names still map to the same three files. Returns the
    /// sentence the direct validator (<see cref="LoadOrderIndexes.PathsOf(LoadOrderSpec)"/>, the one owner) refuses the
    /// rewritten candidate with, and what the second <c>For</c> gave: its refusal, or what it returned instead.</summary>
    async Task<(string Expected, string Got)> WarmThenRewrite(Action<string> rewrite)
    {
        var path = Candidate("Base.esm", "A.esp", "C.esp");
        var spec = Spec(path);
        var first = LoadOrderIndexes.For(spec);
        var kept = await first;
        rewrite(path);
        File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddSeconds(5));
        var direct = Record.Exception(() => LoadOrderIndexes.PathsOf(spec));
        Assert.True(direct is InvalidOperationException, $"the direct validator did not refuse the rewritten candidate: {direct?.GetType().Name ?? "no refusal"}");
        var second = LoadOrderIndexes.For(spec);
        var refused = await Record.ExceptionAsync(() => second);
        if (refused is not null) return (direct!.Message, refused.Message);
        var index = await second;
        return (direct!.Message, $"no refusal: For returned {(ReferenceEquals(first, second) ? "the same task" : "a task")} whose index is "
            + $"{(ReferenceEquals(kept, index) ? "the old one" : "another")}, plugins [{string.Join(", ", index.Plugins)}]");
    }

    [Fact]
    public async Task CB1_1a_a_kept_candidate_rewritten_to_list_a_plugin_twice_is_refused_as_PathsOf_refuses_it()
    {
        var (expected, got) = await WarmThenRewrite(_ => Candidate("Base.esm", "A.esp", "C.esp", "A.esp"));
        Assert.Equal(expected, got);
    }

    [Fact]
    public async Task CB1_1b_a_kept_candidate_rewritten_to_name_a_missing_plugin_is_refused_as_PathsOf_refuses_it()
    {
        var (expected, got) = await WarmThenRewrite(_ => Candidate("Base.esm", "A.esp", "C.esp", "Missing.esp"));
        Assert.Equal(expected, got);
    }

    [Fact]
    public async Task CB1_1c_a_kept_candidate_rewritten_for_another_base_profile_is_refused_as_PathsOf_refuses_it()
    {
        var (expected, got) = await WarmThenRewrite(path => Retry(() =>
            new CandidateFile(ConfigurationIdentity.CurrentSchema, "test", "WrongProfile", new[] { "Base.esm", "A.esp", "C.esp" }, null, Array.Empty<string>(), null).Write(path)));
        Assert.Equal(expected, got);
    }

    /// <summary>CB1-1 CONTROL (green before and after the fix): an unchanged valid candidate is a hit that reads no order and
    /// hashes nothing on the caller.</summary>
    [Fact]
    public async Task CB1_1d_control_an_unchanged_candidate_is_a_hit_with_no_order_read_and_no_hash_on_the_caller()
    {
        var spec = Spec(Candidate("Base.esm", "A.esp", "C.esp"));
        var first = LoadOrderIndexes.For(spec);
        await first;
        int reads = LoadOrderIndexes.OrderReadsHere, hashes = HarnessOrderCli.HashesHere;
        var again = LoadOrderIndexes.For(spec);
        Assert.Equal(0, LoadOrderIndexes.OrderReadsHere - reads);
        Assert.Equal(0, HarnessOrderCli.HashesHere - hashes);
        Assert.Same(first, again);
    }

    /// <summary>CB1-1 CONTROL (green before and after the fix): the candidate rewritten with the same content and a newer write
    /// time is read again (one order read, no hash on the caller) and ends as the same index; the next lookup is a hit again.</summary>
    [Fact]
    public async Task CB1_1e_control_a_candidate_rewritten_with_the_same_content_ends_as_the_same_index()
    {
        var path = Candidate("Base.esm", "A.esp", "C.esp");
        var spec = Spec(path);
        var kept = await LoadOrderIndexes.For(spec);
        Candidate("Base.esm", "A.esp", "C.esp");
        File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddSeconds(5));
        int reads = LoadOrderIndexes.OrderReadsHere, hashes = HarnessOrderCli.HashesHere;
        var second = LoadOrderIndexes.For(spec);
        Assert.Equal(1, LoadOrderIndexes.OrderReadsHere - reads);
        Assert.Equal(0, HarnessOrderCli.HashesHere - hashes);
        Assert.Same(kept, await second);
        reads = LoadOrderIndexes.OrderReadsHere;
        Assert.Same(kept, await LoadOrderIndexes.For(spec));
        Assert.Equal(0, LoadOrderIndexes.OrderReadsHere - reads);
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}
