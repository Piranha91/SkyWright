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

    /// <summary>The parent records a commit of <paramref name="net"/> carries: each edited reference's cell, and for an
    /// exterior the worldspace (as <see cref="PatchWriter.ParentRecordsSentence"/> names them).</summary>
    List<FormKey> CarriedParents(IEnumerable<PendingEdit> net) => CarriedParents(net.Select(e => e.Ref));

    /// <summary>INTERIM (until the core reports the parents a write carries, board 20:07:48): the parents a write of these
    /// edited references carries, as the scene can tell.</summary>
    List<FormKey> CarriedParents(IEnumerable<FormKey> refs)
    {
        var cells = _opt.RefCells ?? new Dictionary<FormKey, FormKey>();
        var list = refs.Select(r => cells.TryGetValue(r, out var c) ? c : FormKey.Null).Where(c => !c.IsNull).Distinct().ToList();
        if (list.Count > 0 && !_opt.Interior && !_opt.Worldspace.IsNull) list.Add(_opt.Worldspace);
        return list;
    }

    /// <summary>The write step's gate: plan each carried parent with the modder's choices, show the count, and refuse in one
    /// sentence while any value is open. Called by <see cref="CommitAsync"/> before anything is written.</summary>
    async Task GateParentsAsync(PatchWriter w, IReadOnlyList<PendingEdit> net, string patchName)
    {
        var parents = CarriedParents(net);
        if (parents.Count == 0) { ShowParentCount(0); return; }
        var checks = await Task.Run(() => ParentGate.Check(w.Target, parents, NewPatchPath(w.Target, patchName)));
        ShowParentCount(checks.Sum(c => c.Open));
        if (ParentGate.Refusal(checks) is { } no) throw new InvalidOperationException(no);
    }

    void ShowParentCount(int open)
    {
        void Set()
        {
            _parentCount.Text = open == 1 ? "⚠ 1 parent value to choose" : $"⚠ {open} parent values to choose";
            _parentCount.Visibility = open > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        if (_parentCount.Dispatcher.CheckAccess()) Set(); else _parentCount.Dispatcher.Invoke(Set);
    }

    /// <summary>After the view closes: the count beside Write patch is planned again for the staged edits.</summary>
    async Task RecountParentsAsync()
    {
        try
        {
            var net = _session.Net();
            var parents = CarriedParents(net);
            if (parents.Count == 0 || TargetFromEnv() is not { } target) { ShowParentCount(0); return; }
            var checks = await Task.Run(() => ParentGate.Check(target, parents, NewPatchPath(target, "Workbench")));
            ShowParentCount(checks.Sum(c => c.Open));
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException) { Say("the parent count could not be read: " + ex.Message); }
    }

    /// <summary>Open the record view for <paramref name="record"/>, planned in the next patch unless a written patch's path is given.</summary>
    internal async Task OpenParentRecordAsync(FormKey record, string? destinationPath = null)
    {
        if (TargetFromEnv() is not { } target)
        {
            Shell.SetBanner("The record view needs the write target: open a profile in the launcher, or set WB_INSTANCE, WB_PROFILE and WB_GAME_DATA.");
            return;
        }
        // a written patch's record, or any record in a read-only scene, opens read only: no write would use a choice there
        string? readOnly = destinationPath is not null ? RecordConflictState.WrittenWhy : ReadOnly ? RecordConflictState.ReadOnlySceneWhy : null;
        await RecordConflictWindow.OpenAsync(target, record, destinationPath ?? NewPatchPath(target, "Workbench"), () => _ = RecountParentsAsync(), readOnly);
    }

    /// <summary>"Parent records": every parent the next patch carries, and every cell, worldspace and dialogue topic a patch
    /// written in this session holds; one opens directly, several are offered in a menu.</summary>
    FrameworkElement ParentRecordsButton()
    {
        var b = new Button { Content = "Parent records", Margin = new Thickness(4),
                             ToolTip = "see and choose, value by value, what the patch writes into the cells and worldspaces it carries" };
        b.Click += async (_, _) =>
        {
            var items = new List<(string Words, FormKey Record, string? Path)>();
            foreach (var p in CarriedParents(_session.Net())) items.Add(($"{FormIdToken.Of(p)}, as the next patch will carry it", p, null));
            if (TargetFromEnv() is { } target)
                foreach (var plugin in _session.Edited().Where(k => !_session.Pending.Any(e => e.Ref == k)).Select(k => _session.Written[k].Patch).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    string file;
                    try { file = Path.Combine(Recheck.PatchFolder(target.PatchRoot, plugin), plugin); }
                    catch (InvalidOperationException) { continue; }
                    using var mod = Mutagen.Bethesda.Skyrim.SkyrimMod.CreateFromBinaryOverlay(file, Mutagen.Bethesda.Skyrim.SkyrimRelease.SkyrimSE);
                    foreach (var r in mod.EnumerateMajorRecords<Mutagen.Bethesda.Skyrim.ICellGetter>().Select(c => c.FormKey)
                                 .Concat(mod.Worldspaces.Select(x => x.FormKey)).Concat(mod.DialogTopics.Select(x => x.FormKey)))
                        items.Add(($"{FormIdToken.Of(r)}, as {plugin} holds it", r, file));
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
        };
        return b;
    }

    /// <summary>An edit's row: its reference's cell in the record view.</summary>
    Button? CellRecordButton(FormKey reference)
    {
        if (_opt.RefCells is not { } rc || !rc.TryGetValue(reference, out var cell)) return null;
        var b = new Button { Content = "Cell record", Margin = new Thickness(4, 0, 0, 0), ToolTip = $"what each plugin holds for cell {FormIdToken.Of(cell)} and what the patch writes into it" };
        b.Click += async (_, _) => await OpenParentRecordAsync(cell);
        return b;
    }
}
