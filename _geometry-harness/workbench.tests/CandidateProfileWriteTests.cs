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
    static readonly RefPlacementEdit.Pose Before = new(new Vec3(10, 20, 30), new Vec3(0, 0, 0), 1);

    public CandidateProfileWriteTests()
    {
        Directory.CreateDirectory(Data); Directory.CreateDirectory(Profile); Directory.CreateDirectory(Output);
        var b = new SkyrimMod(Base, SkyrimRelease.SkyrimSE);
        b.Statics.Add(new Static(new FormKey(Base, 0x800), SkyrimRelease.SkyrimSE) { EditorID = "CpStatic" });
        Save(b, "BaseMod");
        var s = new SkyrimMod(Sewers, SkyrimRelease.SkyrimSE);
        var cell = new Cell(new FormKey(Sewers, 0x801), SkyrimRelease.SkyrimSE) { EditorID = "CpSewers", Flags = Cell.Flag.IsInteriorCell };
        cell.Temporary.Add(new PlacedObject(Ref, SkyrimRelease.SkyrimSE)
        {
            EditorID = "CpGate", Base = new FormLinkNullable<IPlaceableObjectGetter>(new FormKey(Base, 0x800)),
            Placement = new Placement { Position = new P3Float(10, 20, 30), Rotation = new P3Float(0, 0, 0) },
        });
        var block = new CellBlock { BlockNumber = 1, GroupType = GroupTypeEnum.InteriorCellBlock };
        var sub = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        sub.Cells.Add(cell); block.SubBlocks.Add(sub); s.Cells.Records.Add(block);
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

    void Save(SkyrimMod mod, string modFolder, params ModKey[] masters)
    {
        var dir = Path.Combine(Mods, modFolder); Directory.CreateDirectory(dir);
        mod.BeginWrite.ToPath(Path.Combine(dir, mod.ModKey.FileName)).WithLoadOrder(masters)
            .WithKnownMasters(masters.Select(k => new KeyedMasterStyle(k, MasterStyle.Full)).ToArray())
            .WithExtraIncludedMasters(masters).Write();
    }

    string PatchPath => Path.Combine(Output, "SkyWright - SewersPatch", "SewersPatch.esp");

    async Task<string> Commit(WriteTarget target)
    {
        await using var writer = PatchWriter.OpenInProcess(target, Path.Combine(_root, "writer-" + Guid.NewGuid().ToString("N")), TestCorpus.Path, _ => { });
        return await writer.CommitAsync(new[] { new PendingEdit(Ref, Before, Before with { Position = new Vec3(40, 50, 60) }) }, "SewersPatch", false);
    }

    Dictionary<string, byte[]> ProfileBytes() => Directory.EnumerateFiles(Profile).ToDictionary(f => Path.GetFileName(f), File.ReadAllBytes);

    [Fact]
    public async Task A_move_of_a_switched_off_mods_object_is_written_on_the_checks_order_with_its_plugin_as_a_master()
    {
        var profileBefore = ProfileBytes();
        var own = new WriteTarget(Instance, "Test Drive", Data, Output);
        var staged = CandidateProfile.Stage(OrderFile, own.OwnProfileDir, Work);
        Assert.StartsWith(Path.Combine(Work, "write-order"), staged);
        Assert.Equal(new[] { "*OffMaster.esm", "*Sewers.esp" }, File.ReadAllLines(Path.Combine(staged, "plugins.txt")));
        var target = own with { OrderProfileDir = staged };
        Assert.Equal(staged, target.ProfileDir);
        Assert.Equal(Profile, target.OwnProfileDir);              // the status line still reads the profile's own lists

        var answer = await Commit(target);
        Assert.True(File.Exists(PatchPath), answer);
        using var written = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE);
        Assert.Equal(new P3Float(40, 50, 60), written.EnumerateMajorRecords<IPlacedObjectGetter>().Single(r => r.FormKey == Ref).Placement!.Position);
        var masters = written.ModHeader.MasterReferences.Select(m => m.Master.FileName.String).ToList();
        Assert.Contains("Sewers.esp", masters);
        Assert.Contains("OffMaster.esm", masters);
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

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}
