using System.Text.Json;
using SkyWright.Engine;

namespace HarnessShared;

/// <summary>The names a scan read for the access sentences, from its names file: runcontrol writes the joined access file with
/// them, and the app says a part of that file's sentences with the same ones.</summary>
public static class AccessNamesFile
{
    public static string PathIn(string bundle) => Path.Combine(bundle, "enrichment", "names", "names.json");

    /// <summary>The names of <paramref name="bundle"/>; none when its names step did not run or read none.</summary>
    public static AccessNames In(string bundle)
    {
        if (!File.Exists(PathIn(bundle))) return AccessNames.None;
        using var doc = JsonDocument.Parse(File.ReadAllText(PathIn(bundle)));
        var records = new Dictionary<string, AccessNamed>(StringComparer.Ordinal);
        foreach (var (key, v) in Of(doc.RootElement, "access")) records[key] = new(Text(v, "name"), Text(v, "editorId"));
        var mods = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (plugin, v) in Of(doc.RootElement, "mods")) if (Text(v, "name") is { } name) mods[plugin] = name;
        return new AccessNames(records, mods);
    }

    static IEnumerable<(string Key, JsonElement Value)> Of(JsonElement e, string part) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(part, out var o) && o.ValueKind == JsonValueKind.Object
            ? o.EnumerateObject().Select(p => (p.Name, p.Value)) : [];

    static string? Text(JsonElement e, string part) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(part, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
