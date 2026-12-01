using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace SkyWright.Core;

/// <summary>The parent records needed to contain a write carry their own current full winners.
/// A record explicitly edited by this call is not a carried record, even when it contains another edit.
/// Each is built element by element from every plugin's own changes (ParentDelta): a fresh parent from the winner
/// below the destination, a held one from the destination's own copy; child groups survive a replacement.</summary>
internal static class CarriedParents
{
    internal sealed record Result(IReadOnlyList<ModKey> Masters, string? Warning, IReadOnlyDictionary<FormKey, string> Hosts)
    {
        /// <summary>How each newly carried parent was built (<see cref="ParentDelta"/>).</summary>
        public IReadOnlyList<ParentPlan> Plans { get; init; } = Array.Empty<ParentPlan>();

        /// <summary>Every parent this write carries, whether or not its plan could be made (the tools' parent_records).</summary>
        public IReadOnlyList<ParentRecord> Records { get; init; } = Array.Empty<ParentRecord>();

        /// <summary>The conflicts left open, as data; non-empty only when Refresh refused for them.</summary>
        public IReadOnlyList<ParentConflict> Conflicts { get; init; } = Array.Empty<ParentConflict>();

        /// <summary>The undecided changes left open (a side that could not be read in full), as data; non-empty only when
        /// Refresh refused for them.</summary>
        public IReadOnlyList<ParentChange> Undecided { get; init; } = Array.Empty<ParentChange>();
    }

    /// <summary>A refusal of Refresh's that keeps what is known so far (<paramref name="known"/>) as its result.</summary>
    static string Refuse(out Result result, Result known, string why) { result = known; return why; }

    internal static HashSet<FormKey> ExistingIn(SkyrimMod mod) => mod.EnumerateMajorRecords()
        .Where(r => r is ICellGetter or IWorldspaceGetter or IDialogTopicGetter).Select(r => r.FormKey).ToHashSet();

