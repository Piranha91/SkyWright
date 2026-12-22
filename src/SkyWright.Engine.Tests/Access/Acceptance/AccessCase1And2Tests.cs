using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;
using static SkyWright.Engine.Tests.Access.Acceptance.Say;
using Step = SkyWright.Engine.AccessStep;
using Code = SkyWright.Engine.NotAssessedCode;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Plan section 5, cases 1, 1b and 2, in the chair hall (1792 x 1024, Scene.BuildChairHall): 20 chairs in four rows of five,
// 96 u apart and with 128 u in front of each row. The hall's master navmesh covers the room; a later plugin's navmesh leaves
// out the strip x 512..576 (or keeps it and removes only the stored links across x = 512), so the hall door's arrival (west) no
// longer joins the 20 chairs (east). The floor under the strip is intact, so the player still walks to every chair and sits.
// The oracle tests (AccessChairRowOracleTests) show every seat usable in the baseline and exactly one lost to the cupboard.

static class StrandedHall
{
    public static (Scene S, FixtureRoom Hall, List<FixtureRef> Chairs, FixturePlugin Strip) Build(bool linksOnly = false)
    {
        var s = new Scene("Ac1");
        var hall = s.BuildChairHall();
        var chairs = s.Chairs(hall);
        var strip = s.F.Plugin("Strip");
        strip.Navmesh(hall, linksOnly ? s.HallNavWithDoor().UnlinkAt(512, vertical: true) : s.HallNavWithDoor((x, y) => x > 512 && x < 576));
        s.Focus(chairs);
        return (s, hall, chairs, strip);
    }

    /// <summary>A plugin after Strip that puts the master's navmesh back.</summary>
    public static FixturePlugin Restore(Scene s, FixtureRoom hall, FixturePlugin strip)
    {
        var fix = s.F.Plugin("Fix", s.F.Master, strip);
        fix.Navmesh(hall, s.HallNavWithDoor());
        return fix;
    }
}

public class AccessCase1StrandedChairsTests
{
    [Theory]
    [InlineData(Cal.Test)]
    [InlineData(Cal.Shipped)]
    public void A_missing_strip_of_walking_ground_strands_20_chairs_and_the_player_still_sits(Cal cal)
    {
        var (s, hall, chairs, strip) = StrandedHall.Build();
        using var _s = s;
        var run = s.Run(cal, [s.F.Master, strip]);
        if (cal == Cal.Test)
            s.Check(new Expect().Warnings(1)
                     .Finding($"finding OneUnit [navmesh Hall by {strip.FileName}] npc 20 player 0")
                     .Npc(20, (20, Lost(Step.WalkingGroundAtUsePoint)))
                     .Player(20, (20, Ok(Step.Completion)))
                     .Totals(1, 20, 20, 0), run);
        else
            s.Check(new Expect().Warnings(0)
                     .Npc(20, chairs.Select(c => (1, NA(Step.WalkingGroundAtUsePoint, Code.NpcGapUnmeasured, ("target", s.Name(c)), ("width", "64"), ("place", hall.EditorId)))).ToArray()),
                    run, Show.Warnings | Show.NpcUses);
    }

    [Fact]
    public void Restoring_the_strip_clears_all_20()
    {
        var (s, hall, _, strip) = StrandedHall.Build();
        using var _s = s;
        var fix = StrandedHall.Restore(s, hall, strip);
        var before = s.Run(Cal.Test, [s.F.Master, strip]);
        var after = s.Input(Cal.Test, [s.F.Master, strip, fix]);
        var rec = AccessRecheck.Of(before.Join, NpcAccessCheck.Run(after), PlayerAccessCheck.Run(after));
        Assert.Equal($"rows: 20\n  20 x cause Cleared, use WorksAgain\nwarning [navmesh Hall by {strip.FileName}]: cleared, 20 work again, 0 still out, 0 not measured\n",
                     s.RenderRecheck(before, rec));
    }

