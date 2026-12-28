using SkyWright.Engine;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>The navmesh check's broken links with the selected mods against those without them, on hand-built rows: which are new,
/// and which of them a warning of the access checks can be counted under. Every view is read back from the saved file.</summary>
public class AccessRowComparisonTests
{
    const string Landing = "000D02:Strip.esp", HallMesh = "000D01:Strip.esp", Title = "Broken link of the landing";
    static readonly RepairUnit Hall = Nav("000D01");
    static AccessConnection Link(int? from) => AccessConnections.NavmeshLink(Landing, HallMesh, 250, from);

    // the navmesh check's identity leaves out the triangle the link starts from
    static OtherCheckRow Broken(int? from, bool lead = false, bool noTarget = false) =>
        new("geometry.navmesh-ownership", noTarget ? "edge-idx|landing|hall" : "edge-idx|landing|hall|250", noTarget ? null : Link(from), Landing) { LinkedNavmesh = HallMesh, Title = Title, IsLead = lead };

    static ResultBuilder Blocked(params int[] from) =>
        from.Aggregate(Npcs().Accessible(Npc("000A99")), (b, f) => b.Lost(Npc($"000A0{f}"), new Rep([Hall], Restores: [Link(f)])));

    static AccessJoinSaved Saved(ResultBuilder npc, OtherCheckRow[]? before, OtherCheckRow[] now, string? whyNone = null)
    {
        AccessCheckFile file = new(AccessCheckKind.NpcAccess, AccessProgramState.Ran, AccessArms.Combined, "inputs-1") { ResultText = AccessJson.Write(npc.Build()) };
        AccessCheckFile none = new(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, "", "") { Why = "The player check was not planned in this run." };
        string Text(OtherCheckRow[]? a, OtherCheckRow[] b) => AccessJoinFile.Write(AccessJoinStep.Make(file, none, AccessRowComparison.Of(b, a, whyNone), AccessWordsTests.Names));
        string text = Text(before, now);
        Assert.Equal(text, Text(before?.Reverse().ToArray(), now.Reverse().ToArray()));
        var saved = AccessJoinFile.Read(text).Saved!;
        Assert.Equal(text, AccessJoinFile.Write(saved));
        Assert.Null(AccessJoinFile.TotalsDisagreement(saved));
        return saved;
    }

    // the breaks by the triangle they start from, then the access warnings: own, and hosted by which break
    static string Says(AccessJoinSaved s)
    {
        var c = AccessCounting.Of(s.Join)!;
        return $"{AccessRowComparison.New(s.ComparedRows)} new: " + string.Join(", ", s.ComparedRows.Select(r => $"{r.Connection?.Transition.From ?? "none"} {r.Standing}"))
             + $" | {c.Warnings} own {c.HostedElsewhere} hosted" + string.Concat(s.Join.Warnings.Where(w => w.HostedBy != null).Select(w => $" by {w.HostConnection?.Transition.From}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Two_breaks_that_only_the_selected_mods_have_are_two_new_ones()
    {
        var s = Saved(Blocked(5, 6), [], [Broken(5), Broken(6)]);
        Assert.Equal("2 new: 5 New, 6 New | 0 own 2 hosted by 5 by 6", Says(s));
        Assert.All(s.ComparedRows, r => Assert.Equal("This break is new with the selected mods, because your load order without them has no such broken link.", r.Why));
    }

    [Fact]
    public void A_break_both_load_orders_have_is_not_new()
    {
        var s = Saved(Blocked(), [Broken(5)], [Broken(5)]);
        Assert.Equal("0 new: 5 AlreadyThere | 0 own 0 hosted", Says(s));
        Assert.Equal("This break is not new with the selected mods, because the same link is broken in your load order without them too.", s.ComparedRows[0].Why);
    }

    [Fact]
    public void A_break_beside_an_older_one_to_the_same_triangle_is_exactly_one_new_one()
    {
        var s = Saved(Blocked(6), [Broken(5)], [Broken(5), Broken(6)]);
        Assert.Equal("1 new: 5 AlreadyThere, 6 New | 0 own 1 hosted by 6", Says(s));
        Assert.Equal("This break is new with the selected mods, because your load order without them has no such broken link.", s.ComparedRows[1].Why);
        Assert.Equal([$"Counted under another check's warning about the same broken connection: {Title}."], Assert.Single(s.Join.Warnings).Words!.Notes);
    }

    [Fact]
    public void A_break_that_cannot_be_told_from_an_older_one_hosts_nothing_and_says_why()
    {
        void Open(OtherCheckRow[]? before, OtherCheckRow now, string from, string why)
        {
            var s = Saved(Blocked(6), before, [now], AccessRowComparison.NoBaseline);
            Assert.Equal($"0 new: {from} CannotTell | 1 own 0 hosted", Says(s));
            Assert.Equal($"Whether this break is new with the selected mods cannot be told, because {why}.", s.ComparedRows[0].Why);
            Assert.Equal([$"Whether this is the same problem as another check's warning ({Title}) about this navmesh is still open, because {why}."], Assert.Single(s.Join.Warnings).Words!.Notes);
        }
        const string self = "that warning was saved without the triangle its link starts from, and your load order without the selected mods has a broken link that fits it";
        Open([Broken(null)], Broken(null), "not named", self);
        Open([Broken(5)], Broken(null), "not named", self);
        const string older = "a warning that fits it in your load order without the selected mods was saved without a triangle of its link";
        Open([Broken(null)], Broken(6), "6", older);
        Open([Broken(null, noTarget: true)], Broken(6), "6", older);
        Open([Broken(6, lead: true)], Broken(6), "6", "the navmesh check did not measure that link in your load order without the selected mods");
        Open(null, Broken(6), "6", "there is no verified result of the navmesh check for your load order without the selected mods");
    }

    [Fact]
    public void A_loss_beside_a_break_both_load_orders_have_stays_a_warning_of_its_own()
    {
        var s = Saved(Blocked(5), [Broken(5)], [Broken(5)]);
        Assert.Equal("0 new: 5 AlreadyThere | 1 own 0 hosted", Says(s));
        Assert.Equal([$"Whether this is the same problem as another check's warning ({Title}) about this navmesh is still open, because the same link is broken in your load order without the selected mods too."],
                     Assert.Single(s.Join.Warnings).Words!.Notes);
    }
}
