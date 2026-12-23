using SkyWright.Engine;

namespace Workbench;

/// <summary>A member row whose stored decision no longer fits: its identity and the engine's two-part sentence
/// (<see cref="SkyWright.Engine.AccessDecisions.ReopenBecause"/>).</summary>
internal sealed record AccessMemberChange(string Identity, AccessSentence Why);

/// <summary>How a warning (or one interaction of it) stands against the stored decisions: decided only when every member row
/// has a decision that applies; <paramref name="New"/> the members with no decision while others have one (new on this run);
/// <paramref name="Changed"/> the members whose decision no longer fits; <paramref name="Verdict"/> the members' common
/// verdict, null when they differ or none is decided.</summary>
internal sealed record AccessWarningStanding(Standing Standing, string? Verdict, int Decided, int Members,
                                             IReadOnlyList<AccessMemberRow> New, IReadOnlyList<AccessMemberChange> Changed);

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
            { Conditions = m.Conditions.ToList(), Group = w.FindingId, Replaced = replaced });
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

    static AccessWarningStanding Of(DecisionStore store, string instance, string profile, IReadOnlyList<AccessMemberRow> members)
    {
        var undecided = new List<AccessMemberRow>();
        var changed = new List<AccessMemberChange>();
        var verdicts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in members)
        {
            if (store.FindExact(instance, profile, m.Identity) is not { } d) { undecided.Add(m); continue; }
            verdicts.Add(d.Verdict);
            // the engine owns when an access decision no longer fits its row's conditions
            if (SkyWright.Engine.AccessDecisions.ReopenBecause(new AccessStoredDecision(m.Identity, d.Verdict, d.Conditions ?? []), m.Outcome) is { } why)
                changed.Add(new AccessMemberChange(m.Identity, why));
        }
        int decided = members.Count - undecided.Count;
        if (decided == 0) return new(Standing.Undecided, null, 0, members.Count, [], []);
        string? verdict = verdicts.Count == 1 ? verdicts.First() : null;
        return undecided.Count == 0 && changed.Count == 0
            ? new(Standing.Applies, verdict, decided, members.Count, [], [])
            : new(Standing.Reconsider, verdict, decided, members.Count, undecided, changed);
    }
}
