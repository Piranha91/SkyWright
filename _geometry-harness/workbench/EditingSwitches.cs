using System.Windows;
using System.Windows.Controls;

namespace Workbench;

/// <summary>The Settings tab's two switches over <see cref="EditingSettings"/>: Allow editing and Auto backups.
/// Each is a check box saved when clicked; a save that fails is said under it in one sentence.</summary>
internal static class EditingSwitches
{
    /// <summary>The Allow editing switch (off by default).</summary>
    internal static UIElement AllowEditing() => Make("Allow editing", EditingSettings.Current.AllowEditing,
        "Allow changes to an existing mod plugin. Skyrim’s own plugins are protected.",
        on => EditingSettings.Set(allowEditing: on), EditingSettings.TakeNote());

    /// <summary>The Auto backups switch (on by default).</summary>
    internal static UIElement AutoBackups() => Make("Auto backups", EditingSettings.Current.AutoBackups,
        "Keep a backup before changing an existing plugin. SkyWright keeps these copies until you remove them.",
        on => EditingSettings.Set(autoBackups: on));

    internal static UIElement NudgeCount()
    {
        var note = PathBox.Note();
        var count = new ComboBox { ItemsSource = Enumerable.Range(1, Candidates.Max), SelectedItem = EditingSettings.Current.GhostCount,
            MinWidth = 68, ToolTip = "How many suggested positions to show for a single Nudge. The default is three." };
        count.SelectionChanged += (_, _) =>
        {
            if (count.SelectedItem is not int value) return;
            note.Text = EditingSettings.Store.Set(null, null, ghostCount: value) ?? "";
            note.Visibility = note.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        row.Children.Add(new TextBlock { Text = "Nudge suggestions", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        row.Children.Add(count);
        var panel = new StackPanel();
        panel.Children.Add(row); panel.Children.Add(note);
        return panel;
    }

    internal const string DefaultFolderText = "the instance's own SkyWright Backups folder";

    /// <summary>The Backup folder row: where backups (and the record of a write under way) go, the instance's own
    /// <c>SkyWright Backups</c> folder by default. The box checks the folder (<see cref="ExistingPlugin.BackupFolderRefusal"/>,
    /// against the instance <paramref name="instance"/> names when it is known) on Enter and on leaving the box, and says what
    /// it did under the row; Default goes back to the instance's own folder.</summary>
    internal static UIElement BackupFolder(Func<string?> instance)
    {
        var box = new TextBox { Text = EditingSettings.Current.BackupFolder ?? "", MinWidth = 60, Margin = new Thickness(4, 0, 4, 0),
                                ToolTip = "Leave blank to use " + DefaultFolderText };
        var note = PathBox.Note();
        var reset = new Button { Content = "Use default", Margin = new Thickness(2, 0, 2, 0), Padding = new Thickness(8, 1, 8, 1),
                                 ToolTip = "keep backups in " + DefaultFolderText };
        // item 41: applied on Enter and on leaving the box (no Set button), the result said under it
        // Choose's sentence is a refusal, or (set, not checked against the instance's folders) the success said with its caveat
        string Apply(string text) => Choose(text, instance()) is not { } said ? Taken(text)
            : said.StartsWith("The backup folder is set", StringComparison.Ordinal) ? said : throw new InvalidOperationException(said);
        PathBox.Wire(box, note, () => EditingSettings.Current.BackupFolder ?? "", Apply);
        reset.Click += (_, _) => { box.Text = ""; PathBox.Apply("", note, Apply); };
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        var label = new TextBlock { Text = "Backup folder", VerticalAlignment = VerticalAlignment.Center, MinWidth = 90 };
        DockPanel.SetDock(label, Dock.Left); DockPanel.SetDock(reset, Dock.Right);
        row.Children.Add(label); row.Children.Add(reset); row.Children.Add(box);
        var panel = new StackPanel();
        panel.Children.Add(row); panel.Children.Add(note);
        return panel;
    }

    /// <summary>What the Backup folder box says once a folder is taken.</summary>
    static string Taken(string text) => text.Trim().Length == 0 ? "Backups go to " + DefaultFolderText + "." : $"Backups go to {text.Trim()}.";

    /// <summary>Set the backup folder to <paramref name="text"/> ("" for the instance's own), checked first against the
    /// instance's MO2 folders and the game's Data folder when <paramref name="instance"/> is known: the sentence refusing it
    /// or saying the save failed; when the instance's folders could not be read, the folder is set and the sentence says it
    /// was not checked against them (every write checks it again); else null.</summary>
    internal static string? Choose(string text, string? instance)
    {
        var folder = text.Trim();
        var (no, notChecked) = folder.Length > 0 ? Check(folder, instance) : (null, null);
        if (no is not null) return no;
        if (EditingSettings.Set(backupFolder: folder) is { } unsaved) return char.ToUpperInvariant(unsaved[0]) + unsaved[1..];
        return notChecked is null ? null
            : $"The backup folder is set to {folder}. SkyWright will check it before writing because {notChecked}.";
    }

    /// <summary>The row's check of <paramref name="folder"/>: the refusal (<see cref="ExistingPlugin.BackupFolderRefusal"/>
    /// against MO2's folders and the game's Data folder of <paramref name="instance"/>), and what of the instance could not
    /// be read to check against (never silently skipped).</summary>
    internal static (string? Refusal, string? NotChecked) Check(string folder, string? instance)
    {
        SkyWright.Core.Mo2FolderPaths? mo2 = null;
        string? data = null, notChecked = null;
        if (!string.IsNullOrWhiteSpace(instance))
        {
            try { mo2 = SkyWright.Core.Mo2Instance.Folders(instance); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { notChecked = $"MO2's folders of {instance} could not be read ({(e.InnerException ?? e).Message.Trim().TrimEnd('.')})"; }
            var (ok, paths, problems) = SkyWright.Core.Mo2Instance.Validate(instance);
            if (ok && paths!.DataDir is { Length: > 0 } d) data = d;
            else notChecked ??= $"the game's Data folder could not be found from {instance} ({string.Join("; ", problems).Trim().TrimEnd('.')})";
        }
        return (ExistingPlugin.BackupFolderRefusal(folder, mo2, data), notChecked);
    }

    /// <summary>One switch; <paramref name="unread"/> is the sentence saying the settings file could not be read, shown under
    /// it until the switch is clicked.</summary>
    static UIElement Make(string label, bool on, string tip, Func<bool, string?> save, string? unread = null)
    {
        var box = new CheckBox { Content = label, IsChecked = on, ToolTip = tip, Margin = new Thickness(0, 6, 0, 0) };
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = unread is null ? Visibility.Collapsed : Visibility.Visible, Margin = new Thickness(20, 2, 0, 0),
                                   Text = unread is null ? "" : char.ToUpperInvariant(unread[0]) + unread[1..] };
        box.Click += (_, _) =>
        {
            var why = save(box.IsChecked == true);
            note.Text = why ?? "";
            note.Visibility = why is null ? Visibility.Collapsed : Visibility.Visible;
        };
        var panel = new StackPanel();
        panel.Children.Add(box); panel.Children.Add(note);
        return panel;
    }
}
