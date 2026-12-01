using Mutagen.Bethesda.Plugins;

namespace Workbench;

/// <summary>The edit scene's Write to choice: a new patch (null) or an existing plugin, chosen for one set of staged
/// objects. When that set changes the choice goes back to a new patch, so a plugin picked for some objects is never the
/// destination of others the modder staged after picking it.</summary>
internal sealed class WriteToChoice
{
    HashSet<FormKey> _for = new();

    /// <summary>The existing plugin chosen, or null for a new patch.</summary>
    internal string? Plugin { get; private set; }

    /// <summary>The modder chose <paramref name="plugin"/> (null: a new patch) with <paramref name="staged"/> staged.</summary>
    internal void Choose(string? plugin, IEnumerable<FormKey> staged)
    {
        Plugin = plugin;
        _for = staged.ToHashSet();
    }

    /// <summary>The staged objects are now <paramref name="staged"/>: true when that changed the choice back to a new patch.</summary>
    internal bool Follow(IEnumerable<FormKey> staged)
    {
        if (Plugin is null || _for.SetEquals(staged)) return false;
        Plugin = null;
        _for = new();
        return true;
    }

    /// <summary>The one sentence said when the choice went back to a new patch.</summary>
    internal static string Reset(string plugin) =>
        $"Write to is back to a new patch, because the staged objects changed after {plugin} was chosen; choose it again if it should take them.";
}
