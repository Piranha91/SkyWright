using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests;

/// <summary>The order a scan runs its checks in, the one rule runcontrol runs by and the app draws by.</summary>
public sealed class ScanScheduleTests
{
    static ScheduledCheck C(string id, bool required, params string[] pre) => new(id, required, pre);

    [Fact]
    public void Required_checks_go_first_once_their_prerequisites_are_scheduled()
    {
        var order = ScanSchedule.Ids(new[]
        {
            C("masters", true), C("records", false, "masters"), C("overlap", true, "masters"),
            C("census", true, "masters"), C("conditional", true, "census"),
        });
        Assert.Equal(new[] { "masters", "overlap", "census", "conditional", "records" }, order);
    }

    [Fact]
    public void Checks_whose_prerequisites_are_all_in_earlier_groups_are_ready_together()
    {
        var checks = new[]
        {
            C("masters", true), C("records", false, "masters"), C("overlap", true, "masters"),
            C("census", true, "masters"), C("conditional", true, "census"), C("free", false, "gone"),
        };
        var groups = ScanSchedule.Groups(checks).Select(g => g.Select(i => checks[i].Id).ToArray()).ToList();
        Assert.Equal(new[] { new[] { "masters", "free" }, new[] { "overlap", "census", "records" }, new[] { "conditional" } }, groups);
        // inside a group, the order of the pass runcontrol runs one at a time by
        var pass = ScanSchedule.Ids(checks);
        Assert.All(groups, g => Assert.Equal(g, pass.Where(g.Contains)));
        // a cycle is one last group; nothing in it is ready before the rest
        var cyc = new[] { C("x", true, "y"), C("y", true, "x"), C("free", false) };
        Assert.Equal(new[] { new[] { 2 }, new[] { 0, 1 } }, ScanSchedule.Groups(cyc).Select(g => g.ToArray()));
    }

    [Fact]
    public void A_prerequisite_no_check_has_counts_as_met()
    {
        Assert.Equal(new[] { "b", "a" }, ScanSchedule.Ids(new[] { C("a", false, "gone"), C("b", true, "gone") }));
    }

    [Fact]
    public void A_cycle_appends_what_remains_in_plan_order()
    {
        Assert.Equal(new[] { "free", "x", "y" }, ScanSchedule.Ids(new[] { C("x", true, "y"), C("y", true, "x"), C("free", false) }));
    }

    [Fact]
    public void A_repeated_id_keeps_its_last_check_and_its_last_place()
    {
        var checks = new[] { C("a", false), C("b", false), C("a", true, "b") };
        Assert.Equal(new[] { 1, 2 }, ScanSchedule.Order(checks));
    }
}
