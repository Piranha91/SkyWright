using HarnessShared;
using Mutagen.Bethesda.Plugins;

static class StateRecheck
{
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
                return (PhysicalState.Unmeasured, "this check could not repeat the original measurement for the pair");
            }
        }
        return results;
    }
}
