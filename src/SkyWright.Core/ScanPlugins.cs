using System.Text.Json;

namespace SkyWright.Core;

/// <summary>R93: one ticked mod in the record of a scan's plugin choice: the plugins of its folder the scan loaded
/// (<paramref name="Kept"/>), those it would have loaded that were unticked (<paramref name="LeftOut"/>), those it loaded
/// as if checked although MO2 has them off (<paramref name="SwitchedOn"/>), whether MO2 has the mod itself disabled
/// (<paramref name="ModOff"/>), and whether its folder holds loose files, which load whatever is ticked.</summary>
public sealed record ScanPluginsMod(string Mod, IReadOnlyList<string> Kept, IReadOnlyList<string> LeftOut, IReadOnlyList<string> SwitchedOn,
                                    bool ModOff, bool LooseFiles, IReadOnlyList<ScanPluginsUnseen>? Unseen = null)
{
    /// <summary>V1-2: the kept plugins the scan does not evaluate as this mod's (<see cref="ScanPluginsUnseen"/>); empty when none.</summary>
    public IReadOnlyList<ScanPluginsUnseen> NotSeen => Unseen ?? [];

    /// <summary>V1-2: the kept plugins the scan evaluates as this mod's: <see cref="Kept"/> less <see cref="NotSeen"/>.</summary>
    public IReadOnlyList<string> Checked => Kept.Where(p => !NotSeen.Any(u => string.Equals(u.Plugin, p, StringComparison.OrdinalIgnoreCase))).ToList();
}

/// <summary>V1-2: a plugin a ticked mod has and the scan loads by its name, which the scan still does not evaluate as the mod's.
/// <paramref name="Replaced"/>: the copy that loads is not the mod's but the one in <paramref name="Where"/> (MO2's overwrite
/// folder, "overwrite", or a mod of higher priority). Otherwise the mod's copy loads, but it replaces the copy in
/// <paramref name="Where"/> (a mod of lower priority, or "Data", the game's Data folder), which loads without the ticked
/// mods too, so the two load orders the scan compares both have the plugin.</summary>
public sealed record ScanPluginsUnseen(string Plugin, string Where, bool Replaced);

/// <summary>R93, R79, R96: the record of a scan's plugin choice and its words. runcontrol writes it once, in the combined
/// arm's candidate (provenance <see cref="Key"/>); the role, the scope sentence, the headline, the Start tab's words for a
/// ticked mod and the patch write all read it or say it by these rules, so none of them derives the choice again.</summary>
public static class ScanPlugins
{
    /// <summary>The candidate provenance key that holds the record.</summary>
    public const string Key = "plugins";

    /// <summary>V1-2: the key of a mod's <see cref="ScanPluginsMod.NotSeen"/> in the record, each {plugin, where, replaced}.</summary>
    public const string UnseenKey = "unseen";

    /// <summary>A ticked mod named for the modder: "Multi" as the profile has it; "Main.esp of Multi" with plugins left out;
    /// "Multi with Extra.esp, which MO2 has off" with plugins switched on; both, "Extra.esp and Main.esp of Multi, with
    /// Extra.esp, which MO2 has off". V1-2: only the plugins the scan evaluates as the mod's are named (<see
    /// cref="ScanPluginsMod.Checked"/>); the mod's name alone when it has none (<see cref="UnseenLines"/> says why).</summary>
    public static string Words(ScanPluginsMod m)
    {
        var seen = m.Checked;
        if (seen.Count == 0) return m.Mod;
        var on = m.SwitchedOn.Where(p => seen.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();
        return (m.LeftOut.Count > 0 || m.NotSeen.Count > 0, on.Count > 0) switch
        {
            (false, false) => m.Mod,
            (true, false) => $"{Names(seen)} of {m.Mod}",
            (false, true) => $"{m.Mod} with {Names(on)}, which MO2 has off",
            (true, true) => $"{Names(seen)} of {m.Mod}, with {Names(on)}, which MO2 has off",
        };
    }

    /// <summary>RB0-1, RB0c-2: the ticked mods a sentence about what a scan checked names, in <see cref="Words"/>, in the order
    /// ticked: each mod the record holds with a plugin the scan evaluates as its own (<see cref="ScanPluginsMod.Checked"/>),
    /// so a mod none of whose plugins was checked is never said to have been; every ticked mod when none qualifies (a scan
    /// with no record of a plugin choice). The scope sentence names mods by this rule; the Start tab's finished line by
    /// <see cref="ClashNamed"/>.</summary>
    public static List<string> Named(IReadOnlyList<string> ticked, IReadOnlyList<ScanPluginsMod> record)
    {
        var by = new Dictionary<string, ScanPluginsMod>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in record) by.TryAdd(r.Mod, r);
        var named = ticked.Where(m => by.TryGetValue(m, out var r) && r.Checked.Count > 0).ToList();
        return (named.Count > 0 ? named : ticked).Select(m => by.TryGetValue(m, out var r) ? Words(r) : m).ToList();
    }

