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
public sealed class CandidateProfileWriteTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-candprof-" + Guid.NewGuid().ToString("N"));
    string Instance => Path.Combine(_root, "instance");
    string Mods => Path.Combine(Instance, "mods");
    string Profile => Path.Combine(Instance, "profiles", "Test Drive");
    string Data => Path.Combine(_root, "game", "Data");
    string Output => Path.Combine(_root, "output");
    string Work => Path.Combine(_root, "work");
    string OrderFile => Path.Combine(_root, "candidate.json");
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
        // the check's load order: both on
        new CandidateFile(ConfigurationIdentity.CurrentSchema, "baseline", "Test Drive", new[] { "OffMaster.esm", "Sewers.esp" },
            new[] { "SewersMod", "BaseMod" }, Array.Empty<string>(), null).Write(OrderFile);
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

    async Task<string> Commit(WriteTarget target, FormKey? which = null)
    {
        await using var writer = PatchWriter.OpenInProcess(target, Path.Combine(_root, "writer-" + Guid.NewGuid().ToString("N")), TestCorpus.Path, _ => { });
        return await writer.CommitAsync(new[] { new PendingEdit(which ?? Ref, Before, Before with { Position = new Vec3(40, 50, 60) }) }, "SewersPatch", false);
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
    public async Task On_the_profiles_own_order_the_same_move_gets_no_patch_mastering_the_switched_off_plugin()
    {
        // the defect correction 1 removes: the profile's own order has no Sewers.esp loaded, so the move has nothing to
        // master; this pins that the fixture really is the switched-off case
        string answer;
        try { answer = await Commit(new WriteTarget(Instance, "Test Drive", Data, Output)); }
        catch (InvalidOperationException ex) { answer = ex.Message; }
        if (File.Exists(PatchPath))
        {
            using var written = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE);
            Assert.DoesNotContain(written.ModHeader.MasterReferences, m => m.Master.FileName.String == "Sewers.esp");
        }
        Assert.False(string.IsNullOrEmpty(answer));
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
