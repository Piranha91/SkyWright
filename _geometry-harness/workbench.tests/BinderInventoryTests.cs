using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
#if PATCH_ALONE
using SkyWright.Patch;
#else
using HarnessShared;
#endif
using Xunit;

namespace WorkbenchTests;

/// <summary>Decoupling stage 0c, the method inventory: every method SkyWright's binder (<see cref="HousecarlCalls"/>)
/// reaches in houseCARL's code, the six tools plus the service's explicit-paths opener and <see cref="HousecarlCalls.Open"/>,
/// by parameter name, type, default and result type, held against the checked-in <c>fixtures/binder/bound-methods.json</c>.
/// A bound signature that differs from it fails here, so a move of houseCARL's code that changes what a call binds to is
/// seen before any reply is compared. No houseCARL type is named here: the tools come from the binder's own table, the
/// service's type from the tools' first parameter, and the method names from the inventory file. Set
/// SKYWRIGHT_BINDER_RECORD to a folder to write the inventory this build has there instead of comparing; the test then
/// fails, so a recording never passes as a comparison.</summary>
[Trait("tier", "unit")]
public sealed class BinderInventoryTests
{
    internal static string FixtureDir => Path.Combine(AppContext.BaseDirectory, "fixtures", "binder");
    internal static string? RecordDir => Environment.GetEnvironmentVariable("SKYWRIGHT_BINDER_RECORD") is { Length: > 0 } d ? d : null;

    static readonly NullabilityInfoContext Nullability = new();

    /// <summary>A type as the inventory spells it: its own name (no namespace, which a rename moves), "?" when the
    /// parameter may be null, "[]" for an array.</summary>
    static string Spell(Type t, NullabilityInfo n)
    {
        if (Nullable.GetUnderlyingType(t) is { } inner) return Spell(inner, n) + "?";
        string core = t.IsArray ? Spell(t.GetElementType()!, n.ElementType!) + "[]"
            : t.IsGenericType ? $"{t.Name[..t.Name.IndexOf('`')]}<{string.Join(", ", t.GetGenericArguments().Select((a, i) => Spell(a, n.GenericTypeArguments[i])))}>"
            : t.Name;
        return !t.IsValueType && n.ReadState == NullabilityState.Nullable ? core + "?" : core;
    }

