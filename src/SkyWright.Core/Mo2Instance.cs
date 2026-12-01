namespace SkyWright.Core;

// Derive the four load-order roots from ONE path — the MO2 instance folder — out of its ModOrganizer.ini; the derivation and the QSettings quirks are in docs/architecture/mo2-instance.md.

/// <summary>The four load-order roots derived from an MO2 instance folder, plus the active profile name and game root; feed them straight to <see cref="Mo2LoadOrder.Build"/>.</summary>
public sealed record Mo2InstancePaths(
    string InstanceDir, string ProfileName, string ProfileDir, string ModsDir, string DataDir, string GamePath, string OverwriteDir)
{
    public IReadOnlyList<string> InstanceRoots { get; init; } = Array.Empty<string>();
}

/// <summary>The independently configurable MO2 folders, without choosing a profile or a game. BaseDir is null only
/// when an invalid base_directory is unused because all three folders have their own absolute paths.</summary>
public sealed record Mo2FolderPaths(string InstanceDir, string? BaseDir, string ModsDir, string ProfilesDir, string OverwriteDir)
{
    public string[] InstanceRoots => BaseDir is { } root
        ? new[] { InstanceDir, root }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray() : new[] { InstanceDir };
}

public static class Mo2Instance
{
    public const string IniFileName = "ModOrganizer.ini";

    /// <summary>The ModOrganizer.ini path for an instance folder (the file the freshness check stats for a profile switch).</summary>
    public static string IniPath(string instanceDir) => Path.Combine(instanceDir, IniFileName);

    /// <summary>Derive the load-order roots from an instance folder, or THROW naming what is missing; use <see cref="Validate"/> for the problems without an exception.</summary>
    public static Mo2InstancePaths Resolve(string instanceDir)
    {
        var problems = new List<string>();
        var paths = Derive(instanceDir, problems);
        if (paths is null)
            throw new InvalidOperationException(
                $"'{instanceDir}' is not a usable Mod Organizer 2 instance — {string.Join("; ", problems)}.");
        return paths;
    }

    /// <summary>Non-throwing derive for the cheap freshness re-check: never throws, so a transient read yields false and the caller keeps its last good set.</summary>
    public static bool TryResolve(string instanceDir, out Mo2InstancePaths? paths)
    {
        paths = Derive(instanceDir, null);
        return paths is not null;
    }

    /// <summary>Validate a candidate instance folder for the setup tool: whether it is usable, the derived paths, and the specific problems to show the user.</summary>
    public static (bool ok, Mo2InstancePaths? paths, IReadOnlyList<string> problems) Validate(string instanceDir)
    {
        var problems = new List<string>();
        var paths = Derive(instanceDir, problems);
        return (paths is not null, paths, problems);
    }

    /// <summary>Just the active profile name, cheaply — what the freshness check reads to learn whether the user switched profiles; null if the file or key is absent.</summary>
    public static string? ReadSelectedProfile(string instanceDir)
    {
        var ini = IniPath(instanceDir);
        if (!File.Exists(ini)) return null;
        string[] lines;
        try { lines = File.ReadAllLines(ini); }
        catch (Exception ex) { MemoryFailure.ThrowIfOutOfMemory(ex); return null; }
        var v = CleanValue(FindValue(lines, "selected_profile"));
        return string.IsNullOrWhiteSpace(v) ? null : v;
    }

    /// <summary>Resolve Settings folder keys once, independently of selected_profile and gamePath. A missing ini is the
    /// explicit portable-fixture layout; a present invalid setting is never silently replaced by a portable default.
    /// This resolves names only: callers that open a profile validate that profile and its files.</summary>
    public static Mo2FolderPaths Folders(string instanceDir)
    {
        try
        {
            var inst = InstanceSpelling(instanceDir);
            var ini = IniPath(inst);
            return Folders(inst, File.Exists(ini) ? File.ReadAllLines(ini) : []);
        }
        catch (Exception ex)
        {
            MemoryFailure.ThrowIfOutOfMemory(ex);
            throw new InvalidOperationException($"Cannot resolve the MO2 folders for '{instanceDir}': {ex.Message}", ex);
        }
    }

