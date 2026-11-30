using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HarnessShared;

namespace RunControl;

/// <summary>`runcontrol tool-replay --script FILE --out DIR`: the decoupling recorder's instrument (stage 0c, tier 2). It
/// replays a fixed list of houseCARL tool calls through the entry points the app and runcontrol use (the reads through the
/// in-process reader's JSON-RPC wire, as the names read sends them; the writes through the binder, as the app's writer
/// calls it) against one load order's folders, and computes configuration identities by the probes' own rule
/// (<see cref="HarnessOrderCli.Resolve"/>). Each answer is kept as a file; replay.json lists them with their hashes, the
/// binder's identity and the assemblies and rulebook it loaded. Writes are confined to DIR: a writing call must name
/// out_path or into under DIR, so the load order it reads is only read.
///
/// Script: {"schema": 1, "service": {"data", "mods", "profile"}, "calls": [{"name", "tool", "args", "via": "wire"|"binder"}],
/// "identities": [{"name", "instance", "profile", "game", "enable"?, "disable"?}]}. The text "{out}" in any argument is DIR.</summary>
public static class ToolReplay
{
    static readonly HashSet<string> Writes = new(StringComparer.Ordinal) { "housecarl_apply", "housecarl_remove", "housecarl_forward" };

    public static int Run(string[] args)
    {
        string? script = null, outDir = null;
        for (int i = 0; i < args.Length; i++)
        {
            string Value() => i + 1 < args.Length ? args[++i] : throw new Refusal($"tool-replay: {args[i]} needs a value after it.");
            switch (args[i])
            {
                case "--script": script = Path.GetFullPath(Value()); break;
                case "--out": outDir = Path.GetFullPath(Value()); break;
                default: throw new Refusal($"tool-replay does not take {args[i]}; give --script FILE and --out DIR.");
            }
        }
        if (script is null || outDir is null) throw new Refusal("tool-replay needs --script FILE and --out DIR.");
        if (!File.Exists(script)) throw new Refusal($"tool-replay: the script {script} does not exist; give the path of a replay script.");
        JsonNode doc;
        try { doc = JsonNode.Parse(File.ReadAllText(script))!; }
        catch (JsonException ex) { throw new Refusal($"tool-replay: the script {script} is not JSON ({ex.Message.Split('\n')[0]}); fix the file."); }
        if ((int?)doc["schema"] != 1) throw new Refusal($"tool-replay: the script {script} is not schema 1; write it for this build.");
        if (Directory.Exists(outDir) && Directory.EnumerateFileSystemEntries(outDir).Any())
            throw new Refusal($"tool-replay: the output folder {outDir} is not empty; give a new folder, so no earlier answer is mistaken for this one.");
        Directory.CreateDirectory(Path.Combine(outDir, "calls"));

        var corpus = Checkout.Corpus;
        if (!File.Exists(corpus)) throw new Refusal($"tool-replay needs the rulebook at {corpus}; build SkyWright (scripts\\build.ps1).");
        var svc = doc["service"] ?? throw new Refusal("tool-replay: the script names no service folders (data, mods, profile).");
        string Need(string k) => (string?)svc[k] is { Length: > 0 } v ? v : throw new Refusal($"tool-replay: the script's service names no {k} folder.");
        string data = Need("data"), mods = Need("mods"), profile = Need("profile");
        string store = Path.Combine(outDir, "service-data");

        var report = new JsonObject
        {
            ["schema"] = 1,
            ["binder"] = new JsonObject
            {
                ["identity"] = HousecarlCalls.Identity,
                ["assemblies"] = new JsonArray(HousecarlCalls.AssemblyPaths.Select(a => (JsonNode)new JsonObject { ["path"] = a, ["sha256"] = Sha(File.ReadAllBytes(a)) }).ToArray()),
            },
            ["corpus"] = new JsonObject { ["path"] = corpus, ["sha256"] = Sha(File.ReadAllBytes(corpus)) },
        };

        // the reads' wire, as the names read opens it, and the binder's service, as the app's writer opens it
        var env = new PyDict { ["HouseCarl__DataDir"] = data, ["HouseCarl__ModsDir"] = mods, ["HouseCarl__ProfileDir"] = profile, ["HOUSECARL_DATA_DIR"] = Path.Combine(store, "wire") };
        IReaderWire wire = new InProcessWire(env);
        var service = HousecarlCalls.Open(data, mods, profile, Path.Combine(store, "binder"), corpus);
        var calls = new JsonArray();
        try
        {
            int id = 0;
            var init = Exchange(wire, $"{{\"jsonrpc\":\"2.0\",\"id\":{id++},\"method\":\"initialize\",\"params\":{{\"protocolVersion\":\"2025-06-18\"}}}}");
            calls.Add(Keep(outDir, 0, "initialize", "wire", "initialize", init));
            int n = 1;
            foreach (var c in doc["calls"]?.AsArray() ?? new JsonArray())
            {
                string name = (string?)c!["name"] ?? throw new Refusal("tool-replay: a call has no name; name each call.");
                if (c["snapshot"] is JsonArray folders)
                {
                    calls.Add(Snapshot(outDir, name, folders.Select(f => (string)f!).ToList()));
                    continue;
                }
                string tool = (string?)c["tool"] ?? throw new Refusal($"tool-replay: call {name} names no tool.");
                string via = (string?)c["via"] ?? "binder";
                var argsNode = JsonNode.Parse((c["args"] ?? new JsonObject()).ToJsonString().Replace("{out}", outDir.Replace("\\", "\\\\")))!.AsObject();
                if (Writes.Contains(tool)) Confined(name, argsNode, outDir);
                string text;
                if (via == "wire")
                {
                    if (Writes.Contains(tool)) throw new Refusal($"tool-replay: call {name} sends {tool} through the reader's wire, which carries reads only here; send it via binder.");
                    var line = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id++, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = argsNode.DeepClone() } };
                    text = Exchange(wire, line.ToJsonString());
                }
                else if (via == "binder")
                {
                    var a = new Dictionary<string, object?>(StringComparer.Ordinal);
                    foreach (var kv in argsNode) a[kv.Key] = kv.Value is null ? null : JsonDocument.Parse(kv.Value.ToJsonString()).RootElement.Clone();
                    try { text = "reply:\n" + HousecarlCalls.Invoke(service, tool, a); }
                    catch (InvalidOperationException ex) { text = "refused: " + ex.Message; }
                }
                else throw new Refusal($"tool-replay: call {name} has via '{via}'; use wire or binder.");
                calls.Add(Keep(outDir, n++, name, via, tool, text));
            }
        }
        finally { wire.Close(); service.Dispose(); }
        report["calls"] = calls;

        var ids = new JsonArray();
        foreach (var i in doc["identities"]?.AsArray() ?? new JsonArray())
        {
            string name = (string?)i!["name"] ?? throw new Refusal("tool-replay: an identity has no name; name each one.");
            string instance = (string?)i["instance"] ?? throw new Refusal($"tool-replay: identity {name} names no instance.");
            string prof = (string?)i["profile"] ?? throw new Refusal($"tool-replay: identity {name} names no profile.");
            string gameDir = (string?)i["game"] ?? throw new Refusal($"tool-replay: identity {name} names no game folder.");
            List<string>? List(string k) => i[k]?.AsArray().Select(x => (string)x!).ToList();
            var root = HousecarlCore.Mo2Instance.LayoutRoot(instance);
            var cfg = HarnessOrderCli.Resolve(prof, Path.Combine(root, "profiles", prof), Path.Combine(root, "mods"), Path.Combine(gameDir, "Data"),
                                              Path.Combine(root, "overwrite"), gameDir, null, List("enable"), List("disable"));
            var row = new JsonObject { ["name"] = name, ["source"] = cfg.Source, ["refused"] = cfg.Refused };
            if (cfg.Refused) row["reason"] = cfg.RefusedReason;
            else
            {
                var identity = cfg.Identity("load-time", "baseline");
                row["fingerprint"] = identity.Fingerprint;
                row["plugins"] = new JsonArray(cfg.Plugins.Select(p => (JsonNode)new JsonObject { ["name"] = p.Name, ["path"] = p.Path, ["sha256"] = p.Sha256 }).ToArray());
                row["providers"] = new JsonArray(cfg.Providers.Select(p => (JsonNode)JsonValue.Create($"{p.Kind}:{p.Name}")).ToArray());
            }
            ids.Add(row);
        }
        report["identities"] = ids;
        File.WriteAllText(Path.Combine(outDir, "replay.json"), report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        Console.WriteLine($"tool-replay: {calls.Count} answers and {ids.Count} identities in {outDir}");
        return Exit.Ok;
    }

    /// <summary>A writing call's destination must be under the output folder; one with none would write into the load
    /// order's own mods folder, which the replay only reads.</summary>
    static void Confined(string name, JsonObject args, string outDir)
    {
        var dest = new[] { "out_path", "into" }.Select(k => (string?)args[k]).FirstOrDefault(v => !string.IsNullOrEmpty(v));
        if (dest is null)
            throw new Refusal($"tool-replay: call {name} writes with no out_path or into, so it would write into the load order's mods folder; give one under the output folder.");
        var full = Path.GetFullPath(dest);
        if (!full.StartsWith(outDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
            throw new Refusal($"tool-replay: call {name} writes to {full}, outside the output folder {outDir}; write under the output folder.");
    }

    /// <summary>A state between calls: every file under the named folders (relative to DIR) by hash and size, each copied
    /// raw into states/NAME/.</summary>
    static JsonObject Snapshot(string outDir, string name, IReadOnlyList<string> folders)
    {
        var files = new JsonObject();
        foreach (var rel in folders)
        {
            var dir = Path.GetFullPath(Path.Combine(outDir, rel));
            if (!dir.StartsWith(outDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                throw new Refusal($"tool-replay: state {name} names {rel}, outside the output folder; name folders under it.");
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
            {
                var key = Path.GetRelativePath(outDir, f).Replace('\\', '/');
                var bytes = File.ReadAllBytes(f);
                var copy = Path.Combine(outDir, "states", name, key);
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.WriteAllBytes(copy, bytes);
                files[key] = new JsonObject { ["sha256"] = Sha(bytes), ["bytes"] = bytes.Length };
            }
        }
        return new JsonObject { ["name"] = name, ["state"] = true, ["folders"] = new JsonArray(folders.Select(f => (JsonNode)JsonValue.Create(f)!).ToArray()), ["files"] = files };
    }

    static string Exchange(IReaderWire wire, string line)
    {
        wire.Send(line);
        return wire.ReadLine() ?? throw new Refusal("tool-replay: the in-process reader gave no answer to a request; this is a fault in SkyWright.");
    }

    static JsonObject Keep(string outDir, int n, string name, string via, string tool, string text)
    {
        var file = Path.Combine("calls", $"{n:D2}-{name}.txt");
        var bytes = new UTF8Encoding(false).GetBytes(text);
        File.WriteAllBytes(Path.Combine(outDir, file), bytes);
        return new JsonObject { ["name"] = name, ["via"] = via, ["tool"] = tool, ["file"] = file.Replace('\\', '/'), ["sha256"] = Sha(bytes) };
    }

    static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();
}