    internal static string? Refresh(SkyrimMod destination, LoadOrderResolver.IndexView view,
        LoadOrderResolver.OverlaySession session, IEnumerable<FormKey> edited, IReadOnlySet<FormKey> existingParents,
        out Result result, IReadOnlyList<ParentTake>? takes = null,
        IReadOnlyDictionary<FormKey, Forwarded>? forwarded = null, bool inPlace = false)
    {
        var hosts = new Dictionary<FormKey, string>();
        result = new Result(Array.Empty<ModKey>(), null, hosts);
        // Codex's review of core 3 (MF3): every refusal once the parents are known keeps which parents the write carries, the
        // plans made so far, and the choices they left open, so a caller can still offer the remedy.
        var records = new List<ParentRecord>();
        var plans = new List<ParentPlan>();
        Result Known() => new(Array.Empty<ModKey>(), null, hosts)
        {
            Plans = plans, Records = records,
            Conflicts = plans.SelectMany(p => p.Conflicts).ToList(), Undecided = plans.SelectMany(p => p.Undecided).ToList(),
        };
        try
        {
            var warnings = new List<string>();
            var explicitKeys = edited.ToHashSet();
            // Read actual destination containment: a named/off-order source can place a child differently
            // from the index, and newly created children have no index entry yet.
            var edges = new List<(FormKey Child, FormKey Parent)>();
            foreach (var ctx in destination.EnumerateMajorRecordContexts()) ContainmentIndex.Stage(ctx, edges);
            var parents = new ContainmentIndex(); parents.Merge(edges);
            var ordered = new List<FormKey>();
            var done = new HashSet<FormKey>();
            void Visit(FormKey child, HashSet<FormKey> visiting)
            {
                if (parents.ParentOf(child) is not { } parent) return;
                if (!visiting.Add(parent)) throw new InvalidDataException("the destination's parent chain contains a cycle");
                Visit(parent, visiting);
                if (!explicitKeys.Contains(parent) && done.Add(parent)) ordered.Add(parent);
                visiting.Remove(parent);
            }
            foreach (var key in explicitKeys) Visit(key, new HashSet<FormKey> { key });
            // A parent-type record forwarded on request is built by the same rule, carrying only the source's changes.
            foreach (var key in forwarded?.Keys ?? Enumerable.Empty<FormKey>()) if (done.Add(key)) ordered.Add(key);

            // Existing header dependencies can include a winner carried by a previous call. An unrelated
            // extension must not silently remove that ordering guarantee while retaining the parent body.
            var masters = destination.ModHeader.MasterReferences.Select(m => m.Master).ToHashSet();
            var headerBefore = masters.Select(m => m.FileName.String).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string destinationName = destination.ModKey.FileName.String;
            IReadOnlySet<string>? heldMasters = null;
            var keptWhole = new HashSet<FormKey>();
            // the parents this write carries, known before any is planned: each one not kept whole in place, nor new in the
            // destination itself
            foreach (var key in ordered)
            {
                bool whole = inPlace && !(forwarded?.ContainsKey(key) ?? false) && existingParents.Contains(key);
                if (whole || key.ModKey == destination.ModKey) continue;
                if (destination.EnumerateMajorRecords().FirstOrDefault(r => r.FormKey == key) is { } rec && ParentDelta.TypeWords(rec) is { } words)
                    records.Add(new ParentRecord(key, words));
            }

            foreach (var key in ordered)
            {
                Forwarded? asked = forwarded is not null && forwarded.TryGetValue(key, out var fw) ? fw : null;
                // In place (the final review's SF2, as the coordinator ruled 19:36:41 for the owner's review): a parent the
                // mod's own file already holds is the mod's own record, kept whole: nothing from below merged in, no master
                // added for it. A parent it lacks is built by the rule, as a new patch's is; a forward on request is built.
                if (inPlace && asked is null && existingParents.Contains(key))
                {
                    keptWhole.Add(key);
                    hosts[key] = $"parent {FormIdToken.Of(key)} kept as '{destinationName}' holds it (an in-place write leaves a parent the plugin already holds as it is)";
                    continue;
                }
                if (ParentDelta.WriteRefusal(view, key, destinationName) is { } excluded) return Refuse(out result, Known(), excluded);   // the view's entry runs the same
                var existing = destination.EnumerateMajorRecords().Single(r => r.FormKey == key);
                // The destination's own copy from before this call: a parent it already held, or the copy a forward replaced.
                IMajorRecordGetter? held = asked is not null ? asked.Held : existingParents.Contains(key) ? existing : null;
                if (view.ResolveWinnerBefore(key, destinationName) is null)
                {
                    if (key.ModKey == destination.ModKey) continue; // newly created destination-local parent
                    return Refuse(out result, Known(), $"cannot carry parent {FormIdToken.Of(key)} because no readable winner loads below '{destinationName}'; enable its defining plugin before the destination and retry, nothing was written.");
                }
                if (held is not null) heldMasters ??= ParentDelta.HeldMasters(view, destination);
                // Built element by element from each plugin's own changes (ParentDelta). A fresh parent's base is the
                // selected winner below the destination; a held parent's base is the destination's own copy.
                var plan = ParentDelta.PlanCore(view, session, key, destinationName, takes, out var bodies, out var planRefusal,
                                                held, held is null ? null : heldMasters, asked?.Source);
                if (plan is null) return Refuse(out result, Known(), planRefusal!);
                plans.Add(plan);
                if (!plan.Settled) continue;   // refused below, with every open conflict listed
                var baseBody = bodies[plan.BasePlugin];
                hosts[key] = (held is null ? $"parent {FormIdToken.Of(key)} carries '{plan.BasePlugin}' from below the destination"
                                           : $"parent {FormIdToken.Of(key)} kept with '{destinationName}''s own changes")
                    + (plan.Sources.Count == 0 ? "" : ", with " + string.Join(", ", plan.Sources.Select(s => $"{s.Property} from '{s.Plugin}'" + (s.Taken ? " (chosen)" : ""))));
                if (held is null)
                {
                    var pending = new Stack<ModKey>(); pending.Push(ModKey.FromFileName(plan.BasePlugin));
                    var checkedMasters = new HashSet<ModKey>();
                    while (pending.TryPop(out var dependency))
                    {
                        if (dependency == destination.ModKey)
                            return Refuse(out result, Known(), $"cannot carry parent {FormIdToken.Of(key)} from '{plan.BasePlugin}' into '{destination.ModKey.FileName}' because that would create a circular master dependency; write a new patch instead, nothing was written.");
                        if (!checkedMasters.Add(dependency)) continue;
                        foreach (var plugin in session.MastersNamed(new[] { dependency.FileName.String }))
                            foreach (var master in plugin.ModHeader.MasterReferences) pending.Push(master.Master);
                    }
                }
                // A fresh parent starts again from the plan's base (so a record nobody else changed is written as before);
                // a held parent, or a forwarded copy, is built where it stands: every element not yet its planned value is set.
                IMajorRecord target = existing;
                if (held is null && asked is null)
                {
                    var carry = WriteEngine.CaptureChildGroup(existing);
                    // Mutagen's enumerable removal visits cell lists but does not clear Worldspace.TopCell,
                    // a single child slot. Detach that slot explicitly; the source context reconstructs it below.
                    var topWorld = existing is ICellGetter
                        ? destination.Worldspaces.SingleOrDefault(w => w.TopCell?.FormKey == key) : null;
                    if (topWorld is not null) topWorld.TopCell = null;
                    else ((IMajorRecordEnumerable)destination).Remove(key, WriteEngine.RemovalTypeFor(existing), throwIfUnknown: true);
                    if (destination.EnumerateMajorRecords().Any(r => r.FormKey == key))
                        return Refuse(out result, Known(), $"cannot replace carried parent {FormIdToken.Of(key)}; check the plugin for duplicate records and retry, nothing was written.");
                    target = WriteEngine.GenericGetOrAddAsOverride(destination, baseBody,
                        WriteEngine.RecordNeedsSourceCache(baseBody) ? session.LinkCacheFor(plan.BasePlugin) : null);
                    if (WriteEngine.RestoreChildGroup(target, carry, "Nothing was written.") is { } refusal) return Refuse(out result, Known(), refusal);
                }
                if (ParentDelta.Build(target, plan, bodies, freshIsBase: asked is null, into: asked?.Source) is { } unwritable) return Refuse(out result, Known(), unwritable);
                // A worldspace's offset table (OFST) indexes the file it was saved in: a patch's worldspace holds none,
                // whatever it was built from (the owner's ruling, decisions row 161, "strip after one in game check"; gated)
                if (!inPlace && target is Worldspace world) world.OffsetData = null;
                // The patch loads after the version it builds on (even if the parent's fields link only to its definer)
                // and after every plugin whose change it carries; the destination never masters itself.
                foreach (var m in plan.Masters) if (!string.Equals(m, destinationName, StringComparison.OrdinalIgnoreCase)) masters.Add(ModKey.FromFileName(m));
                if (MastersSentence(plan, destinationName, headerBefore) is { } why) warnings.Add(why);
                if (held is not null && OwnValuesSentence(plan, destinationName) is { } kept) warnings.Add(kept);
                warnings.AddRange(HeldBackSentences(plan));
                if (asked is not null) warnings.Add(ForwardSentence(plan, asked.Source));
            }
            // a choice this write cannot use is refused in the same answer as any open choice (the final review's N4)
            string? strayRefusal =
                takes?.FirstOrDefault(t => keptWhole.Contains(t.Record)) is { } onKept
                    ? $"the choice for {FormIdToken.Of(onKept.Record)} {onKept.Property} names a parent record '{destinationName}' already holds, which an in-place write leaves as it is; drop the choice, or forward that record into the plugin to rebuild it, nothing was written."
                : takes?.FirstOrDefault(t => !plans.Any(p => p.Record == t.Record)) is { } stray
                    ? $"the choice for {FormIdToken.Of(stray.Record)} {stray.Property} names no parent record this write carries; drop it or name a carried parent, nothing was written."
                : null;
            var open = plans.Where(p => !p.Settled).ToList();
            if (open.Count > 0)
            {
                result = Known();
                var openSentence = ParentDelta.OpenSentence(open);
                return strayRefusal is null ? openSentence : strayRefusal[..^", nothing was written.".Length] + "; and " + openSentence;
            }
            if (strayRefusal is not null) return Refuse(out result, Known(), strayRefusal);
            result = new Result(masters.ToArray(), warnings.Count == 0 ? null : string.Join(" ", warnings), hosts) { Plans = plans, Records = records };
            return null;
        }
        catch (Exception ex)
        {
            MemoryFailure.ThrowIfOutOfMemory(ex);
            result = Known();
            return $"could not build the carried parents from their plugins ({WriteEngine.Describe(ex)}); check that the source plugins are readable and retry, nothing was written.";
        }
    }