    [Fact]
    public void Another_checks_row_naming_the_same_broken_edge_hosts_the_one_warning()
    {
        var (s, hall, chairs, strip) = StrandedHall.Build();
        using var _s = s;
        Vector3 ea = new(512, 256, 0), eb = new(512, 320, 0);
        var (from, to) = Scene.TrianglesAcross(s.HallNavWithDoor(), ea, eb);
        var edge = AccessConnections.NavmeshEdge(hall.Navmesh.ToString(), from, to, ea, eb);
        var host = $"ROUTE|{s.HallDoor!.Key}|{chairs[0].Key}";
        var run = s.Run(Cal.Test, [s.F.Master, strip], others: [new OtherCheckRow("functional.route-connectivity", host, edge, hall.Navmesh.ToString())]);
        s.Check(new Expect().Warnings(1)
                 .Finding($"finding OneUnit [navmesh Hall by {strip.FileName}] npc 20 player 0 hosted by {host}")
                 .Totals(1, 20, 20, 0), run, Show.Warnings | Show.Totals);
    }

    [Fact]
    public void A_row_saying_only_that_the_navmesh_record_was_overridden_is_referred_to_not_merged()
    {
        var (s, hall, _, strip) = StrandedHall.Build();
        using var _s = s;
        var other = $"NAVM|{hall.Navmesh}";
        var run = s.Run(Cal.Test, [s.F.Master, strip], others: [new OtherCheckRow("record.navmesh-override", other, null, hall.Navmesh.ToString())]);
        s.Check(new Expect().Warnings(1)
                 .Finding($"finding OneUnit [navmesh Hall by {strip.FileName}] npc 20 player 0 refers to {other}")
                 .Totals(1, 20, 20, 0), run, Show.Warnings | Show.Totals);
    }

    [Fact]
    public void A_mesh_replacer_with_no_plugin_on_the_route_leaves_the_loss_measured()
    {
        var (s, _, _, strip) = StrandedHall.Build();
        using var _s = s;
        // the hall floor's model, replaced by a loose-file mod: same box, another provider, held as installed in both orders
        var floor = s.F.Meshes.Single(m => m.Key.Contains($"_{Scene.ChairHallX}x{Scene.ChairHallY}x16_", StringComparison.Ordinal));
        s.F.ReplaceMesh(floor.Key, floor.Value with { Provider = "Loose Floor Replacer" });
        var run = s.Run(Cal.Test, [s.F.Master, strip]);
        s.Check(new Expect().Warnings(1)
                 .Finding($"finding OneUnit [navmesh Hall by {strip.FileName}] npc 20 player 0")
                 .Npc(20, (20, Lost(Step.WalkingGroundAtUsePoint)))
                 .Totals(1, 20, 20, 0), run, Show.Warnings | Show.NpcUses | Show.Totals);
    }
}

public class AccessCase1bRemovedLinkTests
{
    [Theory]
    [InlineData(Cal.Test)]
    [InlineData(Cal.Shipped)]
    public void Only_a_stored_link_removed_with_the_triangles_still_touching_is_not_a_loss(Cal cal)
    {
        var (s, hall, chairs, strip) = StrandedHall.Build(linksOnly: true);
        using var _s = s;
        var run = s.Run(cal, [s.F.Master, strip]);
        s.Check(new Expect().Warnings(0)
                 .Npc(20, chairs.Select(c => (1, NA(Step.WalkingGroundAtUsePoint, Code.RemovedLinkOnly, ("mod", strip.FileName), ("place", hall.EditorId), ("target", s.Name(c))))).ToArray()),
                run, Show.Warnings | Show.NpcUses);
    }
}

