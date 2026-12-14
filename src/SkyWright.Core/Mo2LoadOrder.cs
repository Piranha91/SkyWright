using System.Text;
using System.Text.Unicode;

namespace SkyWright.Core;

// The active load order, read from an MO2 portable instance's profile files on disk, never from the USVFS; the priority model and the three profile files are in docs/architecture/mo2-instance.md.

/// <summary>The resolved active order plus any non-fatal problems — surfaced, not swallowed; <see cref="OrderedPaths"/> is in resolver winner order, highest priority last.</summary>
public sealed record Mo2OrderResult(
    IReadOnlyList<string> OrderedPaths, IReadOnlyList<string> Warnings, int ActiveCount)
{
    public int ResolvedCount => OrderedPaths.Count;
}

/// <summary>The MO2 profile's enabled/disabled composition, parsed from the three profile text files only, so it is cheap to re-read on demand; names are verbatim from the files.</summary>
public sealed record Mo2Composition(
    IReadOnlyList<string> EnabledMods,
    IReadOnlyList<string> DisabledMods,
    IReadOnlyList<string> OrderedPluginNames,
    IReadOnlySet<string> ActivePluginNames,
    IReadOnlyList<string> InactivePluginNames,
    IReadOnlyList<string> ImplicitPluginNames)
{
    /// <summary>Every mod folder of modlist.txt, enabled or disabled, in the file's own order (top = highest priority).</summary>
    public IReadOnlyList<string> ModsByPriority { get; init; } = [];
}

/// <summary>An MO2 profile text file is locked by another process right now — the sharing or lock violation only, which is a transient to retry; it derives from <see cref="IOException"/> so mid-write catches keep seeing it.</summary>
public sealed class ProfileUnreadableException : IOException
{
    /// <summary>The profile file that could not be read.</summary>
    public string ProfilePath { get; }

    public ProfileUnreadableException(string profilePath, Exception inner)
        : base($"the MO2 profile file '{System.IO.Path.GetFileName(profilePath)}' is held open by another process " +
               "right now, so the load order could not be read (MO2 holds these while it re-sorts). Nothing was " +
               "changed; run this again in a moment.", inner)
        => ProfilePath = profilePath;
}

/// <summary>One on-disk sighting of a plugin filename: its real path, a label for where it was found, and whether that source is enabled in the profile.</summary>
public sealed record PluginFileHit(string Path, string Where, bool Enabled);

public static class Mo2LoadOrder
{
    /// <summary>Test seam: raised with the profile folder on every <see cref="ReadComposition"/>, never for <see cref="Build"/>'s own parse; null in the product.</summary>
    internal static event Action<string>? CompositionRead;

    static readonly string[] PluginExts = PluginFile.Extensions;   // the one shared home (SkyWright.Core.PluginFile) — no divergent copy

    /// <summary>Read the active order from <paramref name="profileDir"/>'s three profile files, resolving each active plugin to its winning real path; the returned paths are in load order, winner last.</summary>
    public static Mo2OrderResult Build(string profileDir, string modsDir, string dataDir, string overwriteDir = "")
    {
        var warnings = new List<string>();

        // The enabled/disabled COMPOSITION (text files only — cheap). The diagnostic re-reads this same parse fresh.
        var comp = ParseComposition(profileDir, warnings);

        // filename → WINNING real path: overwrite first, then highest-priority enabled mod (first-seen wins), data folder as base.
        var winningPath = BuildFilenameMap(comp.EnabledMods, modsDir, dataDir, overwriteDir);
        var inactive = new HashSet<string>(comp.InactivePluginNames, StringComparer.OrdinalIgnoreCase);

        // loadorder.txt order → drop unchecked plugins; resolve the rest to their winning path (winner last).
        var orderedPaths = new List<string>(comp.OrderedPluginNames.Count);
        int active = 0;
        foreach (var name in comp.OrderedPluginNames)
        {
            if (inactive.Contains(name)) continue;                  // present-but-unchecked in MO2 → not loaded
            active++;
            if (winningPath.TryGetValue(name, out var path))
                orderedPaths.Add(path);
            else
                warnings.Add(NotProvided(name, overwriteDir));
        }

        return new Mo2OrderResult(orderedPaths, warnings, active);
    }

    /// <summary>The part of <see cref="NotProvided"/>'s sentence a reader can find it by.</summary>
    public const string NotProvidedMark = "(stale loadorder.txt?";

