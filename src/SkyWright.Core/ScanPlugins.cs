using System.Text.Json;

namespace SkyWright.Core;

/// <summary>R93: one ticked mod in the record of a scan's plugin choice: the plugins of its folder the scan loaded
/// (<paramref name="Kept"/>), those it would have loaded that were unticked (<paramref name="LeftOut"/>), those it loaded
/// as if checked although MO2 has them off (<paramref name="SwitchedOn"/>), whether MO2 has the mod itself disabled
/// (<paramref name="ModOff"/>), and whether its folder holds loose files, which load whatever is ticked.</summary>
public sealed record ScanPluginsMod(string Mod, IReadOnlyList<string> Kept, IReadOnlyList<string> LeftOut, IReadOnlyList<string> SwitchedOn,
                                    bool ModOff, bool LooseFiles);

/// <summary>R93, R79, R96: the record of a scan's plugin choice and its words. runcontrol writes it once, in the combined
/// arm's candidate (provenance <see cref="Key"/>); the role, the scope sentence, the headline, the Start tab's words for a
/// ticked mod and the patch write all read it or say it by these rules, so none of them derives the choice again.</summary>
public static class ScanPlugins
{
    /// <summary>The candidate provenance key that holds the record.</summary>
    public const string Key = "plugins";

    /// <summary>A ticked mod named for the modder: "Multi" as the profile has it; "Main.esp of Multi" with plugins left out;
    /// "Multi with Extra.esp, which MO2 has off" with plugins switched on; both, "Extra.esp and Main.esp of Multi, with
    /// Extra.esp, which MO2 has off".</summary>
    public static string Words(ScanPluginsMod m) => (m.LeftOut.Count > 0, m.SwitchedOn.Count > 0) switch
    {
        (false, false) => m.Mod,
        (true, false) => $"{Names(m.Kept)} of {m.Mod}",
        (false, true) => $"{m.Mod} with {Names(m.SwitchedOn)}, which MO2 has off",
        (true, true) => $"{Names(m.Kept)} of {m.Mod}, with {Names(m.SwitchedOn)}, which MO2 has off",
    };

    /// <summary>The results' line on the plugins checked, or null when every ticked mod was checked as the profile has it:
    /// "Checked only Main.esp of Multi." when a plugin was left out, "Checked Multi with Extra.esp, which MO2 has off."
    /// when one was switched on; and, only where a plugin was left out of a folder that holds loose files, that those
    /// still load (R96).</summary>
    public static string? Headline(IReadOnlyList<ScanPluginsMod> mods)
    {
        var said = mods.Where(m => m.LeftOut.Count > 0 || m.SwitchedOn.Count > 0).ToList();
        if (said.Count == 0) return null;
        int loose = said.Count(m => m.LeftOut.Count > 0 && m.LooseFiles);
        return $"Checked {(said.Any(m => m.LeftOut.Count > 0) ? "only " : "")}{string.Join("; ", said.Select(Words))}."
               + (loose == 0 ? "" : $" The loose files in {(loose == 1 ? "the mod's folder" : "those mods' folders")} still load.");
    }

    /// <summary>R96: a plugin box's tip, the same words for a plugin MO2 has on and one it has off: what ticking does, and
    /// that unticked it leaves with its archives (archives load only beside a loaded plugin of their name), with the loose
    /// files clause only for a folder that holds loose files.</summary>
    public static string TickTip(string plugin, bool offInMo2, bool looseFiles) =>
        (offInMo2 ? $"MO2 has {plugin} unchecked in its Plugins tab (or the profile's load order does not list it), so it starts unticked; ticked, this scan loads it as if checked there; unticked"
                  : $"check {plugin} with the mod; unticked")
        + ", it is left out of the scan's load order with its archives" + (looseFiles ? ", but the loose files in the mod's folder still load" : "");

    /// <summary>Whether a mod folder holds loose files: any file in a folder under it (meshes, textures, scripts); a file
    /// at the folder's top (a plugin, an archive, a readme) is not one. False when the folder cannot be read.</summary>
    public static bool HasLooseFiles(string modDir)
    {
        try { return Directory.Exists(modDir) && Directory.EnumerateDirectories(modDir).Any(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).Any()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The record as a candidate's provenance holds it (the provenance object, or its <see cref="Key"/> array);
    /// empty when it has none (a scan of mods as the profile has them, or one not made by SkyWright).</summary>
    public static List<ScanPluginsMod> Read(JsonElement provenance)
    {
        var got = new List<ScanPluginsMod>();
        var list = provenance;
        if (provenance.ValueKind == JsonValueKind.Object && !provenance.TryGetProperty(Key, out list)) return got;
        if (list.ValueKind != JsonValueKind.Array) return got;
        static List<string> Strs(JsonElement e, string k) => e.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : new List<string>();
        static bool Flag(JsonElement e, string k) => e.TryGetProperty(k, out var b) && b.ValueKind == JsonValueKind.True;
        foreach (var e in list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object))
            if (e.TryGetProperty("mod", out var mod) && mod.ValueKind == JsonValueKind.String)
                got.Add(new ScanPluginsMod(mod.GetString()!, Strs(e, "kept"), Strs(e, "leftOut"), Strs(e, "switchedOn"), Flag(e, "modOff"), Flag(e, "looseFiles")));
        return got;
    }

    /// <summary>Names in the record's order: "A", "A and B", "A, B and C".</summary>
    public static string Names(IReadOnlyList<string> n) => n.Count switch
    {
        0 => "",
        1 => n[0],
        _ => string.Join(", ", n.Take(n.Count - 1)) + " and " + n[^1],
    };
}
