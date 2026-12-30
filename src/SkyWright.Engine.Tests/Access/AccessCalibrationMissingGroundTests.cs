using System.Text.Json.Nodes;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>Missing or unlinked walking ground (turn 16 item 3): an NPC that stayed at its start says so for the layouts it was tried
/// in, and nowhere else is a seat out of reach on foot because of it; there the answer is one sentence that says what is not known.</summary>
public partial class AccessCalibrationTests
{
    /// <summary>The layout and the start of the reviewer's gap games.</summary>
    static readonly IReadOnlySet<string> ReviewersGap = Holding(AccessScopeConditions.SingleColumnGround, AccessScopeConditions.StartedWithAiOn);
    const string StartOpen = "Not settled: in one lab room an NPC that had just been enabled walked across 400 units with no navmesh, and one whose package a script call then re-evaluated stayed at its start; these tests do not show which of the two an NPC already in the room resembles.";
    const string InRoomOpen = "Not settled: how an NPC that is in the room when it loads meets a break in the navmesh has not been measured yet, and the lab's other starts did not agree: in one lab room an NPC that had just been enabled walked across 400 units with no navmesh, and one whose package a script call then re-evaluated stayed at its start.";
    const string StartsDisabledOpen = "Not settled: how an NPC that starts disabled and is enabled later in play meets a break in the navmesh has not been measured yet, and the lab's other starts did not agree: in one lab room an NPC that had just been enabled walked across 400 units with no navmesh, and one whose package a script call then re-evaluated stayed at its start.";
    const string LayoutOpen = "Not settled: the lab tried broken navmesh in a few rooms only, and too few of its trials, or none, had this use's navmesh, pace and NPC; in one of those rooms an NPC that had just been enabled walked across 400 units with no navmesh, so the break alone does not show whether this NPC gets across.";
    static readonly string[] MissingGroundRows = [AccessBehaviours.NpcWalkingGroundMissingTriangles, AccessBehaviours.NpcWalkingGroundUnlinkedEdges, AccessBehaviours.NpcWalkingGroundGap];

