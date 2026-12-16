using Mutagen.Bethesda.Plugins;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>M5e (review M5d: RM5d-1, RM5d-2, RM5d-3): what the window says about a re-check that ended while its row was not
/// shown must be true. Each case enters through <see cref="WorkbenchHost.StartRecheck"/> on hosts with no window and no GL
/// (<see cref="NavCompareOpenTests.Hosted"/>) and opens rows through the real <see cref="Shell.OpenRow"/>, as
/// <see cref="RecheckEarlierResultTests"/> does. A row in another cell goes the real cell-switch route as far as the app
/// goes in a test: <see cref="Shell.OpenRef"/>'s <c>ClickPlan.Switch</c>, <see cref="SceneDirector.Request"/>'s rebuild
/// branch, then what viewprobe and Program do once the shown frame stops (<see cref="LandScene"/>, as
/// <c>NavCompareOpenTests.Land</c> does), a new host, and its <see cref="WorkbenchHost.MarkShown"/>,
/// <see cref="WorkbenchHost.LandShown"/> and <see cref="WorkbenchHost.LandFirstFrame"/>. What stands in: the probe run
/// (<see cref="WorkbenchHost.RecheckRun"/>, held per row until the test releases it), viewprobe's build of the new cell (a
/// windowless host is made the shown scene), and the patch (an empty file). Row identities are this class's own.</summary>
[Collection("Shell"), Trait("tier", "integration")]
public sealed class RecheckEvidenceTests
{
    const string OpenCell = "009001:Skyrim.esm", OtherCell = "000902:HcWiBase.esm";
    const string KeyA = "000999:HcWiBase.esm", KeyB = "000997:HcWiBase.esm";
    /// <summary>The banner a resolved re-check of a one-object row says (Recheck.Banner, as M5b's const worked it by hand).</summary>
    const string Resolved = "re-check of the open clash: resolved. no new conflict involving the moved reference. (m5e held run; 1.0 s)";
    const System.Reflection.BindingFlags Own = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

    static RankedRow Row(string tag, int rank, string refKey, string cell) =>
        new(rank, new ConflictRow(tag + "|" + refKey, "geometry.m5-no-probe", "OVERLAP", "HcWiBase.esm", "HcWiMove.esp", "", refKey, null,
                                  HarnessShared.PhysicalState.Holds, cell, null, null, null, null, "measured", null), true, 0, "", 0, "", 0, "", 0, "");

    static string RefusalOf(string row) => $"the held run of {row} refused.";

    sealed class Lab
    {
        internal WorkbenchHost H = null!;
        internal RankedRow A = null!, B = null!;
        internal NavCompareOpenTests.NavOrder Order = null!;
        internal string Root = "";
        internal readonly Dictionary<string, ManualResetEventSlim> Release = new();
        internal readonly HashSet<string> Refuses = new();
        internal void Let(RankedRow r) => Release[r.Row.Identity].Set();

        // The cases that replace a plugin need both row positions in the scene. With neither place known,
        // LandOnRecordPlace starts the index and world preparation. Both can still be reading this lab's
        // plugin when LandingSaid ends. Keep the real landing and the re-check's own plugin read.
        internal void SupplyRowPositions()
        {
            var opt = (InteractiveOptions)typeof(WorkbenchHost).GetField("_opt", Own)!.GetValue(H)!;
            opt.UndrawnAt = new Dictionary<FormKey, UndrawnPlace>
            {
                [FormKey.Factory(KeyA)] = new(new(0, 0, 0), default, WorldTreeWorld.Rock),
                [FormKey.Factory(KeyB)] = new(new(100, 0, 0), default, WorldTreeWorld.Rock),
            };
        }

        /// <summary>A windowless host of <paramref name="cell"/>, made the shown scene.</summary>
        internal WorkbenchHost NewHost(string cell)
        {
            var h = NavCompareOpenTests.Hosted();
            var opt = (InteractiveOptions)typeof(WorkbenchHost).GetField("_opt", Own)!.GetValue(h)!;
            opt.PickShapes = new(); opt.CellKey = Mutagen.Bethesda.Plugins.FormKey.Factory(cell); opt.CellLabel = cell;
            typeof(WorkbenchHost).GetField("_status", Own)!.SetValue(h, new System.Windows.Controls.TextBlock());
            typeof(WorkbenchHost).GetField("_outDir", Own)!.SetValue(h, Path.Combine(Root, "wb-out"));
            h.RecheckRun = (_, _, row, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _) =>
            {
                if (!Release[row.Identity].Wait(TimeSpan.FromMinutes(1))) throw new TimeoutException("the test never released the held re-check run.");
                if (Refuses.Contains(row.Identity)) throw new InvalidOperationException(RefusalOf(row.Identity));
                return new RecheckResult(new RowVerdict(row.Identity, "resolved", "vanished", "the overlap is gone."), Array.Empty<RowVerdict>(),
                                         "m5e held run", Array.Empty<string>(), "the held run has no build.", 1.0);
            };
            Shell.Current = h;
            return h;
        }

