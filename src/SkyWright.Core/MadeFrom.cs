namespace SkyWright.Core;

/// <summary>"Made from": what a plugin's copy of a record was made on top of. Two named rules, one owner each, both here:
/// <list type="bullet">
/// <item><see cref="BuiltOn"/>: the plugins a copy was built on, its masters (transitively) that hold the record. The
/// parent-record rule (<see cref="ParentDelta"/>, the coordinator's M1 ruling of 2026-11-30) measures a plugin's change to
/// each element against what those plugins together give for it, not against one of them.</item>
/// <item><see cref="Pole"/>: the newest of them, the one version the lost-edit check reads a plugin's whole copy against
/// (ruling R5, decisions 154 and 155) through houseCARL's whole-record delta, which takes one version to compare with.</item>
/// </list></summary>
public static class MadeFrom
{
    /// <summary>The plugins <paramref name="plugin"/> was built on for this record: those of <paramref name="touchers"/>
    /// (load order) below it that are in <paramref name="masters"/>, its transitive master closure, in load order; empty
    /// when none is, and the plugin then defines the record. A plugin not among the touchers reads them all.</summary>
    public static IReadOnlyList<string> BuiltOn(IReadOnlyList<string> touchers, string plugin, IReadOnlySet<string> masters)
    {
        int i = -1;
        for (int k = 0; k < touchers.Count; k++)
            if (string.Equals(touchers[k], plugin, StringComparison.OrdinalIgnoreCase)) { i = k; break; }
        var on = new List<string>();
        for (int j = 0; j < (i < 0 ? touchers.Count : i); j++)
            if (masters.Contains(touchers[j])) on.Add(touchers[j]);
        return on;
    }

    /// <summary>The lost-edit check's version to compare with: the newest of <see cref="BuiltOn"/>; null when the plugin
    /// defines the record.</summary>
    public static string? Pole(IReadOnlyList<string> touchers, string plugin, IReadOnlySet<string> masters) =>
        BuiltOn(touchers, plugin, masters) is { Count: > 0 } on ? on[^1] : null;

    /// <summary>Every plugin <paramref name="plugin"/> masters, directly or through its masters, read from the declared
    /// headers of this build (case-insensitive). A master that is not in the load order is listed but not followed.</summary>
    internal static IReadOnlySet<string> Closure(LoadOrderResolver.IndexView view, string plugin)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>();
        pending.Push(plugin);
        while (pending.TryPop(out var next))
        {
            if (view.OrderIndexOf(next) < 0) continue;
            bool excluded = view.ExcludedPlugins.ContainsKey(next);
            foreach (var master in view.DeclaredMasters(next, parseExcluded: excluded))
                if (seen.Add(master)) pending.Push(master);
        }
        return seen;
    }
}