    /// <summary>A default as text ("null", "false", "500"), or null for a parameter without one.</summary>
    static JsonNode? Default(ParameterInfo p) => !p.HasDefaultValue ? null : JsonValue.Create(p.DefaultValue switch
    {
        null => "null",
        bool b => b ? "true" : "false",
        var v => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture),
    });

    /// <summary>One method's signature as an inventory row.</summary>
    internal static JsonObject Describe(MethodInfo m)
    {
        var ps = new JsonArray();
        foreach (var p in m.GetParameters())
        {
            var row = new JsonObject { ["name"] = p.Name, ["type"] = Spell(p.ParameterType, Nullability.Create(p)) };
            if (Default(p) is { } d) row["default"] = d;
            ps.Add(row);
        }
        return new JsonObject
        {
            ["declaringType"] = m.DeclaringType!.Name, ["method"] = m.Name, ["static"] = m.IsStatic,
            ["returns"] = Spell(m.ReturnType, Nullability.Create(m.ReturnParameter)), ["params"] = ps,
        };
    }

    /// <summary>The service type every tool takes first.</summary>
    internal static Type ServiceType => HousecarlCalls.BoundMethods.Values.First().GetParameters()[0].ParameterType;

    /// <summary>The method an inventory row names, found through SkyWright's own surface.</summary>
    static MethodInfo Resolve(JsonNode row) => (string)row["binding"]! switch
    {
        "tool" => HousecarlCalls.BoundMethods.TryGetValue((string)row["tool"]!, out var m) ? m
                  : throw new Xunit.Sdk.XunitException($"the binder binds no tool {(string)row["tool"]!}; it binds {string.Join(", ", HousecarlCalls.BoundMethods.Keys)}"),
        "service" => ServiceType.GetMethod((string)row["method"]!, BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance)
                     ?? throw new Xunit.Sdk.XunitException($"the service type {ServiceType.Name} has no public {(string)row["method"]!}"),
        "binder" => typeof(HousecarlCalls).GetMethod((string)row["method"]!, BindingFlags.Public | BindingFlags.Static)
                    ?? throw new Xunit.Sdk.XunitException($"the binder has no public {(string)row["method"]!}"),
        var b => throw new Xunit.Sdk.XunitException($"inventory row with unknown binding '{b}'"),
    };

    /// <summary>The inventory this build has, in the file's row order (the file names which methods to read).</summary>
    internal static JsonArray Actual(JsonArray expected)
    {
        var actual = new JsonArray();
        foreach (var row in expected)
        {
            var a = Describe(Resolve(row!));
            var keyed = new JsonObject { ["binding"] = (string)row!["binding"]! };
            if (row["tool"] is { } t) keyed["tool"] = (string)t!;
            foreach (var kv in a) keyed[kv.Key] = kv.Value?.DeepClone();
            if (row["result"] is { } r) keyed["result"] = r.DeepClone();
            actual.Add(keyed);
        }
        return actual;
    }

    internal static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    internal static JsonArray Inventory() => JsonNode.Parse(File.ReadAllText(Path.Combine(FixtureDir, "bound-methods.json")))!["methods"]!.AsArray();

    /// <summary>Rows that differ between two inventories, one line each (empty when equal).</summary>
    internal static List<string> Differences(JsonArray expected, JsonArray actual)
    {
        var faults = new List<string>();
        for (int i = 0; i < Math.Max(expected.Count, actual.Count); i++)
        {
            string e = i < expected.Count ? expected[i]!.ToJsonString() : "(none)", a = i < actual.Count ? actual[i]!.ToJsonString() : "(none)";
            if (e != a) faults.Add($"row {i}: inventory {e}\n   this build {a}");
        }
        return faults;
    }

    [Fact]
    public void Every_bound_method_has_the_signature_the_inventory_records()
    {
        var expected = Inventory();
        var actual = Actual(expected);
        if (RecordDir is { } rec)
        {
            Directory.CreateDirectory(rec);
            File.WriteAllText(Path.Combine(rec, "bound-methods.json"), new JsonObject { ["schema"] = 1, ["methods"] = actual.DeepClone() }.ToJsonString(Indented) + "\n");
            Assert.Fail($"recorded this build's inventory to {rec}; nothing was compared. Copy it into fixtures/binder and run again without SKYWRIGHT_BINDER_RECORD.");
        }
        var faults = Differences(expected, actual);
        Assert.True(faults.Count == 0, "a bound method's signature differs from fixtures/binder/bound-methods.json:\n" + string.Join("\n", faults));
        // every tool the binder binds is in the inventory, and no other
        var listed = expected.Where(r => (string)r!["binding"]! == "tool").Select(r => (string)r!["tool"]!).Order(StringComparer.Ordinal);
        Assert.Equal(HousecarlCalls.BoundMethods.Keys.Order(StringComparer.Ordinal), listed);
    }

    /// <summary>The check rejects a changed signature: the inventory with one parameter renamed, one default changed,
    /// one type changed or one parameter dropped differs from this build.</summary>
    [Fact]
    public void The_inventory_check_rejects_a_renamed_parameter_a_changed_default_a_changed_type_and_a_dropped_one()
    {
        var expected = Inventory();
        var actual = Actual(expected);
        Assert.Empty(Differences(expected, actual));
        JsonArray Mutated(Action<JsonArray> f) { var c = expected.DeepClone().AsArray(); f(c); return c; }
        var tool = expected.Select((r, i) => (r, i)).First(x => (string)x.r!["binding"]! == "tool" && x.r!["params"]!.AsArray().Count > 3).i;
        Assert.NotEmpty(Differences(Mutated(c => c[tool]!["params"]![1]!["name"] = "renamed"), actual));
        Assert.NotEmpty(Differences(Mutated(c => c[tool]!["params"]![2]!["default"] = "\"changed\""), actual));
        Assert.NotEmpty(Differences(Mutated(c => c[tool]!["params"]![1]!["type"] = "Object"), actual));
        Assert.NotEmpty(Differences(Mutated(c => c[tool]!["params"]!.AsArray().RemoveAt(2)), actual));
    }
}
