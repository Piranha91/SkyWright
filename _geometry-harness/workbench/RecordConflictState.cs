using SkyWright.Core;

namespace Workbench;

/// <summary>Where the patch's value of one row comes from, as the view says it (the core's <see cref="ParentRow.Why"/>).</summary>
internal enum PatchFrom
{
    /// <summary>A plugin's own change, carried by SkyWright ("change"), or several plugins' equal changes ("agreed").</summary>
    Change,
    /// <summary>No plugin changed it: the value every plugin holds ("unchanged").</summary>
    Unchanged,
    /// <summary>The modder's choice made now, in this view ("taken").</summary>
    Chosen,
    /// <summary>A value the patch itself changed earlier: the modder's earlier decision, kept ("own").</summary>
    Own,
    /// <summary>Open: a conflict, or a change SkyWright could not read; nothing is written until it is chosen.</summary>
    Open,
    /// <summary>Held back ("held back"): a change the core never carries on its own (an exterior cell's water height); the
    /// patch keeps the value of the copy the game uses today. Not open: the write goes ahead.</summary>
    HeldBack,
}

/// <summary>One plugin's cell in a row: its value; whether it is that plugin's own change (it differs from what the plugin
/// was made from) or carried from below; whether that plugin wins the whole record in game today; whether its change is a
/// side of the row's open conflict; whether it is an own change the patch does not take (overruled); and, when taking it
/// would fail, the core's sentence why.</summary>
internal sealed record RecordCell(string Plugin, ParentValue? Value, bool OwnChange, bool WinsToday, bool InConflict, bool NotTaken, string? CannotTake = null)
{
    /// <summary>For an own change, the core's per-element <see cref="ParentChange.MadeFrom"/>: the plugin whose value it is
    /// measured against; null where the plugin's masters disagree on this element (then <see cref="MastersSay"/> is the
    /// core's own words naming each master with its value).</summary>
    internal string? MeasuredAgainst { get; init; }
    internal string? MastersSay { get; init; }
    internal bool MastersDisagree => OwnChange && MeasuredAgainst is null && MastersSay is not null;
}

/// <summary>The patch's cell in a row: what SkyWright will write, and from which plugin (null while open).</summary>
internal sealed record PatchCell(ParentValue? Value, PatchFrom From, string? Plugin);

/// <summary>One row of the view, from one <see cref="ParentRow"/>: each plugin's cell in load order, the patch's cell, and
/// the sentences: why it is open, and the core's cannot-write sentence.</summary>
internal sealed record RecordRow(string Property, string Group, string Name, IReadOnlyList<RecordCell> Cells, PatchCell Patch,
                                 bool Conflict, bool Undecided, string? Why, string? CannotWrite, bool Agreed)
{
    /// <summary>Some plugin changed this element.</summary>
    internal bool Differs => Cells.Any(c => c.OwnChange);

    /// <summary>The core's sentence when the row is held back (<see cref="ParentRow.HeldBack"/>): who changed it, what the patch
    /// keeps and why; null otherwise.</summary>
    internal string? HeldBack { get; init; }

    /// <summary>The core's warning about the row's result (<see cref="ParentRow.Warning"/>: a held-back element taken
    /// anyway); null otherwise.</summary>
    internal string? Warning { get; init; }
}

/// <summary>The record conflict view's state for one parent record: the core's plan for the modder's takes, its rows, the
/// filter, and the takes. Every value, change, conflict, result and reason is the core's (<see cref="ParentPlan.Rows"/>);
/// a take is applied by asking the core again with it, never decided here.</summary>
internal sealed class RecordConflictState
{
    readonly IParentRecordSource _source;
    readonly Dictionary<(string, string), string?> _wouldFail = new();
    // one plan at a time: a click's or a re-plan's plan runs off the window's thread, and the view never starts a second meanwhile
    readonly object _lock = new();
    // what the core said a take meets: its own small lock, so drawing never waits for a plan
    readonly object _failLock = new();

