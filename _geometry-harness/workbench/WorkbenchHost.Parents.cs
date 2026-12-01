using System.Windows;
using System.Windows.Controls;
using Mutagen.Bethesda.Plugins;
using SkyWright.Core;

namespace Workbench;

/// <summary>The record conflict view's three ways in, on the workbench: the write step (its gate and the count beside
/// Write patch), an edit's row and a results row (the parent cell of the thing being fixed), and "Parent records" for any
/// parent the next patch carries or a written patch holds.</summary>
internal sealed partial class WorkbenchHost
{
    /// <summary>The count of parent values waiting for a choice, beside Write patch; hidden while there is none.</summary>
    readonly TextBlock _parentCount = new()
    {
        Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, FontWeight = FontWeights.SemiBold,
        Foreground = Theme.Brush(RecordConflictView.Red), ToolTip = "values of the parent records this patch carries that wait for your choice; the write does not go on until each is chosen",
    };

    /// <summary>The path the next patch is planned at: a new patch, so no file is there yet.</summary>
    static string NewPatchPath(WriteTarget target, string patchName) => Path.Combine(target.PatchRoot, "(new patch)", PluginName(patchName));

    int _countAsk;

    /// <summary>The gate of a write of <paramref name="net"/> into <paramref name="patchName"/>: the core's dry run says which
    /// parents it carries and which of their values are open with the modder's choices (<see cref="ParentGate.CheckAsync"/>);
    /// the count beside Write patch is set from it, unless a newer ask started meanwhile (<paramref name="ask"/>, from
    /// <see cref="NextAsk"/>): a slow older count never overwrites a newer one.</summary>
    async Task<ParentGateResult> AskParentsAsync(PatchWriter w, IReadOnlyList<PendingEdit> net, string patchName, int ask)
    {
        var gate = await ParentGate.CheckAsync(w, s => w.ApplyArgs(net, patchName, dryRun: true, into: null, outPath: null, s));
        if (IsLatest(ask)) ShowParentCount(gate.Answer.OpenCount, ask: ask);
        return gate;
    }

    /// <summary>A new ask of the core about the parents: every earlier one still running no longer sets the count.</summary>
    int NextAsk() => Interlocked.Increment(ref _countAsk);

    bool IsLatest(int ask) => ask == Volatile.Read(ref _countAsk);

    /// <summary>Why the parent values are not counted while no Output Folder is chosen (the writer opens only with one).</summary>
    internal const string NoOutputFolder = "no Output Folder is chosen, so there is no patch to count for: choose an Output Folder on the Start page";

    /// <summary>The count's tooltip when the parent values could not be counted, with <paramref name="why"/>.</summary>
    internal static string NotCountedTip(string why) =>
        $"The parent values this patch carries could not be counted: {why.Trim().TrimEnd('.')}; stage or remove an edit to count them again.";

    /// <summary>The count beside Write patch: the core's count of values open (<see cref="ParentAnswer.OpenCount"/>); hidden
    /// while there is none; a count that could not be read says so, with its reason on hover.</summary>
    void ShowParentCount(int open, string? unread = null, int? ask = null)
    {
        void Set()
        {
            // checked again on the window's thread: a newer ask (an edit removed meanwhile) may have set the count since
            if (ask is { } a && !IsLatest(a)) return;
            _parentCount.Text = unread is not null ? "⚠ parent values not counted" : open == 1 ? "⚠ 1 parent value to choose" : $"⚠ {open} parent values to choose";
            _parentCount.ToolTip = unread is not null ? NotCountedTip(unread)
                                 : "values of the parent records this patch carries that wait for your choice; the write does not go on until each is chosen";
            _parentCount.Visibility = open > 0 || unread is not null ? Visibility.Visible : Visibility.Collapsed;
        }
        if (_parentCount.Dispatcher.CheckAccess()) Set(); else _parentCount.Dispatcher.BeginInvoke(Set);
    }

