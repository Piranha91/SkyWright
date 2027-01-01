using System.Globalization;
using System.Text.RegularExpressions;

namespace Workbench;

/// <summary>A geometry.load-door row as a modder reads it, from the summary doorprobe wrote (DoorEmit.Summary owns the shapes).
/// A row claims only what the check compared, which is records: where the game finally stands the player is said to be
/// unconfirmed beside the arrival rows.</summary>
internal static partial class DoorWords
{
    internal const string CheckId = "geometry.load-door";

    [GeneratedRegex(@"^door (?<door>.+?) from (?<a>.+?) in (?<cell>[^;]+); to (?<far>\S+) in (?<arr>[^;]+); (?<rest>.+)$")]
    private static partial Regex Head();

    [GeneratedRegex(@"^the far door (?<state>leads to \S+|leads nowhere|was removed) with (?<b>.+?)(?:, carried on by (?<c>.+?))?; it led back with its own plugin's records$")]
    private static partial Regex Pair();

    [GeneratedRegex(@"^(?<b>.+?)(?:, carried on by (?<c>.+?))? moved the far door (?<h>[\d.]+) u across and (?<v>-?[\d.]+) u up; the arrival point was (?<was>[\d.]+) u from the far door and is now (?<now>[\d.]+) u from it$")]
    private static partial Regex Arrival();

    [GeneratedRegex(@"^not judged: (?<why>.+)$")]
    private static partial Regex NotJudged();

    static double Number(Match m, string group) => double.Parse(m.Groups[group].Value, NumberStyles.Float, CultureInfo.InvariantCulture);
    static string Units(double v) => $"{Math.Abs(v):0} units";
    static string Door(string door) => door.Contains('(') ? $"The door {door[..door.IndexOf(" (", StringComparison.Ordinal)]}" : $"The door {door}";
    static string Carried(Match m, string b) => m.Groups["c"].Success ? $" {m.Groups["c"].Value} loads last for that door and carries {b}'s change on." : "";

    /// <summary>The row in a sentence or two, or null for a row of another check or a summary of another shape.</summary>
    internal static string? Sentence(string checkId, string summary)
    {
        if (checkId != CheckId) return null;
        string s = Regex.Replace(summary, @"\s+", " ").Trim();
        if (Head().Match(s) is not { Success: true } h) return null;
        string door = Door(h.Groups["door"].Value), a = h.Groups["a"].Value, cell = h.Groups["cell"].Value, arr = h.Groups["arr"].Value, rest = h.Groups["rest"].Value;
        if (Pair().Match(rest) is { Success: true } p)
        {
            string state = p.Groups["state"].Value, b = p.Groups["b"].Value;
            string now = state.StartsWith("leads to ", StringComparison.Ordinal) ? $"now leads to another door ({state["leads to ".Length..]})"
                : state == "leads nowhere" ? "now leads nowhere" : "has been removed";
            return $"{door} in {cell} from {a} leads to a door in {arr} that {now} because of {b}. With {a}'s own records the two doors led to each other.{Carried(p, b)}";
        }
        if (Arrival().Match(rest) is { Success: true } x)
        {
            string b = x.Groups["b"].Value; double across = Number(x, "h"), up = Number(x, "v");
            string way = Math.Abs(up) < 0.5 ? $"{Units(across)} sideways" : $"{Units(across)} sideways and {Units(up)} {(up > 0 ? "up" : "down")}";
            return $"{door} in {cell} from {a} sends you to a point set for where its partner door in {arr} used to stand. {b} moved that door {way}, "
                   + $"so the arrival point, once {Units(Number(x, "was"))} from the door, is now {Units(Number(x, "now"))} from it.{Carried(x, b)} "
                   + "The two mods' records do not fit each other. Where the game finally stands you is unconfirmed, because it can adjust an arrival.";
        }
        if (NotJudged().Match(rest) is { Success: true } n)
        {
            string why = n.Groups["why"].Value;
            return $"{door} in {cell} from {a}: not judged. {char.ToUpperInvariant(why[0])}{why[1..]}{(why.EndsWith('.') ? "" : ".")}";
        }
        return null;
    }
}