    /// <summary>The takes, the plan and its rows, swapped in as one reference when a plan is used: a reader on the window's
    /// thread never sees a list being refilled or rows of another plan than the takes'.</summary>
    sealed record Snapshot(IReadOnlyList<ParentTake> Takes, ParentPlan Plan, IReadOnlyList<RecordRow> Rows);
    volatile Snapshot _snap;

    /// <summary>The state for the record with the modder's earlier <paramref name="takes"/>. A take the core no longer accepts
    /// (its plugin left the load order, or the element it names changed with a mod's update) is dropped, never a dead end:
    /// the record opens with the takes it still accepts, and <see cref="Dropped"/> says in one sentence which went and why.</summary>
    internal RecordConflictState(IParentRecordSource source, IReadOnlyList<ParentTake>? takes = null, string? readOnlyWhy = null)
    {
        _source = source;
        ReadOnlyWhy = readOnlyWhy;
        _stamp = source.Stamp;
        var (plan, kept, dropped) = PlanKeeping(takes ?? Array.Empty<ParentTake>());
        Dropped = dropped;
        _snap = new Snapshot(kept, plan, Build(plan));
    }

    volatile object? _stamp;

    /// <summary>The load order the record was planned over changed since (read again from disk); the view then plans it again
    /// (<see cref="Replan"/>). Runs off the window's thread.</summary>
    internal bool LoadOrderChanged => _source.Stamp is { } stamp && !Equals(stamp, _stamp);

    /// <summary>The plan with as many of <paramref name="takes"/> as the core still accepts, in order, and the sentence naming
    /// each it refused (null when none was); throws the core's sentence when the record cannot be planned even without them.</summary>
    (ParentPlan Plan, List<ParentTake> Kept, string? Dropped) PlanKeeping(IReadOnlyList<ParentTake> takes)
    {
        var plan = _source.Plan(takes, out var refusal);
        if (plan is not null) return (plan, takes.ToList(), null);
        if (takes.Count == 0 || _source.Plan(Array.Empty<ParentTake>(), out _) is not { } bare)
            throw new InvalidOperationException(refusal ?? "The record could not be planned; close the view and open it again.");
        // keep each earlier take the core still accepts, in order; say each it refuses, with its sentence
        plan = bare;
        var kept = new List<ParentTake>();
        var dropped = new List<string>();
        foreach (var t in takes)
        {
            var trial = kept.Append(t).ToList();
            if (_source.Plan(trial, out var no) is { } p) { kept = trial; plan = p; }
            else dropped.Add($"{t.Plugin}'s value for {RecordConflictNames.Name(t.Property)} ({(no ?? "it no longer fits this load order").TrimEnd('.')})");
        }
        return (plan, kept, (dropped.Count == 1 ? "Your earlier choice of " : "Your earlier choices of ") + string.Join("; ", dropped)
                            + (dropped.Count == 1 ? " was dropped, as it no longer fits your load order" : " were dropped, as they no longer fit your load order")
                            + ": choose again where a value is open.");
    }

    /// <summary>The record planned again when the load order it was planned over changed (a plugin added, removed, moved or
    /// rewritten, e.g. in MO2 while the view stayed open): the rows, and what a value would meet, are the core's for the
    /// load order now. Null when nothing changed or it was planned again as it was; else the sentence naming the choices it
    /// had to drop. Runs off the window's thread.</summary>
    internal string? Replan()
    {
        lock (_lock)
        {
            var stamp = _source.Stamp;
            if (stamp is null || Equals(stamp, _stamp)) return null;
            _stamp = stamp;
            lock (_failLock) _wouldFail.Clear();
            var (plan, kept, dropped) = PlanKeeping(_snap.Takes);
            Use(kept, plan);
            return dropped;
        }
    }