        /// <summary>What follows the shown frame's stop for a cell switch, as viewprobe and Program do it (the same steps as
        /// <c>NavCompareOpenTests.Land</c>): the running viewprobe takes the cell asked for on the same load order, the new
        /// scene is shown, then Start's camera and the first frame's landing run on its host.</summary>
        internal WorkbenchHost LandScene(string cell)
        {
            Shell.Current = null;
            if (InteractiveViewer.TakeCellRequest() is null)
            {
                var next = SceneDirector.Take();
                Assert.True(next is not null, "the shown scene stopped with no cell to build and no request waiting");
                SceneDirector.Ended();
                SceneDirector.Began(next!.Order, next, Array.Empty<string>());
            }
            else SceneDirector.SceneClosed();
            var h = NewHost(cell);
            SceneDirector.SceneShown();
            var shown = h.MarkShown();
            h.LandShown(shown);
            h.LandFirstFrame();
            return h;
        }
    }

    static async Task<T> InLab<T>(string tag, string cellB, Func<Lab, Task<T>> body)
    {
        using var o = new NavCompareOpenTests.NavOrder();
        var lab = new Lab { Order = o, Root = Path.GetDirectoryName(o.Order.Instance)!, A = Row(tag, 1, KeyA, OpenCell), B = Row(tag, 2, KeyB, cellB) };
        lab.Release[lab.A.Row.Identity] = new(); lab.Release[lab.B.Row.Identity] = new();
        var output = Path.Combine(lab.Root, "out"); var folder = Path.Combine(output, "SkyWright - WbM5");
        Directory.CreateDirectory(folder); File.WriteAllBytes(Path.Combine(folder, "WbM5.esp"), Array.Empty<byte>());
        var bundle = Path.Combine(lab.Root, "bundle"); Directory.CreateDirectory(bundle);
        try
        {
            return await NavCompareOpenTests.OnUi(async () =>
            {
                var (bundleBefore, rowBefore, targetBefore, rankedBefore) = (Shell.Bundle, Shell.CurrentRow, WorkbenchHost.ManualTarget, Shell.Ranked);
                try
                {
                    Shell.BundleOrder = o.Order;
                    Shell.Bundle = new BundleConflicts { Dir = bundle, PlanId = "p", Arm = "candidate-01", Targets = ["HcWiMove.esp"], VerifyPath = "", VerifySummary = "",
                        Rows = [], Notes = [], EmitsRead = [], Checks = [] };
                    Shell.Ranked = new[] { lab.A, lab.B };
                    WorkbenchHost.ManualTarget = new WriteTarget(o.Order.Instance, o.Order.Profile, Path.Combine(o.Order.Game, "Data"), output);
                    SceneDirector.Began(o.Order, new SceneRequest(o.Order, OpenCell, null, "shown", ReadOnly: false), Array.Empty<string>());
                    lab.H = lab.NewHost(OpenCell);
                    return await body(lab);
                }
                finally
                {
                    foreach (var e in lab.Release.Values) e.Set();
                    Shell.Bundle = bundleBefore; Shell.CurrentRow = rowBefore; WorkbenchHost.ManualTarget = targetBefore; Shell.Ranked = rankedBefore;
                }
            });
        }
        finally { foreach (var e in lab.Release.Values) e.Dispose(); }
    }

    /// <summary>T5-1: the landing's re-check words, which it says once its reads have ended (the window's thread does not
    /// wait for them): ended when the last landing has said them or been dropped.</summary>
    static Task LandingSaid() => Shell.LandingSaid;

    /// <summary>Opens <paramref name="r"/> and returns the banner once its landing has said its re-check words, if any.</summary>
    static async Task<string> Open(RankedRow r) { Shell.OpenRow(r); await LandingSaid(); return Shell.BannerText; }

    /// <summary>A's re-check ends resolved while B (same cell) is shown; then <paramref name="change"/> happens; then A is
    /// opened. Returns A's banner.</summary>
    static Task<string> AfterAChange(string tag, Action<Lab> change) => InLab(tag, OpenCell, async l =>
    {
        l.SupplyRowPositions();
        int reads = LoadOrderIndexes.OrderReadsHere;
        await Open(l.A);
        var t = l.H.StartRecheck("WbM5");
        await Open(l.B);
        l.Let(l.A); Assert.Equal("resolved", await t);
        Assert.Equal(reads, LoadOrderIndexes.OrderReadsHere);
        change(l);
        return await Open(l.A);
    });

    /// <summary>M5e-1a (RM5d-1, red before: the stale verdict is shown): after A's resolved re-check ended off-screen, one
    /// plugin file of the load order (HcWiBase.esm in the game's Data folder) is written again at the same path, as a mod
    /// update replaces it. A's next open says the earlier re-check is out of date and gives no verdict.</summary>
    [Fact]
    public async Task M5e_1a_a_plugin_of_the_load_order_rewritten_makes_the_earlier_recheck_out_of_date()
    {
        var a = await AfterAChange("m5e1a", l =>
        {
            var plugin = Path.Combine(l.Order.Order.Game, "Data", "HcWiBase.esm");
            Assert.True(File.Exists(plugin), $"{plugin} is not in the test's load order");
            var bytes = File.ReadAllBytes(plugin);
            File.WriteAllBytes(plugin, bytes.Concat(new byte[] { 0 }).ToArray());
        });
        Assert.Equal("The re-check of conflict 1 run earlier is out of date: a plugin file of the load order changed since it started; scan again to confirm.", a);
    }

