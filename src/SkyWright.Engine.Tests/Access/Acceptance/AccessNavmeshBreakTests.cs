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
