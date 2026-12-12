using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>M5d (review M5: RM5-2): a re-check's outcome is kept by its row and said on the banner when that row is next
/// opened, once, while the evidence it was run on is unchanged. Each case enters through <see cref="WorkbenchHost.StartRecheck"/>
/// on a host with no window and no GL (<see cref="NavCompareOpenTests.Hosted"/>), and opens rows through the real
/// <see cref="Shell.OpenRow"/> in the shown scene (each landing reaches <see cref="WorkbenchHost.Land"/>: the rows' objects are
/// not drawn, so the landing says "... is not drawn here."), as <see cref="RecheckRowGateResolvedTests"/> does. Only the probe
/// run stands in: <see cref="WorkbenchHost.RecheckRun"/> waits until the test releases that row's run, then answers
/// "resolved" or throws a refusal. Each test uses row identities of its own, so no outcome kept by one test is met by another.</summary>
[Collection("Shell"), Trait("tier", "integration")]
public sealed class RecheckEarlierResultTests
{
    const string OpenCell = "009001:Skyrim.esm";
    const string KeyA = "000999:HcWiBase.esm", KeyB = "000997:HcWiBase.esm";
    const string LandA = KeyA + " is not drawn here.", LandB = KeyB + " is not drawn here.";
    /// <summary>The banner a resolved re-check of a one-object row says (Recheck.Banner, as M5b's const worked it by hand).</summary>
    const string Resolved = "re-check of the open clash: resolved. no new conflict involving the moved reference. (m5d held run; 1.0 s)";
    const string Refusal = "the m5d held run refused.";
    const System.Reflection.BindingFlags Own = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

    static RankedRow Row(string tag, int rank, string refKey) =>
        new(rank, new ConflictRow(tag + "|" + refKey, "geometry.m5-no-probe", "OVERLAP", "HcWiBase.esm", "HcWiMove.esp", "", refKey, null,
                                  HarnessShared.PhysicalState.Holds, OpenCell, null, null, null, null, "measured", null), true, 0, "", 0, "", 0, "", 0, "");

    /// <summary>What a test drives: the host, rows A (conflict 1) and B (conflict 2), each row's held run, the patch file.</summary>
    sealed class Lab
    {
        internal WorkbenchHost H = null!;
        internal RankedRow A = null!, B = null!;
        internal string Patch = "", Root = "";
        internal readonly Dictionary<string, ManualResetEventSlim> Release = new();
        internal readonly HashSet<string> Refuses = new();
        internal void Let(RankedRow r) => Release[r.Row.Identity].Set();
        internal WorkbenchHost NewHost()
        {
            var h = NavCompareOpenTests.Hosted();
            ((InteractiveOptions)typeof(WorkbenchHost).GetField("_opt", Own)!.GetValue(h)!).PickShapes = new();
            typeof(WorkbenchHost).GetField("_status", Own)!.SetValue(h, new System.Windows.Controls.TextBlock());
            typeof(WorkbenchHost).GetField("_outDir", Own)!.SetValue(h, Path.Combine(Root, "wb-out"));
            h.RecheckRun = (_, _, row, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _) =>
            {
                if (!Release[row.Identity].Wait(TimeSpan.FromMinutes(1))) throw new TimeoutException("the test never released the held re-check run.");
                if (Refuses.Contains(row.Identity)) throw new InvalidOperationException(Refusal);
                return new RecheckResult(new RowVerdict(row.Identity, "resolved", "vanished", "the overlap is gone."), Array.Empty<RowVerdict>(),
                                         "m5d held run", Array.Empty<string>(), "the held run has no build.", 1.0);
            };
            Shell.Current = h;
            return h;
        }
    }

