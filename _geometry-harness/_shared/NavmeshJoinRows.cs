using SkyWright.Engine;

namespace HarnessShared;

/// <summary>The navmesh check's saved warnings as the access join compares them: each with the identity the check's own format
/// gives it (<see cref="ConflictIo.RowIdentity"/>), its title as the app shows it (<see cref="NavmeshRowWords"/>), the navmeshes
/// a repair of it edits and, for a broken border link, that link. A warning that says no link says why it cannot be compared.
/// Links that differ only in the triangle they start from share that identity and stay rows of their own here.</summary>
public static class NavmeshJoinRows
{
    public const string NoLink = "that warning names the whole navmesh and not one connection in it";
    public const string NoTriangle = "that warning was saved without the triangle its link leads to";

    /// <summary>The kinds that are one broken link from one navmesh to a triangle of another.</summary>
    static readonly HashSet<string> Links = new(StringComparer.Ordinal) { "EDGE-IDX", "EDGE-NAV", "EDGE-NOMATCH", "EDGE-ONEWAY" };

    public static IReadOnlyList<OtherCheckRow> Of(ConflictFile file)
    {
        var rows = new List<OtherCheckRow>();
        foreach (var c in file.Conflicts)
        {
            var other = c.Alternative is { Count: > 0 } alt ? alt[0] : null;
            // a door's row names the door, and a row whose defect was measured gone is no warning
            foreach (var r in c.Necessary.Where(r => r.Role == "navmesh" && r.Physical != PhysicalState.Gone))
            {
                bool link = Links.Contains(c.Kind) && other is not null;
                var connection = link && other!.Triangle is { } to ? AccessConnections.NavmeshLink(r.FormKey, other.FormKey, to, r.Triangle) : null;
                rows.Add(new OtherCheckRow(NavmeshRowWords.CheckId, ConflictIo.RowIdentity(c.Kind, r.FormKey, other?.FormKey, c.A, other?.Triangle), connection, r.FormKey)
                {
                    // only a defect the check measured is proved; the rest are leads
                    IsLead = r.Physical != PhysicalState.Holds,
                    Title = $"{NavmeshRowWords.KindTitle(c.Kind)}: {NavmeshRowWords.Line(r.FormKey, r.Label, c.Summary, other?.FormKey, other?.Triangle, NavmeshRowWords.Mods(c.A, c.B))}",
                    LinkedNavmesh = link ? other!.FormKey : null,
                    NotComparable = connection is not null ? null : link ? NoTriangle : NoLink,
                });
            }
        }
        return rows.OrderBy(r => r.Identity, StringComparer.Ordinal).ThenBy(r => r.LostConnection?.Key, StringComparer.Ordinal).ThenBy(r => r.IsLead)
                   .DistinctBy(r => (r.Identity, r.LostConnection?.Key)).ToList();
    }
}
