namespace SkyWright.Core;

/// <summary>R84: which of a mod's plugins an MO2 profile loads, the one rule the Start tab and the scan both call. What the
/// profile loads is loadorder.txt less what plugins.txt leaves unchecked. The plugins the game loads whatever the Plugins
/// tab says (Skyrim.esm, Update.esm, the DLC masters, the Creation Club files) enter the order as names loadorder.txt holds
/// and plugins.txt never lists (<see cref="Mo2Composition.ImplicitPluginNames"/>), so a mod that ships one of them (a
/// cleaned Update.esm) has that plugin loaded whatever its box says (R80).</summary>
public static class ProfilePlugins
{
    /// <summary>The plugins the profile loads, by name.</summary>
    public static HashSet<string> Loads(Mo2Composition comp) =>
        comp.OrderedPluginNames.Except(comp.InactivePluginNames, StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>R80: the plugins the game loads whatever MO2's Plugins tab says, by name.</summary>
    public static HashSet<string> AlwaysLoaded(Mo2Composition comp) => comp.ImplicitPluginNames.ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>A ticked mod's plugins as they start, which is what the profile loads of it: for a mod MO2 has enabled, the
    /// plugins the profile loads (<paramref name="loads"/>; every plugin when that is not known); for one it has disabled,
    /// every plugin, as switching it on loads them all (R13, R77).</summary>
    public static HashSet<string> ShownTicked(IEnumerable<string> plugins, bool modEnabled, IReadOnlySet<string>? loads) =>
        plugins.Where(p => !modEnabled || loads is null || loads.Contains(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>R80: the one sentence for leaving out a plugin the game always loads.</summary>
    public static string AlwaysLoadedWhy(string plugin, string? mod = null) =>
        $"{plugin}{(mod is null ? "" : " of " + mod)} is loaded by the game whatever MO2's Plugins tab says, so it cannot be left out";
}
