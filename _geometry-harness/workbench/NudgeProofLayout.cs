namespace Workbench;

/// <summary>The exact staged geometry a nudge's trial writes. Proof notes are not trial edits.</summary>
internal static class NudgeProofLayout
{
    internal static IReadOnlyList<PendingEdit> Compose(IEnumerable<PendingEdit> staged, IEnumerable<PendingEdit> moves)
        => staged.Concat(moves).GroupBy(e => e.Ref).Select(g => g.Last() with { Nudge = null, Batch = null }).ToArray();

    // Recheck.RunAll uses null to select move checks. A non-null empty list would dispatch
    // the entire move trial as a Disable and skip the route check.
    internal static string[]? Disabled(IEnumerable<PendingEdit>? layout)
    {
        var keys = layout?.Where(e => e.Disable).Select(e => e.Ref.ToString()).ToArray();
        return keys is { Length: > 0 } ? keys : null;
    }

    internal static bool Same(IEnumerable<PendingEdit> a, IEnumerable<PendingEdit> b)
        => Geometry(a).SequenceEqual(Geometry(b));

    static IEnumerable<(string Key, ViewProbe.RefPlacementEdit.Pose Pose, bool Disabled)> Geometry(IEnumerable<PendingEdit> edits)
        => edits.GroupBy(e => e.Ref).Select(g => g.Last()).OrderBy(e => e.Ref.ToString(), StringComparer.Ordinal)
            .Select(e => (e.Ref.ToString(), e.After, e.Disable));
}
