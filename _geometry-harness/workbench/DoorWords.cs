using System.Globalization;
using HarnessShared;
using System.Text.RegularExpressions;

namespace Workbench;

/// <summary>A geometry.load-door row as a modder reads it. Read from the summary doorprobe wrote (DoorEmit.Summary):
/// "door {door} from {plugin} in {cell}; to {far door} in {arrival}; characters: {reading} from {plugin}'s navmesh; own:
/// {reading}; {across|above|below}", "...; the far door {leads to X|leads nowhere|was removed} with {plugin}; it led back
/// with its own plugin's records", or "...; not judged: {reason}". A row claims only what the check measured (Gate A review
/// ruling 5). Current findings concern return links. Older distance readings do not establish safe arrival.</summary>
internal static partial class DoorWords
{
    internal const string CheckId = "geometry.load-door";
    internal const string PlayerNotChecked = "The landing height alone cannot establish whether the player arrives safely.";

    internal static string? EarlierReceipt(System.Text.Json.JsonElement result, string reason)
    {
        const string walking = "load doors: characters walking on from where the door puts them";
        if (!reason.StartsWith($"extraction-failed: population '{walking}' judged 0 with ", StringComparison.Ordinal)
            || !reason.EndsWith(" unjudgeable: zero findings here is zero assessed subjects", StringComparison.Ordinal)
            || !result.TryGetProperty("coverage", out var data) || data.ValueKind != System.Text.Json.JsonValueKind.Array)
            return null;
        try
        {
            var lines = System.Text.Json.JsonSerializer.Deserialize<CoverageLine[]>(data);
            if (lines is null || lines.Any(x => x is null) || Limits(lines) is not { } limit) return null;
            var missing = lines.Single(x => x.Population == walking).UnjudgeableTotal;
            if (reason != $"extraction-failed: population '{walking}' judged 0 with {missing} unjudgeable: zero findings here is zero assessed subjects")
                return null;
            return $"The earlier scan rejected this check because it could not assess walking. Its saved counts show {limit}";
        }
        catch (System.Text.Json.JsonException) { return null; }
        catch (OverflowException) { return null; }
    }

    // Look up populations by name. Earlier files listed the unassessed walk first.
    internal static string? Limits(IReadOnlyList<CoverageLine>? lines)
    {
        if (lines is null || lines.Any(c => c == null)
            || lines.Count(c => c.Population == "load doors: the far door leads back") != 1
            || lines.Count(c => c.Population == "load doors: characters walking on from where the door puts them") != 1) return null;
        var links = lines.First(c => c.Population == "load doors: the far door leads back");
        var walks = lines.First(c => c.Population == "load doors: characters walking on from where the door puts them");
        if (links is not { Judged: > 0 } || walks is not { Judged: 0, UnjudgeableTotal: > 0 }) return null;
        var count = links.Judged == 1 ? "1 return link checked." : $"{links.Judged:N0} return links checked.";
        return count + " Door records alone cannot show whether the player lands safely or characters can walk away.";
    }

    [GeneratedRegex(@"^door (?<door>.+?) from (?<a>.+?) in (?<cell>[^;]+); to (?<far>\S+) in (?<arr>[^;]+); (?<rest>.+)$")]
    private static partial Regex Head();

    [GeneratedRegex(@"^characters: (?<w>.+?) from (?<b>.+?)'s navmesh; own: (?<o>.+?); (?<side>across|above|below)$")]
    private static partial Regex Arrival();

    [GeneratedRegex(@"^the far door (?<state>leads to \S+|leads nowhere|was removed) with (?<b>.+?); it led back with its own plugin's records$")]
    private static partial Regex Pair();

    [GeneratedRegex(@"^not judged: (?<why>.+)$")]
    private static partial Regex NotJudged();

    [GeneratedRegex(@"^(?<h>[\d.]+) u across and (?<v>[-+]?[\d.]+) u up$")]
    private static partial Regex Measured();

    [GeneratedRegex(@"^more than (?<n>[\d.]+) u across$")]
    private static partial Regex Beyond();

    static string Units(string d) => double.TryParse(d, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? $"{Math.Abs(v):0} units" : d + " units";

    static string Door(string door) => door.Contains('(') ? $"the door {door[..door.IndexOf(" (", StringComparison.Ordinal)]}" : $"the door {door}";

    /// <summary>How far the floor characters walk on is from where they arrive, in words, for the side the row fails on.</summary>
    static string Where(string reading, string side)
    {
        if (Beyond().Match(reading) is { Success: true } b) return $"more than {Units(b.Groups["n"].Value)} away";
        if (Measured().Match(reading) is not { Success: true } m) return reading;
        return side switch
        {
            "above" => $"{Units(m.Groups["v"].Value)} below where they arrive",
            "below" => $"{Units(m.Groups["v"].Value)} above where they arrive",
            _ => $"{Units(m.Groups["h"].Value)} to the side",
        };
    }

    /// <summary>The row in a sentence, or null for a row of another check or a summary of another shape.</summary>
    internal static string? Sentence(string checkId, string summary)
    {
        if (checkId != CheckId) return null;
        string s = Regex.Replace(summary, @"\s+", " ").Trim();
        if (Head().Match(s) is not { Success: true } h) return null;
        string door = Door(h.Groups["door"].Value), a = h.Groups["a"].Value, cell = h.Groups["cell"].Value, arr = h.Groups["arr"].Value, rest = h.Groups["rest"].Value;
        if (Arrival().Match(rest) is { Success: true } x)
        {
            string side = x.Groups["side"].Value, b = x.Groups["b"].Value;
            return $"An older check measured the arrival from {door} in {cell} from {a}: in {arr}, {b}'s navigation surface is "
                   + $"{Where(x.Groups["w"].Value, side)}, and with the navmesh {a} was made for it is {Where(x.Groups["o"].Value, "across")}. "
                   + "That distance does not establish whether characters can walk on after using the door. "
                   + PlayerNotChecked;
        }
        if (Pair().Match(rest) is { Success: true } p)
        {
            string state = p.Groups["state"].Value, b = p.Groups["b"].Value;
            string now = state.StartsWith("leads to ", StringComparison.Ordinal) ? $"now leads to another door ({state["leads to ".Length..]})"
                : state == "leads nowhere" ? "now leads nowhere" : "has been removed";
            return $"{char.ToUpperInvariant(door[0])}{door[1..]} in {cell} from {a} leads to a door in {arr} that {now} because of {b}. With {a}'s own records the two doors led to each other.";
        }
        if (NotJudged().Match(rest) is { Success: true } n)
        {
            string why = n.Groups["why"].Value;
            return $"{char.ToUpperInvariant(door[0])}{door[1..]} in {cell} from {a}: not judged. {char.ToUpperInvariant(why[0])}{why[1..]}{(why.EndsWith('.') ? "" : ".")}";
        }
        return null;
    }
}
