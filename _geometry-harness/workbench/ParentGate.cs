using Mutagen.Bethesda.Plugins;
using SkyWright.Core;

namespace Workbench;

/// <summary>The load order index the record conflict view and the write gate plan with, one per write target: the same
/// plugins the in-process houseCARL service reads (<see cref="ProfileView"/>).</summary>
internal static class ParentResolvers
{
    static readonly object Gate = new();
    static ProfileView? _view;

    internal static LoadOrderResolver For(WriteTarget target)
    {
        lock (Gate)
        {
            if (_view?.Target != target) { _view?.Dispose(); _view = new ProfileView(target); }
            return _view.Resolver();
        }
    }
}

/// <summary>One parent record the write carries and what the core's plan says about it now.</summary>
internal sealed record ParentCheck(FormKey Record, string DestinationPath, ParentPlan? Plan, string? Refusal)
{
    /// <summary>Values the modder must choose before the write goes on: open conflicts, undecided changes, and values the
    /// core says cannot be written as planned.</summary>
    internal int Open => Plan is null ? 0 : Plan.Conflicts.Count + Plan.Undecided.Count + Plan.Rows.Count(r => r.CannotWrite is not null && r.Why is not ("conflict" or "undecided"));
}

/// <summary>The write step's check of the parent records a commit carries: each is planned by the core
/// (<see cref="ParentDelta.Plan(LoadOrderResolver, FormKey, string, IReadOnlyList{ParentTake}?, out string?)"/>) with the
/// modder's takes for that patch (<see cref="ParentTakesSeam"/>). While any value is open the write does not go on, and the
/// refusal is one sentence that names what is open and the way into the record view.</summary>
internal static class ParentGate
{
    internal const string WayIn = "click \"Parent records\" beside Write patch to choose";

    /// <summary>Plan every parent for the patch at <paramref name="destinationPath"/>. Runs off the window's thread.</summary>
    internal static IReadOnlyList<ParentCheck> Check(WriteTarget target, IEnumerable<FormKey> parents, string destinationPath)
    {
        var resolver = ParentResolvers.For(target);
        var takes = ParentTakesSeam.For(Path.GetFileName(destinationPath));
        return parents.Distinct().Select(p =>
        {
            var plan = ParentDelta.Plan(resolver, p, destinationPath, takes.Where(t => t.Record == p).ToList(), out var refusal);
            return new ParentCheck(p, destinationPath, plan, refusal);
        }).ToList();
    }

    /// <summary>Null when every parent can be written as planned; else the one sentence the write is refused with.</summary>
    internal static string? Refusal(IReadOnlyList<ParentCheck> checks)
    {
        if (checks.FirstOrDefault(c => c.Plan is null) is { } refused)
            return refused.Refusal ?? $"the parent record {FormIdToken.Of(refused.Record)} could not be planned; nothing was written.";
        int open = checks.Sum(c => c.Open);
        if (open == 0) return null;
        var parts = checks.Where(c => c.Open > 0).Select(c =>
        {
            var p = c.Plan!;
            var names = p.Rows.Where(r => r.Why is "conflict" or "undecided" || r.CannotWrite is not null)
                              .Select(r => RecordConflictNames.Name(r.Element)).Distinct().ToList();
            return $"{p.RecordType} {FormIdToken.Of(c.Record)} ({string.Join(", ", names)})";
        });
        return $"The patch was not written: {open} {(open == 1 ? "value" : "values")} of the parent records it carries "
               + $"{(open == 1 ? "waits" : "wait")} for your choice, in {string.Join("; ", parts)}; {WayIn}.";
    }
}
