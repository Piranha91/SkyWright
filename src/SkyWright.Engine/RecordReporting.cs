using System.Text.Json;
using System.Text.RegularExpressions;

namespace SkyWright.Engine;

/// <summary>Read-time policy. Never use to limit a record comparison or choose geometry subjects.</summary>
public static class RecordReporting
{
    static readonly Regex Context = Load();
    static Regex Load()
    {
        using var stream = typeof(RecordReporting).Assembly.GetManifestResourceStream("record-reporting.json")
            ?? throw new InvalidOperationException("The record reporting rules are missing. Reinstall SkyWright.");
        using var data = JsonDocument.Parse(stream);
        return new Regex(@"\A(?:" + data.RootElement.GetProperty("contextOnly").GetString() + @")\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    }

    public static bool ContextOnly(string kind, string? type, string? field, IReadOnlyList<string>? paths = null)
    {
        bool Match(string path) => Context.IsMatch($"{kind}|{type}|{path}");
        return (paths is { Count: > 0 } || !string.IsNullOrEmpty(field))
            && (string.IsNullOrEmpty(field) || Match(field)) && (paths is null || paths.All(Match));
    }
}
