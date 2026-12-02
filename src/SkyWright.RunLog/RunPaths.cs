// Self-contained header: these files are LINKED into probes whose projects do not all
// enable ImplicitUsings or nullable, so the file carries its own context instead of
// inheriting one from whichever project happens to compile it.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace SkyWright.RunLog;

/// <summary>
/// Where the run store lives, and the opaque host identity that rides on every record.
///
/// NOTHING is compiled in — the same discipline <c>HarnessTarget</c> follows for MO2 paths, for the
/// same reason: a store path baked for one machine is wrong everywhere else. The store must also
/// survive a plugin update and must never sit inside the installed binaries or beside a result
/// payload, so the plugin's own writable data directory is the first real candidate.
///
/// Resolution order, first hit wins:
///   1. SKYWRIGHT_RUNLOG_DIR      an explicit folder — tests use it, and so does every program the app or
///                                runcontrol starts, so a scan's records stay in its own work folder
///   2. SKYWRIGHT_DATA_DIR\runs   a SkyWright data directory chosen by the caller
///   3. %LOCALAPPDATA%\SkyWright\runs  (Windows)
///      $XDG_STATE_HOME/skywright/runs, else ~/.local/state/skywright/runs  (elsewhere)
///
/// houseCARL's store (%LOCALAPPDATA%\houseCARL\runs, HOUSECARL_RUNLOG_DIR) is another program's and is never
/// written: the old names are not read, and an old name set without its new one is refused in one sentence
/// (<see cref="Refusal"/>) rather than silently followed or silently dropped.
/// </summary>
public static class RunPaths
{
    /// <summary>Set by a test to pin the store without touching the environment. Null = resolve normally.</summary>
    public static string? Override { get; set; }

    /// <summary>Test seam: the per-user local application data folder. Null = the platform's own.</summary>
    internal static string? LocalAppDataOverride { get; set; }

    public const string RunLogDirVariable = "SKYWRIGHT_RUNLOG_DIR";
    public const string DataDirVariable = "SKYWRIGHT_DATA_DIR";
    public const string SessionIdVariable = "SKYWRIGHT_SESSION_ID";

    /// <summary>The old names that are refused when set without their new ones, for the process-wide fallback store only:
    /// a store the caller chose is never turned off by an old name.</summary>
    static readonly (string Old, string New)[] Renamed =
    {
        ("HOUSECARL_RUNLOG_DIR", RunLogDirVariable),
        ("HOUSECARL_SESSION_ID", SessionIdVariable),
    };

    /// <summary>houseCARL's data folder (still the in-process reader's): it placed houseCARL's run store and no longer
    /// places SkyWright's, which is said once rather than followed or refused.</summary>
    public const string LegacyDataDirVariable = "HOUSECARL_DATA_DIR";

    static string? Env(string name)
    {
        var v = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(v) ? null : v!.Trim();
    }