    /// <summary>The one sentence for an active plugin loadorder.txt lists that nothing switched on provides, so it is left
    /// out of the order (a switched-off folder's copy included: MO2 shows the game nothing from it). It names only the
    /// places actually searched: explicit-paths mode passes no overwrite dir.</summary>
    public static string NotProvided(string name, string overwriteDir)
    {
        var searchedPlaces = string.IsNullOrWhiteSpace(overwriteDir)
            ? "no enabled mod or the game Data folder"
            : "no enabled mod, the overwrite folder, or the game Data folder";
        return $"load order lists '{name}' but {searchedPlaces} provides it {NotProvidedMark} " +
               "trigger an MO2 refresh / re-sort so it re-writes the profile files).";
    }

    /// <summary>Parse the profile's enabled/disabled composition from the three profile text files; the diagnostic re-reads this fresh each call, and <see cref="Build"/> adds the physical-path resolution on top.</summary>
    public static Mo2Composition ReadComposition(string profileDir, List<string>? warnings = null)
    {
        CompositionRead?.Invoke(profileDir);
        return ParseComposition(profileDir, warnings);
    }

    /// <summary>The parse behind <see cref="ReadComposition"/>, which <see cref="Build"/> calls directly.</summary>
    static Mo2Composition ParseComposition(string profileDir, List<string>? warnings)
    {
        var enabled = new List<string>();
        var disabled = new List<string>();
        var byPriority = new List<string>();
        ParseModlist(Path.Combine(profileDir, "modlist.txt"), enabled, disabled, byPriority, warnings);

        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inactive = new List<string>();
        ParsePlugins(Path.Combine(profileDir, "plugins.txt"), active, inactive);
        var inactiveSet = new HashSet<string>(inactive, StringComparer.OrdinalIgnoreCase);

        var ordered = ReadLoadOrderNames(Path.Combine(profileDir, "loadorder.txt"), warnings);
        var implicitNames = new List<string>();
        foreach (var name in ordered)
            if (!active.Contains(name) && !inactiveSet.Contains(name))
                implicitNames.Add(name);                            // in the order, never in plugins.txt → force-loaded master/CC

        return new Mo2Composition(enabled, disabled, ordered, active, inactive, implicitNames) { ModsByPriority = byPriority };
    }