    /// <summary>M5e-1b (RM5d-1, red before): after A's resolved re-check ended off-screen, the profile's modlist.txt is
    /// written again (a mod enabled in MO2). A's next open says the earlier re-check is out of date and gives no verdict.</summary>
    [Fact]
    public async Task M5e_1b_the_mo2_mod_list_rewritten_makes_the_earlier_recheck_out_of_date()
    {
        var a = await AfterAChange("m5e1b", l =>
        {
            var modlist = Path.Combine(l.Order.Order.Instance, "profiles", l.Order.Order.Profile, "modlist.txt");
            Assert.True(File.Exists(modlist), $"{modlist} is not the test profile's mod list");
            File.WriteAllText(modlist, "+M5eMod\r\n");
        });
        Assert.Equal("The re-check of conflict 1 run earlier is out of date: the MO2 mod list changed since it started; scan again to confirm.", a);
    }

    /// <summary>M5e-5 (RM5d-12, red before: the sentence said "write target" and "run the re-check again", which names no
    /// control): after A's resolved re-check ended off-screen, other results are opened (another results folder). A's next
    /// open says the earlier re-check is out of date in the modder's words and (M5f, RM5e-1: the fix is still in the patch on
    /// disk) asks for a scan, not another write.</summary>
    [Fact]
    public async Task M5e_5_other_results_make_it_out_of_date_in_the_modders_words()
    {
        var a = await AfterAChange("m5e5", l =>
        {
            var other = Path.Combine(l.Root, "bundle-2"); Directory.CreateDirectory(other);
            Shell.Bundle = new BundleConflicts { Dir = other, PlanId = "p", Arm = "candidate-01", Targets = ["HcWiMove.esp"], VerifyPath = "", VerifySummary = "",
                Rows = [], Notes = [], EmitsRead = [], Checks = [] };
        });
        Assert.Equal("The re-check of conflict 1 run earlier is out of date: the profile, the Output Folder or the open results changed since it started; scan again to confirm.", a);
    }

    /// <summary>M5f-1 (RM5e-1, the combined reasons): after A's resolved re-check ended off-screen, both the patch file and the
    /// MO2 mod list are written again. A changed patch file may mean the fix is gone, so the patch file's ending is said,
    /// whatever else changed with it. Green on the tree before M5f too (the patch file was already the first reason): it pins
    /// the rule against an ending that says "scan again" unless the patch file is the only reason.</summary>
    [Fact]
    public async Task M5f_1_patch_file_and_mod_list_both_changed_say_make_the_fix_again()
    {
        var a = await AfterAChange("m5f1", l =>
        {
            var patch = Path.Combine(l.Root, "out", "SkyWright - WbM5", "WbM5.esp");
            Assert.True(File.Exists(patch), $"{patch} is not the test's patch");
            File.WriteAllBytes(patch, new byte[] { 1, 2, 3 });
            var modlist = Path.Combine(l.Order.Order.Instance, "profiles", l.Order.Order.Profile, "modlist.txt");
            Assert.True(File.Exists(modlist), $"{modlist} is not the test profile's mod list");
            File.WriteAllText(modlist, "+M5fMod\r\n");
        });
        Assert.Equal("The re-check of conflict 1 run earlier is out of date: the patch file is still there but its contents changed since it started; scan again to confirm.", a);
    }

    /// <summary>T2-1a (RM5f-1, red before: the patch was looked up under the new Output Folder, not found there, and the banner
    /// asked to make the fix again): after A's resolved re-check ended off-screen, the modder sets another Output Folder
    /// (<see cref="WorkbenchHost.ManualTarget"/> with a new, empty folder), then opens A. The patch is unchanged where it was
    /// written, so the true reason is said with the scan ending; the patch at its stamped path is byte for byte as before,
    /// and no second plugin of that name exists anywhere under the lab.</summary>
    [Fact]
    public async Task T2_1a_another_output_folder_says_scan_again_and_leaves_the_patch_alone()
    {
        // the files are read inside the lab: its folder is deleted when it ends
        var (a, before, after, patch, plugins) = await InLab("t21a", OpenCell, async l =>
        {
            var patch = Path.Combine(l.Root, "out", "SkyWright - WbM5", "WbM5.esp");
            Assert.True(File.Exists(patch), $"{patch} is not the test's patch");
            await Open(l.A);
            var t = l.H.StartRecheck("WbM5");
            await Open(l.B);
            l.Let(l.A); Assert.Equal("resolved", await t);
            var before = File.ReadAllBytes(patch);
            var output2 = Path.Combine(l.Root, "out-2"); Directory.CreateDirectory(output2);
            var target = WorkbenchHost.ManualTarget!;
            WorkbenchHost.ManualTarget = new WriteTarget(target.Instance, target.Profile, target.DataDir, output2);
            var a = await Open(l.A);
            return (a, before, File.ReadAllBytes(patch), patch, Directory.GetFiles(l.Root, "WbM5.esp", SearchOption.AllDirectories));
        });
        Assert.Equal("The re-check of conflict 1 run earlier is out of date: the profile, the Output Folder or the open results changed since it started; scan again to confirm.", a);
        Assert.Equal(before, after);
        Assert.Equal(new[] { patch }, plugins);
    }

