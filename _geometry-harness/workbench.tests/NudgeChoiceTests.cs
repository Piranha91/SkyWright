using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

public sealed class NudgeChoiceTests
{
    static readonly FormKey Key = FormKey.Factory("000801:fixture.esp");
    static RefPlacementEdit.Pose Pose(float x = 0, float y = 0, float z = 0) => new(new Vec3(x, y, z), new Vec3(0, 0, 0), 1);
    static Aabb Bounds(float x) => new(new Vec3(x - 10, -10, -10), new Vec3(x + 10, 10, 10), false);
    static EditSession Session() => new(new[] { DisableTests.Drawn(Key, new Vec3(0, 0, 0), new Vec3(0, 0, 0), 1) });
    static Task<IReadOnlyDictionary<int, bool>> Words(IReadOnlyList<NudgeSettled> choices, Func<NudgeSettled, bool> word)
        => Task.FromResult<IReadOnlyDictionary<int, bool>>(choices.ToDictionary(c => c.Candidate.N, word));

    [Fact]
    public void Direct_separations_are_deterministic_and_keep_the_radial_fallback()
    {
        var choices = NudgeSearch.Promising(Bounds(0), Bounds(15));
        Assert.Equal(new Vector2(-6, 0), choices[0].Move);
        Assert.Equal(choices, NudgeSearch.Promising(Bounds(0), Bounds(15)));
        Assert.Equal(choices.Count, choices.Select(c => c.Move).Distinct().Count());
        Assert.All(NudgeSearch.Candidates(Bounds(0), Bounds(15)), c => Assert.Contains(choices, p => Vector2.Distance(p.Move, c.Move) < 1e-3f));
    }

    [Fact]
    public async Task First_acceptable_stops_before_settling_a_later_nearer_choice()
    {
        var choices = new[] { new NudgeCandidate(1, new Vector2(40, 0), "first"), new NudgeCandidate(2, new Vector2(20, 0), "second"), new NudgeCandidate(3, new Vector2(5, 0), "third") };
        var asked = new List<int>(); int settled = 0;
        var r = await NudgeSearch.FirstAsync(Pose(), choices, p => { settled++; return (p, "unchanged"); },
            (batch, _) => { Assert.Single(batch); asked.Add(batch[0].Candidate.N); return Words(batch, c => c.Candidate.N != 1); },
            null, 107, CancellationToken.None);
        Assert.Equal(2, r.Best!.Candidate.N);
        Assert.Equal(new[] { 1, 2 }, asked); Assert.Equal(2, settled); Assert.Equal(2, r.Judged);
    }

    [Fact]
    public async Task Settled_distance_and_previous_choices_are_checked_before_judging()
    {
        var choices = new[] { new NudgeCandidate(1, new Vector2(80, 0), "too far after drop"), new NudgeCandidate(2, new Vector2(20, 0), "excluded"), new NudgeCandidate(3, new Vector2(10, 0), "valid") };
        var asked = new List<int>();
        var r = await NudgeSearch.FirstAsync(Pose(), choices, p => (p with { Position = new Vec3(p.Position.X, 0, -80) }, "drop"),
            (batch, _) => { asked.AddRange(batch.Select(c => c.Candidate.N)); return Words(batch, _ => true); },
            new[] { new Vec3(20.5f, 0, -80) }, 107, CancellationToken.None);
        Assert.Equal(new[] { 3 }, asked); Assert.Equal(3, r.Best!.Candidate.N);
    }

