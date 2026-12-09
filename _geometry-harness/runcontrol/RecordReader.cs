using System.Text;
using System.Text.Json;
using SkyWright.Core;

namespace RunControl;

/// <summary>runcontrol record-reader: the owned read-only JSON-RPC conversation on standard input and output.
/// The module can start it through its existing Session; the app's names read still uses InProcessWire directly.
/// Explicit service folders are required, and opening this transport creates no run-log entry.</summary>
public static class RecordReader
{
    static readonly Lazy<string> Identity = new(() => SkyWright.Patch.HousecarlCalls.NamedIdentityOf(
        "SkyWright stdio record reader", SkyWright.Patch.HousecarlCalls.AssemblyPaths.ToArray()));

    public static int Run(string[] args)
    {
        if (args.Length != 0)
        {
            Console.Error.WriteLine("REFUSED: record-reader takes no arguments; set the explicit reader folders in its environment and retry.");
            return Exit.Refused;
        }
        var env = new PyDict();
        foreach (string key in new[] { "HouseCarl__DataDir", "HouseCarl__ModsDir", "HouseCarl__ProfileDir", "SKYWRIGHT_DATA_DIR", "HOUSECARL_DATA_DIR",
                                      "HouseCarl__Mo2InstanceDir", "HouseCarl__OverwriteDir" })
            if (Environment.GetEnvironmentVariable(key) is { } value) env[key] = value;
        // An old-only data setting is the caller's to rename, not a fault in the reader's folders: say that sentence alone.
        if (SkyWright.RunLog.RenamedEnvironment.Refusal("SKYWRIGHT_DATA_DIR") is { } renamed)
        {
            Console.Error.WriteLine(renamed);
            return Exit.Refused;
        }
        InProcessWire wire;
        try { wire = new InProcessWire(env, "SkyWright record reader", Identity.Value, externalCaller: true); }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ScanRefusal.Line($"the record reader could not open its inputs ({OneLine(ex.Message)}); check the reader folders and SkyWright build, then retry."));
            return Exit.Refused;
        }
        using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        return Serve(wire, input, Console.Out, Console.Error);
    }

    /// <summary>The stdio conversation boundary, also exercised with controlled transport failures.</summary>
    public static int Serve(IReaderWire wire, TextReader input, TextWriter output, TextWriter diagnostics)
    {
        int code;
        try { code = ReadRequests(wire, input, output, diagnostics); }
        catch (Exception ex)
        {
            // A lost input/output channel cannot carry another request or a reliable reply.
            diagnostics.WriteLine(FatalMessage(ex));
            code = Exit.Refused;
        }
        try { wire.Close(); }
        catch (Exception ex)
        {
            diagnostics.WriteLine(FatalMessage(ex));
            code = Exit.Refused;
        }
        return code;
    }

    static int ReadRequests(IReaderWire wire, TextReader input, TextWriter output, TextWriter diagnostics)
    {
        string? line;
        while ((line = input.ReadLine()) is not null)
        {
            try { wire.Send(line); }
            catch (Exception ex)
            {
                bool fatal = MemoryFailure.Find(ex) is not null || ex is AccessViolationException;
                ReplyFailure(line, ex, output, fatal);
                output.Flush();
                if (fatal)
                {
                    diagnostics.WriteLine(FatalMessage(ex));
                    return Exit.Refused;
                }
            }
            while (wire.ReadLine() is { } answer) output.WriteLine(answer);
            output.Flush();
        }
        return Exit.Ok;
    }

    static void ReplyFailure(string line, Exception failure, TextWriter output, bool fatal)
    {
        JsonElement? id = null;
        string? tool = null;
        bool parsed = false;
        try
        {
            using var request = JsonDocument.Parse(line);
            parsed = true;
            var root = request.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (!root.TryGetProperty("id", out var found)) return; // notifications never have replies
                id = found.Clone();
                if (root.TryGetProperty("method", out var method) && method.ValueKind == JsonValueKind.String
                    && method.GetString() == "tools/call" && root.TryGetProperty("params", out var parameters)
                    && parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("name", out var name)
                    && name.ValueKind == JsonValueKind.String)
                    tool = name.GetString();
            }
        }
        catch (JsonException) { }

        if (tool is not null)
        {
            string message = fatal ? FatalMessage(failure)
                : $"The record reader could not answer {OneLine(tool)} ({Cause(failure)}); check the request arguments and file access, then retry.";
            output.WriteLine(JsonSerializer.Serialize(new { jsonrpc = "2.0", id,
                result = new { isError = true, content = new[] { new { type = "text", text = message } } } }));
        }
        else
            output.WriteLine(JsonSerializer.Serialize(new { jsonrpc = "2.0", id,
                error = new { code = parsed ? -32602 : -32700,
                    message = fatal ? FatalMessage(failure)
                        : "The record reader could not read this JSON-RPC request; send one valid request per line and retry." } }));
    }

    static string Cause(Exception ex) => OneLine($"{ex.GetType().Name}: {ex.Message}");
    static string FatalMessage(Exception ex) => $"The record reader cannot continue ({Cause(ex)}); check its inputs and available memory, then restart the read.";
    static string OneLine(string text) => text.Replace('\r', ' ').Replace('\n', ' ');
}
