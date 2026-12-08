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

    /// <summary>The same, read from a receipt's <c>result.coverage</c>; false when the receipt cannot be read.</summary>
    internal static bool ComparedNothing(string receiptPath)
    {
        if (!File.Exists(receiptPath)) return false;
        try
        {
            using var fs = new FileStream(receiptPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var d = JsonDocument.Parse(fs);
            return d.RootElement.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.Object
                   && r.TryGetProperty("coverage", out var cov) && ComparedNothing(cov);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return false; }
    }
}