    /// <summary>T2-1b (control, green before and after): after A's resolved re-check ended off-screen, the patch is deleted at
    /// the path stamped when it started. The fix is gone, so the patch file's ending is said.</summary>
    [Fact]
    public async Task T2_1b_control_the_patch_deleted_at_its_stamped_path_says_make_the_fix_again()
    {
        var a = await AfterAChange("t21b", l =>
        {
            var patch = Path.Combine(l.Root, "out", "SkyWright - WbM5", "WbM5.esp");
            Assert.True(File.Exists(patch), $"{patch} is not the test's patch");
            File.Delete(patch);
        });
        Assert.Equal("The re-check of conflict 1 run earlier is out of date: the patch file changed since it started; to re-check it, make the fix again and press Write patch.", a);
    }

    /// <summary>T2b-1a (RT2-1, red before: another profile's mod list is another file, so the banner said "the MO2 mod list
    /// changed"): after A's resolved re-check ended off-screen, the modder switches to profile P2 of the same instance (a copy
    /// of P's lists), with the patch intact where it was written. A's next open names the profile, with the scan ending.</summary>
    [Fact]
    public async Task T2b_1a_another_profile_names_the_profile_not_the_mod_list()
    {
        var a = await AfterAChange("t2b1a", l =>
        {
            var t = WorkbenchHost.ManualTarget!;
            var from = Path.Combine(t.Instance, "profiles", t.Profile); var to = Path.Combine(t.Instance, "profiles", "P2");
            Directory.CreateDirectory(to);
            foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
            WorkbenchHost.ManualTarget = new WriteTarget(t.Instance, "P2", t.DataDir, t.Output);
        });
        Assert.Equal("The re-check of conflict 1 run earlier is out of date: the profile changed since it started; scan again to confirm.", a);
    }

    /// <summary>T2b-1b (RT2-1, red before as T2b-1a): after A's resolved re-check ended off-screen, the modder switches to
    /// another MO2 instance holding a profile of the same name, with the patch intact where it was written. A's next open
    /// names the MO2 instance, with the scan ending.</summary>
    [Fact]
    public async Task T2b_1b_another_instance_names_the_instance_not_the_mod_list()
    {
        var a = await AfterAChange("t2b1b", l =>
        {
            var t = WorkbenchHost.ManualTarget!;
            var inst2 = Path.Combine(l.Root, "inst-2"); var to = Path.Combine(inst2, "profiles", t.Profile);
            Directory.CreateDirectory(to); Directory.CreateDirectory(Path.Combine(inst2, "mods")); Directory.CreateDirectory(Path.Combine(inst2, "overwrite"));
            foreach (var f in Directory.GetFiles(Path.Combine(t.Instance, "profiles", t.Profile))) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
            WorkbenchHost.ManualTarget = new WriteTarget(inst2, t.Profile, t.DataDir, t.Output);
        });
        Assert.Equal("The re-check of conflict 1 run earlier is out of date: the MO2 instance changed since it started; scan again to confirm.", a);
    }

    /// <summary>T4-2: a re-check of A that finds no patch file when it starts, and whose refusal is not said at once. The patch
    /// is deleted first; A is opened; another scene is made the shown one (M5d-3's stand-in for a rebuild); the re-check is
    /// started on the first host, which is no longer the shown scene (as a write that ends after a rebuild starts it), so
    /// its refusal is kept for A's next open. Then <paramref name="change"/> happens and A is opened on the shown scene.
    /// Returns the kept refusal's own words, the Output Folder, and A's banner.</summary>
    static Task<(string? Refused, string Output, string Banner)> AfterARecheckThatFoundNoPatch(string tag, Action<Lab, string> change) => InLab(tag, OpenCell, async l =>
    {
        var patch = Path.Combine(l.Root, "out", "SkyWright - WbM5", "WbM5.esp");
        Assert.True(File.Exists(patch), $"{patch} is not the test's patch");
        File.Delete(patch);
        await Open(l.A);
        SceneDirector.Began(SceneDirector.Order!, new SceneRequest(SceneDirector.Order!, OpenCell, null, "rebuilt", ReadOnly: false), Array.Empty<string>());
        l.NewHost(OpenCell);
        Assert.Null(await l.H.StartRecheck("WbM5"));
        change(l, patch);
        return (l.H.RecheckRefusal, Path.Combine(l.Root, "out"), await Open(l.A));
    });

    static string NoPatchRefusal(string output) =>
        $"0 folders in '{output}' hold WbM5.esp, so the re-check cannot tell which one the write made; it needs exactly one.";

    /// <summary>T4-2a (Codex C20, red before: the banner said the patch file changed and asked to make the fix again and press
    /// Write patch): the re-check found no patch file when it started; a four-byte patch stands in the Output Folder when A
    /// is next opened. Nothing is known to be gone, and the patch there now may hold the fix, so the banner asks for a
    /// scan.</summary>
    [Fact]
    public async Task T4_2a_no_patch_at_the_start_and_one_at_the_landing_says_scan_again()
    {
        var (refused, output, a) = await AfterARecheckThatFoundNoPatch("t42a", (_, patch) => File.WriteAllBytes(patch, new byte[] { 1, 2, 3, 4 }));
        Assert.Equal(NoPatchRefusal(output), refused);
        Assert.Equal("The re-check of conflict 1 run earlier is out of date: it found no single patch file to read when it started, and there is one now; scan again to confirm.", a);
    }