    /// <summary>Count again, off the window's thread, a moment after the staged edits or the choices change (the last of a
    /// burst of changes wins): the count beside Write patch follows an edit as soon as it is staged or removed.</summary>
    void ScheduleParentCount()
    {
        if (ReadOnly || _window is null) return;
        if (!_window.Dispatcher.CheckAccess()) { _window.Dispatcher.BeginInvoke(ScheduleParentCount); return; }
        int ask = NextAsk();
        var net = _session.Net();
        if (net.Count == 0 || TargetFromEnv() is not { } target) { ShowParentCount(0); return; }
        if (target.Output is null) { ShowParentCount(0, NoOutputFolder); return; }
        var writer = WriterAsync();   // asked for here, on the window's thread, where the writer is kept
        _ = Task.Run(async () =>
        {
            await Task.Delay(400);
            if (!IsLatest(ask)) return;
            try { await AskParentsAsync(await writer, net, "Workbench", ask); }
            catch (Exception ex)
            {
                MemoryFailure.ThrowIfOutOfMemory(ex);
                var why = (ex is AggregateException ae ? ae.GetBaseException() : ex).Message;
                Say("the parent values could not be counted: " + why);
                if (IsLatest(ask)) ShowParentCount(0, why, ask);
            }
        });
    }

    /// <summary>Open the record view for <paramref name="record"/>, planned in the next patch unless a written patch's path is given.</summary>
    internal async Task OpenParentRecordAsync(FormKey record, string? destinationPath = null)
    {
        if (TargetFromEnv() is not { } target)
        {
            Shell.SetBanner("The record view needs the profile your patch is written for: open a profile in the launcher first, then open the record again.");
            return;
        }
        // a written patch's record, or any record in a read-only scene, opens read only: no write would use a choice there
        string? readOnly = destinationPath is not null ? RecordConflictState.WrittenWhy : ReadOnly ? RecordConflictState.ReadOnlySceneWhy : null;
        await RecordConflictWindow.OpenAsync(target, record, destinationPath ?? NewPatchPath(target, "Workbench"), ScheduleParentCount, readOnly);
    }

