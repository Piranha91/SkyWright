using System.Security.Cryptography;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Core;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>A synthetic MO2 instance for writing into an existing plugin: the game's Skyrim.esm and a loose plugin in the
/// game's Data folder, a master in WorldMod placing one reference, EditMe.esp in EditMod overriding that reference (the
/// plugin a write goes into), a copy of Skyrim.esm in a mod folder, a Creation Club file the game's Skyrim.ccc lists,
/// a plugin not enabled, a read-only one and one another program holds open. One per test: writes change it.</summary>
public sealed class EditWorld : IDisposable
{
    internal static readonly ModKey Master = new("SwAeWorld", ModType.Master);
    internal static readonly FormKey Ref = new(Master, 0x810);
    internal static readonly FormKey Cell = new(Master, 0x802);
    internal static readonly Vec3 Pos = new(512f, -256f, 64f);
    internal static readonly Vec3 Rot = new(0.25f, -0.4f, 4.78319f);
    internal static readonly FormKey Ref2 = new(Master, 0x811);
    internal static readonly Vec3 Pos2 = new(-128f, 300f, 32f);
    internal static readonly FormKey Ref3 = new(Master, 0x812);
    internal static readonly Vec3 Pos3 = new(640f, 64f, 16f);
    internal const string Edit = "EditMe.esp";
    internal const string Later = "Later.esp";
    internal const string Cc = "ccBGSSSE001-Fish.esm";

    public string Root { get; } = Path.Combine(Path.GetTempPath(), "sw-allowedit-" + Guid.NewGuid().ToString("N"));
    public string Instance => Path.Combine(Root, "instance");
    public string Mods => Path.Combine(Instance, "mods");
    public string Overwrite => Path.Combine(Instance, "overwrite");
    public string Game => Path.Combine(Root, "game");
    public string DataDir => Path.Combine(Game, "Data");
    public string Profile => Path.Combine(Instance, "profiles", "SW-AllowEdit");
    public string EditPath => Path.Combine(Mods, "EditMod", Edit);
    public string Path_(string mod, string plugin) => Path.Combine(Mods, mod, plugin);

    public EditWorld()
    {
        Directory.CreateDirectory(Profile); Directory.CreateDirectory(Mods); Directory.CreateDirectory(DataDir); Directory.CreateDirectory(Overwrite);
        var skyrim = new SkyrimMod(new ModKey("Skyrim", ModType.Master), SkyrimRelease.SkyrimSE);
        Save(skyrim, DataDir);
        var m = new SkyrimMod(Master, SkyrimRelease.SkyrimSE);
        var stat = new Static(new FormKey(Master, 0x801), SkyrimRelease.SkyrimSE) { EditorID = "SwAeStatic" };
        m.Statics.Add(stat);
        var cell = new Cell(Cell, SkyrimRelease.SkyrimSE) { EditorID = "SwAeCell", Flags = Mutagen.Bethesda.Skyrim.Cell.Flag.IsInteriorCell };
        var placed = new PlacedObject(Ref, SkyrimRelease.SkyrimSE)
        {
            EditorID = "SwAeRef", Base = stat.ToNullableLink<IPlaceableObjectGetter>(),
            Placement = new Placement { Position = new P3Float(1, 2, 3), Rotation = new P3Float(0, 0, 0) },
        };
        cell.Temporary.Add(placed);
        var placed2 = new PlacedObject(Ref2, SkyrimRelease.SkyrimSE)
        {
            EditorID = "SwAeRef2", Base = stat.ToNullableLink<IPlaceableObjectGetter>(),
            Placement = new Placement { Position = new P3Float(4, 5, 6), Rotation = new P3Float(0, 0, 0) },
        };
        cell.Temporary.Add(placed2);
        var placed3 = new PlacedObject(Ref3, SkyrimRelease.SkyrimSE)
        {
            EditorID = "SwAeRef3", Base = stat.ToNullableLink<IPlaceableObjectGetter>(),
            Placement = new Placement { Position = new P3Float(7, 8, 9), Rotation = new P3Float(0, 0, 0) },
        };
        cell.Temporary.Add(placed3);
        PutCell(m, cell);
        Save(m, Dir("WorldMod"));
        // the plugin a write goes into: it moves the reference to Pos/Rot (and the second one to Pos2), and has a record of its own
        var edit = new SkyrimMod(ModKey.FromFileName(Edit), SkyrimRelease.SkyrimSE);
        edit.Statics.Add(new Static(new FormKey(edit.ModKey, 0x800), SkyrimRelease.SkyrimSE) { EditorID = "EditMeOwn" });
        var over = cell.DeepCopy(); over.Temporary.Clear();
        var moved = placed.DeepCopy(); moved.Placement = new Placement { Position = new P3Float(Pos.X, Pos.Y, Pos.Z), Rotation = new P3Float(Rot.X, Rot.Y, Rot.Z) };
        over.Temporary.Add(moved);
        var moved2 = placed2.DeepCopy(); moved2.Placement = new Placement { Position = new P3Float(Pos2.X, Pos2.Y, Pos2.Z), Rotation = new P3Float(Rot.X, Rot.Y, Rot.Z) };
        over.Temporary.Add(moved2);
        var moved3 = placed3.DeepCopy(); moved3.Placement = new Placement { Position = new P3Float(Pos3.X, Pos3.Y, Pos3.Z), Rotation = new P3Float(Rot.X, Rot.Y, Rot.Z) };
        over.Temporary.Add(moved3);
        PutCell(edit, over);
        Save(edit, Dir("EditMod"), Master);
        // Later.esp loads after EditMe.esp and places the second reference where EditMe.esp does: it wins that one only
        var later = new SkyrimMod(ModKey.FromFileName(Later), SkyrimRelease.SkyrimSE);
        var laterCell = cell.DeepCopy(); laterCell.Temporary.Clear(); laterCell.Temporary.Add(moved2.DeepCopy());
        PutCell(later, laterCell);
        Save(later, Dir("LaterMod"), Master);
        // the plugins refused for what they are, not what they hold: a record of their own each
        foreach (var (mod, name) in new[] { ("ReadOnlyMod", "ReadOnly.esp"), ("LockedMod", "Locked.esp"), ("OffMod", "OffOrder.esp") })
        {
            var p = new SkyrimMod(ModKey.FromFileName(name), SkyrimRelease.SkyrimSE);
            p.Statics.Add(new Static(new FormKey(p.ModKey, 0x800), SkyrimRelease.SkyrimSE) { EditorID = "Own" + Path.GetFileNameWithoutExtension(name) });
            Save(p, Dir(mod), Master);
        }
        var loose = new SkyrimMod(ModKey.FromFileName("DataLoose.esp"), SkyrimRelease.SkyrimSE);
        loose.Statics.Add(new Static(new FormKey(loose.ModKey, 0x800), SkyrimRelease.SkyrimSE) { EditorID = "OwnDataLoose" });
        Save(loose, DataDir, Master);
        Save(new SkyrimMod(ModKey.FromFileName(Cc), SkyrimRelease.SkyrimSE), Dir("CcCopy"));
        Save(new SkyrimMod(new ModKey("Skyrim", ModType.Master), SkyrimRelease.SkyrimSE), Dir("CleanedMasters"));
        File.WriteAllText(Path.Combine(Game, "Skyrim.ccc"), Cc + "\r\n");
        File.WriteAllText(Path.Combine(Instance, "ModOrganizer.ini"),
            "[General]\ngameName=Skyrim Special Edition\nselected_profile=@ByteArray(SW-AllowEdit)\ngamePath=@ByteArray(" + Game.Replace(@"\", @"\\") + ")\n");
        var active = new[] { Master.FileName.String, Cc, Edit, Later, "ReadOnly.esp", "Locked.esp", "DataLoose.esp" };
        File.WriteAllText(Path.Combine(Profile, "loadorder.txt"), "# header\r\nSkyrim.esm\r\n" + string.Join("\r\n", active) + "\r\nOffOrder.esp\r\n");
        File.WriteAllText(Path.Combine(Profile, "plugins.txt"), string.Concat(active.Select(a => "*" + a + "\r\n")) + "OffOrder.esp\r\n");
        File.WriteAllText(Path.Combine(Profile, "modlist.txt"), "# header\r\n+OffMod\r\n+LockedMod\r\n+ReadOnlyMod\r\n+LaterMod\r\n+EditMod\r\n+CcCopy\r\n+CleanedMasters\r\n+WorldMod\r\n");
    }

    /// <summary>Add a plugin in its own mod folder to the end of the load order, enabled (a test's extra mod).</summary>
    public void Enable(string mod, string plugin)
    {
        File.AppendAllText(Path.Combine(Profile, "loadorder.txt"), plugin + "\r\n");
        File.AppendAllText(Path.Combine(Profile, "plugins.txt"), "*" + plugin + "\r\n");
        var list = File.ReadAllText(Path.Combine(Profile, "modlist.txt")).Replace("# header\r\n", "# header\r\n+" + mod + "\r\n");
        File.WriteAllText(Path.Combine(Profile, "modlist.txt"), list);
    }

    /// <summary>A plugin with one record of its own, mastered on the world's master, written to <paramref name="dir"/>.</summary>
    public static void OwnPlugin(string dir, string name)
    {
        var p = new SkyrimMod(ModKey.FromFileName(name), SkyrimRelease.SkyrimSE);
        p.Statics.Add(new Static(new FormKey(p.ModKey, 0x800), SkyrimRelease.SkyrimSE) { EditorID = "Own" + Path.GetFileNameWithoutExtension(name) });
        Directory.CreateDirectory(dir);
        Save(p, dir, Master);
    }

    string Dir(string mod) { var d = Path.Combine(Mods, mod); Directory.CreateDirectory(d); return d; }

    static void PutCell(SkyrimMod mod, Cell cell)
    {
        var block = new CellBlock { BlockNumber = 2, GroupType = GroupTypeEnum.InteriorCellBlock };
        var sub = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        sub.Cells.Add(cell); block.SubBlocks.Add(sub); mod.Cells.Records.Add(block);
    }

    static void Save(SkyrimMod mod, string dir, params ModKey[] masters) =>
        mod.BeginWrite.ToPath(Path.Combine(dir, mod.ModKey.FileName)).WithLoadOrder(masters)
            .WithKnownMasters(masters.Select(k => new KeyedMasterStyle(k, MasterStyle.Full)).ToArray()).Write();

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(Root, true);
        }
        catch { /* best effort */ }
    }
}

