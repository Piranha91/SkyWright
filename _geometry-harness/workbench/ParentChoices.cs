using Mutagen.Bethesda.Plugins;
using SkyWright.Core;

namespace Workbench;

/// <summary>The choices one write sends (<c>parent_takes</c>): the takes, and the version of each record's choices when they
/// were read, so the write clears only what it sent (<see cref="ParentChoices.Written"/>).</summary>
internal sealed record SentChoices(WriteTarget Target, IReadOnlyList<ParentTake> Takes, IReadOnlyDictionary<FormKey, long> Versions)
{
    internal static SentChoices None(WriteTarget target) => new(target, Array.Empty<ParentTake>(), new Dictionary<FormKey, long>());
}

/// <summary>The modder's choices for the parent records a write carries, made in the record conflict view: held per write
/// target (the load order) and record, never per patch file name, so every write the app makes of the staged edits (the
/// commit, a nudge trial, a batch proof, a repair) carries the same choices, and another profile's write carries none.
/// They are cleared when the scene changes (<see cref="Clear"/>), and after the commit only those that write sent.</summary>
internal static class ParentChoices
{
    static readonly object Gate = new();
    static readonly Dictionary<(WriteTarget Target, FormKey Record), (IReadOnlyList<ParentTake> Takes, long Version)> Held = new();
    static long _clock;

    /// <summary>INTERIM (until the core reports the parents a write carries as data, board 20:07:48): the parent records a
    /// write of these edited records carries, as the open scene can tell; a take for a record the write does not carry is
    /// refused by the write, so it is not sent. Null (no scene): every choice for the target is sent.</summary>
    internal static Func<IEnumerable<FormKey>, IReadOnlyCollection<FormKey>>? CarriedOf { get; set; }

    /// <summary>Raised when any choice is offered, dropped or cleared (the count beside Write patch follows it).</summary>
    internal static event Action? Changed;

    /// <summary>The view's choices for <paramref name="record"/> in <paramref name="target"/>'s load order, replacing the
    /// earlier ones for that record (an empty list removes them).</summary>
    internal static void Offer(WriteTarget target, FormKey record, IReadOnlyList<ParentTake> takes)
    {
        lock (Gate)
        {
            if (takes.Count == 0) Held.Remove((target, record));
            else Held[(target, record)] = (takes.ToList(), ++_clock);
        }
        Changed?.Invoke();
    }

    /// <summary>The choices held for one record.</summary>
    internal static IReadOnlyList<ParentTake> Of(WriteTarget target, FormKey record)
    {
        lock (Gate) return Held.TryGetValue((target, record), out var h) ? h.Takes : Array.Empty<ParentTake>();
    }

    /// <summary>What a write of <paramref name="edited"/> into <paramref name="target"/>'s load order sends: the choices for
    /// the records it carries (<see cref="CarriedOf"/>), with their versions.</summary>
    internal static SentChoices ForWrite(WriteTarget target, IEnumerable<FormKey>? edited)
    {
        var carried = edited is not null && CarriedOf is { } of ? of(edited) : null;
        lock (Gate)
        {
            var mine = Held.Where(kv => kv.Key.Target == target && (carried is null || carried.Contains(kv.Key.Record))).ToList();
            return new SentChoices(target, mine.SelectMany(kv => kv.Value.Takes).ToList(), mine.ToDictionary(kv => kv.Key.Record, kv => kv.Value.Version));
        }
    }

    /// <summary>After a write that put <paramref name="sent"/> into its patch: those choices are cleared, each record's only
    /// when nothing changed it since it was read (a choice made in an open view while the write ran stays).</summary>
    internal static void Written(SentChoices sent)
    {
        lock (Gate)
            foreach (var (record, version) in sent.Versions)
                if (Held.TryGetValue((sent.Target, record), out var h) && h.Version == version) Held.Remove((sent.Target, record));
        Changed?.Invoke();
    }

    /// <summary>Every choice is forgotten: the scene closed or another one opened (its load order may differ).</summary>
    internal static void Clear()
    {
        lock (Gate) Held.Clear();
        Changed?.Invoke();
    }

    /// <summary>The takes as the tools' <c>parent_takes</c> rows.</summary>
    internal static List<Dictionary<string, object?>> Wire(IEnumerable<ParentTake> takes) =>
        takes.Select(t => new Dictionary<string, object?> { ["formid"] = t.Record.ToString(), ["property"] = t.Property, ["plugin"] = t.Plugin }).ToList();
}
