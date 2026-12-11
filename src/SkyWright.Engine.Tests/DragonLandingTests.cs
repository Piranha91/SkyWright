using System.Numerics;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Core;
using Xunit;

namespace SkyWright.Engine.Tests;

public sealed class DragonLandingTests
{
    static readonly ModKey Mod = ModKey.FromNameAndExtension("DragonFixture.esm");
    static FormKey Key(uint n) => new(Mod, n);
    const SkyrimRelease Release = SkyrimRelease.SkyrimSE;

    [Fact]
    public void A_bare_deleted_perch_stays_in_the_census_as_deleted()
    {
        var catalog = new DragonLandingCatalog();
        catalog.Note(new Furniture(Key(0x899), Release) { Flags = Furniture.Flag.IsPerch }, "Base.esm");
        catalog.Note(new Furniture(Key(0x899), Release) { IsDeleted = true }, "Delete.esp");
        var deleted = Assert.Single(catalog.Bases);
        Assert.True(deleted.Deleted); Assert.Equal(DragonLandingKind.Perch, deleted.Kind); Assert.Equal("Delete.esp", deleted.Plugin);
        catalog.Note(new Furniture(Key(0x899), Release), "RestoreWithoutPerch.esp");
        Assert.Empty(catalog.Bases);
    }

