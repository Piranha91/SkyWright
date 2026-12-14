using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>M5c (review M5): what a re-check that ends while its row is not the one shown still says, and where. Each case
/// enters through <see cref="WorkbenchHost.StartRecheck"/> (the state tools' re-check, the same <c>RecheckAsync</c> a write
/// runs) on a host with no window and no GL (<see cref="NavCompareOpenTests.Hosted"/>), and opens rows through
/// <see cref="Shell.OpenRow"/> in the shown scene, as <see cref="RecheckRowGateResolvedTests"/> does. Only the probe run
/// stands in: <see cref="WorkbenchHost.RecheckRun"/> waits until the test releases it and then answers "resolved" for row A.</summary>
[Collection("Shell"), Trait("tier", "integration")]
public sealed class RecheckOffScreenTests
{
    const string OpenCell = "009001:Skyrim.esm";
    const string RowA = "m5|000999:HcWiBase.esm";
    const System.Reflection.BindingFlags Own = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

    static RankedRow Row(int rank, string refKey) =>
        new(rank, new ConflictRow("m5|" + refKey, "geometry.m5-no-probe", "OVERLAP", "HcWiBase.esm", "HcWiMove.esp", "", refKey, null,
                                  HarnessShared.PhysicalState.Holds, OpenCell, null, null, null, null, "measured", null), true, 0, "", 0, "", 0, "", 0, "");

    static readonly RankedRow A = Row(1, "000999:HcWiBase.esm"), B = Row(2, "000997:HcWiBase.esm");

    /// <summary>Row A opened, its re-check started with the held run; <paramref name="meanwhile"/> while the run is held; then
    /// the run released with "resolved" and the re-check awaited. Returns the status bar's first line after it ended.</summary>
    static async Task<string> StatusAfterRecheckOfA(Action meanwhile)
    {
        using var o = new NavCompareOpenTests.NavOrder();
        var root = Path.GetDirectoryName(o.Order.Instance)!;
        var output = Path.Combine(root, "out"); var folder = Path.Combine(output, "SkyWright - WbM5");
        Directory.CreateDirectory(folder); File.WriteAllBytes(Path.Combine(folder, "WbM5.esp"), Array.Empty<byte>());
        var bundle = Path.Combine(root, "bundle"); Directory.CreateDirectory(bundle);
        var answer = new RecheckResult(new RowVerdict(RowA, "resolved", "vanished", "the overlap is gone."), Array.Empty<RowVerdict>(),
                                       "m5c held run", Array.Empty<string>(), "the held run has no build.", 1.0);
        using var release = new ManualResetEventSlim();
        return await NavCompareOpenTests.OnUi(async () =>
        {
            var (bundleBefore, rowBefore, targetBefore) = (Shell.Bundle, Shell.CurrentRow, WorkbenchHost.ManualTarget);
            try
            {
                Shell.BundleOrder = o.Order;
                Shell.Bundle = new BundleConflicts { Dir = bundle, PlanId = "p", Arm = "candidate-01", Targets = ["HcWiMove.esp"], VerifyPath = "", VerifySummary = "",
                    Rows = [], Notes = [], EmitsRead = [], Checks = [] };
                WorkbenchHost.ManualTarget = new WriteTarget(o.Order.Instance, o.Order.Profile, Path.Combine(o.Order.Game, "Data"), output);
                SceneDirector.Began(o.Order, new SceneRequest(o.Order, OpenCell, null, "shown", ReadOnly: false), Array.Empty<string>());
                var h = NavCompareOpenTests.Hosted(); Shell.Current = h;
                ((InteractiveOptions)typeof(WorkbenchHost).GetField("_opt", Own)!.GetValue(h)!).PickShapes = new();
                typeof(WorkbenchHost).GetField("_status", Own)!.SetValue(h, new System.Windows.Controls.TextBlock());
                typeof(WorkbenchHost).GetField("_outDir", Own)!.SetValue(h, Path.Combine(root, "wb-out"));
                h.RecheckRun = (_, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _) =>
                {
                    if (!release.Wait(TimeSpan.FromMinutes(1))) throw new TimeoutException("the test never released the held re-check run.");
                    return answer;
                };
                Shell.OpenRow(A);
                var t = h.StartRecheck("WbM5");
                meanwhile();
                release.Set();
                await t;
                return h.StatusText.Split('\n')[0];
            }
            finally { release.Set(); Shell.Bundle = bundleBefore; Shell.CurrentRow = rowBefore; WorkbenchHost.ManualTarget = targetBefore; }
        });
    }

    // ---- a re-check that first reads the patch's placement (the open row's object is drawn and the patch moves it) ----

    const string WorldCell = "000802:HcWbWorld.esm";
    const string WorldPatch = "WbM5c";

    static RankedRow WorldRow(int rank, string refKey) =>
        new(rank, new ConflictRow("m5c|" + refKey, "geometry.m5-no-probe", "OVERLAP", "HcWbWorld.esm", "WbM5c.esp", "", refKey, null,
                                  HarnessShared.PhysicalState.Holds, WorldCell, null, null, null, null, "measured", null), true, 0, "", 0, "", 0, "", 0, "");

