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
        "before writing into a mod's own plugin, save a copy of it in MO2's overwrite folder under SkyWright Backups",
        on => EditingSettings.Set(autoBackups: on));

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
