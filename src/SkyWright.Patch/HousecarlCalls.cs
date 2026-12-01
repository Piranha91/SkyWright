using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace SkyWright.Patch;

/// <summary>The in-process binder (the app's writes and reads, runcontrol's names read, recordprobe's checks): the patch
/// layer's public tool methods, taken from houseCARL's server, called on a <see cref="LoadOrderService"/>, with no program
/// started. Nothing here decides a record, a lane or a refusal; each answer is the tool method's own text, as the
/// server would have sent it.</summary>
public static class HousecarlCalls
{
    /// <summary>The tools called in process, by the names their owner gives them, each to its public method.</summary>
    static readonly Dictionary<string, MethodInfo> Tools = new(StringComparer.Ordinal)
    {
        [ToolNames.Records] = typeof(RecordsTools).GetMethod(nameof(RecordsTools.Records))!,
        [ToolNames.Apply] = typeof(ApplyTools).GetMethod(nameof(ApplyTools.Apply))!,
        [ToolNames.Remove] = typeof(RemoveTools).GetMethod(nameof(RemoveTools.Remove))!,
        [ToolNames.Forward] = typeof(ForwardTools).GetMethod(nameof(ForwardTools.Forward))!,
        [ToolNames.AssetStatus] = typeof(AssetTools).GetMethod(nameof(AssetTools.AssetStatus))!,
        [ToolNames.Check] = typeof(CheckTools).GetMethod(nameof(CheckTools.CheckTool))!,
    };

    /// <summary>The method each tool name is bound to, as <see cref="Invoke"/> calls it; read by the binder contract tests,
    /// which hold every bound signature against a checked-in inventory.</summary>
    public static IReadOnlyDictionary<string, MethodInfo> BoundMethods => Tools;

    static readonly Lazy<string> _identity = new(() => IdentityOf(AssemblyPaths.ToArray()));

    /// <summary>What answers the calls: the patch layer, core and run-log assemblies as this process loaded them, by
    /// content; one sentence when one is not a file this program can read.</summary>
    public static string Identity => _identity.Value;

    /// <summary>The houseCARL server assembly this process loaded.</summary>
    public static string AssemblyPath => typeof(LoadOrderService).Assembly.Location;

    /// <summary>The assemblies <see cref="Identity"/> fingerprints, in its order, as this process loaded them: the patch
    /// layer, the core, and the run log, whose AtomicFile commits every patch write (at the pin it was part of the core).</summary>
    public static IReadOnlyList<string> AssemblyPaths => [typeof(LoadOrderService).Assembly.Location, typeof(WriteEngine).Assembly.Location,
                                                          typeof(SkyWright.RunLog.AtomicFile).Assembly.Location];

    /// <summary>A service over explicit Data, mods and profile folders (the server's explicit-paths mode, built as its own
    /// start-up builds it), its store and spilled results in <paramref name="dataDir"/>. The rulebook is one per
    /// process (<see cref="HousecarlRulebook.Use"/>): a second, different one is refused. Optional instanceRoots
    /// (actual instance first) and overwriteDir follow <see cref="LoadOrderService.WithExplicitPaths"/>.</summary>
    public static LoadOrderService Open(string gameData, string modsDir, string profileDir, string dataDir, string corpusPath,
                                       string[]? instanceRoots = null, string? overwriteDir = null)
    {
        HousecarlRulebook.Use(corpusPath);
        var store = new UserConfigStore(Path.Combine(dataDir, "houseCARL.user.json"));
        var svc = LoadOrderService.WithExplicitPaths(gameData, modsDir, profileDir, 0, store, instanceRoots, overwriteDir);
        Directory.CreateDirectory(dataDir);
        return svc;
    }

    /// <summary>One call: the tool's public method with the arguments bound to its parameters by name, as the server's
    /// MCP binding does (JSON to each parameter's type), and the tool's own text back.</summary>
    public static string Invoke(LoadOrderService svc, string tool, IReadOnlyDictionary<string, object?> args, CancellationToken ct = default)
        => Call(svc, tool, args, editing: false, ct);

    /// <summary>The one route into a plugin's own file: <c>housecarl_apply</c> with <c>in_place</c> naming the plugin
    /// and <c>acknowledge</c>, called only by the app's write into an existing plugin after its Allow editing switch,
    /// its refusals and its backup (the workbench's ExistingPlugin). Every other call naming in_place is refused.</summary>
    /// <para><paramref name="expectedPath"/>: the file the caller backed up (as <see cref="InPlaceTargetOf"/> named it); when
    /// the writer's index, read under the write gate the write itself holds, names another file, nothing is written and
    /// <see cref="InPlaceTargetMovedException"/> says which.</para>
    public static string InvokeEditing(LoadOrderService svc, IReadOnlyDictionary<string, object?> args, CancellationToken ct = default, string? expectedPath = null)
    {
        if (!args.TryGetValue("in_place", out var p) || p is not string plugin || string.IsNullOrWhiteSpace(plugin))
            throw new InvalidOperationException("SkyWright was asked to write into an existing plugin without naming it; this is a fault in SkyWright, so write a new patch instead.");
        var want = expectedPath is null ? null : new InPlaceExpectation(expectedPath);
        var was = RecordWrites.ExpectedInPlace.Value;
        RecordWrites.ExpectedInPlace.Value = want;
        try
        {
            var text = Call(svc, ToolNames.Apply, args, editing: true, ct);
            if (want?.FoundInstead is { } other) throw new InPlaceTargetMovedException(want.Path, other);
            return text;
        }
        finally { RecordWrites.ExpectedInPlace.Value = was; }
    }

