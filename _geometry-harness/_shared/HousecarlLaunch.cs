using System.Text.Json;

namespace HarnessShared;

/// <summary>The launch supplied by a houseCARL client; no process is started while locating it.</summary>
public sealed record HousecarlLaunchDescriptor(string Command, IReadOnlyList<string> Args, IReadOnlyDictionary<string, string?> Env, string From);

/// <summary>The single owner of installed houseCARL launch resolution, shared by the app and explicit callers.</summary>
public static class HousecarlLaunch
{
    /// <summary>The client's launch, in order: WB_HOUSECARL_LAUNCH (a JSON file {command, args, env}); then the
    /// housecarl entry of ~/.claude.json, the project's (for <paramref name="workingDir"/>) before the user-level one.
    /// A plugin-installed server's .mcp.json fills ${user_config.*} from settings this build does not read, so it is
    /// refused naming WB_HOUSECARL_LAUNCH rather than started with a guessed environment.</summary>
    public static HousecarlLaunchDescriptor Locate(string? launchFile, string claudeJson, string workingDir)
    {
        if (!string.IsNullOrWhiteSpace(launchFile))
        {
            if (!File.Exists(launchFile)) throw new InvalidOperationException($"WB_HOUSECARL_LAUNCH names '{launchFile}', which does not exist; point it at a JSON file {{command, args, env}}.");
            using var d = JsonDocument.Parse(File.ReadAllText(launchFile));
            return FromEntry(d.RootElement, "WB_HOUSECARL_LAUNCH " + launchFile);
        }
        if (File.Exists(claudeJson))
        {
            using var d = JsonDocument.Parse(File.ReadAllText(claudeJson));
            var r = d.RootElement;
            if (r.TryGetProperty("projects", out var ps) && ps.ValueKind == JsonValueKind.Object)
                foreach (var p in ps.EnumerateObject())
                    if (SameDir(p.Name, workingDir) && p.Value.TryGetProperty("mcpServers", out var ms) && ms.TryGetProperty("housecarl", out var e))
                        return FromEntry(e, $"{claudeJson} (project {p.Name})");
            if (r.TryGetProperty("mcpServers", out var um) && um.TryGetProperty("housecarl", out var ue))
                return FromEntry(ue, $"{claudeJson} (user)");
        }
        throw new InvalidOperationException("houseCARL mode needs the houseCARL server your client runs, and none was found in ~/.claude.json; set WB_HOUSECARL_LAUNCH to a JSON file {command, args, env} that starts it as your client does (a plugin-installed houseCARL's .mcp.json included), or use free mode.");
    }

    static bool SameDir(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    static HousecarlLaunchDescriptor FromEntry(JsonElement e, string from)
    {
        var cmd = e.TryGetProperty("command", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
        if (string.IsNullOrWhiteSpace(cmd)) throw new InvalidOperationException($"the houseCARL launch in {from} names no command; give its command, args and env.");
        var args = e.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : new List<string>();
        var env = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (e.TryGetProperty("env", out var en) && en.ValueKind == JsonValueKind.Object)
            foreach (var kv in en.EnumerateObject()) env[kv.Name] = kv.Value.GetString();
        foreach (var t in args.Concat(env.Values.OfType<string>()).Append(cmd))
            if (t.Contains("${"))
                throw new InvalidOperationException($"the houseCARL launch in {from} carries '{t}', a placeholder its client fills from settings this build does not read; give WB_HOUSECARL_LAUNCH with the filled values.");
        return new HousecarlLaunchDescriptor(cmd!, args, env, from);
    }

}
