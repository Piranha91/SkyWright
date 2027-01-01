using HarnessShared;

/// <summary>The rows --emit writes, held apart from Program.cs so --self-test reads exactly what a real run writes.</summary>
static class DriftEmit
{
    public const string SplitKind = "SPLIT", LeftKind = "OBJECTIVE-LEFT", DeletedKind = "QUEST-TARGET-DELETED";

    public static List<Conflict> Conflicts(List<Split> split, List<DeletedTarget> deleted)
    {
        var conflicts = new List<Conflict>();
        foreach (var (s, necessary) in AliasSplits.Emitted(split))
        {
            var alternative = new List<ConflictRecord> { new(s.QuestKey.ToString(), "quest", s.Quest) };

            foreach (var mover in s.MoverList.DefaultIfEmpty(""))
                conflicts.Add(new Conflict(
                    SplitKind, s.QuestPlugin, mover,
                    $"quest '{s.Quest}' aliases '{s.Alias1}' and '{s.Alias2}' were {s.WasApart:N0}u apart in {s.CellThen}, "
                  + (s.DifferentCell ? $"now in different cells ({s.CellNow1} vs {s.CellNow2})" : $"now {s.NowApart:N0}u apart"),
                    necessary, alternative));
        }

        // One row per object and quest, whatever number of the quest's other objects were taken away from it: the sentence
        // gives the one that stood nearest, and every one of them is named as a record a repair could put back instead.
        foreach (var g in split.Where(s => s.Left is not null).GroupBy(s => (s.QuestKey, s.Left!.Ref)))
        {
            var all = g.OrderBy(s => s.WasApart).ThenBy(s => s.Left!.Partner.ToString(), StringComparer.Ordinal).ToList();
            var s = all[0];
            var left = s.Left!;
            int others = all.Count - 1;
            var alternative = new List<ConflictRecord> { new(s.QuestKey.ToString(), "quest", s.Quest) };
            alternative.AddRange(all.Select(x => new ConflictRecord(x.Left!.Partner.ToString(), "moved-ref", x.CellThen)));
            conflicts.Add(new Conflict(LeftKind, s.QuestPlugin, left.Mover, LeftWords(s, left, others),
                new List<ConflictRecord> { new(left.Ref.ToString(), "objective-target", left.Cell) }, alternative));
        }

        foreach (var d in deleted)
            conflicts.Add(new Conflict(DeletedKind, d.QuestPlugin, d.DeletedBy,
                $"{d.Name} {d.Ref} fills a role in quest '{d.Quests[0].Label}'" + (d.Quests.Count > 1 ? $" and {d.Quests.Count - 1} more" : "")
              + $", and {d.DeletedBy} deletes it, so nothing is left to fill the role"
              + (d.Objective is { } o ? $". Its objective \"{o}\" points at it" : ""),
                new List<ConflictRecord> { new(d.Ref.ToString(), "deleted-ref", null) },
                d.Quests.Select(q => new ConflictRecord(q.Key.ToString(), "quest", q.Label)).ToList()));
        return conflicts;
    }

    static string LeftWords(Split s, LeftObject left, int others) =>
        $"Quest '{s.Quest}' " + (left.Objective is { } o ? $"has the objective \"{o}\", which points at" : "has an objective that points at")
      + $" {left.Name} {left.Ref} in {left.Cell}. It stayed where it was, but {left.Mover} moved {left.PartnerName} {left.Partner}, another object of the quest: "
      + $"they were {s.WasApart:N0} u apart and " + (s.DifferentCell ? "are now in another area from each other" : $"are now {s.NowApart:N0} u apart")
      + (others > 0 ? $" ({others} more of the quest's objects were moved away too)" : "")
      + ". Nothing SkyWright reads in the quest says the two must be together, so check whether the objective's object still makes sense where it is.";
}
