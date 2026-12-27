using SkyWright.Engine;

namespace HarnessShared;

/// <summary>One lost use measured with one set of changes put back (none: the loss itself), from a saved result. <paramref name="Setup"/>
/// and <paramref name="Measurements"/> trace it to the load order, the earlier state and the undo it was measured with.
/// <paramref name="StepAgain"/> is about the step the use was lost at; <paramref name="WholeUse"/> about its completion.</summary>
public sealed record AccessUndoneRow(string UseKey, IReadOnlyList<RepairUnit> PutBack, string Setup, string Measurements, string Strict, string Generous,
                                     string StepAgain, string WholeUse);

/// <summary>What a saved result shows of a lost use when changes are put back: the rows of --undo-cost's report.</summary>
public static class AccessUndoneRows
{
    public static IReadOnlyList<AccessUndoneRow> Of(AccessCheckResult result, AccessUseResult use)
    {
        string key = AccessIdentity.Use(use.Use);
        return [.. result.Measurements.Where(m => m.UseKey == key)
            .GroupBy(m => (m.Arm, m.Baseline, m.ConfigurationKey, Undone: string.Join(" + ", m.UndoneSet.Order(StringComparer.Ordinal)))).Select(g =>
            {
                string To(AccessPass pass) => g.FirstOrDefault(m => m.Pass == pass) is not { } m ? "not measured" : m.AbortReason ?? m.LastStep?.ToString() ?? "nowhere";
                // a strict walk that was stopped, or never taken, answers neither yes nor no
                string Answer(Func<AccessMeasurement, string> of) => g.FirstOrDefault(m => m.Pass == AccessPass.Strict) switch
                {
                    null => "not measured: the strict walk was not taken",
                    { Status: AccessMeasurementStatus.Aborted } m => $"not measured: {m.AbortReason}",
                    { Held: { } held } m => $"not settled: {held.Sentence}{(m.Further is { } on ? " Further on: " + on.Sentence : "")}",
                    var m => of(m),
                };
                return new AccessUndoneRow(key, g.First().Undone, $"{g.Key.Arm} against {g.Key.Baseline}, configuration {g.Key.ConfigurationKey[..Math.Min(8, g.Key.ConfigurationKey.Length)]}",
                                           string.Join(" ", g.Select(m => m.Id)), To(AccessPass.Strict), To(AccessPass.Generous),
                                           Answer(m => m.Reached(use.Outcome.Step) ? "yes" : "no"),
                                           Answer(m => m.Reached(AccessStep.Completion) ? "yes" : $"not shown: it gets to {m.LastStep?.ToString() ?? "nowhere"}"));
            })];
    }

    /// <summary>The changes a lost use's search found to put back, each with how far that is proved; for one that is not proved, what is left open with it put back.</summary>
    public static string Repairs(AccessUseResult use, Func<RepairUnit, string> word) =>
        string.Join(" or ", use.Repairs.Select(r => $"[{string.Join(" + ", r.Units.Select(word))}] {(r.Strength == RepairStrength.Proved ? r.AsBefore ? $"Proved: {AccessRepairWords.Undoing(r, use.Use.Target, word)} restores the way as it was measured before" : "Proved" : $"Likely, not proved: with this put back, {r.Unknown?.Sentence}")}"))
        + (use.Repairs.Count == 0 && use.WorkedTogether.Count == 0 ? "no repair found" : "")
        + string.Join(" ", use.WorkedTogether.Select(w => $"[{string.Join(" + ", w.Units.Select(word))}] These changes together, not proved to be the smallest: a smaller set of them could not be measured."))
        + (use.Search?.UntestedUndos.Where(x => x.Code == NotAssessedCode.UndoLeavesObjects).ToList() is { Count: > 0 } kept ? ". " + string.Join(" ", kept.Select(x => x.Sentence)) : "")
        + (use.Search?.LeftUntried is { } left ? " " + left : "");

    /// <summary>Who the rows of a use speak for, in one sentence. Only a use by one named NPC, from its own place in every row, is the
    /// same NPC measured again; a use by the room's NPCs is an answer for the group.</summary>
    public static string Who(AccessUseResult use, IReadOnlyList<AccessUndoneRow> rows, string name)
    {
        if (AccessActors.IsToken(use.Use.ActorOrClass))
            return $"These rows are for the group of NPCs in the room{(use.SpeaksFor is { } n ? $" (the records name {n})" : "")}: a step is reached when a walk from any of the room's starts reaches it. "
                   + "The saved result does not say which NPC or start that was, so they do not compare one NPC before and after.";
        return rows.Any(r => r.PutBack.Any(u => u.FormKey == use.Use.ActorOrClass))
            ? $"These rows are for {name}, but a change put back in at least one of them is to {name}'s own placement, so the walk may start from another place there."
            : $"Every row is the same NPC, {name}, from the place it stands in, doing the same thing with the same object.";
    }
}
