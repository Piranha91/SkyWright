namespace SkyWright.RunLog;

/// <summary>Renamed settings for SkyWright-owned readers. External houseCARL settings and the run store's
/// selected-store policy are separate contracts; callers invoke this only when reading an owned setting.</summary>
public static class RenamedEnvironment
{
    public static IReadOnlyDictionary<string, string> Names { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["SKYWRIGHT_HARNESS_CONFIG"] = "HOUSECARL_HARNESS_CONFIG",
        ["SKYWRIGHT_MO2_INSTANCE"] = "HOUSECARL_MO2_INSTANCE",
        ["SKYWRIGHT_MO2_PROFILE"] = "HOUSECARL_MO2_PROFILE",
        ["SKYWRIGHT_GAME_PATH"] = "HOUSECARL_GAME_PATH",
        ["SKYWRIGHT_SEARCH_ROOTS"] = "HOUSECARL_SEARCH_ROOTS",
        ["SKYWRIGHT_DOWNLOAD_POOL"] = "HOUSECARL_DOWNLOAD_POOL",
        ["SKYWRIGHT_SEVENZIP"] = "HOUSECARL_SEVENZIP",
        ["SKYWRIGHT_FIXTURE_GAME"] = "HOUSECARL_FIXTURE_GAME",
        ["SKYWRIGHT_PRIMITIVE_SOLIDITY"] = "HOUSECARL_PRIMITIVE_SOLIDITY",
        ["SKYWRIGHT_RECORD_READER_CMD"] = "HOUSECARL_RECORD_READER_CMD",
        ["SKYWRIGHT_RUNCONTROL"] = "HOUSECARL_RUNCONTROL",
        ["SKYWRIGHT_WINSTATE_DUMP"] = "HOUSECARL_WINSTATE_DUMP",
        ["SKYWRIGHT_VERIFY_MASK_CACHE"] = "HOUSECARL_VERIFY_MASK_CACHE",
        ["SKYWRIGHT_DEADLINE_EVIDENCE_DIR"] = "HOUSECARL_DEADLINE_EVIDENCE_DIR",
        ["SKYWRIGHT_EVALRUN_DEMO_BUNDLE"] = "HOUSECARL_EVALRUN_DEMO_BUNDLE",
        ["SKYWRIGHT_TEST_OVERLAPPROBE"] = "HOUSECARL_TEST_OVERLAPPROBE",
        ["SKYWRIGHT_TEST_CANDIDATE"] = "HOUSECARL_TEST_CANDIDATE",
        ["SKYWRIGHT_TEST_SCOPE_MANIFEST"] = "HOUSECARL_TEST_SCOPE_MANIFEST",
        ["SKYWRIGHT_TEST_CAPTURED_MANIFEST"] = "HOUSECARL_TEST_CAPTURED_MANIFEST",
        ["SKYWRIGHT_TEST_P111_FIXTURE"] = "HOUSECARL_TEST_P111_FIXTURE",
        ["SKYWRIGHT_TEST_PERSISTED_INSTANCE"] = "HOUSECARL_HARNESS_TEST_PERSISTED_INSTANCE",
        ["SKYWRIGHT_TEST_HARNESS"] = "HOUSECARL_EVALRUN_TEST_HARNESS",
        ["SKYWRIGHT_DATA_DIR"] = "HOUSECARL_DATA_DIR",
    };

    /// <summary>No fallback: a caller must rename an old-only setting before a default can be selected.</summary>
    public static string? Refusal(string name, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        return Names.TryGetValue(name, out var old) && !string.IsNullOrWhiteSpace(environment(old))
            && string.IsNullOrWhiteSpace(environment(name))
            ? name == "SKYWRIGHT_DATA_DIR"
                ? $"{old} is set but SkyWright now reads {name}; set {name} as well and keep {old} for houseCARL."
                : $"{old} is set but SkyWright now reads {name}; rename the setting and try again."
            : null;
    }

    /// <summary>A child's environment entries that leave it without these owned settings: each name and its old name
    /// blanked, so a child on a machine that still sets the old name is not refused as old-only. The caller's own
    /// environment is not read or changed.</summary>
    public static IReadOnlyDictionary<string, string> Suppressed(params string[] names)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string name in names)
        {
            if (!Names.TryGetValue(name, out var old))
                throw new ArgumentException($"{name} is not a renamed SkyWright setting; only those can be suppressed for a child.", nameof(names));
            env[name] = "";
            env[old] = "";
        }
        return env;
    }

    public static string? Read(string name, Func<string, string?>? environment = null, Func<string, Exception>? refusal = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        if (Refusal(name, environment) is { } why) throw refusal?.Invoke(why) ?? new InvalidOperationException(why);
        return environment(name);
    }

    /// <summary>A probe's command-line boundary: one sentence and the normal refused exit code.</summary>
    public static string? ReadForCommandLine(string name)
    {
        if (Refusal(name) is { } why) { Console.Error.WriteLine(why); Environment.Exit(2); }
        return Environment.GetEnvironmentVariable(name);
    }
}
