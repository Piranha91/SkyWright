using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The channel drawn from models in the three states (before, while scanning, finished) at the mock-up's width and
/// at the narrowest the Start page supports. Drawn to PNGs under WB_RENDER_DIR when it is set (the lane's proof pictures of
/// the finished state, replayed from a model of the recorded scan's shape, not a scan run to the end).</summary>
[Collection("Shell"), Trait("tier", "render")]
public sealed class PipelineViewRenderTests
{
    static IReadOnlyList<PipePlanned> Plan(params string[] off) =>
        ScanPipeline.RegistryOrder(Launcher.Registry()).Where(c => Launcher.ProbeKinds.Contains(c.Kind) && !c.Held)
            .Select(c => new PipePlanned(c.Id, ScanPipeline.ShortName(c.Id), c.Kind == "ordersweep-probe", c.Exe,
                c.Id == "geometry.bos-overlay" ? "not needed, no swap files here" : off.Contains(c.Id) ? "switched off" : null)).ToList();

    static PipeModel Finished()
    {
        var found = new Dictionary<string, int> { ["geometry.placement-contact"] = 12, ["geometry.object-overlap"] = 9, ["geometry.route-cut"] = 4, ["environment.lighting"] = 2 };
        var ready = ScanPipeline.Ready(Plan());
        var done = new PipeRun("done", 30);
        var checks = ready.Checks.Select(c => c.Bypass is not null ? c : c with { State = "done", Without = done, With = done, Result = found.ContainsKey(c.Id) ? "found something" : "nothing found", Found = found.GetValueOrDefault(c.Id) }).ToList();
        return new PipeModel("done", 4, "done", checks, 15, 15, null, 812);
    }

    static PipeModel Scanning()
    {
        var ready = ScanPipeline.Ready(Plan());
        var done = new PipeRun("done", 30);
        int i = 0;
        var checks = ready.Checks.Select(c =>
        {
            if (c.Bypass is not null) return c;
            i++;
            return i < 5 ? c with { State = "done", Without = done, With = done }
                : c.Id == "environment.land-seams" ? c with { State = "running", Without = done, With = new PipeRun("running", 2, Exe: "seamprobe", Pass: "measuring with the mod (1 of 3)") }
                : c.Id == "environment.water-boundaries" ? c with { Without = done } : c;
        }).ToList();
        return new PipeModel("checking", 4, "waiting", checks, 4, 15, "Gaps in the landscape", 294);
    }

