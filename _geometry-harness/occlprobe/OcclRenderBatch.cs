/// <summary>Amortize renderer setup after the first candidate without changing search order or losing
/// completed-but-unmeasured pairs. The existing checkpoint and total allowance own interruption.</summary>
sealed class OcclRenderBatch
{
    internal const string Policy = "first-immediate-then-eight-pairs-or-two-seconds/1";
    readonly List<OcclDirectedPairResult> pending = new();
    bool first = true;
    double since;

    internal void Add(OcclDirectedPairResult pair, double now)
    {
        if (!pair.Views.Any(v => v.Disposition == "Candidate")) return;
        if (pending.Count == 0) since = now;
        pending.Add(pair);
    }

    internal IReadOnlyList<OcclDirectedPairResult> Take(double now, bool finish = false)
    {
        if (pending.Count == 0 || (!first && !finish && pending.Count < 8 && now - since < 2))
            return Array.Empty<OcclDirectedPairResult>();
        var ready = pending.ToArray(); pending.Clear(); first = false; return ready;
    }
}
