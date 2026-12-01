using SkyWright.Core;

namespace Workbench;

/// <summary>Where the patch's value of one row comes from, as the view says it.</summary>
internal enum PatchFrom
{
    /// <summary>A plugin's own change, carried by SkyWright.</summary>
    Change,
    /// <summary>No plugin changed it: the value every plugin holds.</summary>
    Unchanged,
    /// <summary>The copy the patch is built on already holds the value the core settled on.</summary>
    Kept,
    /// <summary>The modder's own choice (a take).</summary>
    Chosen,
    /// <summary>Open: a conflict, or a change SkyWright could not read; nothing is written until it is chosen.</summary>
    Open,
}

/// <summary>One plugin's cell in a row: its value, whether it is that plugin's own change (it differs from what the plugin
/// was made from) or carried from below, whether that plugin wins the record in the load order today, and whether its
/// change is one side of the row's conflict.</summary>
internal sealed record RecordCell(string Plugin, ParentValue? Value, bool OwnChange, bool WinsToday, bool InConflict);

/// <summary>The patch's cell in a row: what SkyWright will write, and where it comes from (<see cref="Plugin"/> null while open).</summary>
internal sealed record PatchCell(ParentValue? Value, PatchFrom From, string? Plugin);

/// <summary>One row of the view: the element, each plugin's cell in load order, the patch's cell, and, when the row is open
/// or cannot be decided, why in one sentence.</summary>
internal sealed record RecordRow(string Property, string Group, string Name, IReadOnlyList<RecordCell> Cells, PatchCell Patch,
                                 bool Conflict, bool Undecided, string? Why)
{
    /// <summary>Some plugin changed this element (the row differs between plugins).</summary>
    internal bool Differs => Cells.Any(c => c.OwnChange);
}

/// <summary>The record conflict view's state for one parent record: the core's plan for the modder's takes, the rows built
/// from it, the filter, and the takes themselves. Every change, conflict and source is the core's
/// (<see cref="IParentRecordSource.Plan"/>); a take is applied by asking the core again with it, never decided here.</summary>
internal sealed class RecordConflictState
{
    readonly IParentRecordSource _source;
    readonly List<ParentTake> _takes = new();
    RecordGrid? _grid;

    internal RecordConflictState(IParentRecordSource source, IReadOnlyList<ParentTake>? takes = null)
    {
        _source = source;
        if (takes is not null) _takes.AddRange(takes);
        Plan = source.Plan(_takes, out var refusal) ?? throw new InvalidOperationException(refusal ?? "the record could not be planned; reopen the view.");
        _grid = source.Grid(Plan);
        Rows = Build();
    }

    internal string Title => _source.Title;
    internal string Destination => _source.Destination;
    internal ParentPlan Plan { get; private set; }
    internal RecordGrid Grid => _grid!;

    /// <summary>The plugins holding the record, in load order: one column each, the defining plugin first.</summary>
    internal IReadOnlyList<string> Plugins => Plan.Providers;

    /// <summary>Every row, in the core's element order.</summary>
    internal IReadOnlyList<RecordRow> Rows { get; private set; }

    /// <summary>False (the default): only rows some plugin changed. True: every row.</summary>
    internal bool AllRows { get; set; }

    /// <summary>The rows the filter shows.</summary>
    internal IReadOnlyList<RecordRow> Shown => AllRows ? Rows : Rows.Where(r => r.Differs || r.Conflict || r.Undecided || r.Patch.From == PatchFrom.Chosen).ToList();

    /// <summary>Rows the write cannot go on with until each is chosen: the core's conflicts and undecided changes.</summary>
    internal int OpenConflicts => Plan.Conflicts.Count + Plan.Undecided.Count;

    /// <summary>The modder's takes, for the write step.</summary>
    internal IReadOnlyList<ParentTake> Takes => _takes.ToList();

    /// <summary>Raised after a take or an undo changed the plan.</summary>
    internal event Action? Changed;

    /// <summary>Take <paramref name="plugin"/>'s value of <paramref name="property"/> into the patch (replacing an earlier
    /// take of that row). Null when the core accepts it; else the core's one-sentence refusal, and nothing changes.</summary>
    internal string? Take(string property, string plugin)
    {
        var next = _takes.Where(t => t.Property != property).Append(new ParentTake(Plan.Record, property, plugin)).ToList();
        return Apply(next);
    }

