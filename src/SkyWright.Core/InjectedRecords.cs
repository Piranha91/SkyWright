using System.Text.RegularExpressions;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

namespace SkyWright.Core;

// Injected records: a record carrying a master's FormID that the loaded master does not define. The game loads it as a
// new record in the master's FormID space (xEdit's "injected", Mutagen's IsInjected); the base game's own DLC masters
// ship such records on purpose. The errors sweep reports them, and says a build mismatch only when the headers do.

/// <summary>One injected record: the record, its catalog type and editorid, the master whose FormID space it sits in,
/// and the earliest other plugin in the order that carries the same id (null when this plugin is the first).
/// <paramref name="MissingBase"/> is a placed reference's base when no plugin defines it; <paramref name="LargeReferenceList"/>
/// names the worldspace whose large-reference list names the reference, or is null when none does.</summary>
public sealed record InjectedRecord(FormKey Record, string RecordType, string? EditorId, string Master, string? FirstCarrier,
                                    FormKey? MissingBase = null, string? LargeReferenceList = null);

/// <summary>A plugin's description names a version of <paramref name="Master"/> (<paramref name="PluginNames"/>) that the
/// loaded master's own description (<paramref name="MasterSays"/>) does not match.</summary>
public sealed record MasterBuildMismatch(string Master, string PluginNames, string MasterSays);

/// <summary>Which build of a master a plugin was made for, as far as the two headers' descriptions say. A plain-text
/// reading: the version a plugin names right after the master's name, against the first version in the master's own
/// description. No description, or no version in one, means no claim.</summary>
public static class MasterBuild
{
    static readonly Regex Version = new(@"\bv?(\d+(?:\.\d+)+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    const int NameToVersionReach = 60;

    /// <summary>The version <paramref name="pluginDescription"/> names right after the master's name (its filename stem,
    /// or the stem's part before " - "), or null.</summary>
    public static string? NamedFor(string? pluginDescription, string masterFileName)
    {
        if (string.IsNullOrWhiteSpace(pluginDescription)) return null;
        var stem = Path.GetFileNameWithoutExtension(masterFileName);
        foreach (var name in new[] { stem, stem.Split(" - ")[0] }.Distinct())
        {
            if (name.Length < 3) continue;
            int at = pluginDescription.IndexOf(name, StringComparison.OrdinalIgnoreCase);
            if (at < 0) continue;
            int from = at + name.Length;
            var tail = pluginDescription.Substring(from, Math.Min(NameToVersionReach, pluginDescription.Length - from));
            var m = Version.Match(tail);
            if (m.Success) return m.Groups[1].Value;
        }
        return null;
    }

    /// <summary>The first version in a master's own description, or null.</summary>
    public static string? Own(string? masterDescription)
    {
        if (string.IsNullOrWhiteSpace(masterDescription)) return null;
        var m = Version.Match(masterDescription);
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>True when one version is the other's line: equal, or one is a component prefix of the other (1.3 and 1.3.1).</summary>
    public static bool SameLine(string a, string b)
    {
        var x = a.Split('.'); var y = b.Split('.');
        for (int i = 0; i < Math.Min(x.Length, y.Length); i++)
            if (!int.TryParse(x[i], out var p) || !int.TryParse(y[i], out var q) || p != q) return false;
        return true;
    }

    /// <summary>The mismatch the two descriptions show, or null when they do not both name a version or the versions agree.</summary>
    public static MasterBuildMismatch? Compare(string? pluginDescription, string masterFileName, string? masterDescription)
    {
        var named = NamedFor(pluginDescription, masterFileName);
        var own = Own(masterDescription);
        return named is null || own is null || SameLine(named, own) ? null : new MasterBuildMismatch(masterFileName, named, own);
    }

    /// <summary>A plugin file's header description, or null when it has none or the header cannot be read.</summary>
    public static string? DescriptionOf(string? path)
    {
        if (path is null || !File.Exists(path)) return null;
        try
        {
            using var ov = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
            return ov.ModHeader.Description;
        }
        catch { return null; }
    }
}

/// <summary>The plain sentences the renders share for injected records.</summary>
public static class InjectedSentences
{
    // Placed types measured in game unlisted with no base (runs/2026-11-16-missing-base-lab): each loaded without crashing.
    static readonly HashSet<string> LoadsUnlisted = new(StringComparer.Ordinal) { "PlacedObject", "PlacedNpc", "PlacedTrap", "PlacedHazard" };

    /// <summary>What the game does with the record. A missing base is judged by what was measured in game (Skyrim SE
    /// 1.7.104, runs/2026-11-16-missing-base-lab): a REFR named in a large-reference list crashed its cell; unlisted REFR,
    /// ACHR, PGRE and PHZD references loaded; every other case is said to be not established.</summary>
    public static string Row(InjectedRecord r)
    {
        var id = $"{FormIdToken.Of(r.Record)} ({r.RecordType}{(string.IsNullOrEmpty(r.EditorId) ? "" : " '" + r.EditorId + "'")})";
        if (r.MissingBase is not { } b)
            return $"{id} is a new record " +
                   $"in {r.Master}'s FormID space: the loaded {r.Master} has no record with this id, so the game loads it as a new " +
                   $"record (xEdit calls this injected), not as an edit. Either it was added there on purpose, or it is an edit made " +
                   $"for another build of {r.Master}." +
                   (r.FirstCarrier is null ? "" : $" {r.FirstCarrier} carries it earlier in the order, so this plugin overrides that copy.");
        var what = $"it is a placed reference in {r.Master}'s FormID space that the loaded {r.Master} does not define, and its " +
                   $"base {FormIdToken.Of(b)} is defined by no plugin in the order";
        var fix = $" Remove the reference, or install the build of {r.Master} that defines both.";
        if (r.LargeReferenceList is { } w && r.RecordType == "PlacedObject")
            return $"{id} crashes the game when its cell loads: {what}, and {w}'s large-reference list names it, so the game " +
                   $"reads a base that does not exist while loading large references (measured in game, Skyrim SE 1.7.104)." +
                   $" Remove the reference and its large-reference entry, or install the build of {r.Master} that defines both.";
        if (r.LargeReferenceList is null && LoadsUnlisted.Contains(r.RecordType))
            return $"{id} has no base: {what}. No large-reference list names it, and in game such a reference " +
                   $"loads without crashing (measured: one exterior cell, Skyrim SE 1.7.104); it has no base, so it draws and does " +
                   $"nothing.{fix}";
        return $"{id} has no base: {what}." +
               (r.LargeReferenceList is { } lw ? $" {lw}'s large-reference list names it." : "") +
               $" Whether the game survives loading its cell is not established: it was measured for unlisted references of " +
               $"four placed types and for a listed REFR, not for this case.{fix}";
    }


    /// <summary>The build mismatch the headers show, and what to do about it.</summary>
    public static string Remedy(string plugin, MasterBuildMismatch m) =>
        $"{plugin}'s description names {Path.GetFileNameWithoutExtension(m.Master)} v{m.PluginNames}; the loaded {m.Master}'s " +
        $"description says v{m.MasterSays}. Its injected records look like edits made for v{m.PluginNames} that edit nothing " +
        $"in v{m.MasterSays}. Install {m.Master} v{m.PluginNames}, or a version of {plugin} made for v{m.MasterSays}.";
}
