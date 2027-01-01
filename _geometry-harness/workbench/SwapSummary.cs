using System.Globalization;
using System.Text.Json;

namespace Workbench;

/// <summary>What bosprobe saved about a load order's swap files (its <c>swapSummary</c>), in a modder's words: the rows the
/// check's reader lists (<see cref="Rows"/>), and the check's own line (<see cref="Warning"/>, <see cref="Lines"/>).</summary>
internal static class SwapSummary
{
    internal const string CheckId = "geometry.bos-overlay";
    internal const string Setup = "swap files", RandomSwaps = "random swaps", File = "swap file", Refused = "refused swap line";
    const int RefusedOnLine = 5;

    static JsonElement? Of(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("swapSummary", out var s) && s.ValueKind == JsonValueKind.Object ? s : null;
    static string? S(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static int I(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
    static bool Applied(JsonElement s) => s.TryGetProperty("applied", out var v) && v.ValueKind == JsonValueKind.True;
    static List<JsonElement> List(JsonElement e, string k) => e.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().ToList() : [];
    static string N(int n) => n.ToString("N0", CultureInfo.InvariantCulture);
    static string Count(int n, string one, string many) => $"{N(n)} {(n == 1 ? one : many)}";

    /// <summary>What needs the modder: Base Object Swapper is missing or could not be looked for, or a folder went unread.</summary>
    internal static string? Warning(JsonElement root) => Of(root) is { } s ? S(s, "warning") : null;

    static string Totals(JsonElement s) =>
        $"{Count(List(s, "files").Count, "swap file", "swap files")} read ({Count(I(s, "lines"), "line", "lines")}); "
        + (Applied(s) ? $"{N(I(s, "swapped"))} of {N(I(s, "objects"))} placed objects are swapped for another, and {N(I(s, "adjusted"))} are moved, turned, resized or hidden"
                      : "none of their swaps was applied");

    static string? Random(JsonElement s)
    {
        int swapped = I(s, "randomSwapped"), stays = I(s, "randomUnswapped"), adjusted = I(s, "randomAdjusted");
        if (swapped + stays + adjusted == 0) return null;
        var parts = new List<string>();
        if (swapped + stays > 0) parts.Add($"the game picks {Count(swapped + stays, "swap", "swaps")} at random, and SkyWright used the first possibility of each: {N(swapped)} swapped, {N(stays)} left as placed");
        if (adjusted > 0) parts.Add($"it moves, turns, resizes or hides {Count(adjusted, "object", "objects")} at random, and SkyWright used the first possibility");
        return string.Join("; ", parts);
    }

    // without Base Object Swapper the game reads no line at all
    static string Refuses(JsonElement s) => Applied(s) ? "the game refuses" : "the game would refuse";

    static string RefusedLine(JsonElement f) => $"{S(f, "file")} line {I(f, "line")}, \"{S(f, "text")}\": {S(f, "reason")}";

    /// <summary>The check's own line: the totals, the random swaps, and the lines the game refuses with why.</summary>
    internal static List<string> Lines(JsonElement root)
    {
        if (Of(root) is not { } s) return [];
        var lines = new List<string> { Totals(s) };
        if (Random(s) is { } random) lines.Add(random);
        var refused = List(s, "failedLines");
        if (refused.Count > 0)
            lines.Add($"{Refuses(s)} {Count(refused.Count, "line", "lines")}: {string.Join("; ", refused.Take(RefusedOnLine).Select(RefusedLine))}"
                      + (refused.Count > RefusedOnLine ? $"; and {N(refused.Count - RefusedOnLine)} more" : ""));
        return lines;
    }

    /// <summary>One row for the setup, one for the random swaps, one per swap file and one per refused line; never one per
    /// swapped object.</summary>
    internal static IEnumerable<(string Kind, string Said, string Part)> Rows(JsonElement root)
    {
        if (Of(root) is not { } s) yield break;
        if (S(s, "warning") is { } warning) yield return (Setup, warning, "swap-setup");
        yield return (Setup, Sentence(Totals(s)), "swap-totals");
        if (Random(s) is { } random) yield return (RandomSwaps, Sentence(random), "swap-random");
        foreach (var f in List(s, "files"))
            yield return (File, $"{S(f, "name")} ({S(f, "mod")}): {Count(I(f, "lines"), "line", "lines")}, "
                + (Applied(s) ? $"{N(I(f, "swapped"))} swapped, {N(I(f, "adjusted"))} moved, turned, resized or hidden" : "not applied")
                + (I(f, "failed") > 0 ? $", {Count(I(f, "failed"), "line", "lines")} {Refuses(s)}" : "") + ".", "swap-file:" + S(f, "name"));
        foreach (var f in List(s, "failedLines"))
            yield return (Refused, RefusedLine(f) + ".", $"swap-refused:{S(f, "file")}:{I(f, "line")}:{S(f, "text")}");
    }

    static string Sentence(string s) => char.ToUpperInvariant(s[0]) + s[1..] + ".";
}
