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
        // called with no reason (RI1d-1: the window's key gives the scene's own, PlaneScopeTests.RI1d_1_…)
        Assert.Equal("2 occlusion planes the checked mod has nothing to do with. Not all of the mod's masters are known, so 1 of these planes, "
                     + "standing in a cell the checked mod edits, may be from a master of it", grey.Tip);
        // the 3D view has no hover over a plane (a click or a hover picks only drawn objects and the landscape): the tip
        // sends the modder to none
        Assert.DoesNotContain("hover", grey.Tip, StringComparison.OrdinalIgnoreCase);
        Assert.False(WorkbenchHost.Pickable(new PickShape { Kind = PickKind.Plane }, terrainShown: true));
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

    const System.Reflection.BindingFlags Own = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

    /// <summary>A shown scene of cell 009001:Skyrim.esm (read-only off), with no staged edit, and the occlusion planes it
    /// counted: as the host stands between frames.</summary>
    static WorkbenchHost Shown(Dictionary<PlaneOrigin, int>? planes = null, int maybe = 0, int unbroken = 0)
    {
        var opt = (InteractiveOptions)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(InteractiveOptions));
        opt.CellKey = FormKey.Factory("009001:Skyrim.esm"); opt.CellLabel = "009001:Skyrim.esm";
        opt.PlaneOrigins = planes ?? new(); opt.PlanesMaybeFromMaster = maybe; opt.PlaneEdgesUnbroken = unbroken;
        var host = (WorkbenchHost)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(WorkbenchHost));
        typeof(WorkbenchHost).GetField("_opt", Own)!.SetValue(host, opt);
        typeof(WorkbenchHost).GetField("_navCompare", Own)!.SetValue(host, new NavCompare());
        typeof(WorkbenchHost).GetField("_session", Own)!.SetValue(host, new EditSession(Array.Empty<RefOcclusion>()));
        return host;
    }

    /// <summary>The results open now: a plan whose target A.esp records M.esm, with the configuration's headers
    /// (<paramref name="read"/>) or none (its masters' headers unread).</summary>
    static ScanScope ScopeA(bool read)
    {
        using var plan = JsonDocument.Parse("""{ "targets": [ { "name": "A.esp", "footprint": { "masters": [ "M.esm" ] } } ] }""");
        var config = new HarnessShared.ConfigurationIdentity(1, "fp", "test",
            new[] { new HarnessShared.ConfigPlugin("A.esp", "A.esp", "", 0, "Data", false, false, new[] { "M.esm" }),
                    new HarnessShared.ConfigPlugin("M.esm", "M.esm", "", 0, "Data", true, false, Array.Empty<string>()) },
            Array.Empty<HarnessShared.ConfigProvider>(), Array.Empty<HarnessShared.ConfigOverlay>(), "load-time", "baseline",
            Array.Empty<string>(), new Dictionary<string, string>());
        return BundleConflicts.ScopeOf(plan.RootElement, new[] { "A.esp" }, read ? config : null);
    }

    /// <summary>RP2-1: the tip of the key's "thin grey edge" entry for a scene the app starts while <paramref name="results"/> are
    /// open, through <see cref="SceneDirector.ArgsFor"/>, <see cref="SceneDirector.Began"/> and the window's
    /// <see cref="WorkbenchHost.PlaneKeyEntries"/>; null when the scene is not told the masters are not all known. Call it on
    /// the Shell collection's UI thread.</summary>
    internal static string? KeyTip(BundleConflicts results)
    {
        var before = Shell.Bundle;
        var work = Path.Combine(Path.GetTempPath(), "t1-rp21-" + Guid.NewGuid().ToString("N"));
        try
        {
            Shell.Bundle = results;
            var args = SceneDirector.ArgsFor(new SceneRequest(Order, "009001:Skyrim.esm", null, "the test's cell"), work);
            if (!args.Contains("--checked-masters-unread")) return null;
            SceneDirector.Began(Order, null, args);
            return Shown(new() { [PlaneOrigin.Standing] = 2 }, 1).PlaneKeyEntries(through: false, filled: false)
                .Single(e => e.Swatch == PlaneKey.Swatch.ThinGrey).Tip;
        }
        finally { SceneDirector.Ended(); Shell.Bundle = before; try { Directory.Delete(work, true); } catch { } }
    }

    static BundleConflicts Results(ScanScope scope) => new() { Dir = Path.GetTempPath(), PlanId = "p", Arm = "candidate-01", Targets = ["A.esp"], VerifyPath = "",
                                                               VerifySummary = "", Rows = [], Notes = [], EmitsRead = [], Scope = scope };

    /// <summary>V2-6: a request for the cell a shown scene already shows reuses it only when the open results' checked set
    /// is the scene's own, through <see cref="SceneDirector.Request"/> itself (the call in its "a scene is shown" branch).
    /// The scene was built for results that read every master; the same results reuse it, results whose masters could not
    /// all be read (another checked set) rebuild it.</summary>
    [Fact]
    public void V2_6_a_request_for_the_shown_cell_reuses_the_scene_only_for_the_same_checked_set()
    {
        var whole = ArgsFor("\"M.esm\"", ("A.esp", new[] { "M.esm" }), ("M.esm", Array.Empty<string>()));
        (string Said, string? Why) Ask(ScanScope scope) => ShellCollection.Ui.Value.Invoke(() =>
        {
            var before = Shell.Bundle; var current = Shell.Current;
            try
            {
                Shell.Bundle = Results(scope);
                SceneDirector.Began(Order, null, whole);
                Shell.Current = Shown();
                var said = SceneDirector.Request(new SceneRequest(Order, "009001:Skyrim.esm", null, "the test's cell", ReadOnly: false));
                return (said, SceneDirector.LastRebuildWhy);
            }
            finally
            {
                Shell.Current = current; SceneDirector.Ended(); SceneDirector.Take(); Shell.Bundle = before;
                InteractiveViewer.CellRequest = null; InteractiveViewer.CellRequestNav = null; Shell.SetBanner("");
            }
        });
        var same = Ask(ScopeA(read: true));
        Assert.True(same.Why is null, $"the same results' scene was rebuilt: {same.Why}");
        Assert.Equal("cell 009001:Skyrim.esm is the scene shown", same.Said);
        // the same checked mod and masters, but not every master's header read: only the completeness differs
        var unread = Ask(ScopeA(read: false));
        Assert.True(unread.Why == "the checked mod differs", $"a shown scene whose masters were all read was reused for results that could not read them: {unread.Said}");
        // results of another mod on the same load order
        using var planB = JsonDocument.Parse("""{ "targets": [ { "name": "B.esp", "footprint": { "masters": [ ] } } ] }""");
        var other = Ask(BundleConflicts.ScopeOf(planB.RootElement, new[] { "B.esp" }, null));
        Assert.True(other.Why == "the checked mod differs", $"a shown scene of another checked mod was reused: {other.Said}");
    }

    /// <summary>V2-6: the first scene of opened results is told the results' checked mod and its masters, through the app's
    /// own opening of a bundle (<c>Program.OpenBundle</c>, the Open control and <c>--bundle</c>), whose arguments viewprobe
    /// reads: a checked plugin whose header records no master (a known empty set, given as an empty value), and one whose
    /// header the scan did not record (the masters given as unread).</summary>
    [Fact]
    public void V2_6_opened_results_first_scene_is_told_the_checked_mod_and_whether_its_masters_were_read()
    {
        var known = OpenedArgs("[ ]");
        Assert.Equal(new[] { FindingsBundle.Sel }, After(known, "--checked"));
        Assert.Equal(new[] { "" }, After(known, "--checked-masters"));
        Assert.DoesNotContain("--checked-masters-unread", known);
        Assert.Null(CheckedScope.Read(known).Refusal);
        var unread = OpenedArgs(null);
        Assert.Equal(new[] { FindingsBundle.Sel }, After(unread, "--checked"));
        Assert.Equal(new[] { "" }, After(unread, "--checked-masters"));
        Assert.Contains("--checked-masters-unread", unread);
    }

    /// <summary>Codex Q29-C: results opened with checked-mod options already on the command line (another mod's, from an
    /// earlier start) kept them and added the results' own, so viewprobe read the union of both while the scene's key
    /// (<see cref="SceneDirector.CheckedKeyOf"/>) read the first pair: the planes classified against one checked set and the
    /// scene filed under another. The results' own checked mod is the one the first scene is told, once.</summary>
    [Fact]
    public void Q29C_opened_results_replace_checked_options_given_on_the_command_line()
    {
        var args = OpenedArgs("[ ]", "--checked", "Stale.esp", "--checked-masters", "Old.esm", "--checked-masters-unread");
        Assert.Equal(1, args.Count(a => a == "--checked"));
        Assert.Equal(1, args.Count(a => a == "--checked-masters"));
        var read = CheckedScope.Read(args);
        Assert.Equal(new[] { FindingsBundle.Sel }, read.Plugins.ToArray());
        Assert.Empty(read.MasterSet);
        Assert.False(read.MastersUnread);
        Assert.Equal(SceneDirector.CheckedKeyOf(OpenedArgs("[ ]")), SceneDirector.CheckedKeyOf(args));
    }

    /// <summary>A bundle opened as the window opens it (<c>Program.OpenBundle</c> on the shell's thread), its plan's target
    /// recording <paramref name="footprintMasters"/> (a JSON array; null: no record), with <paramref name="extra"/> on the
    /// command line; viewprobe's arguments for its first scene.</summary>
    internal static string[] OpenedArgs(string? footprintMasters, params string[] extra)
    {
        using var f = new FindingsBundle();
        var planPath = Path.Combine(f.Dir, "plan.json");
        var plan = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(planPath))!;
        if (footprintMasters is not null)
            plan["targets"]![0]!["footprint"] = new System.Text.Json.Nodes.JsonObject { ["masters"] = System.Text.Json.Nodes.JsonNode.Parse(footprintMasters) };
        File.WriteAllText(planPath, plan.ToJsonString());
        var open = typeof(PatchWriter).Assembly.GetType("Workbench.Program")!.GetMethod("OpenBundle", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        Environment.SetEnvironmentVariable("WB_RUNCONTROL", Path.Combine(f.Root, "fake_runcontrol.cmd"));
        Environment.SetEnvironmentVariable("WB_SEVERITY", Path.Combine(f.Root, "severity.json"));
        Environment.SetEnvironmentVariable("WB_OUT", Path.Combine(f.Root, "work"));
        try
        {
            return ShellCollection.Ui.Value.Invoke(() =>
            {
                var before = Shell.Bundle;
                try { return (string[])open.Invoke(null, new object[] { new[] { "--bundle", f.Dir, "--arm", "candidate-01" }.Concat(extra).ToArray() })!; }
                finally { Shell.Bundle = before; }
            });
        }
        finally { foreach (var v in new[] { "WB_RUNCONTROL", "WB_SEVERITY", "WB_OUT" }) Environment.SetEnvironmentVariable(v, null); }
    }

    /// <summary>V2-6: the key's "a mod is checked" is the scene's own checked set (<see cref="SceneDirector.BuiltChecked"/>),
    /// read where the window's key reads it (<see cref="WorkbenchHost.PlaneKeyEntries"/>): a scene built before results were
    /// open classified nothing, so its key says no mod is being checked even once results are open; and the scene's own
    /// count of planes that may be from a master reaches the key.</summary>
    [Fact]
    public void V2_6_the_key_says_a_mod_is_checked_only_for_a_scene_built_with_one()
    {
        var whole = ArgsFor("\"M.esm\"", ("A.esp", new[] { "M.esm" }), ("M.esm", Array.Empty<string>()));
        string Grey(string[] built, int maybe) => ShellCollection.Ui.Value.Invoke(() =>
        {
            var before = Shell.Bundle;
            try
            {
                Shell.Bundle = Results(ScopeA(read: true));                 // results with a checked mod are open
                SceneDirector.Began(Order, null, built);
                var key = Shown(new() { [PlaneOrigin.Standing] = 3 }, maybe).PlaneKeyEntries(through: false, filled: false);
                return key.Single(e => e.Swatch == PlaneKey.Swatch.ThinGrey).Words;
            }
            finally { SceneDirector.Ended(); Shell.Bundle = before; }
        });
        Assert.Equal("thin grey edge: occlusion plane (no mod is being checked)", Grey(new[] { "--worklist", "w.json" }, 0));
        Assert.Equal("thin grey edge: occlusion plane the checked mod leaves alone", Grey(whole, 0));
        Assert.Equal("thin grey edge: occlusion plane the checked mod leaves alone (2 may be from a master)", Grey(whole, 2));
    }

    /// <summary>RI1d-1: the key's tip for planes that may be from a master says why the checked mod's masters are not all known
    /// in the results' own sentence (<see cref="ScanScope.BlindSaying"/>, the owner of the results' note too): "could not be
    /// read" only where the scan recorded a header it could not read, and for an older scan that did not record them, that it
    /// did not and to scan again. Through the emit a probe writes (<see cref="UnreadHeaderScopeTests"/>' made-up load order),
    /// the results' scope reader, the arguments the app gives a scene (<see cref="SceneDirector.ArgsFor"/>), the scene's start
    /// (<see cref="SceneDirector.Began"/>) and the window's key (<see cref="WorkbenchHost.PlaneKeyEntries"/>).</summary>
    [Fact]
    public void RI1d_1_the_keys_tip_says_could_not_be_read_only_where_the_scan_recorded_it()
    {
        using var made = new UnreadHeaderScopeTests();
        string Tip(ScanScope scope) => ShellCollection.Ui.Value.Invoke(() =>
        {
            var before = Shell.Bundle;
            var work = Path.Combine(Path.GetTempPath(), "k1-ri1d1-" + Guid.NewGuid().ToString("N"));
            try
            {
                Shell.Bundle = Results(scope);
                var args = SceneDirector.ArgsFor(new SceneRequest(Order, "009001:Skyrim.esm", null, "the test's cell"), work);
                Assert.Contains("--checked-masters-unread", args);
                SceneDirector.Began(Order, null, args);
                return Shown(new() { [PlaneOrigin.Standing] = 2 }, 1).PlaneKeyEntries(through: false, filled: false)
                    .Single(e => e.Swatch == PlaneKey.Swatch.ThinGrey).Tip;
            }
            finally { SceneDirector.Ended(); Shell.Bundle = before; try { Directory.Delete(work, true); } catch { } }
        });
        const string Lead = "2 occlusion planes the checked mod has nothing to do with. ";
        const string So = "1 of these planes, standing in a cell the checked mod edits, may be from a master of it";
        // the scan recorded M.esm's header as not read
        Assert.Equal(Lead + "A master's header could not be read, so " + So,
                     Tip(UnreadHeaderScopeTests.Scope(made.Emitted(), "A.esp", """[ "M.esm" ]""")));
        // an older scan read Lonely.esp's header but did not record that it did
        var older = Tip(UnreadHeaderScopeTests.Scope(made.Emitted(older: true), "Lonely.esp", null));
        Assert.Equal(Lead + "This scan did not record all of the mod's masters, so " + So + "; scan again to settle it", older);
        Assert.DoesNotContain("could not be read", older);
    }

    /// <summary>Codex Q30: when the scene drew any plane edge unbroken because it is too short to cut into dashes where it
    /// stands, the window's key (<see cref="WorkbenchHost.PlaneKeyEntries"/>) says how many in a line of its own, after the
    /// edge styles; with none, it says nothing.</summary>
    [Fact]
    public void Q30_2_the_key_says_how_many_plane_edges_are_drawn_unbroken()
    {
        string?[] Notes(int n) => ShellCollection.Ui.Value.Invoke(() =>
            Shown(new() { [PlaneOrigin.Moved] = 1, [PlaneOrigin.Standing] = 2 }, 0, n).PlaneKeyEntries(through: true, filled: false)
                .Select(e => e.Swatch == PlaneKey.Swatch.Note ? e.Words : null).ToArray());
        Assert.Equal(new string?[] { null, null, "12 plane edges drawn unbroken: too short to dash where they stand", null }, Notes(12));
        Assert.Equal("1 plane edge drawn unbroken: too short to dash where it stands", Notes(1)[2]);
        Assert.All(Notes(0), w => Assert.Null(w));
    }

    static Dictionary<PlaneOrigin, int> Counts(Dictionary<string, (PlaneOrigin Origin, bool Maybe)> s) => s.Values.GroupBy(v => v.Origin).ToDictionary(g => g.Key, g => g.Count());
    static int Maybe(Dictionary<string, (PlaneOrigin Origin, bool Maybe)> s) => s.Values.Count(v => v.Maybe);
    static PlaneRender Render(string key, (PlaneOrigin Origin, bool Maybe) o) =>
        new(FormKey.Factory(key), PlaneKind.PortalBox, new System.Numerics.Vector3(200, 2, 100), System.Numerics.Vector3.Zero, new Vec3(0, 0, 0), 1f,
            PlaneProvenance.Vanilla, "M.esm", null, new[] { "M.esm" }, "FE000801") { Origin = o.Origin, MaybeFromMaster = o.Maybe };
}
