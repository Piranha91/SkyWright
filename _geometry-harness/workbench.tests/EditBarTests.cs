using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Mutagen.Bethesda.Plugins;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>P3: the Edits and Context lists keep a header and three rows each under the 3D view, whatever the key and the
/// status line take; measured on the drawn bar with the app's own styles.</summary>
[Trait("tier", "unit")]
[Collection("Shell")]
public sealed class EditBarTests
{
    const double ViewWidth = 960;   // the 3D view's column at the default 1440 px window

    /// <summary>The bar as RunWindow docks it: layer toggles, edit tools, the key and status,
    /// the lists last; each row a block of a known height.</summary>
    static (EditBar Bar, Border Tools, ScrollViewer Edits, ScrollViewer Context) Bar(double key, double status)
    {
        var bar = new EditBar();
        Border Block(double h) => new() { Height = h, Background = Brushes.DimGray };
        var top = Block(30); DockPanel.SetDock(top, Dock.Top);
        var tools = Block(64); DockPanel.SetDock(tools, Dock.Top);
        var keyRow = Block(key); DockPanel.SetDock(keyRow, Dock.Top);
        var statusRow = Block(status); DockPanel.SetDock(statusRow, Dock.Top);
        bar.Children.Add(top); bar.Children.Add(tools); bar.Children.Add(keyRow); bar.Children.Add(statusRow);
        // the lists as PendingPanel and ContextPanel make them: an expander over a scroller over rows; three edits rows,
        // each a line with its Revert button, and three context lines
        ScrollViewer List(Func<int, UIElement> row)
        {
            var rows = new StackPanel();
            for (int i = 0; i < 3; i++) rows.Children.Add(row(i));
            return new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }
        var edits = List(i =>
        {
            var line = new DockPanel { Margin = new Thickness(4, 1, 4, 1) };
            var revert = new Button { Content = "Revert", Margin = new Thickness(2) }; DockPanel.SetDock(revert, Dock.Right);
            line.Children.Add(revert); line.Children.Add(new TextBlock { Text = $"staged: 0{i}AB48:SurWR.esp moved 12 units east", VerticalAlignment = VerticalAlignment.Center });
            return line;
        });
        var context = List(i => new TextBlock { Text = $"rests on it: object {i}", Margin = new Thickness(6, 0, 6, 0) });
        var lists = new Grid();
        lists.ColumnDefinitions.Add(new ColumnDefinition()); lists.ColumnDefinitions.Add(new ColumnDefinition());
        var e = new Expander { Header = "Edits", IsExpanded = true, Content = edits };
        var c = new Expander { Header = "Context: what follows a move and what stays", IsExpanded = true, Content = context };
        Grid.SetColumn(c, 1);
        lists.Children.Add(e); lists.Children.Add(c);
        bar.Lists = lists;
        return (bar, tools, edits, context);
    }

