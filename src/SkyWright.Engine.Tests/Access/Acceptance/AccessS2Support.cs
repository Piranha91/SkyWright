using System.Numerics;
using System.Text;
using SkyWright.Engine;
using SkyWright.TestKit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Rendering for stage S2's red cases (plan 13): one line per focused use with the parts a case asks about, in a fixed order, so
// each case stays one Assert.Equal of an expected text against the run's text.

/// <summary>Which parts of a use the S2 rendering shows.</summary>
[Flags]
public enum Part
{
    Outcome = 1,
    /// <summary>The outcome's kind only, with its mods (Mod and OtherMod, sorted), without the step.</summary>
    Kind = 2,
    Comparisons = 4,
    Repairs = 8,
    ReachedFrom = 16,
    DependsOn = 32,
    Assessment = 64,
    NotIsolated = 128,
    Codes = 256,
    /// <summary>The units proved needed (plan 9.4, 13.5).</summary>
    Needed = 512,
}

public static class S2
{
    /// <summary>The focused uses of <paramref name="r"/>, one block per use sorted by identity: "use &lt;identity&gt;" and an
    /// indented line per part.</summary>
    public static string Uses(Scene s, AccessCheckResult r, Part parts, Func<AccessUseResult, bool>? only = null)
    {
        var sb = new StringBuilder();
        var uses = r.Uses.Where(u => s.InFocus(u.Use.Target) && (only?.Invoke(u) ?? true)).Select(u => Use(s, u, parts)).Order(StringComparer.Ordinal).ToList();
        sb.Append(r.Kind == AccessCheckKind.NpcAccess ? "npc" : "player").Append(" uses: ").Append(uses.Count).Append('\n');
        foreach (var u in uses) sb.Append(u);
        return sb.ToString();
    }

    public static string Use(Scene s, AccessUseResult u, Part parts)
    {
        var sb = new StringBuilder("use ").Append(s.Sub(AccessIdentity.Use(u.Use))).Append('\n');
        if (parts.HasFlag(Part.Outcome)) sb.Append("  outcome ").Append(s.Outcome(u.Outcome, parts.HasFlag(Part.Codes) ? Show.CodesOnly : Show.Default)).Append('\n');
        if (parts.HasFlag(Part.Kind))
        {
            var mods = new[] { u.Outcome.Mod, u.Outcome.OtherMod }.OfType<string>().Order(StringComparer.OrdinalIgnoreCase);
            sb.Append("  kind ").Append(u.Outcome.Kind).Append(mods.Any() ? " by " + string.Join(", ", mods) : "").Append('\n');
        }
        if (parts.HasFlag(Part.Comparisons))
            foreach (var c in u.Comparisons.Select(c => Comparison(s, c)).Order(StringComparer.Ordinal)) sb.Append("  ").Append(c).Append('\n');
        if (parts.HasFlag(Part.Repairs))
            sb.Append("  repairs ").Append(u.Repairs.Count == 0 ? "none" : string.Join(" or ", u.Repairs.Select(x => $"[{s.Sub(x.Combination)}] {x.Strength}").Order(StringComparer.Ordinal))).Append('\n');
        if (parts.HasFlag(Part.Needed))
            sb.Append("  needed ").Append(u.Needed.Count == 0 ? "none" : string.Join(" + ", u.Needed.Select(n => s.Sub(n.Unit.FormKey)).Order(StringComparer.Ordinal))).Append('\n');
        if (parts.HasFlag(Part.NotIsolated))
            sb.Append("  cause ").Append(u.Search?.NotIsolatedAmong is { } n ? $"not isolated among {n} changes" : "isolated or not searched").Append('\n');
        if (parts.HasFlag(Part.ReachedFrom))
            sb.Append("  reached from ").Append(u.ReachedFrom.Count == 0 ? "none" : string.Join(", ", u.ReachedFrom.Select(x => $"{x.Kind} {s.Sub(x.Subject)}").Order(StringComparer.Ordinal))).Append('\n');
        if (parts.HasFlag(Part.DependsOn))
            foreach (var d in u.DependsOn.Where(d => d.Setup == AccessArms.Combined))
                sb.Append($"  depends in {d.Setup}: actor {s.Sub(d.Actor)}; cells {Join(s, d.Cells)}; doors {Join(s, d.Doors)}; withheld {d.Withheld.Count}\n");
        if (parts.HasFlag(Part.Assessment)) sb.Append("  assessed ").Append(u.Assessment?.ToString() ?? "not stated").Append('\n');
        return sb.ToString();
    }

    static string Join(Scene s, IEnumerable<string> xs) => string.Join(", ", xs.Select(s.Sub).Order(StringComparer.Ordinal));

    public static string Comparison(Scene s, AccessComparison c)
    {
        var t = $"{c.Kind} from {s.Sub(c.From)} to {s.Sub(c.To)}: {c.Verdict}";
        if (c.NoPreviousUse is { } n) t += $" ({n})";
        if (c.Open is { } o) t += $" {o.Code}";
        return t;
    }

    /// <summary>An expected use block, in the rendering's form.</summary>
    public static string Block(string identity, params string[] lines) =>
        "use " + identity + "\n" + string.Concat(lines.Select(l => "  " + l + "\n"));

    /// <summary>An expected list of uses: the header and the blocks sorted as the rendering sorts them.</summary>
    public static string Expected(string cls, params string[] blocks) =>
        $"{cls} uses: {blocks.Length}\n" + string.Concat(blocks.Order(StringComparer.Ordinal));

    public static string Literal(string from, AccessComparisonVerdict v, NoPreviousUseKind? n = null) =>
        $"Literal from {from} to {AccessArms.Combined}: {v}" + (n is { } k ? $" ({k})" : "");

    public static string Viable(string from, AccessComparisonVerdict v, NoPreviousUseKind? n = null) =>
        $"ViableVersion from {from} to {AccessArms.Combined}: {v}" + (n is { } k ? $" ({k})" : "");

    public static string Before => AccessPreviousState.OfArm(AccessArms.WithoutSelection).Key;
    public static string Own(FixturePlugin p) => AccessPreviousState.ModsOwnArm(p.FileName).Key;
    public static string Own(string mod) => AccessPreviousState.ModsOwnArm(mod).Key;

    /// <summary>A block a later plugin stands over the hall door's outdoor side (x -800..-400, y 56..456, 256 high): the door
    /// at (-512, 256) and its arrival at (-600, 256) are inside it, so no way outside reaches the door.</summary>
    public static FixtureRef BlockOutside(Scene s, FixturePlugin p, string label) =>
        s.L(p.SolidOutside(new Vector3(-600, 256, 0), new Vector3(400, 400, 256)), label);
}
