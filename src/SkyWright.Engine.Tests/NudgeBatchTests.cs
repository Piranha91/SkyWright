using System.Numerics;
using Xunit;

namespace SkyWright.Engine.Tests;

/// <summary>Gate D: the batch nudge's engine rules (GATE-1.md sections 2 and 3, GATE-1-REVIEW.md findings 1 to 3). Fixture scopes
/// of closed boxes in one interior cell, judged by the real <see cref="NudgeQuick"/>, <see cref="NudgeJudgeRule"/> and
/// <see cref="NudgeBatchRule"/>: the places already chosen in a batch are applied, a mover clears every other of its rows, a
/// staged disable leaves the neighbourhood, the load-order shape cache is never overwritten, the order is most crowded first,
/// and the re-judge at the staged places holds back a later object that crosses an earlier one's place.</summary>
[Trait("tier", "unit")]
public sealed class NudgeBatchTests
{
    const string Cell = "000900:Skyrim.esm";
    const float Reach = 107f + 30f;

    static TriangleSoup Box(float h)
    {
        var v = new Vector3[8];
        for (int i = 0; i < 8; i++) v[i] = new Vector3((i & 1) == 0 ? -h : h, (i & 2) == 0 ? -h : h, (i & 4) == 0 ? -h : h);
        int[] f = { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 };
        return new TriangleSoup(v, f);
    }

    /// <summary>One interior cell of boxes of half-size 10, one per (key, x, y).</summary>
    static NudgeScope Scope(params (string Key, float X, float Y)[] at)
    {
        var entries = at.Select(a => new NudgeScope.Entry(a.Key, 0, "000800:Skyrim.esm", 0, new Vec3(a.X, a.Y, 0), new Vec3(0, 0, 0), 1f, Cell, true)).ToList();
        return new NudgeScope(new[] { "Skyrim.esm" }, new[] { true }, new[] { Box(10) }, entries, Array.Empty<(string, string, Vec3)>(),
                              at.Select(a => a.Key).ToList(), "fixture", new[] { Cell });
    }

    [Fact]
    public void Staged_rotation_is_judged_at_the_same_pose_as_the_patch()
    {
        var basic = Scope(("S", 0, 0), ("O", 15, 0), ("B", -40, 35));
        var box = Box(10);
        var longBox = new TriangleSoup(box.Vertices.Select(v => new Vector3(v.X * 3.5f, v.Y * 0.4f, v.Z)).ToArray(), box.Indices);
        var entries = basic.Entries.Select(e => e.Key == "B" ? e with { Model = 1 } : e).ToArray();
        var scope = new NudgeScope(basic.Plugins, basic.BaseGame, new[] { box, longBox }, entries, basic.NoGeometry, basic.Seeds, basic.Order, basic.Squares);
        var at = new Vec3(-40, 0, 0);
        Assert.True(Word(Judge(scope, "S", Set("O")), at).Clear);
        var poses = new Dictionary<string, NudgeTransform> { ["B"] = new(new Vec3(-40, 35, 0), new Vec3(0, 0, MathF.PI / 2), 1) };
        var (judge, refused) = NudgeQuick.Prepare(scope, "S", Set("O"), null, Reach,
            poses.ToDictionary(p => p.Key, p => p.Value.Position), null, placements: poses);
        Assert.Null(refused);
        Assert.Contains(Word(judge!, at).NewCrossings, c => c.Key == "B");
    }

    static NudgeQuick Judge(NudgeScope scope, string subject, IReadOnlySet<string> others, IReadOnlyDictionary<string, Vec3>? moved = null, IReadOnlySet<string>? removed = null)
    {
        var (q, no) = NudgeQuick.Prepare(scope, subject, others, null, Reach, moved, removed);
        Assert.True(q is not null, $"the quick judge refused the fixture: {no}");
        return q!;
    }

    static NudgeWord Word(NudgeQuick q, Vec3 at) => q.Judge(new[] { (1, at) })[0].Word;
    static HashSet<string> Set(params string[] k) => k.ToHashSet(StringComparer.Ordinal);
    static string Said(NudgeWord w) => $"{(w.Clear ? "clear" : "not clear")}, other hit {w.OtherHit}, new crossings [{string.Join(", ", w.NewCrossings.Select(c => c.Key))}], inherited [{string.Join(", ", w.Inherited)}]";

    [Fact]
    public void A_place_clear_of_an_object_s_old_place_is_not_clear_when_it_crosses_its_batch_place()
    {
        // S crosses its other O at home; B stands far off at home, and this batch has already moved B onto S's candidate place
        var scope = Scope(("S", 0, 0), ("O", 15, 0), ("B", 100, 0));
        var place = new Vec3(-40, 0, 0);
        var before = Word(Judge(scope, "S", Set("O")), place);
        Assert.True(before.Clear, $"the fixture's premise: without the batch's places the candidate is clear, it reads {Said(before)}");
        var after = Word(Judge(scope, "S", Set("O"), new Dictionary<string, Vec3> { ["B"] = place }), place);
        Assert.True(!after.Clear && after.NewCrossings.Any(c => c.Key == "B"),
            $"a place onto which the batch has already moved B reads {Said(after)}; it must not be clear, and the crossing must name B");
    }