    /// <summary>A shown, not read-only scene of <see cref="WorldCell"/> that draws <see cref="TiltedRefWorld.Ref"/> where the
    /// load order places it, with what landing and a re-check touch on the host (as <see cref="NavCompareOpenTests.Hosted"/>
    /// sets them); no window and no GL.</summary>
    static WorkbenchHost WorldHost(string outDir)
    {
        var opt = (InteractiveOptions)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(InteractiveOptions));
        opt.CellKey = Mutagen.Bethesda.Plugins.FormKey.Factory(WorldCell); opt.CellLabel = WorldCell;
        opt.NavFill = new(); opt.NavFillRed = new(); opt.PickShapes = new();
        var host = (WorkbenchHost)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(WorkbenchHost));
        void Set(string field, object value) => typeof(WorkbenchHost).GetField(field, Own)!.SetValue(host, value);
        Set("_opt", opt);
        var drawn = new RefOcclusion { Ref = new SceneRef("meshes\\test.nif", TiltedRefWorld.Pos, TiltedRefWorld.Rot, 1f, false, RefKey: TiltedRefWorld.Ref) };
        drawn.Meshes.Add(new SkyRender.GlMesh());   // drawn: the session lists only references with a mesh (no shapes, so no pick names it)
        Set("_session", new EditSession(new[] { drawn }));
        var gizmo = new Gizmo();
        Set("_gizmo", gizmo);
        Set("_marks", new ConflictMarks());
        Set("_resultMarks", new ResultMarks());
        Set("_navCompare", new NavCompare());
        var camera = typeof(WorkbenchHost).GetField("_camera", Own)!;
        camera.SetValue(host, Activator.CreateInstance(camera.FieldType));
        Set("_key", new System.Windows.Controls.WrapPanel());
        Set("_input", new ViewInput(host.Session, gizmo, _ => null, _ => default, _ => null, () => { }));
        Set("_live", new LiveCells(opt));
        Set("_status", new System.Windows.Controls.TextBlock());
        NavCompareOpenTests.AddWriteControls(host);
        Set("_outDir", outDir);
        return host;
    }

    static string Pose(WorkbenchHost h)
    {
        object F(string f) => typeof(WorkbenchHost).GetField(f, Own)!.GetValue(h)!;
        var e = (System.Numerics.Vector3)F("_eye");
        return FormattableString.Invariant($"eye {e.X:0.###},{e.Y:0.###},{e.Z:0.###} yaw {(float)F("_yaw"):0.###} pitch {(float)F("_pitch"):0.###}");
    }

    sealed record WorldSeen(string PoseAfterA, string PoseAfterB, string PoseAfter, string BannerB, string BannerHeld, string BannerAfter,
                            SkyWright.Engine.Vec3 DrawnAfter, List<string> Said, bool HeldRunStarted = false);

    /// <summary>Patch <see cref="WorldPatch"/> moves <see cref="TiltedRefWorld.Ref"/> to <see cref="Moved"/>, written through
    /// the write target's writer. Row A (that object) opened in the shown scene, its re-check started; it stops at its read of
    /// the patch's placement (a read on the pool); <paramref name="meanwhile"/> runs before that read returns; the test then
    /// waits until the held probe run has started (the running banner's write is behind it), reads the banner, releases the
    /// run and awaits the re-check.</summary>
    static readonly SkyWright.Engine.Vec3 Moved = new(700f, -300f, 90f);

    static async Task<WorldSeen> RecheckWorldA(Action meanwhile)
    {
        using var w = new TiltedRefWorld();
        var mods = Path.Combine(w.Instance, "mods");
        var order = new LoadOrderSpec(w.Instance, "Default", Path.Combine(w.Root, "game"), null, "profile 'Default'");
        var target = new WriteTarget(w.Instance, "Default", w.DataDir, mods);
        var writer = HousecarlWriters.For(target, Path.Combine(w.Root, "hcdata"), TestCorpus.Path, _ => { });
        var before = new RefPlacementEdit.Pose(TiltedRefWorld.Pos, TiltedRefWorld.Rot, 1f);
        await writer.CommitAsync(new[] { new PendingEdit(TiltedRefWorld.Ref, before, before with { Position = Moved }) }, WorldPatch, dryRun: false);
        var bundle = Path.Combine(w.Root, "bundle"); Directory.CreateDirectory(bundle);
        var answer = new RecheckResult(new RowVerdict("m5c|" + TiltedRefWorld.Ref, "resolved", "vanished", "the overlap is gone."), Array.Empty<RowVerdict>(),
                                       "m5c held run", Array.Empty<string>(), "the held run has no build.", 1.0);
        using var release = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        var a = WorldRow(1, TiltedRefWorld.Ref.ToString());
        try
        {
            return await NavCompareOpenTests.OnUi(async () =>
            {
                var (bundleBefore, orderBefore, rowBefore, targetBefore) = (Shell.Bundle, Shell.BundleOrder, Shell.CurrentRow, WorkbenchHost.ManualTarget);
                try
                {
                    Shell.BundleOrder = order;
                    Shell.Bundle = new BundleConflicts { Dir = bundle, PlanId = "p", Arm = "candidate-01", Targets = ["WbM5c.esp"], VerifyPath = "", VerifySummary = "",
                        Rows = [], Notes = [], EmitsRead = [], Checks = [] };
                    WorkbenchHost.ManualTarget = target;
                    SceneDirector.Began(order, new SceneRequest(order, WorldCell, null, "shown", ReadOnly: false), Array.Empty<string>());
                    var h = WorldHost(Path.Combine(w.Root, "wb-out")); Shell.Current = h;
                    h.RecheckRun = (_, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _) =>
                    {
                        started.Set();
                        if (!release.Wait(TimeSpan.FromMinutes(1))) throw new TimeoutException("the test never released the held re-check run.");
                        return answer;
                    };
                    Shell.OpenRow(a);
                    var poseA = Pose(h);
                    var t = h.StartRecheck(WorldPatch);
                    meanwhile();
                    var poseB = Pose(h); var bannerB = Shell.BannerText;
                    int from = WorkbenchHost.Log.Count;
                    // the read of the patch's placement returns on the pool and continues here; the held run starts after the running banner's write
                    var waited = System.Diagnostics.Stopwatch.StartNew();
                    while (!started.IsSet && !t.IsCompleted && waited.Elapsed < TimeSpan.FromMinutes(1)) await Task.Delay(20);
                    var held = Shell.BannerText; bool heldRunStarted = started.IsSet;
                    release.Set();
                    await t;
                    return new WorldSeen(poseA, poseB, Pose(h), bannerB, held, Shell.BannerText, h.Session.Current(TiltedRefWorld.Ref).Position,
                                         WorkbenchHost.Log.Skip(from).ToList(), heldRunStarted);
                }
                finally { release.Set(); Shell.Bundle = bundleBefore; Shell.BundleOrder = orderBefore; Shell.CurrentRow = rowBefore; WorkbenchHost.ManualTarget = targetBefore; }
            });
        }
        finally { await HousecarlWriters.RetireAll(); }
    }

    /// <summary>M5c-3 (RM5-4, red before): A's re-check reads the patch's placement of A's object; row B is opened before the
    /// read returns. The view still shows A's object where the patch puts it (the scene's own state), but the camera is not
    /// moved to it: it stays exactly where B's landing left it.</summary>
    [Fact]
    public async Task M5c_3_the_camera_is_not_moved_to_the_rechecked_object_after_another_row_is_opened()
    {
        var s = await RecheckWorldA(() => Shell.OpenRow(WorldRow(2, "000997:HcWbWorld.esm")));
        Assert.Equal(Moved, s.DrawnAfter);                              // the read of the patch's placement ran
        Assert.StartsWith("000997:HcWbWorld.esm is not drawn here.", s.BannerB);
        // B is not drawn, so B's landing left the camera where A's landing framed it. Worked by hand from FrameOn with no
        // shape picked: 24 poses tried, the last kept (yaw 0 + 3 x (0+90+180+270+45+135+225+315) = 3780 = 180 mod 360, pitch
        // 80); 250 u from A's place 512,-256,64 back along that view: 512, -256 + 250 cos 80, 64 + 250 sin 80.
        const string LandedOnA = "eye 512,-212.588,310.202 yaw 180 pitch 80";
        Assert.Equal(LandedOnA, s.PoseAfterB);
        Assert.Equal(LandedOnA, s.PoseAfter);
        Assert.DoesNotContain(s.Said, l => l.StartsWith("re-framed on the moved reference", StringComparison.Ordinal));
    }

    /// <summary>M5c-5 (RM5-3, red without M5's gate on the running banner): A's re-check stops at its read of the patch's
    /// placement, which is before the running banner is written; row B is opened in that wait. Once the held probe run has
    /// started (so the running banner's write has been reached), the banner is still exactly B's landing banner, and it
    /// stays so after the run ends.</summary>
    [Fact]
    public async Task M5c_5_the_running_banner_is_not_written_for_a_row_no_longer_shown()
    {
        var s = await RecheckWorldA(() => Shell.OpenRow(WorldRow(2, "000997:HcWbWorld.esm")));
        Assert.True(s.HeldRunStarted);
        Assert.StartsWith("000997:HcWbWorld.esm is not drawn here.", s.BannerB);
        Assert.Equal(s.BannerB, s.BannerHeld);
        Assert.Equal(s.BannerB, s.BannerAfter);
    }

    /// <summary>M5c-2 (RM5-1, red before): A's re-check ends resolved while row B is shown. The status bar's re-check words
    /// are not gated; they name the row they are about as the list numbers it, so B's status bar does not read as B's.</summary>
    [Fact]
    public async Task M5c_2_the_status_bars_recheck_words_name_the_row_they_are_about()
    {
        var status = await StatusAfterRecheckOfA(() => Shell.OpenRow(B));
        Assert.EndsWith("  |  last re-check (conflict 1): resolved, 0 new", status);
    }
}
