using HarnessShared;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// What the report of changes put back says of a lost use: who was measured, how far the walk got, and with which setup and undo.
public class AccessUndoneRowsTests
{
    const string Chair = "000801:UrMaster.esm", Guest = "000901:UrMaster.esm";
    static readonly RepairUnit Wardrobe = new(RepairUnitKind.PlacedReference, "000800:Wall.esp", "Wall.esp", UndoKind.ReferenceRemoved);
    static readonly RepairUnit GuestMoved = new(RepairUnitKind.PlacedReference, Guest, "Wall.esp", UndoKind.ReferencePutBack);

    static (AccessCheckResult Result, AccessUseResult Use) Lost(string actor, params AccessMeasurement[] measured)
    {
        var use = new AccessUse(AccessCheckKind.NpcAccess, "sit", Chair, actor);
        var row = new AccessUseResult(use, "cell", new AccessOutcome(AccessOutcomeKind.Lost, AccessStep.WalkingGroundAtUsePoint), [], [], [], null, "test", []) { SpeaksFor = 2 };
        return (new AccessCheckResult(AccessCheckKind.NpcAccess, true, null, [row], [], []) { Measurements = [.. measured.Select(m => m with { UseKey = AccessIdentity.Use(use) })] }, row);
    }

    static AccessMeasurement M(string id, AccessStep? last, IReadOnlyList<RepairUnit> undone, AccessPass pass = AccessPass.Strict, string config = "aaaaaaaa1111") =>
        new(id, "", "ordinary", config, AccessArms.Combined, "arm:without-selection", undone, pass, AccessMeasurementStatus.Completed, last);

    [Fact]
    public void A_walk_that_reaches_the_chair_and_stops_at_its_entry_is_not_the_whole_use()
    {
        var (r, u) = Lost(AccessActors.NpcsInRoom, M("m1", AccessStep.WalkingGroundAtUsePoint, [Wardrobe]));
        var row = Assert.Single(AccessUndoneRows.Of(r, u));
        Assert.Equal("yes", row.StepAgain);
        Assert.Equal("not shown: it gets to WalkingGroundAtUsePoint", row.WholeUse);
        (r, u) = Lost(AccessActors.NpcsInRoom, M("m1", AccessStep.Completion, [Wardrobe]));
        Assert.Equal("yes", Assert.Single(AccessUndoneRows.Of(r, u)).WholeUse);
    }

    [Fact]
    public void A_measurement_that_was_stopped_is_not_a_no()
    {
        var stopped = M("m1", null, [Wardrobe]) with { Status = AccessMeasurementStatus.Aborted, AbortReason = "the room could not be read" };
        var (r, u) = Lost(AccessActors.NpcsInRoom, stopped, M("m2", AccessStep.Start, [Wardrobe], AccessPass.Generous));
        var row = Assert.Single(AccessUndoneRows.Of(r, u));
        Assert.Equal("not measured: the room could not be read", row.StepAgain);
        Assert.Equal("not measured: the room could not be read", row.WholeUse);
        (r, u) = Lost(AccessActors.NpcsInRoom, M("m1", AccessStep.Start, [Wardrobe]));
        Assert.Equal("no", Assert.Single(AccessUndoneRows.Of(r, u)).StepAgain);
        // only the generous pass was measured: a use is not shown to work by it, nor to fail
        (r, u) = Lost(AccessActors.NpcsInRoom, M("m2", AccessStep.Completion, [Wardrobe], AccessPass.Generous));
        Assert.Equal("not measured: the strict walk was not taken", Assert.Single(AccessUndoneRows.Of(r, u)).StepAgain);
    }

    [Fact]
    public void Each_row_names_the_setup_and_measurements_it_came_from_and_two_setups_are_two_rows()
    {
        var (r, u) = Lost(AccessActors.NpcsInRoom, M("m1", AccessStep.Start, []), M("m2", AccessStep.Start, [], AccessPass.Generous), M("m3", AccessStep.Completion, [], config: "bbbbbbbb2222"));
        var rows = AccessUndoneRows.Of(r, u);
        Assert.Equal(["combined against arm:without-selection, configuration aaaaaaaa", "combined against arm:without-selection, configuration bbbbbbbb"], rows.Select(x => x.Setup));
        Assert.Equal(["m1 m2", "m3"], rows.Select(x => x.Measurements));
    }

    [Fact]
    public void Only_a_named_NPC_from_its_own_place_is_called_the_same_NPC()
    {
        var (r, u) = Lost(AccessActors.NpcsInRoom, M("m1", AccessStep.Completion, [Wardrobe]));
        string group = AccessUndoneRows.Who(u, AccessUndoneRows.Of(r, u), "npcs-in-room");
        Assert.DoesNotContain("same NPC", group);
        Assert.Contains("the group of NPCs in the room (the records name 2)", group);
        Assert.Contains("which NPC or start", group);
        (r, u) = Lost(Guest, M("m1", AccessStep.Start, []), M("m3", AccessStep.Completion, [Wardrobe]));
        Assert.StartsWith("Every row is the same NPC, Guest, from the place it stands in", AccessUndoneRows.Who(u, AccessUndoneRows.Of(r, u), "Guest"));
        // a change put back that moves the NPC itself gives another start
        (r, u) = Lost(Guest, M("m1", AccessStep.Start, []), M("m3", AccessStep.Completion, [GuestMoved]));
        Assert.DoesNotContain("Every row", AccessUndoneRows.Who(u, AccessUndoneRows.Of(r, u), "Guest"));
    }
}