    /// <summary>T4-2b (Codex C20, red before: "the MO2 instance changed since it started; scan again to confirm.", which
    /// promises a fix to confirm): the re-check found no patch file when it started, none is there when A is next opened,
    /// and the modder switched to another MO2 instance meanwhile. What is known is said: the instance changed and no patch
    /// file was found either time.</summary>
    [Fact]
    public async Task T4_2b_no_patch_then_or_now_and_another_instance_says_what_is_known()
    {
        var (refused, output, a) = await AfterARecheckThatFoundNoPatch("t42b", (l, _) =>
        {
            var t = WorkbenchHost.ManualTarget!;
            var inst2 = Path.Combine(l.Root, "inst-2"); var to = Path.Combine(inst2, "profiles", t.Profile);
            Directory.CreateDirectory(to); Directory.CreateDirectory(Path.Combine(inst2, "mods")); Directory.CreateDirectory(Path.Combine(inst2, "overwrite"));
            foreach (var f in Directory.GetFiles(Path.Combine(t.Instance, "profiles", t.Profile))) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
            WorkbenchHost.ManualTarget = new WriteTarget(inst2, t.Profile, t.DataDir, t.Output);
        });
        Assert.Equal(NoPatchRefusal(output), refused);
        Assert.Equal("The re-check of conflict 1 run earlier is out of date: the MO2 instance changed since it started, and it found no single patch file to read then or now; scan again to see whether this conflict is still there.", a);
    }

    /// <summary>T4-2c (control, green before and after): the re-check found no patch file when it started, and nothing
    /// changed before A's next open, so the earlier refusal is said.</summary>
    [Fact]
    public async Task T4_2c_control_no_patch_then_or_now_and_nothing_changed_says_the_earlier_refusal()
    {
        var (refused, output, a) = await AfterARecheckThatFoundNoPatch("t42c", (_, _) => { });
        Assert.Equal(NoPatchRefusal(output), refused);
        Assert.Equal("This is the result of the re-check of conflict 1 run earlier: re-check refused: " + NoPatchRefusal(output), a);
    }

    const string KeptRefusal = "the t4-3 run refused.";
    const string PluginsUnknown = "The re-check of conflict 1 run earlier is not shown: SkyWright could not tell whether a plugin file of the load order changed since it started; scan again to confirm.";

    /// <summary>T4-3: an outcome of A kept as <c>RecheckAsync</c> keeps an early refusal (under A's identity, with the stamp as
    /// things are, not yet said), but made by the test, so that the read of the load order's plugin files that starts with
    /// a re-check is the test's own <paramref name="plugins"/>: nothing in the app can hold that read back. B is the row
    /// shown; then A is opened through the real landing. Returns A's banner.</summary>
    static Task<string> AfterAKeptRefusal(string tag, Func<Lab, Task<RecheckPlugins?>> plugins) => InLab(tag, OpenCell, async l =>
    {
        l.SupplyRowPositions();
        int reads = LoadOrderIndexes.OrderReadsHere;
        await Open(l.A); await Open(l.B);
        Assert.Equal(reads, LoadOrderIndexes.OrderReadsHere);
        Shell.Rechecks.Keep(new RecheckOutcome(l.A.Row.Identity, "conflict 1", "WbM5.esp", null, KeptRefusal, "re-check refused: " + KeptRefusal,
                                               l.H.RecheckStampNow("WbM5.esp"), plugins(l), false));
        return await Open(l.A);
    });

    static RecheckPlugins PluginsNow()
    {
        var p = RecheckPlugins.Of(Shell.BundleOrder);
        Assert.True(p is not null, "the test's load order could not be read");
        return p!;
    }

    /// <summary>T4-3a (Codex C20, red before: the read was not ended when A landed, so the plugin files were not compared and
    /// the earlier refusal was said): the plugin files are read as they are, a plugin of the load order is then written
    /// again, and that read's answer arrives 100 ms after A is opened. The landing has the read's answer before it says
    /// anything of the earlier outcome, so the changed plugin file is named.</summary>
    [Fact]
    public async Task T4_3a_a_plugin_read_still_running_at_the_landing_is_resolved_before_the_result_is_said()
    {
        var a = await AfterAKeptRefusal("t43a", l =>
        {
            var read = PluginsNow();
            var plugin = Path.Combine(l.Order.Order.Game, "Data", "HcWiBase.esm");
            Assert.True(File.Exists(plugin), $"{plugin} is not in the test's load order");
            File.WriteAllBytes(plugin, File.ReadAllBytes(plugin).Concat(new byte[] { 0 }).ToArray());
            var later = new TaskCompletionSource<RecheckPlugins?>();
            new Thread(() => { Thread.Sleep(100); later.SetResult(read); }) { IsBackground = true }.Start();
            return later.Task;
        });
        Assert.Equal("The re-check of conflict 1 run earlier is out of date: a plugin file of the load order changed since it started; scan again to confirm.", a);
    }

    /// <summary>T4-3b (Codex C20, red before: the earlier refusal was said): the read of the plugin files never ends. The
    /// landing cannot tell whether a plugin file changed, so it does not say the earlier outcome and asks for a scan.</summary>
    [Fact]
    public async Task T4_3b_a_plugin_read_that_does_not_end_says_scan_again_not_the_earlier_result()
    {
        var a = await AfterAKeptRefusal("t43b", _ => new TaskCompletionSource<RecheckPlugins?>().Task);
        Assert.Equal(PluginsUnknown, a);
    }