    /// <summary>Undo of a patch's records (the owner's rule, decisions row 162: "only remove the cell if it's identical to the
    /// current conflict winner"): a carried parent of a removed record that is left holding no other record of the patch goes
    /// with it only when its copy is identical, on every element the parent rule compares, to the winner below the patch
    /// (added to <paramref name="toRemove"/>, and its own parent is judged the same way); a difference, or any doubt, keeps
    /// it, and the answer names each value it still carries and whose. One that stays keeps, in
    /// <paramref name="keep"/>, every master of the patch that holds the record, so the values it carries keep loading after
    /// their plugins. One sentence says which it did; null when no carried parent is concerned.</summary>
    internal static string? Undo(SkyrimMod patch, LoadOrderResolver.IndexView view, LoadOrderResolver.OverlaySession session,
        List<WritePatchBuilder.RemovedRecord> toRemove, out IReadOnlyList<ModKey> keep)
    {
        string name = patch.ModKey.FileName.String;
        var edges = new List<(FormKey Child, FormKey Parent)>();
        foreach (var ctx in patch.EnumerateMajorRecordContexts()) ContainmentIndex.Stage(ctx, edges);
        var parents = new ContainmentIndex(); parents.Merge(edges);
        var bodies = patch.EnumerateMajorRecords().GroupBy(r => r.FormKey).ToDictionary(g => g.Key, g => g.First());
        var going = toRemove.Select(r => r.Target).ToHashSet();
        var removed = new List<(string What, string Winner)>();
        var kept = new Dictionary<FormKey, string>();   // a parent kept for the other records it holds, until it is judged
        var stays = new List<string>();
        IReadOnlySet<string>? heldMasters = null;
        var pending = new Queue<FormKey>(going);
        var judged = new HashSet<FormKey>();
        while (pending.TryDequeue(out var child))
        {
            if (parents.ParentOf(child) is not { } parent || going.Contains(parent) || judged.Contains(parent)) continue;
            if (parent.ModKey == patch.ModKey || !bodies.TryGetValue(parent, out var body)
                || body is not (ICellGetter or IWorldspaceGetter or IDialogTopicGetter)) continue;
            string kindWord = body is ICellGetter ? "cell" : body is IWorldspaceGetter ? "worldspace" : "dialogue topic";
            string what = $"{kindWord} {FormIdToken.Of(parent)}";
            // Bottom up (Codex's review of core 3, finding 2): a parent that still holds another record of the patch is not
            // judged yet; it is reconsidered when that record goes in this same call (a removed cell re-queues its parent).
            if (edges.Any(e => e.Parent == parent && !going.Contains(e.Child))) { kept[parent] = $"{what}, which holds other records of the patch"; continue; }
            judged.Add(parent);
            kept.Remove(parent);
            // The owner's rule (decisions row 162): the parent goes only if the patch's copy is identical, on every element the
            // parent rule compares (ParentDelta, its one owner), to the copy the game uses without it, the winner below; any
            // difference keeps it, and so does any doubt.
            if (view.ResolveWinnerBefore(parent, name) is not { } below)
            {
                stays.Add($"the {what} stays in the patch: no plugin below it holds the {kindWord}, so whether it equals the copy the game would use cannot be told");
                continue;
            }
            // Codex's review of core 3 (MF1): the winner below is the READABLE one; a plugin excluded as unreadable that holds
            // the record below the patch may be the copy the game uses, and it was never compared, so that is doubt: it stays.
            if (view.ExcludedTouchersBefore(parent, name) is { Count: > 0 } unreadable)
            {
                stays.Add($"the {what} stays in the patch: whether it equals the copy the game uses without it cannot be told, since "
                          + $"{string.Join(", ", unreadable)} also {(unreadable.Count == 1 ? "holds" : "hold")} it below the patch and could not be read this session; "
                          + $"fix or remove {(unreadable.Count == 1 ? "that plugin" : "those plugins")}, then remove the {kindWord} too if you no longer want it");
                continue;
            }
            heldMasters ??= ParentDelta.HeldMasters(view, patch);
            var plan = ParentDelta.PlanCore(view, session, parent, name, null, out var planBodies, out var refusal, body, heldMasters);
            if (plan is null)
            {
                stays.Add($"the {what} stays in the patch: whether it equals {below.WinnerPlugin}'s copy cannot be told ({refusal?.TrimEnd('.')})");
                continue;
            }
            var differs = ParentDelta.LostOnRemoval(plan, planBodies, body, below.WinnerPlugin);
            var unread = differs.Where(g => g.Value == ParentDelta.UnreadText || g.WinnerValue == ParentDelta.UnreadText).Select(g => ParentDelta.RowName(plan, g.Element)).ToList();
            if (unread.Count > 0)
            {
                stays.Add($"the {what} stays in the patch: whether it equals {below.WinnerPlugin}'s copy cannot be told, since its {string.Join(", ", unread)} could not be read; remove it too if you no longer want it");
                continue;
            }
            if (differs.Count > 0)
            {
                string Whose(string? p) => p is null ? "" : string.Equals(p, name, StringComparison.OrdinalIgnoreCase) ? "the patch's own " : $"{p}'s ";
                stays.Add($"the {what} stays in the patch: it still carries "
                          + string.Join("; ", differs.Select(g => $"{Whose(g.Whose)}{ParentDelta.RowName(plan, g.Element)} {g.Value}, which differs from {below.WinnerPlugin}'s {g.WinnerValue}"))
                          + "; remove it too if you no longer want that");
                continue;
            }
            going.Add(parent);
            toRemove.Add(new WritePatchBuilder.RemovedRecord(parent, RecordNaming.StripOverlay(body.GetType().Name), body.EditorID));
            removed.Add((what, below.WinnerPlugin));
            pending.Enqueue(parent);   // its own parent (a worldspace) may now hold nothing of the patch either
        }
        // a carried parent that stays keeps the masters that hold it (not only those its links name)
        var header = patch.ModHeader.MasterReferences.Select(m => m.Master).ToList();
        var keepSet = new HashSet<ModKey>();
        foreach (var r in bodies.Values.Where(r => r is ICellGetter or IWorldspaceGetter or IDialogTopicGetter
                                                   && r.FormKey.ModKey != patch.ModKey && !going.Contains(r.FormKey)))
            foreach (var p in view.TouchingPlugins(r.FormKey) ?? Array.Empty<string>())
                foreach (var h in header.Where(h => string.Equals(h.FileName.String, p, StringComparison.OrdinalIgnoreCase))) keepSet.Add(h);
        keep = keepSet.ToList();
        var said = new List<string>();
        if (removed.Count > 0)
            said.Add(removed.Count == 1
                ? $"also removed the carried parent {removed[0].What}, since the patch held nothing else of it and it was identical to the copy the game uses without it"
                : $"also removed the carried parents {string.Join(", ", removed.Select(r => r.What))}, since the patch held nothing else of them and each was identical to the copy the game uses without it");
        said.AddRange(stays);
        if (kept.Count > 0) said.Add($"kept the carried parent {string.Join("; ", kept.Values)}, with the masters of what it carries");
        return said.Count == 0 ? null : string.Join("; ", said) + ".";
    }