    /// <summary>The file <see cref="InvokeEditing"/> naming <paramref name="plugin"/> would write now, resolved by the
    /// writer's own index, and the writer's refusal before any byte changes: the app compares that file with its own and
    /// says the refusal in its own words before it backs the plugin up.</summary>
    public static InPlaceTarget InPlaceTargetOf(LoadOrderService svc, string plugin) => svc.InPlaceTargetOf(plugin);

    /// <summary>The sentence every call naming in_place or acknowledge outside <see cref="InvokeEditing"/> is refused with.</summary>
    public static string InPlaceRefusal(string tool, object? plugin) =>
        $"SkyWright was asked to write into {(plugin is string { Length: > 0 } p ? p : "a plugin")} itself outside Write to; it writes into a plugin only from " +
        "Write to in an edit scene with Allow editing on (under Advanced on the Start page), so write a new patch instead.";

    static string Call(LoadOrderService svc, string tool, IReadOnlyDictionary<string, object?> args, bool editing, CancellationToken ct)
    {
        if (!Tools.TryGetValue(tool, out var method))
            throw new InvalidOperationException($"houseCARL's {tool} is not one this program calls in process; this is a fault in SkyWright.");
        var ps = method.GetParameters();
        var unknown = args.Keys.Where(k => ps.All(p => p.Name != k)).ToList();
        if (unknown.Count > 0)
            throw new InvalidOperationException($"houseCARL's {tool} was called with {string.Join(", ", unknown)}, which it does not take; this is a fault in SkyWright.");
        // a plugin's own file is written only through InvokeEditing (the app's Allow editing route); every other call is a new patch
        if (!editing && (args.ContainsKey("in_place") || args.ContainsKey("acknowledge")))
            throw new InvalidOperationException(InPlaceRefusal(tool, args.TryGetValue("in_place", out var named) ? named : null));
        // a parameter with no default must be given: never passed on as null
        var missing = ps.Where(p => p.ParameterType != typeof(LoadOrderService) && p.ParameterType != typeof(CancellationToken) && !p.HasDefaultValue
                                    && (!args.TryGetValue(p.Name!, out var v) || v is null || v is JsonElement { ValueKind: JsonValueKind.Null })).Select(p => p.Name).ToList();
        if (missing.Count > 0)
            throw new InvalidOperationException($"houseCARL's {tool} needs {string.Join(", ", missing)}, which the call did not give; this is a fault in SkyWright.");
        var options = ArgumentOptions;
        var values = ps.Select(p =>
        {
            if (p.ParameterType == typeof(LoadOrderService)) return svc;
            if (p.ParameterType == typeof(CancellationToken)) return ct;
            if (!args.TryGetValue(p.Name!, out var v) || v is null || v is JsonElement { ValueKind: JsonValueKind.Null })
                return p.HasDefaultValue ? p.DefaultValue : null;
            try { return JsonSerializer.SerializeToElement(v, options).Deserialize(p.ParameterType, options); }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
            { throw new InvalidOperationException($"houseCARL's {tool} could not be given its {p.Name} ({OneLine(ex.Message)}); this is a fault in SkyWright."); }
        }).ToArray();
        try { return (string)method.Invoke(null, values)!; }
        catch (TargetInvocationException ex) when (ex.InnerException is not null) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ex.InnerException); throw; }
    }

    /// <summary>A fingerprint of houseCARL's code: the SHA-256 of each assembly file's bytes, hashed together in order
    /// (the files' names are shown, not hashed). It changes whenever either assembly's bytes change, so a decision or a
    /// bundle keyed on it sees a new houseCARL build.</summary>
    public static string IdentityOf(params string[] assemblies) => NamedIdentityOf("in-process houseCARL", assemblies);

    /// <summary>The same content identity, labelled by the transport that exposes it.</summary>
    public static string NamedIdentityOf(string label, params string[] assemblies)
    {
        if (assemblies.FirstOrDefault(a => string.IsNullOrEmpty(a) || !File.Exists(a)) is { } bad)
            throw new InvalidOperationException($"houseCARL's code is not a file this program can read ('{bad}'), so what reads and writes cannot be named; reinstall SkyWright.");
        var hashes = assemblies.Select(a => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(a))).ToLowerInvariant()).ToList();
        var whole = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", hashes)))).ToLowerInvariant();
        return $"{label} {whole[..16]} ({string.Join(", ", assemblies.Select((a, i) => $"{Path.GetFileName(a)} {hashes[i][..12]}"))})";
    }

    /// <summary>The JSON options each argument is converted with (JSON to the parameter's type). Until stage 2c the binder
    /// used the MCP SDK's McpJsonUtilities.DefaultOptions (ModelContextProtocol.Core 2.2.0), as houseCARL's server binds a
    /// call; these are its settings as that assembly holds them: the web defaults (camelCase names, names matched without
    /// case, numbers read from strings), nulls left out when writing, enums as their names (JsonStringEnumConverter with no
    /// naming policy) and reflection metadata. The SDK's resolver chain put its own and Microsoft.Extensions.AI's generated
    /// contexts first; neither describes a tool's parameter types. BinderOptionsTests holds every setting against the SDK's.</summary>
    public static readonly JsonSerializerOptions ArgumentOptions = MakeArgumentOptions();

    static JsonSerializerOptions MakeArgumentOptions()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        };
        o.Converters.Add(new JsonStringEnumConverter());
        o.MakeReadOnly();
        return o;
    }

    static string OneLine(string s) => s.Replace("\r", "").Replace("\n", " ").Trim().TrimEnd('.');

}
