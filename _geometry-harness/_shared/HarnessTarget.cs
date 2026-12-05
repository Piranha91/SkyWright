using System;
using System.IO;
using System.Text.Json;

// Probe inputs come from the caller: command-line flags, or the environment supplied for this run.
// No harness settings file is searched for or read. The instance must be explicit; a persisted
// instance environment variable is not a run selection. Call Require after applying the probe's flags.

internal static class HarnessTarget
{
    /// <summary>CLI boundary around the one folder resolver; a malformed setting is a sentence and exit 2.</summary>
    public static SkyWright.Core.Mo2FolderPaths Folders(string instance)
    {
        try { return SkyWright.Core.Mo2Instance.Folders(instance); }
        catch (Exception ex)
        {
            SkyWright.Core.MemoryFailure.ThrowIfOutOfMemory(ex);
            Console.Error.WriteLine(ex.Message);
            Environment.Exit(2);
            throw;
        }
    }

    /// <summary>The read-only bridge used by Python: no config defaults, index, archive, or game process.</summary>
    public static bool ConfigurationJson(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args.Length == 0 || args[0] != "--mo2-folders-json") return false;
        try
        {
            if (args.Length < 2 || args[1].StartsWith("--"))
                throw new InvalidOperationException("--mo2-folders-json needs an explicit MO2 instance folder.");
            string? profile = null, game = null;
            for (int i = 2; i < args.Length; i++)
            {
                if (args[i] == "--profile" && i + 1 < args.Length) profile = args[++i];
                else if (args[i] == "--game" && i + 1 < args.Length) game = args[++i];
                else throw new InvalidOperationException("The folder query takes INSTANCE, optionally --profile NAME and --game DIR.");
            }
            var folders = SkyWright.Core.Mo2Instance.Folders(args[1]);
            SkyWright.Core.Mo2Composition? composition = null;
            SkyWright.Core.Mo2OrderResult? order = null;
            if (profile is not null)
            {
                var p = Path.Combine(folders.ProfilesDir, profile);
                if (!Directory.Exists(p)) throw new InvalidOperationException($"The MO2 profile folder '{p}' does not exist; choose one of this instance's profiles.");
                composition = SkyWright.Core.Mo2LoadOrder.ReadComposition(p);
                if (game is not null) order = SkyWright.Core.Mo2LoadOrder.Build(p, folders.ModsDir, Path.Combine(game, "Data"), folders.OverwriteDir);
            }
            else if (game is not null) throw new InvalidOperationException("Give --profile NAME with --game DIR to resolve the profile's plugin files.");
            Console.WriteLine(JsonSerializer.Serialize(new { folders, composition, order }));
        }
        catch (Exception ex)
        {
            SkyWright.Core.MemoryFailure.ThrowIfOutOfMemory(ex);
            Console.Error.WriteLine(ex.Message);
            exitCode = 2;
        }
        return true;
    }

    /// <summary>The instance explicitly supplied for this run, never a machine default.</summary>
    public static string Instance => EnvInstance();
    public static string Profile => Env("SKYWRIGHT_MO2_PROFILE");
    public static string Game => Env("SKYWRIGHT_GAME_PATH");
    public static string DownloadPool => Env("SKYWRIGHT_DOWNLOAD_POOL");
    public static string SevenZip => Env("SKYWRIGHT_SEVENZIP");
    public static string[] SearchRoots => Env("SKYWRIGHT_SEARCH_ROOTS")
        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static System.Collections.Generic.List<string> RequireRoots(
        System.Collections.Generic.List<string> value, string? flag = null)
    {
        if (value is { Count: > 0 }) return value;
        Console.Error.WriteLine($"No search roots given for this run; {(flag is null ? "" : $"pass {flag} <directories> or ")}set SKYWRIGHT_SEARCH_ROOTS to a semicolon-separated list for this run.");
        Environment.Exit(2);
        return value;
    }

    /// <summary>Require a caller-supplied value after the probe applies its command-line flags.</summary>
    public static string Require(string value, string what, string key, string? flag = null)
    {
        if (!string.IsNullOrWhiteSpace(value)) return value;
        if (key == "instance" || (key is "game" or "profile" && ExplicitInstance().Length == 0))
        {
            if (_persistedInstance is { } pi)
                Console.Error.WriteLine($"refused: instance-env-persistent — {EnvName("instance")} ({pi.Value}) is persisted at {pi.Level} level; pass --instance <dir> or supply an instance environment value for this run.");
            else
                Console.Error.WriteLine($"refused: instance-not-explicit — no MO2 instance directory given for this run; pass --instance <dir> or set {EnvName("instance")} for this run.");
        }
        else
            Console.Error.WriteLine($"No {what} given for this run; {(flag is null ? "" : $"pass {flag} <value> or ")}set {EnvName(key)} for this run.");
        Environment.Exit(2);
        return value;
    }

    static (string Value, string Level)? _persistedInstance;

    /// <summary>
    /// SKYWRIGHT_MO2_INSTANCE as an explicit choice: its process value, unless that value equals the one persisted at
    /// User or Machine level (then "" and the reason is kept for <see cref="Require"/>). The test seam
    /// SKYWRIGHT_TEST_PERSISTED_INSTANCE ("User=VALUE" or "Machine=VALUE") ADDS a persisted value without
    /// touching the registry; it can only cause a refusal, never suppress one.
    /// </summary>
    static string EnvInstance()
    {
        var v = Env("SKYWRIGHT_MO2_INSTANCE");
        if (v.Length == 0) return "";
        foreach (var (level, persisted) in PersistedInstanceValues())
            if (string.Equals(persisted.Trim(), v, StringComparison.OrdinalIgnoreCase))
            {
                _persistedInstance = (v, level);
                return "";
            }
        return v;
    }

    static System.Collections.Generic.IEnumerable<(string Level, string Value)> PersistedInstanceValues()
    {
        if (OperatingSystem.IsWindows())
        {
            foreach (var (level, target) in new[] { ("User", EnvironmentVariableTarget.User), ("Machine", EnvironmentVariableTarget.Machine) })
            {
                string? pv = null;
                try { pv = Environment.GetEnvironmentVariable("SKYWRIGHT_MO2_INSTANCE", target); }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"warning: could not read the {level}-level SKYWRIGHT_MO2_INSTANCE ({ex.GetType().Name}); " +
                                            "the persisted-value check covers the other level only.");
                }
                if (!string.IsNullOrWhiteSpace(pv)) yield return (level, pv!);
            }
        }
        var seam = Env("SKYWRIGHT_TEST_PERSISTED_INSTANCE");
        var eq = seam.IndexOf('=');
        if (eq > 0) yield return (seam[..eq], seam[(eq + 1)..]);
    }

    static string Env(string envVar)
    {
        var v = SkyWright.RunLog.RenamedEnvironment.ReadForCommandLine(envVar);
        return string.IsNullOrWhiteSpace(v) ? "" : v!.Trim();
    }

    /// <summary>
    /// The instance this run names explicitly: --instance on the command line (read here because the getters run
    /// before the probe parses its own flags), else SKYWRIGHT_MO2_INSTANCE, else "".
    /// </summary>
    static string ExplicitInstance()
    {
        var argv = Environment.GetCommandLineArgs();
        for (int i = 1; i < argv.Length; i++)
        {
            if (argv[i] == "--instance" && i + 1 < argv.Length) return argv[i + 1].Trim();
            if (argv[i].StartsWith("--instance=", StringComparison.Ordinal)) return argv[i]["--instance=".Length..].Trim();
        }
        return EnvInstance();
    }

    static string EnvName(string key) => key switch
    {
        "instance" => "SKYWRIGHT_MO2_INSTANCE",
        "profile" => "SKYWRIGHT_MO2_PROFILE",
        "game" => "SKYWRIGHT_GAME_PATH",
        "downloadPool" => "SKYWRIGHT_DOWNLOAD_POOL",
        "sevenZip" => "SKYWRIGHT_SEVENZIP",
        _ => "SKYWRIGHT_" + key.ToUpperInvariant(),
    };

}