    /// <summary>A parent-type record forwarded on request: the plugin it was forwarded from, and the destination's own copy
    /// from before the forward replaced it (null when the destination did not hold it).</summary>
    internal sealed record Forwarded(string Source, IMajorRecordGetter? Held);

    /// <summary>Why the patch masters a plugin whose value it does not copy or which is not the base: no added master is a
    /// surprise (decision 154's reading, the coordinator's 16:3x ask). Null when the plan adds none beyond its base.</summary>
    static string? MastersSentence(ParentPlan plan, string destination, IReadOnlySet<string> headerBefore)
    {
        var added = plan.Masters.Where(m => !string.Equals(m, plan.BasePlugin, StringComparison.OrdinalIgnoreCase)
                                            && !string.Equals(m, destination, StringComparison.OrdinalIgnoreCase)
                                            && !headerBefore.Contains(m)).ToList();
        if (added.Count == 0) return null;
        var reasons = added.Select(m =>
        {
            var copied = plan.Sources.Where(s => string.Equals(s.Plugin, m, StringComparison.OrdinalIgnoreCase)).Select(s => s.Property).ToList();
            var own = plan.Changes.Where(c => string.Equals(c.Plugin, m, StringComparison.OrdinalIgnoreCase)).Select(c => c.Property).Distinct().ToList();
            return copied.Count > 0 ? $"'{m}' for its {string.Join(", ", copied)}"
                 : own.Count > 0 ? $"'{m}' because its change to {string.Join(", ", own)} is carried (the copy below already holds that value, but was not made from '{m}')"
                 : $"'{m}' because a choice overrules its value";
        });
        return $"{plan.RecordType} {FormIdToken.Of(plan.Record)} is built from each plugin's own changes, so '{destination}' also masters " + string.Join("; ", reasons) + ".";
    }

