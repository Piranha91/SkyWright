using HarnessShared;
using Mutagen.Bethesda.Plugins;

static class StateRecheck
{
    // The words by which the probe's two sentences say that an object goes away and what it held is left behind.
    // The sentences are built with these, so a saved warning is recognised by the same words that wrote it.
    public const string Disappears = " disappears. ";
    public const string Leaves = " leaves — ";

    public static List<Predicate> Read(ConflictFile original, StateEvaluator evaluator, IEnumerable<StateArm> evaluated,
                                       IReadOnlySet<string> plugins)
    {
        if (original.Probe != "stateprobe") throw new ArgumentException("The original results must be from stateprobe.");
        var states = evaluated.ToLookup(a => a.Name, StringComparer.Ordinal);
        var results = new List<Predicate>();
        foreach (var row in original.Conflicts)
        foreach (var member in row.Necessary)
        {
            var other = row.Alternative is { Count: 1 } ? row.Alternative[0].FormKey : null;
            var (state, reason) = Measure();
            results.Add(new Predicate(row.Kind, row.A, row.B, member.FormKey, other, state, reason).WithSource(plugins));

            (PhysicalState, string) Measure()
            {
                var parts = row.Kind.Split('@');
                if (parts.Length != 3 || states[parts[1]].Count() != 1)
                    return (PhysicalState.Unmeasured, "the original switch condition is missing or ambiguous in this scan");
                var arm = states[parts[1]].Single();
                if (other == null) return (PhysicalState.Unmeasured, "this result does not identify a single pair of objects");
                var a = FormKey.Factory(member.FormKey);
                var b = FormKey.Factory(other);
                if (parts[0] == "STATE-OVERLAP")
                {
                    var p = evaluator.MeasureSurfaces(arm, a, b);
                    return (p.Physical, p.Detail);
                }
                if (parts[0] == "STATE-CONTACT" && member.PhysicalDetail?.EndsWith("u inside the arrived host", StringComparison.Ordinal) == true)
                    return evaluator.MeasureEnclosure(arm, a, b);
                if (parts[0] == "STATE-CONTACT" && (row.Summary.Contains(Disappears, StringComparison.Ordinal)
                                                    || row.Summary.Contains(Leaves, StringComparison.Ordinal)))
                    return evaluator.MeasureLostSupport(arm, a, b);
                return (PhysicalState.Unmeasured, "this check does not yet repeat the measurement of an item that appears inside or away from another object");
            }
        }
        return results;
    }
}
