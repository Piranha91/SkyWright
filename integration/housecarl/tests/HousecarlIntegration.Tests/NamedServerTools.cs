using System.Text.Json;
using HarnessShared;
using ModelContextProtocol.Client;

namespace SkyWright.Engine.Tests;

/// <summary>Tool schemas advertised by an explicitly named installed server, never by a built pin or guessed client entry.</summary>
internal sealed record NamedServerTools(IReadOnlyDictionary<string, JsonElement> Schemas, string? UncheckedReason, string SourceLabel = "named server")
{
    public static async Task<NamedServerTools> ReadAsync(string? launchFile, bool allowLaunch = false)
    {
        if (string.IsNullOrWhiteSpace(launchFile))
            return new(new Dictionary<string, JsonElement>(), "no server named: set WB_HOUSECARL_LAUNCH to its {command, args, env} JSON to check MCP lines");
        if (!allowLaunch)
            return new(new Dictionary<string, JsonElement>(), "named-server test launch disabled: set SKYWRIGHT_TEST_NAMED_SERVER=1 to opt in");
        try
        {
            var launch = HousecarlLaunch.Locate(launchFile, "", Directory.GetCurrentDirectory());
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var client = await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "module-skill-check", Command = launch.Command, Arguments = launch.Args.ToArray(),
                EnvironmentVariables = launch.Env.ToDictionary(x => x.Key, x => x.Value),
            }), cancellationToken: timeout.Token);
            var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
            return new(tools.ToDictionary(t => t.Name, t => t.JsonSchema.Clone(), StringComparer.Ordinal), null);
        }
        catch (Exception ex)
        {
            string cause = string.Join(" ", ex.Message.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
            throw new InvalidOperationException($"the named server's tools/list could not be read ({ex.GetType().Name}: {cause}); check WB_HOUSECARL_LAUNCH and retry.", ex);
        }
    }

    public static NamedServerTools FromJson(JsonElement root) => new(root.GetProperty("tools").EnumerateArray()
        .ToDictionary(t => t.GetProperty("name").GetString()!, t => t.GetProperty("inputSchema").Clone(), StringComparer.Ordinal), null, "recorded tools/list snapshot");
}
