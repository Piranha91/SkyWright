using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Plan 13.70 (3), (4) and 13.71 (4): a use's input lists the NPCs the records tie to it (placed in the room, or named for it),
// each with its race's height, its own height and its placed scale apart, and counts the creatures and mannequins not judged;
// the result says how many NPCs its verdict speaks for. Visitors who come through a door and whom no record names are never
// claimed. The reader lane fills the list; these fixtures fill it by hand (FixtureArmView).

public class AccessSpeaksForTests
{
    [Fact]
    public void A_verdict_says_how_many_NPCs_it_speaks_for_and_what_it_did_not_judge()
    {
        // The hall with a chair, a guest whose task is the chair and another NPC placed in the hall; the hall's door brings in
        // visitors nobody names. The room's own use speaks for the two NPCs placed there (not the visitors), the guest's task for
        // the guest alone; the creatures and mannequins the input counts are carried to the result.
        var s = new Scene("Sf1");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var (npc, packs) = s.F.Npc("Guest", chair);
        s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
        s.L(packs[0], "guest task");
        var (other, _) = s.F.Npc("Other");
        s.L(s.F.Master.Actor(hall, other, new Vector3(300, 320, 0)), "other");
        s.UseHook = u => u with { CreaturesNotJudged = 3, MannequinsNotJudged = 1 };
        var rug = s.F.Plugin("Rug");
        s.L(rug.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, rug]));
        var uses = r.Uses.Where(x => s.InFocus(x.Use.Target)).ToList();
        var room = uses.Single(x => x.Use.OriginOrPackage is null);
        var named = uses.Single(x => x.Use.OriginOrPackage is not null);
        Assert.Equal(((int?)2, 3, 1), (room.SpeaksFor, room.CreaturesNotJudged, room.MannequinsNotJudged));
        Assert.Equal(((int?)1, 3, 1), (named.SpeaksFor, named.CreaturesNotJudged, named.MannequinsNotJudged));
    }

    [Fact]
    public void A_use_no_record_ties_to_an_NPC_says_what_is_not_known_and_why() =>
        Assert.Equal("No NPC is tied to the chair in the records read. Whether any NPC comes to the chair is not known, because no record of this load order says who does.",
                     AccessSentences.NoNpcTied("the chair").Text);

    [Fact]
    public void A_use_with_no_actor_list_speaks_for_no_counted_NPCs()
    {
        // The reader gave no list (null): the result does not claim a count.
        var s = new Scene("Sf2");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var (npc, _) = s.F.Npc("Guest");
        s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
        s.UseHook = u => u with { Actors = null };
        var rug = s.F.Plugin("Rug");
        s.L(rug.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, rug]));
        Assert.Null(r.Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.OriginOrPackage is null).SpeaksFor);
    }
}
