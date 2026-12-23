using System.Numerics;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Brief S2 turn 12 item 2 (turn 11 item 6). The walk measurement: an NPC's walk to an idle marker (it stands there: the walking
// ground under the marker with room for its body), a load door (the triangles the door table puts before the door) or a
// reference a package names (the walking ground under it) gets a verdict in both passes with its reasons, from the same starts
// as a seat's. The earlier-setup step: a use is lost only if it was reached before and is not reached now; out of reach in
// both is "already out of reach before these mods", never a loss; not settled in the earlier setup, while out of reach now, is
// not settled, with the earlier setup's reason.

public class AccessWalkToPointTests
{
    public enum Kind { Idle, Named, Door, Chair }

    /// <summary>What the earlier setup and the selected plugin hold: nothing in the way; the selected plugin closes the target
    /// off (a loss); the master already closes it off (out of reach before); a beam 150 u over the way in the master, which the
    /// test file's open head-room row leaves open (not settled), with the selected plugin adding a crate or closing the target
    /// off.</summary>
    public enum Setup { Clear, ClosedByMod, ClosedBefore, BeamBefore, BeamBeforeClosedByMod }

    /// <summary>The hall with the guest placed in it. Idle marker, named reference (a sign with no collision a package of the
    /// guest names) and chair stand at (960, 440) in the north-east corner, which <see cref="Scene.CornerWall"/> closes off;
    /// the beam lies across the hall at x 600. For the load door (the hall's own door, west) the guest stands at x 600 and the
    /// wall and the beam lie across the hall at x 300. Returns the target's use as one line.</summary>
    static string Run(string prefix, Kind kind, Setup setup, bool guest = true)
    {
        var s = new Scene(prefix);
        using var _s = s;
        var hall = s.BuildHall();
        bool door = kind == Kind.Door;
        FormKey npc = default;
        FixtureRef target;
        switch (kind)
        {
            case Kind.Idle: target = s.L(s.F.Master.Place(hall, s.F.IdleMarker("Idle"), new Vector3(960, 440, 0)), "idle01"); break;
            case Kind.Named:
                target = s.L(s.F.Master.Place(hall, s.F.StaticOf("Sign", new FixtureMesh([], [])), new Vector3(960, 440, 0)), "sign01");
                (npc, var packs) = s.F.Npc("Guest", target);
                s.L(packs[0], "guest task");
                break;
            case Kind.Chair: target = s.Chairs(hall, 1, 960, 960, 440)[0]; break;
            default: target = s.HallDoor!; break;
        }
        if (kind != Kind.Named) npc = s.F.Npc("Guest").Npc;
        s.Focus(target);
        if (guest) s.L(s.F.Master.Actor(hall, npc, new Vector3(door ? 600 : 200, 256, 0)), "guest");
        void Close(FixturePlugin p)
        {
            if (door) s.L(p.Wall(hall, new Vector2(300, 0), new Vector2(300, 512)), "wall");
            else s.L(p.Wall(hall, Scene.CornerWall.From, Scene.CornerWall.To), "wall");
        }
        var sel = s.F.Plugin("Sel");
        if (setup is Setup.ClosedBefore) Close(s.F.Master);
        if (setup is Setup.BeamBefore or Setup.BeamBeforeClosedByMod) s.L(s.F.Master.Solid(hall, new Vector3(door ? 300 : 600, 256, 150), new Vector3(32, 512, 16)), "beam");
        if (setup is Setup.ClosedByMod or Setup.BeamBeforeClosedByMod) Close(sel);
        else s.L(sel.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, sel]));
        var mine = r.Uses.Where(x => s.InFocus(x.Use.Target) && (kind != Kind.Named || x.Use.OriginOrPackage is not null)).ToList();
        Assert.True(mine.Count == 1, string.Join(" | ", mine.Select(x => x.Use + " " + AccessHeadRoomTests.Line(s, x))));
        var u = mine[0];
        return AccessHeadRoomTests.Line(s, u);
    }

    static AccessStep Last(Kind k) => k switch { Kind.Idle => AccessStep.BodyRoomAtEntry, Kind.Chair => AccessStep.Completion, _ => AccessStep.WalkingGroundAtUsePoint };

    [Theory]
    [InlineData(Kind.Idle)]
    [InlineData(Kind.Named)]
    [InlineData(Kind.Door)]
    public void A_walk_to_a_marker_a_door_or_a_named_reference_gets_a_verdict_in_both_passes(Kind kind)
    {
        string p = "Wp" + kind;
        Assert.Equal($"Accessible at {Last(kind)}", Run(p + "1", kind, Setup.Clear));
        Assert.Equal("Lost at WalkingGroundAtUsePoint", Run(p + "2", kind, Setup.ClosedByMod));
        var open = Run(p + "3", kind, Setup.BeamBefore);
        Assert.True(open.StartsWith("NotAssessed at WalkingGroundAtUsePoint: NpcHeadRoomUnmeasured ", StringComparison.Ordinal) && open.Contains("object=beam"), open);
    }

    [Theory]
    [InlineData(Kind.Idle)]
    [InlineData(Kind.Named)]
    [InlineData(Kind.Door)]
    [InlineData(Kind.Chair)]
    public void Out_of_reach_in_both_setups_is_already_out_of_reach_before_these_mods_never_a_loss(Kind kind)
    {
        Assert.Equal("AlreadyOutOfReachBefore at WalkingGroundAtUsePoint", Run("Wb" + kind, kind, Setup.ClosedBefore));
    }

    [Theory]
    [InlineData(Kind.Idle)]
    [InlineData(Kind.Named)]
    [InlineData(Kind.Door)]
    [InlineData(Kind.Chair)]
    public void Not_settled_before_and_out_of_reach_now_is_not_settled_with_the_earlier_setups_reason(Kind kind)
    {
        // the earlier setup stops the strict body at the beam (head room open) and lets the generous body under it; the selected
        // plugin then closes the target off: whether it was reached before is not settled, so neither is the loss
        var line = Run("Wn" + kind, kind, Setup.BeamBeforeClosedByMod);
        Assert.True(line.StartsWith("NotAssessed at WalkingGroundAtUsePoint: NpcHeadRoomUnmeasured ", StringComparison.Ordinal) && line.Contains("object=beam"), line);
    }

    [Fact]
    public void A_load_doors_own_arrival_is_no_walk_to_it()
    {
        // the hall door brings visitors in at x 64, on the door's side of the wall at x 300: an NPC arriving there is at the door
        // already, so only the guest's walk counts, and the wall the selected plugin stands across the hall takes it away
        Assert.Equal("Lost at WalkingGroundAtUsePoint", Run("Wd", Kind.Door, Setup.ClosedByMod));
    }

    [Fact]
    public void A_load_door_no_NPC_starts_away_from_is_not_settled_and_never_out_of_reach()
    {
        // with no guest placed, the only NPCs at the hall door are those arriving through it: no walk to the door is measured,
        // so the use is not settled in either setup, never "already out of reach before these mods"
        var line = Run("Wo", Kind.Door, Setup.Clear, guest: false);
        Assert.True(line.StartsWith("NotAssessed at Start: NotImplemented part=that judges a load door no NPC starts away from", StringComparison.Ordinal), line);
    }
}