    /// <summary>The sentence saying which earlier choices the core no longer accepted and were dropped on opening; null when none.</summary>
    internal string? Dropped { get; }

    /// <summary>Null where a write will use the modder's choices; else the one sentence saying why none is taken here and how
    /// to change the value (a patch already written, a read-only scene). No value is taken while it is set.</summary>
    internal string? ReadOnlyWhy { get; }

    /// <summary>The words for a patch already written (its record views are read only).</summary>
    internal const string WrittenWhy = "This patch is already written, so a choice here would change nothing: to change a value, take the patch back and write it again.";

    /// <summary>The words for a read-only scene (nothing it shows is written).</summary>
    internal const string ReadOnlySceneWhy = "This scene is read-only, so nothing here is written: open the row in an edit scene to choose the values its patch takes.";

    internal string Title => _source.Title;
    internal string Destination => _source.Destination;
    internal ParentPlan Plan => _snap.Plan;

    /// <summary>The plugins holding the record, in load order: one column each, the defining plugin first.</summary>
    internal IReadOnlyList<string> Plugins => Plan.Providers;

    /// <summary>The plugins a plugin was built on, in load order (its masters holding the record; empty for the plugin that
    /// defines it), as the core gives them.</summary>
    internal IReadOnlyList<string> BuiltOn(string plugin) => Plan.MadeFromOf.TryGetValue(plugin, out var m) ? m : Array.Empty<string>();

    /// <summary>Every row, in the core's element order.</summary>
    internal IReadOnlyList<RecordRow> Rows => _snap.Rows;

    /// <summary>False (the default): only rows some plugin changed, or that are open, chosen or cannot be written. True: every row.</summary>
    internal bool AllRows { get; set; }

    internal IReadOnlyList<RecordRow> Shown => AllRows ? Rows
        : Rows.Where(r => r.Differs || r.Conflict || r.Undecided || r.CannotWrite is not null || r.HeldBack is not null || r.Warning is not null
                          || r.Patch.From is PatchFrom.Chosen or PatchFrom.Own).ToList();

    /// <summary>Rows the write cannot go on with until each is chosen: the core's conflicts and undecided changes, one per row
    /// (two changes on one row whose text could not be read are one value to choose).</summary>
    internal int OpenConflicts => Rows.Count(r => r.Conflict || r.Undecided);

    /// <summary>Settled rows whose value, as planned, the write would refuse (the core's cannot-write sentence).</summary>
    internal int CannotWriteRows => Rows.Count(r => r.CannotWrite is not null && !r.Conflict && !r.Undecided);

    /// <summary>The values waiting for a choice, counted as the bar beside Write patch counts the core's (<see cref="ParentGate.Count"/>):
    /// distinct rows that are open or cannot be written as planned.</summary>
    internal int OpenValues => ParentGate.Count(Rows.Where(r => r.Conflict || r.Undecided || r.CannotWrite is not null).Select(r => (Plan.Record, r.Property)));

    /// <summary>The modder's takes, for the write step (<see cref="ParentChoices"/>).</summary>
    internal IReadOnlyList<ParentTake> Takes => _snap.Takes;

    internal event Action? Changed;

    /// <summary>Take <paramref name="plugin"/>'s value of <paramref name="property"/> into the patch (replacing an earlier
    /// take of that row). Null when the core accepts it; else the core's one-sentence refusal, and nothing changes. A take
    /// whose value the core says cannot be written is refused here with that sentence.</summary>
    internal string? Take(string property, string plugin)
    {
        if (ReadOnlyWhy is { } ro) return ro;
        lock (_lock)
        {
            if (KnownWouldFail(property, plugin) is (true, { } known)) return known;
            // one plan: the core is asked with the take; a value it says cannot be written is refused with its sentence and
            // remembered, and nothing changes
            var next = Takes.Where(t => t.Property != property).Append(new ParentTake(Plan.Record, property, plugin)).ToList();
            if (_source.Plan(next, out var refusal) is not { } plan) return refusal ?? "That choice could not be made in this load order, so nothing changed; choose another plugin's value.";
            if (plan.Rows.FirstOrDefault(r => r.Element == property)?.CannotWrite is { } cannot) { lock (_failLock) _wouldFail[Key(property, plugin)] = cannot; return cannot; }
            return Use(next, plan);
        }
    }

