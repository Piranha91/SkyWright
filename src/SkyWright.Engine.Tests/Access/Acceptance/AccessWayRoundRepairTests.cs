using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>A mod stands a box on the short way of an open hall, with a way round it left, and a wall across the whole hall a little farther on. With the wall put back the walk is there again only by the way round
/// the box, which this check does not call open (<see cref="AccessWayRoundTests"/>): it proves no repair, and the loss stays as measured. The navmesh is the lab's lane RW128.</summary>
public class AccessWayRoundRepairTests
{
    static readonly Vector2 Mid = new(800, 900);

    public enum At { Nothing, OverTheSeat, CloseToTheMarker, OnTheMarker, UnsizedInTheRoom }

    /// <summary>The hall, its guest, its marker, and one mod with those of the two solids the test asks for; <paramref name="otherWall"/>: the wall is a second mod's.</summary>
    sealed class Hall : IDisposable
    {
        public readonly Scene S; public readonly FixtureRoom Room; public readonly FixtureRef Target; public readonly FixturePlugin Mod; public readonly FixturePlugin? Second; public readonly FixtureRef? Box, Wall;
        public IReadOnlyList<FixturePlugin> Order => Second is null ? [S.F.Master, Mod] : [S.F.Master, Mod, Second];

        public Hall(string prefix, bool box, bool wall, bool otherWall = false, bool targetIsTheMods = false, bool chair = false, At at = At.Nothing, bool wallMoved = false, bool targetBehind = false, int boxes = 0, int crates = 0)
        {
            S = new Scene(prefix); var m = S.F.Master;
            float[] xs = [-640, -160, 160, 640], ys = [-768, -512, -256, -77, 0, 77, 256, 512, 768];
            Room = S.BuildHall(omitNav: (_, _) => true, outsideDoor: false, width: 1600, depth: 1800, addNav: nav =>
            {
                for (int i = 0; i + 1 < xs.Length; i++) for (int j = 0; j + 1 < ys.Length; j++) Scene.Square(nav, Mid.X + xs[i], Mid.Y + ys[j], Mid.X + xs[i + 1], Mid.Y + ys[j + 1], 0, 0);
            });
            Mod = S.F.Plugin("Mod");
            Target = S.L((targetIsTheMods ? Mod : m).Place(Room, chair ? S.F.Chair() : S.F.IdleMarker("Idle"), new Vector3(Mid.X, Mid.Y + 600, 0), chair ? MathF.PI : 0), chair ? "chair01" : "idle01"); S.Focus(Target);
            var guest = S.F.Npc("Guest").Npc;
            S.Bodies[guest] = (1.03f, 1f, AccessNpcBodyKind.Adult); S.Races[guest] = (FormKey.Factory("013746:Skyrim.esm"), "NordRace", AccessNpcSex.Male);
            S.L(m.Actor(Room, guest, new Vector3(Mid.X, Mid.Y - 600, 0)), "guest");
            if (otherWall) Second = S.F.Plugin("Second");
            // a solid the test does not ask for goes into a plugin outside the load order, and its key in the mod is left out: every hall gives the same solid the same key and the same model
            var unused = S.F.Plugin("Unused");
            S.L(Mod.Solid(Room, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
            var b = (box ? Mod : unused).Solid(Room, new Vector3(Mid.X, Mid.Y, 0), new Vector3(128, 90, 384)); if (box) Box = S.L(b, "box"); else Mod.NewKey();
            Vector3 across = new(Mid.X, Mid.Y + 250, 0), size = new(1600, 16, 384), away = new(Mid.X, Mid.Y + 250, wall ? 0 : -2000);
            if (wallMoved) { Wall = S.L(m.Solid(Room, across with { Z = -1000 }, size), "wall"); Mod.Move(Wall, away); }
            else { var w = (wall ? Second ?? Mod : unused).Solid(Room, across, size); if (wall) Wall = S.L(w, "wall"); }
            // the game's own wall behind the marker, and the marker moved beyond it by the mod
            if (targetBehind) { m.Solid(Room, new Vector3(Mid.X, Mid.Y + 690, 0), size); Mod.Move(Target, new Vector3(Mid.X, Mid.Y + 735, 0)); }
            // more boxes on the same short way, each with the same way round it left, and small things by the wall that stand on no way
            for (int i = 1; i <= boxes; i++) S.L(Mod.Solid(Room, new Vector3(Mid.X, Mid.Y - 180 * i, 0), new Vector3(128, 90, 384)), $"box {i}");
            for (int i = 1; i <= crates; i++) S.L(Mod.Solid(Room, new Vector3(40 + 60 * i, 40, 0), new Vector3(16, 16, 16)), $"crate {i}");
            // what the mod puts at the target itself
            void Put(float x, float y, float z, Vector3 big, string name) => S.L(Mod.Solid(Room, new Vector3(Mid.X + x, Mid.Y + 600 + y, z), big), name);
            switch (at)
            {
                case At.OverTheSeat: Put(0, 0, 40, new(48, 48, 88), "cover"); break;
                // a wall 17 u beside the marker: the strict body stands 25 u from it and has no room on the marker
                case At.CloseToTheMarker: Put(25, 0, 0, new(16, 64, 256), "cover"); break;
                // a thin wall on the marker: neither body has room there, and the strict one none within 16 u of it either
                case At.OnTheMarker: Put(0, 0, 0, new(4, 64, 256), "cover"); break;
                // an object of no known size in a corner: it may stand anywhere in the room
                case At.UnsizedInTheRoom: S.L(Mod.Place(Room, S.F.UnreadStatic("Lump", null), new Vector3(1500, 100, 0)), "lump"); break;
            }
        }

        public AccessCheckResult Run(AccessCheckResult? before = null) => NpcAccessCheck.Run(S.Input(Cal.Test, Order) with { Base = before });
        public AccessUseResult Use(AccessCheckResult r) => r.Uses.Single(u => S.InFocus(u.Use.Target));
        public void Dispose() => S.Dispose();
    }

    static string Said(AccessOutcome o) => o.Reason is { } why ? $"{o.Kind} at {o.Step}: {why.Code}" : $"{o.Kind} at {o.Step}";

    /// <summary>The repairs in labels, and whether each proof holds against the result's own measurements.</summary>
    static string Repairs(Hall h, AccessCheckResult r, AccessUseResult u)
    {
        var table = new AccessMeasurementTable(r.Configuration!.Key, r.Measurements);
        return u.Repairs.Count == 0 ? "none" : string.Join(" or ", u.Repairs.Select(x => $"[{h.S.Sub(x.Combination)}] {x.Strength}{(x.ProofProblem(table) is { } p ? ": " + p : "")}").Order(StringComparer.Ordinal));
    }

    /// <summary>What each set put back measured: the last step of the strict and of the generous walk.</summary>
    static string Walks(Hall h, AccessCheckResult r, params FixtureRef[] undone)
    {
        var keys = undone.Select(u => u.Key.ToString()).ToHashSet();
        return string.Join(", ", r.Measurements.Where(m => m.UseKey == AccessIdentity.Use(h.Use(r).Use) && m.Undone.Select(u => u.FormKey).ToHashSet().SetEquals(keys)).OrderBy(m => m.Pass).Select(m => $"{m.Pass} {m.LastStep}"));
    }

    /// <summary>The premises, each alone: without either solid the use is open; the box alone leaves it not settled; the wall alone is a loss that putting the wall back is proved to repair.</summary>
    [Fact]
    public void The_box_alone_is_not_settled_and_the_wall_alone_is_a_loss_with_a_proved_repair()
    {
        using (var h = new Hall("Rra", box: false, wall: false)) Assert.Equal("Accessible at BodyRoomAtEntry", Said(h.Use(h.Run()).Outcome));
        using (var h = new Hall("Rrb", box: true, wall: false))
        {
            var o = h.Use(h.Run()).Outcome;
            Assert.Equal("NotAssessed at OnTheWay: NpcWayRoundUnmeasured", Said(o)); Assert.Equal(h.S.Name(h.Box!), o.Reason!.Parts["object"]);
        }
        using (var h = new Hall("Rrc", box: false, wall: true))
        {
            var r = h.Run(); var u = h.Use(r);
            Assert.Equal(("Lost at OnTheWay", "[wall] Proved"), (Said(u.Outcome), Repairs(h, r, u)));
        }
    }

    [Fact]
    public void Putting_back_the_wall_alone_is_no_proved_repair_and_says_what_the_box_leaves_open()
    {
        using var h = new Hall("Rrd", box: true, wall: true);
        var r = h.Run(); var u = h.Use(r);
        // with both put back the way is the one the earlier setup had
        Assert.Equal("[box + wall] Proved or [wall] Likely", Repairs(h, r, u));
        var why = u.Repairs.Single(x => x.Strength == RepairStrength.Likely).Unknown!;
        Assert.Equal((NotAssessedCode.NpcWayRoundUnmeasured, h.S.Name(h.Box!), h.Mod.FileName, h.S.Name(h.Target)), (why.Code, why.Parts["object"], why.Parts["mod"], why.Parts["target"]));
    }

    /// <summary>The measurements saved for each set put back: with the wall gone the strict walk is held at its start and the generous one gets there; with the box gone neither gets past the wall.</summary>
    [Fact]
    public void The_saved_walks_of_each_change_put_back_alone_say_how_far_each_is_shown_to_get()
    {
        using var h = new Hall("Rrk", box: true, wall: true);
        var r = h.Run();
        Assert.Equal(("Generous BodyRoomAtEntry, Strict Start", "Generous Start, Strict Start"), (Walks(h, r, h.Wall!), Walks(h, r, h.Box!)));
    }

    /// <summary>The loss is one warning: both changes put back are proved, the wall alone is likely and is the row's cause as such. Neither is called needed.</summary>
    [Fact]
    public void The_measured_loss_is_one_warning_that_names_the_wall_as_likely()
    {
        using var h = new Hall("Rrl", box: true, wall: true);
        var r = h.Run(); var u = h.Use(r); var found = AccessCauses.Findings([r]);
        Assert.Equal(["Lost at OnTheWay, cause wall likely, 1 warnings, 0 needed, 1 in every repair"], found.Rows.Where(x => x.Use.Target == u.Use.Target)
            .Select(x => $"{Said(x.Outcome)}, cause {(x.Cause == AccessIdentity.UnknownCause ? "unknown" : h.S.Sub(x.Cause))}{(x.Likely is null ? "" : " likely")}, {found.Findings.Count} warnings, {u.Needed.Count} needed, {u.Search!.InEveryRepair.Count} in every repair"));
    }

    /// <summary>The wall and three boxes on the short way: no set of up to three changes is proved, and the search says so. With a crowd of other changes beside them it looks at no more combinations than its bound,
    /// whatever it passes over, and says the same. The loss and its likely repair stay, and its warning names no change as proved.</summary>
    [Theory]
    [InlineData(0, 32, "looked at 10, tried 10", 25)] [InlineData(3, 20, "looked at 20, tried 20", 84)]
    public void A_search_that_finds_only_likely_repairs_stops_at_its_bound_and_says_why(int crates, int limit, string work, int measured)
    {
        using var h = new Hall("Rru" + limit, box: true, wall: true, boxes: 2, crates: crates);
        var r = NpcAccessCheck.Run(h.S.Input(Cal.Test, h.Order, limits: AccessLimits.Default with { UndoSetsPastLikely = limit })); var u = h.Use(r); var search = u.Search!;
        Assert.Equal(("Lost at OnTheWay", "[wall] Likely", 5 + crates), (Said(u.Outcome), Repairs(h, r, u), search.Candidates.Count));
        // the bound is on what is tried after the ordinary search alone: that one tries every set of up to three changes that holds no repair
        Assert.Equal(measured, search.Measurements);
        Assert.Equal((work, 1), ($"looked at {r.Work.UndoSetsLookedAt}, tried {r.Work.UndoSetsPastLikely}", r.Work.PastLikelyStops));
        Assert.Equal((false, NotAssessedCode.RepairSearchLimit), (search.Complete, search.StoppedAt!.Code));
        Assert.Equal($"In {h.Room.EditorId}, putting back some of the {5 + crates} changes on the way to {h.S.Name(h.Target)} is likely to open a way, and none of the {r.Work.UndoSetsPastLikely} larger combinations tried after that was proved to open one. "
                     + "Whether another combination does is not known, because there are more combinations of changes than this check tries.", search.StoppedAt.Sentence);
        var found = AccessCauses.Findings([r]);
        // after ruling (turn 20): the loss is a warning of its own kind, which names the wall as likely and no change as proved
        var f = Assert.Single(found.Findings); var row = Assert.Single(found.Rows, x => x.Use.Target == u.Use.Target);
        Assert.Equal((FindingShape.LikelyOnly, 0, "wall", f.FindingId), (f.Shape, f.Units.Count, string.Join(" + ", Assert.Single(f.LikelyRepairs!).Units.Select(x => h.S.Sub(x.FormKey))), row.FindingId));
        Assert.Equal(u.Use.Target, Assert.Single(f.Impacts).Use.Target);
    }

    /// <summary>The wall is another mod's: putting it back alone proves nothing either, and no loss is called one mod's own work.</summary>
    [Fact]
    public void It_is_the_same_where_the_wall_is_another_mods()
    {
        using var h = new Hall("Rre", box: true, wall: true, otherWall: true);
        var r = h.Run(); var u = h.Use(r);
        Assert.Equal(("Lost at OnTheWay", "[wall + box] Proved or [wall] Likely"), (Said(u.Outcome), Repairs(h, r, u)));
    }

    /// <summary>The marker is the first mod's own, behind its own box; the second mod closes the hall. With the first mod alone an NPC gets there only by the way round, so it is not known that the use was open
    /// before the second mod, and no loss is claimed.</summary>
    [Fact]
    public void A_use_that_was_there_before_only_by_a_way_round_is_no_measured_loss()
    {
        using (var h = new Hall("Rrf", box: false, wall: true, otherWall: true, targetIsTheMods: true)) Assert.Equal(AccessOutcomeKind.Lost, h.Use(h.Run()).Outcome.Kind);
        using (var h = new Hall("Rrg", box: true, wall: true, otherWall: true, targetIsTheMods: true))
        {
            var u = h.Use(h.Run());
            Assert.Equal("NotAssessed at OnTheWay: NpcWayRoundUnmeasured", Said(u.Outcome));
            Assert.Equal($"With {h.Mod.FileName} alone, {h.S.Name(h.Box!)} stood on a short way over the navmesh to {h.S.Name(h.Target)}, and another way there was open.", u.Outcome.Reason!.Established);
            Assert.Null(AccessWording.Problem(u.Outcome.Reason.Words));
            Assert.Empty(u.Repairs);
        }
    }

    /// <summary>The mod moved the marker itself behind a wall of the game's. Put back, it is got to again; with the mod's box on the way, only by the way round it.</summary>
    [Theory]
    [InlineData(false, "[idle01] Proved")] [InlineData(true, "[box + idle01] Proved or [idle01] Likely")]
    public void A_marker_put_back_behind_the_box_is_no_proved_repair(bool box, string repairs)
    {
        using var h = new Hall("Rrt", box, wall: false, targetBehind: true);
        var r = h.Run(); var u = h.Use(r);
        Assert.Equal(("Lost at OnTheWay", repairs), (Said(u.Outcome), Repairs(h, r, u)));
    }

    /// <summary>A walk that fails after the way there shows the way only where some NPC walked it. (No calibration of the tests gives a seat that nobody comes near and whose sides are open all the same.)</summary>
    [Fact]
    public void A_later_failure_of_a_walk_nobody_took_shows_no_way()
    {
        var why = NotAssessedReason.Of(NotAssessedCode.NpcNoStart, ("target", "a chair"), ("place", "a hall")); var guest = new AccessStart(AccessStartKind.PlacedActor, "guest");
        Assert.Same(why, NpcAccessRun.NoWalk(new NpcStepResult(AccessStep.BodyRoomAtEntry, AccessStep.BodyRoomAtEntry, why, [])));
        Assert.Null(NpcAccessRun.NoWalk(new NpcStepResult(AccessStep.BodyRoomAtEntry, AccessStep.BodyRoomAtEntry, why, [guest])));
        Assert.Null(NpcAccessRun.NoWalk(new NpcStepResult(AccessStep.BodyRoomAtEntry, AccessStep.BodyRoomAtEntry, why, []) { WalkedFrom = [guest] }));
        // failing for want of ground at the use shows nothing past the start, whoever walked
        Assert.Equal(AccessStep.Start, AccessSteps.LastBefore(ActorClass.Npc, AccessStep.WalkingGroundAtUsePoint));
    }

    /// <summary>The report of changes put back says what the box leaves open, in the modder's words, and never that the step is reached.</summary>
    [Fact]
    public void The_report_of_changes_put_back_says_why_the_wall_alone_proves_nothing()
    {
        using var h = new Hall("Rrh", box: true, wall: true);
        var again = AccessJson.Read<AccessCheckResult>(AccessJson.Write(h.Run())); var u = h.Use(again);
        string box = h.S.Name(h.Box!), says = $"{box} from {h.Mod.FileName} now stands on a short way over the navmesh to {h.S.Name(h.Target)} that was open before, and another way there is still open.";
        var row = AccessUndoneRows.Of(again, u).Single(x => x.PutBack.Count == 1 && x.PutBack[0].FormKey == h.Wall!.Key.ToString());
        Assert.StartsWith("not settled: " + says, row.StepAgain); Assert.StartsWith("not settled: " + says, row.WholeUse);
        Assert.Equal("no", AccessUndoneRows.Of(again, u).Single(x => x.PutBack.Count == 1 && x.PutBack[0].FormKey == h.Box!.Key.ToString()).StepAgain);
        Assert.StartsWith($"[{h.Wall!.Key}] Likely, not proved: with this put back, {says}", AccessUndoneRows.Repairs(u, x => x.FormKey));
    }

    /// <summary>A room that holds a lost use is saved and never read back: why a use was lost rests on rooms the saved key does not name. The repeat judges the room afresh and gives every row again.</summary>
    [Fact]
    public void A_room_with_the_unproved_repair_is_judged_afresh_on_the_repeat_and_answers_the_same()
    {
        using var h = new Hall("Rri", box: true, wall: true); using var store = new AccessSavedRunTests.StoreDir();
        var first = AccessS2ReuseTests.Run(h.S, h.Order, store); var again = AccessS2ReuseTests.Run(h.S, h.Order, store);
        var (was, now) = (first.Of(h.Room.Cell.ToString()), again.Of(h.Room.Cell.ToString()));
        Assert.True(was is { Reused: false, Saved: true, Why: null }, was.ToString());
        Assert.False(now.Reused);
        Assert.EndsWith("could not be used (it holds lost uses, whose causes rest on other rooms as well); the room is judged afresh.", now.Why);
        Assert.Equal(("Lost at OnTheWay", "[box + wall] Proved or [wall] Likely"), (Said(h.Use(again.Result).Outcome), Repairs(h, again.Result, h.Use(again.Result))));
        Assert.Equal(first.Result.Uses.Select(AccessJson.Write), again.Result.Uses.Select(AccessJson.Write));
    }

    /// <summary>The box alone is no loss: its room is read back, and gives the same reason in the same words.</summary>
    [Fact]
    public void A_room_with_the_box_alone_is_read_back_with_the_same_reason()
    {
        using var h = new Hall("Rrq", box: true, wall: false); using var store = new AccessSavedRunTests.StoreDir();
        var first = AccessS2ReuseTests.Run(h.S, h.Order, store); var again = AccessS2ReuseTests.Run(h.S, h.Order, store);
        Assert.Equal((1, 0), (first.Rooms.Count, first.Rooms.Count(r => r.Reused)));
        Assert.Equal((1, 1), (again.Rooms.Count, again.Rooms.Count(r => r.Reused)));
        Assert.Equal("NotAssessed at OnTheWay: NpcWayRoundUnmeasured", Said(h.Use(again.Result).Outcome));
        Assert.Equal(h.Use(first.Result).Outcome.Reason!.Sentence, h.Use(again.Result).Outcome.Reason!.Sentence);
        Assert.Equal(first.Result.Uses.Select(AccessJson.Write), again.Result.Uses.Select(AccessJson.Write));
    }

    /// <summary>The loss with both solids, looked at again with the wall gone (only the way round is left), with the box gone (the same wall still closes the hall) and with both gone: a scan that is given the
    /// earlier result answers its row. Only the last is a repair.</summary>
    [Theory]
    [InlineData(true, false, CauseStatus.NotMeasured, UseStatus.NotMeasured)] [InlineData(false, true, CauseStatus.StillBlocks, UseStatus.StillOutOfReach)] [InlineData(false, false, CauseStatus.Cleared, UseStatus.WorksAgain)]
    public void A_scan_given_the_earlier_result_credits_only_a_way_that_is_shown_to_be_open(bool box, bool wall, CauseStatus cause, UseStatus use)
    {
        var (first, then, before, after) = Twice("Rrj", box, wall); using var _a = first; using var _b = then;
        var row = Assert.Single(after.BaseAnswers, x => x.Use.Target == first.Target.Key.ToString());
        Assert.Equal((cause, use), (row.Status!.Cause, row.Status.Use));
    }

    /// <summary>The wall was proved to block the marker; then the mod adds the box, and the wall alone is only likely to. It is no longer shown to block, with the reason, and the marker is still out of reach:
    /// the same words from a scan given the earlier result and from the recheck of its saved join.</summary>
    [Fact]
    public void A_wall_that_is_only_likely_now_is_not_said_to_block_still_on_either_path()
    {
        using var first = new Hall("Rrv", box: false, wall: true); using var then = new Hall("Rrv", box: true, wall: true);
        Assert.Equal((first.Target.Key, first.Wall!.Key), (then.Target.Key, then.Wall!.Key));
        var before = first.Run(); var after = then.Run(before); var (was, now) = (first.Use(before), then.Use(after));
        Assert.Equal(("[wall] Proved", "[box + wall] Proved or [wall] Likely"), (Repairs(first, before, was), Repairs(then, after, now)));
        var join = AccessJoin.Join(Scene.Receipt(before), Scene.Receipt(new AccessCheckResult(AccessCheckKind.PlayerAccess, true, before.Configuration, [], [], [])), []);
        string key = Assert.Single(join.Rows, x => x.Use.Target == first.Target.Key.ToString()).Identity;
        var given = after.BaseAnswers.Single(x => x.Identity == key).Status!; var asked = AccessRecheck.Of(join, after with { BaseAnswers = [] }, null).Rows[key];
        string why = "It is no longer shown to block: " + now.Repairs.Single(x => x.Strength == RepairStrength.Likely).Unknown!.Sentence;
        Assert.Equal((CauseStatus.NotMeasured, UseStatus.StillOutOfReach, "it now stops at OnTheWay", why), (given.Cause, given.Use, given.UseWhy, given.CauseWhy));
        Assert.Equal(given, asked); Assert.Equal(given, AccessRecheck.Of(join, after, null).Rows[key]);
    }

    /// <summary>The same three, by the recheck of a saved join, which asks each row of the later result itself.</summary>
    [Theory]
    [InlineData(true, false, CauseStatus.NotMeasured, UseStatus.NotMeasured)] [InlineData(false, true, CauseStatus.StillBlocks, UseStatus.StillOutOfReach)] [InlineData(false, false, CauseStatus.Cleared, UseStatus.WorksAgain)]
    public void A_recheck_credits_only_a_way_that_is_shown_to_be_open(bool box, bool wall, CauseStatus cause, UseStatus use)
    {
        var (first, then, before, after) = Twice("Rrm", box, wall); using var _a = first; using var _b = then;
        var player = new AccessCheckResult(AccessCheckKind.PlayerAccess, true, before.Configuration, [], [], []);
        var join = AccessJoin.Join(Scene.Receipt(before), Scene.Receipt(player), []);
        var checkedAgain = AccessRecheck.Of(join, after with { BaseAnswers = [] }, null);
        Assert.Null(checkedAgain.Refusal);
        var row = checkedAgain.Rows[Assert.Single(join.Rows, x => x.Use.Target == first.Target.Key.ToString()).Identity];
        Assert.Equal((cause, use), (row.Cause, row.Use));
    }

    /// <summary>At a chair with a solid over its seat the walk ends at the sweep into it, past the way there. That failure proves nothing of the way: with the box, putting the wall back leaves the walk to the chair
    /// not settled; without it, the same walk to the chair is proved, whatever becomes of the seat.</summary>
    [Theory]
    [InlineData(true, "[box + wall] Proved or [wall] Likely", "Strict Start", "NpcWayRoundUnmeasured, further on LastStretchUnmeasured")]
    [InlineData(false, "[wall] Proved", "Strict BodyRoomAtEntry", "none, further on none")]
    public void A_walk_that_fails_at_the_seat_proves_the_way_there_only_where_nothing_stands_on_it(bool box, string repairs, string strict, string held)
    {
        using var h = new Hall("Rrn", box, wall: true, chair: true, at: At.OverTheSeat);
        var r = h.Run(); var u = h.Use(r);
        Assert.Equal("Lost at OnTheWay", Said(u.Outcome));
        Assert.Equal(repairs, Repairs(h, r, u));
        Assert.EndsWith(strict, Walks(h, r, h.Wall!));
        var m = r.Measurements.Single(x => x.UseKey == AccessIdentity.Use(u.Use) && x.Pass == AccessPass.Strict && x.Undone.Count == 1 && x.Undone[0].FormKey == h.Wall!.Key.ToString());
        Assert.Equal(held, $"{m.Held?.Code.ToString() ?? "none"}, further on {m.Further?.Code.ToString() ?? "none"}");
    }

    /// <summary>The same in a room with an object of no known size: nothing is called clear there, so putting the wall back proves no way.</summary>
    [Fact]
    public void A_walk_past_an_object_of_no_known_size_proves_no_repair()
    {
        using var h = new Hall("Rrs", box: false, wall: true, at: At.UnsizedInTheRoom);
        var r = h.Run(); var u = h.Use(r);
        Assert.Equal(("Lost at OnTheWay", "[wall + lump] Proved or [wall] Likely", "ShapeUnboundedInCell"), (Said(u.Outcome), Repairs(h, r, u), u.Repairs.Single(x => x.Strength == RepairStrength.Likely).Unknown!.Code.ToString()));
    }

    /// <summary>What the scan says of such a chair once the wall is gone: with the box, first that the way is not settled and then what is open at the seat; without it, the seat alone.</summary>
    [Theory]
    [InlineData(true, "OnTheWay NpcWayRoundUnmeasured, SweepIntoSeat LastStretchUnmeasured")] [InlineData(false, "SweepIntoSeat LastStretchUnmeasured")]
    public void A_seat_that_is_not_settled_behind_a_way_that_is_not_says_both(bool box, string said)
    {
        using var h = new Hall("Rro", box, wall: false, chair: true, at: At.OverTheSeat);
        var o = h.Use(h.Run()).Outcome;
        Assert.Equal(said, string.Join(", ", AccessReasons.Of(o).Select(x => $"{x.Step} {x.Reason.Code}")));
    }

    /// <summary>A loss the wall alone made, looked at again with the wall gone and something else wrong at the target: a solid over the seat; a wall close to the marker, which leaves the strict body no
    /// room there, or one on the marker, a loss of its own at that step, to which the strict body is not shown to come; an object of no known size, which may stand on the way. The wall is not credited with no longer blocking in any of them, and why is said: the
    /// same of the cause, the use, the reason and the warning whether the later scan was given the earlier result or its saved join is asked. (After ruling, turn 20: a use withheld at a later step proves nothing of the way before it.)</summary>
    [Theory]
    [InlineData(At.OverTheSeat, true, "NotAssessed at OnTheWay: NpcWayRoundUnmeasured", CauseStatus.NotMeasured)] [InlineData(At.OverTheSeat, false, "NotAssessed at SweepIntoSeat: LastStretchUnmeasured", CauseStatus.NotMeasured)]
    [InlineData(At.CloseToTheMarker, true, "NotAssessed at OnTheWay: NpcWayRoundUnmeasured", CauseStatus.NotMeasured)] [InlineData(At.CloseToTheMarker, false, "NotAssessed at BodyRoomAtEntry: NpcStartObstructed", CauseStatus.NotMeasured)]
    [InlineData(At.OnTheMarker, false, "Lost at BodyRoomAtEntry", CauseStatus.NotMeasured)]
    [InlineData(At.UnsizedInTheRoom, false, "NotAssessed at BodyRoomAtEntry: ShapeUnboundedInCell", CauseStatus.NotMeasured)]
    public void A_later_failure_clears_the_wall_only_where_the_way_past_it_is_shown(At what, bool box, string outcome, CauseStatus cause)
    {
        bool chair = what == At.OverTheSeat;
        using var first = new Hall("Rrp", box: false, wall: true, chair: chair, wallMoved: true);
        using var then = new Hall("Rrp", box, wall: false, chair: chair, at: what, wallMoved: true);
        Assert.Equal((first.Target.Key, first.Wall!.Key), (then.Target.Key, then.Wall!.Key));
        var before = first.Run(); var after = then.Run(before); var (was, now) = (first.Use(before), then.Use(after));
        Assert.Equal(("Lost at OnTheWay", "[wall] Proved"), (Said(was.Outcome), Repairs(first, before, was)));
        var join = AccessJoin.Join(Scene.Receipt(before), Scene.Receipt(new AccessCheckResult(AccessCheckKind.PlayerAccess, true, before.Configuration, [], [], [])), []);
        var key = Assert.Single(join.Rows, x => x.Use.Target == first.Target.Key.ToString()).Identity;
        // the premise of each case: the step the later scan stops at (the way round says so first where it does not call the way open)
        if (!box || now.Outcome.Kind == AccessOutcomeKind.Lost) Assert.True(outcome == Said(now.Outcome), $"{Said(now.Outcome)}: {now.Outcome.Reason?.Sentence}");
        var (given, asked) = (AccessRecheck.Of(join, after, null), AccessRecheck.Of(join, after with { BaseAnswers = [] }, null));
        Assert.True(outcome == Said(now.Outcome), $"{Said(now.Outcome)}: {now.Outcome.Reason?.Sentence}");
        Assert.Equal(cause, asked.Rows[key].Cause);
        Assert.Equal(after.BaseAnswers.Single(x => x.Identity == key).Status, given.Rows[key]); Assert.Equal(given.Rows[key], asked.Rows[key]);
        bool lost = now.Outcome.Kind == AccessOutcomeKind.Lost;
        Assert.Equal((lost ? UseStatus.StillOutOfReach : UseStatus.NotMeasured, lost ? "it now stops at BodyRoomAtEntry" : now.Outcome.Reason!.Sentence), (asked.Rows[key].Use, asked.Rows[key].UseWhy));
        // the warning: not cleared, with what is not known, the same both ways
        string id = join.Rows.Single(x => x.Identity == key).FindingId!; var w = asked.Warnings.Single(x => x.FindingId == id);
        Assert.Equal(given.Warnings.Single(x => x.FindingId == id), w);
        Assert.False(w.Cleared);
        // the names a recheck writes with where it is given none: those of the earlier join
        string because = AccessNames.None.WithEarlier(join).Plain(lost ? now.WayNotProved!.Sentence : now.Outcome.Reason!.Sentence);
        Assert.True(w.Words.Contains(because, StringComparison.Ordinal), $"not said: {because}\nin: {w.Words}");
        // beside the marker the strict body comes to its ground and has no room there; on the marker it is not shown to come to it, and that is not said
        if (!box && what is (At.CloseToTheMarker or At.OnTheMarker))
            Assert.Contains("RrpBox6 from RrpMod.esp overlaps the space checked for an NPC at RrpIdle, in RrpHall" + (what == At.CloseToTheMarker ? "; the walk reaches the navmesh there. Whether" : ". Whether"), w.Words, StringComparison.Ordinal);
        Assert.DoesNotContain("it now stops at", w.Words, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A scan with both solids and one with those that are left, given the first's result. The premises: what is left is the same object at the same place, and the two scans can be compared.</summary>
    static (Hall First, Hall Then, AccessCheckResult Before, AccessCheckResult After) Twice(string prefix, bool box, bool wall)
    {
        var (first, then) = (new Hall(prefix, box: true, wall: true), new Hall(prefix, box, wall));
        Assert.Equal((first.Target.Key, box ? first.Box!.Key : (FormKey?)null, wall ? first.Wall!.Key : (FormKey?)null), (then.Target.Key, then.Box?.Key, then.Wall?.Key));
        var before = first.Run(); var after = then.Run(before);
        Assert.Null(AccessConfigurationIdentity.RefuseComparison(before.Configuration!, after.Configuration!));
        Assert.Equal((AccessOutcomeKind.Lost, wall ? AccessOutcomeKind.Lost : box ? AccessOutcomeKind.NotAssessed : AccessOutcomeKind.Accessible), (first.Use(before).Outcome.Kind, then.Use(after).Outcome.Kind));
        if (wall) Assert.Equal("[wall] Proved", Repairs(then, after, then.Use(after)));
        return (first, then, before, after);
    }
}