    static Border Draw(EditBar bar, string? png = null)
    {
        var host = new Border { Background = Theme.Brush("#1E1F22"), Width = ViewWidth, Child = bar };
        host.Resources.MergedDictionaries.Add(Theme.Copy());   // the app's own styles, as the window draws it
        host.Measure(new Size(ViewWidth, double.PositiveInfinity)); host.Arrange(new Rect(host.DesiredSize)); host.UpdateLayout();
        if (png is not null && Environment.GetEnvironmentVariable("WB_RENDER_DIR") is { Length: > 0 } dir)
        {
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(host.ActualWidth), (int)Math.Ceiling(host.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bmp.Render(host);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
            using var f = File.Create(Path.Combine(dir, png)); enc.Save(f);
        }
        return host;
    }

    [Fact]
    public void A_three_line_key_and_a_four_line_status_still_leave_both_lists_three_rows()
    {
        ShellCollection.Ui.Value.Invoke(() =>
        {
            // the C15 pictures' bar: key 3 lines (60 px), status 4 lines (72 px); the rows take 30 + 64 + 60 + 72 = 226
            var (bar, tools, edits, context) = Bar(key: 60, status: 72);
            Draw(bar, "P3-long-key-and-status.png");
            Assert.Equal(226 + EditBar.ListsMinHeight, bar.ActualHeight, 3);                     // the bar grows past 270 by what the lists need
            Assert.Equal(EditBar.ListsMinHeight, ((FrameworkElement)bar.Lists!).ActualHeight, 3);
            foreach (var list in new[] { edits, context })
                Assert.True(list.ViewportHeight >= list.ExtentHeight - 0.5, $"a list shows {list.ViewportHeight:0.#} px of its three rows' {list.ExtentHeight:0.#} px");
            // The commands remain immediately after the overlays even when the status wraps.
            Assert.Equal(30, tools.TranslatePoint(new Point(0, 0), bar).Y, 3);
        });
    }

    [Fact]
    public void A_short_key_and_status_keep_the_bar_at_270_and_give_the_lists_the_rest()
    {
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var (bar, tools, _, _) = Bar(key: 20, status: 20);                // the rows take 30 + 64 + 20 + 20 = 134
            Draw(bar, "P3-short-key-and-status.png");
            Assert.Equal(270, bar.ActualHeight, 3);
            Assert.Equal(136, ((FrameworkElement)bar.Lists!).ActualHeight, 3);
            Assert.Equal(30, tools.TranslatePoint(new Point(0, 0), bar).Y, 3);
        });
    }

    /// <summary>P9: the key showed 66 px of about 18 px lines, 3.67 lines, the fourth cut in half. Its viewport is whole lines.</summary>
    [Fact]
    public void The_key_shows_whole_lines_only()
    {
        Assert.Equal(4, WorkbenchHost.KeyLines);
        Assert.Equal(72, WorkbenchHost.KeyViewport(18));
        Assert.Equal(76, WorkbenchHost.KeyViewport(18.4));   // a part line rounds up: never a cut line
        Assert.Equal(0, WorkbenchHost.KeyViewport(19) % 19);
    }

    /// <summary>P12: the status said "2 staged edit(s)" over one row of the Edits list: two gestures on one object. It says both.</summary>
    [Fact]
    public void The_status_counts_staged_edits_and_the_objects_they_are_on()
    {
        Assert.Equal("no staged edits", WorkbenchHost.StagedWords(0, 0));
        Assert.Equal("1 staged edit on 1 object", WorkbenchHost.StagedWords(1, 1));
        Assert.Equal("2 staged edits on 1 object", WorkbenchHost.StagedWords(2, 1));
        Assert.Equal("3 staged edits on 2 objects", WorkbenchHost.StagedWords(3, 2));
    }

    /// <summary>P15: the Context panel's placeholder said "reference"; the app's word is "object".</summary>
    [Fact]
    public void The_context_placeholder_says_object()
        => Assert.Equal("Select an object to see nearby doors, linked records and objects resting on it.", WorkbenchHost.ContextPlaceholder);

    [Fact]
    public void Write_and_preview_explain_the_current_blocker_and_clear_it_when_ready()
    {
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var preview = new Button();
            var write = new Button();
            var key = FormKey.Factory("000800:Example.esp");
            var session = new EditSession([DisableTests.Drawn(key, new(0, 0, 0), new(0, 0, 0), 1f)]);
            var root = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            var target = new WriteTarget(Path.Combine(root, "MO2"), "Test", Path.Combine(root, "Data"), Path.Combine(root, "Patches"));
            void Refresh(WriteTarget source, int open = 0, string? plugin = null) =>
                WorkbenchHost.RefreshWriteButtons(preview, write, session, source, true, plugin, open);

            Refresh(target);
            Assert.False(write.IsEnabled);
            Assert.False(preview.IsEnabled);
            Assert.Equal("Stage an edit first.", write.ToolTip);
            var pose = session.Current(key) with { Position = new(8, 0, 0) };
            session.Stage(key, pose, NudgeRule.QuickChosen);
            Refresh(target with { Output = null });
            Assert.False(preview.IsEnabled);
            Assert.False(write.IsEnabled);
            Assert.Equal("Choose a Patch output folder in Settings.", preview.ToolTip);
            Assert.Equal(preview.ToolTip, write.ToolTip);
            Assert.True(ToolTipService.GetShowOnDisabled(preview));

            Refresh(target);
            Assert.True(preview.IsEnabled);
            Assert.False(write.IsEnabled);
            Assert.Contains(key.ToString(), Assert.IsType<string>(write.ToolTip));
            Assert.Contains("Nudge", (string)write.ToolTip);
            session.Undo();
            session.Stage(key, pose);
            Refresh(target, open: 2);
            Assert.True(preview.IsEnabled);
            Assert.False(write.IsEnabled);
            Assert.True(ToolTipService.GetShowOnDisabled(write));
            Assert.Equal("Choose the remaining values in Parent records before writing.", write.ToolTip);
            Refresh(target, open: 2, plugin: "Example.esp");
            Assert.True(write.IsEnabled);
            Assert.Null(write.ToolTip);

            Refresh(target with { WriteRefusal = "Load order unavailable." });
            Assert.False(write.IsEnabled);
            Assert.Equal("Load order unavailable.", write.ToolTip);
            Refresh(target);
            Assert.True(write.IsEnabled);
            Assert.True(preview.IsEnabled);
            Assert.Null(write.ToolTip);
            Assert.Equal("Check what would be written to the selected destination.", preview.ToolTip);
        });
    }

    [Fact]
    public void Restoring_a_plugin_names_every_affected_object_and_defaults_to_cancel()
    {
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var a = FormKey.Factory("000800:Example.esp");
            var b = FormKey.Factory("000801:Example.esp");
            var write = new PluginEditWrite("Example.esp", "Example.esp", "Example.bak", "before", "after",
                new DateTime(2026, 1, 2, 12, 0, 0), [a, b]);
            var dialog = WorkbenchHost.RestorePluginDialog(write, key => key == a ? "Barrel" : key.ToString());
            try
            {
                var content = Assert.IsType<StackPanel>(dialog.Content);
                var summary = content.Children.OfType<TextBlock>().Single().Text;
                Assert.Contains("Replace Example.esp", summary);
                Assert.Contains("2 objects", summary);
                var references = content.Children.OfType<ListBox>().Single().Items.Cast<string>().ToArray();
                Assert.Equal(new[] { $"Barrel ({a})", b.ToString() }, references);
                var buttons = content.Children.OfType<WrapPanel>().Single().Children.OfType<Button>().ToList();
                var cancel = Assert.Single(buttons, button => button.IsDefault);
                Assert.True(cancel.IsCancel);
                Assert.Equal("Cancel", cancel.Content);
                Assert.Contains(buttons, button => Equals(button.Content, "Restore backup") && !button.IsDefault);
            }
            finally { dialog.Close(); }
        });
    }
}
