using HarnessShared;
using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Findings;
using Workbench;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace WorkbenchTests;

/// <summary>Broken links from two triangles of the landing's navmesh to one triangle of the hall's: the navmesh check gives both
/// one row identity. A link counts as the load order's own only when that same link is broken without the selected mods.</summary>
public sealed class AccessSharedLinkTests
{
    const string Landing = "000D02:Strip.esp", Hall = "000D01:Strip.esp", Nav = "geometry.navmesh-ownership";
    static readonly string Shared = ConflictIo.RowIdentity("EDGE-NOMATCH", Landing, Hall, "", 250);

    /// <summary>The landing's broken link from triangle <paramref name="from"/> (null: saved without it) to the hall's 250.</summary>
    static Conflict Link(int? from, string a = FindingsBundle.Sel) => new("EDGE-NOMATCH", a, FindingsBundle.Other, $"the landing's triangle {from?.ToString() ?? "(not said)"} links to nothing in the hall",
        [new ConflictRecord(Landing, "navmesh", null, PhysicalState.Holds, Triangle: from)], [new ConflictRecord(Hall, "navmesh", null, Triangle: 250)]);

    static OtherCheckRow Row(int from) => new(Nav, Shared, AccessConnections.NavmeshLink(Landing, Hall, 250, from), Landing) { LinkedNavmesh = Hall, Title = $"The landing's link from triangle {from} is broken" };

    /// <summary>The NPC check's result: the broken link from triangle <paramref name="blocks"/> blocks the chair, or nothing does.</summary>
    static AccessCheckFile Npc(int? blocks)
    {
        var r = new ResultBuilder(AccessCheckKind.NpcAccess, AccessSaved.Config());
        r = blocks is { } from ? r.Lost(ResultBuilder.Npc("000A01"), new Rep([ResultBuilder.Nav("000D02")], Restores: [AccessConnections.NavmeshLink(Landing, Hall, 250, from)]))
                               : r.Accessible(ResultBuilder.Npc("000A01"));
        return AccessSaved.File(AccessCheckKind.NpcAccess, r.Build());
    }
    static AccessCheckFile NoPlayer => AccessSaved.NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped);

    /// <summary>The scan saved, and its results opened again.</summary>
    static BundleConflicts Reopened(Conflict[] before, Conflict[] after, AccessJoinSaved joined, AccessRecheckSaved? recheck = null)
    {
        using var f = AccessSaved.Bundle(AccessJoinFile.Write(joined), playerRan: false, variant: "clean");
        f.Navmesh("baseline", before); f.Navmesh("candidate-01", after);
        if (recheck is not null) File.WriteAllText(Path.Combine(f.Dir, AccessRows.RecheckRel), AccessJoinFile.WriteRecheck(recheck));
        return AccessSaved.Open(f).In(ReportMode.LoadOrder);
    }

    static AccessJoinSaved Join(int? blocks, params OtherCheckRow[] rows) => AccessJoinStep.Make(Npc(blocks), NoPlayer, rows);
    static ClashTally Tally(BundleConflicts b) => Launcher.ClashCounts(b.Checks, null, b.Access, b.Findings);
    static T[] Turned<T>(bool turned, params T[] rows) => turned ? rows.Reverse().ToArray() : rows;

    [Theory, InlineData(false), InlineData(true)]
    public void A_new_break_beside_an_old_one_of_the_same_identity_is_one_new_warning_and_the_old_one_stays_apart(bool turned)
    {
        var b = Reopened([Link(5, FindingsBundle.Other)], Turned(turned, Link(5), Link(6)), Join(6, Turned(turned, Row(5), Row(6))));
        var six = Assert.Single(b.Findings, f => f.CheckId == Nav);
        Assert.Equal((true, "the landing's triangle 6 links to nothing in the hall"), (six.NewOnArm, six.Summary));
        Assert.Equal(1, b.FindingsBefore);
        // the chair's warning is listed with its explanation, under the row of 6, and the clash counts once
        var chair = Assert.Single(b.Access!.All);
        Assert.Equal((Shared, "The landing's link from triangle 6 is broken"), (chair.HostedBy, chair.HostTitle));
        Assert.Contains(chair.Words!.Repair, AccessLines.Of(b.Access, new HashSet<string>()).Select(l => l.Text));
        Assert.Equal(1, Tally(b).Total);
        // a decision made on the old break is not one on the new break
        Assert.NotEqual(("finding|" + Shared).ToLowerInvariant(), Decisions.FindingKey(six));
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Two_new_breaks_of_one_identity_are_two(bool turned)
    {
        var b = Reopened([], Turned(turned, Link(5), Link(6)), Join(6, Turned(turned, Row(5), Row(6))));
        Assert.Equal((2, 0), (b.Findings.Count(f => f.CheckId == Nav), b.FindingsBefore));
        Assert.Equal(2, b.Findings.Select(Decisions.FindingKey).Distinct().Count());
        Assert.Equal(2, b.Findings.Select(f => f.Summary).Distinct().Count());
        Assert.Equal(2, Tally(b).Total);
    }

    [Fact]
    public void The_same_break_unchanged_is_none()
    {
        var b = Reopened([Link(5, FindingsBundle.Other)], [Link(5)], Join(null, Row(5)));
        Assert.DoesNotContain(b.Findings, f => f.CheckId == Nav);
        Assert.Equal((1, 0), (b.FindingsBefore, Tally(b).Total));
    }

    [Theory, InlineData(null, 6), InlineData(5, null), InlineData(null, null)]
    public void A_row_saved_without_the_triangle_it_starts_from_never_proves_the_break_is_an_old_one(int? before, int? after)
    {
        var b = Reopened([Link(before, FindingsBundle.Other)], [Link(after)], Join(null));
        var f = Assert.Single(b.Findings, x => x.CheckId == Nav);
        Assert.Null(f.NewOnArm);
        Assert.Contains("triangle", FindingWords.Line(new RankedFinding(1, f, true, "", 0), manual: true).Split("   (")[1]);
        Assert.Equal((0, 1), (b.FindingsBefore, Tally(b).Total));
    }

    [Fact]
    public void A_warning_under_another_checks_row_that_is_not_counted_counts_itself()
    {
        // only the break that was there before is reported, and the chair's warning was put under it: nothing else would count it
        var b = Reopened([Link(5, FindingsBundle.Other)], [Link(5)], Join(5, Row(5)));
        Assert.Equal(Shared, Assert.Single(b.Access!.All).HostedBy);
        Assert.Equal((1, 0), (Tally(b).Total, Tally(b).HostedAccess));
    }

    [Fact]
    public void Undoing_the_new_break_alone_clears_the_chair_while_the_old_break_stays()
    {
        var first = Join(6, Row(5), Row(6));
        Assert.Equal(1, Tally(Reopened([Link(5, FindingsBundle.Other)], [Link(5), Link(6)], first)).Total);
        var recheck = AccessJoinStep.Recheck(AccessJoinFile.Write(first), Npc(null), NoPlayer).Saved!;
        var b = Reopened([Link(5, FindingsBundle.Other)], [Link(5)], Join(null, Row(5)), recheck);
        Assert.Equal((0, 1), (Tally(b).Total, b.FindingsBefore));
        Assert.Empty(b.Access!.All);
        Assert.Contains("measured clear for 1 NPC interaction", b.Access.Words!.KeepAccess);
        Assert.True(Assert.Single(b.Access.Recheck!.Warnings).Cleared);
    }
}
