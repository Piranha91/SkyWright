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
    /// <summary>The open views (null while one is being planned). A writable view is keyed as the choices are, by load order
    /// and record, whatever patch it was opened for (the repair desk's and the write bar's routes to one record meet in one
    /// window), so two states whose choices would overwrite each other never exist. A read-only view takes no choice and is
    /// keyed by its patch too (each written patch's copy is its own). Used on the window's thread only.</summary>
    static readonly Dictionary<(WriteTarget Target, string? Destination, FormKey Record), Window?> Opened = new();

    static (WriteTarget, string?, FormKey) KeyOf(WriteTarget target, FormKey record, string destinationPath, bool readOnly) =>
        (target, readOnly ? Path.GetFullPath(destinationPath).ToUpperInvariant() : null, record);

    /// <summary>What puts a planned state on screen (<see cref="Show"/>; a test puts it in a window it does not show).</summary>
    internal static Func<RecordConflictState, WriteTarget, Action?, Window> Present { get; set; } = Show;

    /// <summary>Open the view for <paramref name="record"/> planned in the patch at <paramref name="destinationPath"/> (a new
    /// patch when no file is there; the patch's own copy when it already holds the record). The plan is read off the window's
    /// thread; a refusal is said in the banner. <paramref name="closed"/> runs on the window's thread when it closes. A record
    /// already open (or being opened) for that load order (writable) or that patch (read only) is brought forward instead of
    /// opened again.</summary>
    internal static async Task OpenAsync(WriteTarget target, FormKey record, string destinationPath, Action? closed = null, string? readOnlyWhy = null)
    {
        var key = KeyOf(target, record, destinationPath, readOnlyWhy is not null);
        if (Opened.TryGetValue(key, out var open))
        {
            if (open is not null)
            {
                if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
                open.Activate();
            }
            return;
        }
        Opened[key] = null;
        RecordConflictState state;
        try
        {
            state = await Task.Run(() =>
            {
                var source = new CoreParentRecordSource(ProfileViews.For(target), record, destinationPath);
                // a read-only view (a patch already written, a read-only scene) shows no choice: nothing would write it
                return new RecordConflictState(source, readOnlyWhy is null ? ParentChoices.Of(target, record) : null, readOnlyWhy);
            });
        }
        catch (Exception ex)
        {
            // any read the core could not make (an unreadable patch file included) is said, never swallowed
            MemoryFailure.ThrowIfOutOfMemory(ex);
            var why = (ex is AggregateException ae ? ae.GetBaseException() : ex).Message;
            Shell.SetBanner($"The record view for {FormIdToken.Of(record)} could not open: {why}");
            WorkbenchHost.Say($"record view refused for {FormIdToken.Of(record)} in {destinationPath}: {why}");
            Opened.Remove(key);
            return;
        }
        // earlier choices the core no longer accepts were dropped on opening: the write no longer sends them either
        if (state.Dropped is not null) ParentChoices.Offer(target, record, state.Takes);
        var w = Present(state, target, closed);
        Opened[key] = w;
        w.Closed += (_, _) => Opened.Remove(key);
    }

    /// <summary>The open window and view of <paramref name="record"/> (the writable one first, then a read-only one); null when none.</summary>
    internal static (Window Window, RecordConflictView View)? Find(FormKey record) =>
        Opened.Where(kv => kv.Key.Record == record && kv.Value is { Tag: RecordConflictView }).OrderBy(kv => kv.Key.Destination is null ? 0 : 1).Select(kv => ((Window, RecordConflictView)?)(kv.Value!, (RecordConflictView)kv.Value!.Tag)).FirstOrDefault();

    /// <summary>Every record view closes: the scene closed, and the choices they hold were for its load order.</summary>
    internal static void CloseAll()
    {
        foreach (var w in Opened.Values.OfType<Window>().ToList()) w.Close();
        Opened.Clear();
    }

    /// <summary>A writable view hands every change of its choices to the write (<see cref="ParentChoices"/>). A read-only
    /// view hands nothing: it holds no choice, so handing its empty list on a re-plan would remove the modder's choices for
    /// the record.</summary>
    internal static void FollowChoices(RecordConflictState state, WriteTarget target)
    {
        if (state.ReadOnlyWhy is not null) return;
        state.Changed += () => ParentChoices.Offer(target, state.Plan.Record, state.Takes);
    }

    /// <summary>The window for a state already planned (also what a test or a capture opens).</summary>
    internal static Window Show(RecordConflictState state, WriteTarget target, Action? closed = null)
    {
        var view = new RecordConflictView(state);
        FollowChoices(state, target);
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
        w.Tag = view;
        close.Click += (_, _) => w.Close();
        // back on the window: the load order may have changed in MO2 meanwhile; the record is planned again if it did
        w.Activated += async (_, _) =>
        {
            try { if (await Task.Run(state.Replan) is { } dropped) view.Say(dropped); }
            catch (Exception ex)
            {
                MemoryFailure.ThrowIfOutOfMemory(ex);
                view.Say($"The record could not be planned again for your load order now ({(ex is AggregateException ae ? ae.GetBaseException() : ex).Message.TrimEnd('.')}); close the view and open it again.");
            }
        };
        w.Closed += (_, _) => { view.Detach(); closed?.Invoke(); };
        w.Show();
        return w;
    }
}
