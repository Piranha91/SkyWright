using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

/// <summary>What one navmesh lets an NPC walk in one setup, as one digest: its triangles by their stored corners and flags, what lies across each side, every link another navmesh of the room has into it, and the doors its triangles belong to.
/// Two setups with the same state have the same walkable surface and the same connections there; nothing is said of the rest of the record.</summary>
/// <param name="Navmesh">The navmesh's form key.</param>
/// <param name="Cell">The room it was read in.</param>
/// <param name="BorderLinks">Links over its border, either way.</param>
public sealed record AccessNavmeshState(string Navmesh, string Cell, string Digest, int Triangles, int BorderLinks)
{
    // the flag bits that say which of the two tables a side's link is in; they belong to a side, and are written with it
    const int SideBits = 0x01 | 0x02 | 0x04;

    /// <summary>The state of <paramref name="mesh"/> in a scene, or why it has none that could be compared. A side is written by its own two corners in the triangle's direction round, so another order of triangles or corners in the record reads the
    /// same, and a link stays with the side that holds it.</summary>
    public static (AccessNavmeshState? State, string? Why) Of(string cell, IReadOnlyList<AccessViewNavmesh> navmeshes, IReadOnlyList<string> borderMismatch, FormKey mesh)
    {
        if (borderMismatch.Count > 0) return (null, "the links between the navmeshes of its room could not be matched");
        var all = new Dictionary<FormKey, NavmeshGeometry>();
        foreach (var n in navmeshes) if (!all.TryAdd(n.Geometry.FormKey, n.Geometry)) return (null, "its room holds the same navmesh twice");
        if (!all.TryGetValue(mesh, out var own)) return (null, "its room does not hold it");
        if (all.Values.FirstOrDefault(g => g.Deleted) is { } deleted) return (null, deleted.FormKey == mesh ? "it is flagged deleted" : "a navmesh beside it is flagged deleted");

        static string P(Vec3 v) => string.Create(CultureInfo.InvariantCulture, $"{v.X + 0f:R},{v.Y + 0f:R},{v.Z + 0f:R}");
        // a triangle by its corners in their own direction round, begun at the least, with the flags that are its own
        static string? Triangle(NavmeshGeometry g, int i)
        {
            if (i < 0 || i >= g.Triangles.Count || Corners(g, g.Triangles[i]) is not { } c) return null;
            string least = new[] { $"{c[0]} {c[1]} {c[2]}", $"{c[1]} {c[2]} {c[0]}", $"{c[2]} {c[0]} {c[1]}" }.Min(StringComparer.Ordinal)!;
            return $"{least} flags {g.Triangles[i].Flags & ~SideBits}";
        }
        static string[]? Corners(NavmeshGeometry g, NavTri t) =>
            new[] { t.A, t.B, t.C }.Any(x => x < 0 || x >= g.Vertices.Count) ? null : [P(g.Vertices[t.A]), P(g.Vertices[t.B]), P(g.Vertices[t.C])];

        // two triangles on the same corners cannot be told apart by them, so neither can a link with one of them
        static string On(string[] c) => string.Join(" ", c.Order(StringComparer.Ordinal));
        var twins = all.ToDictionary(x => x.Key, x => x.Value.Triangles.Select(t => Corners(x.Value, t)).OfType<string[]>().Select(On).GroupBy(c => c, StringComparer.Ordinal).Where(c => c.Count() > 1).Select(c => c.Key).ToHashSet(StringComparer.Ordinal));
        if (twins[mesh].Count > 0) return (null, "two of its triangles have the same corners");
        bool Twin(NavmeshGeometry g, int i) => twins[g.FormKey].Contains(On(Corners(g, g.Triangles[i])!));
        const string twin = "a triangle beside it that it is linked with has the same corners as another";

        var lines = new List<string>(); int border = 0;
        const string nowhere = "one of its links leads to no triangle that was read";
        foreach (var (key, g) in all)
            for (int i = 0; i < g.Triangles.Count; i++)
            {
                var t = g.Triangles[i];
                if (key == mesh && Triangle(g, i) is null) return (null, "one of its triangles has no corner that was read");
                // a triangle beside it that cannot be read matters where it links into this navmesh, which is asked below
                var read = Corners(g, t); var c = read ?? ["", "", ""];
                string me = read is null ? "" : Triangle(g, i)!;
                if (key == mesh) lines.Add("triangle " + me);
                foreach (var (link, bit, from, to) in new[] { (t.EdgeLink01, 0x01, c[0], c[1]), (t.EdgeLink12, 0x02, c[1], c[2]), (t.EdgeLink20, 0x04, c[2], c[0]) })
                {
                    bool table = (t.Flags & bit) != 0; string side = $"{me} side {from} {to}{(table ? " by the table" : "")}";
                    if (link < 0) { if (key == mesh) lines.Add($"{side}: nothing"); continue; }
                    var (into, at, type) = (key, (int)link, 0);
                    if (table)
                    {
                        if (g.EdgeLinks is not { } entries || link >= entries.Count) return (null, key == mesh ? nowhere : "a link of a navmesh beside it leads to no place that was read");
                        (into, at, type) = (entries[link].Mesh, entries[link].TriangleIndex, entries[link].Type);
                    }
                    if (key != mesh && into != mesh) continue;
                    if (read is null) return (null, "a triangle beside it that links into it could not be read");
                    if (!all.TryGetValue(into, out var other)) return (null, "one of its links leads to a navmesh that was not read");
                    if (Triangle(other, at) is not { } across) return (null, nowhere);
                    if (key != mesh && Twin(g, i) || into != mesh && Twin(other, at)) return (null, twin);
                    if (into != key) border++;
                    lines.Add($"{(key == mesh ? "" : $"from {key} ")}{side}: {into} {across} type {type}");
                }
            }
        foreach (var d in own.DoorTriangles ?? [])
        {
            if (Triangle(own, d.TriangleBeforeDoor) is not { } before) return (null, "one of its doors belongs to no triangle that was read");
            lines.Add($"door {d.Door} at {before}");
        }
        lines.Sort(StringComparer.Ordinal);
        string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("navmesh state 1\n" + string.Join("\n", lines))));
        return (new(mesh.ToString(), cell, digest, own.Triangles.Count, border), null);
    }

    public static (AccessNavmeshState? State, string? Why) Of(AccessScene scene, FormKey mesh) => Of(scene.Cell.ToString(), scene.Navmeshes, scene.NavmeshBorderMismatch, mesh);
}

