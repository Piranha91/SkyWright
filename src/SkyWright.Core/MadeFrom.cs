namespace SkyWright.Core;

/// <summary>"Made from": what a plugin's copy of a record was made on top of. Two named rules, one owner each, both here:
/// <list type="bullet">
/// <item><see cref="BuiltOn"/>: the plugins a copy was built on, its masters (transitively) that hold the record. The
/// parent-record rule (<see cref="ParentDelta"/>, the coordinator's M1 ruling of 2026-11-30) measures a plugin's change to
/// each element against what those plugins together give for it, not against one of them.</item>
/// <item><see cref="Pole"/>: the newest of them, the one version houseCARL's whole-record delta compares a copy with. The
/// lost-edit check reads that delta only on fields every plugin in <see cref="BuiltOn"/> holds alike (there the pole's
/// value is what they give together) and does not judge the rest (LostEditRule.Disagreeing: the final review's SF4), so
/// the check and the parent rule measure a plugin's change the same way.</item>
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

    /// <summary>The plugins whose copies count as providers of a record, the one predicate the parent rule and the lost-edit
    /// check share (the final review's SF5): <paramref name="touchers"/> in load order without the partial-form copies
    /// (<paramref name="partial"/>, by position), which contribute none of their data; a record only one plugin holds keeps it.</summary>
    public static IReadOnlyList<string> FullCopies(IReadOnlyList<string> touchers, Func<int, bool> partial)
    {
        var full = new List<string>(touchers.Count);
        for (int i = 0; i < touchers.Count; i++)
            if (touchers.Count == 1 || !partial(i)) full.Add(touchers[i]);
        return full;
    }

    /// <summary>The lost-edit check's version to compare with: the newest of <see cref="BuiltOn"/>; null when the plugin
    /// defines the record.</summary>
    public static string? Pole(IReadOnlyList<string> touchers, string plugin, IReadOnlySet<string> masters) =>
        BuiltOn(touchers, plugin, masters) is { Count: > 0 } on ? on[^1] : null;

    /// <summary>The transitive master closure, the one owner of it (the review's S6): every plugin <paramref name="plugin"/>
    /// masters, directly or through its masters, from each plugin's header (<paramref name="direct"/>: its masters, or null
    /// when its header could not be read or it is not in the order; case-insensitive). Blind when any header on the way
    /// could not be read: the closure may then miss masters. The lost-edit check (RecordClashRule.Masters) and the
    /// parent-record rule both read it.</summary>
    public static (IReadOnlySet<string> Closure, bool Blind) Masters(string plugin, Func<string, IReadOnlyList<string>?> direct)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var first = direct(plugin);
        bool blind = first is null;
        var stack = new Stack<string>(first ?? Array.Empty<string>());
        while (stack.Count > 0)
        {
            var m = stack.Pop();
            if (!seen.Add(m)) continue;
            var next = direct(m);
            if (next is null) blind = true;
            else foreach (var n in next) stack.Push(n);
        }
        return (seen, blind);
    }

    /// <summary><see cref="Masters"/> read from the declared headers of this build. A master not in the load order is
    /// listed but not followed (blind): it holds no copy of any record here, so the parent-record rule reads what a plugin
    /// knew among the providers from its other masters.</summary>
    internal static IReadOnlySet<string> Closure(LoadOrderResolver.IndexView view, string plugin) =>
        Masters(plugin, p => view.OrderIndexOf(p) < 0 ? null
                             : view.DeclaredMasters(p, parseExcluded: view.ExcludedPlugins.ContainsKey(p)).ToList()).Closure;
}