    /// <summary>T4-3c (red before: the earlier refusal was said): the read of the plugin files ended with nothing (no load
    /// order it could read). The same: no earlier outcome, a scan.</summary>
    [Fact]
    public async Task T4_3c_a_plugin_read_that_found_no_load_order_says_scan_again_not_the_earlier_result()
    {
        var a = await AfterAKeptRefusal("t43c", _ => Task.FromResult<RecheckPlugins?>(null));
        Assert.Equal(PluginsUnknown, a);
    }

    /// <summary>T4-3d (control, green before and after): the read of the plugin files had ended when A landed and nothing
    /// changed, so the kept refusal is said: an outcome kept by the test lands as one kept by a re-check does.</summary>
    [Fact]
    public async Task T4_3d_control_a_plugin_read_that_ended_with_nothing_changed_says_the_earlier_result()
    {
        var a = await AfterAKeptRefusal("t43d", _ => Task.FromResult<RecheckPlugins?>(PluginsNow()));
        Assert.Equal("This is the result of the re-check of conflict 1 run earlier: re-check refused: " + KeptRefusal, a);
    }

    const string PatchContentsChanged = "The re-check of conflict 1 run earlier is out of date: the patch file is still there but its contents changed since it started; scan again to confirm.";
    const string PatchUnknown = "The re-check of conflict 1 run earlier is not shown: SkyWright could not tell whether the patch file changed since it started; scan again to see whether this conflict is still there.";

    /// <summary>T4-1: the patch holds 01 02 03 04 when A's re-check starts; it ends resolved while B is shown; then
    /// <paramref name="change"/> (given the lab, the patch's path and its write time as it was); then A is opened while
    /// whatever <paramref name="change"/> returned is still held, and that is disposed. Returns A's banner.</summary>
    static Task<string> AfterAPatchChange(string tag, Func<Lab, string, DateTime, IDisposable?> change) => InLab(tag, OpenCell, async l =>
    {
        var patch = Path.Combine(l.Root, "out", "SkyWright - WbM5", "WbM5.esp");
        Assert.True(File.Exists(patch), $"{patch} is not the test's patch");
        File.WriteAllBytes(patch, new byte[] { 1, 2, 3, 4 });
        await Open(l.A);
        var t = l.H.StartRecheck("WbM5");
        await Open(l.B);
        l.Let(l.A); Assert.Equal("resolved", await t);
        using var held = change(l, patch, File.GetLastWriteTimeUtc(patch));
        return await Open(l.A);
    });

    /// <summary>T4-1a (Codex C20, red before: the patch had its size and write time, so the earlier verdict was said): after
    /// A's resolved re-check ended off-screen, the patch's four bytes are written in reverse order and its write time is put
    /// back. The file is there with other contents, so the earlier verdict is not said, and nothing says to write a patch:
    /// the banner asks for a scan.</summary>
    [Fact]
    public async Task T4_1a_other_bytes_with_the_write_time_restored_say_contents_changed_and_scan_again()
    {
        var a = await AfterAPatchChange("t41a", (_, patch, written) =>
        {
            File.WriteAllBytes(patch, new byte[] { 4, 3, 2, 1 });
            File.SetLastWriteTimeUtc(patch, written);
            Assert.Equal(written, File.GetLastWriteTimeUtc(patch));
            Assert.Equal(4, new FileInfo(patch).Length);
            return null;
        });
        Assert.Equal(PatchContentsChanged, a);
    }

