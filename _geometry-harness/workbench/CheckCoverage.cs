using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Workbench;

/// <summary>B21: a check that read records but compared no field of them (every difference it met was file bookkeeping, or
/// what another check judges) did not find "nothing": it had nothing to compare. The one reader of that fact for the pill,
/// the run's verdict line and the check's line on Other issues, from the coverage lines runcontrol keeps in the receipt
/// as the probe wrote them (<c>CoverageLine.Compared</c>).</summary>
internal static class CheckCoverage
{
    internal const string NothingCompared = "nothing compared";
    internal const string NothingComparedWhy = "the records it read differ only in what it leaves out (file bookkeeping, or what another check judges), so it compared no field";

    // an emit written before the count had its own key says it only in its note, which the same probe writes from the same counter
    static readonly Regex NoteCount = new(@"\bfields compared (\d+)\b", RegexOptions.CultureInvariant);

    /// <summary>Whether coverage lines (a JSON array) say the check judged something and compared no field. False when no
    /// line carries a compared count: that check compares no fields, and its "nothing found" stands.</summary>
    internal static bool ComparedNothing(JsonElement coverage)
    {
        if (coverage.ValueKind != JsonValueKind.Array) return false;
        long judged = 0, compared = 0; bool counted = false;
        foreach (var line in coverage.EnumerateArray())
        {
            if (line.ValueKind != JsonValueKind.Object) continue;
            if (line.TryGetProperty("Judged", out var j) && j.TryGetInt64(out var jn)) judged += jn;
            if (line.TryGetProperty("Compared", out var c) && c.TryGetInt64(out var cn)) { compared += cn; counted = true; }
            else if (line.TryGetProperty("Note", out var n) && n.ValueKind == JsonValueKind.String && NoteCount.Match(n.GetString()!) is { Success: true } m)
            { compared += long.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture); counted = true; }
        }
        return counted && judged > 0 && compared == 0;
    }

    /// <summary>R32: why a check compared no field, from its coverage lines' own counts: how many it could not judge (with
    /// the most common reason, in the probe's own words) and how many it set aside. <see cref="NothingComparedWhy"/> only
    /// when nothing was left unjudged, where it is true. Null when the lines do not say it compared nothing.</summary>
    internal static string? NothingComparedReason(JsonElement coverage)
    {
        if (!ComparedNothing(coverage)) return null;
        long unjudged = 0, aside = 0, topN = -1; string? top = null;
        foreach (var line in coverage.EnumerateArray())
        {
            if (line.ValueKind != JsonValueKind.Object) continue;
            if (line.TryGetProperty("Unjudgeable", out var u) && u.ValueKind == JsonValueKind.Object)
                foreach (var p in u.EnumerateObject())
                    if (p.Value.TryGetInt64(out var n)) { unjudged += n; if (n > topN) (topN, top) = (n, p.Name); }
            if (line.TryGetProperty("SetAside", out var s) && s.ValueKind == JsonValueKind.Object)
                foreach (var p in s.EnumerateObject())
                    if (p.Value.TryGetInt64(out var n)) aside += n;
        }
        if (unjudged == 0) return NothingComparedWhy;
        static string N(long v) => v.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
        return $"it compared no field: {N(unjudged)} could not be judged (most: {top})" + (aside > 0 ? $", and {N(aside)} were set aside" : "");
    }

    /// <summary>The same, read from a receipt's <c>result.coverage</c>; null when the receipt cannot be read.</summary>
    internal static string? NothingComparedReason(string receiptPath)
    {
        if (!File.Exists(receiptPath)) return null;
        try
        {
            using var fs = new FileStream(receiptPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var d = JsonDocument.Parse(fs);
            return d.RootElement.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.Object
                   && r.TryGetProperty("coverage", out var cov) ? NothingComparedReason(cov) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The same as a yes or no, read from a receipt; false when the receipt cannot be read.</summary>
    internal static bool ComparedNothing(string receiptPath) => NothingComparedReason(receiptPath) is not null;
}
