using HarnessShared;
using SkyWright.Core;

namespace RunControl;

/// <summary>Item 59: the plugins ticked of a mod that has more than one. The entry's <c>selection.plugins</c> names, per
/// ticked mod, the plugins of its folder that load; a mod not named there loads all of its plugins, as before. A ticked
/// plugin loads with its archives and the whole folder's loose files; an unticked one is not in the load order, so its
/// archives (which load only beside a loaded plugin of their name) do not load. A choice that ticks every plugin of the
/// folder is the whole mod and is kept as no choice, so the two are one configuration. This is the rule's one owner.</summary>
public sealed class PluginChoice
{
    readonly Dictionary<string, (string Mod, HashSet<string> Ticked)> _byMod = new(StringComparer.OrdinalIgnoreCase);
    // R14: the plugins of the mods with a choice left unticked, by name, with the mod each is a plugin of
    readonly Dictionary<string, string> _untickedOf = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The mods with a choice, as the entry spells them, each with its ticked plugins in name order.</summary>
    public IEnumerable<(string Mod, List<string> Ticked)> Choices =>
        _byMod.Values.OrderBy(v => PyText.Lower(v.Mod), StringComparer.Ordinal)
                     .Select(v => (v.Mod, v.Ticked.OrderBy(PyText.Lower, StringComparer.Ordinal).ToList()));

    /// <summary>Reads and checks the entry's choice: each mod named is a ticked mod, each plugin named is a plugin file
    /// in that mod's folder, and at least one is ticked. A refusal names what to change.</summary>
    public static PluginChoice Read(Entry entry, IReadOnlyList<string> selectedMods, string modsDir, string profile)
    {
        var c = new PluginChoice();
        var raw = Py.DictOrEmpty(Py.DictOrEmpty(entry.Get("selection")).Get("plugins"));
        foreach (var (mod, value) in raw)
        {
            if (!selectedMods.Any(m => string.Equals(m, mod, StringComparison.OrdinalIgnoreCase)))
                throw new Refusal($"the plugin choice names {mod}, which is not a ticked mod of profile {profile}; tick the mod or leave it out of the choice.");
            var ticked = Py.Strs(value);
            if (ticked.Count == 0)
                throw new Refusal($"no plugin of {mod} is ticked; tick at least one of its plugins, or untick the mod.");
            var files = PluginFilesOf(modsDir, mod);
            foreach (string p in ticked)
                if (!files.Contains(p))
                    throw new Refusal($"{p} is not a plugin in the folder of {mod}; tick one of its plugins ({string.Join(", ", files.Order(StringComparer.OrdinalIgnoreCase))}).");
            var set = new HashSet<string>(ticked, StringComparer.OrdinalIgnoreCase);
            if (files.All(set.Contains)) continue;                 // every plugin ticked: the whole mod
            c._byMod[mod] = (mod, set);
            foreach (string p in files.Where(f => !set.Contains(f))) c._untickedOf.TryAdd(p, mod);
        }
        return c;
    }

    /// <summary>The plugin files in one mod folder, by name.</summary>
    public static HashSet<string> PluginFilesOf(string modsDir, string mod)
    {
        string folder = PyPath.Join(modsDir, mod);
        return Directory.Exists(folder)
            ? new HashSet<string>(Directory.GetFiles(folder).Where(PluginFiles.IsPlugin).Select(PyPath.Name), StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Whether a plugin loads, given the mod folder whose copy the view reads (null for the game's Data, the
    /// overwrite folder, or a folder not known). A plugin of a mod with a choice loads only when ticked; and a plugin is
    /// one name in the load order, so one the modder left unticked is left out by its name wherever the copy that would
    /// load sits (R14: a copy in overwrite, the game's Data or another mod does not bring it back in).</summary>
    public bool Keeps(string plugin, string? providerMod) =>
        (providerMod is null || !_byMod.TryGetValue(providerMod, out var c) || c.Ticked.Contains(plugin)) && !_untickedOf.ContainsKey(plugin);

    /// <summary>The mod with a choice that <paramref name="plugin"/> is a plugin of and was left unticked in; null when none.</summary>
    public string? UntickedIn(string plugin) => _untickedOf.TryGetValue(plugin, out var m) ? m : null;

    /// <summary>The choice as the resolve result and the preparation key record it: {mod: [ticked plugins]}, in name order;
    /// empty when every ticked mod loads all of its plugins.</summary>
    public PyDict ToDict()
    {
        var d = new PyDict();
        foreach (var (mod, ticked) in Choices) d[mod] = Py.Objs(ticked);
        return d;
    }
}