    /// <summary>Undo the take of <paramref name="property"/>: the row goes back to SkyWright's proposal.</summary>
    internal string? Undo(string property) => _takes.Any(t => t.Property == property) ? Apply(_takes.Where(t => t.Property != property).ToList()) : null;

    /// <summary>The take of a row, if the modder made one.</summary>
    internal ParentTake? TakeOf(string property) => _takes.LastOrDefault(t => t.Property == property);

    string? Apply(List<ParentTake> next)
    {
        if (_source.Plan(next, out var refusal) is not { } plan) return refusal ?? "the core refused that choice; nothing changed.";
        _takes.Clear(); _takes.AddRange(next);
        Plan = plan;
        Rows = Build();
        Changed?.Invoke();
        return null;
    }

    List<RecordRow> Build()
    {
        var plan = Plan;
        var rows = new List<RecordRow>();
        foreach (var g in Grid.Rows)
        {
            var changes = plan.Changes.Where(c => c.Property == g.Property).ToList();
            var conflict = plan.Conflicts.FirstOrDefault(c => c.Property == g.Property);
            var undecided = plan.Undecided.Where(c => c.Property == g.Property).ToList();
            var cells = plan.Providers.Select(p => new RecordCell(p, g.Values.TryGetValue(p, out var v) ? v : null,
                OwnChange: changes.Any(c => Same(c.Plugin, p)),
                WinsToday: Same(p, plan.BasePlugin),
                InConflict: conflict?.Changes.Any(c => Same(c.Plugin, p)) == true || undecided.Any(c => Same(c.Plugin, p)))).ToList();
            ParentValue? ValueOf(string p) => g.Values.TryGetValue(p, out var v) ? v : null;

            PatchCell patch;
            string? why = null;
            if (TakeOf(g.Property) is { } take) patch = new PatchCell(ValueOf(take.Plugin), PatchFrom.Chosen, take.Plugin);
            else if (conflict is not null)
            {
                patch = new PatchCell(null, PatchFrom.Open, null);
                why = $"{Join(conflict.Changes.Select(c => c.Plugin))} each changed this differently, and neither was made from the other; choose which value the patch takes.";
            }
            else if (undecided.Count > 0)
            {
                patch = new PatchCell(null, PatchFrom.Open, null);
                why = $"{Join(undecided.Select(c => c.Plugin))} may change this, but its text could not be read from the string files; choose which value the patch takes.";
            }
            else if (plan.Sources.FirstOrDefault(s => s.Property == g.Property) is { } source)
                patch = new PatchCell(ValueOf(source.Plugin), source.Taken ? PatchFrom.Chosen : PatchFrom.Change, source.Plugin);
            else if (changes.Count == 0) patch = new PatchCell(ValueOf(plan.BasePlugin), PatchFrom.Unchanged, null);
            else if (changes.Any(c => Same(c.Plugin, plan.BasePlugin))) patch = new PatchCell(ValueOf(plan.BasePlugin), PatchFrom.Change, plan.BasePlugin);
            else patch = new PatchCell(ValueOf(plan.BasePlugin), PatchFrom.Kept, plan.BasePlugin);
            rows.Add(new RecordRow(g.Property, g.Group, g.Name, cells, patch, conflict is not null && patch.From == PatchFrom.Open,
                                   undecided.Count > 0 && patch.From == PatchFrom.Open, why));
        }
        // a conflict on an element the grid does not list (cannot happen while both come from one plan): say so, never hide it
        foreach (var c in plan.Conflicts.Where(c => rows.All(r => r.Property != c.Property)))
            rows.Add(new RecordRow(c.Property, "", c.Property, Array.Empty<RecordCell>(), new PatchCell(null, PatchFrom.Open, null), true, false,
                                   $"the view could not list this element's values; choose with {Join(c.Changes.Select(x => x.Plugin))} named."));
        return rows;
    }

    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static string Join(IEnumerable<string> names)
    {
        var l = names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return l.Count <= 1 ? string.Concat(l) : string.Join(", ", l.Take(l.Count - 1)) + " and " + l[^1];
    }

    /// <summary>The sentence beside the write: how many rows wait for a choice, or that none does.</summary>
    internal string OpenSentence => OpenConflicts switch
    {
        0 => "No conflicts are open: the patch can be written with these values.",
        1 => "1 conflict is open: the patch is not written until you choose a value for it.",
        var n => $"{n} conflicts are open: the patch is not written until you choose a value for each.",
    };
}
