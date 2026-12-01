using System.Text.Json;

namespace RunControl;

/// <summary>runcontrol record-reader: the owned read-only JSON-RPC conversation on standard input and output.
/// The module can start it through its existing Session; the app's names read still uses InProcessWire directly.
/// Explicit service folders are required, and opening this transport creates no run-log entry.</summary>
public static class RecordReader
{
    public static int Run(string[] args)
    {
        if (args.Length != 0)
        {
            Console.Error.WriteLine("REFUSED: record-reader takes no arguments; set the explicit reader folders in its environment and retry.");
            return Exit.Refused;
        }
        var env = new PyDict();
        foreach (string key in new[] { "HouseCarl__DataDir", "HouseCarl__ModsDir", "HouseCarl__ProfileDir", "HOUSECARL_DATA_DIR",
                                      "HouseCarl__Mo2InstanceDir", "HouseCarl__OverwriteDir" })
            if (Environment.GetEnvironmentVariable(key) is { } value) env[key] = value;
        InProcessWire wire;
        try { wire = new InProcessWire(env, "SkyWright record reader"); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"REFUSED: the record reader could not open its inputs ({OneLine(ex.Message)}); check the reader folders and SkyWright build, then retry.");
            return Exit.Refused;
        }
        try
        {
            string? line;
            while ((line = Console.ReadLine()) is not null)
            {
                try { wire.Send(line); }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
                {
                    // A malformed request must not terminate the next valid read or contaminate stdout with prose.
                    JsonElement? id = null;
                    try
                    {
                        using var request = JsonDocument.Parse(line);
                        if (request.RootElement.ValueKind == JsonValueKind.Object && request.RootElement.TryGetProperty("id", out var found))
                            id = found.Clone();
                    }
                    catch (JsonException) { }
                    Console.WriteLine(JsonSerializer.Serialize(new { jsonrpc = "2.0", id,
                        error = new { code = ex is JsonException ? -32700 : -32602,
                                      message = "The record reader could not read this JSON-RPC request; send one valid request per line and retry." } }));
                }
                while (wire.ReadLine() is { } answer) Console.WriteLine(answer);
                Console.Out.Flush();
            }
            return Exit.Ok;
        }
        finally { wire.Close(); }
    }

    static string OneLine(string text) => text.Replace('\r', ' ').Replace('\n', ' ');
}
