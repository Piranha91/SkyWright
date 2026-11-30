namespace Workbench;

/// <summary>The exact staged geometry a nudge's trial writes. Proof notes are not trial edits.</summary>
internal static class NudgeProofLayout
{
    internal static IReadOnlyList<PendingEdit> Compose(IEnumerable<PendingEdit> staged, IEnumerable<PendingEdit> moves)
        => staged.Concat(moves).GroupBy(e => e.Ref).Select(g => g.Last() with { Nudge = null, Batch = null }).ToArray();

    internal static bool Same(IEnumerable<PendingEdit> a, IEnumerable<PendingEdit> b)
        => Geometry(a).SequenceEqual(Geometry(b));

    static IEnumerable<(string Key, ViewProbe.RefPlacementEdit.Pose Pose, bool Disabled)> Geometry(IEnumerable<PendingEdit> edits)
        => edits.GroupBy(e => e.Ref).Select(g => g.Last()).OrderBy(e => e.Ref.ToString(), StringComparer.Ordinal)
            .Select(e => (e.Ref.ToString(), e.After, e.Disable));
}