    static string LocalAppData() =>
        LocalAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>houseCARL's per-user store, which SkyWright never writes. Null off Windows or without a profile.</summary>
    public static string? LegacyStoreDir
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return null;
            var local = LocalAppData();
            return string.IsNullOrWhiteSpace(local) ? null : Path.Combine(local, "houseCARL", "runs");
        }
    }

    /// <summary>Why the store may not be used in this process, as one sentence, or null when it may. A test's
    /// <see cref="Override"/> is never refused.</summary>
    public static string? Refusal
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Override)) return null;
            if (!IsSelectedStore)                                         // an old name never turns off a chosen store
                foreach (var (old, now) in Renamed)
                    if (Env(old) is not null && Env(now) is null)
                        return $"{old} is set but {now} is not: SkyWright's run log no longer reads the old name, so set {now} (or unset {old}) and run again";
            var legacy = LegacyStoreDir;
            if (legacy is not null && SamePath(StoreDir, legacy))
                return $"the run log folder {StoreDir} is houseCARL's own store, which SkyWright never writes; choose another folder for {RunLogDirVariable}";
            return null;
        }
    }

    /// <summary>What this process's runs should be told once, as sentences: an old name the run log no longer follows
    /// for a store it still writes. Empty when there is nothing to say, or when the store is refused.</summary>
    public static IReadOnlyList<string> Notices
    {
        get
        {
            var said = new List<string>();
            if (!string.IsNullOrWhiteSpace(Override) || Refusal is not null) return said;
            if (!IsSelectedStore && Env(LegacyDataDirVariable) is not null)
                said.Add($"{LegacyDataDirVariable} is set, but SkyWright's run log no longer follows it, so this run is recorded in {StoreDir}; set {DataDirVariable} or {RunLogDirVariable} to choose the folder");
            if (IsSelectedStore && Env("HOUSECARL_SESSION_ID") is not null && Env(SessionIdVariable) is null)
                said.Add($"HOUSECARL_SESSION_ID is set but {SessionIdVariable} is not, so this run is recorded without a session id; set {SessionIdVariable} to stamp one");
            return said;
        }
    }

    static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    public static string StoreDir
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Override)) return Override!;

            if (Env(RunLogDirVariable) is { } explicitDir) return explicitDir;
            if (Env(DataDirVariable) is { } dataDir) return Path.Combine(dataDir, "runs");
            return UserStoreDir;
        }
    }

    /// <summary>The per-user store: the process-wide fallback when no folder is chosen.</summary>
    public static string UserStoreDir
    {
        get
        {
            if (OperatingSystem.IsWindows())
            {
                var local = LocalAppData();
                if (!string.IsNullOrWhiteSpace(local)) return Path.Combine(local, "SkyWright", "runs");
            }
            var xdg = Env("XDG_STATE_HOME");
            if (xdg is not null) return Path.Combine(xdg, "skywright", "runs");
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, ".local", "state", "skywright", "runs");
        }
    }

    /// <summary>True when the store was chosen for this process (a test override, <see cref="RunLogDirVariable"/> or
    /// <see cref="DataDirVariable"/>), false for the process-wide fallback, the per-user store a bare start writes.</summary>
    public static bool IsSelectedStore =>
        !string.IsNullOrWhiteSpace(Override) || Env(RunLogDirVariable) is not null || Env(DataDirVariable) is not null;

    /// <summary>True when the store's bound applies (compaction, event pruning, daily repair): a user-level store — the
    /// per-user store, a <see cref="DataDirVariable"/> store, or a test's <see cref="Override"/>. A run-log folder named by
    /// <see cref="RunLogDirVariable"/> (a scan's Work Folder store, a guard's or a test's folder) is the record of that
    /// work and lives and dies with its folder, so it is left whole, unless it is the per-user store itself.</summary>
    public static bool IsBoundedStore =>
        !string.IsNullOrWhiteSpace(Override) || Env(RunLogDirVariable) is null || SamePath(StoreDir, UserStoreDir);

    /// <summary>True for a name <see cref="NewRunId"/> makes (the op's safe characters, a UTC time, 8 hex digits). A run
    /// id read from a file is checked with this before a path is built from it.</summary>
    public static bool IsRunId(string? id) =>
        id is not null && System.Text.RegularExpressions.Regex.IsMatch(id, @"^[A-Za-z0-9_-]{1,32}-\d{8}T\d{9}-[0-9a-f]{8}$");

    /// <summary>The session id the caller's environment gives this process's runs, or null.</summary>
    public static string? SessionId => Env(SessionIdVariable);

    public static string EventsDir => Path.Combine(StoreDir, "events");
    public static string ActiveDir => Path.Combine(StoreDir, "active");
    public static string HistoryPath => Path.Combine(StoreDir, "history.jsonl");

    public static string EventsPath(string runId) => Path.Combine(EventsDir, runId + ".jsonl");
    public static string ActivePath(string runId) => Path.Combine(ActiveDir, runId + ".json");

    /// <summary>Create the store layout. Returns the reason it could not be created (or may not be used), or null on
    /// success — the caller degrades visibly rather than throwing into the middle of real work.</summary>
    public static string? EnsureStore()
    {
        if (Refusal is { } refused) return refused;
        try
        {
            Directory.CreateDirectory(EventsDir);
            Directory.CreateDirectory(ActiveDir);
            return null;
        }
        catch (Exception ex)
        {
            return $"{ex.GetType().Name}: {ex.Message}";
        }
    }

    // ---------------------------------------------------------------- host identity --

    static RunHost? _host;

    /// <summary>The machine/runtime class. <c>Machine</c> is a salted hash of the machine name, not
    /// the name: history is local, but it is also copied into run directories and pasted into
    /// notes, and a hostname is a fact about a person's computer that this file has no need for.</summary>
    public static RunHost Host => _host ??= new RunHost
    {
        Machine = Hashes.Short("skywright-runlog/" + SafeMachineName(), 10),
        Os = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsLinux() ? "linux"
             : OperatingSystem.IsMacOS() ? "macos" : "other",
        Cores = Environment.ProcessorCount,
        Runtime = Environment.Version.ToString(),
    };

    /// <summary>The machine name, LOWERCASED before hashing. The case matters because three
    /// adapters hash it independently and Windows does not agree with itself about it: measured
    /// 2026-09-06, .NET's Environment.MachineName gave the name upper-cased where Python's platform.node()
    /// kept its own case, so the same machine produced two different ids, two different comparability
    /// keys, and a C# estimator that could not see a single Python-written run. Normalising is the
    /// whole fix; the identity is checked across languages by the Python adapter's test.</summary>
    static string SafeMachineName()
    {
        try { return (Environment.MachineName ?? "unknown").Trim().ToLowerInvariant(); }
        catch { return "unknown"; }
    }

    /// <summary>A stable opaque id for an input path — an MO2 instance, a game directory. Lets
    /// history distinguish "the same job on a different load order" without storing the path.</summary>
    public static string OpaqueId(string? path) =>
        string.IsNullOrWhiteSpace(path) ? "" : Hashes.Short("skywright-input/" + path!.Trim().ToLowerInvariant(), 10);

    /// <summary>A new run id: sortable by time, unique per attempt.</summary>
    public static string NewRunId(string op, DateTimeOffset now)
    {
        var safeOp = new string((op ?? "run").Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-').ToArray());
        if (safeOp.Length > 32) safeOp = safeOp[..32];
        return $"{safeOp}-{now.UtcDateTime:yyyyMMddTHHmmssfff}-{Guid.NewGuid().ToString("N")[..8]}";
    }
}
