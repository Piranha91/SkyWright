using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Core;

/// <summary>What the targets change without placing anything: objects already in the game whose base record a target gives
/// another model, and switches (an object other objects follow on and off) a target links a quest's scripts to, or no longer
/// does. Each is the order with the targets against the same order without them, so an override that changes neither, or that a
/// later plugin undoes, is not here. The plan reads it to run the checks and to scope them.</summary>
static class SelectionReach
{
    public sealed record Result(bool Complete, IReadOnlyList<string> Failures, IReadOnlyList<string> Bases, long PlacedOnThem,
                                IReadOnlyList<string> QuestSwitches, long SwitchedByThem)
    {
        public object ToJson() => new
        {
            complete = Complete, failures = Failures, changedBases = Bases, placedOnChangedBases = PlacedOnThem,
            questSwitches = QuestSwitches, switchedByQuestSwitches = SwitchedByThem,
            note = "changedBases: existing records a target gives another model, counted by the objects that use them. questSwitches: enable parents "
                 + "linked from a quest's script properties or its forced aliases in the order with the targets or without them, not both. "
                 + "Not here: a link made by another kind of record, a link a script finds while the game runs, and a single object no other follows.",
        };
    }

    // one record in the order with the targets, and in the order without them
    sealed class Pair<T> where T : class { public T? With, Without; }

    public static Result Measure(IReadOnlyList<(string Name, string Path)> order, IReadOnlySet<string> targets, string dataDir)
    {
        var failures = new List<string>();
        var bases = new Dictionary<FormKey, Pair<string>>();
        var quests = new Dictionary<FormKey, Pair<HashSet<FormKey>>>();
        var types = new HashSet<Type>();

        void Each(Func<string, bool> want, string doing, Action<ISkyrimModGetter> read)
        {
            foreach (var (name, path) in order.Where(p => want(p.Name)))
                try
                {
                    var mod = LoadOrderResolver.OpenOverlay(path, dataDir);
                    try { read(mod); } finally { (mod as IDisposable)?.Dispose(); }
                }
                catch (Exception ex) { failures.Add($"'{name}' could not be read for {doing} — {TargetFootprint.Concise(ex)}"); }
        }

        Each(targets.Contains, "the records the targets change", mod =>
        {
            foreach (var rec in mod.EnumerateMajorRecords())
                if (rec is IQuestGetter) quests.TryAdd(rec.FormKey, new());
                else if (rec is IModeledGetter && rec is not IPlacedGetter && rec.FormKey.ModKey != mod.ModKey && bases.TryAdd(rec.FormKey, new())) types.Add(rec.Registration.GetterType);
        });
        if (bases.Count + quests.Count == 0) return new(failures.Count == 0, failures, [], 0, [], 0);

        var owners = bases.Keys.Concat(quests.Keys).Select(k => k.ModKey).ToHashSet();
        bool May(ISkyrimModGetter mod) => owners.Contains(mod.ModKey) || mod.ModHeader.MasterReferences.Any(m => owners.Contains(m.Master));
        Each(_ => true, "the records the targets change", mod =>
        {
            if (!May(mod)) return;
            bool target = targets.Contains(mod.ModKey.FileName.String);
            void Put<T>(Pair<T> p, T value) where T : class { p.With = value; if (!target) p.Without = value; }
            if (quests.Count > 0)
                foreach (var q in mod.EnumerateMajorRecords<IQuestGetter>())
                    if (quests.TryGetValue(q.FormKey, out var p)) Put(p, q.IsDeleted ? [] : Links(q));
            foreach (var t in types)
                foreach (var rec in mod.EnumerateMajorRecords(t))
                    if (bases.TryGetValue(rec.FormKey, out var p)) Put(p, rec.IsDeleted ? "" : ModelOf(rec));
        });
        // a record no plugin outside the targets holds is new: what uses it is placed by a target, and is counted there
        var changed = bases.Where(kv => kv.Value is { With: { } a, Without: { } b } && !a.Equals(b, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToHashSet();
        var linked = new HashSet<FormKey>();
        foreach (var p in quests.Values)
        {
            var links = new HashSet<FormKey>(p.With ?? []);
            links.SymmetricExceptWith(p.Without ?? []);
            linked.UnionWith(links);
        }
        if (changed.Count + linked.Count == 0) return new(failures.Count == 0, failures, [], 0, [], 0);

        owners = changed.Concat(linked).Select(k => k.ModKey).ToHashSet();
        var users = new Dictionary<FormKey, (FormKey Base, FormKey Parent)>();
        Each(_ => true, "the objects that use them", mod =>
        {
            foreach (var rec in mod.EnumerateMajorRecords<IPlacedGetter>())
            {
                var (b, parent) = rec switch
                {
                    IPlacedObjectGetter o => (o.Base.FormKey, o.EnableParent?.Reference.FormKey ?? FormKey.Null),
                    IPlacedNpcGetter n => (n.Base.FormKey, n.EnableParent?.Reference.FormKey ?? FormKey.Null),
                    IAPlacedTrapGetter t => (FormKey.Null, t.EnableParent?.Reference.FormKey ?? FormKey.Null),
                    _ => (FormKey.Null, FormKey.Null),
                };
                if (!rec.IsDeleted && (changed.Contains(b) || linked.Contains(parent))) users[rec.FormKey] = (b, parent);
                else users.Remove(rec.FormKey);
            }
        });
        var usedBases = users.Values.Where(u => changed.Contains(u.Base)).ToList();
        var switched = users.Values.Where(u => linked.Contains(u.Parent)).ToList();
        static List<string> Names(IEnumerable<FormKey> keys) => keys.Distinct().Select(k => k.ToString()).Order(StringComparer.OrdinalIgnoreCase).ToList();
        return new(failures.Count == 0, failures, Names(usedBases.Select(u => u.Base)), usedBases.Count, Names(switched.Select(u => u.Parent)), switched.Count);
    }

    static string ModelOf(IMajorRecordGetter rec) =>
        ((rec as IModeledGetter)?.Model?.File.ToString() ?? "").Replace('/', '\\').TrimStart('\\') is var s && s.StartsWith("meshes\\", StringComparison.OrdinalIgnoreCase) ? s[7..] : s;

    /// <summary>Every object a quest's scripts are handed: its script, alias-script and stage-script properties, one or a list, and
    /// the forced references of its aliases when it runs a script at all.</summary>
    internal static HashSet<FormKey> Links(IQuestGetter q)
    {
        var found = new HashSet<FormKey>();
        if (q.VirtualMachineAdapter is not { } vm) return found;
        void Of(IScriptEntryGetter script)
        {
            foreach (var p in script.Properties)
                if (p is IScriptObjectPropertyGetter o) found.Add(o.Object.FormKey);
                else if (p is IScriptObjectListPropertyGetter l) foreach (var x in l.Objects) found.Add(x.Object.FormKey);
        }
        foreach (var s in vm.Scripts) Of(s);
        foreach (var a in vm.Aliases) foreach (var s in a.Scripts) Of(s);
        foreach (var a in q.Aliases) if (a.ForcedReference.FormKeyNullable is { } f) found.Add(f);
        found.Remove(FormKey.Null);
        return found;
    }
}
