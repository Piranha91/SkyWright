using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Engine;
using SkyWright.Patch;
using SkyWright.Core;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Correction 1 to items 21 and 25: the scene is built on the check's load order, which includes a mod MO2 has
/// switched off; a move of that mod's object is written on the same order, so the patch gets its plugin as a master.
/// A synthetic instance: OffMaster.esm in BaseMod (on), Sewers.esp in SewersMod (switched off in the profile, in the
/// check's order) placing one reference in a cell of its own.</summary>
[Collection("Shell")]
public sealed class CandidateProfileWriteTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-candprof-" + Guid.NewGuid().ToString("N"));
    string Instance => Path.Combine(_root, "instance");
    string Mods => Path.Combine(Instance, "mods");
    string Profile => Path.Combine(Instance, "profiles", "Test Drive");
    string Data => Path.Combine(_root, "game", "Data");
    string Output => Path.Combine(_root, "output");
    string Work => Path.Combine(_root, "work");
    // the check's results carry their orders as a bundle does: plan.json naming the arms, candidates\ beside it
    string Bundle => Path.Combine(_root, "bundle");
    string OrderFile => Path.Combine(Bundle, "candidates", "candidate-01.json");
    static readonly ModKey Base = ModKey.FromNameAndExtension("OffMaster.esm");
    static readonly ModKey Sewers = ModKey.FromNameAndExtension("Sewers.esp");
    static readonly FormKey Ref = new(Sewers, 0x802);
    // a reference the master defines (as a vanilla one) whose winning override, in Sewers.esp, points at Sewers.esp's own base
    static readonly FormKey VanillaRef = new(Base, 0x802);
    static readonly RefPlacementEdit.Pose Before = new(new Vec3(10, 20, 30), new Vec3(0, 0, 0), 1);

    public CandidateProfileWriteTests()
    {
        Directory.CreateDirectory(Data); Directory.CreateDirectory(Profile); Directory.CreateDirectory(Output);
        var b = new SkyrimMod(Base, SkyrimRelease.SkyrimSE);
        b.Statics.Add(new Static(new FormKey(Base, 0x800), SkyrimRelease.SkyrimSE) { EditorID = "CpStatic" });
        var vanillaCell = new Cell(new FormKey(Base, 0x801), SkyrimRelease.SkyrimSE) { EditorID = "CpVanilla", Flags = Cell.Flag.IsInteriorCell };
        var vanilla = new PlacedObject(VanillaRef, SkyrimRelease.SkyrimSE)
        {
            EditorID = "CpVanillaRef", Base = new FormLinkNullable<IPlaceableObjectGetter>(new FormKey(Base, 0x800)),
            Placement = new Placement { Position = new P3Float(10, 20, 30), Rotation = new P3Float(0, 0, 0) },
        };
        vanillaCell.Temporary.Add(vanilla);
        PutCell(b, vanillaCell);
        Save(b, "BaseMod");
        var s = new SkyrimMod(Sewers, SkyrimRelease.SkyrimSE);
        s.Statics.Add(new Static(new FormKey(Sewers, 0x803), SkyrimRelease.SkyrimSE) { EditorID = "CpSewersGrate" });
        var cell = new Cell(new FormKey(Sewers, 0x801), SkyrimRelease.SkyrimSE) { EditorID = "CpSewers", Flags = Cell.Flag.IsInteriorCell };
        cell.Temporary.Add(new PlacedObject(Ref, SkyrimRelease.SkyrimSE)
        {
            EditorID = "CpGate", Base = new FormLinkNullable<IPlaceableObjectGetter>(new FormKey(Base, 0x800)),
            Placement = new Placement { Position = new P3Float(10, 20, 30), Rotation = new P3Float(0, 0, 0) },
        });
        PutCell(s, cell);
        // Sewers.esp's override of the master's reference, on its own base
        var over = vanillaCell.DeepCopy(); over.Temporary.Clear();
        var swapped = vanilla.DeepCopy(); swapped.Base = new FormLinkNullable<IPlaceableObjectGetter>(new FormKey(Sewers, 0x803));
        over.Temporary.Add(swapped);
        PutCell(s, over);
        Save(s, "SewersMod", Base);
        File.WriteAllText(Path.Combine(Instance, "ModOrganizer.ini"),
            "[General]\ngameName=Skyrim Special Edition\nselected_profile=@ByteArray(Test Drive)\ngamePath=@ByteArray("
            + Path.Combine(_root, "game").Replace(@"\", @"\\") + ")\n");
        // the profile: Sewers.esp's mod is switched off and its plugin unticked, as in Piranha's 'Test Drive'
        File.WriteAllLines(Path.Combine(Profile, "loadorder.txt"), new[] { "OffMaster.esm", "Sewers.esp" });
        File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), new[] { "*OffMaster.esm", "Sewers.esp" });
        File.WriteAllLines(Path.Combine(Profile, "modlist.txt"), new[] { "-SewersMod", "+BaseMod" });
        // the check's load order: both on (Sewers.esp added by the check); its baseline: the profile without the selection
        new CandidateFile(ConfigurationIdentity.CurrentSchema, "combined", "Test Drive", new[] { "OffMaster.esm", "Sewers.esp" },
            new[] { "SewersMod", "BaseMod" }, Array.Empty<string>(), null).Write(OrderFile);
        new CandidateFile(ConfigurationIdentity.CurrentSchema, "without-selection", "Test Drive", new[] { "OffMaster.esm" },
            new[] { "BaseMod" }, Array.Empty<string>(), null).Write(Path.Combine(Bundle, "candidates", "candidate-00-baseline.json"));
        File.WriteAllText(Path.Combine(Bundle, "plan.json"), """
            {"arms": [{"armId": "baseline", "kind": "baseline", "candidateFile": "candidate-00-baseline.json"},
                      {"armId": "combined", "kind": "combined", "candidateFile": "candidate-01.json"}]}
            """);
    }

    static void PutCell(SkyrimMod mod, Cell cell)
    {
        var block = new CellBlock { BlockNumber = (int)(cell.FormKey.ID % 10), GroupType = GroupTypeEnum.InteriorCellBlock };
        var sub = new CellSubBlock { BlockNumber = (int)(cell.FormKey.ID / 10 % 10), GroupType = GroupTypeEnum.InteriorCellSubBlock };
        sub.Cells.Add(cell); block.SubBlocks.Add(sub); mod.Cells.Records.Add(block);
    }

    void Save(SkyrimMod mod, string modFolder, params ModKey[] masters)
    {
        var dir = Path.Combine(Mods, modFolder); Directory.CreateDirectory(dir);
        mod.BeginWrite.ToPath(Path.Combine(dir, mod.ModKey.FileName)).WithLoadOrder(masters)
            .WithKnownMasters(masters.Select(k => new KeyedMasterStyle(k, MasterStyle.Full)).ToArray())
            .WithExtraIncludedMasters(masters).Write();
    }

    string PatchPath => Path.Combine(Output, "SkyWright - SewersPatch", "SewersPatch.esp");

    async Task<string> Commit(WriteTarget target, FormKey? which = null, string patch = "SewersPatch")
    {
        await using var writer = PatchWriter.OpenInProcess(target, Path.Combine(_root, "writer-" + Guid.NewGuid().ToString("N")), TestCorpus.Path, _ => { });
        return await writer.CommitAsync(new[] { new PendingEdit(which ?? Ref, Before, Before with { Position = new Vec3(40, 50, 60) }) }, patch, false);
    }

    /// <summary>A plugin <paramref name="name"/> of its own in mod folder <paramref name="folder"/>, mastering OffMaster.esm.</summary>
    void PluginIn(string name, string folder)
    {
        var m = new SkyrimMod(ModKey.FromNameAndExtension(name), SkyrimRelease.SkyrimSE);
        m.Statics.Add(new Static(new FormKey(m.ModKey, 0x800), SkyrimRelease.SkyrimSE) { EditorID = "Cp" + Path.GetFileNameWithoutExtension(name) });
        Save(m, folder, Base);
    }

    const string NeedsSewers = "the patch needs Sewers.esp, which profile 'Test Drive' has switched off: enable it in MO2 before playing.";

    Dictionary<string, byte[]> ProfileBytes() => Directory.EnumerateFiles(Profile).ToDictionary(f => Path.GetFileName(f), File.ReadAllBytes);

    [Fact]
    public async Task A_move_of_a_switched_off_mods_object_is_written_on_the_checks_order_with_its_plugin_as_a_master()
    {
        var profileBefore = ProfileBytes();
        var target = new WriteTarget(Instance, "Test Drive", Data, Output).OnCheckOrder(OrderFile, Work);
        var staged = target.OrderProfileDir!;
        Assert.StartsWith(Path.Combine(Work, "write-order"), staged);
        Assert.Equal(new[] { "*OffMaster.esm", "*Sewers.esp" }, File.ReadAllLines(Path.Combine(staged, "plugins.txt")));
        Assert.Equal(new[] { "Sewers.esp" }, target.AddedByCheck!);
        Assert.Equal(staged, target.ProfileDir);
        Assert.Equal(Profile, target.OwnProfileDir);              // the status line still reads the profile's own lists

        var answer = await Commit(target);
        Assert.True(File.Exists(PatchPath), answer);
        using var written = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE);
        Assert.Equal(new P3Float(40, 50, 60), written.EnumerateMajorRecords<IPlacedObjectGetter>().Single(r => r.FormKey == Ref).Placement!.Position);
        // the masters in load order (round 2, point 6b), and the answer says the profile has the second switched off (point 3)
        Assert.Equal(new[] { "OffMaster.esm", "Sewers.esp" }, written.ModHeader.MasterReferences.Select(m => m.Master.FileName.String));
        Assert.EndsWith("\n" + NeedsSewers, answer);
        // nothing was written into the instance's profile
        var after = ProfileBytes();
        Assert.Equal(profileBefore.Keys.OrderBy(k => k), after.Keys.OrderBy(k => k));
        foreach (var (k, v) in profileBefore) Assert.Equal(v, after[k]);
    }

    [Fact]
    public async Task On_the_profiles_own_order_the_switched_off_mods_object_cannot_be_read_and_nothing_is_written()
    {
        // the defect correction 1 removes: the profile's own order does not load Sewers.esp, so the writer cannot even read
        // the object the scene drew; this pins that the fixture really is the switched-off case (round 2, point 6c)
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Commit(new WriteTarget(Instance, "Test Drive", Data, Output)));
        Assert.Equal("SkyWright's answer for 000802:Sewers.esp carried no Placement.Position and Placement.Rotation; reopen the scene to read it again.", ex.Message);
        Assert.False(File.Exists(PatchPath));
    }

    /// <summary>The target the app makes when results open (<see cref="Workbench.Program.ResultsTarget"/>, which OpenBundle
    /// calls with the scene's order file), on the UI thread as the app makes it.</summary>
    WriteTarget Opened(string? orderFile = null, string? work = null)
    {
        WriteTarget? t = null;
        ShellCollection.Ui.Value.Invoke(() => t = Workbench.Program.ResultsTarget(new WriteTarget(Instance, "Test Drive", Data, Output), orderFile ?? OrderFile, work ?? Work));
        return t!;
    }

    /// <summary>Round 2, point 6a: through the app's own path, opened results write on the check's order.</summary>
    [Fact]
    public async Task Results_opened_as_the_app_opens_them_write_the_switched_off_mods_object_with_its_master()
    {
        var target = Opened();
        Assert.Null(target.WriteRefusal);
        Assert.StartsWith(Path.Combine(Work, "write-order"), target.ProfileDir);
        var answer = await Commit(target);
        using var written = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE);
        Assert.Equal(new[] { "OffMaster.esm", "Sewers.esp" }, written.ModHeader.MasterReferences.Select(m => m.Master.FileName.String));
        Assert.EndsWith("\n" + NeedsSewers, answer);
    }

    /// <summary>Round 2, point 5: an older candidate file, which cannot be read, leaves the results open with writes off and
    /// the reason in one sentence, said at the write too.</summary>
    [Fact]
    public async Task An_unreadable_order_file_opens_the_results_with_writes_off_and_says_why()
    {
        var old = Path.Combine(_root, "old-candidate.json");
        new CandidateFile(0, "baseline", "Test Drive", new[] { "OffMaster.esm", "Sewers.esp" }, null, Array.Empty<string>(), null).Write(old);
        var target = Opened(old);
        Assert.Null(target.OrderProfileDir);
        // round 3, point 8: in the app's words, the reader's schema detail kept for the log
        Assert.Equal("these results were written by an older SkyWright, so writes are off for these results; run the check again to write on them.", target.WriteRefusal);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Commit(target));
        Assert.Equal(target.WriteRefusal, ex.Message);
        Assert.False(File.Exists(PatchPath));
    }

    /// <summary>Round 2, point 4: results checked on another profile are not staged over the open one's files; they open
    /// with writes off and the reason.</summary>
    [Fact]
    public async Task Results_checked_on_another_profile_open_with_writes_off_and_say_why()
    {
        var other = Path.Combine(_root, "other-profile.json");
        new CandidateFile(ConfigurationIdentity.CurrentSchema, "baseline", "Survival", new[] { "OffMaster.esm", "Sewers.esp" },
            new[] { "SewersMod", "BaseMod" }, Array.Empty<string>(), null).Write(other);
        var target = Opened(other);
        Assert.Null(target.OrderProfileDir);
        Assert.False(Directory.Exists(Path.Combine(Work, "write-order")));
        Assert.Equal("these results were checked on profile 'Survival', not on the open profile 'Test Drive', so writes are off for these results; open profile 'Survival' on the Start page to write on them.", target.WriteRefusal);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Commit(target));
        Assert.Equal(target.WriteRefusal, ex.Message);
    }

    /// <summary>Round 2, point 5: a Work Folder the order cannot be copied under (a file stands where its folder goes).</summary>
    [Fact]
    public async Task An_order_that_cannot_be_copied_opens_the_results_with_writes_off_and_says_why()
    {
        var blocked = Path.Combine(_root, "work-is-a-file");
        Directory.CreateDirectory(blocked); File.WriteAllText(Path.Combine(blocked, "write-order"), "a file where the folder goes");
        var target = Opened(work: blocked);
        Assert.Equal($"the check's load order could not be copied into the Work Folder '{blocked}', so writes are off for these results; choose a Work Folder you can write to, then open the results again.", target.WriteRefusal);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Commit(target));
        Assert.Equal(target.WriteRefusal, ex.Message);
    }

    /// <summary>Round 5, point 3: a profile file Windows will not let SkyWright read (access denied, not held) is said as the
    /// profile's, never as a Work Folder fault.</summary>
    [Fact]
    public void A_profile_file_that_cannot_be_read_for_access_is_said_as_the_profiles()
    {
        var file = new FileInfo(Path.Combine(Profile, "plugins.txt"));
        var rule = new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User!,
            System.Security.AccessControl.FileSystemRights.ReadData, System.Security.AccessControl.AccessControlType.Deny);
        var acl = file.GetAccessControl(); acl.AddAccessRule(rule); file.SetAccessControl(acl);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllBytes(file.FullName));
            var target = Opened(work: Path.Combine(_root, "work-denied"));
            Assert.Equal("the file plugins.txt of profile 'Test Drive' could not be read, so writes are off for these results; check that Windows lets you read the files in MO2's profile folder, then open the results again.", target.WriteRefusal);
        }
        finally { acl = file.GetAccessControl(); acl.RemoveAccessRule(rule); file.SetAccessControl(acl); }
    }

    /// <summary>Round 4, point 3: the staging's own sentence (the profile has no folder) is said as it is, not wrapped as a
    /// Work Folder fault.</summary>
    [Fact]
    public void A_profile_with_no_folder_is_said_in_the_stagings_own_sentence()
    {
        var gone = Profile + "-moved";
        Directory.Move(Profile, gone);
        try
        {
            var target = Opened(work: Path.Combine(_root, "work-noprofile"));
            Assert.Equal($"the check's load order is built on profile 'Test Drive', which has no folder at '{Profile}'; open that profile's instance.", target.WriteRefusal);
        }
        finally { Directory.Move(gone, Profile); }
    }

    /// <summary>Round 2, point 3: the moved object is the master's own (its FormKey names OffMaster.esm), but its winning
    /// override is Sewers.esp's and points at Sewers.esp's own base, so the patch needs Sewers.esp too: the written file's
    /// masters are read back and the answer says the profile has it switched off.</summary>
    [Fact]
    public async Task A_master_defined_object_whose_override_needs_the_switched_off_plugin_is_said_after_the_write()
    {
        var target = new WriteTarget(Instance, "Test Drive", Data, Output).OnCheckOrder(OrderFile, Work);
        var answer = await Commit(target, VanillaRef);
        Assert.True(File.Exists(PatchPath), answer);
        using (var written = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE))
            Assert.Equal(new[] { "OffMaster.esm", "Sewers.esp" }, written.ModHeader.MasterReferences.Select(m => m.Master.FileName.String));
        Assert.EndsWith("\n" + NeedsSewers, answer);
        // with Sewers switched on in MO2 the same answer has no such sentence
        File.Delete(PatchPath); Directory.Delete(Path.GetDirectoryName(PatchPath)!, true);
        File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), new[] { "*OffMaster.esm", "*Sewers.esp" });
        File.WriteAllLines(Path.Combine(Profile, "modlist.txt"), new[] { "+SewersMod", "+BaseMod" });
        Assert.DoesNotContain("switched off", await Commit(target, VanillaRef));
    }

    /// <summary>Item 59: the check ticked Sewers.esp of SewersMod and left SewersExtra.esp unticked; SewersExtra.esp overrides
    /// the vanilla reference. Walked: (1) the profile loads SewersExtra.esp: the write is refused, naming it as left out;
    /// (2) the profile has it unticked: the write goes ahead on the check's order, the patch's masters are the check's
    /// (OffMaster.esm and Sewers.esp, never the left-out plugin) and the moved reference starts from Sewers.esp's override,
    /// not SewersExtra.esp's.</summary>
    [Fact]
    public async Task A_plugin_left_out_of_the_check_is_named_by_the_gate_and_is_never_a_master()
    {
        // SewersExtra.esp in the same mod folder: its own override of the master's reference, somewhere else
        var extraKey = ModKey.FromNameAndExtension("SewersExtra.esp");
        var extra = new SkyrimMod(extraKey, SkyrimRelease.SkyrimSE);
        var b = SkyrimMod.CreateFromBinaryOverlay(Path.Combine(Mods, "BaseMod", "OffMaster.esm"), SkyrimRelease.SkyrimSE);
        var vcell = b.Cells.Records.SelectMany(bl => bl.SubBlocks).SelectMany(s => s.Cells).First(c => c.FormKey.ID == 0x801).DeepCopy();
        var moved = vcell.Temporary.OfType<PlacedObject>().First(p => p.FormKey == VanillaRef);
        moved.Placement = new Placement { Position = new P3Float(900, 900, 900), Rotation = new P3Float(0, 0, 0) };
        vcell.Temporary.Clear(); vcell.Temporary.Add(moved);
        b.Dispose();
        PutCell(extra, vcell);
        Save(extra, "SewersMod", Base);
        // the check: SewersMod with Sewers.esp ticked, SewersExtra.esp left out, in the per-mod record runcontrol writes
        // (B-10: the write reads that record, not the arm's own leftOut list, which this candidate does not carry)
        new CandidateFile(ConfigurationIdentity.CurrentSchema, "combined", "Test Drive", new[] { "OffMaster.esm", "Sewers.esp" },
            new[] { "SewersMod", "BaseMod" }, Array.Empty<string>(),
            new Dictionary<string, System.Text.Json.JsonElement>
            {
                [SkyWright.Core.ScanPlugins.Key] = System.Text.Json.JsonSerializer.SerializeToElement(new[]
                    { new { mod = "SewersMod", kept = new[] { "Sewers.esp" }, leftOut = new[] { "SewersExtra.esp" }, switchedOn = Array.Empty<string>() } }),
            }).Write(OrderFile);
        // (1) the modder enables SewersMod in MO2 and both its plugins are ticked in the Plugins tab
        File.WriteAllLines(Path.Combine(Profile, "loadorder.txt"), new[] { "OffMaster.esm", "Sewers.esp", "SewersExtra.esp" });
        File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), new[] { "*OffMaster.esm", "*Sewers.esp", "*SewersExtra.esp" });
        File.WriteAllLines(Path.Combine(Profile, "modlist.txt"), new[] { "+SewersMod", "+BaseMod" });
        var target = new WriteTarget(Instance, "Test Drive", Data, Output).OnCheckOrder(OrderFile, Work);
        Assert.Equal(new[] { "SewersExtra.esp" }, target.LeftOutByCheck!);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Commit(target, VanillaRef));
        Assert.Equal("profile 'Test Drive' loads SewersExtra.esp, which the check left out (its box was unticked under the mod), so nothing was written; "
                     + "switch it off in MO2's Plugins tab, or check it too, then write.", ex.Message);
        Assert.False(File.Exists(PatchPath));
        // (2) SewersExtra.esp unticked in the Plugins tab, as in the check
        File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), new[] { "*OffMaster.esm", "*Sewers.esp", "SewersExtra.esp" });
        Assert.Null(target.WriteGate());
        var answer = await Commit(target, VanillaRef);
        Assert.True(File.Exists(PatchPath), answer);
        using var written = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE);
        Assert.Equal(new[] { "OffMaster.esm", "Sewers.esp" }, written.ModHeader.MasterReferences.Select(m => m.Master.FileName.String));
        var placed = written.Cells.Records.SelectMany(bl => bl.SubBlocks).SelectMany(s => s.Cells).SelectMany(c => c.Temporary)
                            .OfType<IPlacedObjectGetter>().Single(p => p.FormKey == VanillaRef);
        // the edit's new place, on Sewers.esp's override (its own base), not the left-out plugin's record
        Assert.Equal(new FormKey(Sewers, 0x803), placed.Base.FormKey);
        Assert.Equal(new P3Float(40, 50, 60), placed.Placement!.Position);
    }

    /// <summary>Round 2, point 2: after the check the modder switches on a mod with a plugin the check did not measure (it
    /// could override the moved object); the write is refused in one sentence and no patch is made.</summary>
    [Fact]
    public async Task A_plugin_switched_on_since_the_check_refuses_the_write()
    {
        var target = new WriteTarget(Instance, "Test Drive", Data, Output).OnCheckOrder(OrderFile, Work);
        var z = new SkyrimMod(ModKey.FromNameAndExtension("ModZ.esp"), SkyrimRelease.SkyrimSE);
        z.Statics.Add(new Static(new FormKey(z.ModKey, 0x800), SkyrimRelease.SkyrimSE) { EditorID = "CpZ" });
        Save(z, "ModZMod", Base);
        File.WriteAllLines(Path.Combine(Profile, "loadorder.txt"), new[] { "OffMaster.esm", "Sewers.esp", "ModZ.esp" });
        File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), new[] { "*OffMaster.esm", "Sewers.esp", "*ModZ.esp" });
        File.WriteAllLines(Path.Combine(Profile, "modlist.txt"), new[] { "+ModZMod", "-SewersMod", "+BaseMod" });
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Commit(target));
        Assert.Equal("the load order of profile 'Test Drive' changed since the check (ModZ.esp switched on), so nothing was written; run the check again, then write.", ex.Message);
        Assert.False(File.Exists(PatchPath));
    }

    /// <summary>Round 2, point 2, the other direction: a plugin the profile loaded at the check is switched off since.</summary>
    [Fact]
    public async Task A_plugin_switched_off_since_the_check_refuses_the_write()
    {
        var target = new WriteTarget(Instance, "Test Drive", Data, Output).OnCheckOrder(OrderFile, Work);
        File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), new[] { "OffMaster.esm", "Sewers.esp" });
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Commit(target));
        Assert.Equal("the load order of profile 'Test Drive' changed since the check (OffMaster.esm switched off), so nothing was written; run the check again, then write.", ex.Message);
        Assert.False(File.Exists(PatchPath));
    }

    /// <summary>Round 3, point 1: the check measured OffMaster.esm (the profile had it on), and the modder unticked it before
    /// opening the results. It is not a plugin the check added, so the write is refused; worked out from the profile as it was
    /// at opening, it counted as added and the write went ahead from a winner the game no longer loads.</summary>
    [Fact]
    public async Task A_plugin_the_check_measured_and_the_modder_unticked_before_opening_the_results_refuses_the_write()
    {
        File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), new[] { "OffMaster.esm", "Sewers.esp" });
        var target = Opened();
        Assert.Null(target.WriteRefusal);
        Assert.Equal(new[] { "Sewers.esp" }, target.AddedByCheck!);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Commit(target));
        Assert.Equal("the load order of profile 'Test Drive' changed since the check (OffMaster.esm switched off), so nothing was written; run the check again, then write.", ex.Message);
        Assert.False(File.Exists(PatchPath));
    }

    /// <summary>Round 4, point 6: with "SkyWright - SewersPatch" already in the Output Folder the core writes SewersPatch_001;
    /// the masters read-back reads that file, the one the answer names, not the older patch of the asked name (which here
    /// needs Ghost.esm, a plugin the profile does not load). The older patch is left as it was.</summary>
    [Fact]
    public async Task A_write_beside_a_folder_of_the_same_name_reads_back_the_file_it_wrote()
    {
        var target = Opened();
        var ghost = ModKey.FromNameAndExtension("Ghost.esm");
        Directory.CreateDirectory(Path.GetDirectoryName(PatchPath)!);
        new SkyrimMod(ModKey.FromNameAndExtension("SewersPatch.esp"), SkyrimRelease.SkyrimSE).BeginWrite.ToPath(PatchPath).WithLoadOrder(ghost)
            .WithKnownMasters(new KeyedMasterStyle(ghost, MasterStyle.Full)).WithExtraIncludedMasters(ghost).Write();
        Assert.Contains("Ghost.esm", PatchWriter.MastersOf(PatchPath));
        var oldBytes = File.ReadAllBytes(PatchPath);
        var answer = await Commit(target);
        var made = Path.Combine(Output, "SkyWright - SewersPatch_001", "SewersPatch_001.esp");
        Assert.True(File.Exists(made), answer);
        Assert.Equal(made, PatchWriter.WrittenFile(answer, Output));
        Assert.DoesNotContain("Ghost.esm", answer);
        Assert.Equal(oldBytes, File.ReadAllBytes(PatchPath));
    }

    /// <summary>Round 5, point 2: a patch named with brackets reads back whole, through the core's own answer (so the parse
    /// and the sentence cannot drift apart unseen): the written file is found, and its masters are read.</summary>
    [Fact]
    public async Task A_patch_named_with_brackets_is_read_back_by_its_whole_name()
    {
        var answer = await Commit(Opened(), patch: "Foo (fix)");
        var file = PatchWriter.WrittenFile(answer, Output);
        Assert.Equal(Path.Combine(Output, "SkyWright - Foo (fix)", "Foo (fix).esp"), file);
        Assert.True(File.Exists(file), answer);
        Assert.DoesNotContain("could not be found", answer);
    }

    /// <summary>Round 4, point 5: an order with no mod list (as orderprobe writes its searched orders) records no winning
    /// files, so the results open with writes off, in one sentence, and nothing is staged or written.</summary>
    [Fact]
    public async Task Results_whose_order_records_no_mod_list_open_with_writes_off()
    {
        new CandidateFile(ConfigurationIdentity.CurrentSchema, "searched", "Test Drive", new[] { "OffMaster.esm", "Sewers.esp" }, null, Array.Empty<string>(), null).Write(OrderFile);
        var target = Opened(work: Path.Combine(_root, "work-nomods"));
        Assert.Null(target.OrderProfileDir);
        Assert.False(Directory.Exists(Path.Combine(_root, "work-nomods", "write-order")));
        Assert.Equal("these results do not record which mod each plugin came from, so writes are off for these results; run the check again from SkyWright to write on them.", target.WriteRefusal);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Commit(target));
        Assert.Equal(target.WriteRefusal, ex.Message);
        Assert.False(File.Exists(PatchPath));
    }

    /// <summary>Round 3, point 1: results with no baseline order to compare with open with writes off.</summary>
    [Fact]
    public void Results_that_do_not_record_what_the_check_added_open_with_writes_off()
    {
        File.Delete(Path.Combine(Bundle, "plan.json"));
        var target = Opened();
        Assert.Null(target.OrderProfileDir);
        // round 4, point 4: the modder's sentence alone; the missing file is in the log
        Assert.Equal("these results do not record which mods the check added, so writes are off for these results; run the check again to write on them.", target.WriteRefusal);
        string[] log; lock (WorkbenchHost.Log) log = WorkbenchHost.Log.ToArray();
        Assert.Contains(log, l => l.StartsWith("writes are off: these results do not record which mods", StringComparison.Ordinal)
                                  && l.Contains("no baseline load order beside " + OrderFile, StringComparison.Ordinal));
    }

    /// <summary>Round 3, point 2: the modder enables the patch SkyWright just wrote, as its answer asks; the next write still
    /// goes ahead. A plugin in a folder SkyWright did not mark is still a change and refused.</summary>
    [Fact]
    public async Task Enabling_the_patch_skywright_wrote_does_not_block_the_next_write_but_a_foreign_plugin_does()
    {
        var target = Opened() with { Output = Mods };                     // patches go into the mods folder, where MO2 loads them
        File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), new[] { "*OffMaster.esm", "*Sewers.esp" });
        File.WriteAllLines(Path.Combine(Profile, "modlist.txt"), new[] { "+SewersMod", "+BaseMod" });
        var first = Path.Combine(Mods, "SkyWright - SewersPatch", "SewersPatch.esp");
        var a1 = await Commit(target);
        Assert.True(File.Exists(first), a1);
        // the modder enables it in MO2
        File.WriteAllLines(Path.Combine(Profile, "loadorder.txt"), new[] { "OffMaster.esm", "Sewers.esp", "SewersPatch.esp" });
        File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), new[] { "*OffMaster.esm", "*Sewers.esp", "*SewersPatch.esp" });
        File.WriteAllLines(Path.Combine(Profile, "modlist.txt"), new[] { "+SkyWright - SewersPatch", "+SewersMod", "+BaseMod" });
        Assert.Null(target.WriteGate());
        var second = await Commit(target, patch: "SecondPatch");
        Assert.True(File.Exists(Path.Combine(Mods, "SkyWright - SecondPatch", "SecondPatch.esp")), second);
        // a plugin in a folder without SkyWright's mark, even one named like a SkyWright folder, is the modder's change
        PluginIn("Foreign.esp", "SkyWright - Foreign");
        File.WriteAllLines(Path.Combine(Profile, "loadorder.txt"), new[] { "OffMaster.esm", "Sewers.esp", "SewersPatch.esp", "Foreign.esp" });
        File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), new[] { "*OffMaster.esm", "*Sewers.esp", "*SewersPatch.esp", "*Foreign.esp" });
        File.WriteAllLines(Path.Combine(Profile, "modlist.txt"), new[] { "+SkyWright - Foreign", "+SkyWright - SewersPatch", "+SewersMod", "+BaseMod" });
        Assert.Equal("the load order of profile 'Test Drive' changed since the check (Foreign.esp switched on), so nothing was written; run the check again, then write.", target.WriteGate());
    }

    /// <summary>Round 4, point 2: SkyWright's owner mark lets a patch through only in the target's own Output Folder; a
    /// marked folder elsewhere (the mark travels with a copied folder) is the modder's change like any other.</summary>
    [Fact]
    public void A_marked_folder_outside_the_output_folder_is_still_a_change()
    {
        var outDir = Path.Combine(_root, "out-elsewhere"); Directory.CreateDirectory(outDir);
        var target = Opened() with { Output = outDir };
        PluginIn("Copied.esp", "SkyWright - Copied");
        File.WriteAllText(Path.Combine(Mods, "SkyWright - Copied", "meta.ini"), "[SkyWright]\ngenerated=true\n");
        Assert.True(SkyWright.Core.HousecarlOwnerMeta.MarksOwned(Path.Combine(Mods, "SkyWright - Copied")));
        File.WriteAllLines(Path.Combine(Profile, "loadorder.txt"), new[] { "OffMaster.esm", "Sewers.esp", "Copied.esp" });
        File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), new[] { "*OffMaster.esm", "*Sewers.esp", "*Copied.esp" });
        File.WriteAllLines(Path.Combine(Profile, "modlist.txt"), new[] { "+SkyWright - Copied", "+SewersMod", "+BaseMod" });
        Assert.Equal("the load order of profile 'Test Drive' changed since the check (Copied.esp switched on), so nothing was written; run the check again, then write.", target.WriteGate());
        Assert.Null((target with { Output = Mods }).WriteGate());          // the same folder in the Output Folder is SkyWright's own
    }

    /// <summary>The bundle's two orders rewritten: the check's (<paramref name="check"/>, mod folders <paramref name="mods"/>)
    /// and its baseline, the profile without the selection (<paramref name="baseline"/>).</summary>
    void Rebundle(string[] check, string[] baseline, string[] mods)
    {
        new CandidateFile(ConfigurationIdentity.CurrentSchema, "combined", "Test Drive", check, mods, Array.Empty<string>(), null).Write(OrderFile);
        new CandidateFile(ConfigurationIdentity.CurrentSchema, "without-selection", "Test Drive", baseline,
            mods.Where(m => m != "SewersMod").ToArray(), Array.Empty<string>(), null).Write(Path.Combine(Bundle, "candidates", "candidate-00-baseline.json"));
    }

    /// <summary>Round 3, point 3: two mods ship Sewers.esp; the check read SewersMod's. The modder then puts SewersAlt above
    /// it in MO2, so the game loads the other copy: the names agree but the file does not, and the write is refused.</summary>
    [Fact]
    public async Task The_same_plugin_from_another_mod_since_the_check_refuses_the_write()
    {
        Directory.CreateDirectory(Path.Combine(Mods, "SewersAlt"));
        File.Copy(Path.Combine(Mods, "SewersMod", "Sewers.esp"), Path.Combine(Mods, "SewersAlt", "Sewers.esp"));
        Rebundle(new[] { "OffMaster.esm", "Sewers.esp" }, new[] { "OffMaster.esm" }, new[] { "SewersMod", "SewersAlt", "BaseMod" });
        var target = Opened();
        Assert.EndsWith(Path.Combine("SewersMod", "Sewers.esp"), target.CheckWinners!["Sewers.esp"]);
        File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), new[] { "*OffMaster.esm", "*Sewers.esp" });
        File.WriteAllLines(Path.Combine(Profile, "modlist.txt"), new[] { "+SewersMod", "+SewersAlt", "+BaseMod" });
        Assert.Null(target.WriteGate());                                   // the check's copy wins: no change
        File.WriteAllLines(Path.Combine(Profile, "modlist.txt"), new[] { "+SewersAlt", "+SewersMod", "+BaseMod" });
        const string want = "the load order of profile 'Test Drive' changed since the check (Sewers.esp now comes from mod 'SewersAlt', not mod 'SewersMod'), so nothing was written; run the check again, then write.";
        Assert.Equal(want, target.WriteGate());
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Commit(target));
        Assert.Equal(want, ex.Message);
        Assert.False(File.Exists(PatchPath));
    }

    /// <summary>Round 3, point 4: the check placed Sewers.esp between OffMaster.esm and ModZ.esp. Enabled where the check had
    /// it, the write goes ahead; enabled at the end (MO2's choice), it is refused with where it goes. Two plugins the check
    /// did not add swapped is "plugins moved".</summary>
    [Fact]
    public async Task An_added_plugin_switched_on_where_the_check_had_it_writes_and_elsewhere_is_refused_with_its_place()
    {
        PluginIn("ModY.esp", "ModYMod"); PluginIn("ModZ.esp", "ModZMod");
        Rebundle(new[] { "OffMaster.esm", "ModY.esp", "Sewers.esp", "ModZ.esp" }, new[] { "OffMaster.esm", "ModY.esp", "ModZ.esp" },
                 new[] { "SewersMod", "ModZMod", "ModYMod", "BaseMod" });
        File.WriteAllLines(Path.Combine(Profile, "loadorder.txt"), new[] { "OffMaster.esm", "ModY.esp", "Sewers.esp", "ModZ.esp" });
        File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), new[] { "*OffMaster.esm", "*ModY.esp", "Sewers.esp", "*ModZ.esp" });
        File.WriteAllLines(Path.Combine(Profile, "modlist.txt"), new[] { "-SewersMod", "+ModZMod", "+ModYMod", "+BaseMod" });
        var target = Opened();
        Assert.Null(target.WriteGate());                                   // as at the check, the added mod still off
        // the modder enables Sewers where the check had it
        File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), new[] { "*OffMaster.esm", "*ModY.esp", "*Sewers.esp", "*ModZ.esp" });
        File.WriteAllLines(Path.Combine(Profile, "modlist.txt"), new[] { "+SewersMod", "+ModZMod", "+ModYMod", "+BaseMod" });
        Assert.Null(target.WriteGate());
        // ... or MO2 puts it last
        File.WriteAllLines(Path.Combine(Profile, "loadorder.txt"), new[] { "OffMaster.esm", "ModY.esp", "ModZ.esp", "Sewers.esp" });
        const string where = "Sewers.esp loads at another place in profile 'Test Drive' than in the check, so nothing was written; in MO2's Plugins tab put it right after ModY.esp and before ModZ.esp, where the check measured it, or run the check again, then write.";
        Assert.Equal(where, target.WriteGate());
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Commit(target));
        Assert.Equal(where, ex.Message);
        Assert.False(File.Exists(PatchPath));
        // two plugins the check did not add, swapped: the check's winners may no longer win
        File.WriteAllLines(Path.Combine(Profile, "loadorder.txt"), new[] { "OffMaster.esm", "ModZ.esp", "Sewers.esp", "ModY.esp" });
        Assert.Equal("the load order of profile 'Test Drive' changed since the check (plugins moved), so nothing was written; run the check again, then write.", target.WriteGate());
    }

    /// <summary>R79 (decision iv): a check that loaded a plugin as if checked although MO2 has it off (its mod enabled, its
    /// plugin unchecked) still writes; the write names the plugin, says to check it in MO2, and, as the patch needs it as a
    /// master, that the game will not start without it. The plugin comes from the one record of the check's choice.</summary>
    [Fact]
    public async Task R79_a_write_on_a_check_that_switched_a_plugin_on_says_to_check_it_in_MO2()
    {
        File.WriteAllLines(Path.Combine(Profile, "modlist.txt"), new[] { "+SewersMod", "+BaseMod" });
        using var rec = System.Text.Json.JsonDocument.Parse("""
            [{"mod": "SewersMod", "kept": ["Sewers.esp"], "leftOut": [], "switchedOn": ["Sewers.esp"], "modOff": false, "looseFiles": false}]
            """);
        new CandidateFile(ConfigurationIdentity.CurrentSchema, "combined", "Test Drive", new[] { "OffMaster.esm", "Sewers.esp" },
            new[] { "SewersMod", "BaseMod" }, Array.Empty<string>(),
            new Dictionary<string, System.Text.Json.JsonElement> { [SkyWright.Core.ScanPlugins.Key] = rec.RootElement.Clone() }).Write(OrderFile);
        var target = Opened();
        Assert.Equal(new[] { "Sewers.esp" }, target.SwitchedOnByCheck!);
        var answer = await Commit(target);
        Assert.True(File.Exists(PatchPath), answer);
        Assert.EndsWith("\nCheck Sewers.esp in MO2 before you use this patch: the check loaded it as if checked, and MO2 has it off; "
                        + "the patch needs it as a master, so the game will not start without it.", answer);
    }

    /// <summary>Round 3, point 5: a written plugin that is not where the write put it is said, not skipped.</summary>
    [Fact]
    public void A_written_plugin_that_cannot_be_found_is_said_instead_of_checking_nothing()
    {
        var gone = Path.Combine(Output, "SkyWright - Gone", "Gone.esp");
        Assert.Equal($"the written plugin Gone.esp could not be found at '{gone}' to check its masters; check in MO2 that every plugin it needs is enabled before playing.",
                     PatchMasters.AfterWrite(gone, Opened()));
    }

    /// <summary>Round 3, point 7: a profile file MO2 holds (here, locked with no sharing) refuses the write in one sentence,
    /// and nothing is written; at opening, the same lock leaves the results open with writes off and the reason.</summary>
    [Fact]
    public async Task A_profile_file_that_cannot_be_read_refuses_the_write_in_a_sentence()
    {
        var target = Opened();
        using (new FileStream(Path.Combine(Profile, "plugins.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var why = target.WriteGate();
            // round 4, point 3: one sentence naming the held file, at the write and at opening
            Assert.Equal("the file plugins.txt of profile 'Test Drive' is held open by another program, so nothing was written; let MO2 finish with the profile, then write again.", why);
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Commit(target));
            Assert.Equal(why, ex.Message);
            Assert.False(File.Exists(PatchPath));
            var opened = Opened(work: Path.Combine(_root, "work-locked"));
            Assert.Equal("the file plugins.txt of profile 'Test Drive' is held open by another program, so writes are off for these results; let MO2 finish with the profile, then open the results again.", opened.WriteRefusal);
        }
    }

    /// <summary>Round 3, point 6: each write's own gate line refuses on a changed profile, not only a new patch's: the write
    /// into a plugin (CommitIntoAsync), a repair through the writer (housecarl_apply), and a set repair (WriteSetAsync,
    /// before navedit is started). Nothing is written by any of them.</summary>
    [Fact]
    public async Task A_changed_profile_refuses_the_write_into_a_plugin_a_repairs_apply_and_a_set_repair()
    {
        var target = Opened();
        File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), new[] { "OffMaster.esm", "Sewers.esp" });
        const string want = "the load order of profile 'Test Drive' changed since the check (OffMaster.esm switched off), so nothing was written; run the check again, then write.";
        await using (var writer = PatchWriter.OpenInProcess(target, Path.Combine(_root, "writer-gates"), TestCorpus.Path, _ => { }))
        {
            var into = await Assert.ThrowsAsync<InvalidOperationException>(() => writer.CommitIntoAsync(
                new[] { new PendingEdit(Ref, Before, Before with { Position = new Vec3(40, 50, 60) }) }, "Sewers.esp", dryRun: false));
            Assert.Equal(want, into.Message);
            var apply = await Assert.ThrowsAsync<InvalidOperationException>(() => writer.CallAsync("housecarl_apply", new Dictionary<string, object?> { ["patch"] = "RepairPatch" }));
            Assert.Equal(want, apply.Message);
        }
        var navedit = Path.Combine(_root, "navedit-stand-in.cmd");
        File.WriteAllText(navedit, "@echo navedit stand-in ran\r\n@exit /b 9\r\n");
        var preview = new RepairPreview("r", "000A05:OffMaster.esm", Path.Combine(_root, "plan.json"), "emit", "cand", Array.Empty<RepairEntry>(), Array.Empty<string>(), new System.Text.Json.Nodes.JsonArray(), "s");
        var set = await Assert.ThrowsAsync<InvalidOperationException>(() => NavRepairLane.WriteSetAsync(preview, target, "SetPatch", navedit, "probe", Path.Combine(_root, "set-work")));
        Assert.Equal(want, set.Message);
        Assert.False(Directory.Exists(Path.Combine(_root, "set-work")), "navedit was started");
        Assert.Empty(Directory.EnumerateFileSystemEntries(Output));
    }

    /// <summary>Switching on the mod the check added (MO2 had it off) is no change from the check's order: the write goes ahead.</summary>
    [Fact]
    public async Task Switching_on_the_mod_the_check_added_still_writes()
    {
        var target = new WriteTarget(Instance, "Test Drive", Data, Output).OnCheckOrder(OrderFile, Work);
        File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), new[] { "*OffMaster.esm", "*Sewers.esp" });
        File.WriteAllLines(Path.Combine(Profile, "modlist.txt"), new[] { "+SewersMod", "+BaseMod" });
        Assert.Null(target.WriteGate());
        var answer = await Commit(target);
        Assert.True(File.Exists(PatchPath), answer);
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}
