using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

public class NpcAccessNowTests
{
    [Fact]
    public void Every_reason_belongs_to_one_state_and_has_words()
    {
        foreach (var why in Enum.GetValues<NpcAccessReason>()) Assert.Null(new NpcAccessNow(NpcAccessNow.StateOf(why), why, NpcAccessWords.Of(why)).Problem());
    }

    [Fact]
    public void Only_a_sound_accessible_state_shows_the_way_clear()
    {
        var clear = new NpcAccessNow(NpcAccessState.Accessible, NpcAccessReason.Clear, "the way is clear");
        Assert.True(NpcAccessNow.ProvesClear(clear));
        Assert.False(NpcAccessNow.ProvesClear(null));
        Assert.False(NpcAccessNow.ProvesClear(clear with { Reason = NpcAccessReason.WayRound }));
        Assert.False(NpcAccessNow.ProvesClear(clear with { Words = "" }));
        Assert.False(NpcAccessNow.ProvesClear(clear with { Obstacle = new("000001:A.esp", "Wall", "A.esp", NpcContactWhy.Solid, true) }));
        foreach (var why in Enum.GetValues<NpcAccessReason>().Where(w => w != NpcAccessReason.Clear)) Assert.False(NpcAccessNow.ProvesClear(new(NpcAccessNow.StateOf(why), why, "x")));
    }

    [Fact]
    public void A_saved_state_reads_back_as_it_was()
    {
        var now = new NpcAccessNow(NpcAccessState.PotentiallyProblematic, NpcAccessReason.WayRound, "x") { Obstacle = new("000001:A.esp", "Wall", "A.esp", NpcContactWhy.Solid, false), From = NpcStartKind.Entrance, Where = [1, 2, 3] };
        string text = AccessJson.Write(now); var back = AccessJson.Read<NpcAccessNow>(text);
        Assert.Equal(text, AccessJson.Write(back)); Assert.Equal(now.Obstacle, back!.Obstacle); Assert.True(back.Warns);
    }
}
