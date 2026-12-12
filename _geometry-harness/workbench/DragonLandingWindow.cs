using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using SkyWright.Engine;

namespace Workbench;

/// <summary>Report-only dragon catalog. Its scan is a separate, contained program and its
/// saved report is historical evidence, never permission to write a patch.</summary>
internal sealed class DragonLandingWindow : Window
{
    static DragonLandingWindow? _open;
    readonly Launcher _launcher;
    readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 8) };
    readonly TextBox _details = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 120, Height = 180 };
    readonly DataGrid _sites = Table(), _dragons = Table();
    readonly Button _scan = new() { Content = "Read profile load order", Margin = new(0, 0, 8, 0) };
    readonly Button _load = new() { Content = "Open saved report", Margin = new(0, 0, 8, 0) };
    readonly Button _stop = new() { Content = "Stop", IsEnabled = false };
    CancellationTokenSource? _cancel;
    Task? _running;
    DragonLandingReport? _report;

    internal static void Open(Launcher launcher)
    {
        if (_open is not null) { _open.Activate(); return; }
        _open = new(launcher);
        _open.Closed += (_, _) => _open = null;
        _open.Show();
    }

    internal DragonLandingWindow(Launcher launcher)
    {
        _launcher = launcher;
        Title = "Dragon landing spots — SkyWright"; Width = 1100; Height = 760; MinWidth = 650; MinHeight = 450;
        Background = Theme.Brush(Theme.Back); Foreground = Theme.Brush(Theme.Text);
        var panel = new DockPanel { Margin = new(16) };
        var toolbar = new WrapPanel(); toolbar.Children.Add(_scan); toolbar.Children.Add(_load); toolbar.Children.Add(_stop);
        DockPanel.SetDock(toolbar, Dock.Top); panel.Children.Add(toolbar);
        DockPanel.SetDock(_status, Dock.Top); panel.Children.Add(_status);
        DockPanel.SetDock(_details, Dock.Bottom); panel.Children.Add(_details);
        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = "Landing spots", Content = _sites });
        tabs.Items.Add(new TabItem { Header = "Dragons", Content = _dragons });
        panel.Children.Add(tabs); Content = panel;
        Column(_sites, "Spot", "Reference"); Column(_sites, "Kind", "Kind"); Column(_sites, "Plugin", "Plugin");
        Column(_sites, "Cell", "CellName"); Column(_sites, "Availability", "Availability");
        Column(_dragons, "Dragon", "Name"); Column(_dragons, "Plugin", "Plugin"); Column(_dragons, "Race", "RaceName");
        Column(_dragons, "Height multiplier", "NominalScale");
        _status.Text = "Read the enabled load order of the selected MO2 profile, or open a saved report. Landing fit is not yet measured. No patch is written.";
        _details.Text = SkyWright.Core.DragonLandingEditPolicy.MoveRefusal + "\n" + SkyWright.Core.DragonLandingEditPolicy.RestrictRefusal
            + "\n" + SkyWright.Core.DragonLandingEditPolicy.DisableRefusal;
        _scan.Click += async (_, _) => { _running = Scan(); await _running; };
        _stop.Click += (_, _) => _cancel?.Cancel();
        _load.Click += async (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Open a dragon landing report", Filter = "Dragon landing report|dragon-landings.json|JSON files|*.json" };
            if (dialog.ShowDialog(this) == true)
            {
                Busy(true); Clear();
                try { ShowReport(await Task.Run(() => DragonLandingReportIo.Read(dialog.FileName))); }
                catch (Exception ex) { _status.Text = "The report could not be opened: " + ex.Message; }
                finally { Busy(false); }
            }
        };
        _sites.SelectionChanged += (_, _) =>
        {
            if (_sites.SelectedItem is DragonSite site)
                _details.Text = $"{site.Kind}: {site.Reference}\nLanding fit: not measured for every dragon in this report.\n"
                    + $"Plugin history: {string.Join(" → ", site.Providers)}\nCell: {site.Cell}\nPosition: {site.Position}\n"
                    + $"Enable parent: {site.EnableParent ?? "none recorded"}\nLinked references: {string.Join(", ", site.LinkedReferences)}\n"
                    + $"Reference scripts: {string.Join(", ", site.Scripts)}\nBase scripts: {(site.BaseScripts is null ? "not read" : string.Join(", ", site.BaseScripts))}\n"
                    + string.Join("\n", site.Reasons)
                    + (_report?.WingRoof is { } w && w.Site == site.Reference ? "\n" + w.Summary + " " + w.Reason : "");
        };
        _dragons.SelectionChanged += (_, _) =>
        {
            if (_dragons.SelectedItem is SkyWright.Core.DragonType dragon)
                _details.Text = $"{dragon.Name}: {dragon.Actor}\nLanding fit: not measured at every spot in this report.\n"
                    + string.Join("\n", dragon.NotMeasuredReasons)
                    + $"\nSkeleton: {dragon.Skeleton ?? "not read"}\nBody model candidates: {string.Join(", ", dragon.BodyModels)}";
        };
        Closing += async (_, e) =>
        {
            if (_running is { IsCompleted: false } running)
            {
                e.Cancel = true; _cancel?.Cancel(); _status.Text = "Stopping the landing check before closing…";
                await running; Close();
            }
        };
    }

    static DataGrid Table()
    {
        var headers = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
        headers.Setters.Add(new Setter(BackgroundProperty, Theme.Brush(Theme.Panel)));
        headers.Setters.Add(new Setter(ForegroundProperty, Theme.Brush(Theme.Text)));
        headers.Setters.Add(new Setter(PaddingProperty, new Thickness(6)));
        return new() { IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false,
            SelectionMode = DataGridSelectionMode.Single, EnableRowVirtualization = true, Margin = new(0, 6, 0, 6),
            Background = Theme.Brush(Theme.Tile), Foreground = Theme.Brush(Theme.Text), RowBackground = Theme.Brush(Theme.Tile),
            AlternatingRowBackground = Theme.Brush(Theme.Panel), BorderBrush = Theme.Brush(Theme.Line),
            HorizontalGridLinesBrush = Theme.Brush(Theme.Line), VerticalGridLinesBrush = Theme.Brush(Theme.Line),
            ColumnHeaderStyle = headers, HeadersVisibility = DataGridHeadersVisibility.Column, RowHeight = 28, FontSize = 13 };
    }
    static void Column(DataGrid table, string title, string property) => table.Columns.Add(new DataGridTextColumn
        { Header = title, Binding = new Binding(property) { TargetNullValue = "not measured" }, Width = new DataGridLength(property == "Kind" ? 145 : 190), MinWidth = 100 });
    void Busy(bool busy) { _scan.IsEnabled = _load.IsEnabled = !busy; _stop.IsEnabled = busy && _cancel is not null; }
    void Clear() { _report = null; _sites.ItemsSource = _dragons.ItemsSource = null; _details.Clear(); }

    internal void ShowReport(DragonLandingReport report)
    {
        DragonLandingReportIo.Validate(report); _report = report;
        _sites.ItemsSource = report.Sites; _dragons.ItemsSource = report.Dragons;
        _status.Text = $"Saved load order: {report.Profile} in {report.Instance}, checked {report.Created.LocalDateTime:g}. "
            + $"{report.Sites.Count} landing spots; {report.Dragons.Count} dragon configurations. All {report.PairCount:N0} pairs: not measured. "
            + "This report does not recheck the current load order."
            + (report.WingRoof is { } w ? "\n" + w.Summary + " " + w.Reason : "");
        _details.Text = string.Join("\n", report.RequiredMeasurements.Select(r => r.Component + ": " + r.Reason))
            + "\n\n" + string.Join("\n", report.Limits);
    }

    async Task Scan()
    {
        var instance = _launcher.Instance; var profile = _launcher.Profile; var game = _launcher.Game;
        if (string.IsNullOrWhiteSpace(instance) || string.IsNullOrWhiteSpace(profile) || string.IsNullOrWhiteSpace(game))
        { _status.Text = "Choose a mod instance, profile and game on the Start page first."; return; }
        var folder = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a work folder for the landing report" };
        if (folder.ShowDialog(this) != true) return;
        string output = Path.Combine(folder.FolderName, "dragon-landings-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6]);
        _cancel = new(); Busy(true); Clear();
        _status.Text = $"Reading the enabled load order of profile {profile}. Results: {output}";
        try
        {
            var layout = SkyWright.Core.Mo2OutputLayout.Of(instance, profile, game);
            if (SkyWright.Core.OutputFolderPolicy.ReadOnlyWorkRefusal(output, layout) is { } refusal)
                throw new InvalidDataException(refusal);
            string exe = HarnessShared.CheckoutLayout.ProgramExe(_launcher.Engine.HarnessDir(), "dragonlandingprobe");
            Directory.CreateDirectory(output);
            var job = new ChildJob("dragon-landings", [exe, "--instance", instance, "--profile", profile, "--game", game,
                "--output", output, "--cache", Path.Combine(output, "cache")]);
            var runner = new ChildRunner("dragon-landings", output, null, null, _cancel.Token);
            var result = await Task.Run(() => runner.Run(job));
            if (result.Stopped is not null || result.ExitCode != 0)
                throw new InvalidDataException(result.Refused ?? $"The check {(result.Stopped is null ? "failed" : "stopped")}; see its log in {output}.");
            ShowReport(await Task.Run(() => DragonLandingReportIo.Read(Path.Combine(output, "dragon-landings.json"))));
        }
        catch (Exception ex) { _status.Text = "The landing check did not finish: " + ex.Message; }
        finally { _cancel.Dispose(); _cancel = null; Busy(false); }
    }
}
