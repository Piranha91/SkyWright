using HarnessShared;
using SkyWright.Core;

namespace RunControl;

/// <summary>Item 59: the plugins ticked of a mod that has more than one. The entry's <c>selection.plugins</c> names, per
/// ticked mod, the plugins of its folder that load; a mod not named there loads all of its plugins, as before. A ticked
/// plugin loads with its archives and the whole folder's loose files; an unticked one is not in the load order, so its
/// archives (which load only beside a loaded plugin of their name) do not load. A choice that ticks every plugin of the
/// folder is the whole mod and is kept as no choice, so the two are one configuration. This is the rule's one owner.
/// R13: what the ticks say is what loads. A mod's boxes start as MO2's Plugins tab has them, so the choice that matches
/// what the profile loads of the mod is no choice; a ticked plugin it does not load (of a mod MO2 has enabled) is loaded as
/// if checked, at its own place in loadorder.txt, as MO2 places it when the box is checked there.</summary>
public sealed class PluginChoice
{
    readonly Dictionary<string, (string Mod, HashSet<string> Ticked)> _byMod = new(StringComparer.OrdinalIgnoreCase);
    // R14: the plugins of the mods with a choice left unticked, by name, with the mod each is a plugin of
    readonly Dictionary<string, string> _untickedOf = new(StringComparer.OrdinalIgnoreCase);
    // R13: the ticked plugins MO2 has unchecked, loaded as if checked; and every plugin each ticked mod shows ticked
    readonly HashSet<string> _checksOn = new(StringComparer.OrdinalIgnoreCase);
    readonly List<(string Mod, string Plugin)> _shownTicked = new();

    /// <summary>The mods with a choice, as the entry spells them, each with its ticked plugins in name order.</summary>
    public IEnumerable<(string Mod, List<string> Ticked)> Choices =>
        _byMod.Values.OrderBy(v => PyText.Lower(v.Mod), StringComparer.Ordinal)
                     .Select(v => (v.Mod, v.Ticked.OrderBy(PyText.Lower, StringComparer.Ordinal).ToList()));

    /// <summary>Reads and checks the entry's choice: each mod named is a ticked mod, each plugin named is a plugin file
    /// in that mod's folder, and at least one is ticked. A refusal names what to change. <paramref name="profileLoads"/>
    /// is what the profile loads (loadorder.txt less what plugins.txt leaves unchecked; null: every plugin) and
    /// <paramref name="enabledMods"/> what modlist.txt enables: a mod MO2 has enabled shows ticked only the plugins the
    /// profile loads; one it has disabled shows every plugin ticked, as switching it on loads them all.</summary>
    public static PluginChoice Read(Entry entry, IReadOnlyList<string> selectedMods, string modsDir, string profile,
                                    IEnumerable<string>? profileLoads = null, IEnumerable<string>? enabledMods = null,
                                    IEnumerable<string>? alwaysLoaded = null)
    {
        var always = new HashSet<string>(alwaysLoaded ?? [], StringComparer.OrdinalIgnoreCase);
        var c = new PluginChoice();
        var loads = profileLoads is null ? null : new HashSet<string>(profileLoads, StringComparer.OrdinalIgnoreCase);
        var enabled = new HashSet<string>(enabledMods ?? [], StringComparer.OrdinalIgnoreCase);
        var chosen = new Dictionary<string, (string Mod, HashSet<string> Set)>(StringComparer.OrdinalIgnoreCase);
        var raw = Py.DictOrEmpty(Py.DictOrEmpty(entry.Get("selection")).Get("plugins"));
        foreach (var (mod, value) in raw)
        {
            if (!selectedMods.Any(m => string.Equals(m, mod, StringComparison.OrdinalIgnoreCase)))
                throw new ChoiceRefusal($"the plugin choice names {mod}, which is not a ticked mod of profile {profile}; tick the mod or leave it out of the choice.");
            var ticked = Py.Strs(value);
            if (ticked.Count == 0)
                throw new ChoiceRefusal($"no plugin of {mod} is ticked; tick at least one of its plugins, or untick the mod.");
            var files = PluginFilesOf(modsDir, mod);
            foreach (string p in ticked)
                if (!files.Contains(p))
                    throw new ChoiceRefusal($"{p} is not a plugin in the folder of {mod}; tick one of its plugins ({string.Join(", ", files.Order(StringComparer.OrdinalIgnoreCase))}).");
            // R80: a plugin the game always loads cannot be left out of a mod that is ticked
            if (files.Where(always.Contains).FirstOrDefault(p => !ticked.Contains(p, StringComparer.OrdinalIgnoreCase)) is { } kept)
                throw new ChoiceRefusal(ProfilePlugins.AlwaysLoadedWhy(kept, mod) + "; tick it.");
            chosen[mod] = (mod, new HashSet<string>(ticked, StringComparer.OrdinalIgnoreCase));
        }
        foreach (string sm in selectedMods)
        {
            var files = PluginFilesOf(modsDir, sm);
            bool isEnabled = enabled.Contains(sm);
            var asMo2 = ProfilePlugins.ShownTicked(files, isEnabled, loads);   // R84: the rule's one owner, as the Start tab calls it
            var (mod, set) = chosen.TryGetValue(sm, out var ch) ? ch : (sm, asMo2);
            foreach (string p in set.OrderBy(PyText.Lower, StringComparer.Ordinal)) c._shownTicked.Add((mod, p));
            if (set.SetEquals(asMo2)) continue;                    // the mod as MO2 has it (every plugin, when none is unchecked)
            c._byMod[mod] = (mod, set);
            foreach (string p in files.Where(f => !set.Contains(f))) c._untickedOf.TryAdd(p, mod);
            if (isEnabled && loads is not null) c._checksOn.UnionWith(set.Where(p => !loads.Contains(p)));
        }
        return c;
    }

    /// <summary>R13: whether <paramref name="plugin"/> is ticked although the profile does not load it, so it loads as if
    /// checked (at its loadorder.txt place; one loadorder.txt does not list cannot be placed and is refused).</summary>
    public bool ChecksOn(string plugin) => _checksOn.Contains(plugin);

    /// <summary>R13: every plugin each ticked mod shows ticked (its choice, or MO2's checked plugins of it), mod by mod.</summary>
    public IReadOnlyList<(string Mod, string Plugin)> ShownTicked => _shownTicked;

    /// <summary>The plugin files in one mod folder, by name (SkyWright.Core says which files those are).</summary>
    public static HashSet<string> PluginFilesOf(string modsDir, string mod) =>
        new(SkyWright.Core.PluginFile.NamesIn(PyPath.Join(modsDir, mod)), StringComparer.OrdinalIgnoreCase);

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
