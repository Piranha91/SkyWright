using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HarnessShared;
using SkyWright.Patch;

namespace RunControl;

/// <summary>`runcontrol tool-replay --script FILE --out DIR`: the decoupling recorder's instrument (stage 0c, tier 2). It
/// replays a fixed list of houseCARL tool calls through the entry points the app and runcontrol use (the reads through the
/// in-process reader's JSON-RPC wire, as the names read sends them; the writes through the binder, as the app's writer
/// calls it) against one load order's folders, and computes configuration identities by the probes' own rule
/// (<see cref="HarnessOrderCli.Resolve"/>). Each answer is kept as a file; replay.json lists them with their hashes, the
/// binder's identity and the assemblies and rulebook it loaded. Writes are confined to DIR: a writing call must name
/// out_path or into under DIR, so the load order it reads is only read.
///
/// Script: {"schema": 1, "service": {"data", "mods", "profile", "instance"?, "overwrite"?}, "calls": [{"name", "tool", "args", "via": "wire"|"binder"}],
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
        catch (JsonException) { throw new Refusal($"tool-replay: the script {script} is not JSON; fix the file."); }
        if ((int?)doc["schema"] != 1) throw new Refusal($"tool-replay: the script {script} is not schema 1; write it for this build.");
        if (Directory.Exists(outDir) && Directory.EnumerateFileSystemEntries(outDir).Any())
            throw new Refusal($"tool-replay: the output folder {outDir} is not empty; give a new folder, so no earlier answer is mistaken for this one.");
        if (TableGap() is { } gap) throw new Refusal(gap);
        // every call is checked before anything opens or runs, so a refused script writes nothing anywhere
        var planned = new List<(string Name, string? Tool, string Via, JsonObject Args, JsonArray? Snapshot)>();
        foreach (var c in doc["calls"]?.AsArray() ?? new JsonArray())
        {
            string name = (string?)c!["name"] ?? throw new Refusal("tool-replay: a call has no name; name each call.");
            if (c["snapshot"] is JsonArray folders) { planned.Add((name, null, "", new JsonObject(), folders)); continue; }
            string tool = (string?)c["tool"] ?? throw new Refusal($"tool-replay: call {name} names no tool.");
            string via = (string?)c["via"] ?? "binder";
            var argsNode = JsonNode.Parse((c["args"] ?? new JsonObject()).ToJsonString().Replace("{out}", outDir.Replace("\\", "\\\\")))!.AsObject();
            if (CallRefusal(name, tool, via, argsNode, outDir) is { } why) throw new Refusal(why);
            planned.Add((name, tool, via, argsNode, null));
        }
        var corpus = Checkout.Corpus;
        if (!File.Exists(corpus)) throw new Refusal($"tool-replay needs the rulebook at {corpus}; build SkyWright (scripts\\build.ps1).");
        var svc = doc["service"] ?? throw new Refusal("tool-replay: the script names no service folders (data, mods, profile).");
        string Need(string k) => (string?)svc[k] is { Length: > 0 } v ? v : throw new Refusal($"tool-replay: the script's service names no {k} folder.");
        string data = Need("data"), mods = Need("mods"), profile = Need("profile");
        string? serviceInstance = (string?)svc["instance"], overwrite = (string?)svc["overwrite"];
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
        var env = new PyDict { ["HouseCarl__DataDir"] = data, ["HouseCarl__ModsDir"] = mods, ["HouseCarl__ProfileDir"] = profile, ["SKYWRIGHT_DATA_DIR"] = Path.Combine(store, "wire") };
        if (serviceInstance is not null) env["HouseCarl__Mo2InstanceDir"] = serviceInstance;
        if (overwrite is not null) env["HouseCarl__OverwriteDir"] = overwrite;
        IReaderWire wire = new InProcessWire(env);
        var service = HousecarlCalls.Open(data, mods, profile, Path.Combine(store, "binder"), corpus,
            instanceRoots: serviceInstance is null ? null : new[] { serviceInstance }, overwriteDir: overwrite);
        Directory.CreateDirectory(Path.Combine(outDir, "calls"));
        var calls = new JsonArray();
        try
        {
            int id = 0;
            var init = Exchange(wire, $"{{\"jsonrpc\":\"2.0\",\"id\":{id++},\"method\":\"initialize\",\"params\":{{\"protocolVersion\":\"2025-06-18\"}}}}");
            calls.Add(Keep(outDir, 0, "initialize", "wire", "initialize", init));
            int n = 1;
            foreach (var (name, toolOrNull, via, argsNode, folders) in planned)
            {
                if (folders is not null)
                {
                    calls.Add(Snapshot(outDir, name, folders.Select(f => (string)f!).ToList()));
                    continue;
                }
                string tool = toolOrNull!;
                string text;
                if (via == "wire")
                {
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
                else throw new InvalidOperationException("unreachable: via was checked before the run");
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
            var folders = SkyWright.Core.Mo2Instance.Folders(instance);
            var cfg = HarnessOrderCli.Resolve(prof, Path.Combine(folders.ProfilesDir, prof), folders.ModsDir, Path.Combine(gameDir, "Data"),
                                              folders.OverwriteDir, gameDir, null, List("enable"), List("disable"));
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

    /// <summary>What each path-or-text argument of the bound tools does with a path, by its name. Every string,
    /// string-list and JSON argument of every bound tool must be here (<see cref="TableGap"/> checks the binder's own
    /// signatures), so an argument a later build adds is refused until someone says whether it writes. The tools' option
    /// objects (records' project, walk and plugins) carry no path.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Roles = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["out_path"] = "destination", ["into"] = "destination", ["to_file"] = "file", ["in_place"] = "refused",
        // read, or not a path at all
        ["formids"] = "read", ["references"] = "read", ["source"] = "read", ["versus"] = "read", ["bundle"] = "read",
        ["asset_paths"] = "read", ["seeds"] = "read", ["types"] = "text", ["where"] = "text", ["where_source"] = "text",
        ["fields_source"] = "text", ["format"] = "text", ["patch"] = "name", ["under"] = "text", ["plugins"] = "text",
        ["exclude"] = "text", ["findings"] = "text", ["editorid_contains"] = "text", ["property_contains"] = "text",
        ["ops"] = "text", ["assignments"] = "text", ["parent_takes"] = "text",
    };

    /// <summary>A bound tool argument the role table does not classify, as one sentence; null when every one is.</summary>
    internal static string? TableGap()
    {
        foreach (var (tool, m) in HousecarlCalls.BoundMethods)
            foreach (var p in m.GetParameters())
            {
                var t = Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType;
                if ((t == typeof(string) || t == typeof(string[]) || t == typeof(JsonElement)) && !Roles.ContainsKey(p.Name!))
                    return $"tool-replay does not know whether {tool}'s argument {p.Name} names a file it writes; classify it in ToolReplay.Roles before replaying.";
            }
        return null;
    }

    /// <summary>Why a call may not run, or null. Every argument naming a place the tool writes (out_path, into,
    /// to_file) must be an absolute path under the output folder, on any tool and either route; in_place is refused; a
    /// writing tool goes through the binder with exactly one of out_path and into (houseCARL drops out_path beside into,
    /// and resolves a bare into under the load order's mods folder).</summary>
    internal static string? CallRefusal(string name, string tool, string via, JsonObject args, string outDir)
    {
        if (!HousecarlCalls.BoundMethods.ContainsKey(tool)) return $"tool-replay: call {name} names {tool}, which the binder does not call; name one of {string.Join(", ", HousecarlCalls.BoundMethods.Keys)}.";
        if (via is not ("wire" or "binder")) return $"tool-replay: call {name} has via '{via}'; use wire or binder.";
        bool writes = Writes.Contains(tool);
        if (writes && via == "wire") return $"tool-replay: call {name} sends {tool} through the reader's wire, which carries reads only here; send it via binder.";
        foreach (var (key, value) in args)
        {
            if (!Roles.TryGetValue(key, out var role)) continue;          // the binder refuses an argument the tool does not take
            if (role == "refused") return $"tool-replay: call {name} gives {key}, an edit of a plugin in place, which the replay never makes; write a new patch under the output folder.";
            if (role is not ("destination" or "file") || value is null) continue;
            string? path = value.GetValueKind() == JsonValueKind.String ? (string?)value : null;
            if (path is null || !Path.IsPathFullyQualified(path))
                return $"tool-replay: call {name} gives {key} as {value.ToJsonString()}, not an absolute path, so the tool would place it itself; give an absolute path under the output folder.";
            var full = Path.GetFullPath(path);
            if (!full.StartsWith(outDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                return $"tool-replay: call {name} gives {key} {full}, outside the output folder {outDir}; give a path under the output folder.";
        }
        if (writes)
        {
            bool hasOut = args["out_path"] is not null, hasInto = args["into"] is not null;
            if (hasOut && hasInto) return $"tool-replay: call {name} gives both out_path and into, and the tool would follow into alone; give one of them.";
            if (!hasOut && !hasInto) return $"tool-replay: call {name} writes with no out_path or into, so it would write into the load order's mods folder; give one under the output folder.";
        }
        return null;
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
        return wire.ReadLine() ?? throw new Refusal("tool-replay: the in-process reader gave no answer to a request; record again, and report it as a SkyWright fault if it repeats.");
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
