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
/// Resolution order, first hit wins (contract §1):
///   1. HOUSECARL_RUNLOG_DIR      an explicit override — tests use it, and so does a caller who
///                                wants one run's history kept out of the shared store
///   2. HOUSECARL_DATA_DIR\runs   the plugin's ${CLAUDE_PLUGIN_DATA}, the directory that already
///                                holds houseCARL.user.json and survives plugin updates
///   3. %LOCALAPPDATA%\houseCARL\runs  (Windows)
///      $XDG_STATE_HOME/housecarl/runs, else ~/.local/state/housecarl/runs  (elsewhere)
/// </summary>
public static class RunPaths
{
    /// <summary>Set by a test to pin the store without touching the environment. Null = resolve normally.</summary>
    public static string? Override { get; set; }

    public static string StoreDir
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Override)) return Override!;

            var explicitDir = Environment.GetEnvironmentVariable("HOUSECARL_RUNLOG_DIR");
            if (!string.IsNullOrWhiteSpace(explicitDir)) return explicitDir!.Trim();

            var dataDir = Environment.GetEnvironmentVariable("HOUSECARL_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(dataDir)) return Path.Combine(dataDir!.Trim(), "runs");

            if (OperatingSystem.IsWindows())
            {
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(local)) return Path.Combine(local, "houseCARL", "runs");
            }
            var xdg = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
            if (!string.IsNullOrWhiteSpace(xdg)) return Path.Combine(xdg!, "housecarl", "runs");
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, ".local", "state", "housecarl", "runs");
        }
    }

    public static string EventsDir => Path.Combine(StoreDir, "events");
    public static string ActiveDir => Path.Combine(StoreDir, "active");
    public static string SessionsDir => Path.Combine(StoreDir, "sessions");
    public static string HistoryPath => Path.Combine(StoreDir, "history.jsonl");

    public static string EventsPath(string runId) => Path.Combine(EventsDir, runId + ".jsonl");
    public static string ActivePath(string runId) => Path.Combine(ActiveDir, runId + ".json");
    public static string SessionPath(string sessionId) => Path.Combine(SessionsDir, sessionId + ".json");

    /// <summary>Create the store layout. Returns the reason it could not be created, or null on
    /// success — the caller degrades visibly rather than throwing into the middle of real work.</summary>
    public static string? EnsureStore()
    {
        try
        {
            Directory.CreateDirectory(EventsDir);
            Directory.CreateDirectory(ActiveDir);
            Directory.CreateDirectory(SessionsDir);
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
        Machine = Hashes.Short("housecarl-runlog/" + SafeMachineName(), 10),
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
        string.IsNullOrWhiteSpace(path) ? "" : Hashes.Short("housecarl-input/" + path!.Trim().ToLowerInvariant(), 10);

    /// <summary>A new run id: sortable by time, unique per attempt.</summary>
    public static string NewRunId(string op, DateTimeOffset now)
    {
        var safeOp = new string((op ?? "run").Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-').ToArray());
        if (safeOp.Length > 32) safeOp = safeOp[..32];
        return $"{safeOp}-{now.UtcDateTime:yyyyMMddTHHmmssfff}-{Guid.NewGuid().ToString("N")[..8]}";
    }
}
