using System.Numerics;
using HarnessShared;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>Uses whose walk ends where no step of the check had a reason to give: a named NPC stopped in a room before the target's, and a load door nobody starts away from. Each keeps the reason that was
/// measured, and a walk from another room says the last room the NPC gets to.</summary>
public class AccessWalkEndsTests
{
    /// <summary>The guest starts in the cellar and its package names the hall's chair; a mod's two blocks before the cellar's door leave an opening of <paramref name="opening"/> units (null: no blocks).</summary>
    static (Scene S, AccessUseResult Use, FixtureRoom Cellar, FixtureRef Guest) Cellar(string prefix, float? opening)
    {
        var s = new Scene(prefix); var m = s.F.Master;
        var hall = s.BuildHall(); var cellar = s.L(s.F.Room("Cellar"));
        m.Floor(cellar, 0, 0, 512, 512);
        var (_, door) = m.LoadDoors(hall, new Vector3(1016, 128, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(960, 128, 0), cellar, new Vector3(256, 8, 0), Scene.FacingYaw(new Vector2(0, 1)), new Vector3(256, 64, 0));
        m.Navmesh(cellar, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(256, 32), door.Key));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        var (npc, _) = s.F.Npc("Guest", chair);
        var guest = s.L(m.Actor(cellar, npc, new Vector3(256, 400, 0)), "guest");
        var mod = s.F.Plugin("Block");
        if (opening is { } gap)
            foreach (int side in new[] { -1, 1 })
                s.L(mod.Solid(cellar, new Vector3(256 + side * (gap / 2 + 150), 200, 0), new Vector3(300, 16, 256)), side < 0 ? "left" : "right");
        else s.L(mod.Solid(cellar, new Vector3(40, 480, 0), new Vector3(16, 16, 16)), "crate");
        var u = NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod])).Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.ActorOrClass == guest.Key.ToString());
        return (s, u, cellar, guest);
    }

    static string Said(AccessOutcome o) => $"{o.Kind} at {o.Step}{(o.Reason is { } r ? " " + r.Code : "")}";

    /// <summary>The control and the premises: open without the blocks; out of reach with no opening between them.</summary>
    [Fact]
    public void A_named_npc_from_another_room_gets_there_without_the_blocks_and_not_past_closed_ones()
    {
        var (s, open, _, _) = Cellar("Wea", null); using (s) Assert.Equal("Accessible at Completion", Said(open.Outcome));
        var (t, shut, _, _) = Cellar("Web", 0); using (t) Assert.Equal("Lost at Start", Said(shut.Outcome with { Reason = null }));
    }

    [Fact]
    public void A_named_npc_stopped_in_an_earlier_room_keeps_its_reason_and_says_how_far_it_gets()
    {
        // 40 units: the narrower body gets through and the wider one does not
        var (s, u, cellar, guest) = Cellar("Wec", 40); using var _ = s;
        Assert.Equal((AccessOutcomeKind.NotAssessed, AccessStep.Start), (u.Outcome.Kind, u.Outcome.Step));
        var why = u.Outcome.Reason!;
        Assert.NotEqual("NotImplemented", why.Code.ToString());
        Assert.Matches(System.Text.RegularExpressions.Regex.Escape(guest.Key.ToString()) + @"\)? gets as far as ", why.Sentence);
        Assert.Equal(why.Sentence, NotAssessedReason.FromSaved(why.Code.ToString(), why.Parts).Sentence);
        Assert.Null(AccessWording.Problem(why.Words));
    }

    /// <summary>The step a version lacks is an internal state. It is in no field of the use: not its outcome, not a comparison with an earlier setup, not the counts of the report's page.</summary>
    [Theory]
    [InlineData("stopped in an earlier room", "outcome")] [InlineData("stopped in an earlier room", "comparisons")] [InlineData("stopped in an earlier room", "report counts")]
    [InlineData("nobody at the door", "outcome")] [InlineData("nobody at the door", "comparisons")] [InlineData("nobody at the door", "report counts")]
    public void No_field_of_a_use_carries_the_internal_state(string how, string field)
    {
        Scene s; AccessUseResult u;
        if (how == "nobody at the door") (s, u) = Lift("Wee" + field[0]); else (s, u, _, _) = Cellar("Wef" + field[0], 40);
        using var _s = s; Assert.Equal(AccessOutcomeKind.NotAssessed, u.Outcome.Kind);
        IReadOnlyList<NotAssessedReason> said = field switch
        {
            "outcome" => [u.Outcome.Reason!, .. u.Outcome.AlsoWithheldBy.Select(x => x.Reason)],
            "comparisons" => [.. u.Comparisons.Select(c => c.Open).OfType<NotAssessedReason>()],
            _ => [],
        };
        if (field == "report counts") { var codes = AccessReasons.Counts([u]).Select(c => c.Code).ToList(); Assert.NotEmpty(codes); Assert.DoesNotContain(NotAssessedCode.NotImplemented, codes); return; }
        Assert.NotEmpty(said); Assert.All(said, r => { Assert.True(NotAssessedReason.IsVisible(r.Code), r.Sentence); Assert.DoesNotContain("This version of SkyWright", r.Sentence, StringComparison.Ordinal); });
    }

    /// <summary>A load door to a place no plugin holds, in a room with nobody in it and no way into it: nobody is there to go through it.</summary>
    [Fact]
    public void A_load_door_in_a_room_nobody_is_in_says_that_nobody_is()
    {
        var (s, u) = Lift("Wed"); using var _ = s; Assert.Equal("NotAssessed at Start NpcNoStart", Said(u.Outcome));
    }

    static (Scene S, AccessUseResult Use) Lift(string prefix)
    {
        var s = new Scene(prefix); var m = s.F.Master;
        var room = s.BuildHall(outsideDoor: false); var door = s.L(m.LoadDoorNowhere(room, new Vector3(1016, 128, 0), Scene.FacingYaw(new Vector2(-1, 0))), "lift door"); s.Focus(door);
        var mod = s.F.Plugin("Mod"); s.L(mod.Solid(room, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        return (s, NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod])).Uses.Single(x => s.InFocus(x.Use.Target)));
    }
}
