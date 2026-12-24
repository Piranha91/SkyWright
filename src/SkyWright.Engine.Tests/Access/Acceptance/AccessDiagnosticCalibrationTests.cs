using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>The diagnostic calibration (fixtures/access-calibration/test-diagnostic-solids.json): both bodies meet solids, for an NPC
/// of any height, so the check's two paths can be compared and timed where both really test them. The shipped file holds the head
/// room of a body the lab did not measure open, and stays so.</summary>
public class AccessDiagnosticCalibrationTests
{
    [Theory]
    [InlineData(1f, AccessNpcBodyKind.Adult)]
    [InlineData(1.15f, AccessNpcBodyKind.Adult)]
    [InlineData(0.7f, AccessNpcBodyKind.Child)]
    public void Both_bodies_meet_a_wall_and_a_low_beam_whatever_the_NPCs_height(float own, AccessNpcBodyKind kind)
    {
        foreach (var (what, wall) in new[] { ("a", true), ("b", false) })
        {
            var s = new Scene($"Dc{what}{(int)(own * 100)}");
            using var _s = s;
            var hall = s.BuildHall();
            var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
            s.Focus(chair);
            var (npc, _) = AccessSavedMovesTests.Guest(s, hall, "Guest", new Vector3(200, 256, 0), chair);
            s.Bodies[npc] = (1.03f, own, kind);
            var mod = s.F.Plugin("Mod");
            if (wall) s.L(mod.Wall(hall, new Vector2(600, 0), new Vector2(600, 512)), "wall");
            else s.L(mod.Solid(hall, new Vector3(600, 256, 100), new Vector3(32, 512, 16)), "beam");
            var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod], testFile: "test-diagnostic-solids.json"));
            Assert.StartsWith("Lost at WalkingGroundAtUsePoint", AccessHeadRoomTests.Line(s, r.Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.OriginOrPackage is not null)));
        }
    }

    [Fact]
    public void The_shipped_file_keeps_the_head_room_of_an_unmeasured_body_open()
    {
        var shipped = AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath);
        var tall = new AccessUseActor(default, "tall", 1.03f, 1.15f, 1f, AccessActorTie.Named);
        Assert.Equal(NotAssessedCode.NpcHeadRoomUnmeasured, AccessNpcBody.HeadRoomSpeaksFor(shipped, [tall]).Code);
    }
}