    [Fact]
    public void An_other_that_already_moved_is_judged_at_its_new_place()
    {
        // S crosses O at home; the batch moved O away. S at its own load-order position no longer meets O.
        var scope = Scope(("S", 0, 0), ("O", 15, 0));
        var q = Judge(scope, "S", Set("O"), new Dictionary<string, Vec3> { ["O"] = new Vec3(100, 0, 0) });
        Assert.True(q.Home.OtherHit, "home must be judged where the load order places everything (the proof's unpatched run): S crosses O there");
        var w = Word(q, new Vec3(0, 0, 0));
        Assert.True(!w.OtherHit, $"S at its own position, with O already moved 85 units away by the batch, reads {Said(w)}; O must be judged at its new place");
    }

    [Fact]
    public void A_mover_with_two_rows_must_clear_both_others()
    {
        // S crosses O1 (east) and O2 (west) at home, two rows of one mover; the place clears O1 and still crosses O2
        var scope = Scope(("S", 0, 0), ("O1", 15, 0), ("O2", -15, 0));
        var w = Word(Judge(scope, "S", Set("O1", "O2")), new Vec3(-12, 0, 0));
        Assert.True(!w.Clear && w.OtherHit, $"a place that still crosses the mover's second other reads {Said(w)}; a mover clears every other of its rows");
    }

    /// <summary>A guard for the one-object nudge (not red first: it holds on the base, and protects it): the one-other call
    /// gives the same words as the batch call with one other and nothing moved.</summary>
    [Fact]
    public void The_one_other_call_gives_the_same_words_as_the_batch_call_with_one_other_and_nothing_moved()
    {
        var scope = Scope(("S", 0, 0), ("O", 15, 0), ("N", -30, 0));
        var (one, _) = NudgeQuick.Prepare(scope, "S", "O", null, Reach);
        var batch = Judge(scope, "S", Set("O"));
        foreach (var x in new[] { -60f, -40f, -12f, 0f, 30f, 60f })
            Assert.Equal(Said(Word(one!, new Vec3(x, 0, 0))), Said(Word(batch, new Vec3(x, 0, 0))));
    }

    [Fact]
    public void A_staged_disable_leaves_the_neighbourhood_of_the_places()
    {
        // D stands where S's candidate is; a staged disable takes D out of the game, so the place is clear of it
        var scope = Scope(("S", 0, 0), ("O", 15, 0), ("D", 100, 0));
        var w = Word(Judge(scope, "S", Set("O"), removed: Set("D")), new Vec3(100, 0, 0));
        Assert.True(w.Clear, $"a place whose only neighbour is an object staged to be disabled reads {Said(w)}; a disabled object is not in the game");
    }

    [Fact]
    public void A_shape_at_a_batch_place_never_replaces_the_load_order_shape()
    {
        var scope = Scope(("S", 0, 0), ("B", 100, 0));
        var e = scope.Find("B")!;
        var home = new NudgeShape("B", scope.Models[0], e.Pos, e.Rot, e.Scale).Bounds;
        var moved = scope.ShapeOf(e, new Vec3(-40, 0, 0));
        Assert.True(MathF.Abs(moved.Bounds.Min.X - (-50)) < 1e-3f, $"the shape at the batch place is not at it: min x {moved.Bounds.Min.X}");
        var plain = scope.ShapeOf(e).Bounds;
        Assert.True(plain.Min.X == home.Min.X && plain.Max.X == home.Max.X && plain.Min.Y == home.Min.Y && plain.Max.Y == home.Max.Y,
            $"after a shape at a batch place was made, the load-order shape of B has bounds x {plain.Min.X}..{plain.Max.X}, not its load-order {home.Min.X}..{home.Max.X}: the override wrote the plain cache");
    }

    [Fact]
    public void Objects_are_judged_most_crowded_first_then_by_rank_then_by_key()
    {
        // M1 has 3 neighbours within reach, M3 and M4 two each (M4 the better rank), M2 one; far apart from each other
        var scope = Scope(("M1", 0, 0), ("a1", 30, 0), ("a2", 50, 0), ("a3", 70, 0),
                          ("M2", 1000, 0), ("b1", 1030, 0),
                          ("M3", 2000, 0), ("c1", 2030, 0), ("c2", 2050, 0),
                          ("M4", 3000, 0), ("d1", 3030, 0), ("d2", 3050, 0));
        var order = NudgeBatchRule.Order(scope, new[] { ("M2", 1), ("M3", 2), ("M1", 3), ("M4", 0) }, Reach);
        Assert.Equal("M1 M4 M3 M2", string.Join(" ", order));
    }