    [Fact]
    public void Read_only_reports_refuse_every_input_root_including_an_external_base_directory()
    {
        var root = Path.Combine(Path.GetTempPath(), "DragonOutput-" + Guid.NewGuid().ToString("N"));
        string P(string name) => Path.Combine(root, name);
        var layout = new Mo2OutputLayout([P("instance"), P("base")], P("mods"), P("profiles"), P("profiles/Test"), P("overwrite"), P("game"), P("game/Data"));
        foreach (var folder in new[] { "instance", "base", "mods", "profiles", "overwrite", "game" })
        {
            Assert.NotNull(OutputFolderPolicy.ReadOnlyWorkRefusal(P(folder), layout));
            Assert.NotNull(OutputFolderPolicy.ReadOnlyWorkRefusal(P(folder + "/report"), layout));
        }
        Assert.Null(OutputFolderPolicy.ReadOnlyWorkRefusal(P("game-other/report"), layout));
        Assert.Null(OutputFolderPolicy.ReadOnlyWorkRefusal(P("reports"), layout));
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void Malformed_states_and_degenerate_geometry_never_pass()
    {
        Assert.Equal(DragonFitState.NotMeasured, DragonLandingFit.Combine("Landing", [new("pose", (DragonFitState)999, "invalid")]).State);
        Assert.Equal(DragonFitState.NotMeasured, DragonLandingFit.Combine("Landing", [new("pose", DragonFitState.Fits, "")]).State);
        var flat = new TriangleSoup([Vector3.Zero, Vector3.One, Vector3.One * 2], [0, 1, 2]);
        Assert.Equal(DragonFitState.NotMeasured, DragonLandingFit.SurfaceClearance(flat, [], true, 1).State);
    }

    [Fact]
    public void Real_plugins_preserve_moved_site_history_and_refuse_an_asset_changed_during_the_read()
    {
        var root = Directory.CreateTempSubdirectory("DragonCatalog-").FullName;
        try
        {
            var first = new SkyrimMod(Mod, Release);
            var furniture = new Furniture(Key(0x850), Release) { Flags = Furniture.Flag.IsPerch, Model = new() { File = "perch.nif" } };
            first.Furniture.Add(furniture);
            var cell = WrPlugins.Int(Key(0x851)); cell.Temporary.Add(WrPlugins.Ref(Key(0x852), furniture.FormKey, 100, 100));
            WrPlugins.FileInterior(first, cell);
            var second = new SkyrimMod(ModKey.FromNameAndExtension("DragonOverride.esp"), Release);
            var moved = WrPlugins.Int(cell.FormKey); moved.Temporary.Add(WrPlugins.Ref(Key(0x852), furniture.FormKey, 200, 100));
            WrPlugins.FileInterior(second, moved);
            var paths = new[] { WrPlugins.Save(root, first), WrPlugins.Save(root, second, first) };
            string data = Path.Combine(root, "Data"); Directory.CreateDirectory(Path.Combine(data, "meshes"));
            string asset = Path.Combine(data, "meshes", "perch.nif"); File.WriteAllText(asset, "not a NIF");
            using var assets = AssetResolver.Build("", "", data, [], []);
            DragonLandingReport Read(Action<string>? progress = null) => DragonLandingScan.Read(paths, Path.Combine(root, "cache"),
                assets.Capture(), root, "Fixture", "fixture identity", progress: progress);
            var report = Read(); var site = Assert.Single(report.Sites);
            Assert.Equal("DragonOverride.esp", site.Plugin); Assert.True(site.Moved); Assert.Equal(200, site.Position!.Value.X);
            Assert.Equal(new[] { "DragonFixture.esm", "DragonOverride.esp" }, site.Providers);
            Assert.Equal(DragonFitState.NotMeasured, report.PairResult.State);
            Assert.NotNull(Assert.Single(report.Previews, p => p.Asset.EndsWith("perch.nif")).Reason);
            var failure = Assert.Throws<InvalidDataException>(() => Read(line =>
            { if (line.StartsWith("Confirming")) File.WriteAllText(asset, "changed NIF"); }));
            Assert.Contains("changed while it was read", failure.Message);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Unnamed_custom_perch_is_structural_and_clearing_the_winner_flag_removes_it()
    {
        var c = new DragonLandingCatalog();
        c.Note(new Furniture(Key(0x800), Release) { Flags = Furniture.Flag.IsPerch }, "First.esm");
        Assert.Equal(DragonLandingKind.Perch, Assert.Single(c.Bases).Kind);
        c.Note(new Furniture(Key(0x800), Release) { EditorID = "DragonPerchTower" }, "Last.esp");
        Assert.Empty(c.Bases); // sabotage: classifying by name or retaining old flag fails this.
    }

    [Fact]
    public void Furniture_scripts_come_from_the_winning_base_and_can_be_cleared()
    {
        var c = new DragonLandingCatalog();
        c.Note(new Furniture(Key(0x898), Release) { Flags = Furniture.Flag.IsPerch,
            VirtualMachineAdapter = new() { Scripts = [new ScriptEntry { Name = "DragonPerchScript" }] } }, "Base.esm");
        Assert.Equal("DragonPerchScript", Assert.Single(Assert.Single(c.Bases).Scripts));
        c.Note(new Furniture(Key(0x898), Release) { Flags = Furniture.Flag.IsPerch }, "Override.esp");
        Assert.Empty(Assert.Single(c.Bases).Scripts);
    }

    [Fact]
    public void Keyword_interactions_and_special_perches_are_distinct_from_ground_pads()
    {
        var c = new DragonLandingCatalog();
        c.Note(new Furniture(DragonLandingCatalog.Key(0xCAB95), Release)
            { InteractionKeyword = new FormLinkNullable<IKeywordGetter>(DragonLandingCatalog.DragonKeyword) }, "Skyrim.esm");
        c.Note(new Furniture(DragonLandingCatalog.Key(0x700C, "Dawnguard.esm"), Release)
            { Flags = Furniture.Flag.IsPerch }, "Dawnguard.esm");
        Assert.Contains(c.Bases, b => b.Kind == DragonLandingKind.Mound);
        Assert.Contains(c.Bases, b => b.Kind == DragonLandingKind.WaterDive);
        Assert.DoesNotContain(c.Bases, b => b.Kind == DragonLandingKind.Ground);
    }

    [Fact]
    public void Sparse_default_object_override_keeps_the_other_marker_mapping()
    {
        var c = new DragonLandingCatalog();
        c.Note(new Static(Key(0x810), Release), "First.esm");
        c.Note(new Static(Key(0x811), Release), "First.esm");
        c.Note(new Static(Key(0x812), Release), "First.esm");
        DefaultObjectManager Defaults(params (string Use, FormKey Key)[] objects)
        {
            var m = new DefaultObjectManager(Key(0x820), Release) { Objects = [] };
            foreach (var (use, key) in objects) m.Objects.Add(new DefaultObject
                { Use = new RecordType(use), Object = new FormLink<ISkyrimMajorRecordGetter>(key) });
            return m;
        }
        c.Note(Defaults(("DLZM", Key(0x810)), ("DCZM", Key(0x811))), "First.esm");
        c.Note(Defaults(("DLZM", Key(0x812))), "Last.esp");
        Assert.Equal(Key(0x812), Assert.Single(c.Bases, b => b.Kind == DragonLandingKind.Ground).Key);
        Assert.Equal(Key(0x811), Assert.Single(c.Bases, b => b.Kind == DragonLandingKind.Crash).Key);
        Assert.Empty(c.Limits);
    }

    [Fact]
    public void Template_cycles_are_unknown_not_a_vanilla_scale_fallback()
    {
        var c = new DragonTypeCatalog();
        var race = new Race(Key(0x830), Release);
        race.Keywords = [new FormLink<IKeywordGetter>(DragonLandingCatalog.DragonKeyword)];
        c.Note(race, "First.esm");
        foreach (var (key, template) in new[] { (Key(0x840), Key(0x841)), (Key(0x841), Key(0x840)) })
        {
            var actor = new Npc(key, Release)
            { Race = new FormLinkNullable<IRaceGetter>(race.FormKey), Template = new FormLinkNullable<INpcSpawnGetter>(template), Height = 2f };
            actor.Configuration.TemplateFlags = NpcConfiguration.TemplateFlag.Traits;
            c.Note(actor, "First.esm");
        }
        Assert.Equal(2, c.Types().Count);
        Assert.All(c.Types(), d => { Assert.Null(d.NominalScale); Assert.Contains(d.NotMeasuredReasons, x => x.Contains("cycle")); });
    }

    [Fact]
    public void An_unvalidated_template_never_manufactures_an_effective_height()
    {
        var catalog = new DragonTypeCatalog();
        var race = new Race(Key(0x880), Release) { Keywords = [new FormLink<IKeywordGetter>(DragonLandingCatalog.DragonKeyword)] };
        catalog.Note(race, "Base.esm");
        var npc = new Npc(Key(0x881), Release) { Race = new FormLink<IRaceGetter>(race.FormKey), Height = 2,
            Template = new FormLinkNullable<INpcSpawnGetter>(Key(0x882)) };
        catalog.Note(npc, "Base.esm");
        var dragon = Assert.Single(catalog.Types());
        Assert.Equal(2, dragon.StoredActorHeight); Assert.Null(dragon.NominalScale);
        Assert.Contains(dragon.NotMeasuredReasons, s => s.Contains("inheritance has not been validated"));
    }

    [Fact]
    public void A_deleted_race_keeps_its_stored_inputs_but_cannot_supply_an_effective_height()
    {
        var catalog = new DragonTypeCatalog();
        var race = new Race(Key(0x890), Release) { Keywords = [new FormLink<IKeywordGetter>(DragonLandingCatalog.DragonKeyword)] };
        race.Height.Male = 1.25f;
        catalog.Note(race, "Base.esm");
        catalog.Note(new Npc(Key(0x891), Release) { Race = new FormLink<IRaceGetter>(race.FormKey), Height = 2 }, "Base.esm");
        Assert.Equal(2.5f, Assert.Single(catalog.Types()).NominalScale);
        race.IsDeleted = true;
        catalog.Note(race, "Delete.esp");
        var dragon = Assert.Single(catalog.Types());
        Assert.Equal(2, dragon.StoredActorHeight); Assert.Equal(1.25f, dragon.RaceHeight); Assert.Null(dragon.NominalScale);
        Assert.Contains(dragon.NotMeasuredReasons, s => s.Contains("race is missing or deleted"));
    }

    [Fact]
    public void An_empty_measurement_set_and_one_missing_component_never_pass()
    {
        Assert.Equal(DragonFitState.NotMeasured, DragonLandingFit.Combine("Landing", []).State);
        var clear = new DragonFitReading("Pose", DragonFitState.Fits, "Clear static surfaces.");
        Assert.Equal(DragonFitState.NotMeasured, DragonLandingFit.Combine("Landing", [clear, DragonLandingFit.Unknown("Approach", "Unknown path.")]).State);
        var hit = new DragonFitReading("Pose", DragonFitState.DoesNotFit, "Wing crosses a wall.", "wall");
        Assert.Equal(DragonFitState.DoesNotFit, DragonLandingFit.Combine("Landing", [hit, DragonLandingFit.Unknown("Approach", "Unknown path.")]).State);
    }

    static TriangleSoup Tri(params Vector3[] v) => new(v, [0, 1, 2]);

    [Fact]
    public void Static_surface_test_distinguishes_clear_crossing_and_missing_geometry()
    {
        var pose = Tri(new(0, 0, 0), new(10, 0, 0), new(0, 10, 0));
        var far = Tri(new(0, 0, 10), new(10, 0, 10), new(0, 10, 10));
        var wall = Tri(new(2, 2, -3), new(2, 2, 3), new(8, 2, 0));
        Assert.Equal(DragonFitState.Fits, DragonLandingFit.SurfaceClearance(pose, [("far", far)], true, 1).State);
        Assert.Equal(DragonFitState.DoesNotFit, DragonLandingFit.SurfaceClearance(pose, [("wall", wall)], true, 1).State);
        Assert.Equal(DragonFitState.NotMeasured, DragonLandingFit.SurfaceClearance(pose, [("missing", null)], true, 1).State);
        Assert.Equal(DragonFitState.NotMeasured, DragonLandingFit.SurfaceClearance(pose, [("far", far)], false, 1).State);
        Assert.Equal(DragonFitState.NotMeasured, DragonLandingFit.SurfaceClearance(pose, [], true, float.NaN).State);
        Assert.Equal(DragonFitState.NotMeasured, DragonLandingFit.SurfaceClearance(TriangleSoup.Empty, [], true, 1).State);
    }

    [Fact]
    public void Report_roundtrip_preserves_unknown_and_rejects_fabricated_proof()
    {
        var report = new DragonLandingReport(1, DragonLandingFit.Version, DateTimeOffset.UtcNow, "lab", "fixture", "identity",
            [], [], [], [], [], DragonLandingFit.UnmeasuredLanding(), ["No live game measurement."]);
        string dir = Path.Combine(Path.GetTempPath(), "dragon-report-" + Guid.NewGuid().ToString("N"));
        try
        {
            DragonLandingReportIo.Write(dir, report);
            var back = DragonLandingReportIo.Read(Path.Combine(dir, "dragon-landings.json"));
            Assert.Equal(DragonFitState.NotMeasured, back.PairResult.State);
            Assert.Contains("not measured for every pair", File.ReadAllText(Path.Combine(dir, "dragon-landings.md")));
            var fabricated = report with { RequiredMeasurements = report.RequiredMeasurements.Select(r => r with { State = DragonFitState.Fits }).ToArray() };
            Assert.Throws<InvalidDataException>(() => DragonLandingReportIo.Write(dir, fabricated));
            Assert.Equal(DragonFitState.NotMeasured, DragonLandingReportIo.Read(Path.Combine(dir, "dragon-landings.json")).PairResult.State);
            Assert.Throws<InvalidDataException>(() => DragonLandingReportIo.Validate(report with { Schema = 999 }));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
