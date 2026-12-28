using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>Missing or unlinked navmesh is said in the calibration's one sentence, printed as it is, and is never a measured "out of reach on
/// foot" for an NPC in play (brief S2 turn 15 item 5): the lab's NPCs both crossed such floor and stayed before it, by how they were started.</summary>
public class AccessNavmeshBreakTests
{
    static (AccessUseResult Use, Func<string, string?> Lab) RoomsOwn(Scene s, Cal cal, FixturePlugin mod)
    {
        var input = s.Input(cal, [s.F.Master, mod]);
        return (NpcAccessCheck.Run(input).Uses.Single(x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass)),
                row => input.Calibration.ForVerdict(row).StrictHeldOpen);
    }

    /// <summary>The mod's navmesh is two pieces that lie corner to corner: no straight line leads over the open floor from one to the other.</summary>
    static (Scene S, FixturePlugin Mod) CornerToCorner(string prefix, bool walled)
    {
        var s = new Scene(prefix);
        var hall = s.BuildHall();
        s.Focus(s.Chairs(hall, 1, 960, 960, 440)[0]);
        var mod = s.F.Plugin("Mod");
        mod.Navmesh(hall, s.HallNavWithDoor((x, y) => !(x < 512 && y < 320 || x > 512 && y > 384)));
        if (walled) mod.Wall(hall, new Vector2(512, 0), new Vector2(512, Scene.HallY));
        return (s, mod);
    }

    [Theory]
    [InlineData(Cal.Test)]
    [InlineData(Cal.Shipped)]
    public void Pieces_of_navmesh_with_open_floor_between_them_are_not_settled(Cal cal)
    {
        var (s, mod) = CornerToCorner("Nb1" + cal, walled: false);
        using var _s = s;
        var u = RoomsOwn(s, cal, mod).Use;
        Assert.Equal((AccessOutcomeKind.NotAssessed, "NpcNavmeshMissing"), (u.Outcome.Kind, u.Outcome.Reason?.Code.ToString()));
        // the row's own sentence for a use whose NPCs' start is not stated: which rooms and starts the lab saw, and what is still being measured
        var said = Scene.Calibration(cal).AnswerFor(AccessBehaviours.NpcWalkingGroundFarGap, new HashSet<string>()).Open;
        Assert.Equal(said, u.Outcome.Reason!.StillOpen);
        Assert.EndsWith(said!, u.Outcome.Reason.Sentence, StringComparison.Ordinal);
        if (cal == Cal.Test) return;
        Assert.StartsWith("Not settled: in one lab room an NPC that had just been enabled walked across 400 units with no navmesh", said, StringComparison.Ordinal);
        Assert.Contains("which of the two an NPC already in the room resembles is being measured", said, StringComparison.Ordinal);
    }

    /// <summary>The room's own plugin made the two pieces that do not meet, so nothing ever joined them: a sentence that they no longer do would claim a change.</summary>
    [Fact]
    public void Pieces_of_navmesh_that_never_joined_are_not_said_to_have_come_apart()
    {
        using var s = new Scene("Nb10");
        var hall = s.BuildHall(omitNav: (x, y) => !(x < 512 && y < 320 || x > 512 && y > 384));
        s.Focus(s.Chairs(hall, 1, 960, 960, 440)[0]);
        var mod = s.F.Plugin("Mod");
        mod.Solid(hall, new Vector3(200, 100, 0), new Vector3(16, 16, 16));
        var u = RoomsOwn(s, Cal.Shipped, mod).Use;
        var said = u.Outcome.AlsoWithheldBy.Select(w => w.Reason).Prepend(u.Outcome.Reason).Single(r => r?.Code == NotAssessedCode.NpcNavmeshMissing)!;
        Assert.Contains(" does not join up on the way to ", said.Sentence, StringComparison.Ordinal);
        Assert.DoesNotContain("no longer", said.Sentence, StringComparison.Ordinal);
    }

    /// <summary>The room's own wall stands across the navmesh with and without the mod: a sentence that it now does would claim a change.</summary>
    [Fact]
    public void A_wall_that_always_stood_across_the_navmesh_is_not_said_to_stand_there_now()
    {
        using var s = new Scene("Nb12");
        var hall = s.BuildHall();
        s.Focus(s.Chairs(hall, 1, 960, 960, 440)[0]);
        var wall = s.L(s.F.Master.Wall(hall, new Vector2(512, 0), new Vector2(512, Scene.HallY)), "wall");
        var mod = s.F.Plugin("Mod");
        mod.Solid(hall, new Vector3(200, 100, 0), new Vector3(16, 16, 16));
        var u = RoomsOwn(s, Cal.Shipped, mod).Use;
        var said = u.Outcome.AlsoWithheldBy.Select(w => w.Reason).Prepend(u.Outcome.Reason).First(r => r?.Parts.GetValueOrDefault("object")?.Contains(s.Name(wall), StringComparison.Ordinal) == true)!;
        Assert.Contains("stands across", said.Sentence, StringComparison.Ordinal);
        Assert.DoesNotContain(" now ", said.Sentence, StringComparison.Ordinal);
        Assert.DoesNotContain(" still there", said.Sentence, StringComparison.Ordinal);
    }

    /// <summary>The two pieces lie corner to corner over a floor that has a pit between them, so no floor leads from one to the other and no straight line crosses the pit.
    /// A crate stands beside what NPCs walk, on no way to the chair: what is said is that the navmesh does not lead there, and nothing of the crate.</summary>
    [Fact]
    public void A_crate_beside_the_walk_is_not_named_where_the_navmesh_does_not_lead_to_the_use()
    {
        using var s = new Scene("Nb8");
        var hall = s.BuildHall(pitX: (320, 640));
        s.Focus(s.Chairs(hall, 1, 960, 960, 440)[0]);
        var mod = s.F.Plugin("Mod");
        mod.Navmesh(hall, s.HallNavWithDoor((x, y) => !(x < 512 && y < 320 || x > 512 && y > 384)));
        var crate = s.L(mod.Solid(hall, new Vector3(200, 100, 0), new Vector3(64, 64, 100)), "crate");
        var grounds = new List<AccessNpcGround>();
        var o = NpcAccessCheck.Run(s.Input(Cal.Shipped, [s.F.Master, mod]), new NpcAccessOptions { GroundBuilt = grounds.Add })
            .Uses.Single(x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass)).Outcome;
        // what the check was given: the crate is what stops the walk at an edge, and the chair's piece is not joined to it with every solid gone
        var g = grounds.First(x => x.Scene.Refs.Any(r => r.Key == crate.Key));
        var walked = g.Reach(g.Near(new Vector3(100, 240, 0), 24, 64), AccessPass.Strict);
        var there = g.Near(new Vector3(960, 400, 0), 100, 64);
        Assert.Contains(g.Scene.Refs.Single(r => r.Key == crate.Key).Index, g.FrontierSolids(walked, AccessPass.Strict, null));
        Assert.NotEmpty(there);
        Assert.True(g.CutsOff(-1, walked, there));
        var said = o.AlsoWithheldBy.Select(w => w.Reason).Prepend(o.Reason!).ToList();
        Assert.Equal((NotAssessedCode.NpcNavmeshMissing, NotAssessedReason.WhyNoStraightWay), (o.Reason!.Code, o.Reason.Parts.GetValueOrDefault("why")));
        Assert.DoesNotContain(said, r => r.Parts.TryGetValue("object", out var named) && named.Contains(s.Name(crate), StringComparison.Ordinal));
    }

    [Fact]
    public void The_same_break_with_a_wall_across_the_floor_is_a_loss()
    {
        var (s, mod) = CornerToCorner("Nb2", walled: true);
        using var _s = s;
        Assert.Equal(AccessOutcomeKind.Lost, RoomsOwn(s, Cal.Test, mod).Use.Outcome.Kind);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_removed_link_and_a_straight_gap_say_the_calibrations_one_sentence(bool link)
    {
        var s = new Scene(link ? "Nb3" : "Nb4");
        using var _s = s;
        var hall = s.BuildHall();
        s.Focus(s.Chairs(hall, 1, 960, 960, 440)[0]);
        var mod = s.F.Plugin("Mod");
        mod.Navmesh(hall, link ? s.HallNavWithDoor().UnlinkAt(512, vertical: true) : s.HallNavWithDoor((x, _) => x is > 512 and < 576));
        var (u, lab) = RoomsOwn(s, Cal.Shipped, mod);
        Assert.Equal(link ? NotAssessedCode.RemovedLinkOnly : NotAssessedCode.NpcGapUnmeasured, u.Outcome.Reason?.Code);
        Assert.Equal(lab(link ? AccessBehaviours.NpcWalkingGroundUnlinkedEdges : AccessBehaviours.NpcWalkingGroundGap), u.Outcome.Reason!.StillOpen);
    }

    /// <summary>The lab's ends for ground that stops before a chair are distances to the chair's centre (150 u not used, 100 u used); the check
    /// measures to an entry, so it reads that distance as open and never compares it with those ends.</summary>
    [Theory]
    [InlineData(304)]
    [InlineData(368)]
    public void A_distance_to_an_entry_is_never_compared_with_the_labs_distance_to_a_chairs_centre(int navmeshEnds)
    {
        var s = new Scene("Nb5" + navmeshEnds);
        using var _s = s;
        var hall = s.BuildHall();
        s.Focus(s.Chairs(hall, 1, 960, 960, 440)[0]);
        var mod = s.F.Plugin("Mod");
        mod.Navmesh(hall, s.HallNavWithDoor((x, y) => x > 800 && y > navmeshEnds));
        var (u, _) = RoomsOwn(s, Cal.Shipped, mod);
        Assert.Equal((AccessOutcomeKind.NotAssessed, NotAssessedCode.EntryBandUnmeasured), (u.Outcome.Kind, u.Outcome.Reason?.Code));
        Assert.DoesNotContain("100", u.Outcome.Reason!.StillOpen, StringComparison.Ordinal);
    }
}