/// <summary>For one proved repair of a row's use that undoes a navmesh edit: that change, all the changes of the repair (<see cref="RepairUnit.Identity"/>), and the navmesh as the proof walked it. Null: the scan kept none.</summary>
public sealed record AccessNavmeshBefore(string Change, IReadOnlyList<string> Repair, AccessNavmeshState? State);

/// <summary>The evidence that a navmesh was put back: its state in the earlier scan's proof and in the later scan's own records.</summary>
public sealed record AccessNavmeshMatch(AccessNavmeshState Earlier, AccessNavmeshState Later);

/// <summary>The one rule for whether a navmesh edit is shown put back: the state that the proved repairs of that very use walked, against the later scan's.</summary>
public static class AccessNavmeshProof
{
    public const string PutBack = "The walkable surface and connections match those before the edit.",
                        Differs = "The walkable surface and connections do not match those before the edit, which does not show whether the change still blocks the way.",
                        NotKept = "The earlier scan did not keep the navmesh as it was before the edit, so nothing shows whether it was put back.",
                        TwoKept = "The earlier scan kept two different versions of the navmesh from before the edit, so nothing shows whether it was put back.",
                        NotProved = "The earlier scan proved no repair of this interaction by undoing that navmesh edit, so nothing shows whether it was put back.",
                        Added = "Whether the navmesh that the mod had added is gone was not looked up.",
                        NotTheEarlier = "The later result calls the navmesh put back, and its evidence does not match the earlier scan, so that is not taken.";

    public static string Unread(string why) => $"Whether the navmesh was put back is not known, because {why}.";

    internal static bool IsEdit(RepairUnit u) => u is { Kind: RepairUnitKind.NavmeshRecord, Undo: UndoKind.NavmeshBackToBaseline };
    internal static bool IsEdit(string change) => change.StartsWith(RepairUnitKind.NavmeshRecord + "|", StringComparison.Ordinal) && change.EndsWith("|" + UndoKind.NavmeshBackToBaseline, StringComparison.Ordinal);

    /// <summary>What a row keeps for the navmesh edits of its use's proved repairs; null: there is none.</summary>
    internal static IReadOnlyList<AccessNavmeshBefore>? Of(IReadOnlyList<AccessRepair> proved) =>
        proved.OrderBy(r => AccessCauses.RepairKey(r.Units), StringComparer.Ordinal).SelectMany(r => r.Units.Where(IsEdit).OrderBy(u => u.Identity, StringComparer.Ordinal).Select(u =>
            new AccessNavmeshBefore(u.Identity, [.. r.Units.Select(x => x.Identity).Order(StringComparer.Ordinal)],
                                    (r.NavmeshesBefore ?? []).Where(s => s is not null && AccessIdentity.SameSlot.Equals(s.Navmesh, u.FormKey)).ToList() is { Count: 1 } one ? one[0] : null))).ToList() is { Count: > 0 } kept ? kept : null;

    /// <summary>The state from before the edit, by the row's own entries alone: one for every repair its warning proves for that use with this change, and all the same; else why there is none.</summary>
    internal static (AccessNavmeshState? State, string? Why) Kept(IReadOnlyList<AccessFinding> warnings, AccessRow row, string change)
    {
        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        var sets = (warnings.FirstOrDefault(w => w.FindingId == row.FindingId)?.Impacts.FirstOrDefault(i => AccessIdentity.Same.Equals(AccessIdentity.Use(i.Use), AccessIdentity.Use(row.Use)))?.Repairs ?? [])
            .Where(r => r.Any(u => IsEdit(u) && Same(u.Identity, change))).Select(AccessCauses.RepairKey).ToList();
        if (sets.Count == 0) return (null, NotProved);
        var states = new List<AccessNavmeshState>();
        foreach (var set in sets)
        {
            var its = (row.NavmeshesBefore ?? []).Where(b => b?.Repair is not null && Same(b.Change, change) && Same(string.Join("\n", b.Repair.Order(StringComparer.Ordinal)), set)).ToList();
            if (its is not [{ State: { Digest.Length: > 0 } state }] || !Same(state.Navmesh, change.Split('|')[1])) return (null, NotKept);
            states.Add(state);
        }
        return states.Distinct().Count() == 1 ? (states[0], null) : (null, TwoKept);
    }

    /// <summary>Whether a later result's evidence shows the navmesh put back, by the earlier join that is at hand: both its states are the one kept there.</summary>
    internal static bool Holds(IReadOnlyList<AccessFinding> warnings, AccessRow row, string change, AccessNavmeshMatch? match) =>
        match is not null && Kept(warnings, row, change).State is { } kept && match.Earlier == kept && match.Later == kept;

    /// <summary>The same as far as the evidence goes by itself, where the earlier join is not at hand.</summary>
    internal static bool Agrees(string change, AccessNavmeshMatch? match) =>
        match is { Earlier: { Digest.Length: > 0 } was, Later: { } now } && was == now && IsEdit(change) && AccessIdentity.SameSlot.Equals(was.Navmesh, change.Split('|')[1]);
}