/// <summary>The owner's rulings, decisions rows 161 and 180: with Allow editing off every route into an existing plugin
/// leaves it byte-identical and says so in one sentence; with it on the plugin ends up exactly as a new patch of the same
/// edits merged into it, nothing else in its mod folder changes but MO2's meta.ini marker, and the read-back passes; the
/// backup is made and compared before the first byte changes, never overwrites one, and a backup that cannot be made
/// stops the write; Auto backups off writes none and says so; the refusals that hold with the switch on; undo returns the
/// plugin to its original bytes; the settings default as ruled and survive a restart.</summary>
[Trait("tier", "integration")]
public sealed class ExistingPluginWriteTests : IDisposable
{
    readonly EditWorld _w = new();
    public void Dispose() => _w.Dispose();

    static readonly EditingSettings On = new(AllowEditing: true, AutoBackups: true);
    static readonly EditingSettings OnNoBackups = new(AllowEditing: true, AutoBackups: false);
    static readonly EditingSettings Off = new();

    WriteTarget Target() => new(_w.Instance, "SW-AllowEdit", _w.DataDir, Path.Combine(_w.Root, "out"));
    string BackupDir => Path.Combine(_w.Instance, ExistingPlugin.BackupFolder, "EditMod");

    /// <summary>The backups in <see cref="BackupDir"/>, without the record of a write under way that stands beside them.</summary>
    string[] Backups() => Directory.GetFiles(BackupDir, "*.backup.*");

    PatchWriter Writer()
    {
        Directory.CreateDirectory(Path.Combine(_w.Root, "out"));
        return PatchWriter.OpenInProcess(Target(), Path.Combine(_w.Root, "hcdata-" + Guid.NewGuid().ToString("N")[..6]), TestCorpus.Path, _ => { });
    }

    static readonly RefPlacementEdit.Pose Before = new(EditWorld.Pos, EditWorld.Rot, 1f);
    static PendingEdit[] Move(float z) => [new PendingEdit(EditWorld.Ref, Before, new RefPlacementEdit.Pose(new Vec3(EditWorld.Pos.X, EditWorld.Pos.Y, z), EditWorld.Rot, 1f))];

    static readonly RefPlacementEdit.Pose Before2 = new(EditWorld.Pos2, EditWorld.Rot, 1f);
    static PendingEdit Move2(float z) => new(EditWorld.Ref2, Before2, new RefPlacementEdit.Pose(new Vec3(EditWorld.Pos2.X, EditWorld.Pos2.Y, z), EditWorld.Rot, 1f));

    static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    /// <summary>The write route with <paramref name="s"/> as the session's switches (the write reads them itself).</summary>
    internal static async Task<(string Said, PluginEditWrite? Done)> Into(PatchWriter w, IReadOnlyList<PendingEdit> net, string plugin, bool dryRun, EditingSettings s)
    {
        (string Said, PluginEditWrite? Done) r;
        using (EditingSettings.UseForTest(s)) r = await w.CommitIntoAsync(net, plugin, dryRun);
        if (r.Done is { } done) WriteRecord.End(done);   // as the session's recording of the write does
        return r;
    }

    [Fact]
    public async Task The_modder_hears_SkyWrights_sentences_never_the_cores_own_answer()
    {
        await using var w = Writer();
        var (dry, _) = await Into(w, Move(86f), EditWorld.Edit, dryRun: true, On);
        var (said, done) = await Into(w, Move(87f), EditWorld.Edit, dryRun: false, On);
        Assert.NotNull(done);
        foreach (var text in new[] { dry, said })
        {
            Assert.DoesNotContain("IN PLACE", text);
            Assert.DoesNotContain("houseCARL", text);
            Assert.DoesNotContain("ORIGINAL", text);
        }
        Assert.StartsWith($"Dry run: 1 object(s) would be written into {EditWorld.Edit} itself, after a backup.", dry);
        Assert.StartsWith($"Backed up {EditWorld.Edit} to ", said);
    }

    [Fact]
    public void A_master_the_write_adds_is_said_in_the_modders_words()
    {
        Assert.Equal("", PatchWriter.MastersNote(EditWorld.Edit, ["Skyrim.esm", "SwAeWorld.esm"], ["Skyrim.esm", "SwAeWorld.esm"]));
        Assert.Equal($"{EditWorld.Edit} now also lists Dawnguard.esm as a master, so keep Dawnguard.esm enabled and loading before {EditWorld.Edit}.",
                     PatchWriter.MastersNote(EditWorld.Edit, ["Skyrim.esm"], ["Skyrim.esm", "Dawnguard.esm"]));
    }