    /// <summary>The base root only; use Folders for mods, profiles and overwrite, which may be elsewhere.</summary>
    public static string LayoutRoot(string instanceDir) { var f = Folders(instanceDir); return f.BaseDir ?? f.InstanceDir; }

    static string FullFolder(string? value, string key)
    {
        if (string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value))
            throw new InvalidOperationException($"{IniFileName} {key} needs an absolute folder path; set it in MO2 Settings > Paths");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
    }

    static string InstanceSpelling(string value)
    {
        var spelling = Path.TrimEndingDirectorySeparator(value.Trim());
        _ = FullFolder(spelling, "instance folder"); // Validate without changing recorded default-layout paths.
        return spelling;
    }

    static Mo2FolderPaths Folders(string instanceDir, string[] lines)
    {
        var rawBase = FindValue(lines, "base_directory", "Settings");
        var basePath = rawBase is null ? instanceDir : CleanValue(rawBase) ?? "";
        string? validBase = null;
        try { validBase = FullFolder(basePath, "base_directory"); }
        catch (Exception ex) { MemoryFailure.ThrowIfOutOfMemory(ex); }

        string Root(string key, string fallback)
        {
            var raw = FindValue(lines, key, "Settings");
            var value = raw is null ? "%BASE_DIR%/" + fallback : CleanValue(raw) ?? "";
            if (value.Contains("%BASE_DIR%", StringComparison.Ordinal))
            {
                if (validBase is null) return FullFolder(basePath, "base_directory"); // throws, naming the used bad base
                value = value.Replace("%BASE_DIR%", validBase, StringComparison.Ordinal);
            }
            return FullFolder(value, key);
        }
        var mods = Root("mod_directory", "mods");
        var profiles = Root("profiles_directory", "profiles");
        var overwrite = Root("overwrite_directory", "overwrite");
        var normalizedInstance = FullFolder(instanceDir, "instance folder");
        bool Default(string actual, string leaf) => string.Equals(actual, Path.Combine(normalizedInstance, leaf), StringComparison.OrdinalIgnoreCase);
        if (Default(mods, "mods") && Default(profiles, "profiles") && Default(overwrite, "overwrite"))
        {
            // Ordinary configurations already record these exact concatenations. Canonicalizing a caller's slash
            // spelling would change their plugin-list hashes despite reading the same files. Explicit relocated
            // folders keep the normalized Settings paths above; ordinary defaults keep their historical spelling.
            mods = Path.Combine(instanceDir, "mods");
            profiles = Path.Combine(instanceDir, "profiles");
            overwrite = Path.Combine(instanceDir, "overwrite");
        }
        if (string.Equals(validBase, normalizedInstance, StringComparison.OrdinalIgnoreCase)) validBase = instanceDir;
        return new(instanceDir, validBase, mods, profiles, overwrite);
    }

    /// <summary>The single derive worker: it populates <paramref name="problems"/> when given one, and returns paths ONLY when every required piece resolves to a real folder.</summary>
    static Mo2InstancePaths? Derive(string instanceDir, List<string>? problems)
    {
        if (string.IsNullOrWhiteSpace(instanceDir)) { problems?.Add("no path was given"); return null; }
        try { instanceDir = InstanceSpelling(instanceDir); }
        catch (Exception ex) { MemoryFailure.ThrowIfOutOfMemory(ex); problems?.Add(ex.Message); return null; }
        if (!Directory.Exists(instanceDir)) { problems?.Add($"the folder does not exist: '{instanceDir}'"); return null; }

        var ini = IniPath(instanceDir);
        if (!File.Exists(ini))
        {
            problems?.Add($"no {IniFileName} here — point at the MO2 instance folder (for a Wabbajack/portable list, the list's install folder)");
            return null;
        }

        string[] lines;
        try { lines = File.ReadAllLines(ini); }
        catch (Exception ex) { MemoryFailure.ThrowIfOutOfMemory(ex); problems?.Add($"cannot read {IniFileName}: {ex.Message}"); return null; }

        var profile  = CleanValue(FindValue(lines, "selected_profile"));
        var gamePath = CleanValue(FindValue(lines, "gamePath"));
        Mo2FolderPaths folders;
        try { folders = Folders(instanceDir, lines); }
        catch (Exception ex) { MemoryFailure.ThrowIfOutOfMemory(ex); problems?.Add(ex.Message); return null; }

        if (string.IsNullOrWhiteSpace(profile))  problems?.Add($"{IniFileName} has no selected_profile (open a profile in MO2 once)");
        if (string.IsNullOrWhiteSpace(gamePath)) problems?.Add($"{IniFileName} has no gamePath (MO2 doesn't know where the game is)");

        var modsDir    = folders.ModsDir;
        var profileDir = string.IsNullOrWhiteSpace(profile)  ? "" : Path.Combine(folders.ProfilesDir, profile!);
        var dataDir    = string.IsNullOrWhiteSpace(gamePath) ? "" : Path.Combine(gamePath!, "Data");

        if (profileDir.Length > 0 && !Directory.Exists(profileDir))
            problems?.Add($"the active profile's folder is missing: '{profileDir}' (check profiles_directory and base_directory in MO2 Settings > Paths)");
        else if (profileDir.Length > 0 && !File.Exists(Path.Combine(profileDir, "loadorder.txt")))
            problems?.Add($"profile '{profile}' has no loadorder.txt yet (open it in MO2 once so it writes its profile files)");
        if (!Directory.Exists(modsDir)) problems?.Add($"the mods folder is missing: '{modsDir}' (check mod_directory and base_directory in MO2 Settings > Paths)");
        if (dataDir.Length > 0 && !Directory.Exists(dataDir))
            problems?.Add($"the game Data folder is missing: '{dataDir}' (from gamePath '{gamePath}')");

        // Validity is decided on the real outputs, NOT the problems list (so TryResolve with a null list is correct).
        bool ok = !string.IsNullOrWhiteSpace(profile) && !string.IsNullOrWhiteSpace(gamePath)
                  && Directory.Exists(profileDir) && File.Exists(Path.Combine(profileDir, "loadorder.txt"))
                  && Directory.Exists(modsDir) && Directory.Exists(dataDir);
        if (!ok) return null;

        // MO2 need not have created an empty overwrite folder yet.
        return new Mo2InstancePaths(instanceDir, profile!, profileDir, modsDir, dataDir, gamePath!, folders.OverwriteDir)
            { InstanceRoots = folders.InstanceRoots };
    }

    /// <summary>First <c>key=</c> line's raw value, the key matched case-insensitively and ignoring section headers, which is safe only because the keys read here are unique across the file; null if the key is not present.</summary>
    static string? FindValue(string[] lines, string key, string? section = null)
    {
        string currentSection = "";
        foreach (var raw in lines)
        {
            var line = raw.TrimStart();
            if (line.StartsWith('[') && line.TrimEnd().EndsWith(']'))
            { currentSection = line.Trim()[1..^1].Trim(); continue; }
            if (section is not null && !currentSection.Equals(section, StringComparison.OrdinalIgnoreCase)) continue;
            int eq = line.IndexOf('=');
            if (eq < 0) continue;
            // Tolerate whitespace around '=' — MO2 2.5.x writes "key = value"; older MO2 wrote "key=value".
            if (line.AsSpan(0, eq).TrimEnd().Equals(key, StringComparison.OrdinalIgnoreCase))
                return line[(eq + 1)..];
        }
        return null;
    }

    /// <summary>Read a QSettings value through the one shared reader, so both MO2 ini readers behave the same.</summary>
    static string? CleanValue(string? raw) => QtIniEscapes.Clean(raw);
}
