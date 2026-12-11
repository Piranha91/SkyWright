using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>M5b (M5 case 1): a re-check that ENDS RESOLVED after the modder has opened another row says its result on the
/// banner only while its own row is still the one shown. Each case enters through <see cref="WorkbenchHost.StartRecheck"/>
/// (the state tools' re-check, the same <c>RecheckAsync</c> a write runs) on a host with no window and no GL
/// (<see cref="NavCompareOpenTests.Hosted"/>), and opens rows through <see cref="Shell.OpenRow"/> in the shown scene, as
/// <see cref="RecheckRowGateTests"/> does. Only the probe run stands in: <see cref="WorkbenchHost.RecheckRun"/> is a run that
/// waits until the test releases it and then answers "resolved" for row A; everything before and after it in
/// <c>RecheckAsync</c> (the running banner, the stored result, the banner gate, the log lines) is the app's own.</summary>
[Collection("Shell"), Trait("tier", "integration")]
public sealed class RecheckRowGateResolvedTests
{
    const string OpenCell = "009001:Skyrim.esm";
    const string RowA = "m5|000999:HcWiBase.esm";
    /// <summary>The banner a re-check of row A that ends resolved says (Recheck.Banner on the held run's answer, worked by hand:
    /// one object key in the row id, so "the open clash"; no new rows, nothing disabled or nudged).</summary>
    const string Resolved = "re-check of the open clash: resolved. no new conflict involving the moved reference. (m5b held run; 1.0 s)";
    const string Running = "Re-checking this clash with WbM5.esp; the window stays usable.";
    const string Overtaken = "The re-check of conflict 1 ended after another open, or a rebuild or close of the scene, so its result is kept for conflict 1's next opening and not put on the banner: resolved: the overlap is gone.";
    const System.Reflection.BindingFlags Own = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

    static RankedRow Row(int rank, string refKey) =>
        new(rank, new ConflictRow("m5|" + refKey, "geometry.m5-no-probe", "OVERLAP", "HcWiBase.esm", "HcWiMove.esp", "", refKey, null,
                                  HarnessShared.PhysicalState.Holds, OpenCell, null, null, null, null, "measured", null), true, 0, "", 0, "", 0, "", 0, "");

    static readonly RankedRow A = Row(1, "000999:HcWiBase.esm"), B = Row(2, "000997:HcWiBase.esm");

    sealed record Seen(string Running, string Before, string After, string? Word, RecheckResult Answer, RecheckResult? Stored, string? AskedRow, List<string> Said);

    /// <summary>Row A opened, its re-check started with the held run; <paramref name="meanwhile"/> while the run is held; then the
    /// run released with "resolved" and the re-check awaited.</summary>
    static async Task<Seen> RecheckA(Action meanwhile)
    {
        using var o = new NavCompareOpenTests.NavOrder();
        var root = Path.GetDirectoryName(o.Order.Instance)!;
        var output = Path.Combine(root, "out"); var folder = Path.Combine(output, "SkyWright - WbM5");
        Directory.CreateDirectory(folder); File.WriteAllBytes(Path.Combine(folder, "WbM5.esp"), Array.Empty<byte>());
        var bundle = Path.Combine(root, "bundle"); Directory.CreateDirectory(bundle);
        var answer = new RecheckResult(new RowVerdict(RowA, "resolved", "vanished", "the overlap is gone."), Array.Empty<RowVerdict>(),
                                       "m5b held run", Array.Empty<string>(), "the held run has no build.", 1.0);
        using var release = new ManualResetEventSlim();
        string? asked = null;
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
                h.RecheckRun = (_, _, row, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _) =>
                {
                    asked = row.Identity;
                    if (!release.Wait(TimeSpan.FromMinutes(1))) throw new TimeoutException("the test never released the held re-check run.");
                    return answer;
                };
                Shell.OpenRow(A);
                var t = h.StartRecheck("WbM5");
                var running = Shell.BannerText;
                meanwhile();
                var before = Shell.BannerText;
                int from = WorkbenchHost.Log.Count;
                release.Set();
                var word = await t;
                return new Seen(running, before, Shell.BannerText, word, answer, h.LastRecheck, asked, WorkbenchHost.Log.Skip(from).ToList());
            }
            finally { release.Set(); Shell.Bundle = bundleBefore; Shell.CurrentRow = rowBefore; WorkbenchHost.ManualTarget = targetBefore; }
        });
    }

    /// <summary>M5b-1 (red without M5's gate on the success branch): A's re-check ends resolved after row B is opened. B's
    /// banner is exactly what B's landing wrote; A's stored result is the resolved answer for A; the log line names A.</summary>
    [Fact]
    public async Task M5b_1_a_recheck_ending_resolved_after_another_row_is_opened_leaves_that_rows_banner()
    {
        var s = await RecheckA(() => Shell.OpenRow(B));
        Assert.StartsWith("000997:HcWiBase.esm is not drawn here.", s.Before);
        Assert.Equal(s.Before, s.After);
        Assert.Equal(RowA, s.AskedRow);
        Assert.Same(s.Answer, s.Stored);
        Assert.Equal("resolved", s.Stored!.Row.Word);
        Assert.Equal(RowA, s.Stored.Row.Id);
        Assert.Equal("resolved", s.Word);
        Assert.Contains(Overtaken, s.Said);
    }

    /// <summary>M5b-2 (control, green with and without M5): no row is opened while A's re-check runs; the banner says A's
    /// resolved sentence exactly as before M5, and the off-banner log line (the code's own builder,
    /// <see cref="WorkbenchHost.RecheckOffBanner"/>, for this ending) is not written.</summary>
    [Fact]
    public async Task M5b_2_control_a_recheck_ending_resolved_on_its_own_row_says_it_on_the_banner()
    {
        var s = await RecheckA(() => { });
        Assert.Equal(Resolved, s.After);
        Assert.Same(s.Answer, s.Stored);
        Assert.DoesNotContain(WorkbenchHost.RecheckOffBanner("conflict 1", "resolved: the overlap is gone."), s.Said);
    }

    /// <summary>M5b-3 (control, green with and without M5's gate): the "running" banner the re-check wrote on A is not left
    /// on B: once B is opened, B shows its own landing banner ("000997:HcWiBase.esm is not drawn here. ..."), while the run
    /// is still held and after it ends. The running banner is written while A is still shown and B's landing replaces it,
    /// so this pins that B shows its own landing; the gate on the running banner is tested by RecheckOffScreenTests.M5c_5.</summary>
    [Fact]
    public async Task M5b_3_the_running_banner_is_not_left_on_the_row_opened_after_it()
    {
        var s = await RecheckA(() => Shell.OpenRow(B));
        Assert.StartsWith(Running + " (", s.Running);
        Assert.StartsWith("000997:HcWiBase.esm is not drawn here.", s.Before);
        Assert.DoesNotContain("Re-checking", s.Before, StringComparison.Ordinal);
        Assert.DoesNotContain("Re-checking", s.After, StringComparison.Ordinal);
    }
}