    [Fact]
    public async Task The_switch_is_read_at_the_binder_so_no_route_into_a_plugin_skips_it()
    {
        var before = Sha(_w.EditPath);
        using var lib = HousecarlLibrary.Open(Target(), Path.Combine(_w.Root, "hcdata-gate"), TestCorpus.Path);
        var op = new Dictionary<string, object?> { ["formid"] = EditWorld.Ref.ToString(), ["field_path"] = "Placement.Position", ["value"] = "1,2,3" };
        var args = new Dictionary<string, object?> { ["ops"] = new[] { op }, ["dry_run"] = false, ["in_place"] = EditWorld.Edit, ["acknowledge"] = true };
        using (EditingSettings.UseForTest(Off))
        {
            var ex = await Record.ExceptionAsync(() => lib.CallEditingAsync(args));
            Assert.Equal(ExistingPlugin.Off(EditWorld.Edit), ex?.Message);
            // a route that hands the write its own "on" settings is still refused where the write is made
            ex = await Record.ExceptionAsync(() => ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref], _ => lib.CallEditingAsync(args)));
            Assert.Equal(ExistingPlugin.Off(EditWorld.Edit), ex?.Message);
        }
        Assert.Equal(before, Sha(_w.EditPath));
        Assert.Empty(Directory.Exists(BackupDir) ? Backups() : []);
    }

    [Fact]
    public void A_damaged_settings_file_is_said_once_not_silently_defaulted()
    {
        var path = Path.Combine(_w.Root, EditingSettings.FileName);
        File.WriteAllText(path, "{ not json");
        var store = new EditingSettingsStore(path);
        Assert.Equal(new EditingSettings(), store.Current);
        var note = store.TakeNote();
        Assert.NotNull(note);
        Assert.Contains(path, note);
        Assert.Contains("Allow editing is off", note);
        Assert.Null(store.TakeNote());                                             // said once
        Assert.Null(new EditingSettingsStore(Path.Combine(_w.Root, "none.json")).TakeNote());   // a missing file is the defaults, said by no one
    }

    [Fact]
    public async Task A_second_write_into_a_plugin_while_one_runs_is_refused()
    {
        var gate = new TaskCompletionSource();
        bool reached = false;
        var first = ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref], async _ => { reached = true; await gate.Task; return "wrote"; });
        Assert.True(reached);
        bool second = false;
        var ex = await Record.ExceptionAsync(() => ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref], _ => { second = true; return Task.FromResult("wrote"); }));
        Assert.Equal(ExistingPlugin.Busy(EditWorld.Edit), ex?.Message);
        Assert.False(second, "the second write ran");
        gate.SetResult();
        WriteRecord.End((await first).Done!);
        Assert.Single(Backups());     // the refused one made no backup
        // and once the first is done, the next one may run
        var (_, again) = await ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref], _ => Task.FromResult("wrote"));
        Assert.NotNull(again);
    }

    [Fact]
    public void A_backup_copy_that_does_not_hold_the_plugins_bytes_is_removed_and_stops_the_write()
    {
        var before = Sha(_w.EditPath);
        var (made, why) = ExistingPlugin.Backup(_w.EditPath, BackupDir, new DateTime(2026, 12, 1, 9, 30, 5), afterCopy: f => File.AppendAllText(f, "spoiled"));
        Assert.Null(made);
        Assert.StartsWith($"The backup of {EditWorld.Edit} could not be made (the copy does not hold the same bytes as the plugin)", why);
        Assert.Empty(Backups());        // the spoiled copy is gone
        Assert.Equal(before, Sha(_w.EditPath));
    }

    [Fact]
    public async Task A_plugin_open_in_another_program_at_the_write_is_refused_before_anything_changes()
    {
        var before = Sha(_w.EditPath);
        bool wrote = false;
        Exception? ex;
        using (new FileStream(_w.EditPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            ex = await Record.ExceptionAsync(() => ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref], _ => { wrote = true; return Task.FromResult("wrote"); }));
        Assert.Equal(ExistingPlugin.Open(EditWorld.Edit), ex?.Message);
        Assert.False(wrote, "the write ran on a plugin another program holds");
        Assert.Equal(before, Sha(_w.EditPath));
        Assert.False(Directory.Exists(BackupDir) && Backups().Length > 0, "a refused write left a backup");
    }

    [Fact]
    public void A_mod_folder_that_is_a_junction_to_elsewhere_is_outside_the_instance()
    {
        var elsewhere = Path.Combine(_w.Root, "elsewhere");
        EditWorld.OwnPlugin(elsewhere, "Linked.esp");
        Junction(Path.Combine(_w.Mods, "LinkedMod"), elsewhere);
        _w.Enable("LinkedMod", "Linked.esp");
        // refused (the owner has not ruled otherwise), saying the mod folder leads elsewhere and where
        Assert.Equal(ExistingPlugin.LeadsElsewhere("Linked.esp", Path.Combine(_w.Mods, "LinkedMod"), ExistingPlugin.RealPath(elsewhere)),
                     ExistingPlugin.Resolve(Target(), "Linked.esp", On).Refusal);
        Assert.Contains(ExistingPlugin.RealPath(elsewhere), ExistingPlugin.Resolve(Target(), "Linked.esp", On).Refusal);
        // an instance reached through a junction is still itself: its own mods are inside
        var link = Path.Combine(_w.Root, "instance-link");
        Junction(link, _w.Instance);
        var viaLink = new WriteTarget(link, "SW-AllowEdit", _w.DataDir, Path.Combine(_w.Root, "out"));
        var (path, why) = ExistingPlugin.Resolve(viaLink, EditWorld.Edit, On);
        Assert.Null(why);
        Assert.NotNull(path);
    }

    /// <summary>A directory junction at <paramref name="at"/> to <paramref name="target"/> (NTFS makes one without rights).</summary>
    static void Junction(string at, string target)
    {
        var mk = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{at}\" \"{target}\"")
                                                  { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        mk.StandardOutput.ReadToEnd();
        mk.WaitForExit();
        Assert.True(mk.ExitCode == 0 && Directory.Exists(at), "the test could not make a junction on this machine's temp folder");
    }

    [Fact]
    public void Write_to_goes_back_to_a_new_patch_when_the_staged_objects_change()
    {
        var c = new WriteToChoice();
        c.Choose(EditWorld.Edit, [EditWorld.Ref]);
        Assert.False(c.Follow([EditWorld.Ref]));                 // the same objects: the choice stays
        Assert.Equal(EditWorld.Edit, c.Plugin);
        Assert.True(c.Follow([EditWorld.Ref, EditWorld.Ref2]));  // one more staged: back to a new patch
        Assert.Null(c.Plugin);
        c.Choose(EditWorld.Edit, [EditWorld.Ref, EditWorld.Ref2]);
        Assert.True(c.Follow([EditWorld.Ref2]));                 // one fewer: back to a new patch too
        Assert.Null(c.Plugin);
        Assert.False(c.Follow([]));                              // a new patch stays a new patch
    }

    [Fact]
    public async Task Only_each_objects_winning_plugin_is_written_into_checked_before_any_byte_changes()
    {
        var later = _w.Path_("LaterMod", EditWorld.Later);
        var (e0, l0) = (Sha(_w.EditPath), Sha(later));
        await using var w = Writer();
        // the second reference is placed in game by Later.esp, which loads after EditMe.esp: the whole write is refused, naming it
        var ex = await Record.ExceptionAsync(() => Into(w, [.. Move(84f), Move2(40f)], EditWorld.Edit, dryRun: false, On));
        Assert.Equal(ExistingPlugin.NotWinner(EditWorld.Ref2.ToString(), EditWorld.Edit, EditWorld.Later), ex?.Message);
        // Later.esp does not hold the first reference at all: SkyWright's sentence, not the core's own words
        ex = await Record.ExceptionAsync(() => Into(w, Move(85f), EditWorld.Later, dryRun: false, On));
        Assert.Equal(ExistingPlugin.NotWinner(EditWorld.Ref.ToString(), EditWorld.Later, EditWorld.Edit), ex?.Message);
        Assert.DoesNotContain("default patch lane", ex?.Message ?? "");
        Assert.Equal((e0, l0), (Sha(_w.EditPath), Sha(later)));
        Assert.False(Directory.Exists(Path.Combine(_w.Instance, ExistingPlugin.BackupFolder)), "a refused write made a backup");
        // the winner itself takes the write
        var (_, done) = await Into(w, [Move2(41f)], EditWorld.Later, dryRun: false, On);
        Assert.NotNull(done);
        Assert.Equal(e0, Sha(_w.EditPath));
    }

    Dictionary<string, string> Folder(string dir) => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
        .ToDictionary(f => Path.GetRelativePath(dir, f), Sha, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void The_settings_default_as_ruled_and_survive_a_restart()
    {
        var path = Path.Combine(_w.Root, EditingSettings.FileName);
        Assert.Equal((new EditingSettings(false, true), (string?)null), EditingSettings.Load(path));          // no file
        File.WriteAllText(path, "{}");
        Assert.Equal(new EditingSettings(false, true), EditingSettings.Load(path).Settings);                  // no values
        Assert.False(new EditingSettings().AllowEditing); Assert.True(new EditingSettings().AutoBackups);
        Assert.Null(EditingSettings.Save(path, new EditingSettings(AllowEditing: true, AutoBackups: false)));
        Assert.Equal(new EditingSettings(true, false), EditingSettings.Load(path).Settings);                  // a restart reads them back
        File.WriteAllText(path, "{ not json");
        var (s, note) = EditingSettings.Load(path);
        Assert.Equal(new EditingSettings(false, true), s);
        Assert.NotNull(note);
    }

    [Fact]
    public async Task With_the_switch_off_every_route_into_an_existing_plugin_leaves_it_byte_identical_and_says_the_sentence()
    {
        var before = Sha(_w.EditPath);
        await using var w = Writer();
        foreach (var dry in new[] { false, true })
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Into(w, Move(70f), EditWorld.Edit, dry, Off));
            Assert.Equal(ExistingPlugin.Off(EditWorld.Edit), ex.Message);
        }
        Assert.Equal("Writing into an existing plugin is off; turn on Allow editing under Advanced on the Start page to write into EditMe.esp.", ExistingPlugin.Off(EditWorld.Edit));
        // houseCARL's in-place routes, called the way every other caller calls them: apply, forward, remove
        using var lib = HousecarlLibrary.Open(Target(), Path.Combine(_w.Root, "hcdata-off"), TestCorpus.Path);
        var op = new Dictionary<string, object?> { ["formid"] = EditWorld.Ref.ToString(), ["field_path"] = "Placement.Position", ["value"] = "1,2,3" };
        foreach (var (tool, args) in new (string, Dictionary<string, object?>)[]
        {
            (ToolNames.Apply, new() { ["ops"] = new[] { op }, ["in_place"] = EditWorld.Edit, ["acknowledge"] = true }),
            (ToolNames.Forward, new() { ["formids"] = new[] { EditWorld.Ref.ToString() }, ["source"] = EditWorld.Master.FileName.String, ["in_place"] = EditWorld.Edit, ["acknowledge"] = true }),
            (ToolNames.Remove, new() { ["formids"] = new[] { EditWorld.Ref.ToString() }, ["in_place"] = EditWorld.Edit, ["acknowledge"] = true }),
            (ToolNames.Apply, new() { ["ops"] = new[] { op }, ["acknowledge"] = true }),
        })
        {
            var ex = Assert.Throws<InvalidOperationException>(() => lib.Invoke(tool, args));
            Assert.Equal(SkyWright.Patch.HousecarlCalls.InPlaceRefusal(tool, args.GetValueOrDefault("in_place")), ex.Message);
            Assert.Contains("Allow editing", ex.Message);
            Assert.Contains("Advanced on the Start page", ex.Message);
        }
        Assert.Equal(before, Sha(_w.EditPath));
        Assert.False(Directory.Exists(Path.Combine(_w.Instance, ExistingPlugin.BackupFolder)), "a refused write made a backup");
    }

    [Fact]
    public async Task With_it_on_the_plugin_holds_a_new_patch_of_the_same_edits_merged_in_and_nothing_else_in_its_mod_folder_changes()
    {
        var original = Path.Combine(_w.Root, "original", EditWorld.Edit);      // the same file name: a plugin's records are keyed by it
        Directory.CreateDirectory(Path.GetDirectoryName(original)!);
        File.Copy(_w.EditPath, original);
        var folderBefore = Folder(Path.GetDirectoryName(_w.EditPath)!);
        var edits = Move(77f);
        await using var w = Writer();
        // the same edits as a new patch, for the comparison
        await w.CommitAsync(edits, "SameEdits", dryRun: false, outPath: Path.Combine(_w.Root, "cmp"));
        var patch = Directory.GetFiles(Path.Combine(_w.Root, "cmp"), "SameEdits.esp", SearchOption.AllDirectories).Single();
        var (said, done) = await Into(w, edits, EditWorld.Edit, dryRun: false, On);
        Assert.NotNull(done);
        Assert.Contains($"Backed up {EditWorld.Edit} to ", said);
        Assert.Contains("read back by Mutagen from", said);
        Assert.Contains("each as staged", said);

        using var orig = SkyrimMod.CreateFromBinaryOverlay(original, SkyrimRelease.SkyrimSE);
        using var edited = SkyrimMod.CreateFromBinaryOverlay(_w.EditPath, SkyrimRelease.SkyrimSE);
        using var pat = SkyrimMod.CreateFromBinaryOverlay(patch, SkyrimRelease.SkyrimSE);
        Assert.Equal(orig.ModHeader.MasterReferences.Select(m => m.Master), edited.ModHeader.MasterReferences.Select(m => m.Master));
        var o = orig.EnumerateMajorRecords().ToDictionary(r => r.FormKey);
        var e = edited.EnumerateMajorRecords().ToDictionary(r => r.FormKey);
        var p = pat.EnumerateMajorRecords<IPlacedObjectGetter>().ToDictionary(r => r.FormKey);
        Assert.Equal(o.Keys.OrderBy(k => k.ToString()), e.Keys.OrderBy(k => k.ToString()));
        Assert.Contains(EditWorld.Ref, p.Keys);
        int compared = 0;
        foreach (var (key, rec) in e)
        {
            var want = p.TryGetValue(key, out var fromPatch) ? (IMajorRecordGetter)fromPatch : o[key];
            Assert.True(Same(want, rec), $"{key} in the edited plugin is not {(p.ContainsKey(key) ? "the new patch's" : "the original's")} record");
            compared++;
        }
        Assert.Equal(o.Count, compared);
        var placed = (IPlacedObjectGetter)e[EditWorld.Ref];
        Assert.Equal(77f, placed.Placement!.Position.Z);

        var folderAfter = Folder(Path.GetDirectoryName(_w.EditPath)!);
        var changed = folderAfter.Where(kv => !folderBefore.TryGetValue(kv.Key, out var b) || b != kv.Value).Select(kv => kv.Key).OrderBy(k => k).ToList();
        Assert.Empty(folderBefore.Keys.Except(folderAfter.Keys));
        Assert.Equal(new[] { EditWorld.Edit, "meta.ini" }, changed);
        var meta = File.ReadAllLines(Path.Combine(Path.GetDirectoryName(_w.EditPath)!, "meta.ini")).Where(l => l.Trim().Length > 0).ToList();
        Assert.Equal(2, meta.Count);
        Assert.Equal("[houseCARL]", meta[0]);
        Assert.StartsWith("editedInPlace=", meta[1]);
    }

    /// <summary>Two records are the same when Mutagen's deep equality says so, after a copy out of the binary overlay.</summary>
    static bool Same(IMajorRecordGetter a, IMajorRecordGetter b) =>
        a.GetType().Name == b.GetType().Name && a switch
        {
            IPlacedObjectGetter x => ((IPlacedObjectGetter)b).DeepCopy().Equals(x.DeepCopy()),
            ICellGetter x => SameCell(x, (ICellGetter)b),
            IStaticGetter x => ((IStaticGetter)b).DeepCopy().Equals(x.DeepCopy()),
            _ => false,
        };

    /// <summary>A cell's own fields, without its children (each child is compared as a record of its own).</summary>
    static bool SameCell(ICellGetter a, ICellGetter b)
    {
        var x = a.DeepCopy(); var y = b.DeepCopy();
        x.Temporary.Clear(); y.Temporary.Clear(); x.Persistent.Clear(); y.Persistent.Clear();
        x.Timestamp = y.Timestamp = 0; x.TemporaryTimestamp = y.TemporaryTimestamp = 0; x.PersistentTimestamp = y.PersistentTimestamp = 0;
        return x.Equals(y);
    }

    [Fact]
    public async Task The_backup_exists_and_holds_the_original_bytes_before_the_first_changed_byte()
    {
        var before = File.ReadAllBytes(_w.EditPath);
        bool reached = false;
        var at = new DateTime(2026, 12, 1, 9, 30, 5);
        var ex = await Assert.ThrowsAsync<IOException>(() => ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, dryRun: false, [EditWorld.Ref], _ =>
        {
            // the writer, failing at its first write: by then the backup is on disk with the original bytes
            reached = true;
            var backups = Backups();
            var one = Assert.Single(backups);
            Assert.Equal("EditMe.esp.backup.2026_12_01_09_30_05", Path.GetFileName(one));
            Assert.Equal(before, File.ReadAllBytes(one));
            Assert.Equal(before, File.ReadAllBytes(_w.EditPath));
            throw new IOException("the first write failed");
        }, at));
        Assert.True(reached);
        Assert.Equal("the first write failed", ex.Message);
        Assert.Equal(before, File.ReadAllBytes(_w.EditPath));
        Assert.Empty(Backups());          // the backup of a plugin left untouched is taken back
    }

    /// <summary>A writer that changes the plugin, as the core's swap would, then optionally holds it open and throws.</summary>
    Func<string, Task<string>> ChangesThen(Exception? fail, Action? hold = null) => _ =>
    {
        File.WriteAllBytes(_w.EditPath, [.. File.ReadAllBytes(_w.EditPath), 7]);
        hold?.Invoke();
        if (fail is not null) throw fail;
        return Task.FromResult("wrote");
    };

    [Fact]
    public async Task A_read_back_that_fails_puts_the_plugin_back_from_its_backup_and_says_so()
    {
        var original = File.ReadAllBytes(_w.EditPath);
        var ex = await Record.ExceptionAsync(() => ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref], ChangesThen(null),
            check: _ => throw new InvalidOperationException("the read-back found 000810:SwAeWorld.esm not as staged")));
        Assert.Equal(original, File.ReadAllBytes(_w.EditPath));
        var backup = Assert.Single(Backups());
        Assert.IsNotType<PluginLeftChangedException>(ex);
        Assert.Equal(ExistingPlugin.PutBack(EditWorld.Edit, "the read-back found 000810:SwAeWorld.esm not as staged", backup), ex?.Message);
        Assert.DoesNotContain('\n', ex!.Message);
    }

    [Fact]
    public async Task A_writer_that_fails_after_its_swap_puts_the_plugin_back_from_its_backup_and_says_so()
    {
        var original = File.ReadAllBytes(_w.EditPath);
        var ex = await Record.ExceptionAsync(() => ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref],
            ChangesThen(new IOException("the touched-record check failed"))));
        Assert.Equal(original, File.ReadAllBytes(_w.EditPath));
        var backup = Assert.Single(Backups());
        Assert.Equal(ExistingPlugin.PutBack(EditWorld.Edit, "the touched-record check failed", backup), ex?.Message);
    }

    [Fact]
    public async Task A_restore_that_fails_says_so_names_the_backup_and_keeps_revert_for_that_write()
    {
        var original = File.ReadAllBytes(_w.EditPath);
        FileStream? held = null;
        try
        {
            // the plugin is held open (no delete sharing) after the swap, so putting the backup back cannot replace it
            var ex = await Record.ExceptionAsync(() => ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref],
                ChangesThen(new IOException("the touched-record check failed"), () => held = new FileStream(_w.EditPath, FileMode.Open, FileAccess.Read, FileShare.Read))));
            var left = Assert.IsType<PluginLeftChangedException>(ex);
            var backup = Assert.Single(Backups());
            Assert.Contains(backup, left.Message);
            Assert.Contains("stays changed", left.Message);
            Assert.Contains("Revert", left.Message);
            Assert.DoesNotContain('\n', left.Message);
            Assert.Equal(backup, left.Standing.BackupPath);
            Assert.NotEqual(original, File.ReadAllBytes(_w.EditPath));
            held!.Dispose(); held = null;
            // Revert of that write puts the plugin back
            Assert.StartsWith($"Returned {EditWorld.Edit} to its backup from ", ExistingPlugin.Undo(left.Standing));
            Assert.Equal(original, File.ReadAllBytes(_w.EditPath));
        }
        finally { held?.Dispose(); }
    }

    [Fact]
    public async Task A_failure_after_the_plugin_changed_with_auto_backups_off_says_it_stays_changed_and_keeps_the_write()
    {
        var ex = await Record.ExceptionAsync(() => ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, OnNoBackups, false, [EditWorld.Ref],
            ChangesThen(new IOException("the touched-record check failed"))));
        var left = Assert.IsType<PluginLeftChangedException>(ex);
        Assert.Null(left.Standing.BackupPath);
        Assert.Contains("Auto backups is off", left.Message);
        Assert.Contains("stays changed", left.Message);
        Assert.Equal(ExistingPlugin.Sha(_w.EditPath), left.Standing.HashAfter);
    }

    [Fact]
    public async Task A_backup_has_a_name_the_game_does_not_load_and_a_second_edit_makes_a_second_backup()
    {
        var at = new DateTime(2026, 12, 1, 9, 30, 5);
        var first = File.ReadAllBytes(_w.EditPath);
        var (_, a) = await ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref],
            _ => { File.WriteAllBytes(_w.EditPath, [.. first, 1]); return Task.FromResult("wrote"); }, at);
        WriteRecord.End(a!);
        var second = File.ReadAllBytes(_w.EditPath);
        var (_, b) = await ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref],
            _ => { File.WriteAllBytes(_w.EditPath, [.. second, 2]); return Task.FromResult("wrote"); }, at);   // the same second
        Assert.NotEqual(a!.BackupPath, b!.BackupPath);
        Assert.Equal(first, File.ReadAllBytes(a.BackupPath!));
        Assert.Equal(second, File.ReadAllBytes(b.BackupPath!));
        Assert.Equal(2, Backups().Length);
        foreach (var f in new[] { a.BackupPath!, b.BackupPath! })
        {
            Assert.DoesNotContain(Path.GetExtension(f).ToLowerInvariant(), new[] { ".esp", ".esm", ".esl" });
            Assert.StartsWith(Path.Combine(_w.Instance, ExistingPlugin.BackupFolder) + "\\", f);    // in a subfolder, never Data's root
        }
        Assert.EndsWith("_2", b.BackupPath);
    }

    [Fact]
    public async Task A_backup_that_cannot_be_written_stops_the_write_and_leaves_the_plugin_untouched()
    {
        var before = Sha(_w.EditPath);
        Directory.CreateDirectory(Path.Combine(_w.Instance, ExistingPlugin.BackupFolder));
        File.WriteAllText(BackupDir, "a file where the backup folder goes");
        bool wrote = false;
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref],
            _ => { wrote = true; return Task.FromResult("wrote"); }));
        Assert.False(wrote, "the write ran without a backup");
        Assert.StartsWith($"The backup of {EditWorld.Edit} could not be made (", ex.Message);
        Assert.EndsWith("and try again.", ex.Message);
        Assert.DoesNotContain('\n', ex.Message);
        Assert.Equal(before, Sha(_w.EditPath));
    }

    [Fact]
    public async Task Auto_backups_off_writes_no_backup_and_says_so()
    {
        await using var w = Writer();
        var (said, done) = await Into(w, Move(78f), EditWorld.Edit, dryRun: false, OnNoBackups);
        Assert.StartsWith(ExistingPlugin.NoBackup(EditWorld.Edit), said);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(said, "Auto backups is off").Count);
        Assert.Null(done!.BackupPath);
        // no backup; the folder holds the write's record only while it runs (the record of item 1, round 6)
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_w.Instance, ExistingPlugin.BackupFolder), "*", SearchOption.AllDirectories));
        Assert.NotEqual(done.HashBefore, Sha(_w.EditPath));
    }

    public static TheoryData<string, string> Refused => new()
    {
        { "OffOrder.esp", ExistingPlugin.NotInOrder("OffOrder.esp", "SW-AllowEdit") },
        { "DataLoose.esp", ExistingPlugin.Outside("DataLoose.esp") },
        { EditWorld.Cc, ExistingPlugin.Official(EditWorld.Cc) },
        { "ReadOnly.esp", ExistingPlugin.ReadOnly("ReadOnly.esp") },
        { "Locked.esp", ExistingPlugin.Open("Locked.esp") },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task What_stays_refused_with_the_switch_on_is_refused_in_one_sentence_and_left_byte_identical(string plugin, string sentence)
    {
        var path = new[] { Path.Combine(_w.DataDir, plugin) }.Concat(Directory.GetFiles(_w.Mods, plugin, SearchOption.AllDirectories)).First(File.Exists);
        var before = Sha(path);
        if (plugin == "ReadOnly.esp") File.SetAttributes(path, FileAttributes.ReadOnly);
        using var held = plugin == "Locked.esp" ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read) : null;
        await using var w = Writer();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Into(w, Move(79f), plugin, dryRun: false, On));
        Assert.Equal(sentence, ex.Message);
        held?.Dispose();
        Assert.Equal(before, Sha(path));
        Assert.False(Directory.Exists(Path.Combine(_w.Instance, ExistingPlugin.BackupFolder)));
    }

    [Fact]
    public async Task The_games_masters_cannot_be_chosen_by_any_spelling_of_their_path()
    {
        var data = Path.Combine(_w.DataDir, "Skyrim.esm");
        var copy = _w.Path_("CleanedMasters", "Skyrim.esm");
        var (d0, c0) = (Sha(data), Sha(copy));
        var spellings = new[]
        {
            "Skyrim.esm", "SKYRIM.ESM", "skyrim.esm ", " Skyrim.esm.", data, data.Replace('\\', '/'), data.ToUpperInvariant(),
            Path.Combine(_w.DataDir, "..", "Data", "Skyrim.esm"), copy, copy.Replace('\\', '/'), "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm",
        };
        await using var w = Writer();
        foreach (var s in spellings)
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Into(w, Move(80f), s, dryRun: false, On));
            Assert.Equal(ExistingPlugin.Official(ExistingPlugin.NameOf(s)), ex.Message);
            Assert.Contains("one of the game's own files", ex.Message);
        }
        Assert.Equal((d0, c0), (Sha(data), Sha(copy)));
    }

    [Fact]
    public async Task Undo_returns_the_plugin_to_its_original_bytes_and_is_refused_when_it_cannot()
    {
        var original = File.ReadAllBytes(_w.EditPath);
        await using var w = Writer();
        var (_, done) = await Into(w, Move(81f), EditWorld.Edit, dryRun: false, On);
        Assert.NotEqual(original, File.ReadAllBytes(_w.EditPath));
        var said = ExistingPlugin.Undo(done!);
        Assert.StartsWith($"Returned {EditWorld.Edit} to its backup from ", said);
        Assert.Equal(original, File.ReadAllBytes(_w.EditPath));

        // changed after SkyWright's write: refused, untouched
        var (_, again) = await Into(w, Move(82f), EditWorld.Edit, dryRun: false, On);
        var later = File.ReadAllBytes(_w.EditPath).Concat(new byte[] { 9 }).ToArray();
        File.WriteAllBytes(_w.EditPath, later);
        var ex = Assert.Throws<InvalidOperationException>(() => ExistingPlugin.Undo(again!));
        Assert.StartsWith($"{EditWorld.Edit} changed after SkyWright wrote into it", ex.Message);
        Assert.Equal(later, File.ReadAllBytes(_w.EditPath));

        // no backup (Auto backups off) and a backup that is gone: refused, untouched
        File.WriteAllBytes(_w.EditPath, original);
        var (_, bare) = await Into(w, Move(83f), EditWorld.Edit, dryRun: false, OnNoBackups);
        var now = File.ReadAllBytes(_w.EditPath);
        Assert.StartsWith($"No backup of {EditWorld.Edit} was made (Auto backups was off)", Assert.Throws<InvalidOperationException>(() => ExistingPlugin.Undo(bare!)).Message);
        Assert.Equal(now, File.ReadAllBytes(_w.EditPath));
        var gone = bare! with { BackupPath = Path.Combine(BackupDir, "EditMe.esp.backup.gone") };
        Assert.StartsWith($"The backup of {EditWorld.Edit} at ", Assert.Throws<InvalidOperationException>(() => ExistingPlugin.Undo(gone)).Message);
        Assert.Equal(now, File.ReadAllBytes(_w.EditPath));
    }

    // ---- round 3: the re-review's must-fixes and should-fixes ----

    [Fact]
    public async Task The_hash_read_after_the_write_is_inside_the_restore_guard()
    {
        var original = File.ReadAllBytes(_w.EditPath);
        FileStream? held = null;
        try
        {
            // the read-back passes, then another program takes the plugin alone: the hash read after the write fails
            var ex = await Record.ExceptionAsync(() => ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref], ChangesThen(null),
                check: p => { held = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.None); return "read back"; }));
            var left = Assert.IsType<PluginLeftChangedException>(ex);
            var backup = Assert.Single(Backups());
            Assert.Equal(original, File.ReadAllBytes(backup));
            Assert.Equal(backup, left.Standing.BackupPath);
            Assert.Contains("stays changed", left.Message);
            Assert.Contains(backup, left.Message);
            // the plugin cannot be read, so Revert cannot check it: the sentence says to copy the backup by hand, not to press Revert
            Assert.Equal("", left.Standing.HashAfter);
            Assert.DoesNotContain("press Revert", left.Message);
            Assert.Contains($"copy {backup} over {_w.EditPath} yourself", left.Message);
            Assert.DoesNotContain('\n', left.Message);
        }
        finally { held?.Dispose(); }
        Assert.NotEqual(original, File.ReadAllBytes(_w.EditPath));
    }

    [Fact]
    public async Task The_writer_writing_another_file_for_the_plugins_name_is_refused_before_the_backup()
    {
        await using var w = Writer();
        // the writer has read the load order (its index names EditMod's EditMe.esp) ...
        await w.ReadPlacementAsync(EditWorld.Ref.ToString());
        // ... then a copy of EditMe.esp lands in the overwrite folder, which MO2 (and SkyWright's own read) puts above every mod
        var copy = Path.Combine(_w.Overwrite, EditWorld.Edit);
        File.Copy(_w.EditPath, copy);
        var (mine, theirs) = (Sha(copy), Sha(_w.EditPath));
        var ex = await Record.ExceptionAsync(() => Into(w, Move(77f), EditWorld.Edit, dryRun: false, On));
        Assert.Equal(ExistingPlugin.TwoFiles(EditWorld.Edit, copy, _w.EditPath), ex?.Message);
        Assert.Equal((mine, theirs), (Sha(copy), Sha(_w.EditPath)));
        Assert.False(Directory.Exists(Path.Combine(_w.Instance, ExistingPlugin.BackupFolder)), "a refused write left a backup");
    }

    [Fact]
    public async Task A_profile_change_after_the_writer_was_asked_cannot_send_the_write_into_another_file()
    {
        await using var w = Writer();
        var copy = Path.Combine(_w.Overwrite, EditWorld.Edit);
        var ours = Sha(_w.EditPath);
        string? theirs = null;
        string? backup = null, record = null;
        // the window's write route: the staged edit held, the write noted when its backup is made, the session saved at the end
        var s = new EditSession(new[] { DisableTests.Drawn(EditWorld.Ref, EditWorld.Pos, EditWorld.Rot, 1f) });
        s.Stage(EditWorld.Ref, Move(78f)[0].After);
        // asked before the backup, the writer names EditMod's EditMe.esp; then, in the seconds after the backup, a copy of it
        // lands in the overwrite folder and MO2 rewrites the profile, so the writer's own index would now name the copy
        var ex = await Record.ExceptionAsync(() => new InPlaceWrites().WriteAsync(s, EditWorld.Edit, async net =>
        {
            using (EditingSettings.UseForTest(On))
                return await w.CommitIntoAsync(net, EditWorld.Edit, dryRun: false, beforeWrite: x =>
                {
                    backup = x.BackupPath;
                    record = x.Record;
                    File.Copy(_w.EditPath, copy);
                    theirs = Sha(copy);
                    File.SetLastWriteTimeUtc(Path.Combine(_w.Profile, "plugins.txt"), DateTime.UtcNow.AddMinutes(1));
                });
        }));
        Assert.Equal(ExistingPlugin.TwoFiles(EditWorld.Edit, _w.EditPath, copy), ex?.Message);
        Assert.Equal((ours, theirs), (Sha(_w.EditPath), Sha(copy)));
        // the backup of the untouched plugin was taken back, and so was the record of the write under way
        Assert.NotNull(backup);
        Assert.False(File.Exists(backup), "a refused write left its backup");
        Assert.NotNull(record);
        Assert.False(File.Exists(record), "a refused write left its record");
        Assert.Null(s.WriteRunning);
        Assert.Empty(s.Written);
    }

    // ---- round 6, item 3: backups in <instance>\SkyWright Backups, or the folder chosen under Advanced ----

    [Fact]
    public async Task Backups_and_records_go_to_the_instances_own_folder_by_default_and_to_the_folder_chosen_under_Advanced()
    {
        var (_, a) = await ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref], ChangesThen(null));
        Assert.Equal(Path.Combine(_w.Instance, "SkyWright Backups", "EditMod"), Path.GetDirectoryName(a!.BackupPath));
        Assert.Equal(Path.Combine(_w.Instance, "SkyWright Backups", "EditMod", EditWorld.Edit + WriteRecord.Suffix), a.Record);
        Assert.False(Directory.Exists(Path.Combine(_w.Overwrite, ExistingPlugin.BackupFolder)), "a backup went into MO2's overwrite folder");
        WriteRecord.End(a);
        var chosen = Path.Combine(_w.Root, "my backups");
        var (_, b) = await ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On with { BackupFolder = chosen }, false, [EditWorld.Ref], ChangesThen(null));
        Assert.Equal(Path.Combine(chosen, "EditMod"), Path.GetDirectoryName(b!.BackupPath));
        Assert.Equal(Path.Combine(chosen, "EditMod", EditWorld.Edit + WriteRecord.Suffix), b.Record);
        Assert.True(File.Exists(a.BackupPath), "an earlier backup was moved or deleted");   // never pruned, never moved
    }

    [Fact]
    public async Task A_backup_folder_inside_MO2s_folders_or_the_games_Data_or_unwritable_is_refused_before_anything_changes()
    {
        var before = Sha(_w.EditPath);
        var blocked = Path.Combine(_w.Root, "a file");
        File.WriteAllText(blocked, "a file where the backup folder goes");
        var cases = new (string Folder, string Says)[]
        {
            (Path.Combine(_w.Mods, "SkyWright Backups"), "is inside MO2's mods folder"),
            (Path.Combine(_w.Overwrite, "SkyWright Backups"), "is inside MO2's overwrite folder"),
            (Path.Combine(_w.Profile, "..", "Backups"), "is inside MO2's profiles folder"),
            (Path.Combine(_w.DataDir, "Backups"), "is inside the game's Data folder"),
            (blocked, "cannot be written to ("),
            ("relative\\Backups", "is not a full path"),
        };
        foreach (var (folder, says) in cases)
        {
            bool wrote = false;
            var ex = await Record.ExceptionAsync(() => ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On with { BackupFolder = folder }, false, [EditWorld.Ref],
                _ => { wrote = true; return Task.FromResult("wrote"); }));
            Assert.Equal(ExistingPlugin.BackupFolderRefusal(folder, Target().Folders, _w.DataDir, EditWorld.Edit), ex?.Message);
            Assert.Contains(says, ex!.Message);
            Assert.Contains($"so nothing was written into {EditWorld.Edit}; choose another backup folder under Advanced on the Start page", ex.Message);
            Assert.False(wrote, $"a write ran with the backup folder {folder}");
            Assert.Equal(before, Sha(_w.EditPath));
            Assert.Empty(Directory.GetFiles(_w.Root, "*.backup.*", SearchOption.AllDirectories));
            Assert.Empty(Directory.GetFiles(_w.Root, "*" + WriteRecord.Suffix, SearchOption.AllDirectories));
        }
        // the Start page's row refuses a folder inside the instance's mods folder before saving it
        Assert.Contains("is inside MO2's mods folder", EditingSwitches.Choose(Path.Combine(_w.Mods, "B"), _w.Instance));
    }

    [Fact]
    public void A_record_left_in_the_overwrite_folder_or_in_an_earlier_chosen_folder_is_still_said()
    {
        var earlier = Path.Combine(_w.Root, "earlier backups");
        var s = On with { BackupFolder = Path.Combine(_w.Root, "now"), EarlierBackupFolders = [earlier] };
        var roots = ExistingPlugin.RecordRoots(Target(), s);
        foreach (var root in new[] { Path.Combine(_w.Root, "now"), Path.Combine(_w.Instance, "SkyWright Backups"), Path.Combine(_w.Overwrite, "SkyWright Backups"), earlier })
            Assert.Contains(root, roots);
        var w = new PluginEditWrite(EditWorld.Edit, _w.EditPath, Path.Combine(earlier, "EditMod", "EditMe.esp.backup.x"), "0", "", new DateTime(2026, 12, 1, 9, 0, 0), [EditWorld.Ref]);
        WriteRecord.Begin(WriteRecord.PathFor(Path.Combine(_w.Overwrite, "SkyWright Backups", "EditMod"), EditWorld.Edit), w).Dispose();
        WriteRecord.Begin(WriteRecord.PathFor(Path.Combine(earlier, "Other"), "Other.esp"), w with { Plugin = "Other.esp" }).Dispose();
        var said = WriteRecord.Said(roots);
        Assert.Equal(2, said.Count);
        Assert.Contains(said, x => x.Contains(Path.Combine(_w.Overwrite, "SkyWright Backups")));
        Assert.Contains(said, x => x.Contains("Other.esp"));
    }

    [Fact]
    public async Task A_record_standing_in_any_backup_folder_blocks_a_new_write_into_that_plugin()
    {
        var before = Sha(_w.EditPath);
        var earlier = Path.Combine(_w.Root, "earlier backups");
        var now = On with { BackupFolder = Path.Combine(_w.Root, "now"), EarlierBackupFolders = [earlier] };
        // a record left in the overwrite folder (before round 6), and one in a folder chosen earlier under Advanced
        foreach (var root in new[] { Path.Combine(_w.Overwrite, ExistingPlugin.BackupFolder), earlier })
        {
            var record = WriteRecord.PathFor(Path.Combine(root, "EditMod"), EditWorld.Edit);
            var w = new PluginEditWrite(EditWorld.Edit, _w.EditPath, Path.Combine(root, "EditMod", "EditMe.esp.backup.x"), "0", "", new DateTime(2026, 12, 1, 9, 0, 0), [EditWorld.Ref], record);
            WriteRecord.Begin(record, w).Dispose();
            bool wrote = false;
            var ex = await Record.ExceptionAsync(() => ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, now, false, [EditWorld.Ref],
                _ => { wrote = true; return Task.FromResult("wrote"); }));
            Assert.False(wrote, $"a write into {EditWorld.Edit} went ahead while a record of an earlier write stood in {root}");
            Assert.Equal(WriteRecord.Standing(Path.Combine(root, "EditMod"), EditWorld.Edit), ex?.Message);
            Assert.Equal(before, Sha(_w.EditPath));
            Assert.Empty(Directory.GetFiles(_w.Root, "*.backup.*", SearchOption.AllDirectories));
            File.Delete(record);
        }
    }

    [Fact]
    public async Task A_record_whose_plugin_holds_nothing_of_its_write_is_cleared_at_the_next_write_as_at_a_scenes_opening()
    {
        var before = Sha(_w.EditPath);
        var root = Path.Combine(_w.Overwrite, ExistingPlugin.BackupFolder);
        var record = WriteRecord.PathFor(Path.Combine(root, "EditMod"), EditWorld.Edit);
        // a record of an earlier write whose plugin is byte for byte as before it, and that nothing holds open
        var w = new PluginEditWrite(EditWorld.Edit, _w.EditPath, Path.Combine(root, "EditMod", "EditMe.esp.backup.x"), before, "", new DateTime(2026, 12, 1, 9, 0, 0), [EditWorld.Ref], record);
        WriteRecord.Begin(record, w).Dispose();
        bool wrote = false;
        var ex = await Record.ExceptionAsync(() => ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref],
            _ => { wrote = true; return Task.FromResult("wrote"); }));
        Assert.True(ex is null, $"a write was refused by a record whose plugin holds nothing of its write: {ex?.Message}");
        Assert.True(wrote);
        Assert.False(File.Exists(record), "the record whose plugin holds nothing of its write was kept");
        // while the record is held open by another program, it is not cleared, and the write is refused
        WriteRecord.Begin(record, w with { HashBefore = Sha(_w.EditPath) }).Dispose();
        using (new FileStream(record, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.StartsWith($"A record of a write into {EditWorld.Edit} at 2026-12-01 09:00:00 stands at {record} and is held open", WriteRecord.Standing(Path.Combine(root, "EditMod"), EditWorld.Edit));
        Assert.True(File.Exists(record));
        File.Delete(record);
    }

    [Fact]
    public void The_backup_folder_setting_is_kept_and_the_folder_left_is_remembered()
    {
        var path = Path.Combine(_w.Root, EditingSettings.FileName);
        var store = new EditingSettingsStore(path);
        Assert.Null(store.Current.BackupFolder);                       // the instance's own folder by default
        var a = Path.Combine(_w.Root, "A"); var b = Path.Combine(_w.Root, "B");
        Assert.Null(store.Set(null, null, a));
        Assert.Null(store.Set(null, null, b));
        Assert.Null(store.Set(null, null, ""));                         // Default
        var again = new EditingSettingsStore(path).Current;             // a restart
        Assert.Null(again.BackupFolder);
        Assert.Equal(new[] { a, b }, again.EarlierBackupFolders);
        Assert.False(again.AllowEditing);
        Assert.True(again.AutoBackups);
    }

    // ---- round 6, item 4: a warning before writing into a master of other active plugins ----

    [Fact]
    public void A_write_into_a_master_of_other_active_plugins_is_warned_and_goes_on_only_when_confirmed()
    {
        var edit = ModKey.FromFileName(EditWorld.Edit);
        var children = new[] { "Child1.esp", "Child2.esp", "Child3.esp", "Child4.esp" };
        foreach (var name in children)
        {
            // each overrides EditMe.esp's own record, so it lists EditMe.esp as a master
            var c = new SkyrimMod(ModKey.FromFileName(name), SkyrimRelease.SkyrimSE);
            c.Statics.Add(new Static(new FormKey(edit, 0x800), SkyrimRelease.SkyrimSE) { EditorID = "EditMeOwn" });
            var dir = Path.Combine(_w.Mods, Path.GetFileNameWithoutExtension(name));
            Directory.CreateDirectory(dir);
            c.BeginWrite.ToPath(Path.Combine(dir, name)).WithLoadOrder(EditWorld.Master, edit)
                .WithKnownMasters(new KeyedMasterStyle(EditWorld.Master, MasterStyle.Full), new KeyedMasterStyle(edit, MasterStyle.Full)).Write();
            _w.Enable(Path.GetFileNameWithoutExtension(name), name);
        }
        var t = Target();
        var on = ExistingPlugin.BuiltOn(t, EditWorld.Edit).On;
        Assert.Equal(children, on);
        var warning = ExistingPlugin.MasterOf(EditWorld.Edit, on);
        Assert.Equal($"{EditWorld.Edit} is a master of 4 other active plugin(s) (Child1.esp, Child2.esp, Child3.esp and 1 more), whose records inherit from {EditWorld.Edit}'s, so what is written into {EditWorld.Edit} reaches them too", warning);
        // a script or a tool: refused with the warning until it confirms
        var refused = ExistingPlugin.MasterGate(t, EditWorld.Edit, confirmed: false, ask: null);
        Assert.StartsWith(warning + ", so nothing was written; confirm the write", refused);
        Assert.Null(ExistingPlugin.MasterGate(t, EditWorld.Edit, confirmed: true, ask: null));
        // the window: asked with the warning; Cancel stops the write, OK lets it go on
        string? asked = null;
        var cancelled = ExistingPlugin.MasterGate(t, EditWorld.Edit, confirmed: false, ask: s => { asked = s; return false; });
        Assert.Equal(warning + ".", asked);
        Assert.Equal($"Nothing was written into {EditWorld.Edit}: you cancelled the write, because {warning}.", cancelled);
        Assert.Null(ExistingPlugin.MasterGate(t, EditWorld.Edit, confirmed: false, ask: _ => true));
        // a plugin no active plugin is built on: no question at all
        Assert.Null(ExistingPlugin.MasterGate(t, EditWorld.Later, confirmed: false, ask: _ => throw new InvalidOperationException("asked about a plugin nothing is built on")));
    }

    [Fact]
    public async Task The_master_gate_sits_on_the_write_itself_so_no_route_into_a_plugin_skips_it()
    {
        // one active plugin built on EditMe.esp
        var edit = ModKey.FromFileName(EditWorld.Edit);
        var c = new SkyrimMod(ModKey.FromFileName("Child1.esp"), SkyrimRelease.SkyrimSE);
        c.Statics.Add(new Static(new FormKey(edit, 0x800), SkyrimRelease.SkyrimSE) { EditorID = "EditMeOwn" });
        var dir = Path.Combine(_w.Mods, "Child1");
        Directory.CreateDirectory(dir);
        c.BeginWrite.ToPath(Path.Combine(dir, "Child1.esp")).WithLoadOrder(EditWorld.Master, edit)
            .WithKnownMasters(new KeyedMasterStyle(EditWorld.Master, MasterStyle.Full), new KeyedMasterStyle(edit, MasterStyle.Full)).Write();
        _w.Enable("Child1", "Child1.esp");
        var before = Sha(_w.EditPath);
        await using var w = Writer();
        // the write route itself, with neither a question nor a confirm (a route that would skip the window's gate)
        var refused = await Record.ExceptionAsync(() => Into(w, Move(84f), EditWorld.Edit, dryRun: false, On));
        Assert.StartsWith(ExistingPlugin.MasterOf(EditWorld.Edit, ["Child1.esp"]) + ", so nothing was written; confirm the write", refused?.Message);
        Assert.Equal(before, Sha(_w.EditPath));
        Assert.False(Directory.Exists(BackupDir) && Backups().Length > 0, "a refused write into a master left a backup");
        // a dry run is not gated; the question answered OK, the write goes on
        Assert.Null(await Record.ExceptionAsync(() => Into(w, Move(84f), EditWorld.Edit, dryRun: true, On)));
        string? asked = null;
        (string Said, PluginEditWrite? Done) r;
        using (EditingSettings.UseForTest(On)) r = await w.CommitIntoAsync(Move(84f), EditWorld.Edit, dryRun: false, ask: s => { asked = s; return true; });
        WriteRecord.End(r.Done!);
        Assert.StartsWith(ExistingPlugin.MasterOf(EditWorld.Edit, ["Child1.esp"]), asked);
        Assert.NotEqual(before, Sha(_w.EditPath));
    }

    [Fact]
    public void The_backup_folder_row_refuses_the_games_Data_and_a_new_folder_under_a_junction_into_mods_and_says_what_it_could_not_check()
    {
        // the game's Data folder: refused on the row too, not only at the write
        Assert.Contains("is inside the game's Data folder", EditingSwitches.Check(Path.Combine(_w.DataDir, "B"), _w.Instance).Refusal);
        // a folder still to be made, under a junction that leads into MO2's mods folder: refused on the row and at the
        // write, and never made through the junction
        var link = Path.Combine(_w.Root, "to-mods");
        Junction(link, _w.Mods);
        var fresh = Path.Combine(link, "Backups", "new");
        Assert.Contains("is inside MO2's mods folder", EditingSwitches.Check(fresh, _w.Instance).Refusal);
        Assert.Contains("is inside MO2's mods folder", ExistingPlugin.BackupFolderRefusal(fresh, Target().Folders, _w.DataDir, EditWorld.Edit));
        Assert.False(Directory.Exists(Path.Combine(_w.Mods, "Backups")), "a refused backup folder was made inside MO2's mods folder");
        // an instance whose MO2 folders cannot be read: said, never silently passed
        var broken = Path.Combine(_w.Root, "broken instance");
        Directory.CreateDirectory(broken);
        File.WriteAllText(Path.Combine(broken, "ModOrganizer.ini"), "[Settings]\nbase_directory=not\\a\\full\\path\n");   // MO2 needs a full path
        var (no, notChecked) = EditingSwitches.Check(Path.Combine(_w.Root, "fine"), broken);
        Assert.Null(no);
        Assert.StartsWith($"MO2's folders of {broken} could not be read (", notChecked);
    }

    [Fact]
    public void One_unreadable_subfolder_does_not_hide_the_other_records_in_a_backup_folder()
    {
        var root = Path.Combine(_w.Root, "backups");
        var w = new PluginEditWrite(EditWorld.Edit, _w.EditPath, null, "0", "", new DateTime(2026, 12, 1, 9, 0, 0), [EditWorld.Ref]);
        WriteRecord.Begin(WriteRecord.PathFor(Path.Combine(root, "EditMod"), EditWorld.Edit), w).Dispose();
        var locked = Directory.CreateDirectory(Path.Combine(root, "AAA Locked"));
        var me = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var deny = new System.Security.AccessControl.FileSystemAccessRule(me, System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny);
        var acl = locked.GetAccessControl();
        acl.AddAccessRule(deny);
        locked.SetAccessControl(acl);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFiles(locked.FullName));   // the folder is unreadable
            var said = WriteRecord.Said([root]);
            Assert.True(said.Count == 1, $"one unreadable subfolder hid the records of {root}: {said.Count} said");
        }
        finally
        {
            acl.RemoveAccessRule(deny);
            locked.SetAccessControl(acl);
        }
    }

    [Fact]
    public void A_plugin_whose_masters_cannot_be_read_is_named_and_the_modder_is_asked_before_the_write()
    {
        // an active plugin that cannot be opened (the load order's index excludes it)
        var dir = Path.Combine(_w.Mods, "Broken");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "Broken.esp"), [1, 2, 3, 4]);
        _w.Enable("Broken", "Broken.esp");
        var t = Target();
        Exception? ex = null;
        ExistingPlugin.Dependents? found = null;
        string? gate = "not run";
        ex = Record.Exception(() => { found = ExistingPlugin.ReadBuiltOn(t, EditWorld.Later).On; gate = ExistingPlugin.MasterGate(t, EditWorld.Later, confirmed: false, ask: null); });
        Assert.True(ex is null, $"one plugin that cannot be opened stopped the master check: {ex?.Message}");
        Assert.Equal(new[] { "Broken.esp" }, found!.Unread);
        var notRead = $"The masters of 1 active plugin(s) (Broken.esp) could not be opened, so SkyWright cannot tell whether they are built on {EditWorld.Later}; close any program that has them open (the game, xEdit), then reopen the profile on the Start page so SkyWright checks them again.";
        Assert.Equal(notRead, ExistingPlugin.MastersNotRead(EditWorld.Later, found.Unread));
        Assert.Null(ExistingPlugin.MastersNotRead(EditWorld.Later, []));
        // a script is refused unless it says confirm; the window asks, Cancel stops the write
        Assert.Equal($"The masters of 1 active plugin(s) (Broken.esp) could not be opened, so SkyWright cannot tell whether they are built on {EditWorld.Later}, and nothing was written; close any program that has them open (the game, xEdit), then reopen the profile on the Start page so SkyWright checks them again and try again, or confirm the write to go ahead (the script's commitinto confirm {EditWorld.Later}).", gate);
        Assert.Null(ExistingPlugin.MasterGate(t, EditWorld.Later, confirmed: true, ask: null));
        string? asked = null;
        Assert.Equal($"Nothing was written into {EditWorld.Later}: you cancelled the write, because the masters of 1 active plugin(s) (Broken.esp) could not be opened, so SkyWright cannot tell whether they are built on {EditWorld.Later}.",
                     ExistingPlugin.MasterGate(t, EditWorld.Later, confirmed: false, ask: q => { asked = q; return false; }));
        Assert.Equal(notRead + $" Write into {EditWorld.Later} anyway?", asked);
        Assert.Null(ExistingPlugin.MasterGate(t, EditWorld.Later, confirmed: false, ask: _ => true));
    }

    [Fact]
    public void The_refusals_a_modder_reads_carry_no_internal_terms()
    {
        foreach (var said in new[] { ExistingPlugin.ReservedRecords(EditWorld.Edit), ExistingPlugin.NotInWritersOrder(EditWorld.Edit), ExistingPlugin.WriterRefused(EditWorld.Edit) })
        {
            foreach (var term in new[] { "0x800", "header", "writer" })
                Assert.False(said.Contains(term, StringComparison.OrdinalIgnoreCase), $"'{term}' is an internal term in: {said}");
            Assert.Contains("; ", said);                                       // what went wrong, then what to try
        }
    }

    [Fact]
    public async Task The_writers_refusals_before_any_change_are_said_in_SkyWrights_words()
    {
        // what the writer says it would refuse, before the backup: each in SkyWright's sentence, nothing changed
        var before = Sha(_w.EditPath);
        var cases = new (SkyWright.Patch.InPlaceBlock Block, string Sentence)[]
        {
            (SkyWright.Patch.InPlaceBlock.Localized, ExistingPlugin.Localized(EditWorld.Edit)),
            (SkyWright.Patch.InPlaceBlock.ReservedRecords, ExistingPlugin.ReservedRecords(EditWorld.Edit)),
            (SkyWright.Patch.InPlaceBlock.FolderUnwritable, ExistingPlugin.FolderUnwritable(EditWorld.Edit, Path.GetDirectoryName(_w.EditPath)!)),
            (SkyWright.Patch.InPlaceBlock.NotActive, ExistingPlugin.NotInWritersOrder(EditWorld.Edit)),
        };
        foreach (var (block, sentence) in cases)
        {
            bool wrote = false;
            var path = block == SkyWright.Patch.InPlaceBlock.NotActive ? null : _w.EditPath;
            var ex = await Record.ExceptionAsync(() => ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref],
                _ => { wrote = true; return Task.FromResult("wrote"); },
                writerTarget: n => Task.FromResult(new SkyWright.Patch.InPlaceTarget(path, n, block, "refused — the writer's own words"))));
            Assert.Equal(sentence, ex?.Message);
            Assert.DoesNotContain("refused —", ex!.Message);
            Assert.False(wrote);
        }
        Assert.Equal(before, Sha(_w.EditPath));
        Assert.False(Directory.Exists(Path.Combine(_w.Instance, ExistingPlugin.BackupFolder)), "a refused write left a backup");

        // a refusal the writer raises at the write itself, before changing anything: SkyWright's sentence, the backup taken back
        var late = await Record.ExceptionAsync(() => ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref],
            _ => throw new ExistingPlugin.WriterRefusedException("refused — a subrecord would be dropped")));
        Assert.Equal(ExistingPlugin.WriterRefused(EditWorld.Edit), late?.Message);
        Assert.Equal(before, Sha(_w.EditPath));
        Assert.Empty(Backups());

        // the writer's own check of a localized plugin reaches SkyWright as that block, through the real writer
        var loc = new SkyrimMod(ModKey.FromFileName("SwAeLoc.esp"), SkyrimRelease.SkyrimSE);
        loc.ModHeader.Flags |= SkyrimModHeader.HeaderFlag.Localized;
        loc.Statics.Add(new Static(new FormKey(loc.ModKey, 0x800), SkyrimRelease.SkyrimSE) { EditorID = "OwnLoc" });
        Directory.CreateDirectory(Path.Combine(_w.Mods, "LocMod"));
        loc.BeginWrite.ToPath(Path.Combine(_w.Mods, "LocMod", "SwAeLoc.esp")).WithLoadOrder(EditWorld.Master)
            .WithKnownMasters(new KeyedMasterStyle(EditWorld.Master, MasterStyle.Full)).Write();
        _w.Enable("LocMod", "SwAeLoc.esp");
        var lib = HousecarlLibrary.Open(Target(), Path.Combine(_w.Root, "hcdata-loc"), TestCorpus.Path);
        try { Assert.Equal(SkyWright.Patch.InPlaceBlock.Localized, (await lib.InPlaceTargetAsync("SwAeLoc.esp")).Block); }
        finally { await Task.Run(lib.Dispose); }
    }

    [Fact]
    public async Task A_refusal_for_a_plugin_that_does_not_win_names_the_object_as_the_edit_list_does()
    {
        await using var w = Writer();
        var later = _w.Path_("LaterMod", EditWorld.Later);
        var ex = await Record.ExceptionAsync(async () =>
        {
            using (EditingSettings.UseForTest(On))
                await w.CommitIntoAsync([.. Move(84f), Move2(40f)], EditWorld.Edit, dryRun: false, nameOf: k => k == EditWorld.Ref2 ? "SwAeStatic" : k.ToString());
        });
        Assert.Equal(ExistingPlugin.NotWinner("SwAeStatic", EditWorld.Edit, EditWorld.Later), ex?.Message);
        Assert.DoesNotContain(EditWorld.Ref2.ToString(), ex!.Message);
        Assert.True(File.Exists(later));
    }

    [Fact]
    public async Task Revert_counts_a_plugin_already_back_as_it_was_as_reverted()
    {
        var original = File.ReadAllBytes(_w.EditPath);
        var (_, done) = await ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref], ChangesThen(null));
        // an earlier Revert put the bytes back and then failed: the plugin is as it was before the write
        File.WriteAllBytes(_w.EditPath, original);
        string? said = null;
        var ex = Record.Exception(() => said = ExistingPlugin.Undo(done!));
        Assert.Null(ex);
        Assert.StartsWith($"Returned {EditWorld.Edit} to its backup from ", said);
        Assert.Equal(original, File.ReadAllBytes(_w.EditPath));
    }

    [Fact]
    public async Task Revert_of_a_plugin_that_cannot_be_read_is_refused_in_one_sentence_and_changes_nothing()
    {
        var (_, done) = await ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref], ChangesThen(null));
        var now = File.ReadAllBytes(_w.EditPath);
        Exception? ex;
        using (new FileStream(_w.EditPath, FileMode.Open, FileAccess.Read, FileShare.None))
            ex = Record.Exception(() => ExistingPlugin.Undo(done!));
        Assert.IsType<InvalidOperationException>(ex);
        Assert.StartsWith($"{EditWorld.Edit} could not be read (", ex.Message);
        Assert.EndsWith("press Revert again.", ex.Message);
        Assert.Equal(now, File.ReadAllBytes(_w.EditPath));
        Assert.StartsWith($"Returned {EditWorld.Edit} to its backup from ", ExistingPlugin.Undo(done!));
    }

    [Fact]
    public void The_restore_checks_the_bytes_it_put_back()
    {
        var backup = Path.Combine(_w.Root, "b.backup");
        File.Copy(_w.EditPath, backup);
        var want = Sha(backup);
        File.AppendAllText(_w.EditPath, "changed");
        var ex = Record.Exception(() => ExistingPlugin.PutBackFrom(backup, _w.EditPath, want, afterSwap: p => File.AppendAllText(p, "spoiled")));
        Assert.Equal("the plugin does not match its backup after it was put back", ex?.Message);
    }
}
