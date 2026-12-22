using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Brief S2 turn 10 item (2): each sample's outgoing moves are worked out once per room, body and rules, and the reaches walk the
// saved moves. Proof of equality: every use's outcome, step, reason, starts reached from, withheld reasons and comparisons are
// the same with saved moves as on the reference path that tests every move again in each reach; and the per-start results of
// a drop off a ledge, two named actors on opposite sides of a gap and a blocker that closes only one seat are kept.

public class AccessSavedMovesTests
{
    /// <summary>Every use of a run, one line each: the outcome as <see cref="AccessHeadRoomTests.Line"/> gives it, the starts it
    /// was reached from, the reasons also withholding it and the comparisons.</summary>
    internal static string Lines(Scene s, AccessCheckResult r) => string.Join("\n", r.Uses.Select(u =>
        $"{s.Sub(u.Use.Target)} by {s.Sub(u.Use.ActorOrClass)}: {AccessHeadRoomTests.Line(s, u)}"
        + $" | from {string.Join(",", u.ReachedFrom.Select(f => f.Kind + ":" + s.Sub(f.Subject)))}"
        + $" | also {string.Join(";", u.Outcome.AlsoWithheldBy.Select(w => w.ToString()))}"
        + $" | cmp {string.Join(";", u.Comparisons.Select(c => $"{c.Kind}:{c.Verdict}:{c.NoPreviousUse}:{c.Step}:{c.Open?.Code}"))}").Order(StringComparer.Ordinal));

    /// <summary>The lines of the reference path and of the saved moves, asserted equal; the saved moves' lines.</summary>
    internal static string Same(Scene s, AccessCheckInput input)
    {
        var reference = Lines(s, NpcAccessCheck.Run(input, savedMoves: false));
        var saved = Lines(s, NpcAccessCheck.Run(input));
        Assert.Equal(reference, saved);
        return saved;
    }

    internal static (Mutagen.Bethesda.Plugins.FormKey Npc, FixtureRef Placed) Guest(Scene s, FixtureRoom room, string name, Vector3 at, FixtureRef chair)
    {
        var (npc, packs) = s.F.Npc(name, chair);
        var placed = s.L(s.F.Master.Actor(room, npc, at), name.ToLowerInvariant());
        s.L(packs[0], name.ToLowerInvariant() + " task");
        return (npc, placed);
    }

    [Fact]
    public void Saved_moves_give_the_same_answers_on_the_shared_floor_and_the_one_mesh_room()
    {
        var (s1, _) = AccessSearchWorkTests.SharedFloor("Sv1");
        using (s1) Same(s1, s1.Input(Cal.Test, [s1.F.Master]));
        var s2 = new Scene("Sv2");
        using var _s2 = s2;
        var (room, _) = RealShapes.Room(s2, oneMesh: true);
        var chair = s2.L(s2.F.Master.Place(room, s2.F.Chair(), new Vector3(296, 200, 0), MathF.PI), "chair01");
        s2.Focus(chair);
        Guest(s2, room, "Guest", new Vector3(96, 72, 0), chair);
        foreach (var cal in new[] { s2.Input(Cal.Test, [s2.F.Master]).Calibration, HeadRoom.Given() })
            Same(s2, s2.Input(Cal.Test, [s2.F.Master]) with { Calibration = cal });
    }

    [Fact]
    public void A_drop_off_a_ledge_keeps_each_actors_own_result()
    {
        // The hall without its door; its west quarter (x 0..256) is a ledge: a block 100 u high with its own navmesh on top, the
        // floor's navmesh left out under it. Moves are tested both ways (a step is taken where the height between two samples is
        // within the step either way), so the 100 u edge joins nothing. Guest high stands on the ledge, guest low on the floor,
        // each sent to the chair: only the floor's guest reaches it, from its own start.
        var s = new Scene("Sv3");
        using var _s = s;
        var hall = s.BuildHall(outsideDoor: false, omitNav: (x, y) => x < 256, addNav: nav =>
        {
            for (float y = 0; y < Scene.HallY; y += 64) { Scene.Square(nav, 0, y, 128, y + 64, 100, 100); Scene.Square(nav, 128, y, 256, y + 64, 100, 100); }
        });
        s.L(s.F.Master.Solid(hall, new Vector3(128, 256, 0), new Vector3(256, 512, 100)), "ledge");
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        Guest(s, hall, "GuestHigh", new Vector3(128, 256, 100), chair);
        Guest(s, hall, "GuestLow", new Vector3(600, 256, 0), chair);
        var lines = Same(s, s.Input(Cal.Test, [s.F.Master])).Split('\n');
        Assert.Contains("chair01 by guestlow: Accessible at Completion | from NamedActor:guestlow | also  | cmp ", lines);
        // the ledge's guest never reaches the chair; with no earlier setup in which it did, the use is open (setup (ii)), not lost
        Assert.Contains(lines, l => l.StartsWith("chair01 by guesthigh: NotAssessed at WalkingGroundAtUsePoint: NotImplemented", StringComparison.Ordinal) && l.Contains("| from  |"));
    }

