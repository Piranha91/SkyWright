using System.Text.Json;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>V2-1 (Codex Q8): the scene is told the checked mod's masters from the scan's scope, and it opens whether that
/// set is known and empty, known and not empty, or could not all be read; in the last case a plane the checked mod seems to
/// leave alone, in a cell it edits, says on its hover and in the key that it may be from a master. Through the bundle's own
/// scope reader (<see cref="BundleConflicts.ScopeOf"/>), the arguments the app gives a scene it asks for
/// (<see cref="SceneDirector.ArgsFor"/>), viewprobe's own reading of them (<see cref="CheckedScope.Take"/>, which its argument
/// loop calls), the one function the scene asks for every plane, the key and the hover.</summary>
[Collection("Shell"), Trait("tier", "unit")]
public sealed class PlaneScopeTests
{
    static readonly FormKey Ws = FormKey.Factory("00003C:Skyrim.esm");
    static readonly FormKey Edited = FormKey.Factory("009001:Skyrim.esm"), Untouched = FormKey.Factory("009002:Skyrim.esm");

    static PlacedRef Plane(string key, float x) => new(FormKey.Factory(key), "REFR", null, new Vec3(x, 100, 0), new Vec3(0, 0, 0), 1f,
        new FormKey(ModKey.FromNameAndExtension("Skyrim.esm"), 0x17), false, false, false,
        Primitive: new PlacedPrimitiveInfo("PortalBox", new Vec3(200, 2, 100)));
    static PlacedRef Rock(string key, float x) => new(FormKey.Factory(key), "REFR", null, new Vec3(x, 100, 0), new Vec3(0, 0, 0), 1f,
        FormKey.Factory("0B0001:Skyrim.esm"), false, false, false);
    static CellPlacements Cell(FormKey cell, (int, int) grid, params PlacedRef[] refs) => new(cell, null, false, Ws, grid, refs, Array.Empty<NavmeshGeometry>());

    /// <summary>The scene's planes: M.esm defines a plane in the cell A.esp edits (grid 0,0) and one in the cell beside it that
    /// A.esp does not touch (grid 1,0); A.esp adds a plane of its own and places a rock in the edited cell.</summary>
    static Dictionary<string, (PlaneOrigin Origin, bool Maybe)> Scene(CheckedScope chk)
    {
        var walk = new List<(string Plugin, CellPlacements Cell)>
        {
            ("M.esm", Cell(Edited, (0, 0), Plane("0A0001:M.esm", 100))),
            ("M.esm", Cell(Untouched, (1, 0), Plane("0A0002:M.esm", 4200))),
            ("A.esp", Cell(Edited, (0, 0), Rock("000801:A.esp", 200), Plane("000802:A.esp", 300))),
        };
        var hist = new Dictionary<FormKey, PlaneHistory>();
        var placers = new PlanePlacers();
        var cellOf = new Dictionary<FormKey, FormKey>();
        var refs = new Dictionary<FormKey, PlacedRef>();
        foreach (var (plugin, cp) in walk)
        {
            foreach (var r in cp.Refs) { cellOf[r.FormKey] = cp.Cell; refs[r.FormKey] = r; if (r.Primitive is not null) PlaneHistory.Record(hist, r, plugin); }
            var (isTarget, inRing) = WinningRefWalk.Classify(cp, Edited, interior: false, ringRefs: true, Ws, (0, 0));
            placers.ObserveWalked(cp, plugin, isTarget, inRing, Ws);
        }
        return hist.ToDictionary(kv => kv.Key.ToString(), kv => PlaneOrigins.Of(refs[kv.Key], kv.Value, cellOf[kv.Key], Ws, interior: false, placers, chk));
    }

    static readonly LoadOrderSpec Order = new(@"C:\inst", "P", @"C:\game", null, "profile 'P'");

    /// <summary>What the app hands a scene for the results open now: <see cref="SceneDirector.ArgsFor"/> with the bundle's
    /// own scope, read from a plan whose target A.esp records <paramref name="footprintMasters"/> (null: not recorded) and a
    /// configuration holding <paramref name="config"/>' headers.</summary>
    static string[] ArgsFor(string? footprintMasters, params (string Name, string[] Masters)[] config)
    {
        var fp = footprintMasters is null ? "" : $$""", "footprint": { "masters": [ {{footprintMasters}} ] }""";
        using var plan = JsonDocument.Parse($$"""{ "targets": [ { "name": "A.esp"{{fp}} } ] }""");
        var cfg = config.Length == 0 ? null : new HarnessShared.ConfigurationIdentity(1, "fp", "test",
            config.Select(c => new HarnessShared.ConfigPlugin(c.Name, c.Name, "", 0, "Data", true, false, c.Masters)).ToList(),
            Array.Empty<HarnessShared.ConfigProvider>(), Array.Empty<HarnessShared.ConfigOverlay>(), "load-time", "baseline",
            Array.Empty<string>(), new Dictionary<string, string>());
        var scope = BundleConflicts.ScopeOf(plan.RootElement, new[] { "A.esp" }, cfg);
        var work = Path.Combine(Path.GetTempPath(), "i1-v21-" + Guid.NewGuid().ToString("N"));
        var before = Shell.Bundle;
        try
        {
            Shell.Bundle = new BundleConflicts { Dir = work, PlanId = "p", Arm = "candidate-01", Targets = ["A.esp"], VerifyPath = "", VerifySummary = "",
                                                 Rows = [], Notes = [], EmitsRead = [], Scope = scope };
            return SceneDirector.ArgsFor(new SceneRequest(Order, "009001:Skyrim.esm", null, "the test's cell"), work);
        }
        finally { Shell.Bundle = before; try { Directory.Delete(work, true); } catch { } }
    }