    /// <summary>T4-1b (Codex C20, red before: another write time read as a changed patch, and the banner asked to make the fix
    /// again and press Write patch): after A's resolved re-check ended off-screen, only the patch's write time is moved on a
    /// minute. Its bytes are the ones the re-check read, so the earlier verdict still stands and is said.</summary>
    [Fact]
    public async Task T4_1b_a_touch_of_the_write_time_alone_says_the_earlier_result()
    {
        var a = await AfterAPatchChange("t41b", (_, patch, written) =>
        {
            File.SetLastWriteTimeUtc(patch, written.AddMinutes(1));
            Assert.Equal(written.AddMinutes(1), File.GetLastWriteTimeUtc(patch));
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(patch));
            return null;
        });
        Assert.Equal("This is the result of the re-check of conflict 1 run earlier: " + Resolved, a);
    }

    /// <summary>T4-1c (red before: "make the fix again and press Write patch", which would write the fix for another MO2
    /// instance): after A's resolved re-check ended off-screen, the patch is deleted where it was written and the modder
    /// switches to another MO2 instance (T2b-1b's). The patch is known to be gone, but the place a new patch would be written
    /// for is no longer the one re-checked, so the banner says both and asks for a scan.</summary>
    [Fact]
    public async Task T4_1c_the_patch_deleted_and_another_instance_says_scan_again_not_write_patch()
    {
        var a = await AfterAPatchChange("t41c", (l, patch, _) =>
        {
            File.Delete(patch);
            var t = WorkbenchHost.ManualTarget!;
            var inst2 = Path.Combine(l.Root, "inst-2"); var to = Path.Combine(inst2, "profiles", t.Profile);
            Directory.CreateDirectory(to); Directory.CreateDirectory(Path.Combine(inst2, "mods")); Directory.CreateDirectory(Path.Combine(inst2, "overwrite"));
            foreach (var f in Directory.GetFiles(Path.Combine(t.Instance, "profiles", t.Profile))) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
            WorkbenchHost.ManualTarget = new WriteTarget(inst2, t.Profile, t.DataDir, t.Output);
            return null;
        });
        Assert.Equal("The re-check of conflict 1 run earlier is out of date: the patch file is no longer where it was written and the MO2 instance changed since it started; scan again to see whether this conflict is still there.", a);
    }

    /// <summary>T4-1d (red before: the file's size and write time could still be read, so the earlier verdict was said): after
    /// A's resolved re-check ended off-screen, another program holds the patch open and lets no one else read it (as an
    /// editor saving it does) while A is opened. Its contents cannot be compared, so the earlier verdict is not said and
    /// nothing says to write a patch: the banner asks for a scan.</summary>
    [Fact]
    public async Task T4_1d_a_patch_that_cannot_be_read_says_scan_again_not_the_earlier_result()
    {
        var a = await AfterAPatchChange("t41d", (_, patch, _) => new FileStream(patch, FileMode.Open, FileAccess.Read, FileShare.None));
        Assert.Equal(PatchUnknown, a);
    }

    /// <summary>T4-1e (red before: "make the fix again and press Write patch", though the patch and its fix are still in the
    /// Output Folder): after A's resolved re-check ended off-screen, the patch's folder is renamed inside the Output Folder,
    /// so no file is at the path the re-check read and a file of that name is in another folder. It is not known to be gone
    /// and its contents were not compared, so the banner asks for a scan.</summary>
    [Fact]
    public async Task T4_1e_the_patch_folder_renamed_says_scan_again_not_write_patch()
    {
        var a = await AfterAPatchChange("t41e", (l, patch, _) =>
        {
            var renamed = Path.Combine(l.Root, "out", "SkyWright - WbM5 renamed");
            Directory.Move(Path.GetDirectoryName(patch)!, renamed);
            Assert.False(File.Exists(patch), $"{patch} is still there");
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(Path.Combine(renamed, "WbM5.esp")));
            return null;
        });
        Assert.Equal(PatchUnknown, a);
    }

    /// <summary>T5-1: an outcome of A kept by the test as <see cref="AfterAKeptRefusal"/> keeps it (B is the row shown), with
    /// <paramref name="plugins"/> as the read of the load order's plugin files and, when given, <paramref name="patchAt"/>
    /// as the read of the patch's bytes that started with the re-check. The test holds either read open: nothing in the app
    /// can.</summary>
    static async Task KeepARefusal(Lab l, Task<RecheckPlugins?> plugins, Task<string?>? patchAt = null)
    {
        await Open(l.A); await Open(l.B);
        Shell.Rechecks.Keep(new RecheckOutcome(l.A.Row.Identity, "conflict 1", "WbM5.esp", null, KeptRefusal, "re-check refused: " + KeptRefusal,
                                               l.H.RecheckStampNow("WbM5.esp"), plugins, false) { PatchAt = patchAt });
    }

    /// <summary>T5-1a (red before: the window's thread stood still for the half second, so the other work had not run and
    /// the read it ends was not ended: "is not shown … could not tell whether a plugin file …"): the read of the plugin
    /// files is held open, and other work is queued for the window's thread before A is opened; that work is what ends the
    /// read. The landing waits without holding the window's thread, so the other work runs, the read ends within the
    /// limit, and the kept refusal is said. What stands in: the kept outcome is the test's (<see cref="KeepARefusal"/>),
    /// and the other work is a call queued on the thread's dispatcher, where the app's is a repaint or a click.</summary>
    [Fact]
    public async Task T5_1a_the_windows_thread_runs_other_work_while_a_landing_waits_for_a_read()
    {
        var (ran, a) = await InLab("t51a", OpenCell, async l =>
        {
            var read = new TaskCompletionSource<RecheckPlugins?>();
            await KeepARefusal(l, read.Task);
            var plugins = PluginsNow();
            bool ran = false;
            _ = System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(() => { ran = true; read.SetResult(plugins); });
            Shell.OpenRow(l.A);
            await LandingSaid();
            return (ran, Shell.BannerText);
        });
        Assert.Equal((true, "This is the result of the re-check of conflict 1 run earlier: re-check refused: the t4-3 run refused."), (ran, a));
    }

    /// <summary>T5-1b (red before, at the last line: the landing could not be overtaken, it stood still for the half second,
    /// said "is not shown …" and so used the outcome up before B was opened): A is opened while the read of the plugin
    /// files is held open; B is opened while A's landing waits; then the read ends. The newer open keeps the banner: A's
    /// landing says nothing over B's. Nothing was said of A's outcome, so it is still A's to hear: A's next open says it.</summary>
    [Fact]
    public async Task T5_1b_a_newer_open_while_a_landing_waits_keeps_the_banner_and_the_outcome_is_said_at_the_rows_next_open()
    {
        var (b, after, a) = await InLab("t51b", OpenCell, async l =>
        {
            var read = new TaskCompletionSource<RecheckPlugins?>();
            await KeepARefusal(l, read.Task);
            var plugins = PluginsNow();
            Shell.OpenRow(l.A);                                       // A's landing waits for the read
            var landingA = LandingSaid();
            Shell.OpenRow(l.B);                                       // a newer open, while it waits
            var b = Shell.BannerText;
            read.SetResult(plugins);                                  // the read ends: A's landing goes on, and finds B opened
            await landingA;
            var after = Shell.BannerText;
            return (b, after, await Open(l.A));
        });
        Assert.StartsWith("000997:HcWiBase.esm is not drawn here.", b);
        Assert.Equal(b, after);
        Assert.Equal("This is the result of the re-check of conflict 1 run earlier: re-check refused: the t4-3 run refused.", a);
    }

    /// <summary>T5-1c (red before, at the first line: the window's thread stood still until the sentence was said, so the
    /// other work had not run; the sentence itself is the same before and after): the read of the patch's bytes that
    /// started with the re-check never ends, so the landing's own read of the patch does not end within the limit. Other
    /// work queued for the window's thread before A is opened notes the banner it finds: A's own landing, no verdict.
    /// After the limit the banner says SkyWright could not tell, and asks for a scan.</summary>
    [Fact]
    public async Task T5_1c_a_patch_read_past_the_limit_says_scan_again_and_no_verdict_is_shown_meanwhile()
    {
        var (meanwhile, a) = await InLab("t51c", OpenCell, async l =>
        {
            await KeepARefusal(l, Task.FromResult<RecheckPlugins?>(PluginsNow()), new TaskCompletionSource<string?>().Task);
            string? meanwhile = null;
            _ = System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(() => { meanwhile = Shell.BannerText; });
            Shell.OpenRow(l.A);
            await LandingSaid();
            return (meanwhile, Shell.BannerText);
        });
        Assert.StartsWith("000999:HcWiBase.esm is not drawn here.", meanwhile);
        Assert.Equal("The re-check of conflict 1 run earlier is not shown: SkyWright could not tell whether the patch file changed since it started; scan again to see whether this conflict is still there.", a);
    }

    /// <summary>M5e-1c (control, green before and after): nothing changed after A's re-check ended off-screen, so A's next
    /// open says the earlier result.</summary>
    [Fact]
    public async Task M5e_1c_control_nothing_changed_the_earlier_result_is_said()
    {
        var a = await AfterAChange("m5e1c", _ => { });
        Assert.Equal("This is the result of the re-check of conflict 1 run earlier: " + Resolved, a);
    }

    /// <summary>Opens <paramref name="r"/>, which is in another cell than the scene shown: the real switch route (the scene
    /// is rebuilt, which empties <see cref="Shell.CurrentRow"/>), then the new scene lands it. Returns why the director
    /// rebuilt and the landing's banner.</summary>
    static async Task<(string? Rebuilt, string Banner)> OpenAcross(Lab l, RankedRow r)
    {
        Shell.OpenRow(r);
        var why = SceneDirector.LastRebuildWhy;
        Assert.True(Shell.PendingLand == r.Row.RefKey, $"opening {r.Row.Identity} queued the landing {Shell.PendingLand ?? "nothing"}");
        l.LandScene(r.Row.Cell!);
        await LandingSaid();
        return (why, Shell.BannerText);
    }

    /// <summary>M5e-2 (RM5d-2, red before: the kept outcome is never said after a cell switch): row A (cell 009001) is
    /// re-checked; row B (cell 000902) is opened, which rebuilds the scene; A's re-check is released resolved; A is opened
    /// again, which rebuilds the scene back to 009001 and lands A on the new host's first frame. A's landing says the
    /// earlier result, literally.</summary>
    [Fact]
    public async Task M5e_2_after_a_cell_switch_both_ways_the_rows_next_open_says_its_earlier_result()
    {
        var (toB, bannerB, toA, a) = await InLab("m5e2", OtherCell, async l =>
        {
            await Open(l.A);
            var t = l.H.StartRecheck("WbM5");
            var (toB, bannerB) = await OpenAcross(l, l.B);
            l.Let(l.A); Assert.Equal("resolved", await t);
            var (toA, a) = await OpenAcross(l, l.A);
            return (toB, bannerB, toA, a);
        });
        Assert.Equal($"cell {OtherCell} is not among the cells this scene drew", toB);
        Assert.StartsWith(KeyB + " is not drawn here.", bannerB);
        Assert.Equal($"cell {OpenCell} is not among the cells this scene drew", toA);
        Assert.Equal("This is the result of the re-check of conflict 1 run earlier: " + Resolved, a);
    }

    /// <summary>M5e-3 (RM5d-3, red before: the refusal is named by the last re-check started): A's re-check starts, B is
    /// opened and its re-check starts, then A's is released and refused while B's still runs. The status bar's re-check
    /// words name A, whose refusal they are.</summary>
    [Fact]
    public async Task M5e_3_the_status_bar_names_the_refused_row_while_another_recheck_runs()
    {
        var (status, rowA) = await InLab("m5e3", OpenCell, async l =>
        {
            l.Refuses.Add(l.A.Row.Identity);
            await Open(l.A);
            var ta = l.H.StartRecheck("WbM5");
            await Open(l.B);
            var tb = l.H.StartRecheck("WbM5");
            l.Let(l.A); Assert.Null(await ta);
            var status = l.H.StatusText.Split('\n')[0];
            l.Let(l.B); Assert.Equal("resolved", await tb);
            return (status, l.A.Row.Identity);
        });
        Assert.EndsWith("  |  re-check of conflict 1 refused: " + RefusalOf(rowA), status);
    }
}
