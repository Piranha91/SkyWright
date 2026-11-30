using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using SkyWright.Patch;
using Xunit;

namespace WorkbenchTests;

/// <summary>Decoupling stage 2c, trim T1: the binder converts each argument with its own options
/// (<see cref="HousecarlCalls.ArgumentOptions"/>) instead of the MCP SDK's McpJsonUtilities.DefaultOptions, which it used
/// until then. These tests hold the two the same: every setting, and the observable result of converting a corpus of
/// argument shapes to every parameter type the binder binds. The SDK is still here through the app's own MCP server, so
/// its options stay the reference.</summary>
[Trait("tier", "unit")]
public sealed class BinderOptionsTests
{
    static JsonSerializerOptions Sdk => ModelContextProtocol.McpJsonUtilities.DefaultOptions;

    /// <summary>Every public setting as text, the resolver left out (the SDK's chain starts with its own generated
    /// contexts, which describe none of the tools' parameter types; ArgumentOptionsConvertTheCorpusAsTheSdkDoes holds that).</summary>
    static SortedDictionary<string, string> Settings(JsonSerializerOptions o)
    {
        var d = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in typeof(JsonSerializerOptions).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (p.GetIndexParameters().Length > 0 || p.Name is "TypeInfoResolver" or "TypeInfoResolverChain" or "IsReadOnly") continue;
            var v = p.GetValue(o);
            d[p.Name] = v switch
            {
                null => "null",
                System.Collections.Generic.IList<JsonConverter> cs => string.Join(", ", cs.Select(Converter)),
                _ when v.GetType().IsPrimitive || v.GetType().IsEnum || v is string => v.ToString()!,
                _ => v.GetType().FullName!,
            };
        }
        return d;
    }

    static string Converter(JsonConverter c) => c.GetType().FullName + "{" + string.Join(";",
        c.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Select(f => $"{f.Name}={f.GetValue(c) ?? "null"}")) + "}";

    [Fact]
    public void Every_setting_of_the_argument_options_is_the_sdks()
    {
        Assert.True(HousecarlCalls.ArgumentOptions.IsReadOnly);
        Assert.Equal(Settings(Sdk), Settings(HousecarlCalls.ArgumentOptions));
    }

    /// <summary>Argument shapes the app, runcontrol and recordprobe pass (strings, lists, nested objects as dictionaries
    /// and as JSON, numbers and booleans, also as strings, enums by name and number, other letter case, unknown members,
    /// nulls), each as a .NET value and as the JSON a wire reader hands the binder.</summary>
    static IEnumerable<object?> Corpus()
    {
        string[] json =
        {
            "\"REFR\"", "[\"REFR\",\"STAT\"]", "\"000810:HcWbWorld.esm\"", "[\"000810:HcWbWorld.esm\"]", "true", "false", "\"true\"",
            "0", "500", "\"40\"", "-1", "1.5", "null", "[]", "{}",
            "{\"form\":\"fields\",\"fields\":[\"Placement\"],\"depth\":2}", "{\"Form\":\"everything\",\"Depth\":\"3\"}",
            "{\"form\":\"fields\",\"fields\":null,\"extra\":1}", "{\"plugins\":[\"A.esp\"],\"mode\":\"winners\"}",
            "{\"from\":\"000810:HcWbWorld.esm\",\"depth\":1,\"direction\":\"out\"}", "{\"direction\":0}", "{\"direction\":\"OUT\"}",
            "[{\"formid\":\"000810:HcWbWorld.esm\",\"field_path\":\"Placement.Position\",\"value\":\"512,-256,90\"}]",
            "{\"op\":\"set\",\"formid\":\"x\",\"field_path\":\"EditorID\",\"value\":\"y\"}",
        };
        foreach (var j in json) yield return JsonDocument.Parse(j).RootElement.Clone();
        yield return "REFR";
        yield return new[] { "REFR", "STAT" };
        yield return new List<string> { "a", "b" };
        yield return true;
        yield return 500;
        yield return 2.0;
        yield return new Dictionary<string, object?> { ["form"] = "fields", ["fields"] = new[] { "Placement" }, ["depth"] = 2 };
        yield return new Dictionary<string, object?> { ["Form"] = "everything", ["depth"] = "2", ["unknown"] = null };
        yield return new List<Dictionary<string, object?>> { new() { ["formid"] = "000810:HcWbWorld.esm", ["field_path"] = "Placement.Position", ["value"] = "512,-256,90" } };
    }

    /// <summary>Every parameter type of every bound method, the service and the token left out.</summary>
    static IEnumerable<Type> ParameterTypes() => HousecarlCalls.BoundMethods.Values
        .SelectMany(m => m.GetParameters()).Select(p => p.ParameterType)
        .Where(t => t != typeof(CancellationToken) && t != typeof(LoadOrderService)).Distinct();

    /// <summary>What converting <paramref name="value"/> to <paramref name="type"/> gives, as the binder does it (value to
    /// JSON, JSON to the type), written back as JSON with the SDK's options so two results compare as text; or the
    /// exception's type.</summary>
    static string Outcome(object? value, Type type, JsonSerializerOptions o)
    {
        try
        {
            var got = JsonSerializer.SerializeToElement(value, o).Deserialize(type, o);
            return "value " + JsonSerializer.Serialize(got, type, Sdk);
        }
        catch (Exception ex) { return "threw " + ex.GetType().FullName; }
    }

    static List<string> Differences(JsonSerializerOptions a, JsonSerializerOptions b)
    {
        var diffs = new List<string>();
        foreach (var t in ParameterTypes())
            foreach (var v in Corpus())
            {
                string x = Outcome(v, t, a), y = Outcome(v, t, b);
                if (x != y) diffs.Add($"{t.Name} <- {JsonSerializer.Serialize(v, Sdk)}: sdk {x}, own {y}");
            }
        return diffs;
    }

    [Fact]
    public void The_argument_options_convert_the_corpus_as_the_sdks_do()
    {
        Assert.True(ParameterTypes().Count() >= 8, "the binder binds fewer parameter types than the tools take");
        var diffs = Differences(Sdk, HousecarlCalls.ArgumentOptions);
        Assert.True(diffs.Count == 0, string.Join("\n", diffs));
    }

    /// <summary>The comparison sees a difference: options that match names with case, or that do not read numbers from
    /// strings, convert some of the corpus differently. (No tool parameter holds an enum, so the enum converter, kept to
    /// match the SDK's settings, changes no conversion; Every_setting_of_the_argument_options_is_the_sdks holds it.)</summary>
    [Fact]
    public void The_comparison_finds_options_that_differ()
    {
        var caseSensitive = new JsonSerializerOptions(HousecarlCalls.ArgumentOptions) { PropertyNameCaseInsensitive = false };
        Assert.NotEmpty(Differences(Sdk, caseSensitive));
        var strictNumbers = new JsonSerializerOptions(HousecarlCalls.ArgumentOptions) { NumberHandling = JsonNumberHandling.Strict };
        Assert.NotEmpty(Differences(Sdk, strictNumbers));
    }
}