    /// <summary>Undo the take of <paramref name="property"/>: the row goes back to SkyWright's proposal.</summary>
    internal string? Undo(string property)
    {
        if (ReadOnlyWhy is { } ro) return ro;
        lock (_lock) return Takes.Any(t => t.Property == property) ? Apply(Takes.Where(t => t.Property != property).ToList()) : null;
    }

    /// <summary>Undo every choice made for this record: each row goes back to SkyWright's proposal.</summary>
    internal string? UndoAll()
    {
        if (ReadOnlyWhy is { } ro) return ro;
        lock (_lock) return Takes.Count > 0 ? Apply(new List<ParentTake>()) : null;
    }

    /// <summary>"Make <paramref name="plugin"/> the winner for all properties" (the owner's batch setting): that plugin's
    /// value is taken on every row of the record it holds a value for, hidden rows included, as one take per element. The
    /// core decides each: the batch is asked at once, and a row whose taken value the core says cannot be written is left as
    /// it was; when the core refuses the batch as a whole, each row is asked alone and the ones it refuses are left as they
    /// were. A row the core holds back (an exterior cell's water height), or whose take the core warns about, is never
    /// taken by the batch: it is left as the game shows it and named, to be taken on its own row. Returns one sentence: how
    /// many were taken, the ones not taken with the core's reason, and the ones left as the game shows them.</summary>
    internal string TakeAll(string plugin)
    {
        if (ReadOnlyWhy is { } ro) return ro;
        lock (_lock)
        {
            var now = _snap;
            var holding = now.Rows.Where(r => r.Cells.Any(c => Same(c.Plugin, plugin) && c.Value is not null)).ToList();
            // the core's held-back rows are left out of the batch from the start
            var left = holding.Where(r => r.HeldBack is not null).Select(r => r.Property).ToList();
            var rows = holding.Where(r => r.HeldBack is null).Select(r => r.Property).ToList();
            int total = holding.Count;
            bool Warned(ParentPlan p, string property) =>
                p.Rows.FirstOrDefault(r => r.Element == property) is { Warning: not null } w && Same(w.Result ?? "", plugin)
                && !now.Takes.Any(t => t.Property == property && Same(t.Plugin, plugin));   // a take the modder made already stays
            var notTaken = new List<string>();
            ParentTake TakeOfRow(string property) => new(now.Plan.Record, property, plugin);
            var batch = now.Takes.Where(t => !rows.Contains(t.Property)).Concat(rows.Select(TakeOfRow)).ToList();
            var plan = _source.Plan(batch, out var refusal);
            if (plan is null)
            {
                // refused as a whole: ask row by row, keeping each the core accepts
                batch = now.Takes.ToList();
                plan = now.Plan;
                foreach (var property in rows)
                {
                    var trial = batch.Where(t => t.Property != property).Append(TakeOfRow(property)).ToList();
                    string why;
                    if (_source.Plan(trial, out var no) is not { } p) why = no ?? "it could not be taken";
                    else if (p.Rows.FirstOrDefault(r => r.Element == property)?.CannotWrite is { } c) why = c;
                    else if (Warned(p, property)) { left.Add(property); continue; }
                    else { batch = trial; plan = p; continue; }
                    notTaken.Add($"{RecordConflictNames.Name(property)} ({why.TrimEnd('.')})");
                }
            }
            else
            {
                // the rows whose taken value cannot be written are left as they were, and the rest asked again
                for (int pass = 0; pass < 3; pass++)
                {
                    var cannot = plan.Rows.Where(r => rows.Contains(r.Element) && r.CannotWrite is not null && Same(r.Result ?? "", plugin)).ToList();
                    var warned = plan.Rows.Where(r => rows.Contains(r.Element) && r.CannotWrite is null && !left.Contains(r.Element) && Warned(plan, r.Element)).ToList();
                    if (cannot.Count == 0 && warned.Count == 0) break;
                    foreach (var r in cannot) notTaken.Add($"{RecordConflictNames.Name(r.Element)} ({r.CannotWrite!.TrimEnd('.')})");
                    left.AddRange(warned.Select(r => r.Element));
                    var leave = cannot.Concat(warned).Select(r => r.Element).ToHashSet();
                    batch = batch.Where(t => !leave.Contains(t.Property)).Concat(now.Takes.Where(t => leave.Contains(t.Property))).ToList();
                    plan = _source.Plan(batch, out refusal) ?? throw new InvalidOperationException(refusal ?? "The record could not be planned; close the view and open it again.");
                }
            }
            Use(batch, plan);
            int taken = total - notTaken.Count - left.Count;
            var leftNames = left.Distinct().Select(p => "the " + RecordConflictNames.Name(p).ToLowerInvariant()).ToList();
            bool one = leftNames.Count == 1;
            return $"Made {plugin} the winner for {taken} of {total} {(total == 1 ? "property" : "properties")}"
                   + (notTaken.Count == 0 ? "" : $"; not taken: {string.Join("; ", notTaken)}")
                   + (leftNames.Count == 0 ? "" : $"; {Join(leftNames)} {(one ? "was" : "were")} left as the game shows {(one ? "it" : "them")}: "
                                                  + $"take {(one ? "it" : "each")} on {(one ? "its" : "their")} own row if you mean to")
                   + ".";
        }
    }