    [Fact]
    public void The_re_judge_at_the_staged_places_holds_back_a_later_object_that_crosses_an_earlier_one_s_place()
    {
        // review finding 1: row 3 is (A, B) with A its mover; B is the mover of another row (B, C). A was placed clear of B's
        // home; then B was placed clear of C, onto A's new place (B crossed A at home, so the search did not hold it against B).
        var scope = Scope(("A", 0, 0), ("B", 15, 0), ("C", 30, 0));
        var moves = new[] { new NudgeBatchMove("A", Set("B"), new Vec3(-40, 0, 0)), new NudgeBatchMove("B", Set("C"), new Vec3(-40, 15, 0)) };
        // the fixture's premise: at the staged places A and B cross, and A's place is clear of B's home
        var premise = Word(Judge(scope, "A", Set("B"), new Dictionary<string, Vec3> { ["B"] = new Vec3(-40, 15, 0) }), new Vec3(-40, 0, 0));
        var alone = Word(Judge(scope, "A", Set("B")), new Vec3(-40, 0, 0));
        Assert.True(alone.Clear, $"the fixture's premise: A's place is clear of B's home, it reads {Said(alone)}");
        var (kept, held) = NudgeBatchRule.Recheck(scope, moves, null, null, Reach);
        Assert.True(kept.Select(k => k.Key).SequenceEqual(new[] { "A" }) && held.Count == 1 && held[0].Key == "B" && held[0].Crosses.Contains("A"),
            $"at the staged places B's place crosses A's ({Said(premise)} for A), and the re-judge kept [{string.Join(", ", kept.Select(k => k.Key))}] and held back [{string.Join(", ", held.Select(h => $"{h.Key} crossing {string.Join("+", h.Crosses)}"))}]; it must keep A and hold back B, naming A");
        Assert.True(!premise.Clear && premise.OtherHit, $"the fixture's premise (review 2, finding 2): at the staged places A's place is not clear of B's, it reads {Said(premise)}");
    }

    [Fact]
    public void The_re_judge_holds_back_in_turn_an_object_whose_kept_place_an_object_sent_home_now_crosses()
    {
        // review 2, finding 1: A (row A/B) and B (row B/X) as above; C (row C/Y) was judged against B's batch place and placed on
        // B's home. Holding B back sends B home onto C's place, so C must be held back in turn (C crosses B, which did not move).
        var scope = Scope(("A", 0, 0), ("B", 15, 0), ("X", 15, 15), ("C", 60, -15), ("Y", 75, -15));
        var moves = new[]
        {
            new NudgeBatchMove("A", Set("B"), new Vec3(-40, 0, 0)), new NudgeBatchMove("B", Set("X"), new Vec3(-40, 15, 0)),
            new NudgeBatchMove("C", Set("Y"), new Vec3(15, -15, 0)),
        };
        var batch = moves.ToDictionary(m => m.Key, m => m.At);
        var cBefore = Word(Judge(scope, "C", Set("Y"), batch.Where(kv => kv.Key != "C").ToDictionary(kv => kv.Key, kv => kv.Value)), new Vec3(15, -15, 0));
        var cAtBHome = Word(Judge(scope, "C", Set("Y"), new Dictionary<string, Vec3> { ["A"] = new Vec3(-40, 0, 0) }), new Vec3(15, -15, 0));
        var (kept, held) = NudgeBatchRule.Recheck(scope, moves, null, null, Reach);
        string Said2() => $"kept [{string.Join(", ", kept.Select(k => k.Key))}], held back [{string.Join("; ", held.Select(h => $"{h.Key} crossing {string.Join("+", h.Crosses)}: {h.Why}"))}]";
        Assert.True(kept.Select(k => k.Key).SequenceEqual(new[] { "A" }) && held.Select(h => h.Key).OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(new[] { "B", "C" })
                    && held.First(h => h.Key == "B").Crosses.Contains("A") && held.First(h => h.Key == "C").Crosses.Contains("B"),
            $"B's place crosses A's and, sent home, B stands on C's place: the re-judge must keep A and hold back B (crossing A) and C (crossing B); it gave {Said2()}");
        Assert.True(cBefore.Clear && !cAtBHome.Clear,
            $"the fixture's premise: C's place is clear with B at its batch place ({Said(cBefore)}) and not with B at home ({Said(cAtBHome)})");
        // the outcome at the final places: every kept place is clear, and no object sent home crosses anything it did not at home
        var final = kept.ToDictionary(k => k.Key, k => k.At);
        foreach (var k in kept)
        {
            var w = Word(Judge(scope, k.Key, k.Others, final.Where(kv => kv.Key != k.Key).ToDictionary(kv => kv.Key, kv => kv.Value)), k.At);
            Assert.True(w.Clear, $"kept {k.Key} is not clear at the final places: {Said(w)}");
        }
        foreach (var h in held)
        {
            var e = scope.Find(h.Key)!;
            var w = Word(Judge(scope, h.Key, moves.First(m => m.Key == h.Key).Others, final), e.Pos);
            Assert.True(w.NewCrossings.Count == 0, $"{h.Key}, sent home, crosses something it did not cross where the load order places it: {Said(w)}");
        }
    }
}
