using System.Text.Json;
using HarnessShared;

namespace Workbench;

/// <summary>A blocked-path row in a modder's words (item 46): what blocks, how much room it leaves beside it and how sure
/// the check is, with the row's own figures and none of the rule's internal names. The figures are the rows file's fields
/// (blockprobe's RouteCutRows); the thresholds are the rule's own (DetectorModel). The room is the passage the verdict rests
/// on; the per-side lanes are a different measurement (the widest lane on each side), so they are not said beside it.</summary>
internal static class RouteWords
{
    /// <summary>The sentence for a cut row (Blocked or LikelyBlocked), or null for any other verdict.</summary>
    internal static string? Sentence(string verdict, int? passage, int? cap,
                                     int? cutFloat, int? cutRise, bool? onStairs)
    {
        if (verdict is not ("Blocked" or "LikelyBlocked")) return null;
        string room = passage is not { } p ? "It stands across the walking path SkyWright tested here"
            : $"It stands across the walking path SkyWright tested here and leaves {Room(p, cap)} of room beside it";
        string sure = verdict == "Blocked"
            ? $"; NPCs usually cannot get past gaps below SkyWright's {DetectorModel.BlockedBelow:0} u cutoff."
            : "; a gap this size may still hold NPCs up.";
        string height = "";
        if (cutFloat is { } f && f >= DetectorModel.FloatWall)
            height = $" Its underside is {f} u above the floor, too high to step onto, so NPCs meet it as a wall."
                     + (onStairs == true ? " It stands on stairs; whether stairs change this has not been tested in game." : "");
        else if (cutRise is { } h && h > DetectorModel.PhysicalStep && h < DetectorModel.PhysicalStepBandTop && onStairs != true)
            height = $" It rises {h} u above the floor: some NPCs step over that, some do not.";
        return room + sure + height;
    }

    /// <summary>What an object with no route past it reads (<see cref="RouteCutVerdict.NoThroughRoute"/>): the ground was read, and
    /// nothing leads on past the object for it to block. Whether NPCs can still reach the spot itself is not checked. <paramref name="swapNote"/> is the row's caveat that
    /// only one of the game's random swaps was tested.</summary>
    internal static string NoThroughRoute(string? why, string? swapNote = null) => (why?.Contains("under a navcut box", StringComparison.Ordinal) == true
        ? "It stands under a navcut box, where NPCs do not walk, so no walking path crosses it."
        : "It stands in a dead end, so no walking path leads on past it. SkyWright does not check whether NPCs can still reach the end.")
        + (swapNote is { Length: > 0 } ? " " + swapNote : "");

    static string Room(int u, int? cap) => cap is { } c && u >= c ? $"at least {c} u" : $"{u} u";

    // Rows written before 2026-12-08 carry the heights only in the rule's sentence ("floats N u above the floor", "rises N u
    // above the floor"); read them there, so an earlier scan's rows read the same.
    static readonly System.Text.RegularExpressions.Regex FloatIn = new(@"floats (\d+) u above the floor");
    static readonly System.Text.RegularExpressions.Regex RiseIn = new(@"rises (\d+) u above the floor");

    /// <summary>The sentence for a rows-file entry, or null for a verdict that is not a cut.</summary>
    internal static string? Of(JsonElement e)
    {
        string? S(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        int? I(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;
        bool? B(string k) => e.TryGetProperty(k, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
        var why = S("Why") ?? "";
        int? Old(System.Text.RegularExpressions.Regex rx) => rx.Match(why) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var n) ? n : null;
        return Sentence(S("Verdict") ?? "", I("Passage"), I("PassageCap"),
                        I("CutFloat") ?? Old(FloatIn), I("CutRise") ?? Old(RiseIn), B("OnStairs") ?? (why.Contains("stairs materials", StringComparison.Ordinal) ? true : null));
    }
}