    static string[] After(string[] args, string flag) { int i = Array.IndexOf(args, flag); return i < 0 ? Array.Empty<string>() : args[(i + 1)..Math.Min(i + 2, args.Length)]; }

    [Fact]
    public void V2_1_a_known_empty_master_set_opens_the_scene_and_every_plane_it_does_not_add_reads_left_alone()
    {
        // A.esp records no master; the configuration agrees
        var args = ArgsFor("", ("A.esp", Array.Empty<string>()));
        Assert.Equal(new[] { "A.esp" }, After(args, "--checked"));
        Assert.Equal(new[] { "" }, After(args, "--checked-masters"));     // given, and empty
        Assert.DoesNotContain("--checked-masters-unread", args);
        var chk = CheckedScope.Read(args);
        Assert.True(chk.Refusal is null, $"viewprobe refuses the scene: {chk.Refusal}");
        Assert.Empty(chk.MasterSet);
        var s = Scene(chk);
        Assert.Equal((PlaneOrigin.Standing, false), s["0A0001:M.esm"]);   // M.esm is no master of A.esp: left alone, and sure
        Assert.Equal((PlaneOrigin.Standing, false), s["0A0002:M.esm"]);
        Assert.Equal((PlaneOrigin.Added, false), s["000802:A.esp"]);
    }

    [Fact]
    public void V2_1_a_known_master_set_opens_the_scene_and_a_masters_plane_in_an_edited_cell_is_from_a_master()
    {
        var args = ArgsFor("\"M.esm\"", ("A.esp", new[] { "M.esm" }), ("M.esm", Array.Empty<string>()));
        Assert.Equal(new[] { "M.esm" }, After(args, "--checked-masters"));
        Assert.DoesNotContain("--checked-masters-unread", args);
        var chk = CheckedScope.Read(args);
        Assert.True(chk.Refusal is null, $"viewprobe refuses the scene: {chk.Refusal}");
        var s = Scene(chk);
        Assert.Equal((PlaneOrigin.Inherited, false), s["0A0001:M.esm"]);
        Assert.Equal((PlaneOrigin.Standing, false), s["0A0002:M.esm"]);    // a master's plane in a cell A.esp does not edit
        Assert.Equal((PlaneOrigin.Added, false), s["000802:A.esp"]);
        var key = PlaneKey.Entries(Counts(s), through: false, filled: false, anyChecked: SceneDirector.CheckedKeyOf(args).Length > 0, Maybe(s));
        Assert.Equal("thin grey edge: occlusion plane the checked mod leaves alone", key.Single(e => e.Swatch == PlaneKey.Swatch.ThinGrey).Words);
    }

    [Fact]
    public void V2_1_an_unread_master_set_opens_the_scene_and_says_a_plane_left_alone_in_an_edited_cell_may_be_from_a_master()
    {
        // the plan records no masters for A.esp and no configuration was read: A.esp's header is unknown to the scope
        var args = ArgsFor(null);
        Assert.Equal(new[] { "" }, After(args, "--checked-masters"));
        Assert.Contains("--checked-masters-unread", args);
        var chk = CheckedScope.Read(args);
        Assert.True(chk.Refusal is null, $"viewprobe refuses the scene: {chk.Refusal}");
        var s = Scene(chk);
        Assert.Equal((PlaneOrigin.Standing, true), s["0A0001:M.esm"]);    // in the edited cell: may be from an unread master
        Assert.Equal((PlaneOrigin.Standing, false), s["0A0002:M.esm"]);   // not in a cell A.esp edits: left alone whatever M.esm is
        Assert.Equal((PlaneOrigin.Added, false), s["000802:A.esp"]);
        var key = PlaneKey.Entries(Counts(s), through: false, filled: false, anyChecked: SceneDirector.CheckedKeyOf(args).Length > 0, Maybe(s));
        var grey = key.Single(e => e.Swatch == PlaneKey.Swatch.ThinGrey);
        Assert.Equal("thin grey edge: occlusion plane the checked mod leaves alone (1 may be from a master)", grey.Words);
        Assert.Equal("2 occlusion planes the checked mod has nothing to do with. Not all of the checked mod's masters could be read, so 1 of them, "
                     + "standing in a cell the checked mod edits, may be from a master of it; hover one to see which plugin defines it", grey.Tip);
        var hover = PlaneOrigins.Words(Render("0A0001:M.esm", s["0A0001:M.esm"]));
        Assert.Equal("left alone by the checked mod (defined by M.esm), unless M.esm is one of its masters: not all of them could be read", hover);
        Assert.Equal("left alone by the checked mod (defined by M.esm)", PlaneOrigins.Words(Render("0A0002:M.esm", s["0A0002:M.esm"])));
    }

