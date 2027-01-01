using HarnessShared;

namespace Workbench;

/// <summary>The quest check's words in the app, and the one place its rows meet the floating-object check's. A mod that
/// moves a table out from under a quest's note gives two rows on one note: the note rests on nothing, and the quest's
/// objective points at a note whose surroundings left. That is one problem, so it is listed once, as the floating object,
/// and that row says which objective points at it.</summary>
internal static class QuestObjectRows
{
    internal const string CheckId = "functional.quest-alias-split", ContactCheck = "geometry.placement-contact";
    /// <summary>driftprobe's kind for an objective's object left behind (DriftEmit).</summary>
    internal const string LeftKind = "OBJECTIVE-LEFT";
    /// <summary>driftprobe's coverage line for the pairs quests name (AliasStated.Population); its note is the line in words.</summary>
    internal const string PairsPopulation = "pairs of roles that quests name";

    /// <summary>Each left-behind row whose object, and whose two mods, a listed floating-object row already names goes onto that
    /// row; every other row is returned as it was. A row both load orders have is not listed, so nothing joins it.</summary>
    internal static (List<ConflictRow> Rows, List<FindingRow> Findings, int Joined) Join(List<ConflictRow> rows, List<FindingRow> findings)
    {
        static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        var kept = new List<FindingRow>();
        rows = [.. rows];
        int joined = 0;
        foreach (var f in findings)
        {
            int at = f.CheckId != CheckId || f.Kind != LeftKind || f.NewOnArm == false ? -1
                : rows.FindIndex(r => r.CheckId == ContactCheck && r.NewOnArm != false && Same(r.RefKey, f.RefKey)
                                      && (Same(r.A, f.A) && Same(r.B, f.B) || Same(r.A, f.B) && Same(r.B, f.A)));
            if (at < 0) { kept.Add(f); continue; }
            rows[at] = rows[at] with { QuestNote = rows[at].QuestNote is { } said ? said + " " + f.Summary : f.Summary };
            joined++;
        }
        return (rows, kept, joined);
    }

    /// <summary>The check's own lines: how many of the pairs quests name it could judge, and the rows listed elsewhere.</summary>
    internal static List<string> Lines(CoverageLine? pairs, int joined)
    {
        var lines = new List<string> { pairs?.Note is { Length: > 0 } note ? note.TrimEnd('.') : "How many of the pairs quests name could be judged was not recorded" };
        if (joined > 0)
            lines.Add($"{joined:N0} {(joined == 1 ? "object a quest objective points at is" : "objects quest objectives point at are")} listed under \"{ProbeNames.Of(ContactCheck)}\", with the quest named there");
        return lines;
    }
}