    /// <summary>The review's S1, as ruled (Transfer.MD 17:26:35): a parent the destination already holds keeps its own value
    /// where it differs from what is below it, and says so, element by element, because SkyWright cannot tell a value set on
    /// purpose from one it carried before a mod was updated. Null when the held copy keeps no such value.</summary>
    static string? OwnValuesSentence(ParentPlan plan, string destination)
    {
        var own = plan.Rows.Where(r => r.Why == "own")
            .Select(r => plan.Changes.FirstOrDefault(c => c.Property == r.Element && string.Equals(c.Plugin, destination, StringComparison.OrdinalIgnoreCase)))
            .OfType<ParentChange>().ToList();
        if (own.Count == 0) return null;
        var parts = own.Select(c => $"{c.Property} {c.New.Text} where " + (c.MadeFrom is null ? c.Old.Text : $"'{c.MadeFrom}' sets {c.Old.Text}"));
        return $"{plan.RecordType} {FormIdToken.Of(plan.Record)} keeps the patch's own value where it differs from what is below it: {string.Join("; ", parts)}. "
             + "SkyWright cannot tell a value set on purpose from one carried before a mod was updated; to carry the value from below instead, take it from that plugin in the record conflict view.";
    }

    /// <summary>Each held-back element and each warned take of the plan, one sentence each, naming the record.</summary>
    static IEnumerable<string> HeldBackSentences(ParentPlan plan) => plan.Rows
        .Select(r => r.HeldBack?.Sentence ?? r.Warning).OfType<string>()
        .Select(s => $"in {plan.RecordType} {FormIdToken.Of(plan.Record)}, {s}");