    internal ParentTake? TakeOf(string property) => Takes.LastOrDefault(t => t.Property == property);

    /// <summary>The core's cannot-write sentence for the row if <paramref name="plugin"/>'s value were taken: the core is asked
    /// with that take added (once per take set, row and plugin); null when it can be written.</summary>
    internal string? WouldFail(string property, string plugin)
    {
        lock (_lock)
        {
            var key = Key(property, plugin);
            lock (_failLock) if (_wouldFail.TryGetValue(key, out var known)) return known;
            var trial = Takes.Where(t => t.Property != property).Append(new ParentTake(Plan.Record, property, plugin)).ToList();
            string? said = _source.Plan(trial, out var refusal) is { } p
                ? p.Rows.FirstOrDefault(r => r.Element == property)?.CannotWrite
                : refusal;
            lock (_failLock) return _wouldFail[key] = said;
        }
    }

    (string, string) Key(string property, string plugin) => (string.Join("|", Takes.Select(t => t.Property + "=" + t.Plugin)) + "#" + property, plugin);

    /// <summary>What <see cref="WouldFail"/> already knows for the current choices, without asking the core: (true, sentence or
    /// null) once asked, (false, null) before. The view draws with this, so drawing never plans, and never waits for a plan.</summary>
    internal (bool Known, string? Sentence) KnownWouldFail(string property, string plugin)
    {
        var key = Key(property, plugin);
        lock (_failLock) return _wouldFail.TryGetValue(key, out var s) ? (true, s) : (false, null);
    }

    string? Apply(List<ParentTake> next)
    {
        if (_source.Plan(next, out var refusal) is not { } plan) return refusal ?? "That choice could not be made in this load order, so nothing changed; choose another plugin's value.";
        return Use(next, plan);
    }

    string? Use(List<ParentTake> next, ParentPlan plan)
    {
        _snap = new Snapshot(next.ToList(), plan, Build(plan));
        Changed?.Invoke();
        return null;
    }

