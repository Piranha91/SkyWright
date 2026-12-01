using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Workbench;

/// <summary>How the client starts its houseCARL server: the command, its arguments and its environment.</summary>
internal sealed record ServerLaunch(string Command, IReadOnlyList<string> Args, IReadOnlyDictionary<string, string?> Env, string From);

/// <summary>houseCARL mode: the instance is whatever the client's own houseCARL server manages. The
/// workbench starts that server exactly as the client does (command, arguments and environment), so the server applies
/// its own precedence (saved config in HOUSECARL_DATA_DIR or beside the exe, then the install default), and reads the
/// instance from the server's answer; it never reads houseCARL.user.json itself.</summary>
internal static class HousecarlMode
{
    internal static ServerLaunch Locate(string? launchFile, string claudeJson, string workingDir)
    {
        var launch = HarnessShared.HousecarlLaunch.Locate(launchFile, claudeJson, workingDir);
        return new ServerLaunch(launch.Command, launch.Args, launch.Env, launch.From);
    }

    /// <summary>Start the server as the client does and read the instance it manages from its own load-order status
    /// (the `instance:` line its Render writes).</summary>
    internal static async Task<string> ReportedInstanceAsync(ServerLaunch launch, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(120));
        await using var c = await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "housecarl", Command = launch.Command, Arguments = launch.Args.ToArray(), EnvironmentVariables = launch.Env.ToDictionary(kv => kv.Key, kv => kv.Value),
        }), cancellationToken: cts.Token);
        var r = await c.CallToolAsync("housecarl_load_order_status", new Dictionary<string, object?>(), cancellationToken: cts.Token);
        var text = string.Join("\n", r.Content.OfType<TextContentBlock>().Select(b => b.Text));
        var line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("instance:", StringComparison.Ordinal));
        var dir = line?["instance:".Length..].Trim();
        if (r.IsError == true || string.IsNullOrWhiteSpace(dir) || dir.StartsWith("explicit-paths", StringComparison.Ordinal) || !Directory.Exists(dir))
            throw new InvalidOperationException($"the houseCARL server your client runs ({launch.From}) manages no MO2 instance it reports, so houseCARL mode has nothing to open; set its instance in your client, or use free mode.");
        return dir;
    }
}
