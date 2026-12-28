using System.Numerics;
using HarnessShared;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>By which rule the object of a head-room reason was chosen is saved with the reason, for a reader of the file; no sentence prints it.</summary>
public class AccessHeadRoomChoiceTests
{
    static IEnumerable<NotAssessedReason> HeadRoom(AccessOutcome o) => o.AlsoWithheldBy.Select(w => w.Reason).Prepend(o.Reason!).Where(r => r.Code == NotAssessedCode.NpcHeadRoomUnmeasured);

    /// <summary>What a saved file holds of the reason, read by name.</summary>
    static string? Saved(NotAssessedReason r) => AccessJson.Read<NotAssessedReason>(AccessJson.Write(r)).Parts.GetValueOrDefault("chosen");

    /// <summary>A hall whose only way goes under a beam at 130 u; two ways, one under that beam and then past a box that leaves 46 u; the same without the beam, a slab hanging over a dead end.</summary>
    [Theory]
    [InlineData("one way", "OnlyHeadRoom")] [InlineData("beam and box", "LeadsOn")] [InlineData("box and dead end", "NoRouteShown")]
    public void The_rule_that_chose_the_object_is_saved_with_its_height(string scene, string want)
    {
        Scene s; FixturePlugin bar;
        if (scene == "one way")
        {
            s = new Scene("Hca"); var hall = s.BuildHall(); s.Focus(s.Chairs(hall, 1, 960, 960, 440)[0]);
            var (npc, _) = s.F.Npc("Guest"); AccessHeadRoomSeriesTests.Dress(s.F.Master, npc, AccessHeadRoomSeriesTests.Body("Nord woman")); s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
            bar = s.F.Plugin("Bar"); s.L(bar.Solid(hall, new Vector3(600, 256, 130), new Vector3(32, 512, 16)), "beam");
        }
        else
        {
            (s, var hall, bar, _) = AccessHeadRoomSeriesTests.TwoWays(scene == "beam and box" ? "Hcb" : "Hcc", beam: scene == "beam and box");
            s.L(bar.Solid(hall, new Vector3(264, 408, 129), new Vector3(64, 64, 16)), "slab");
        }
        using var _s = s;
        var o = AccessHeadRoomSeriesTests.Judged(s, bar, AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath), "Nord woman").Outcome;
        var r = HeadRoom(o).ToList(); Assert.True(r.Count == 1, string.Join(" | ", o.AlsoWithheldBy.Select(w => w.Reason).Prepend(o.Reason!)));
        Assert.Equal(want, Saved(r[0]));
        Assert.DoesNotContain(want, r[0].Sentence, StringComparison.Ordinal);
    }

    /// <summary>The seat's sides known, the way on from the start is shown; not known, it is not.</summary>
    [Theory]
    [InlineData(true, "StartOnWay")] [InlineData(false, "AtStart")]
    public void An_object_over_the_place_an_NPC_starts_at_is_saved_with_whether_the_way_on_is_shown(bool sides, string want)
    {
        using var s = new Scene("Hcd" + sides);
        var (room, _) = RealShapes.Room(s, oneMesh: true);
        var chair = s.L(s.F.Master.Place(room, sides ? s.F.Chair() : s.F.Chair("Seat", []), new Vector3(296, 200, 0), MathF.PI), "chair01"); s.Focus(chair);
        s.L(s.F.Master.Actor(room, s.F.Npc("Guest", chair).Npc, new Vector3(96, 72, 0)), "guest");
        var rug = s.F.Plugin("Rug"); s.L(rug.Solid(room, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        var u = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, rug])).Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.OriginOrPackage is not null);
        Assert.Equal(want, Saved(HeadRoom(u.Outcome).First()));
    }

    [Fact]
    public void Two_heights_that_differ_only_in_the_rule_are_one_reason_and_a_file_without_the_rule_says_none()
    {
        static NotAssessedReason Read(string chosen) => AccessJson.Read<NotAssessedReason>(
            "{\"code\":\"NpcHeadRoomUnmeasured\",\"parts\":{\"actor\":\"Guest (000803:A.esp)\",\"height\":\"129.6\",\"mod\":\"B.esp\",\"object\":\"Beam (000801:B.esp)\",\"target\":\"Chair (000802:A.esp)\"" + chosen + "}}");
        var (a, b, old) = (Read(",\"chosen\":\"OnlyHeadRoom\""), Read(",\"chosen\":\"LastStretch\""), Read(""));
        Assert.Equal("LastStretch", Saved(b)); Assert.Null(Saved(old));
        Assert.Equal(a, b); Assert.Equal(a.GetHashCode(), b.GetHashCode()); Assert.Equal(a.Sentence, b.Sentence); Assert.NotEqual(a, old);
        // counted or looked up, they are one as well
        Assert.Single(new HashSet<NotAssessedReason> { a, b }); Assert.Equal(1, new Dictionary<NotAssessedReason, int> { [a] = 1 }[b]);
    }
}
