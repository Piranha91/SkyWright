using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Plan 13.90, the three rulings on the head-room claim. (1) The claim is made at the lowest solid over the body's width along the
// crossing, whatever the object's shape, and says so: a body that clears a flat slab at a height clears any shape everywhere at
// or above it, so a shape that is not flat needs no rule of its own. (2) The claim is for an NPC at a walk, its words say so,
// and nothing is said for an NPC that runs there. (3) A use no NPC is tied to in the records read has a reason of its own.

public class AccessHeadRoomRulingsTests
{
    /// <summary>The hall with the guest by its west door and the chair by its east wall; a selected plugin lays a beam across
    /// the whole hall at x 584..616 whose underside is ridged across the way: <paramref name="low"/> units over the floor at every
    /// y that is a multiple of 16 (between the raster's sample rows) and <paramref name="high"/> on the sample rows (y = 8 + 16
    /// k), so a walk along any sample row passes under the high ridge on its centre line while the low furrows lie within its
    /// width. <paramref name="hook"/> changes the uses' inputs; <paramref name="named"/> picks the guest's task or the room's
    /// own use.</summary>
    static (string Line, string? Sentence) Ridged(string prefix, float low, float high, bool named = true, Func<AccessCandidateUse, AccessCandidateUse>? hook = null,
                                                     AccessCalibration? cal = null, bool heightUnread = false)
    {
        var s = new Scene(prefix);
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var (npc, packs) = s.F.Npc("Guest", chair);
        s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
        s.L(packs[0], "guest task");
        if (heightUnread) s.HeightFactors[npc] = null;
        if (hook is not null) s.UseHook = hook;
        var bar = s.F.Plugin("Bar");
        var tris = new List<FixtureTriangle>();
        for (float y = 0; y < 512; y += 16)
        {
            Vector3 a0 = new(584, y, low), b0 = new(616, y, low), a1 = new(584, y + 8, high), b1 = new(616, y + 8, high), a2 = new(584, y + 16, low), b2 = new(616, y + 16, low);
            tris.Add(new(a0, b0, b1, AccessFixture.Static)); tris.Add(new(a0, b1, a1, AccessFixture.Static));
            tris.Add(new(a1, b1, b2, AccessFixture.Static)); tris.Add(new(a1, b2, a2, AccessFixture.Static));
        }
        s.L(bar.Place(hall, s.F.StaticOf("RidgedBeam", new FixtureMesh([], []) { Triangles = tris }), Vector3.Zero), "beam");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, bar]) with { Calibration = cal ?? HeadRoom.Given() });
        var u = r.Uses.Single(x => s.InFocus(x.Use.Target) && (x.Use.OriginOrPackage is not null) == named);
        return (AccessHeadRoomTests.Line(s, u), u.Outcome.Reason is { } why ? s.Sub(System.Text.RegularExpressions.Regex.Replace(why.Sentence, @"[^\s(]+ \(([0-9A-Fa-f]{6}:[^)]+)\)", "$1")) : null);
    }

    [Fact]
    public void A_ridged_underside_is_judged_at_its_lowest_point_over_the_NPCs_width_not_on_its_centre_line()
    {
        // Row (test): strict 136, generous 128. Furrows at 130 and ridges at 150: every centre line a walk can follow lies under a
        // ridge (150, above the strict end) and the furrows within the body's width are at 130, under it: not credited, and the
        // reason gives the lowest point, 130. Furrows at 140 and ridges at 160: the lowest point is above the strict end, so the
        // guest walks under it.
        Assert.Equal("NotAssessed at WalkingGroundAtUsePoint: NpcHeadRoomUnmeasured actor=guest height=130 mod=Ru1Bar.esp object=beam target=chair01",
                     Ridged("Ru1", 130, 150).Line);
        Assert.Equal("Accessible at Completion", Ridged("Ru2", 140, 160).Line);
    }
}