    [Fact]
    public void TheChannelDrawsEachStateAtTheMockUpsWidthAndWhenNarrow()
    {
        Exception? failed = null;
        var said = new List<string>();
        ShellCollection.Ui.Value.Invoke(() =>
        {
            // the Start tab is built once per process; its channel is lent to this test and handed back
            var el0 = (FrameworkElement)PipelineView.Element;
            var owner = el0.Parent as Panel; int at = owner?.Children.IndexOf(el0) ?? -1;
            owner?.Children.Remove(el0);
            try
            {
                foreach (var (name, model) in new[] { ("ready", ScanPipeline.Ready(Plan("functional.quest-alias-split", "environment.land-seams"))), ("scanning", Scanning()), ("finished", Finished()) })
                    foreach (var width in new[] { 708, 360 })
                    {
                        PipelineView.Show(model, "JK's Skyrim", exe => exe == "seamprobe" ? 22 : null);
                        var el = (FrameworkElement)PipelineView.Element;
                        var host = new Border { Width = width, Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E)), Child = el, Padding = new Thickness(0, 0, 0, 12) };
                        host.Measure(new Size(width, double.PositiveInfinity)); host.Arrange(new Rect(host.DesiredSize)); host.UpdateLayout();
                        said.AddRange(Texts(el));
                        if (Environment.GetEnvironmentVariable("WB_RENDER_DIR") is { Length: > 0 } dir)
                        {
                            var bmp = new RenderTargetBitmap((int)host.ActualWidth, (int)host.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                            bmp.Render(host);
                            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
                            Directory.CreateDirectory(dir);
                            using var fs = File.Create(Path.Combine(dir, $"channel-{name}-{width}.png")); enc.Save(fs);
                        }
                        host.Child = null;
                    }
            }
            catch (Exception ex) { failed = ex; }
            finally { if (owner is not null && el0.Parent is null) owner.Children.Insert(at, el0); }
        });
        Assert.True(failed is null, "the channel did not draw: " + failed);
        Assert.Contains("12 to review", said);
        Assert.Contains("Base Object Swapper swaps · not needed, no swap files here", said);
        Assert.Contains("Quest markers and objects · switched off", said);
        Assert.Contains("measuring with the mod (1 of 3) · 0:02", said);
    }

    /// <summary>Review of round 3, should-fix 1: a check runcontrol refused to start says "could not run here" on its tube, in
    /// the tube's ordinary colour (not the colour of a check that broke), and its tooltip carries runcontrol's own sentence
    /// after what the check looks for. Drawn under WB_RENDER_DIR when it is set (the channel and the tube's tooltip).</summary>
    [Fact]
    public void ACheckThatCouldNotRunHereSaysSoAndItsTooltipSaysWhy()
    {
        const string Why = "Without the selected mods the profile loads only what the selection itself needs, so nothing can clash with it; scan a profile with other mods.";
        var m0 = Finished();
        var m = m0 with { Checks = m0.Checks.Select(c => c.Id == "environment.lighting" ? c with { State = "blocked", With = new PipeRun("blocked"), Without = new PipeRun("na"), Result = "could not run here", Found = null, Why = Why } : c).ToList() };
        Exception? failed = null; TextBlock? status = null; Color? statusColour = null; string? tip = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var el0 = (FrameworkElement)PipelineView.Element;
            var owner = el0.Parent as Panel; int at = owner?.Children.IndexOf(el0) ?? -1;
            owner?.Children.Remove(el0);
            try
            {
                PipelineView.Show(m, "JK's Skyrim and 1 more mod", _ => null);
                var host = new Border { Width = 708, Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E)), Child = el0, Padding = new Thickness(0, 0, 0, 12) };
                host.Measure(new Size(708, double.PositiveInfinity)); host.Arrange(new Rect(host.DesiredSize)); host.UpdateLayout();
                status = Blocks(el0).FirstOrDefault(t => t.Text == "could not run here");
                statusColour = (status?.Foreground as SolidColorBrush)?.Color;
                tip = PipelineView.TipOf("environment.lighting");
                if (Environment.GetEnvironmentVariable("WB_RENDER_DIR") is { Length: > 0 } dir)
                {
                    void Png(FrameworkElement e, string name)
                    {
                        var bmp = new RenderTargetBitmap((int)Math.Ceiling(e.ActualWidth), (int)Math.Ceiling(e.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                        bmp.Render(e);
                        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
                        Directory.CreateDirectory(dir);
                        using var fs = File.Create(Path.Combine(dir, name)); enc.Save(fs);
                    }
                    Png(host, "channel-finished-lights-could-not-run.png");
                    // a ToolTip cannot be drawn outside its popup: its text in the theme's tooltip colours
                    var t = new Border { Background = Theme.Brush("#2D2D30"), BorderBrush = Theme.Brush("#55555C"), BorderThickness = new Thickness(1), Padding = new Thickness(6, 3, 6, 3), MaxWidth = 480,
                        Child = new TextBlock { Text = tip, TextWrapping = TextWrapping.Wrap, Foreground = Theme.Brush(Theme.Text) } };
                    var frame = new Border { Background = Theme.Brush(Theme.Back), Padding = new Thickness(12), Child = t };
                    frame.Measure(new Size(520, double.PositiveInfinity)); frame.Arrange(new Rect(frame.DesiredSize)); frame.UpdateLayout();
                    Png(frame, "tube-tooltip-lights-could-not-run.png");
                    frame.Child = null;
                }
                host.Child = null;
            }
            catch (Exception ex) { failed = ex; }
            finally { if (owner is not null && el0.Parent is null) owner.Children.Insert(at, el0); }
        });
        Assert.True(failed is null, "the channel did not draw: " + failed);
        Assert.True(status is not null, "the tube does not say could not run here");
        Assert.NotEqual(Color.FromRgb(0xF2, 0x8B, 0x82), statusColour);
        Assert.Equal(ProbeNames.Says("environment.lighting") + Environment.NewLine + Environment.NewLine + Why, tip);
    }

    /// <summary>Review of round 7, must-fixes 1 and 2, in the drawn channel: a load order "Missing masters and load order"
    /// refused (with the ticked mods; its own refusal line in its tooltip) and a check that judged nothing (on the load order
    /// without the ticked mods). Each tube says its ending's words and its tooltip the sentence. Drawn under WB_RENDER_DIR
    /// when it is set (the channel and both tooltips): the lab cannot produce these endings without changing it.</summary>
    [Fact]
    public void TheTwoRound7EndingsDrawTheirOwnWordsAndSentences()
    {
        var order = CheckEnds.For("rejected(illegal-configuration)", ProbeNames.Of("loadability.masters-and-order"), detail: Round8EndsTests.Detail(Round8EndsTests.MissingMaster), side: CheckEnds.With);
        var nothing = CheckEnds.For("rejected(extraction-failed)", ProbeNames.Of("records.cell-attributes"), detail: Round8EndsTests.Unjudged, side: CheckEnds.Without);
        var m0 = Finished();
        var m = m0 with { Checks = m0.Checks.Select(c =>
            c.Id == "loadability.masters-and-order" ? c with { State = "failed", With = new PipeRun("failed", 3), Result = order.Word, Found = null, End = order }
            : c.Id == "records.cell-attributes" ? c with { State = "failed", Without = new PipeRun("failed", 40), Result = nothing.Word, Found = null, End = nothing }
            : c).ToList() };
        Exception? failed = null; var said = new List<string>(); string? orderTip = null, nothingTip = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var el0 = (FrameworkElement)PipelineView.Element;
            var owner = el0.Parent as Panel; int at = owner?.Children.IndexOf(el0) ?? -1;
            owner?.Children.Remove(el0);
            try
            {
                PipelineView.Show(m, "JK's Skyrim and 1 more mod", _ => null);
                var host = new Border { Width = 708, Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E)), Child = el0, Padding = new Thickness(0, 0, 0, 12) };
                host.Measure(new Size(708, double.PositiveInfinity)); host.Arrange(new Rect(host.DesiredSize)); host.UpdateLayout();
                said.AddRange(Texts(el0));
                orderTip = PipelineView.TipOf("loadability.masters-and-order");
                nothingTip = PipelineView.TipOf("records.cell-attributes");
                if (Environment.GetEnvironmentVariable("WB_RENDER_DIR") is { Length: > 0 } dir)
                {
                    void Png(FrameworkElement e, string name)
                    {
                        var bmp = new RenderTargetBitmap((int)Math.Ceiling(e.ActualWidth), (int)Math.Ceiling(e.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                        bmp.Render(e);
                        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
                        Directory.CreateDirectory(dir);
                        using var fs = File.Create(Path.Combine(dir, name)); enc.Save(fs);
                    }
                    Png(host, "channel-round8-endings.png");
                    foreach (var (tip, name) in new[] { (orderTip, "tube-tooltip-load-order-refused.png"), (nothingTip, "tube-tooltip-judged-nothing.png") })
                    {
                        var t = new Border { Background = Theme.Brush("#2D2D30"), BorderBrush = Theme.Brush("#55555C"), BorderThickness = new Thickness(1), Padding = new Thickness(6, 3, 6, 3), MaxWidth = 480,
                            Child = new TextBlock { Text = tip, TextWrapping = TextWrapping.Wrap, Foreground = Theme.Brush(Theme.Text) } };
                        var frame = new Border { Background = Theme.Brush(Theme.Back), Padding = new Thickness(12), Child = t };
                        frame.Measure(new Size(520, double.PositiveInfinity)); frame.Arrange(new Rect(frame.DesiredSize)); frame.UpdateLayout();
                        Png(frame, name);
                        frame.Child = null;
                    }
                }
                host.Child = null;
            }
            catch (Exception ex) { failed = ex; }
            finally { if (owner is not null && el0.Parent is null) owner.Children.Insert(at, el0); }
        });
        Assert.True(failed is null, "the channel did not draw: " + failed);
        Assert.Contains("refused the load order", said);
        Assert.Contains("could judge nothing", said);
        Assert.Contains(order.Sentence, orderTip);
        Assert.Contains(nothing.Sentence, nothingTip);
    }

    /// <summary>Piranha's 2026-12-06 items 14, 15, 16 and 20, drawn: Getting ready says how long its step has run; the
    /// sweep's checks are rows one after another (not lanes side by side); each check's bar has a notch between its run
    /// without the mod and its run with it, and a check measured on one setup has none; the run with the mod says the time
    /// the run without it took; each check the registry holds back has its own row marked skipped. Drawn under
    /// WB_RENDER_DIR when it is set.</summary>
    [Fact]
    public void TheChannelShowsAStepClockNotchesOneRowPerSweepCheckAndTheHeldChecks()
    {
        var plan = ScanPipeline.RegistryOrder(Launcher.Registry()).Where(c => Launcher.ProbeKinds.Contains(c.Kind))
            .Select(c => new PipePlanned(c.Id, ScanPipeline.ShortName(c.Id), c.Kind == "ordersweep-probe", c.Exe,
                c.Held ? Launcher.HeldBypass : c.Id == "geometry.bos-overlay" ? "not needed, no swap files here" : null,
                c.Held ? "Skipped: " + (ProbeNames.HeldWhy(c.Id) ?? "held back") + "." : null)).ToList();
        var ready = ScanPipeline.Ready(plan);
        var done = new PipeRun("done", 44);
        var sweep = ready.Checks.Where(c => c.Sweep && c.Bypass is null).ToList();
        var checks = ready.Checks.Select(c =>
            c.Id == "loadability.masters-and-order" ? c with { State = "done", Without = new PipeRun("done", 6), With = new PipeRun("done", 7) }
            : c.Id == sweep[0].Id ? c with { Without = done }
            : c.Id == sweep[1].Id ? c with { State = "running", Without = new PipeRun("running", 47, Exe: "navownprobe") }
            : c.Id == "environment.lighting" ? c with { Without = new PipeRun("na") }
            : c).ToList();
        var scanning = new PipeModel("checking", 4, "waiting", checks, 1, checks.Count(c => c.State != "bypass"), sweep[1].Name, 230) { WithoutSetup = "without-selection", WithSetup = "combined" };
        // the order a real sweep keeps (runcontrol's OrderSweep): every check runs without the mod first, then each with it;
        // so once the first runs with the mod, every sweep check has its run without the mod done (correction 16)
        var later = scanning with { Checks = checks.Select(c => c.Id == sweep[0].Id ? c with { State = "running", Without = done, With = new PipeRun("running", 20, Exe: "contactprobe", Pass: "measuring with the mod (1 of 3)") }
            : c.Id == sweep[1].Id ? c with { State = "waiting", Without = new PipeRun("done", 57) }
            : sweep.Any(s => s.Id == c.Id) ? c with { State = "waiting", Without = new PipeRun("done", 30) } : c).ToList() };
        var preparing = ready with { Phase = "preparing", PrepPart = 2, Seconds = 60 };
        // the scan has just left "ready" and its run has no record yet: the first part, with no time of its own
        var starting = ready with { Phase = "preparing", PrepPart = 0 };
        Exception? failed = null; var said = new List<string>(); var saidLater = new List<string>(); string? prepSaid = null, startSaid = null, recordSaid = null, laterTip = null;
        IReadOnlyList<double>? sweepStops = null, lightStops = null;
        var clock = new DateTime(2026, 12, 7, 0, 15, 0, DateTimeKind.Utc);
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var el0 = (FrameworkElement)PipelineView.Element;
            var owner = el0.Parent as Panel; int at = owner?.Children.IndexOf(el0) ?? -1;
            owner?.Children.Remove(el0);
            var now0 = PipelineView.Now;
            try
            {
                void Draw(PipeModel m, string name, List<string>? into)
                {
                    PipelineView.Show(m, "Skyrim Sewers 4", _ => null);
                    var host = new Border { Width = 560, Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E)), Child = el0, Padding = new Thickness(0, 0, 0, 12) };
                    host.Measure(new Size(560, double.PositiveInfinity)); host.Arrange(new Rect(host.DesiredSize)); host.UpdateLayout();
                    into?.AddRange(Texts(el0));
                    if (Environment.GetEnvironmentVariable("WB_RENDER_DIR") is { Length: > 0 } dir)
                    {
                        var bmp = new RenderTargetBitmap((int)Math.Ceiling(host.ActualWidth * 2), (int)Math.Ceiling(host.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
                        bmp.Render(host);
                        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
                        Directory.CreateDirectory(dir);
                        using var fs = File.Create(Path.Combine(dir, name)); enc.Save(fs);
                    }
                    host.Child = null;
                }
                // the idle page is drawn at 00:15:00 and left open; the scan starts twenty minutes later and is drawn 5 s
                // after that: its clock counts from the scan's start, not from the idle page's first draw (correction 1)
                PipelineView.Now = () => clock.AddMinutes(-20);
                PipelineView.Show(ready, "Skyrim Sewers 4", _ => null);
                PipelineView.Now = () => clock.AddMinutes(-20).AddSeconds(30);
                PipelineView.Show(ready, "Skyrim Sewers 4", _ => null);
                PipelineView.Now = () => clock.AddSeconds(-5);
                PipelineView.Show(starting, "Skyrim Sewers 4", _ => null);
                PipelineView.Now = () => clock;
                PipelineView.Show(starting, "Skyrim Sewers 4", _ => null);
                startSaid = Texts(el0).FirstOrDefault(t => t.StartsWith(PipeModel.PrepWords[0], StringComparison.Ordinal));
                // once the run has a record, the step's own time is drawn, whatever the page's clock says
                PipelineView.Show(starting with { StepSeconds = 12 }, "Skyrim Sewers 4", _ => null);
                recordSaid = Texts(el0).FirstOrDefault(t => t.StartsWith(PipeModel.PrepWords[0], StringComparison.Ordinal));
                // the step's clock: the step began at 00:15:00 and the page is drawn 47 s later
                PipelineView.Now = () => clock;
                PipelineView.Show(preparing, "Skyrim Sewers 4", _ => null);
                PipelineView.Now = () => clock.AddSeconds(47);
                Draw(preparing, "channel-getting-ready-clock.png", null);
                prepSaid = Texts(el0).FirstOrDefault(t => t.StartsWith(PipeModel.PrepWords[2], StringComparison.Ordinal));
                Draw(scanning, "channel-sweep-rows-notches-held.png", said);
                sweepStops = PipelineView.StopsOf(sweep[0].Id);
                lightStops = PipelineView.StopsOf("environment.lighting");
                Draw(later, "channel-sweep-second-pass.png", saidLater);
                laterTip = PipelineView.TipOf(sweep[0].Id);
            }
            catch (Exception ex) { failed = ex; }
            finally { PipelineView.Now = now0; if (owner is not null && el0.Parent is null) owner.Children.Insert(at, el0); }
        });
        Assert.True(failed is null, "the channel did not draw: " + failed);
        Assert.Equal($"{PipeModel.PrepWords[0]} · 0:05", startSaid);
        Assert.Equal($"{PipeModel.PrepWords[0]} · 0:12", recordSaid);
        Assert.Equal($"{PipeModel.PrepWords[2]} · 0:47", prepSaid);
        Assert.Equal(new[] { 0.5 }, sweepStops);
        Assert.Empty(lightStops!);
        // every sweep check is its own row with its own name
        foreach (var c in sweep) Assert.Contains(c.Name, said);
        Assert.Contains("without Skyrim Sewers 4 · 0:47", said);
        // a run in passes keeps its line short (a live scan's ran past the tube); the time to compare with is in the tooltip
        Assert.Contains("measuring with the mod (1 of 3) · 0:20", saidLater);
        Assert.DoesNotContain(saidLater, s => s.Contains("0:44 without the mod", StringComparison.Ordinal));
        Assert.EndsWith(" This run so far: 0:20; 0:44 without the mod.", laterTip);
        foreach (var c in plan.Where(p => p.Bypass == Launcher.HeldBypass)) Assert.Contains($"{c.Name} · {Launcher.HeldBypass}", said);
    }

    /// <summary>Items 33 and 36 drawn: the comb before a scan (spine on the left, one tooth per check in run order, the
    /// checks ready together sharing one stretch of the spine), the held-back checks' switches off then one on (orange name,
    /// its tooltip why it is held back), mid-scan with a group filling together, and in a narrow window. Drawn under
    /// WB_RENDER_DIR when it is set; the mid-scan picture is drawn from a model, not a live scan.</summary>
    [Fact]
    public void TheCombDrawsItsGroupsTheHeldBackSwitchesAndANarrowWindow()
    {
        const string held = "loadability.missing-assets";
        var l = new Launcher();
        var offPlan = l.Planned();
        l.SetSwitch(held, true);
        var onPlan = l.Planned();
        var group = ScanPipeline.GroupOf(Launcher.Registry());
        var ready = ScanPipeline.Ready(onPlan);
        // mid-scan: masters done; three checks of its next group under way at once, a held-back check among them
        var g1 = ready.Checks.Where(c => c.Bypass is null && group[c.Id] == group["records.contested-fields"]).Select(c => c.Id).ToList();
        string[] together = { "records.contested-fields", "geometry.declared-dependencies", held };
        Assert.All(together, id => Assert.Contains(id, g1));                       // ready together: one group
        var mid = ready with { Phase = "checking", PrepPart = 4, Seconds = 300, Checks = ready.Checks.Select(c =>
            c.Id == "loadability.masters-and-order" ? c with { State = "done", Without = new PipeRun("done", 6), With = new PipeRun("done", 7) }
            : c.Id == "records.contested-fields" ? c with { State = "running", Without = new PipeRun("done", 20), With = new PipeRun("running", 14, 0.45, "45 of 100 records") }
            : c.Id == "geometry.declared-dependencies" ? c with { State = "running", Without = new PipeRun("running", 30, 0.7, "70 of 100 plugins") }
            : c.Id == held ? c with { State = "running", Without = new PipeRun("running", 25, Exe: "recordprobe") }
            : c).ToList() };
        Exception? failed = null; (int Parts, int Lit) idle = default, during = default;
        Color? heldName = null; string? switchTip = null, tubeTip = null, offTip = null;
        var cut = new Dictionary<string, IReadOnlyList<string>>();
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var el0 = (FrameworkElement)PipelineView.Element;
            var owner = el0.Parent as Panel; int at = owner?.Children.IndexOf(el0) ?? -1;
            owner?.Children.Remove(el0);
            try
            {
                void Png(FrameworkElement e, string name)
                {
                    if (Environment.GetEnvironmentVariable("WB_RENDER_DIR") is not { Length: > 0 } dir) return;
                    var bmp = new RenderTargetBitmap((int)Math.Ceiling(e.ActualWidth * 1.5), (int)Math.Ceiling(e.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
                    bmp.Render(e);
                    var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
                    Directory.CreateDirectory(dir);
                    using var fs = File.Create(Path.Combine(dir, name)); enc.Save(fs);
                }
                // the comb with a tooltip beside it (a ToolTip cannot be drawn outside its popup: its text in the theme's colours)
                void Draw(PipeModel m, double width, string name, string? tip = null)
                {
                    PipelineView.Show(m, "Skyrim Sewers 4", _ => null);
                    var row = new StackPanel { Orientation = Orientation.Horizontal };
                    row.Children.Add(new Border { Width = width, Child = el0, Padding = new Thickness(8, 0, 8, 12) });
                    if (tip is not null)
                        row.Children.Add(new Border { Background = Theme.Brush("#2D2D30"), BorderBrush = Theme.Brush("#55555C"), BorderThickness = new Thickness(1), Padding = new Thickness(6, 3, 6, 3),
                            MaxWidth = 360, Margin = new Thickness(8, 40, 8, 0), VerticalAlignment = VerticalAlignment.Top,
                            Child = new TextBlock { Text = tip, TextWrapping = TextWrapping.Wrap, Foreground = Theme.Brush(Theme.Text) } });
                    var host = new Border { Background = Theme.Brush(Theme.Back), Child = row };
                    // twice: a result that moves under its name (correction A1) grows its row after the first pass
                    for (int pass = 0; pass < 2; pass++) { host.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); host.Arrange(new Rect(host.DesiredSize)); host.UpdateLayout(); }
                    if (m.Phase == "done") cut[name] = PipelineView.CutResults();
                    Png(host, name);
                    ((Border)row.Children[0]).Child = null;
                }
                string? SwitchTip(string id) => Find<System.Windows.Controls.Primitives.ToggleButton>(el0)
                    .FirstOrDefault(t => System.Windows.Automation.AutomationProperties.GetName(t) == "run " + ScanPipeline.ShortName(id))?.ToolTip as string;
                PipelineView.Show(ScanPipeline.Ready(offPlan), "Skyrim Sewers 4", _ => null);
                offTip = SwitchTip(held);
                Draw(ScanPipeline.Ready(offPlan), 560, "item-33-toggles-off.png", offTip);
                PipelineView.Show(ready, "Skyrim Sewers 4", _ => null);
                idle = PipelineView.SpineState();
                switchTip = SwitchTip(held); tubeTip = PipelineView.TipOf(held);
                heldName = (Blocks(el0).FirstOrDefault(b => b.Text == ScanPipeline.ShortName(held))?.Foreground as SolidColorBrush)?.Color;
                Draw(ready, 560, "item-33-toggles-on.png", switchTip);
                Draw(ready, 560, "item-36-comb-before-scan.png");
                PipelineView.Show(mid, "Skyrim Sewers 4", _ => null);
                during = PipelineView.SpineState();
                Draw(mid, 560, "item-36-comb-mid-scan-group.png", PipelineView.GroupTip);
                Draw(mid, 340, "item-36-comb-narrow.png");
                // round 2: the held-back labels beside their switches, before a scan and on a finished page, at the default
                // width and the narrowest; the finished page with its bar's "Finished in" tooltip (item 43)
                var ran = new PipeRun("done", 95);
                var fin = ScanPipeline.Ready(offPlan) with { Phase = "done", PrepPart = 4, CollectState = "done", Current = null, Seconds = 812, Checks = ScanPipeline.Ready(offPlan).Checks.Select(c =>
                    c.Bypass is not null ? c : c with { State = "done", Without = ran, With = new PipeRun("done", 1384), Result = "nothing found" }).ToList() };
                // the result words Piranha found cut on the finished page (correction A1): a count to review, a long one, and
                // "could judge nothing", beside long names
                fin = fin with { Checks = fin.Checks.Select(c => c.Id switch
                {
                    "state.conditional-geometry" => c with { Found = 1 },
                    "geometry.route-cut" => c with { Found = 403 },
                    "records.contested-fields" => c with { Result = "could judge nothing" },
                    _ => c,
                }).ToList() };
                fin = fin with { Done = fin.Planned };
                foreach (var width in new[] { 560, 420, 340 })   // the mock-up's width, the app's default panel (Shell: 420), the narrowest
                {
                    Draw(ScanPipeline.Ready(offPlan), width, $"round2-heldback-ready-{width}.png");
                    Draw(fin, width, $"round2-heldback-finished-{width}.png", width == 560 ? ScanPipeline.FinishedTip(fin.Checks.First(c => c.Bypass is null)) : null);
                }
            }
            catch (Exception ex) { failed = ex; }
            finally { if (owner is not null && at >= 0) owner.Children.Insert(at, el0); }
        });
        Assert.True(failed is null, "the comb did not draw: " + failed);
        // no result word is cut on a finished page, at the mock-up's width, the app's default or the narrowest (correction A1)
        Assert.Equal(3, cut.Count);
        Assert.All(cut, kv => Assert.True(kv.Value.Count == 0, $"{kv.Key}: cut {string.Join("; ", kv.Value)}"));
        Assert.Equal((Color)ColorConverter.ConvertFromString(Theme.HeldBack), heldName);           // its name in orange
        Assert.StartsWith("Not validated: held back until", offTip);
        Assert.Contains("it is off again when SkyWright starts", switchTip);
        Assert.Contains("Not validated: held back until", tubeTip);
        Assert.True(idle.Parts > 0 && idle.Lit == 0, $"before a scan no part of the spine is lit ({idle})");
        Assert.True(during.Lit > idle.Lit, $"mid-scan the parts reached are lit ({during})");
    }

    static IEnumerable<T> Find<T>(DependencyObject d) where T : DependencyObject
    {
        if (d is T t) yield return t;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            foreach (var x in Find<T>(VisualTreeHelper.GetChild(d, i))) yield return x;
    }

    static IEnumerable<TextBlock> Blocks(DependencyObject d)
    {
        if (d is TextBlock t) yield return t;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            foreach (var s in Blocks(VisualTreeHelper.GetChild(d, i))) yield return s;
    }

    static IEnumerable<string> Texts(DependencyObject d)
    {
        // a tube's status row draws its words and its clock side by side (round 3, point 9): read as the one line it shows
        if (d is Grid { Name: PipelineView.StatusRowName } row)
        {
            var line = string.Concat(row.Children.OfType<TextBlock>().Select(b => b.Text));
            if (line.Length > 0) yield return line;
            yield break;
        }
        if (d is TextBlock t && t.Text.Length > 0) yield return t.Text;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            foreach (var s in Texts(VisualTreeHelper.GetChild(d, i))) yield return s;
    }
}