    /// <summary>What a forward of a parent-type record carried: only the source's own changes.</summary>
    static string ForwardSentence(ParentPlan plan, string source)
    {
        if (string.Equals(plan.Record.ModKey.FileName.String, source, StringComparison.OrdinalIgnoreCase))
            return $"forwarded every element of {plan.RecordType} {FormIdToken.Of(plan.Record)} from '{source}', the plugin that defines it, so the patch carries its own (vanilla) values.";
        var own = plan.Changes.Where(c => string.Equals(c.Plugin, source, StringComparison.OrdinalIgnoreCase)).Select(c => c.Property).Distinct().ToList();
        return own.Count == 0
            ? $"forwarded {plan.RecordType} {FormIdToken.Of(plan.Record)} from '{source}', which changes none of its elements against what it was made from, so the patch carries the record built from the other plugins' changes; take a value from '{source}' by name in the record conflict view to carry one."
            : $"forwarded only what '{source}' changed in {plan.RecordType} {FormIdToken.Of(plan.Record)}: {string.Join(", ", own)}; every other element is built from the other plugins' changes.";
    }

    // Generated deep copies and structural equality compare the complete parent record, including its
    // header and every modeled field. Owned child records and their GRUP metadata are separate records;
    // masking them also avoids traversing a worldspace's entire cell tree merely to compare its WRLD.
    internal static IMajorRecordGetter? BodyOnly(IMajorRecordGetter record) => record switch
    {
        ICellGetter cell => cell.DeepCopy(new Cell.TranslationMask(true)
        {
            Landscape = new(false, false), NavigationMeshes = new(false, false),
            Persistent = false, Temporary = false, Timestamp = false, UnknownGroupData = false,
            PersistentTimestamp = false, PersistentUnknownGroupData = false,
            TemporaryTimestamp = false, TemporaryUnknownGroupData = false,
        }),
        IWorldspaceGetter world => world.DeepCopy(new Worldspace.TranslationMask(true)
        {
            TopCell = new(false, false), SubCells = new(false, false), SubCellsTimestamp = false, SubCellsUnknown = false,
        }),
        IDialogTopicGetter topic => topic.DeepCopy(new DialogTopic.TranslationMask(true)
        {
            Responses = new(false, false), Timestamp = false, Unknown = false,
        }),
        _ => null,
    };

    internal static bool SameBody(IMajorRecordGetter? a, IMajorRecordGetter? b) => (a, b) switch
    {
        (Cell x, ICellGetter y) => x.Equals(y),
        (Worldspace x, IWorldspaceGetter y) => x.Equals(y),
        (DialogTopic x, IDialogTopicGetter y) => x.Equals(y),
        _ => false,
    };
}
