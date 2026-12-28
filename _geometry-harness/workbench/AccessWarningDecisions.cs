using SkyWright.Engine;

namespace Workbench;

/// <summary>A member row whose stored decision no longer fits: its identity and why, for a changed condition in the engine's words
/// (<see cref="SkyWright.Engine.AccessDecisions.ReopenBecause"/>), for the place that broke in
/// <see cref="AccessWarningDecisions.BreakChanged"/>'s.</summary>
internal sealed record AccessMemberChange(string Identity, string Why);

/// <summary>How a warning (or one interaction of it) stands against the stored decisions: decided only when every member row
/// has a decision that applies; <paramref name="New"/> the members with no decision while others have one (new on this run);
/// <paramref name="Changed"/> the members whose decision no longer fits; <paramref name="Verdict"/> the members' common
/// verdict, null when they differ or none is decided.</summary>
internal sealed record AccessWarningStanding(Standing Standing, string? Verdict, int Decided, int Members,
                                             IReadOnlyList<AccessMemberRow> New, IReadOnlyList<AccessMemberChange> Changed)
{
    /// <summary>How many members hold each verdict, in <see cref="Decisions.Verdicts"/>' order; a verdict none holds is left out.</summary>
    public IReadOnlyList<(string Verdict, int Members)> Verdicts { get; init; } = [];

    /// <summary>The members are decided differently, so the warning has no one verdict.</summary>
    internal bool Mixed => Verdicts.Count > 1;
}

/// <summary>A warning's standing beside what a filter shows of it: <paramref name="Shown"/> is of the interactions inside the
/// filter, <paramref name="Whole"/> of the warning, so a warning decided differently for its interactions still reads as mixed
/// when the ones shown agree.</summary>
internal sealed record AccessFilteredStanding(AccessWarningStanding Whole, AccessWarningStanding Shown);

/// <summary>Decisions on access warnings, stored per member row (plan 2.9, 13.116 ruling 6, 13.117 items 1 to 4): deciding a
/// warning writes one decision per member row under the row identity exactly as the result gives it (never lower-cased,
/// compared exactly); a member's own earlier decision that the group action replaces is kept inside the new one, and undoing
/// the group action puts it back; undo touches only the rows the group action wrote, and every one of them, whether or not
/// this scan still lists it.</summary>
internal static class AccessWarningDecisions
{
    /// <summary>Decides every member row of <paramref name="w"/>; how many decisions were written.</summary>
    internal static int Decide(DecisionStore store, string instance, string profile, AccessWarningRow w, string verdict, string reason, DateTimeOffset when)
    {
        if (!Decisions.Verdicts.Contains(verdict)) throw new ArgumentException($"'{verdict}' is not a verdict; use one of {string.Join(", ", Decisions.Verdicts)}.");
        foreach (var m in w.Members)
        {
            var prior = store.FindExact(instance, profile, m.Identity);
            // deciding the same warning again keeps the row's own earlier decision to restore, not the first group decision
            var replaced = prior is { Group: { } g } && g == w.FindingId ? prior.Replaced : prior;
            store.Put(new Decision(instance, profile, AccessRows.CheckOf(m.Kind), m.Identity, verdict, reason, when, new RowState(null, "", ""), [], "")
            { Conditions = m.Conditions.ToList(), Breaks = m.Breaks.ToList(), Inputs = m.Inputs, Group = w.FindingId, Replaced = replaced });
        }
        return w.Members.Count;
    }

    /// <summary>Undoes the group decision on <paramref name="w"/>: each row the group action wrote gets back the decision it
    /// replaced, or none, also a row that is not among the warning's members in this scan, so a member that comes back later
    /// does not bring the undone decision with it. A row decided otherwise since is left as it is, and no longer keeps the
    /// undone decision to go back to. How many rows it touched.</summary>
    internal static int Undo(DecisionStore store, string instance, string profile, AccessWarningRow w)
    {
        int n = 0;
        foreach (var d in store.Of(instance, profile).Where(d => AccessRows.IsAccessCheck(d.CheckId) && Holds(d, w.FindingId)).ToList())
        {
            if (Without(d, w.FindingId) is { } kept) store.Put(kept);
            else store.RemoveExact(instance, profile, d.RowKey);
            if (d.Group == w.FindingId) n++;
        }
        return n;
    }

    /// <summary>Whether the decision, or one it replaced, was written by the group decision on <paramref name="group"/>.</summary>
    static bool Holds(Decision? d, string group) => d is not null && (d.Group == group || Holds(d.Replaced, group));

    /// <summary>The decision as it stands with the group decision on <paramref name="group"/> taken out; null when nothing is left.</summary>
    static Decision? Without(Decision? d, string group) =>
        d is null ? null : d.Group == group ? Without(d.Replaced, group) : d with { Replaced = Without(d.Replaced, group) };

