using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Findings;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>A loss found in two positions of a door gives one warning, whichever position is judged first: a repair is listed where both found it, it joins or parts warnings by what it restores in both, and what either search left open is said.</summary>
public class AccessDoorPoseRepairTests
{
    static readonly RepairUnit Strip = Nav("000D01"), Crate = Ref("000B02", "BoxA.esp"), Barrel = Ref("000B03", "BoxB.esp");
    static readonly AccessUse Chair = Npc("000A01"), Bench = Npc("000A02");
    const string Hangs = "Which changes would open the way hangs on the door.";

    /// <summary>The chair as two positions found it, taken together in both orders and beside a bench that is lost in one way; and the saved warnings of each order.</summary>
    static ((AccessUseResult Use, AccessFindings Found, string Saved) There, (AccessUseResult Use, AccessFindings Found, string Saved) Back) Both(Rep[] one, Rep[] other, Func<AccessUseResult, AccessUseResult>? first = null, Func<AccessUseResult, AccessUseResult>? second = null)
    {
        var made = Npcs().Lost(Bench, new Rep([Strip], Restores: [Edge(1, 2)])).Lost(Chair, one).Lost(Chair, other).Build();
        var (a, b) = ((first ?? (u => u))(made.Uses[1]), (second ?? (u => u))(made.Uses[2]));
        (AccessUseResult, AccessFindings, string) Of(params AccessUseResult[] each)
        {
            var chair = NpcAccessRun.Shared(each, Hangs); var r = made with { Uses = [made.Uses[0], chair] };
            return (chair, AccessCauses.Findings([r]), AccessJson.Write(AccessJointWarningTests.Save(r, AccessWordsTests.Names).Join));
        }
        var (there, back) = (Of(a, b), Of(b, a));
        Assert.Equal(AccessJson.Write(there.Item1), AccessJson.Write(back.Item1)); Assert.Equal(Dump(there.Item2), Dump(back.Item2)); Assert.Equal(there.Item3, back.Item3);
        return (there, back);
    }

    /// <summary>One navmesh change opens the chair's way over the bench's edge in one position and over another edge in the other. What it restores is then not known of both, and the chair neither joins the bench by that edge nor is parted from it by the other.</summary>
    [Fact]
    public void A_repair_that_opens_another_edge_in_the_other_position_joins_and_parts_no_warning_by_its_edge()
    {
        AccessFindings Alone(AccessConnection at) => AccessCauses.Findings([Npcs().Lost(Bench, new Rep([Strip], Restores: [Edge(1, 2)])).Lost(Chair, new Rep([Strip], Restores: [at])).Build()]);
        Assert.Equal((1, 2), (Alone(Edge(1, 2)).Findings.Count, Alone(Edge(3, 4)).Findings.Count));
        var (r, _) = Both([new Rep([Strip], Restores: [Edge(1, 2)])], [new Rep([Strip], Restores: [Edge(3, 4)])]);
        Assert.Empty(Assert.Single(r.Use.Repairs).Restores);
        var w = Assert.Single(r.Found.Findings); Assert.Equal((FindingShape.RecordLevelCausesNotSeparated, 2, 0), (w.Shape, w.Impacts.Count, w.LostConnections.Count));
        // an edge both restore still joins the two, and one beside it that a single position restores says nothing
        var (same, _) = Both([new Rep([Strip], Restores: [Edge(1, 2)])], [new Rep([Strip], Restores: [Edge(3, 4), Edge(1, 2)])]);
        Assert.Equal([Edge(1, 2).Key], Assert.Single(same.Use.Repairs).Restores.Select(c => c.Key)); Assert.Equal([Edge(1, 2).Key], Assert.Single(same.Found.Findings).LostConnections.Select(c => c.Key));
    }

    /// <summary>The same repairs, or none, with searches that stopped at different limits: both limits stay.</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void What_either_search_left_open_stays_said(bool repaired)
    {
        NotAssessedReason Not(string change) => NotAssessedReason.Of(NotAssessedCode.NotImplemented, ("part", "that undoes " + change));
        Rep[] found = repaired ? [new Rep([Crate])] : [];
        var (r, _) = Both(found, found, u => u with { Search = new(false, 3, null, [Not("one")]) { LeftUntried = repaired ? "Left in one." : null, Candidates = [Crate] } },
                                        u => u with { Search = new(true, 4, null, []) { Candidates = [Crate, Barrel] } });
        var s = r.Use.Search!;
        Assert.Equal((false, 7, 1, 2, repaired ? "Left in one." : null), (s.Complete, s.Measurements, s.UntestedUndos.Count, s.Candidates.Count, s.LeftUntried));
        if (repaired) Assert.Equal("Left in one.", r.Found.Findings.SelectMany(f => f.Impacts).Single(i => i.Use == Chair).NotTried);
        var (two, _) = Both(found, found, u => u with { Search = new(false, 3, null, [Not("one")]) }, u => u with { Search = new(false, 4, null, [Not("other")]) });
        Assert.Equal(2, two.Use.Search!.UntestedUndos.Count);
    }

    /// <summary>A change that opens the way in one position alone is no repair, and the loss does not say that no change was found.</summary>
    [Fact]
    public void A_repair_of_one_position_alone_is_not_listed_and_the_loss_says_on_what_it_hangs()
    {
        var (r, _) = Both([new Rep([Crate], Needed: [Crate])], []);
        Assert.Equal((AccessOutcomeKind.Lost, 0, 0, false, Hangs), (r.Use.Outcome.Kind, r.Use.Repairs.Count, r.Use.Needed.Count, r.Use.Search!.Complete, r.Use.Search.LeftUntried));
        Assert.Contains(Hangs, AccessWords.Of(AccessWordsTests.Names, r.Found.Findings).Unattributed(r.Use).ToString(), StringComparison.Ordinal);
        // one found by both stays, with the change needed in both
        var (kept, _) = Both([new Rep([Crate], Needed: [Crate]), new Rep([Barrel])], [new Rep([Crate], Needed: [Crate])]);
        Assert.Equal([Crate.Identity], Assert.Single(kept.Use.Repairs).Units.Select(u => u.Identity)); Assert.Equal((0, Hangs), (kept.Use.Needed.Count, kept.Use.Search!.LeftUntried));
        var (needed, _) = Both([new Rep([Crate], Needed: [Crate])], [new Rep([Crate], Needed: [Crate])]);
        Assert.Equal((1, null), (needed.Use.Needed.Count, needed.Use.Search!.LeftUntried));
    }
}
