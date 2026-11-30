namespace SkyWright.Core;

/// <summary>"Made from": the version of a record a plugin was made on top of. The one owner of the rule in SkyWright (ruling
/// R5, decisions 154 and 155): the lost-edit check reads each version's own changes against it, and the parent-record
/// rule (ParentDelta) takes each plugin's changes against it.</summary>
public static class MadeFrom
{
    /// <summary>What <paramref name="plugin"/> was made from on this record: the last of <paramref name="touchers"/> (load
    /// order) below it that is in <paramref name="masters"/>, its transitive master closure; null when none is, and the
    /// plugin then defines the record.</summary>
    public static string? Pole(IReadOnlyList<string> touchers, string plugin, IReadOnlySet<string> masters)
    {
        int i = -1;
        for (int k = 0; k < touchers.Count; k++)
            if (string.Equals(touchers[k], plugin, StringComparison.OrdinalIgnoreCase)) { i = k; break; }
        for (int j = (i < 0 ? touchers.Count : i) - 1; j >= 0; j--)
            if (masters.Contains(touchers[j])) return touchers[j];
        return null;
    }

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