    internal static AccessWarningStanding StandingOf(DecisionStore store, string instance, string profile, AccessWarningRow w) =>
        Of(store, instance, profile, w.Members);

    /// <summary>One interaction of a warning: its own member rows under that warning.</summary>
    internal static AccessWarningStanding StandingOf(DecisionStore store, string instance, string profile, AccessWarningRow w, AccessImpactRow impact) =>
        Of(store, instance, profile, w.Members.Where(m => impact.Members.Contains(m.Identity, StringComparer.Ordinal)).ToList());

    /// <summary>A warning as a filter shows it: the whole warning's standing and that of the interactions shown.</summary>
    internal static AccessFilteredStanding StandingOf(DecisionStore store, string instance, string profile, AccessFilteredWarning f)
    {
        var shown = f.Shown.SelectMany(i => i.Members).ToHashSet(AccessIdentity.Same);
        return new(StandingOf(store, instance, profile, f.Warning), Of(store, instance, profile, f.Warning.Members.Where(m => shown.Contains(m.Identity)).ToList()));
    }

    /// <summary>The standing of what a filter shows, in the review list's words, with the whole warning's beside it when they
    /// differ: a warning decided differently for its interactions never reads as decided one way.</summary>
    internal static string? Words(AccessFilteredStanding s) =>
        (Words(s.Shown), Words(s.Whole)) switch
        {
            var (part, whole) when part == whole => whole,
            (null, { } whole) => $"not decided for the interactions shown — the whole warning: {whole}",
            var (part, whole) => $"{part} — the whole warning: {whole}",
        };

    /// <summary>The standing in the review list's words; null for a warning with no decision.</summary>
    internal static string? Words(AccessWarningStanding s)
    {
        if (s.Standing == Standing.Undecided) return null;
        string verdict = s.Mixed ? "mixed: " + string.Join(", ", s.Verdicts.Select(v => $"{v.Members} {v.Verdict}")) : s.Verdict!;
        if (s.Standing == Standing.Applies) return verdict;
        var why = new List<string>();
        if (s.New.Count > 0) why.Add($"{s.New.Count} of {s.Members} not decided yet");
        why.AddRange(s.Changed.Select(c => c.Why).Distinct(StringComparer.Ordinal));
        return $"{verdict} — reconsider: {string.Join("; ", why)}";
    }

    internal const string OtherBreak = "What is broken or blocked now is not what this decision was made for, so please decide again.";
    internal const string BreakNotRecorded = "This decision was made before the broken or blocked place was recorded with it, so please confirm it for what is found now.";
    internal const string BreakNotNamed = "The check could not name the broken or blocked place, so nothing shows that this decision still fits; please decide again.";

    /// <summary>Why the decision is not known to be about what broke now, or null when it is. A row's identity names the
    /// interaction and the changed record, and one record can break in another place later, so the places themselves are
    /// compared. Where one is not named, only a check that read exactly the same plugins and files found the same.</summary>
    static string? BreakChanged(Decision d, AccessMemberRow now)
    {
        if (d.Breaks is not { } then) return BreakNotRecorded;
        bool same = then.ToHashSet(StringComparer.Ordinal).SetEquals(now.Breaks);
        if (then.Count > 0 && now.Breaks.Count > 0) return same ? null : OtherBreak;
        return same && d.Inputs is not null && d.Inputs == now.Inputs ? null : BreakNotNamed;
    }

    static AccessWarningStanding Of(DecisionStore store, string instance, string profile, IReadOnlyList<AccessMemberRow> members)
    {
        var undecided = new List<AccessMemberRow>();
        var changed = new List<AccessMemberChange>();
        var verdicts = new List<string>();
        foreach (var m in members)
        {
            if (store.FindExact(instance, profile, m.Identity) is not { } d) { undecided.Add(m); continue; }
            verdicts.Add(d.Verdict);
            if (BreakChanged(d, m) is { } other) changed.Add(new AccessMemberChange(m.Identity, other));
            // the engine owns when an access decision no longer fits its row's conditions
            if (SkyWright.Engine.AccessDecisions.ReopenBecause(new AccessStoredDecision(m.Identity, d.Verdict, d.Conditions ?? []), m.Outcome) is { } why)
                changed.Add(new AccessMemberChange(m.Identity, why.Text));
        }
        int decided = members.Count - undecided.Count;
        if (decided == 0) return new(Standing.Undecided, null, 0, members.Count, [], []);
        var held = verdicts.GroupBy(v => v, StringComparer.Ordinal).Select(g => (Verdict: g.Key, Members: g.Count()))
                           .OrderBy(v => Array.IndexOf(Decisions.Verdicts, v.Verdict)).ToList();
        string? verdict = held.Count == 1 ? held[0].Verdict : null;
        return new(undecided.Count == 0 && changed.Count == 0 ? Standing.Applies : Standing.Reconsider, verdict, decided, members.Count, undecided, changed) { Verdicts = held };
    }
}
