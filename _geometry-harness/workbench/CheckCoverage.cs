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
    /// <summary>R35: the word for a check whose receipt could not be read: what it found is not known, never "nothing found".</summary>
    internal const string CountsUnread = "counts not read";
    internal const string NothingComparedWhy = "the records differ only in file metadata or fields outside this check";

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
        // R71: only the lost-edit checks count Compared (ConflictReport.Coverage), so what they leave unjudged are fields; the
        // reason is said only when the app has words for it
        string most = KeyWords(top!) is var w && w != NoWords ? $" (most: {w})" : "";
        return $"it compared no field: {N(unjudged)} {(unjudged == 1 ? "field" : "fields")} could not be judged{most}" + (aside > 0 ? $", and {N(aside)} {(aside == 1 ? "was" : "were")} set aside" : "");
    }

    /// <summary>R113: a coverage key is the probe's counter name; the app says it in the modder's words, never the key. A key
    /// written as words (it holds a space) is said as it is; one the app has no words for is said as such.</summary>
    internal static string KeyWords(string key) => key switch
    {
        "NoNavmesh" => "no navmesh under it",
        "NoGeometry" => "no shape to test",
        "Unjudged" => "not judged",
        "NavcutUnder" => "under a navcut box",
        "NavcutBeside" => "beside a navcut box on a triangle SkyWright removes",
        "NavcutStraddles" => "partly under a navcut box",
        "NavcutUnreadable" => "its shape unread, over ground SkyWright excludes under a navcut box",
        "NavcutOverCutNear" => "near a navcut box where the result depends on how much ground is removed",
        "NavcutNotModelled" => "near a navcut shape that is not a box",
        "ShapeUnread" => "its shape could not be read",
        "ShapeTooLarge" => "its model was too large to read",
        "ModelNotFound" => "its model file was not found",   // A-8
        "CannotTell" => "could not tell",
        "NoAuthoredGround" => "no ground placed under it",
        "NoLand" => "no landscape under it",
        "NoReadableGround" => "no readable landscape to measure the water against",
        "NoWaterHeight" => "no record states the water's height",
        "DuplicateCell" => "two cell records share one grid square",
        "UnreadableLand" => "the landscape could not be read",
        "DeclaresNoHeights" => "the landscape has no heights",
        "NoBox" => "no size",
        "MarkerPrimitive" => "a marker",
        "PlacedTrap" => "a trap",
        "EffectVolume" => "an effect volume",
        "TypeOutsideRoles" => "a kind of object it does not measure",
        "OverSizeCap" => "too large to measure",
        "ActorOffNavmesh" => "a character off the navmesh",
        "ActorInSolid" => "a character inside an object",
        "ActorFloating" => "a character above the floor",
        "ActorBuried" => "a character below the floor",
        "ActorUnmeasured" => "a character not measured",
        "self_intersecting_or_self_touching_mesh" => "a model crosses or touches itself, so the check could not tell which side was inside",
        "inconsistent_surface_orientation" => "the faces of a model disagree about which side is inside",
        "ActualSurfacePredicateUnavailable" => "its surface could not be tested",
        "Unmeasured" => "a contact not measured",
        _ when key.Contains(' ') => key,
        _ => NoWords,
    };

    /// <summary>What <see cref="KeyWords"/> says of a key it has no words for.</summary>
    internal const string NoWords = "unrecognized reason";

    /// <summary>R35: what a check's receipt says of its counts: why it compared nothing (null when it compared something,
    /// or compares no field), or, when the receipt cannot be read, the sentence saying so (<see cref="ReceiptCoverage.Unread"/>), so the
    /// check never falls back to "nothing found" on counts nobody read.</summary>
    internal sealed record ReceiptCoverage(string? NothingWhy, string? Unread);

    internal static readonly ReceiptCoverage NoReceipt = new(null, Again("the scan recorded no receipt for it"));

    static string Again(string what) => $"Its counts could not be read: {what}, so whether it found anything is not known. Try \"Run only this check\".";

    /// <summary>A receipt's counts (<see cref="ReceiptCoverage"/>): missing, unreadable, not JSON, or with no result is unread;
    /// a result without coverage lines is a check that compares no field, read, and its "nothing found" stands.</summary>
    internal static ReceiptCoverage FromReceipt(string receiptPath)
    {
        string name = Path.GetFileName(receiptPath);
        if (!File.Exists(receiptPath)) return new(null, Again($"its receipt {name} is missing"));
        try
        {
            using var fs = new FileStream(receiptPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var d = JsonDocument.Parse(fs);
            if (d.RootElement.ValueKind != JsonValueKind.Object || !d.RootElement.TryGetProperty("result", out var r) || r.ValueKind != JsonValueKind.Object)
                return new(null, Again($"its receipt {name} holds no result"));
            return new(r.TryGetProperty("coverage", out var cov) ? NothingComparedReason(cov) : null, null);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        { return new(null, Again($"its receipt {name} could not be read ({ex.Message.TrimEnd('.')})")); }
    }
}
