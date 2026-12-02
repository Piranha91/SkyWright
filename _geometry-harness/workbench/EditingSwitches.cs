using System.Windows;
using System.Windows.Controls;

namespace Workbench;

/// <summary>The Start page's two Advanced switches over <see cref="EditingSettings"/>: Allow editing and Auto backups.
/// Each is a check box saved when clicked; a save that fails is said under it in one sentence.</summary>
internal static class EditingSwitches
{
    /// <summary>The Allow editing switch (off by default).</summary>
    internal static UIElement AllowEditing() => Make("Allow editing", EditingSettings.Current.AllowEditing,
        "let Write to write into a mod's own plugin instead of a new patch; the game's own files stay refused",
        on => EditingSettings.Set(allowEditing: on), EditingSettings.TakeNote());

    /// <summary>The Auto backups switch (on by default).</summary>
    internal static UIElement AutoBackups() => Make("Auto backups", EditingSettings.Current.AutoBackups,
        "before writing into a mod's own plugin, save a copy of it in the backup folder below; backups are never deleted by SkyWright",
        on => EditingSettings.Set(autoBackups: on));

    internal const string DefaultFolderText = "the instance's own SkyWright Backups folder";

    /// <summary>The Backup folder row: where backups (and the record of a write under way) go, the instance's own
    /// <c>SkyWright Backups</c> folder by default. Set checks the folder (<see cref="ExistingPlugin.BackupFolderRefusal"/>,
    /// against the instance <paramref name="instance"/> names when it is known) and says a refusal under the row; Default
    /// goes back to the instance's own folder.</summary>
    internal static UIElement BackupFolder(Func<string?> instance)
    {
        var box = new TextBox { Text = EditingSettings.Current.BackupFolder ?? "", MinWidth = 320, Margin = new Thickness(4, 0, 4, 0),
                                ToolTip = "where SkyWright keeps the backups of plugins it writes into; empty: " + DefaultFolderText };
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(20, 2, 0, 0) };
        void Say(string? s) { note.Text = s ?? ""; note.Visibility = s is null ? Visibility.Collapsed : Visibility.Visible; }
        var set = new Button { Content = "Set", Margin = new Thickness(2, 0, 2, 0), Padding = new Thickness(8, 1, 8, 1) };
        var reset = new Button { Content = "Default", Margin = new Thickness(2, 0, 2, 0), Padding = new Thickness(8, 1, 8, 1),
                                 ToolTip = "keep backups in " + DefaultFolderText };
        set.Click += (_, _) => Say(Choose(box.Text, instance()));
        reset.Click += (_, _) => { box.Text = ""; Say(Choose("", instance())); };
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        var label = new TextBlock { Text = "Backup folder", VerticalAlignment = VerticalAlignment.Center, MinWidth = 90 };
        DockPanel.SetDock(label, Dock.Left); DockPanel.SetDock(reset, Dock.Right); DockPanel.SetDock(set, Dock.Right);
        row.Children.Add(label); row.Children.Add(reset); row.Children.Add(set); row.Children.Add(box);
        var panel = new StackPanel();
        panel.Children.Add(row); panel.Children.Add(note);
        return panel;
    }

    /// <summary>Set the backup folder to <paramref name="text"/> ("" for the instance's own), checked first against the
    /// instance's MO2 folders when <paramref name="instance"/> is known: the sentence refusing it or saying the save failed,
    /// else null.</summary>
    internal static string? Choose(string text, string? instance)
    {
        var folder = text.Trim();
        if (folder.Length > 0)
        {
            SkyWright.Core.Mo2FolderPaths? mo2 = null;
            if (!string.IsNullOrWhiteSpace(instance)) try { mo2 = SkyWright.Core.Mo2Instance.Folders(instance); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException) { }
            if (ExistingPlugin.BackupFolderRefusal(folder, mo2, null) is { } no) return no;
        }
        return EditingSettings.Set(backupFolder: folder) is { } unsaved ? char.ToUpperInvariant(unsaved[0]) + unsaved[1..] : null;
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