    static async Task<T> InLab<T>(string tag, Func<Lab, Task<T>> body)
    {
        using var o = new NavCompareOpenTests.NavOrder();
        var lab = new Lab { Root = Path.GetDirectoryName(o.Order.Instance)!, A = Row(tag, 1, KeyA), B = Row(tag, 2, KeyB) };
        lab.Release[lab.A.Row.Identity] = new(); lab.Release[lab.B.Row.Identity] = new();
        var output = Path.Combine(lab.Root, "out"); var folder = Path.Combine(output, "SkyWright - WbM5");
        Directory.CreateDirectory(folder); lab.Patch = Path.Combine(folder, "WbM5.esp"); File.WriteAllBytes(lab.Patch, Array.Empty<byte>());
        var bundle = Path.Combine(lab.Root, "bundle"); Directory.CreateDirectory(bundle);
        try
        {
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
                    lab.H = lab.NewHost();
                    return await body(lab);
                }
                finally { foreach (var e in lab.Release.Values) e.Set(); Shell.Bundle = bundleBefore; Shell.CurrentRow = rowBefore; WorkbenchHost.ManualTarget = targetBefore; }
            });
        }
        finally { foreach (var e in lab.Release.Values) e.Dispose(); }
    }

    /// <summary>Opens <paramref name="r"/> and returns the banner once its landing has said its re-check words, if any
    /// (T5-1: the landing says them when its reads have ended, <see cref="Shell.LandingSaid"/>).</summary>
    static async Task<string> Open(RankedRow r) { Shell.OpenRow(r); await Shell.LandingSaid; return Shell.BannerText; }

    /// <summary>Test 1 (red before M5d) and test 5 (shown once): A, B, A again while A's re-check runs, released resolved;
    /// the second landing of A says nothing of it (M5's gate). Then B: nothing of it. Then A: the earlier-result sentence,
    /// literally. Then B and A again: A's landing is a normal landing, exactly as A's first.</summary>
    [Fact]
    public async Task M5d_1_a_resolved_recheck_is_said_when_its_row_is_next_opened_and_only_once()
    {
        var (landA, a2, b, a3, a4) = await InLab("m5d1", async l =>
        {
            var landA = await Open(l.A);
            var t = l.H.StartRecheck("WbM5");
            await Open(l.B); var a2 = await Open(l.A);
            l.Let(l.A); Assert.Equal("resolved", await t);
            var b = await Open(l.B); var a3 = await Open(l.A);
            await Open(l.B); var a4 = await Open(l.A);
            return (landA, a2, b, a3, a4);
        });
        Assert.StartsWith(LandA, landA);
        Assert.Equal(landA, a2);
        Assert.StartsWith(LandB, b);
        Assert.DoesNotContain("run earlier", b, StringComparison.Ordinal);
        Assert.Equal("This is the result of the re-check of conflict 1 run earlier: " + Resolved, a3);
        Assert.Equal(landA, a4);
    }

    /// <summary>Test 2 (red before M5d): A, B while A's re-check runs, released refused: B never shows it; opening A shows the
    /// refusal with the earlier-result lead.</summary>
    [Fact]
    public async Task M5d_2_a_refused_recheck_is_said_when_its_row_is_next_opened()
    {
        var (bAfter, b, a) = await InLab("m5d2", async l =>
        {
            l.Refuses.Add(l.A.Row.Identity);
            await Open(l.A);
            var t = l.H.StartRecheck("WbM5");
            await Open(l.B);
            l.Let(l.A); Assert.Null(await t);
            var bAfter = Shell.BannerText;
            var b = await Open(l.B); var a = await Open(l.A);
            return (bAfter, b, a);
        });
        Assert.StartsWith(LandB, bAfter);
        Assert.StartsWith(LandB, b);
        Assert.DoesNotContain("run earlier", b, StringComparison.Ordinal);
        Assert.Equal("This is the result of the re-check of conflict 1 run earlier: re-check refused: " + Refusal, a);
    }

    /// <summary>Test 3 (red before M5d): A's re-check ends resolved while B is shown; then a new host is made the shown scene
    /// (the stand-in for a rebuild: <c>Shell.Current = this</c> as a new scene's run does, with the scene director told a scene
    /// began on the same load order); nothing about A's evidence changed, so opening A on the new host shows the verdict.</summary>
    [Fact]
    public async Task M5d_3_after_a_rebuild_the_verdict_is_still_said_on_its_rows_next_open()
    {
        var (fresh, a) = await InLab("m5d3", async l =>
        {
            await Open(l.A);
            var t = l.H.StartRecheck("WbM5");
            await Open(l.B);
            l.Let(l.A); await t;
            SceneDirector.Began(SceneDirector.Order!, new SceneRequest(SceneDirector.Order!, OpenCell, null, "rebuilt", ReadOnly: false), Array.Empty<string>());
            var h2 = l.NewHost();
            return (!ReferenceEquals(h2, l.H), await Open(l.A));
        });
        Assert.True(fresh);
        Assert.Equal("This is the result of the re-check of conflict 1 run earlier: " + Resolved, a);
    }

    /// <summary>Test 4 (red before M5d): the patch file is written again (3 bytes where it had none) after A's re-check
    /// ended off-screen: opening A says the earlier re-check is out of date and gives no verdict.</summary>
    [Fact]
    public async Task M5d_4_a_patch_changed_since_the_recheck_makes_it_out_of_date()
    {
        var a = await InLab("m5d4", async l =>
        {
            await Open(l.A);
            var t = l.H.StartRecheck("WbM5");
            await Open(l.B);
            l.Let(l.A); await t;
            File.WriteAllBytes(l.Patch, new byte[] { 1, 2, 3 });
            return await Open(l.A);
        });
        Assert.Equal("The re-check of conflict 1 run earlier is out of date: the patch file is still there but its contents changed since it started; scan again to confirm.", a);
        Assert.DoesNotContain("resolved", a, StringComparison.Ordinal);
    }

    /// <summary>Test 6 (red before M5d: one slot per host): A's and B's re-checks both running, then A opened again, so
    /// neither row's view is the one its re-check started in; B's refuses and A's resolves, released in the order given.
    /// Each row's next open says its own outcome.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task M5d_6_two_rows_rechecked_at_once_each_keep_their_own_outcome(bool bFirst)
    {
        var (b, a) = await InLab(bFirst ? "m5d6b" : "m5d6a", async l =>
        {
            l.Refuses.Add(l.B.Row.Identity);
            await Open(l.A);
            var ta = l.H.StartRecheck("WbM5");
            await Open(l.B);
            var tb = l.H.StartRecheck("WbM5");
            await Open(l.A);
            if (bFirst) { l.Let(l.B); Assert.Null(await tb); l.Let(l.A); Assert.Equal("resolved", await ta); }
            else { l.Let(l.A); Assert.Equal("resolved", await ta); l.Let(l.B); Assert.Null(await tb); }
            return (await Open(l.B), await Open(l.A));
        });
        Assert.Equal("This is the result of the re-check of conflict 2 run earlier: re-check refused: " + Refusal, b);
        Assert.Equal("This is the result of the re-check of conflict 1 run earlier: " + Resolved, a);
    }

    /// <summary>Test 7 (control, green before and after M5d): a re-check that ends on its own shown row says its result on the
    /// banner exactly as before; it was shown, so after B, A's next landing is a normal landing, exactly as A's first.</summary>
    [Fact]
    public async Task M5d_7_control_a_recheck_ending_on_its_own_row_is_said_then_and_not_again()
    {
        var (landA, ended, a) = await InLab("m5d7", async l =>
        {
            var landA = await Open(l.A);
            var t = l.H.StartRecheck("WbM5");
            l.Let(l.A); await t;
            var ended = Shell.BannerText;
            await Open(l.B);
            return (landA, ended, await Open(l.A));
        });
        Assert.Equal(Resolved, ended);
        Assert.StartsWith(LandA, landA);
        Assert.Equal(landA, a);
    }
}
