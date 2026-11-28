namespace SkyWright.Engine;

/// <summary>One object of a batch nudge after the search (Gate D): its key, every row's other object it must be clear of, and
/// where the batch puts it. <paramref name="Stays"/>: it is not moved, because the batch's earlier moves already clear it of
/// its others (its place is its load-order place).</summary>
public sealed record NudgeBatchMove(string Key, IReadOnlySet<string> Others, Vec3 At, bool Stays = false);

/// <summary>An object the re-judge holds back (Gate D review, finding 1): its move is dropped (or, for one that stays, its
/// clash is no longer cleared), with the objects whose batch places it would cross and the one plain clause why.</summary>
public sealed record NudgeBatchHeld(string Key, IReadOnlyList<string> Crosses, string Why);

/// <summary>The batch nudge's own rules over the quick judge (Gate D): the order objects are judged in, and the re-judge of
/// every batch object at the places the whole batch stages. They only choose; the proof is the probes'.</summary>
public static class NudgeBatchRule
{
    /// <summary>The order the movers are judged in: most crowded first (how many of the scope's entries have bounds within
    /// <paramref name="reach"/> of the mover's bounds, <see cref="NudgeQuick.Prepare(NudgeScope, string, string, Vec3?, float, CancellationToken)"/>'s
    /// own bounds rule, counted without the exact test), then by the Conflicts tab's rank, then by key.
    /// GATE 2 STUB: the order given.</summary>
    public static IReadOnlyList<string> Order(NudgeScope scope, IReadOnlyList<(string Key, int Rank)> movers, float reach)
        => movers.Select(m => m.Key).ToList();

    /// <summary>Re-judge every object of the batch at the places the whole batch stages, before anything is staged (review
    /// finding 1): a later object's place may cross an earlier one's that was clear of its old place. Each move's place is
    /// judged by <see cref="NudgeQuick"/> against the batch's final places (and <paramref name="outside"/>, the staged moves
    /// outside the batch; <paramref name="removed"/>, the staged disables); an object no longer clear holds back the latest-judged
    /// moved object whose place it crosses (or itself, when none moved), which goes back to where the load order places it, and
    /// the re-judge runs again until every kept place is clear. <paramref name="moves"/> are in the order they were judged.
    /// GATE 2 STUB: keeps every move and holds nothing back.</summary>
    public static (IReadOnlyList<NudgeBatchMove> Kept, IReadOnlyList<NudgeBatchHeld> HeldBack) Recheck(NudgeScope scope, IReadOnlyList<NudgeBatchMove> moves,
        IReadOnlyDictionary<string, Vec3>? outside, IReadOnlySet<string>? removed, float reach, CancellationToken ct = default)
        => (moves, Array.Empty<NudgeBatchHeld>());
}
