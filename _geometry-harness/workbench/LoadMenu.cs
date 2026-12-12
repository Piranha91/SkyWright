using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Workbench;

/// <summary>The Load choices, the one way into the window: the Start tab lists them as buttons, and the Load button on
/// the top bar opens the same list from any tab. Each choice ends in <see cref="OpenBar.Open"/> (the readers decide what
/// a path is); an MO2 profile also opens in the Start tab's mod list, so the mods can be checked.</summary>
internal static class LoadMenu
{
    internal sealed record Choice(string Label, string Tip, Action Act, bool Secondary = false);

    /// <summary>The choices, in the order shown.</summary>
    internal static IReadOnlyList<Choice> Choices { get; } = new Choice[]
    {
        new("MO2 profile", "Choose the profile whose mods you want to check or explore.", Mo2Profile),
        new("Game Data folder", "Open Skyrim’s installed Data folder. When launched through MO2, SkyWright sees the files in that profile.", CurrentDataFolder),
        new("Previous results", "Open results from an earlier scan or evaluation.", PreviousResults),
        new("Clash list", "Open a .clashes.json file to review its listed objects.", ClashListFile, Secondary: true),
        new("Browse for a folder…", "Choose a game, profile, or results folder.", OtherFolder, Secondary: true),
    };

    static void Say(string s) { Shell.SetBanner(s); LauncherView.Say(s); }

    static void Try(Func<string> act)
    {
        try { Say(act()); }
        catch (InvalidOperationException ex) { Say(ex.Message); }
    }

    static void CurrentDataFolder()
    {
        if (DataFolderOrder.CurrentGame() is { } game) { Try(() => OpenBar.Open(game)); return; }
        var d = new Microsoft.Win32.OpenFolderDialog { Title = "Choose your Skyrim installation or Data folder" };
        if (d.ShowDialog() != true) return;
        Try(() => OpenBar.Open(d.FolderName));
    }

    internal static void Mo2Profile()
    {
        string? profiles = null;
        try
        {
            if (Shell.Launcher.Instance is { } instance)
                profiles = SkyWright.Core.Mo2Instance.Folders(instance).ProfilesDir;
        }
        catch (Exception ex) { SkyWright.Core.MemoryFailure.ThrowIfOutOfMemory(ex); Say(ex.Message); return; }
        var d = new Microsoft.Win32.OpenFolderDialog { Title = "Choose an MO2 profile folder or an instance to open its selected profile",
                                                       InitialDirectory = Directory.Exists(profiles) ? profiles : null };
        if (d.ShowDialog() == true) _ = OpenAsync(d.FolderName);
    }

    internal static void PreviousResults()
    {
        var d = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder containing a saved scan or patch evaluation" };
        if (d.ShowDialog() == true) _ = OpenAsync(d.FolderName);
    }

    static void ClashListFile()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Title = "Choose a clash list", Filter = $"Clash lists (*{ClashList.Suffix})|*{ClashList.Suffix}|All files (*.*)|*.*", CheckFileExists = true };
        if (d.ShowDialog() == true) _ = OpenAsync(d.FileName);
    }

    static void OtherFolder()
    {
        var d = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a game, profile, or results folder" };
        if (d.ShowDialog() == true) _ = OpenAsync(d.FolderName);
    }

    /// <summary>Open a path as the Load choices do: a profile goes to the Start tab's mod list as well as to its world.</summary>
    internal static async Task OpenAsync(string path)
    {
        if (ProfileReader.Parse(path, Shell.Launcher.Instance) is { } p)
        {
            try { Say(await Shell.Launcher.OpenProfileAsync("free", p.Instance, p.Profile, null)); LauncherView.Fill(); }
            catch (InvalidOperationException ex) { Say(ex.Message); return; }
        }
        Try(() => OpenBar.Open(path));
    }

    /// <summary>A choice as a button of the given width.</summary>
    internal static Button Button(Choice c, double width, Action? after = null)
    {
        var b = new Button { Content = c.Label, ToolTip = c.Tip, Width = width, HorizontalAlignment = HorizontalAlignment.Left, HorizontalContentAlignment = HorizontalAlignment.Left,
                             Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 0, 6) };
        AutomationPropertiesName(b, c.Label);
        b.Click += (_, _) => { after?.Invoke(); c.Act(); };
        return b;
    }

    static void AutomationPropertiesName(UIElement e, string name) => System.Windows.Automation.AutomationProperties.SetName(e, name);

    /// <summary>The top bar's Load button: the same choices and the recent list, in a drop-down.</summary>
    internal static UIElement TopButton()
    {
        var open = new Button { Content = "Load \u25BE", Margin = new Thickness(4, 2, 4, 2), FontWeight = FontWeights.SemiBold };
        AutomationPropertiesName(open, "Load");
        var menu = new ContextMenu { PlacementTarget = open, Placement = PlacementMode.Bottom };
        open.ContextMenu = menu;
        foreach (var choice in Choices)
        {
            var item = new MenuItem { Header = choice.Label, ToolTip = choice.Tip };
            item.Click += (_, _) => choice.Act();
            menu.Items.Add(item);
        }
        var recent = new MenuItem { Header = "Recent" };
        menu.Items.Add(recent);
        menu.Opened += (_, _) =>
        {
            recent.Items.Clear();
            foreach (var path in OpenBar.ReadRecent(OpenBar.RecentPath).Take(6))
            {
                var item = new MenuItem { Header = RecentFace(path), ToolTip = path };
                item.Click += async (_, _) => await OpenAsync(path);
                recent.Items.Add(item);
            }
            recent.Visibility = recent.HasItems ? Visibility.Visible : Visibility.Collapsed;
        };
        open.Click += (_, _) => menu.IsOpen = true;
        return open;
    }

    /// <summary>A recent path as a button: its last folder name, under it what the scan reported when its folder records
    /// it (items 61 (a) and 49), the full path in the tooltip.</summary>
    static TextBlock RecentFace(string path)
    {
        var name = Path.GetFileName(path.TrimEnd('\\', '/'));
        var face = new TextBlock { TextWrapping = TextWrapping.Wrap };
        face.Inlines.Add(new System.Windows.Documents.Run(name.Length > 0 ? name : path));
        if (ReportChoice.Of(path) is { } chosen)
        {
            face.Inlines.Add(new System.Windows.Documents.LineBreak());
            face.Inlines.Add(new System.Windows.Documents.Run(ReportChoice.Words(chosen)) { FontSize = 11, Foreground = Theme.Brush(Theme.Dim) });
        }
        return face;
    }

    internal static Button RecentButton(string path, double width, Action? after = null)
    {
        var b = new Button { Content = RecentFace(path), ToolTip = path, Width = width,
                             HorizontalAlignment = HorizontalAlignment.Left, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 0, 4) };
        b.Click += (_, _) => { after?.Invoke(); _ = OpenAsync(path); };
        return b;
    }
}