    static List<RecordRow> Build(ParentPlan plan)
    {
        var rows = new List<RecordRow>(plan.Rows.Count);
        foreach (var g in plan.Rows)
        {
            bool open = g.Why is "conflict" or "undecided";
            ParentValue? ValueOf(string? p) => p is not null && g.Values.TryGetValue(p, out var v) ? v : null;
            var result = ValueOf(g.Result);
            var cells = plan.Providers.Select(p =>
            {
                bool own = g.ChangedBy.Contains(p, StringComparer.OrdinalIgnoreCase);
                var v = ValueOf(p);
                var change = own ? plan.Changes.FirstOrDefault(c => c.Property == g.Element && Same(c.Plugin, p)) : null;
                return new RecordCell(p, v, own, Same(p, plan.BasePlugin), open && own,
                                      NotTaken: g.NotTaken.Contains(p, StringComparer.OrdinalIgnoreCase))   // the core's: its change differs from the result
                    { MeasuredAgainst = change?.MadeFrom, MastersSay = change is { MadeFrom: null } ? change.Old.Text : null };
            }).ToList();
            var from = g.Why switch
            {
                "unchanged" => PatchFrom.Unchanged, "taken" => PatchFrom.Chosen, "own" => PatchFrom.Own, "held back" => PatchFrom.HeldBack,
                "conflict" or "undecided" => PatchFrom.Open, _ => PatchFrom.Change,
            };
            string? why = g.Why switch
            {
                "conflict" => ConflictWhy(plan.Conflicts.FirstOrDefault(c => c.Property == g.Element)?.Changes.Select(c => c.Plugin).ToList() ?? g.ChangedBy.ToList()),
                "undecided" => $"{Join(g.ChangedBy)} may change this, but its text could not be read from the string files; restore the plugins' string files and open the record again, or choose which value the patch takes.",
                _ => null,
            };
            rows.Add(new RecordRow(g.Element, RecordConflictNames.Group(g), RecordConflictNames.Name(g.Element), cells,
                                   new PatchCell(open ? null : result, from, g.Result), g.Why == "conflict", g.Why == "undecided", why,
                                   g.CannotWrite, g.Why == "agreed") { HeldBack = g.HeldBack?.Sentence, Warning = g.Warning });
        }
        return rows;
    }

    /// <summary>A conflict's sentence, naming the sides of the core's conflict (not every plugin that changed the row: a change
    /// another side was built on is overruled, not a side).</summary>
    static string ConflictWhy(IReadOnlyList<string> sides) => sides.Distinct(StringComparer.OrdinalIgnoreCase).Count() > 2
        ? $"{Join(sides)} each changed this differently, and none of them has another as a master; choose which value the patch takes."
        : $"{Join(sides)} each changed this differently, and neither has the other as a master; choose which value the patch takes.";

    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static string Join(IEnumerable<string> names)
    {
        var l = names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return l.Count <= 1 ? string.Concat(l) : string.Join(", ", l.Take(l.Count - 1)) + " and " + l[^1];
    }

    /// <summary>The sentence beside the write: how many rows wait for a choice or cannot be written, or that none does.</summary>
    internal string OpenSentence
    {
        get
        {
            if (ReadOnlyWhy is { } ro) return ro;   // nothing here is written: never "can be written with these values"
            int c = Rows.Count(r => r.Conflict), u = Rows.Count(r => r.Undecided && !r.Conflict), w = CannotWriteRows, n = OpenValues;
            if (n == 0) return "No conflicts are open: the patch can be written with these values.";
            var parts = new List<string>();
            if (c > 0) parts.Add(c == 1 ? "1 conflict is open" : $"{c} conflicts are open");
            if (u > 0) parts.Add(u == 1 ? "1 value could not be read" : $"{u} values could not be read");
            if (w > 0) parts.Add(w == 1 ? "1 value cannot be written as planned" : $"{w} values cannot be written as planned");
            return string.Join(" and ", parts) + ": the patch is not written until you choose a value for " + (n == 1 ? "it." : "each.");
        }
    }
}
