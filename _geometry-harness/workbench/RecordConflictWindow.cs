using System.Windows;
using System.Windows.Controls;
using Mutagen.Bethesda.Plugins;
using SkyWright.Core;

namespace Workbench;

/// <summary>The record conflict view in a window of its own over the workbench, for one parent record and the patch it is
/// planned for. Every choice is handed to the write as it is made (<see cref="ParentChoices"/>, per load order and record);
/// closing keeps them.</summary>
internal static class RecordConflictWindow
{
    /// <summary>Open the view for <paramref name="record"/> planned in the patch at <paramref name="destinationPath"/> (a new
    /// patch when no file is there; the patch's own copy when it already holds the record). The plan is read off the window's
    /// thread; a refusal is said in the banner. <paramref name="closed"/> runs on the window's thread when it closes.</summary>
    internal static async Task OpenAsync(WriteTarget target, FormKey record, string destinationPath, Action? closed = null)
    {
        RecordConflictState state;
        try
        {
            state = await Task.Run(() =>
            {
                var source = new CoreParentRecordSource(ParentResolvers.For(target), record, destinationPath);
                return new RecordConflictState(source, ParentChoices.Of(target, record));
            });
        }
        catch (Exception ex)
        {
            // any read the core could not make (an unreadable patch file included) is said, never swallowed
            MemoryFailure.ThrowIfOutOfMemory(ex);
            var why = (ex is AggregateException ae ? ae.GetBaseException() : ex).Message;
            Shell.SetBanner($"The record view for {FormIdToken.Of(record)} could not open: {why}");
            WorkbenchHost.Say($"record view refused for {FormIdToken.Of(record)} in {destinationPath}: {why}");
            return;
        }
        // earlier choices the core no longer accepts were dropped on opening: the write no longer sends them either
        if (state.Dropped is not null) ParentChoices.Offer(target, record, state.Takes);
        Show(state, target, closed);
    }

    /// <summary>The window for a state already planned (also what a test or a capture opens).</summary>
    internal static Window Show(RecordConflictState state, WriteTarget target, Action? closed = null)
    {
        var view = new RecordConflictView(state);
        state.Changed += () => ParentChoices.Offer(target, state.Plan.Record, state.Takes);
        var close = new Button { Content = "Close", Padding = new Thickness(14, 3, 14, 3), Margin = new Thickness(0, 0, 12, 10), HorizontalAlignment = HorizontalAlignment.Right,
                                 ToolTip = "your choices are kept for the write; Undo in the patch column takes one back" };
        var root = new DockPanel();
        DockPanel.SetDock(close, Dock.Bottom);
        root.Children.Add(close);
        root.Children.Add(view.Root);
        var w = new Window
        {
            Title = $"Record conflicts — {state.Title} — {state.Destination}", Width = 1240, Height = 760, Content = root,
            Background = Theme.Brush(Theme.Back), Owner = Shell.Window, WindowStartupLocation = Shell.Window is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        close.Click += (_, _) => w.Close();
        w.Closed += (_, _) => { view.Detach(); closed?.Invoke(); };
        w.Show();
        return w;
    }
}