    /// <summary>modlist.txt to enabled and disabled mod folder names in file order (top = highest priority); a <c>…_separator</c> entry is skipped from both lists.</summary>
    static void ParseModlist(string modlistPath, List<string> enabled, List<string> disabled, List<string> byPriority, List<string>? warnings)
    {
        if (!File.Exists(modlistPath))
        {
            warnings?.Add($"modlist.txt not found at '{modlistPath}' — duplicate-name plugins cannot be priority-resolved.");
            return;
        }
        foreach (var raw in ReadProfileLines(modlistPath))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0 || line[0] == '#') continue;
            char marker = line[0];
            if (marker != '+' && marker != '-') continue;           // only +/- lines are mods
            var name = line[1..].Trim();
            if (name.Length == 0 || name.EndsWith("_separator", StringComparison.OrdinalIgnoreCase)) continue;
            (marker == '+' ? enabled : disabled).Add(name);
            byPriority.Add(name);
        }
    }

    /// <summary>Build filename to winning real path: overwrite, then enabled mods highest-priority first with the first sighting winning, then the game Data folder.</summary>
    static Dictionary<string, string> BuildFilenameMap(IReadOnlyList<string> enabledModsByPriority, string modsDir, string dataDir, string overwriteDir)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (fn, full) in EnumeratePlugins(overwriteDir))  // MO2's overwrite layer — beats every mod
            map[fn] = full;                                         // (map is empty here; plain set keeps the rule obvious)

        foreach (var mod in enabledModsByPriority)                  // highest priority first
        {
            var modRoot = Path.Combine(modsDir, mod);
            foreach (var (fn, full) in EnumeratePlugins(modRoot))
                if (!map.ContainsKey(fn)) map[fn] = full;           // first (highest-priority) wins
        }

        foreach (var (fn, full) in EnumeratePlugins(dataDir))       // base game / vanilla masters — lowest priority
            if (!map.ContainsKey(fn)) map[fn] = full;

        return map;
    }

    /// <summary>Top-level *.esp/.esm/.esl in one folder, as (filename, full path); silent on a missing or inaccessible folder, since a modlist entry can lack a real folder.</summary>
    static IEnumerable<(string fn, string full)> EnumeratePlugins(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) yield break;
        var opts = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true };
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(dir, "*.es*", opts); }
        catch { yield break; }
        foreach (var f in files)
        {
            var ext = Path.GetExtension(f);
            if (Array.Exists(PluginExts, e => e.Equals(ext, StringComparison.OrdinalIgnoreCase)))
                yield return (Path.GetFileName(f), f);
        }
    }

    /// <summary>plugins.txt to the active set (the <c>*</c> stripped) and the inactive list; the implicit masters are not listed there at all and are classified in <see cref="ReadComposition"/>.</summary>
    static void ParsePlugins(string pluginsPath, HashSet<string> active, List<string> inactive)
    {
        if (!File.Exists(pluginsPath)) return;
        foreach (var raw in ReadPluginsLines(pluginsPath))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (line[0] == '*') active.Add(line[1..].Trim());       // checked/active
            else inactive.Add(line);                                // listed without `*` → unchecked
        }
    }

    /// <summary>loadorder.txt to plugin filenames in load order, top to bottom being lowest to highest priority; a <c>#</c> header is skipped.</summary>
    static List<string> ReadLoadOrderNames(string loadOrderPath, List<string>? warnings)
    {
        var names = new List<string>();
        if (!File.Exists(loadOrderPath))
        {
            warnings?.Add($"loadorder.txt not found at '{loadOrderPath}' — cannot determine the active load order.");
            return names;
        }
        foreach (var raw in ReadProfileLines(loadOrderPath))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            names.Add(line);
        }
        return names;
    }

    /// <summary>modlist.txt and loadorder.txt use strict UTF-8, or the strict Unicode encoding named by a BOM.</summary>
    static string[] ReadProfileLines(string path)
    {
        var bytes = ReadProfile(path, File.ReadAllBytes);
        var encoding = UnicodeBoms.FirstOrDefault(e => bytes.AsSpan().StartsWith(e.Preamble)) ?? StrictUtf8;
        int start = encoding == StrictUtf8 ? (bytes.AsSpan().StartsWith(Utf8Bom) ? Utf8Bom.Length : 0) : encoding.Preamble.Length;
        try { return encoding.GetString(bytes, start, bytes.Length - start).Split('\n'); }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidOperationException($"The MO2 profile file '{Path.GetFileName(path)}' contains invalid {encoding.EncodingName} bytes; re-save it from MO2 before reading this load order.", ex);
        }
    }

    /// <summary>The system ANSI code page, which MO2 writes plugins.txt in (<c>QStringEncoder(System)</c>), decoding strictly so a byte the page does not assign throws; null where the system page is UTF-8 (65001), which the code-page provider leaves to the built-in UTF-8.</summary>
    static readonly Encoding? SystemAnsi = CodePagesEncodingProvider.Instance.GetEncoding(0) is { } page
        ? CodePagesEncodingProvider.Instance.GetEncoding(page.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
        : null;

    /// <summary>The BOMs that name plugins.txt's encoding, UTF-32 LE ahead of UTF-16 LE, whose BOM it starts with; each decodes strictly.</summary>
    static readonly Encoding[] UnicodeBoms =
    [
        new UTF32Encoding(bigEndian: false, byteOrderMark: true, throwOnInvalidCharacters: true),
        new UTF32Encoding(bigEndian: true, byteOrderMark: true, throwOnInvalidCharacters: true),
        new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true),
        new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true),
    ];

    static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    /// <summary>UTF-8 that throws on invalid bytes; it decodes only bytes already found valid, or a whole file where the system page is UTF-8.</summary>
    static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>plugins.txt's lines: a UTF-16/32 BOM names the encoding; otherwise, past any UTF-8 BOM, valid UTF-8 stays UTF-8, so a file that read before still does, and anything else is read in the system ANSI code page. Bytes that decode in neither, and an ANSI-read name holding a C1 control character, are refused in one sentence, never dropped or garbled.</summary>
    static string[] ReadPluginsLines(string path)
    {
        var bytes = ReadProfile(path, File.ReadAllBytes);
        Encoding? bom = null;
        foreach (var e in UnicodeBoms)
            if (bytes.AsSpan().StartsWith(e.Preamble)) { bom = e; break; }
        int start = bom?.Preamble.Length ?? (bytes.AsSpan().StartsWith(Utf8Bom) ? Utf8Bom.Length : 0);
        var body = bytes.AsSpan(start);
        var encoding = bom ?? (Utf8.IsValid(body) || SystemAnsi is null ? StrictUtf8 : SystemAnsi);

        string text;
        try { text = encoding.GetString(body); }
        catch (DecoderFallbackException ex)
        {
            if (bom is not null) throw MalformedAfterBom(path, bom);
            int at = Math.Clamp(ex.Index, 0, body.Length);
            throw Undecodable(path, body[..at].Count((byte)'\n') + 1);
        }
        var lines = new List<string>();
        using (var reader = new StringReader(text))
            while (reader.ReadLine() is { } line) lines.Add(line);

        // A name rule, not a decode failure: a single-byte page's best fit turns the bytes it does not assign into C1
        // controls (U+0080-U+009F), so a plugin name read in the ANSI page that holds one was most likely written in
        // another encoding, and is refused rather than read as a name nothing provides. Comment lines are ignored as
        // the parse ignores them; a file read as UTF-8 is not checked, so a valid UTF-8 file reads as it did before.
        if (ReferenceEquals(encoding, SystemAnsi))
            for (int i = 0; i < lines.Count; i++)
            {
                var name = lines[i].AsSpan().Trim();
                if (name.Length > 0 && name[0] != '#' && name.ContainsAnyInRange('\u0080', '\u009F'))
                    throw ControlCharacterName(path, i + 1);
            }
        return [.. lines];
    }

    /// <summary>The one sentence for a plugin name, read in the system ANSI code page, that holds a C1 control character.</summary>
    static InvalidDataException ControlCharacterName(string path, int line) => new(
        $"'{path}' line {line} names a plugin with a control character (U+0080 to U+009F), which usually means the file " +
        $"was written in another encoding than this system's ANSI code page ({SystemAnsi?.CodePage}), so SkyWright refuses " +
        "it rather than guess; let Mod Organizer 2 re-save plugins.txt (tick and untick any plugin) or rename that plugin, " +
        "and run this again.");

    /// <summary>The one sentence for a plugins.txt whose UTF-16 or UTF-32 BOM names an encoding its body is not valid in.</summary>
    static InvalidDataException MalformedAfterBom(string path, Encoding bom)
    {
        var name = bom.CodePage switch
        {
            1200 => "UTF-16 little-endian", 1201 => "UTF-16 big-endian",
            12000 => "UTF-32 little-endian", _ => "UTF-32 big-endian",
        };
        return new($"'{path}' starts with the byte-order mark of {name} but is not valid {name}, so its plugin names " +
                   "cannot be read; let Mod Organizer 2 rewrite the file (tick and untick any plugin) and run this again.");
    }

    /// <summary>The one sentence for a plugins.txt whose bytes decode in neither UTF-8 nor the system ANSI code page, at <paramref name="line"/>.</summary>
    static InvalidDataException Undecodable(string path, int line) => new(
        $"'{path}' line {line} is neither UTF-8 nor in this system's ANSI code page " +
        $"({SystemAnsi?.CodePage ?? 65001}), so a plugin name in it cannot be read; let Mod Organizer 2 rewrite the file " +
        "(tick and untick any plugin) and run this again.");

    /// <summary>A profile file's bytes, read under the same rule as the load order's reads (<see cref="ReadProfile{T}"/>): a
    /// file MO2 holds is a <see cref="ProfileUnreadableException"/> naming it.</summary>
    public static byte[] ReadProfileFile(string path) => ReadProfile(path, File.ReadAllBytes);

    /// <summary>Read one profile file, naming a LOCKED file as the transient it is; only the Win32 sharing and lock violations become <see cref="ProfileUnreadableException"/>, and every other fault keeps its own error.</summary>
    static T ReadProfile<T>(string path, Func<string, T> read)
    {
        try { return read(path); }
        catch (IOException ex) when (ex is not (FileNotFoundException or DirectoryNotFoundException)
                                     && (ex.HResult & 0xFFFF) is 32 or 33)   // ERROR_SHARING_VIOLATION / ERROR_LOCK_VIOLATION
        {
            throw new ProfileUnreadableException(path, ex);
        }
    }

    /// <summary>Locate every on-disk copy of a plugin filename across the WHOLE install — overwrite, every mod folder enabled, disabled or unlisted, and game Data — returning ALL hits rather than the first; <paramref name="filename"/> is reduced to a bare name.</summary>
    public static IReadOnlyList<PluginFileHit> LocatePlugin(
        string profileDir, string modsDir, string dataDir, string overwriteDir, string filename)
        => LocatePlugin(ReadComposition(profileDir), modsDir, dataDir, overwriteDir, filename);

    /// <summary>As the profileDir overload, but reusing a <see cref="Mo2Composition"/> the caller already parsed, so a scan pays the modlist parse once.</summary>
    public static IReadOnlyList<PluginFileHit> LocatePlugin(
        Mo2Composition comp, string modsDir, string dataDir, string overwriteDir, string filename)
    {
        var hits = new List<PluginFileHit>();
        var fn = Path.GetFileName(filename?.Trim() ?? "");
        if (fn.Length == 0) return hits;

        foreach (var (dir, where, enabled) in CandidateFolders(comp, modsDir, dataDir, overwriteDir))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            try { var p = Path.Combine(dir, fn); if (File.Exists(p)) hits.Add(new PluginFileHit(p, where, enabled)); }
            catch { /* an inaccessible candidate folder is simply not a hit — never a false 'found' */ }
        }
        return hits;
    }

    /// <summary>THE layer sequence a filename is searched across, in precedence order; written once because <see cref="LocatePlugin"/> and <see cref="AllPluginFileNames"/> must draw on the same set of places. The label identifies the layer and its state, never a remedy.</summary>
    static IEnumerable<(string dir, string where, bool enabled)> CandidateFolders(
        Mo2Composition comp, string modsDir, string dataDir, string overwriteDir)
    {
        yield return (overwriteDir, "overwrite", true);
        foreach (var mod in comp.EnabledMods) yield return (Path.Combine(modsDir, mod), $"mod '{mod}' (enabled)", true);
        foreach (var mod in comp.DisabledMods) yield return (Path.Combine(modsDir, mod), $"mod '{mod}' (DISABLED)", false);
        foreach (var dir in UnlistedModFolders(comp, modsDir))
            yield return (dir, $"mod '{Path.GetFileName(dir)}' (UNLISTED)", false);
        yield return (dataDir, "game Data", true);
    }

    /// <summary>Every plugin filename the install provides, walking <see cref="CandidateFolders"/> — the did-you-mean pool and the declared-master split's is-it-installed discriminant. It lists each folder, so it is read once per call and then asked many times.</summary>
    public static IReadOnlyCollection<string> AllPluginFileNames(
        Mo2Composition comp, string modsDir, string dataDir, string overwriteDir)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (dir, _, _) in CandidateFolders(comp, modsDir, dataDir, overwriteDir))
            foreach (var (fn, _) in EnumeratePlugins(dir))
                names.Add(fn);
        return names;
    }

    /// <summary>Mod folders that exist under <paramref name="modsDir"/> but that modlist.txt mentions in NEITHER list; one directory listing, and a missing or inaccessible ModsDir yields nothing.</summary>
    static IEnumerable<string> UnlistedModFolders(Mo2Composition comp, string modsDir)
    {
        if (string.IsNullOrWhiteSpace(modsDir) || !Directory.Exists(modsDir)) yield break;
        var listed = new HashSet<string>(comp.EnabledMods, StringComparer.OrdinalIgnoreCase);
        listed.UnionWith(comp.DisabledMods);
        IEnumerable<string> dirs;
        try { dirs = Directory.EnumerateDirectories(modsDir); }
        catch { yield break; }
        foreach (var dir in dirs)
            if (!listed.Contains(Path.GetFileName(dir)))
                yield return dir;
    }

    /// <summary>Split declared masters the active order does not satisfy into the two cases whose REMEDIES differ — <c>NotInstalled</c> (install it) and <c>InstalledButInactive</c> (enable it) — the ONE home for the split, discriminated by presence in <paramref name="installedPluginFiles"/>, which is what <see cref="AllPluginFileNames"/> returns.</summary>
    public static (IReadOnlyList<string> NotInstalled, IReadOnlyList<string> InstalledButInactive) SplitUnsatisfiedMasters(
        IReadOnlyCollection<string> installedPluginFiles, IEnumerable<string> unsatisfied)
    {
        var installed = new HashSet<string>(installedPluginFiles, StringComparer.OrdinalIgnoreCase);
        var notInstalled = new List<string>();
        var inactive = new List<string>();
        foreach (var m in unsatisfied)
        {
            // A name is reduced to its FILENAME before it is looked up; a blank one is installed nowhere.
            if (installed.Contains(Path.GetFileName(m?.Trim() ?? ""))) inactive.Add(m);
            else notInstalled.Add(m);
        }
        return (notInstalled, inactive);
    }
}