    [Fact]
    public void Missing_walking_ground_is_answered_in_the_measured_layouts_alone_and_else_with_one_sentence_that_says_why()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string cut = AccessBehaviours.NpcWalkingGroundMissingTriangles, link = AccessBehaviours.NpcWalkingGroundUnlinkedEdges, gap = AccessBehaviours.NpcWalkingGroundGap;
        void Open(string id, AccessScopeClaim claim, string says, string use, int tried = 0)
        {
            var walk = cal.WalkFor(id, claim);
            Assert.True((walk.Walk, walk.Open, walk.Counts.Count) == (AccessWalkAnswer.Open, says, tried), $"'{id}' for {use} reads as {walk.Walk}: {walk.Open}");
            if (id == link) Assert.Equal(((string?)null, says), cal.AnswerFor(id, claim.Holds ?? NoConditions));
            else
            {
                var v = cal.ForScope(id, claim);
                Assert.Equal((NoEnd, says, says), (v.Band, v.GenerousHeldOpen, v.StrictHeldOpen));
            }
        }
        // the layout and the start of each row, and the values it was tried at
        (string Id, string[] Holds, float?[] Tried)[] rows =
        [
            (cut, LabGround.ToArray(), [16, 64, 256]), (gap, ReviewersGap.ToArray(), [312]),
            (link, [AccessScopeConditions.LinksRemovedSharedVertices, StdWalker, .. LabGround], [null]), (link, [AccessScopeConditions.DoubledVerticesUnlinked, StdWalker, .. LabGround], [null]),
        ];
        var starts = AccessScopeConditions.NpcStarts;
        foreach (var (id, holds, tried) in rows)
            foreach (var u in tried)
            {
                AccessScopeClaim Use(IEnumerable<string> h) => new(Holds: Holding(h.ToArray()), Pace: AccessPace.Walk, Value: u);
                Assert.Equal((AccessWalkAnswer.Blocked, (string?)null), (cal.WalkFor(id, Use(holds)).Walk, cal.WalkFor(id, Use(holds)).Open));
                Open(id, new AccessScopeClaim(Pace: AccessPace.Walk, Value: u), StartOpen, $"{u} u with nothing stated");
                // each condition of the layout and of the start is needed, also when every other known one that is no start is stated
                foreach (var missing in holds.Where(h => id == link || h != StdWalker))
                    Open(id, Use(id == link ? holds.Where(h => h != missing) : AccessScopeConditions.All.Where(h => h != missing && (!starts.Contains(h) || holds.Contains(h)))),
                         starts.Contains(missing) ? StartOpen : LayoutOpen, $"{u} u without '{missing}'");
                // the two starts no trial had, alone and beside the start of the trials; and a use that states two starts states none
                string mine = holds.Single(starts.Contains);
                foreach (var h in new[] { holds, holds.Where(h => h != mine) })
                {
                    Open(id, Use(h.Append(AccessScopeConditions.InRoomWhenLoaded)), InRoomOpen, "an NPC in the room when it loads");
                    Open(id, Use(h.Append(AccessScopeConditions.StartsDisabled)), StartsDisabledOpen, "an NPC that starts disabled");
                }
                Open(id, Use(holds.Append(AccessScopeConditions.JustEnabledNoPackageEvaluation)), StartOpen, "two starts");
            }
        // the width the NPC walked across, and any other that was not tried, in the measured layout too
        foreach (float u in new[] { 1f, 32, 100, 255, 313, 400, 1000 })
        {
            // 32 u was tried once in one older game, which settles nothing
            Open(cut, new AccessScopeClaim(Holds: LabGround, Pace: AccessPace.Walk, Value: u), LayoutOpen, $"{u} u", u == 32 ? 1 : 0);
            Open(gap, new AccessScopeClaim(Holds: ReviewersGap, Pace: AccessPace.Walk, Value: u), LayoutOpen, $"{u} u");
        }
        // a reader that states nothing at all, or no width
        foreach (var id in new[] { cut, gap })
        {
            Assert.Equal((NoEnd, (float?)null, (float?)null), (cal.ForVerdict(id).Band, cal.GenerousEnd(id), cal.StrictEnd(id)));
            Assert.Equal((StartOpen, StartOpen), (cal.ForVerdict(id).GenerousHeldOpen, cal.ForVerdict(id).StrictHeldOpen));
            Assert.Equal((AccessWalkAnswer.Open, StartOpen), (cal.WalkFor(id, new AccessScopeClaim()).Walk, cal.WalkFor(id, new AccessScopeClaim()).Open));
        }
        Assert.All(MissingGroundRows, id => Assert.False(cal.IsSettled(id)));
    }

    [Fact]
    public void The_two_starts_no_trial_had_are_fields_with_no_row_and_give_not_settled_for_the_island_layouts_too()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.NpcWalkingGroundFarGap;
        string[] future = [AccessScopeConditions.InRoomWhenLoaded, AccessScopeConditions.StartsDisabled];
        Assert.All(future, f => Assert.True(AccessScopeConditions.All.Contains(f)));
        Assert.All(cal.Entries.Values, e => Assert.DoesNotContain(e.Counts.SelectMany(c => c.Conditions).Concat(e.AppliesTo?.Conditions ?? []), future.Contains));
        foreach (var (lane, layout, start, _, _) in IslandLanes)
        {
            void Open(string says, params string[] h)
            {
                var w = cal.WalkFor(id, new AccessScopeClaim(Holds: Holding(h), Pace: AccessPace.Walk));
                Assert.True((w.Walk, w.Open, w.Counts.Count) == (AccessWalkAnswer.Open, says, 0), $"{lane} with {string.Join("; ", h)} reads as {w.Walk}: {w.Open}");
            }
            foreach (var h in new[] { new[] { layout, StdWalker }, [layout, StdWalker, start] })
            {
                Open(InRoomOpen, [.. h, future[0]]);
                Open(StartsDisabledOpen, [.. h, future[1]]);
            }
            Open(StartOpen, layout, StdWalker);
            Open(StartOpen, layout, StdWalker, AccessScopeConditions.StartedWithPackageEvaluation, AccessScopeConditions.JustEnabledNoPackageEvaluation);
            Open(LayoutOpen, StdWalker, start);
            Open(LayoutOpen, layout, start);
        }
    }

    [Fact]
    public void The_open_sentence_takes_no_other_evidence_with_it()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        // the broken link keeps its own trials and its own answer, and the sentence does not speak of it
        var link = cal.Entry(AccessBehaviours.NpcWalkingGroundUnlinkedEdges);
        Assert.Equal([(0, 6), (0, 4)], link.Counts.Where(c => c.Conditions.Count > 0).Select(c => (c.Numerator, c.Denominator)));
        foreach (var s in new[] { StartOpen, InRoomOpen, StartsDisabledOpen, LayoutOpen })
        {
            Assert.DoesNotContain("link", s, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("console", s, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("up to", s, StringComparison.Ordinal);
            Assert.True(s.StartsWith("Not settled: ", StringComparison.Ordinal) && s.IndexOf('.') == s.Length - 1, s);
        }
        // a measured obstruction of the walk blocks it on its own evidence, however the NPC started
        string wall = AccessBehaviours.NpcWallOnWalkingGround;
        foreach (var start in AccessScopeConditions.NpcStarts.Append(null))
        {
            var w = cal.WalkFor(wall, new AccessScopeClaim(Holds: Holding([AccessScopeConditions.FullWidthBoxNoLayer, StdWalker, .. start is null ? Array.Empty<string>() : [start]]), Pace: AccessPace.Walk));
            Assert.Equal((AccessWalkAnswer.Blocked, (string?)null), (w.Walk, w.Open));
            Assert.Contains(cal.AfterWalk(w), a => a.MovedPastAfterHold > 0);
        }
    }

    [Fact]
    public void The_sentences_stand_in_the_island_row_and_a_row_held_open_without_them_is_refused()
    {
        string far = AccessBehaviours.NpcWalkingGroundFarGap, cut = AccessBehaviours.NpcWalkingGroundMissingTriangles;
        Assert.Equal(Because($"'{cut}' is held open by '{AccessBehaviours.NpcSeatUseSideEntry}', which does not say what is not settled"),
                     Refused(ShippedWith(cut, o => o["openBecauseOf"] = AccessBehaviours.NpcSeatUseSideEntry)));
        foreach (var part in new[] { "start", "inRoom", "startsDisabled", "layout" })
        {
            Assert.Contains("does not say in one sentence what is not settled", Refused(ShippedWith(far, o => o["notSettled"]!.AsObject().Remove(part))), StringComparison.Ordinal);
            Assert.Contains("does not say in one sentence what is not settled", Refused(ShippedWith(far, o => o["notSettled"]![part] = "The NPC does not get across.")), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_start_of_the_trials_is_told_as_the_script_calls_it_was()
    {
        Assert.Equal("the NPC had just been enabled by a script call, and another script call then told it to evaluate its package", AccessScopeConditions.StartedWithPackageEvaluation);
        string file = File.ReadAllText(ShippedPath);
        foreach (var never in new[] { "the NPC was started with a package evaluation", "started with a package evaluation", "console call", "console command" })
            Assert.DoesNotContain(never, file, StringComparison.Ordinal);
        Assert.Contains("whether such a call equals the evaluation the game makes by itself is not known", AccessCalibration.ReadFile(ShippedPath).Entry(AccessBehaviours.NpcWalkingGroundMissingTriangles).Known, StringComparison.Ordinal);
    }

    /// <summary>The lanes of games I1 to I3: the lane, its layout, its start and how many of its attempts walked across.</summary>
    static readonly (string Lane, string Layout, string Start, int Crossed, int Of)[] IslandLanes =
    [
        ("SIsland start 2", AccessScopeConditions.TwoWidePieces400Apart, AccessScopeConditions.JustEnabledNoPackageEvaluation, 4, 4),
        ("SIsland start 1", AccessScopeConditions.TwoWidePieces400Apart, AccessScopeConditions.StartedWithPackageEvaluation, 0, 4),
        ("SIsland start 3", AccessScopeConditions.TwoWidePieces400Apart, AccessScopeConditions.StartedWithPackageEvaluation, 0, 4),
        ("WG256 start 1", AccessScopeConditions.TwoNarrowPieces256Apart, AccessScopeConditions.StartedWithPackageEvaluation, 0, 6),
        ("WG256 start 2", AccessScopeConditions.TwoNarrowPieces256Apart, AccessScopeConditions.JustEnabledNoPackageEvaluation, 0, 6),
    ];

    [Fact]
    public void The_island_games_are_answered_for_their_own_layout_and_start_alone()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.NpcWalkingGroundFarGap;
        var e = cal.Entry(id);
        Assert.Equal(("cases", (string?)null, false), (e.Status, e.Answer, cal.IsSettled(id)));
        Assert.Equal(IslandLanes.Select(l => l.Lane).Order(StringComparer.Ordinal), e.Counts.Where(c => c.Lane is not null).Select(c => c.Lane!).Order(StringComparer.Ordinal));
        foreach (var (lane, layout, start, crossed, of) in IslandLanes)
        {
            var c = Lane(cal, id, lane);
            Assert.Equal((crossed, of, of), (c.Numerator, c.Denominator, c.Attempts.Count));
            Assert.Equal(["I1", "I2", "I3"], c.Games.Select(g => g.Game));
            Assert.Equal(new[] { layout, StdWalker, start }, c.Conditions);
            Assert.All(c.Attempts, a => Assert.Equal((crossed > 0 ? AccessAttemptWalk.Walked : AccessAttemptWalk.NoDeparture, 0, (a.Game, a.Round) == ("I2", "attempt 3") ? 1 : 0, crossed > 0, crossed > 0), (a.Walk, a.Moves.Count, a.SkippedInWatch, a.SatAt is not null, a.GapSpeed is not null)));
            AccessWalkReading Use(params string[] h) => cal.WalkFor(id, new AccessScopeClaim(Holds: Holding(h), Pace: AccessPace.Walk));
            Assert.Equal((crossed > 0 ? AccessWalkAnswer.Clear : AccessWalkAnswer.Blocked, (string?)null), (Use(layout, StdWalker, start).Walk, Use(layout, StdWalker, start).Open));
            // without any one of its conditions nothing is answered, and no attempt is offered
            foreach (var h in new[] { new[] { layout, StdWalker }, [layout, start], [StdWalker, start] })
                Assert.True(Use(h) is { Walk: AccessWalkAnswer.Open, Open.Length: > 0, Counts.Count: 0 }, $"{lane}: {string.Join("; ", h)}");
        }
        Assert.Equal((82.67f, 82.82f), (Lane(cal, id, "SIsland start 2").Attempts.Min(a => a.GapSpeed), Lane(cal, id, "SIsland start 2").Attempts.Max(a => a.GapSpeed)));
        // no answer for a use that states nothing, or every condition there is
        Assert.Null(cal.AnswerFor(id, NoConditions).Answer);
        Assert.Null(cal.AnswerFor(id, AccessScopeConditions.All).Answer);
    }

    [Fact]
    public void The_island_row_tells_its_limits_its_evidence_of_the_task_and_what_it_leaves_out()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        var e = cal.Entry(AccessBehaviours.NpcWalkingGroundFarGap);
        foreach (var says in new[] { "It is no rule for any other gap, width, layout or start", "its running package was the sit package of its lane and it held the claim on the chair", "Six attempts on NPCs used before in the same game are kept apart and counted in no row",
                                     "at 02:23:56", "38 s before the third attempt's NPC was enabled", "whether such a call equals the evaluation the game makes by itself is not known",
                                     "3.60 and 16.45 s", "3.58 and 16.43 s", "3.54 and 16.49 s", "3.56 and 16.45 s", "Where it was in between was not read in those two games" })
            Assert.Contains(says, e.Known, StringComparison.Ordinal);
        Assert.DoesNotContain("up to 400", File.ReadAllText(ShippedPath), StringComparison.Ordinal);
        // 24 attempts, each on an NPC not used before in its game; the seat games' four stay a count of their own that settles nothing
        var i = e.Counts.Where(c => c.Lane is not null).SelectMany(c => c.Attempts.Select(a => (Layout: c.Conditions[0], a.Game, a.Guest))).ToList();
        Assert.Equal((24, 24), (i.Count, i.Distinct().Count()));
        var s = Assert.Single(e.Counts, c => c.Lane is null);
        Assert.Equal((4, 4, 0, 0), (s.Numerator, s.Denominator, s.Conditions.Count, s.Attempts.Count));
        Assert.Equal([("S1", 2), ("S2", 2)], s.Games.Select(g => (g.Game, g.Trials)));
        Assert.NotNull(s.HeldOpen);
        Assert.All(MissingGroundRows, r => Assert.Equal(e.Id, cal.Entry(r).OpenBecauseOf));
    }
}
