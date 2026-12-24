namespace SkyWright.Engine;

/// <summary>Whether a row of another check is new with the selected mods. NotCompared: nobody asked.</summary>
public enum AccessRowStanding { NotCompared, New, AlreadyThere, CannotTell }

/// <summary>One row of another check as the saved join keeps it: its identity in that check, the link it names, and whether the
/// break is new with the selected mods, with the sentence that says why. Two rows can share <paramref name="Row"/> and differ in
/// <paramref name="Connection"/>, because the navmesh check leaves the triangle a link starts from out of its identity.</summary>
public sealed record AccessComparedRow(string Row, string? Title, AccessConnection? Connection, bool IsLead, AccessRowStanding Standing, string Why);

/// <summary>Compares another check's rows of the load order with the selected mods with its rows of the load order without them.
/// Two broken links are one break only when both name the triangle they start from and it is the same; a link saved without it, or
/// only suspected without the mods, proves nothing. The rows of no link are compared by that check's own identity.</summary>
public static class AccessRowComparison
{
    public const string NoBaseline = "there is no verified result of the navmesh check for your load order without the selected mods";

    /// <summary>The rows of <paramref name="selected"/>, each with its standing and reason. <paramref name="baseline"/>: the same
    /// check's rows without the selected mods, or null when there is no such result, for the reason <paramref name="whyNoBaseline"/>.</summary>
    public static IReadOnlyList<OtherCheckRow> Of(IReadOnlyList<OtherCheckRow> selected, IReadOnlyList<OtherCheckRow>? baseline, string? whyNoBaseline = null) =>
        selected.Select(r =>
        {
            var (standing, why) = baseline is null ? (AccessRowStanding.CannotTell, whyNoBaseline ?? NoBaseline) : Standing(r, baseline);
            return r with { Standing = standing, StandingWhy = why };
        }).ToList();

    const string Unnamed = "that warning was saved without the triangle its link starts from, and your load order without the selected mods has a broken link that fits it";
    const string UnnamedOlder = "a warning that fits it in your load order without the selected mods was saved without a triangle of its link";
    const string NotMeasuredOlder = "the navmesh check did not measure that link in your load order without the selected mods";
    const string Older = "the same link is broken in your load order without the selected mods too";

    static (AccessRowStanding, string?) Standing(OtherCheckRow r, IReadOnlyList<OtherCheckRow> baseline)
    {
        if (r.LinkedNavmesh is null)
            return baseline.Any(b => b.CheckId == r.CheckId && Eq(b.Identity, r.Identity)) ? (AccessRowStanding.AlreadyThere, null) : (AccessRowStanding.New, null);
        var fit = baseline.Where(b => b.CheckId == r.CheckId && Eq(KindOf(b), KindOf(r)) && Eq(b.NavmeshRecord, r.NavmeshRecord) && Eq(b.LinkedNavmesh, r.LinkedNavmesh)
                                      && (b.LostConnection is null || r.LostConnection is null || b.LostConnection.Same(r.LostConnection))).ToList();
        if (fit.Count == 0) return (AccessRowStanding.New, null);
        if (!Named(r)) return (AccessRowStanding.CannotTell, r.LostConnection is null ? r.NotComparable ?? Unnamed : Unnamed);
        var same = fit.Where(Named).ToList();
        return same.Any(b => !b.IsLead) ? (AccessRowStanding.AlreadyThere, Older)
             : (AccessRowStanding.CannotTell, same.Count > 0 ? NotMeasuredOlder : UnnamedOlder);
    }

    static bool Named(OtherCheckRow r) => r.LostConnection is { } c && c.Transition.From != AccessConnections.TriangleNotNamed;
    static string KindOf(OtherCheckRow r) => r.Identity.Split('|')[0];
    static bool Eq(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static string Sentence(OtherCheckRow r) => r.Standing switch
    {
        AccessRowStanding.New => $"This break is new with the selected mods, because your load order without them has no such {(r.LinkedNavmesh is null ? "warning" : "broken link")}.",
        AccessRowStanding.AlreadyThere => $"This break is not new with the selected mods, because {(r.LinkedNavmesh is null ? "the same warning is there without them too" : "the same link is broken in your load order without them too")}.",
        _ => $"Whether this break is new with the selected mods cannot be told, because {r.StandingWhy}.",
    };

    /// <summary>The rows as the saved join keeps them, in one order whatever order they came in.</summary>
    public static IReadOnlyList<AccessComparedRow> Saved(IReadOnlyList<OtherCheckRow> rows) =>
        rows.Where(r => r.Standing != AccessRowStanding.NotCompared).OrderBy(r => r.CheckId, StringComparer.Ordinal).ThenBy(r => r.Identity, StringComparer.Ordinal)
            .ThenBy(r => r.LostConnection?.Key, StringComparer.Ordinal).Select(r => new AccessComparedRow(r.Identity, r.Title, r.LostConnection, r.IsLead, r.Standing, Sentence(r))).ToList();

    /// <summary>How many measured breaks are new with the selected mods; a warning of the join that one of them hosts is in this number.</summary>
    public static int New(IReadOnlyList<AccessComparedRow> rows) => rows.Count(r => r.Standing == AccessRowStanding.New && !r.IsLead);
}