    [Fact]
    public async Task Cancellation_stops_before_the_next_candidate()
    {
        using var stop = new CancellationTokenSource(); int settled = 0;
        var choices = NudgeSearch.Promising(Bounds(0), Bounds(15));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NudgeSearch.FirstAsync(Pose(), choices,
            p => { settled++; return (p, "unchanged"); }, (batch, _) => { stop.Cancel(); return Words(batch, _ => false); }, null, 107, stop.Token));
        Assert.Equal(1, settled);
    }

    static TriangleSoup Box()
    {
        var v = Enumerable.Range(0, 8).Select(i => new Vector3((i & 1) == 0 ? -10 : 10, (i & 2) == 0 ? -10 : 10, (i & 4) == 0 ? -10 : 10)).ToArray();
        return new(v, new[] { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 });
    }

    [Fact]
    public async Task A_box_separation_that_hits_another_object_is_rejected_by_the_exact_judge()
    {
        var entries = new[] { ("S", 0f), ("O", 15f), ("N", -25f) }.Select(e => new NudgeScope.Entry(e.Item1, 0, "base", 0,
            new Vec3(e.Item2, 0, 0), new Vec3(0, 0, 0), 1, "cell", true)).ToArray();
        var scope = new NudgeScope(new[] { "fixture.esp" }, new[] { false }, new[] { Box() }, entries,
            Array.Empty<(string, string, Vec3)>(), new[] { "S" }, "fixture", new[] { "cell" });
        var (q, refusal) = NudgeQuick.Prepare(scope, "S", "O", null, 137);
        Assert.Null(refusal); Assert.NotNull(q);
        var candidates = NudgeSearch.Promising(Bounds(0), Bounds(15));
        var first = new Vec3(candidates[0].Move.X, candidates[0].Move.Y, 0);
        Assert.False(NudgeJudgeRule.Word(q.Home, q.PlaceAt(first)).Clear);
        var r = await NudgeSearch.FirstAsync(Pose(), candidates, p => (p, "unchanged"),
            (batch, _) => Words(batch, c => NudgeJudgeRule.Word(q.Home, q.PlaceAt(c.Pose.Position)).Clear), null, 107, CancellationToken.None);
        Assert.NotNull(r.Best); Assert.NotEqual(1, r.Best.Candidate.N);
        Assert.True(NudgeJudgeRule.Word(q.Home, q.PlaceAt(r.Best.Pose.Position)).Clear);
    }

    [Fact]
    public void A_replacement_is_one_net_edit_and_undo_restores_the_previous_proven_choice()
    {
        var s = Session(); var previous = s.Stage(Key, Pose(-6), NudgeRule.ProvedNote("6 units", "", true));
        Assert.Equal("refused", NudgeRule.Press(s, Key).Action);
        Assert.Equal("next", NudgeRule.Press(s, Key, again: true).Action);
        var (edit, refusal) = NudgeRule.StageChoice(s, Key, Pose(0, -21), NudgeRule.QuickChosen, previous);
        Assert.Null(refusal); Assert.NotNull(edit);
        Assert.Single(s.Net()); Assert.Equal(Pose(), s.Net()[0].Before);
        Assert.NotNull(NudgeRule.CommitRefusal(s.Net(), _ => false));
        Assert.False(s.UpdateNudge(Key, Pose(0, -21), NudgeRule.Words(true), previous));
        s.Undo();
        Assert.Same(previous, s.Pending.Single()); Assert.Equal(Pose(-6), s.Current(Key));
        Assert.Null(NudgeRule.CommitRefusal(s.Net(), _ => false));
    }

    [Fact]
    public void Changed_or_manual_edits_cannot_be_replaced_by_an_old_search()
    {
        var s = Session(); var previous = s.Stage(Key, Pose(-6), NudgeRule.Words(true));
        s.Undo(); var manual = s.Stage(Key, Pose(0, -21));
        var choice = NudgeRule.StageChoice(s, Key, Pose(30), NudgeRule.QuickChosen, previous);
        Assert.Null(choice.Edit); Assert.NotNull(choice.Refusal); Assert.Same(manual, s.Pending.Single());
        Assert.Equal("refused", NudgeRule.Press(s, Key, again: true).Action);
        s.Undo();
        var restaged = s.Stage(Key, previous.After, NudgeRule.Words(true));
        var stale = NudgeRule.StageChoice(s, Key, Pose(30), NudgeRule.QuickChosen, previous);
        Assert.Null(stale.Edit); Assert.NotNull(stale.Refusal); Assert.Same(restaged, s.Pending.Single());
    }

    [Fact]
    public async Task Exhaustion_keeps_the_existing_choice_and_does_not_start_a_proof()
    {
        var s = Session(); var previous = s.Stage(Key, Pose(-6), NudgeRule.Words(true));
        var lane = new NudgeLane(p => (p, "unchanged"),
            (req, _) => Task.FromResult(new NudgeJudgeAnswer(req.Candidates.Select(c => new NudgeJudged(c.N, false, true,
                Array.Empty<string>(), Array.Empty<string>())).ToArray(), Array.Empty<string>(), 1, 0, 0)),
            (_, _) => throw new Exception("must not check dependencies"),
            (_, _, _) => throw new Exception("must not prove"), (_, _) => throw new Exception("must not stage"));
        string said = await lane.RunAsync(Key, null, Pose(), Bounds(0), Bounds(15), CancellationToken.None,
            exclude: new[] { previous.After.Position }, retaining: true);
        Assert.Contains("previous choice stays staged", said);
        Assert.Same(previous, s.Pending.Single()); Assert.Null(lane.Proof);
    }

    [Fact]
    public void Choice_history_resets_on_generation_or_other_staged_geometry_changes()
    {
        var history = new NudgeChoices(); var s = Session(); var context = NudgeChoices.Context(s, Key);
        Assert.Empty(history.Excluding(Key, 1, context, null)); history.Remember(Key, new Vec3(-6, 0, 0));
        Assert.Single(history.Excluding(Key, 1, context, null));
        Assert.Empty(history.Excluding(Key, 2, context, null));
        history.Remember(Key, new Vec3(0, -21, 0));
        var other = FormKey.Factory("000802:fixture.esp");
        var changed = new[] { (other, Pose(40), false) };
        var current = new Vec3(-6, 0, 0);
        Assert.Equal(new[] { current }, history.Excluding(Key, 2, changed, current));
        Assert.Equal(new[] { current }, history.Excluding(Key, 2, changed, current));
    }
}