    /// <summary>"Parent records": every parent the next patch carries, and every cell, worldspace and dialogue topic a patch
    /// written in this session holds; one opens directly, several are offered in a menu. While the core is asked (a dry run of
    /// the staged edits, seconds on a large load order) the button says it is working and takes no second click.</summary>
    FrameworkElement ParentRecordsButton()
    {
        const string Words = "Parent records";
        var b = new Button { Content = Words, Margin = new Thickness(4),
                             ToolTip = "see and choose, value by value, what the patch writes into the cells and worldspaces it carries" };
        b.Click += async (_, _) =>
        {
            if (!b.IsEnabled) return;
            b.IsEnabled = false; b.Content = "Parent records: working…";
            try { await ListAsync(); }
            catch (Exception ex)
            {
                MemoryFailure.ThrowIfOutOfMemory(ex);
                Shell.SetBanner(ParentsUnreadSentence((ex is AggregateException ae ? ae.GetBaseException() : ex).Message));
            }
            finally { b.IsEnabled = true; b.Content = Words; }
        };
        return b;

        async Task ListAsync()
        {
            var items = new List<(string Words, FormKey Record, string? Path)>();
            // the parents the next patch carries, as the core says now (its dry run of the staged edits)
            var net = _session.Net();
            ParentAnswer? carried = null;
            if (net.Count > 0 && TargetFromEnv() is not null)
            {
                try { carried = (await AskParentsAsync(await WriterAsync(), net, "Workbench", NextAsk())).Bare; }
                catch (Exception ex)
                {
                    MemoryFailure.ThrowIfOutOfMemory(ex);
                    Shell.SetBanner(ParentsUnreadSentence((ex is AggregateException ae ? ae.GetBaseException() : ex).Message));
                }
            }
            foreach (var (p, type) in carried?.Carried ?? Array.Empty<(FormKey, string)>())
                items.Add(($"{char.ToUpperInvariant(type[0])}{type[1..]} {FormIdToken.Of(p)}, as the next patch will carry it", p, null));
            if (TargetFromEnv() is { } target)
                foreach (var plugin in _session.Edited().Where(k => !_session.Pending.Any(e => e.Ref == k)).Select(k => _session.Written[k].Patch).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    string file;
                    try { file = Path.Combine(Recheck.PatchFolder(target.PatchRoot, plugin), plugin); }
                    catch (InvalidOperationException) { continue; }
                    // read off the window's thread; a patch removed or locked since it was written is said, never a crash
                    try
                    {
                        var held = await Task.Run(() =>
                        {
                            using var mod = Mutagen.Bethesda.Skyrim.SkyrimMod.CreateFromBinaryOverlay(file, Mutagen.Bethesda.Skyrim.SkyrimRelease.SkyrimSE);
                            return mod.EnumerateMajorRecords<Mutagen.Bethesda.Skyrim.ICellGetter>().Select(c => c.FormKey)
                                      .Concat(mod.Worldspaces.Select(x => x.FormKey)).Concat(mod.DialogTopics.Select(x => x.FormKey)).ToList();
                        });
                        foreach (var r in held) items.Add(($"{FormIdToken.Of(r)}, as {plugin} holds it", r, file));
                    }
                    catch (Exception ex)
                    {
                        MemoryFailure.ThrowIfOutOfMemory(ex);
                        Shell.SetBanner($"The written patch {plugin} could not be read ({(ex is AggregateException ae ? ae.GetBaseException() : ex).Message.TrimEnd('.')}); "
                                        + "it may have been removed or be open in another program: check the Output Folder, then click Parent records again.");
                    }
                }
            // a menu names each record as a modder reads it: kind, EditorID and FormID
            if (items.Count > 1 && TargetFromEnv() is { } named)
            {
                try
                {
                    var titles = await CoreParentRecordSource.TitlesAsync(named, items.Select(i => i.Record));
                    items = items.Select(i => (i.Path is null ? $"{titles[i.Record]}, as the next patch will carry it" : $"{titles[i.Record]}, as {Path.GetFileName(i.Path)} holds it", i.Record, i.Path)).ToList();
                }
                catch (Exception ex) { MemoryFailure.ThrowIfOutOfMemory(ex); }   // the FormIDs stand
            }
            if (items.Count == 0) { Shell.SetBanner("No parent record yet: stage an edit, or write a patch, and its cells and worldspace are listed here."); return; }
            if (items.Count == 1) { await OpenParentRecordAsync(items[0].Record, items[0].Path); return; }
            var menu = new ContextMenu();
            foreach (var it in items)
            {
                var mi = new MenuItem { Header = it.Words };
                var one = it;
                mi.Click += async (_, _) => await OpenParentRecordAsync(one.Record, one.Path);
                menu.Items.Add(mi);
            }
            menu.PlacementTarget = b; menu.IsOpen = true;
        }
    }

    /// <summary>The one sentence for parent records the next patch carries that could not be read, with something to try.</summary>
    internal static string ParentsUnreadSentence(string why) =>
        $"The parent records the next patch carries could not be read ({why.Trim().TrimEnd('.')}): check that the profile's plugins are there and not open in another program, then click Parent records again.";

    /// <summary>An edit's row: its reference's cell in the record view.</summary>
    Button? CellRecordButton(FormKey reference)
    {
        if (_opt.RefCells is not { } rc || !rc.TryGetValue(reference, out var cell)) return null;
        var b = new Button { Content = "Cell record", Margin = new Thickness(4, 0, 0, 0), ToolTip = $"what each plugin holds for cell {FormIdToken.Of(cell)} and what the patch writes into it" };
        b.Click += async (_, _) => await OpenParentRecordAsync(cell);
        return b;
    }
}
