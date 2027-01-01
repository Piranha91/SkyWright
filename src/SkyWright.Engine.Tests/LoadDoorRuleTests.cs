using Xunit;

namespace SkyWright.Engine.Tests;

/// <summary>Who set a value several plugins carry (LoadDoorRule.Author), and the two decisions about a load door.
/// Plugins: 0 the rooms, 1 SdA (the door's mod), 2 SdB (the other mod), 3 a third mod or a patch, 4 a patch.</summary>
public sealed class LoadDoorRuleTests
{
    static int? By(string values, Dictionary<int, int[]>? masters = null, int[]? settled = null, int unread = -1) =>
        LoadDoorRule.Author(values.Select((v, i) => (v, i)).Where(x => x.v != '.').Select(x => new DoorVersion<char>(x.i, x.v, x.i != unread)).ToList(),
                            (p, e) => e == 0 || (masters?.GetValueOrDefault(p)?.Contains(e) ?? false), p => (settled ?? [0]).Contains(p));

    [Theory]
    [InlineData("a", 0)]
    [InlineData("a.b", 2)]          // SdB's change wins
    [InlineData("a.bb", 2)]         // a plugin that is not made with SdB repeats it
    [InlineData("aab", 2)]
    [InlineData("aba", 2)]          // going back to the rooms' own value is the later plugin's doing
    public void The_last_change_wins_and_repeats_of_it_do_not(string values, int by) => Assert.Equal(by, By(values));

    [Fact]
    public void A_patch_that_restores_its_master_past_a_third_mod_is_not_the_author()
    {
        Assert.Equal(2, By("a.bcb", new() { [4] = [2] }));
        Assert.Equal(4, By("a.bcb"));                                   // not made with SdB: its own change, which happens to match
        Assert.Equal(4, By("a.bcb", new() { [4] = [2, 3] }));           // made with the third mod too: it went back on purpose
        Assert.Equal(4, By("a.bcb", new() { [4] = [2] }, settled: [0, 2]));
    }

    [Fact]
    public void A_version_that_cannot_be_read_leaves_the_author_unknown()
    {
        Assert.Null(By("abb", unread: 1));
        Assert.Null(By("ab", unread: 1));
        Assert.Equal(2, By("aabb", new() { [2] = [1] }, unread: 0));    // older than what SdB was made with: not needed
    }

    [Theory]
    [InlineData(true, true, false, false, DoorState.NoRow, LoadDoorRule.LeadsBack)]
    [InlineData(false, false, false, false, DoorState.NoRow, LoadDoorRule.OneWayAlone)]
    [InlineData(true, false, true, false, DoorState.NoRow, LoadDoorRule.ShippedTogether)]
    [InlineData(true, false, false, true, DoorState.NoRow, LoadDoorRule.AuthorHadIt)]
    [InlineData(true, false, false, false, DoorState.Reported, "the far door leads nowhere")]
    public void Return_link(bool own, bool now, bool shipped, bool had, DoorState state, string reason)
        => Assert.Equal(new DoorVerdict(state, reason), LoadDoorRule.DecidePair(new(own, now, "leads nowhere", shipped, had)));

    static ArrivalFacts Moved(double by) => new(false, true, by, 50, 320.25, true, false);

    [Fact]
    public void Arrival_point()
    {
        var left = LoadDoorRule.DecideArrival(Moved(64.1));
        Assert.Equal(DoorState.Reported, left.State);
        Assert.Equal(50, LoadDoorRule.DistanceBefore(left.Reason));
        Assert.Equal(LoadDoorRule.ArrivalFits, LoadDoorRule.DecideArrival(Moved(64)).Reason);
        Assert.Equal(LoadDoorRule.OneMod, LoadDoorRule.DecideArrival(Moved(500) with { TwoMods = false }).Reason);
        Assert.Equal(LoadDoorRule.ArrivalAuthorHad, LoadDoorRule.DecideArrival(Moved(500) with { AuthorHad = true }).Reason);
        Assert.Equal(new(DoorState.NotJudged, LoadDoorRule.OtherArea), LoadDoorRule.DecideArrival(Moved(0) with { SameArea = false }));
        Assert.Equal(LoadDoorRule.FarRemoved, LoadDoorRule.DecideArrival(Moved(500) with { FarRemoved = true }).Reason);
        Assert.Null(LoadDoorRule.DistanceBefore(LoadDoorRule.ArrivalFits));
        Assert.Null(LoadDoorRule.DistanceBefore(null));
    }
}
