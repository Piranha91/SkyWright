namespace HarnessShared;

// THE WORLD READ'S SWITCH AND FOLDER (shared world read): whether a probe reads the load order from SkyWright.Engine's
// prepared files, and where they are kept. One rule for viewprobe (WorldReadFeed.cs's WorldReadChoice forwards here) and
// overlapprobe --nudge-scope (NudgeScopeFeed.cs): the option, else SKYWRIGHT_WORLD_READ / SKYWRIGHT_WORLD_READ_CACHE, else
// on and %LOCALAPPDATA%/SkyWright/world-read.
public static class WorldReadSwitch
{
    public const string SwitchVariable = "SKYWRIGHT_WORLD_READ", CacheVariable = "SKYWRIGHT_WORLD_READ_CACHE";

    /// <summary>--world-read on|off; null leaves it to the environment, then <see cref="Default"/>.</summary>
    public static bool? Option;
    /// <summary>--world-read-cache DIR.</summary>
    public static string? CacheOption;

    /// <summary>The setting when neither the option nor the environment states one.</summary>
    public const bool Default = true;

    /// <summary>The switch, or a refusal sentence when the environment names neither on nor off.</summary>
    public static bool On(out string? refusal)
    {
        refusal = null;
        if (Option is { } o) return o;
        string? v = Environment.GetEnvironmentVariable(SwitchVariable)?.Trim();
        if (string.IsNullOrEmpty(v)) return Default;
        if (v.Equals("on", StringComparison.OrdinalIgnoreCase)) return true;
        if (v.Equals("off", StringComparison.OrdinalIgnoreCase)) return false;
        refusal = $"{SwitchVariable} is '{v}', which is neither on nor off; set it to on or off, or unset it for {(Default ? "on" : "off")}.";
        return false;
    }

    /// <summary>The prepared files' folder: --world-read-cache, then the environment, then %LOCALAPPDATA%/SkyWright/world-read.</summary>
    public static string CacheFolder
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(CacheOption)) return Path.GetFullPath(CacheOption);
            string? env = Environment.GetEnvironmentVariable(CacheVariable)?.Trim();
            if (!string.IsNullOrEmpty(env)) return Path.GetFullPath(env);
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkyWright", "world-read");
        }
    }
}