    [Fact]
    public void Two_named_actors_on_opposite_sides_of_a_gap_keep_their_own_results()
    {
        // The stranded hall (case 1): Strip cuts a 64 u gap in the walking ground between x 512 and 576. Guest west stands at x
        // 200, guest east at x 1500, each sent to the same chair east of the gap.
        var (s, hall, chairs, strip) = StrandedHall.Build();
        using var _s = s;
        Guest(s, hall, "GuestWest", new Vector3(200, 256, 0), chairs[^1]);
        Guest(s, hall, "GuestEast", new Vector3(1500, 256, 0), chairs[^1]);
        var lines = Same(s, s.Input(Cal.Test, [s.F.Master, strip])).Split('\n');
        Assert.Contains("chair20 by guesteast: Accessible at Completion | from NamedActor:guesteast | also  | cmp ", lines);
        Assert.Contains("chair20 by guestwest: Lost at WalkingGroundAtUsePoint | from  | also  | cmp Literal:Loss::WalkingGroundAtUsePoint:", lines);
    }

    [Fact]
    public void A_blocker_that_closes_one_seat_keeps_the_other_seat_reached()
    {
        // The hall with chair01 by its north-east corner and chair02 by its south-east corner; a plugin's wall closes the
        // north-east corner (Scene.CornerWall). The room's own uses of both chairs: chair02's walking ground is reached from the
        // door's arrival, chair01's is not.
        var s = new Scene("Sv4");
        using var _s = s;
        var hall = s.BuildHall();
        var c1 = s.Chairs(hall, 1, 960, 960, 440)[0];
        var c2 = s.L(s.F.Master.Place(hall, s.F.Chair(), new Vector3(960, 72, 0), MathF.PI), "chair02");
        s.Focus(c1, c2);
        var p = s.F.Plugin("Walls");
        s.L(p.Wall(hall, Scene.CornerWall.From, Scene.CornerWall.To), "corner wall");
        var lines = Same(s, s.Input(Cal.Test, [s.F.Master, p])).Split('\n');
        Assert.Contains("chair01 by npcs-in-room: Lost at WalkingGroundAtUsePoint | from  | also  | cmp Literal:Loss::WalkingGroundAtUsePoint:", lines);
        // chair02's walking ground is reached from the door's arrival; what stops it is the body room at its entry, not the wall
        Assert.Contains(lines, l => l.StartsWith("chair02 by npcs-in-room: NotAssessed at BodyRoomAtEntry: SeatOpenSideUnmeasured", StringComparison.Ordinal) && l.Contains("| from DoorArrival:hall door |"));
    }

    [Fact]
    public void Two_actors_of_different_heights_in_one_room_do_not_share_each_others_moves()
    {
        // The head-room row given (strict 136, generous 128) and a beam a plugin lays across the hall with its underside 150 u over
        // the floor. Guest a's height was read (131.84 u, inside the row's scope): its strict body walks under the beam and gets to
        // chair01. Guest b's height could not be read: its strict body has no top, so the beam stops it, and its chair02 is not
        // settled with the height it could not read. The two bodies differ, so their saved moves are kept apart in the room's one
        // store, whichever use is measured first.
        var s = new Scene("Sv5");
        using var _s = s;
        var hall = s.BuildHall();
        var c1 = s.Chairs(hall, 1, 960, 960, 440)[0];
        var c2 = s.L(s.F.Master.Place(hall, s.F.Chair(), new Vector3(960, 72, 0), MathF.PI), "chair02");
        s.Focus(c1, c2);
        Guest(s, hall, "GuestA", new Vector3(200, 256, 0), c1);
        var (b, _) = Guest(s, hall, "GuestB", new Vector3(200, 128, 0), c2);
        s.HeightFactors[b] = null;
        var bar = s.F.Plugin("Bar");
        s.L(bar.Solid(hall, new Vector3(600, 256, 150), new Vector3(32, 512, 16)), "beam");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, bar]) with { Calibration = HeadRoom.Given() });
        string Of(FixtureRef chair) => AccessHeadRoomTests.Line(s, r.Uses.Single(u => u.Use.Target == chair.Key.ToString() && u.Use.OriginOrPackage is not null));
        Assert.Equal("Accessible at Completion", Of(c1));
        Assert.Equal("NotAssessed at WalkingGroundAtUsePoint: NpcHeightUnread actor=guestb height=150 mod=Sv5Bar.esp object=beam target=chair02", Of(c2));
    }
}