public class AccessCase2CupboardTests
{
    /// <summary>Case 2: a cupboard 96 x 40 x 180 stands 12 u in front of chair07 (the second chair of the second row), closing
    /// its only (front) entry; the 76 u lane behind it stays open to the other chairs.</summary>
    internal static (Scene S, FixtureRoom Hall, List<FixtureRef> Chairs, FixturePlugin Strip, FixturePlugin Cupboard, FixtureRef Box) Build()
    {
        var (s, hall, chairs, strip) = StrandedHall.Build();
        var cupboardPlugin = s.F.Plugin("Cupboard");
        var c7 = chairs[6];
        var box = s.L(cupboardPlugin.Solid(hall, new Vector3(c7.Position.X, c7.Position.Y - 56, 0), new Vector3(96, 40, 180)), "cupboard");
        return (s, hall, chairs, strip, cupboardPlugin, box);
    }

    [Theory]
    [InlineData(Cal.Test)]
    [InlineData(Cal.Shipped)]
    public void A_cupboard_on_one_stranded_chair_is_one_more_warning(Cal cal)
    {
        var (s, hall, chairs, strip, cupboard, box) = Build();
        using var _s = s;
        var run = s.Run(cal, [s.F.Master, strip, cupboard]);
        if (cal == Cal.Test)
        {
            string route = $"finding OneUnit [navmesh Hall by {strip.FileName}] npc 20 player 0";
            for (int i = 0; i < 20; i++)
                route += i == 6
                    ? $"\n  impact NPC-ACCESS|sit|chair07|npcs-in-room|-: {Lost(Step.WalkingGroundAtUsePoint)}; repaired by navmesh Hall + cupboard; also needs cupboard; listed under 2 changes"
                    : $"\n  impact NPC-ACCESS|sit|chair{i + 1:00}|npcs-in-room|-: {Lost(Step.WalkingGroundAtUsePoint)}; repaired by navmesh Hall";
            s.Check(new Expect().Warnings(2)
                     .Finding(route)
                     .Finding($"finding OneUnit [cupboard by {cupboard.FileName}] npc 1 player 0" +
                              $"\n  impact NPC-ACCESS|sit|chair07|npcs-in-room|-: {Lost(Step.WalkingGroundAtUsePoint)}; repaired by navmesh Hall + cupboard; also needs navmesh Hall; listed under 2 changes")
                     .Npc(20, (20, Lost(Step.WalkingGroundAtUsePoint)))
                     .Totals(2, 20, 21, 0, several: 1), run, Show.Warnings | Show.Impacts | Show.NpcUses | Show.Totals);
        }
        else
            s.Check(new Expect().Warnings(0)
                     .Npc(20, chairs.Select((c, i) => (1, NA(Step.WalkingGroundAtUsePoint, Code.NpcGapUnmeasured, ("target", s.Name(c)), ("width", "64"), ("place", hall.EditorId)) +
                                  (i != 6 ? "" : Also(Code.LastStretchUnmeasured, ("object", s.Name(box)), ("mod", cupboard.FileName), ("width", "12"), ("side", "front"),
                                                      ("target", s.Name(c)))))).ToArray()),
                    run, Show.Warnings | Show.NpcUses);
    }

    [Fact]
    public void Restoring_the_route_leaves_one_row_under_the_cupboard()
    {
        var (s, hall, _, strip, cupboard, _) = Build();
        using var _s = s;
        var fix = s.F.Plugin("Fix", s.F.Master, strip);
        fix.Navmesh(hall, s.HallNavWithDoor());
        var before = s.Run(Cal.Test, [s.F.Master, strip, cupboard]);
        var after = s.Input(Cal.Test, [s.F.Master, strip, cupboard, fix]);
        var rec = AccessRecheck.Of(before.Join, NpcAccessCheck.Run(after), PlayerAccessCheck.Run(after));
        Assert.Equal("rows: 21\n" +
                     "  1 x cause Cleared, use StillOutOfReach\n" +
                     "  19 x cause Cleared, use WorksAgain\n" +
                     "  1 x cause StillBlocks, use StillOutOfReach\n" +
                     $"warning [cupboard by {cupboard.FileName}]: not cleared, 0 work again, 1 still out, 0 not measured\n" +
                     $"warning [navmesh Hall by {strip.FileName}]: cleared, 19 work again, 1 still out, 0 not measured\n",
                     s.RenderRecheck(before, rec));
    }
}