    /// <summary>RW1-1, RW1-2, RW1-3: what the Start tab's finished line names, from a scan's record (never empty; a scan with
    /// no record names its ticks): each ticked mod the scan compared something of as the mod's own, in the order ticked, in
    /// <see cref="ClashWords"/>. Compared: a plugin it checks as the mod's; the mod's loose files, which load only with it (a
    /// mesh mod with no plugin is named; the record does not say whether they are meshes or only textures); the mod's own
    /// copy of a plugin it does not check, compared where a checked plugin's cells are (<see cref="UnseenLines"/>). When the
    /// record shows nothing of any ticked mod compared, one entry that says so of them all ("X (none of its plugins
    /// checked)"), never the ticks alone.</summary>
    public static List<string> ClashNamed(IReadOnlyList<string> ticked, IReadOnlyList<ScanPluginsMod> record)
    {
        var by = new Dictionary<string, ScanPluginsMod>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in record) by.TryAdd(r.Mod, r);
        bool anyChecked = record.Any(r => r.Checked.Count > 0);
        var named = ticked.Where(m => by.TryGetValue(m, out var r) && (r.Checked.Count > 0 || r.LooseFiles || anyChecked && r.NotSeen.Any(u => LoadsOnlyWith(r, u))))
                          .Select(m => ClashWords(by[m])).ToList();
        return named.Count > 0 ? named : [$"{Names(ticked)} (none of {(ticked.Count == 1 ? "its" : "their")} plugins checked)"];
    }

    /// <summary>RW1-1: a ticked mod named in a sentence about the clashes a scan counts as the mod's (the Start tab's finished
    /// line). A clash is the mod's when it names a checked plugin or is new with the mod; the mod's own copy of a plugin the
    /// scan does not check (one that replaces a lower mod's or the game's) and its loose files load only with the mod, so
    /// what they change is counted too, and the mod alone is named. <see cref="Words"/> otherwise: then nothing of the mod
    /// but its checked plugins differs between the two load orders ("Main.esp of Multi" with Extra.esp left out).</summary>
    public static string ClashWords(ScanPluginsMod m) => m.LooseFiles || m.NotSeen.Any(u => LoadsOnlyWith(m, u)) ? m.Mod : Words(m);

    /// <summary>RW1b-3: a plugin of the mod the scan loads but does not check, whose copy loads only in the load order with the
    /// mod: the mod's own copy (it replaces a lower one), or a copy in MO2's overwrite folder that the tick switched on (MO2 has
    /// it off, so the load order without the mod does not load it, round5/w1c/runs/rw3-choice).</summary>
    static bool LoadsOnlyWith(ScanPluginsMod m, ScanPluginsUnseen u) =>
        !u.Replaced || m.SwitchedOn.Contains(u.Plugin, StringComparer.OrdinalIgnoreCase);

    /// <summary>The results' line on the plugins checked, or null when every ticked mod was checked as the profile has it:
    /// "Checked only Main.esp of Multi." when a plugin was left out, "Checked Multi with Extra.esp, which MO2 has off."
    /// when one was switched on, "Checked none of Multi's plugins." when the scan evaluates none of the mod's; then why a
    /// kept plugin is not evaluated (<see cref="UnseenLines"/>, V1-2); and, only where a plugin was left out of a folder that
    /// holds loose files, that those still load (R96).</summary>
    public static string? Headline(IReadOnlyList<ScanPluginsMod> mods)
    {
        if (HeadlineLead(mods) is not { } lead) return null;
        var said = Said(mods);
        int loose = said.Count(m => m.LeftOut.Count > 0 && m.LooseFiles);
        // the whole record: only a mod with an unseen plugin gives a line, and whether any plugin is checked is the record's
        return lead + (UnseenLines(mods) is { Length: > 0 } why ? " " + why : "")
               + (loose == 0 ? "" : $" The loose files in {(loose == 1 ? "the mod's folder" : "those mods' folders")} still load.");
    }

    /// <summary>The first sentence of <see cref="Headline"/>, which plugins were checked ("Checked only Main.esp of Multi."),
    /// for a line too narrow for the whole headline; null when <see cref="Headline"/> is.</summary>
    public static string? HeadlineLead(IReadOnlyList<ScanPluginsMod> mods)
    {
        var said = Said(mods);
        if (said.Count == 0) return null;
        bool only = said.Any(m => (m.LeftOut.Count > 0 || m.NotSeen.Count > 0) && m.Checked.Count > 0);
        return $"Checked {(only ? "only " : "")}{string.Join("; ", said.Select(m => m.Checked.Count == 0 ? $"none of {m.Mod}'s plugins" : Words(m)))}.";
    }

    static List<ScanPluginsMod> Said(IReadOnlyList<ScanPluginsMod> mods) => mods.Where(m => m.LeftOut.Count > 0 || m.SwitchedOn.Count > 0 || m.NotSeen.Count > 0).ToList();

    /// <summary>V1-2: the one sentence for each plugin a ticked mod has that the scan loads by its name but does not evaluate
    /// as the mod's (<see cref="ScanPluginsMod.NotSeen"/>), joined by spaces; empty when there is none. The scope sentence
    /// and the headline both say it by this rule.</summary>
    public static string UnseenLines(IReadOnlyList<ScanPluginsMod> mods) => string.Join(" ", mods.SelectMany(m => m.NotSeen.Select(u =>
        UnseenClause(m, u) + (u.Replaced
            ? ", so this check cannot see it"
              + (m.SwitchedOn.Contains(u.Plugin, StringComparer.OrdinalIgnoreCase) ? "; this check loads that copy as if checked, which MO2 has off" : "") + "."
            // V1-2b: both load orders the scan compares have the plugin, so it is not one of the mod's checked plugins. B3 (measured
            // on a real scan, round5/b3/runs P and Q): its copy's objects are still compared, but only where the checked plugins'
            // cells are, so an object it places elsewhere is not; with no checked plugin, nowhere
            : mods.Any(x => x.Checked.Count > 0) ? ", so this check compares its objects only in the cells the checked plugins edit."
            : ", so this check does not compare it."))));

    /// <summary>RB3-2: each ticked mod's plugins the scan loads from the mod's own copy without evaluating them as the mod's
    /// (a copy that replaces a lower mod's or the game's Data's, which still loads without the mod): the mod's own, never
    /// "other" plugins. In the record's order; mods with none left out.</summary>
    public static List<(string Mod, List<string> Plugins)> OwnUnchecked(IReadOnlyList<ScanPluginsMod> mods) =>
        mods.Select(m => (m.Mod, m.NotSeen.Where(u => !u.Replaced).Select(u => u.Plugin).ToList())).Where(x => x.Item2.Count > 0).ToList();

    /// <summary>W1d (rule 5): a folder a plugin was read from, in a modder's words: MO2's overwrite folder, the game's Data
    /// folder, or the mod folder's own name. The one owner of these words.</summary>
    public static string WhereWords(string where) => where switch { "overwrite" => "MO2's overwrite folder", "Data" => "the game's Data folder", var w => w };

    /// <summary>V1-2: what happens to an unseen plugin of a ticked mod, without the consequence: "Main.esp of Multi is
    /// replaced by the copy in MO2's overwrite folder", "Main.esp of Multi replaces the Main.esp in Lower, which still loads
    /// without Multi". <see cref="UnseenLines"/> and the refusal of a scan that would check nothing of the ticked mods (RB0-6)
    /// both say it by this rule.</summary>
    public static string UnseenClause(ScanPluginsMod m, ScanPluginsUnseen u)
    {
        string where = WhereWords(u.Where);
        return u.Replaced ? $"{u.Plugin} of {m.Mod} is replaced by the copy in {where}"
                          : $"{u.Plugin} of {m.Mod} replaces the {u.Plugin} in {where}, which still loads without {m.Mod}";
    }

    /// <summary>RB0-6: what the modder can change so an unseen plugin's own copy is compared, or null when only another
    /// choice of mod helps (a copy in the game's Data folder): a copy in MO2's overwrite folder moved out of it; the mod whose
    /// lower copy still loads ticked too. RB0c-6: a higher mod's copy that wins needs both, the mod raised above it in MO2 and
    /// that mod ticked too: raised alone, the higher mod's copy still loads without the ticked mods; ticked alone, the scan
    /// checks the higher mod's copy, not this mod's.</summary>
    public static string? UnseenRemedy(ScanPluginsMod m, ScanPluginsUnseen u) => (u.Where, u.Replaced) switch
    {
        ("overwrite", _) => "move that copy out of MO2's overwrite folder",
        ("Data", _) => null,
        (var mod, true) => $"give {m.Mod} a higher priority than {mod} in MO2 and tick {mod} too",
        (var mod, false) => $"tick {mod} too",
    };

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
        static string? Str(JsonElement e, string k) => e.TryGetProperty(k, out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
        static List<ScanPluginsUnseen> Unseen(JsonElement e) => e.TryGetProperty(UnseenKey, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object && Str(x, "plugin") is not null && Str(x, "where") is not null)
               .Select(x => new ScanPluginsUnseen(Str(x, "plugin")!, Str(x, "where")!, Flag(x, "replaced"))).ToList()
            : new List<ScanPluginsUnseen>();
        foreach (var e in list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object))
            if (e.TryGetProperty("mod", out var mod) && mod.ValueKind == JsonValueKind.String)
                got.Add(new ScanPluginsMod(mod.GetString()!, Strs(e, "kept"), Strs(e, "leftOut"), Strs(e, "switchedOn"), Flag(e, "modOff"), Flag(e, "looseFiles"),
                                           Unseen(e)));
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
