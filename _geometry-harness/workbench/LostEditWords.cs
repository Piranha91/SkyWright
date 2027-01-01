using HarnessShared;
using SkyWright.Engine;

namespace Workbench;

/// <summary>One changed field behind a lost-edit row: the field, its three values, and the check's own sentence.</summary>
internal sealed record LostEditField(string Identity, string Field, string? Lost, string? Winner, string? MadeWith, string Sentence);

/// <summary>A record change one mod made and another mod's plugin undoes, as the modder reads it: one row for each object,
/// whatever number of its fields changed, with every field's own sentence kept behind the row. The form-list check's rows
/// stay one for each item (its help says so), so they are left alone.</summary>
internal static class LostEditWords
{
    const string Player = "000014:Skyrim.esm";
    const long InitiallyDisabled = 0x800, Deleted = 0x20;

    internal static LostEditField? FieldOf(string check, Conflict c, ConflictRecord r, string identity) =>
        c.Kind == "LOST-EDIT" && check is LostEditRule.FieldsCheck or LostEditRule.CellsCheck && c.Field is { Length: > 0 } field
            ? new(identity, field, r.Values?.GetValueOrDefault("lost"), r.Values?.GetValueOrDefault("winner"), r.Values?.GetValueOrDefault("overridden"), c.Summary ?? "") : null;

    /// <summary>The rows with each object's lost fields joined, in their first field's place. Only rows alike in everything
    /// but the field are joined: a field another scan already had stays apart from a new one.</summary>
    internal static List<FindingRow> Group(IReadOnlyList<FindingRow> rows)
    {
        var groups = rows.Where(r => r.Edits.Count > 0)
            .ToLookup(r => (r.CheckId, r.RefKey, r.A, r.B, r.NewOnArm, r.NotComparedWhy, r.Arm, r.Source, r.Standing));
        var done = new HashSet<object>();
        var result = new List<FindingRow>(rows.Count);
        foreach (var r in rows)
        {
            if (r.Edits.Count == 0) { result.Add(r); continue; }
            var key = (r.CheckId, r.RefKey, r.A, r.B, r.NewOnArm, r.NotComparedWhy, r.Arm, r.Source, r.Standing);
            if (!done.Add(key)) continue;
            var edits = groups[key].SelectMany(x => x.Edits).ToList();
            result.Add(r with { Edits = edits, Summary = Lead(r.A, r.B, edits, r.CheckId == LostEditRule.CellsCheck) + "\n" + string.Join("\n", edits.Select(e => e.Sentence)) });
        }
        return result;
    }

    /// <summary>What happened to the object, in one sentence.</summary>
    internal static string Lead(string loser, string winner, IReadOnlyList<LostEditField> edits, bool cell = false)
    {
        var said = new List<string>();
        var left = edits.ToList();
        LostEditField? Take(string field) { var e = left.FirstOrDefault(x => x.Field == field); if (e is not null) left.Remove(e); return e; }
        var flags = Take("SkyrimMajorRecordFlags"); var parent = Take("EnableParent");
        if (flags is not null || parent is not null)
        {
            var (was, now) = (Presence(flags?.Lost, parent?.Lost), Presence(flags?.Winner, parent?.Winner));
            said.Add((was, now) switch
            {
                (Seen.Gone, Seen.There) => $"{loser} removed this object, and {winner} brings it back",
                (Seen.There, Seen.Gone) => $"{loser} kept this object, and {winner} removes it",
                (Seen.Off, Seen.There) => $"{loser} switched this object off at the start of the game, and {winner} leaves it on",
                (Seen.There, Seen.Off) => $"{loser} left this object on at the start of the game, and {winner} switches it off",
                _ when parent is not null => $"{loser} changed what switches this object on and off, and {winner} undoes that",
                _ => $"{loser} changed this record's flags, and {winner} undoes that",
            });
        }
        if (Take("Base") is { } swap)
            said.Add($"{loser} swapped this object for another, and {winner} " + (swap.Winner is not null && swap.Winner == swap.MadeWith ? "puts the old one back" : "uses a different one"));
        var door = new[] { Take("TeleportDestination"), Take("NavigationDoorLink") }.Any(e => e is not null);
        if (door) said.Add($"{loser} changed where this door leads, and {winner} undoes that");
        if (left.Count > 0)
            said.Add($"{loser} changed {(cell ? "this cell's" : "its")} {Listed(left.Select(e => Words(e.Field)).Distinct().ToList())}, and {winner} undoes that");
        return string.Join(". ", said) + ".";
    }

    enum Seen { There, Off, Gone }

    /// <summary>Whether the object is there when a game starts: deleted or held off for good (switched opposite to the
    /// player, who is always there), off until something switches it on, or there.</summary>
    static Seen Presence(string? flags, string? parent)
    {
        long bits = RecordFieldScope.Shipped.RecordFlags("SkyrimMajorRecordFlags", flags) ?? 0;
        if ((bits & Deleted) != 0 || parent?.Contains("Reference=" + Player, StringComparison.OrdinalIgnoreCase) == true
            && parent.Contains("SetEnableStateToOppositeOfParent", StringComparison.Ordinal)) return Seen.Gone;
        return (bits & InitiallyDisabled) != 0 ? Seen.Off : Seen.There;
    }

    static string Words(string field) => System.Text.RegularExpressions.Regex.Replace(field, "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant();
    static string Listed(IReadOnlyList<string> xs) => xs.Count == 1 ? xs[0] : string.Join(", ", xs.Take(xs.Count - 1)) + " and " + xs[^1];
}
