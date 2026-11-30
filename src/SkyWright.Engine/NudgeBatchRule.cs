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
    /// A mover the scope does not hold counts as least crowded (its judge then refuses it in one sentence).</summary>
    public static IReadOnlyList<string> Order(NudgeScope scope, IReadOnlyList<(string Key, int Rank)> movers, float reach)
        => movers.Select(m => (m.Key, m.Rank, Crowd: Crowding(scope, m.Key, reach)))
                 .OrderByDescending(m => m.Crowd).ThenBy(m => m.Rank).ThenBy(m => m.Key, StringComparer.Ordinal).Select(m => m.Key).ToList();

    /// <summary>How many of the scope's entries in <paramref name="key"/>'s neighbourhood have bounds within <paramref name="reach"/>
    /// of its bounds (-1 when the scope does not hold it).</summary>
    public static int Crowding(NudgeScope scope, string key, float reach)
    {
        if (scope.Find(key) is not { } se) return -1;
        var hb = scope.ShapeOf(se).Bounds;
        var box = new Aabb(new Vec3(hb.Min.X - reach, hb.Min.Y - reach, hb.Min.Z - reach), new Vec3(hb.Max.X + reach, hb.Max.Y + reach, hb.Max.Z + reach), false);
        int n = 0;
        foreach (var e in scope.Entries)
            if (e.Key != key && NudgeQuick.InNeighbourhood(se.Interior, se.Space, se.Pos, e.Interior, e.Space, e.Pos)
                && SpatialOverlap.BoxDistance(box, scope.ShapeOf(e).Bounds) <= 0) n++;
        return n;
    }

    /// <summary>Re-judge every object of the batch at the places the whole batch stages, before anything is staged (review
    /// finding 1): a later object's place may cross an earlier one's that was clear of its old place. Each move's place is
    /// judged by <see cref="NudgeQuick"/> against the batch's final places (and <paramref name="outside"/>, the staged moves
    /// outside the batch; <paramref name="removed"/>, the staged disables); an object no longer clear holds back the latest-judged
    /// moved object whose place it crosses (or itself, when none moved), which goes back to where the load order places it, and
    /// the re-judge runs again until every kept place is clear. <paramref name="moves"/> are in the order they were judged.
    /// Every object sent home is judged again with the rest (review 2, finding 1): its home may stand on a later object's kept
    /// place, which is then held back in turn.</summary>
    public static (IReadOnlyList<NudgeBatchMove> Kept, IReadOnlyList<NudgeBatchHeld> HeldBack) Recheck(NudgeScope scope, IReadOnlyList<NudgeBatchMove> moves,
        IReadOnlyDictionary<string, Vec3>? outside, IReadOnlySet<string>? removed, float reach, CancellationToken ct = default,
        IReadOnlyDictionary<string, NudgeTransform>? placements = null)
    {
        var kept = moves.ToList();
        var held = new List<NudgeBatchHeld>();
        int Index(string k) => moves.ToList().FindIndex(m => m.Key == k);
        bool again = true;
        while (again)
        {
            again = false;
            var final = new Dictionary<string, Vec3>(outside ?? new Dictionary<string, Vec3>(), StringComparer.Ordinal);
            foreach (var m in kept.Where(m => !m.Stays)) final[m.Key] = m.At;
            // every object of the batch: the kept ones at their places, and the ones sent home at their load-order places
            var judged = kept.Concat(held.Select(h => moves.First(m => m.Key == h.Key)).Select(o => o with { At = scope.Find(o.Key)?.Pos ?? o.At, Stays = true })).ToList();
            foreach (var m in judged)
            {
                ct.ThrowIfCancellationRequested();
                var others = final.Where(kv => kv.Key != m.Key).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
                var (q, no) = NudgeQuick.Prepare(scope, m.Key, m.Others, null, reach, others, removed, ct, placements);
                bool sentHome = held.Any(h => h.Key == m.Key);
                if (q is null)
                {
                    if (sentHome) continue;
                    kept.RemoveAll(k => k.Key == m.Key); held.Add(new NudgeBatchHeld(m.Key, Array.Empty<string>(), no!)); again = true; break;
                }
                var place = q.PlaceAt(m.At, ct);
                var word = NudgeJudgeRule.Word(q.Home, place);
                // an object at home is held only to what it did not cross at home; a moved one (or one that stays because the
                // batch cleared it) must be clear
                var crossed = word.NewCrossings.Select(c => c.Key).Concat(word.NewUnknown).Concat(sentHome ? Array.Empty<string>() : place.OthersHit).Distinct().ToList();
                bool ok = sentHome ? word.NewCrossings.Count == 0 && word.NewUnknown.Count == 0 : word.Clear;
                if (ok) continue;
                // the latest-judged moved object among those it crosses goes home; else this one (when it is a kept move)
                var culprit = crossed.Where(k => kept.Any(x => x.Key == k && !x.Stays)).OrderByDescending(Index).FirstOrDefault();
                if (culprit is not null)
                {
                    kept.RemoveAll(k => k.Key == culprit);
                    held.Add(new NudgeBatchHeld(culprit, new[] { m.Key }, $"its place would cross the place this nudge gives {m.Key}, undoing that move"));
                }
                else if (!sentHome)
                {
                    kept.RemoveAll(k => k.Key == m.Key);
                    held.Add(new NudgeBatchHeld(m.Key, crossed, m.Stays
                        ? $"its clash with {string.Join(" and ", crossed)} is not cleared by this nudge"
                        : $"its place crosses {string.Join(" and ", crossed)}, which this nudge leaves where it stands"));
                }
                else continue;
                again = true; break;
            }
        }
        return (kept, held);
    }
}