    /// <summary>viewprobe refuses only a --checked with no --checked-masters at all, in a sentence that is true.</summary>
    [Fact]
    public void V2_1_viewprobe_refuses_only_checked_plugins_given_with_no_master_option_at_all()
    {
        Assert.Equal(CheckedScope.MissingMasters, CheckedScope.Read(new[] { "--worklist", "w.json", "--checked", "A.esp", "--ring", "5" }).Refusal);
        Assert.Null(CheckedScope.Read(new[] { "--checked", "A.esp", "--checked-masters", "" }).Refusal);
        Assert.Null(CheckedScope.Read(new[] { "--worklist", "w.json" }).Refusal);
        Assert.DoesNotContain("SkyWright passes both", CheckedScope.MissingMasters);
    }

    /// <summary>V2-6: the reuse decision for a request made while a scene builds is the scene's own load order AND its checked
    /// set, through <see cref="SceneDirector.Request"/> itself (the call at its "a build is running" branch). A scene started
    /// for results whose scope read every master is reused for the same results, and not once the open results' scope could
    /// not read them all (another checked set).</summary>
    [Fact]
    public void V2_6_a_request_while_a_scene_builds_reuses_it_only_for_the_same_checked_set()
    {
        var whole = ArgsFor("\"M.esm\"", ("A.esp", new[] { "M.esm" }), ("M.esm", Array.Empty<string>()));
        using var plan = JsonDocument.Parse("""{ "targets": [ { "name": "A.esp", "footprint": { "masters": [ "M.esm" ] } } ] }""");
        var config = new HarnessShared.ConfigurationIdentity(1, "fp", "test",
            new[] { new HarnessShared.ConfigPlugin("A.esp", "A.esp", "", 0, "Data", false, false, new[] { "M.esm" }),
                    new HarnessShared.ConfigPlugin("M.esm", "M.esm", "", 0, "Data", true, false, Array.Empty<string>()) },
            Array.Empty<HarnessShared.ConfigProvider>(), Array.Empty<HarnessShared.ConfigOverlay>(), "load-time", "baseline",
            Array.Empty<string>(), new Dictionary<string, string>());
        bool Reused(ScanScope scope) => ShellCollection.Ui.Value.Invoke(() =>
        {
            var before = Shell.Bundle;
            try
            {
                Shell.Bundle = new BundleConflicts { Dir = Path.GetTempPath(), PlanId = "p", Arm = "candidate-01", Targets = ["A.esp"], VerifyPath = "", VerifySummary = "",
                                                     Rows = [], Notes = [], EmitsRead = [], Scope = scope };
                SceneDirector.Began(Order, null, whole);   // a scene building, with no scene shown yet
                Assert.Null(Shell.Current);
                SceneDirector.Request(new SceneRequest(Order, "009002:Skyrim.esm", null, "the test's next cell"));
                return !SceneDirector.HasPending && InteractiveViewer.CellRequest == "009002:Skyrim.esm";
            }
            finally { SceneDirector.Ended(); SceneDirector.Take(); InteractiveViewer.CellRequest = null; InteractiveViewer.CellRequestNav = null; Shell.Bundle = before; }
        });
        Assert.True(Reused(BundleConflicts.ScopeOf(plan.RootElement, new[] { "A.esp" }, config)), "the same results' scene was not reused");
        Assert.False(Reused(BundleConflicts.ScopeOf(plan.RootElement, new[] { "A.esp" }, null)), "a scene of another checked set was reused");
    }

    static Dictionary<PlaneOrigin, int> Counts(Dictionary<string, (PlaneOrigin Origin, bool Maybe)> s) => s.Values.GroupBy(v => v.Origin).ToDictionary(g => g.Key, g => g.Count());
    static int Maybe(Dictionary<string, (PlaneOrigin Origin, bool Maybe)> s) => s.Values.Count(v => v.Maybe);
    static PlaneRender Render(string key, (PlaneOrigin Origin, bool Maybe) o) =>
        new(FormKey.Factory(key), PlaneKind.PortalBox, new System.Numerics.Vector3(200, 2, 100), System.Numerics.Vector3.Zero, new Vec3(0, 0, 0), 1f,
            PlaneProvenance.Vanilla, "M.esm", null, new[] { "M.esm" }, "FE000801") { Origin = o.Origin, MaybeFromMaster = o.Maybe };
}
