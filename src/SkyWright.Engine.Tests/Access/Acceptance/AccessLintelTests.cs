using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>A wall and the lintel over its one doorway as one object, across the whole way to a bed whose side of entry is not known: what hangs over the way is said by its height, and only what stands in it closes it.</summary>
public class AccessLintelTests
{
    /// <summary>Everything said of the bed beside a hall in two halves, joined by one doorway 128 u wide, with navmesh in the doorway and none under the wall. The wall and its lintel are one object, 16 u deep;
    /// <paramref name="under"/>: how high the lintel hangs. <paramref name="chest"/>: another object, a box 90 u high, fills the doorway under it.
    /// <paramref name="deadEnd"/>: the same wall has a second doorway, into a dead end behind it, whose lintel hangs this high. The NPC's body is asserted from the actors the check's own input records.</summary>
    static (List<NotAssessedReason> Said, string Line, AccessStep Step) Bed(string name, float under, bool chest, string who, float? deadEnd = null)
    {
        using var s = new Scene(name);
        var hall = s.BuildHall(omitNav: (x, y) => x is > 448 and < 576 && y is not (> 192 and < 320) && !(deadEnd is not null && y > 384) || deadEnd is not null && x is > 576 and < 640 && y > 384, outsideDoor: false);
        s.Focus(s.Chairs(hall, 1, 960, 960, 440, s.F.Chair("Bed", [new FixtureEntry(new Vector3(0, -2, 34), 0, "Lay", "Left, Right")]))[0]);
        var (npc, _) = s.F.Npc("Guest"); AccessHeadRoomSeriesTests.Dress(s.F.Master, npc, AccessHeadRoomSeriesTests.Body(who));
        s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
        RealShapes.Piece(s, hall, "room piece", [.. AccessStartPlacesTests.Box(new(504, 0, 0), new(520, 192, 200)), .. AccessStartPlacesTests.Box(new(504, 192, under), new(520, 320, 200)),
            .. AccessStartPlacesTests.Box(new(504, 320, 0), new(520, deadEnd is null ? 512 : 384, 200)), .. deadEnd is { } low ? AccessStartPlacesTests.Box(new(504, 384, low), new(520, 512, 200)) : []]);
        var mod = s.F.Plugin("Mod"); if (chest) s.L(mod.Solid(hall, new Vector3(512, 256, 0), new Vector3(16, 128, 90)), "chest");
        var o = AccessHeadRoomSeriesTests.Judged(s, mod, Scene.Calibration(Cal.Shipped), who).Outcome;
        var said = o.AlsoWithheldBy.Select(w => w.Reason).Prepend(o.Reason!).ToList();
        return (said, $"{o.Kind} at {o.Step}: " + string.Join("; also ", said.Select(r => $"{r.Code} height={r.Parts.GetValueOrDefault("height")} depth={r.Parts.GetValueOrDefault("depth")} chosen={r.Parts.GetValueOrDefault("chosen")} | {r.Sentence}")), o.Step);
    }

    /// <summary>What closes the way comes first and what is open about the bed's sides stays beside it.</summary>
    static void SidesBeside((List<NotAssessedReason> Said, string Line, AccessStep Step) x) =>
        Assert.True(x.Step == AccessStep.OnTheWay && x.Said.Count == 2 && x.Said[1].Code == NotAssessedCode.EntrySideSenseUnmeasured, x.Line);

    /// <summary>A lintel 100 u up over the only way is a question of head room, whether or not the lab saw a body like this one stopped that low.</summary>
    [Theory]
    [InlineData("Lna", "Breton woman")] [InlineData("Lnb", "Nord man")]
    public void A_lintel_over_the_only_way_to_a_bed_is_said_by_its_height_and_not_as_a_wall(string name, string who)
    {
        var x = Bed(name, 100, false, who); var r = x.Said[0];
        Assert.False(x.Said.Any(y => y.Code == NotAssessedCode.NpcWayClosedUnmeasured), x.Line);
        Assert.True(NotAssessedReason.HeadRoomCodes.Contains(r.Code) && r.Parts["mod"] == name + "Master.esm" && r.Parts["height"] == "100", x.Line);
        Assert.Matches(@"^The lowest part of .* from " + name + @"Master\.esm over an NPC's width is 100 units above the navmesh on .*way to ", r.Established);
        SidesBeside(x);
    }

    /// <summary>The same object has a lower lintel over a doorway that leads nowhere: the height said is of the one on the way to the bed.</summary>
    [Theory]
    [InlineData("Lng", "Breton woman")] [InlineData("Lnh", "Nord man")]
    public void A_lower_lintel_into_a_dead_end_is_not_the_height_on_the_way(string name, string who)
    {
        Assert.All([80f, 100f], h => Assert.True(h > AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath).ForVerdict(AccessBehaviours.NpcStepUp).Band.Generous!.Value));
        var x = Bed(name, 100, false, who, deadEnd: 80); var r = x.Said[0];
        Assert.True(NotAssessedReason.HeadRoomCodes.Contains(r.Code) && r.Parts["mod"] == name + "Master.esm" && r.Parts["height"] == "100", x.Line);
        SidesBeside(x);
    }

    /// <summary>Another object standing on the floor under the lintel closes the way; the lintel over it does not.</summary>
    [Theory]
    [InlineData("Lnc", "Breton woman")] [InlineData("Lnd", "Nord man")]
    public void What_stands_on_the_floor_under_the_lintel_closes_the_way_and_the_lintel_does_not(string name, string who)
    {
        var x = Bed(name, 100, true, who);
        Assert.True(x.Said[0].Code == NotAssessedCode.NpcWayClosedUnmeasured && x.Said[0].Parts["mod"] == name + "Mod.esp", x.Line);
        SidesBeside(x);
    }

    /// <summary>CONTROL: a part 60 u up is lower than an NPC steps up. Across the whole way it closes it, as before.</summary>
    [Theory]
    [InlineData("Lne", "Breton woman")] [InlineData("Lnf", "Nord man")]
    public void Control_a_part_lower_than_an_NPC_steps_up_still_closes_the_way(string name, string who)
    {
        var x = Bed(name, 60, false, who);
        Assert.True(x.Said[0].Code == NotAssessedCode.NpcWayClosedUnmeasured && x.Said[0].Parts["mod"] == name + "Master.esm" && x.Said[0].Parts["depth"] == "16", x.Line);
        SidesBeside(x);
    }

    /// <summary>The solids at the edge of the walk are gathered as often for a bed as before hanging objects were told apart, at most once in each walk: two boxes side by side of which neither closes the way alone, a chest that does, a lintel over it. <paramref name="depths"/>: how many of them had their depth measured in each walk, which is asked only of those that cross one way to the bed.</summary>
    [Theory]
    [InlineData("Lni", null, false, "1 0 0 1 0 0", "1 0 0 1 0 0")] [InlineData("Lnj", null, true, "1 0 0 1 0 0", "1 0 0 1 0 0")] [InlineData("Lnk", 100f, false, "1 0 1 1 0 1", "1 0 1 1 0 1")]
    public void The_edge_of_the_walk_is_gathered_once_for_a_bed(string name, float? under, bool chest, string times, string depths)
    {
        using var s = new Scene(name);
        var hall = s.BuildHall(omitNav: (x, y) => x is > 448 and < 576 && y is not (> 192 and < 320), outsideDoor: false);
        s.Focus(s.Chairs(hall, 1, 960, 960, 440, s.F.Chair("Bed", [new FixtureEntry(new Vector3(0, -2, 34), 0, "Lay", "Left, Right")]))[0]);
        s.L(s.F.Master.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, 256, 0)), "guest");
        if (under is { } low) RealShapes.Piece(s, hall, "room piece", [.. AccessStartPlacesTests.Box(new(504, 0, 0), new(520, 192, 200)), .. AccessStartPlacesTests.Box(new(504, 192, low), new(520, 320, 200)), .. AccessStartPlacesTests.Box(new(504, 320, 0), new(520, 512, 200))]);
        var mod = s.F.Plugin("Mod");
        if (chest) s.L(mod.Solid(hall, new Vector3(512, 256, 0), new Vector3(16, 128, 90)), "chest");
        else if (under is null) foreach (int y in new[] { 224, 288 }) s.L(mod.Solid(hall, new Vector3(512, y, 0), new Vector3(16, 64, 90)), "box" + y);
        var grounds = new List<AccessNpcGround>();
        NpcAccessCheck.Run(s.Input(Cal.Shipped, [s.F.Master, mod]), new NpcAccessOptions { GroundBuilt = grounds.Add });
        Assert.Equal((times, depths), (string.Join(" ", grounds.Select(g => g.FrontiersRead)), string.Join(" ", grounds.Select(g => g.DepthsRead))));
    }

    /// <summary>Asking only the solids on one way changes no answer: the whole result is the same, field by field, as with every solid at the edge asked. A chest in the doorway, or in front of it, is what closes the way under a lintel or before it; it is met first
    /// there, and the lintel is not asked any more. The counts are of the walk that asks the most.</summary>
    [Theory]
    [InlineData("Loa", null, null, false, 1)] [InlineData("Lob", null, 512f, true, 1)] [InlineData("Loc", 100f, null, true, 1)] [InlineData("Lod", 100f, 512f, true, 1)] [InlineData("Loe", 100f, 480f, true, 1)]
    public void Asking_only_the_solids_on_one_way_gives_the_answer_that_asking_every_one_gives(string name, float? under, float? chest, bool one, int depths)
    {
        using var s = new Scene(name);
        var hall = s.BuildHall(omitNav: (x, y) => x is > 448 and < 576 && y is not (> 192 and < 320), outsideDoor: false);
        s.Focus(s.Chairs(hall, 1, 960, 960, 440, s.F.Chair("Bed", [new FixtureEntry(new Vector3(0, -2, 34), 0, "Lay", "Left, Right")]))[0]);
        s.L(s.F.Master.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, 256, 0)), "guest");
        if (under is { } low) RealShapes.Piece(s, hall, "room piece", [.. AccessStartPlacesTests.Box(new(504, 0, 0), new(520, 192, 200)), .. AccessStartPlacesTests.Box(new(504, 192, low), new(520, 320, 200)), .. AccessStartPlacesTests.Box(new(504, 320, 0), new(520, 512, 200))]);
        var mod = s.F.Plugin("Mod"); FixtureRef? box = null;
        if (chest is { } x) s.L(box = mod.Solid(hall, new Vector3(x, 256, 0), new Vector3(16, 128, 90)), "chest");
        else if (!one) foreach (int y in new[] { 224, 288 }) s.L(mod.Solid(hall, new Vector3(512, y, 0), new Vector3(16, 64, 90)), "box" + y);
        (AccessCheckResult Result, int Depths) Judged(bool every)
        {
            var grounds = new List<AccessNpcGround>();
            var r = NpcAccessCheck.Run(s.Input(Cal.Shipped, [s.F.Master, mod]), new NpcAccessOptions { GroundBuilt = g => { g.AskEverySolid = every; grounds.Add(g); } });
            return (r with { SearchWork = AccessSearchWork.None }, grounds.Max(g => g.DepthsRead));
        }
        var (way, all) = (Judged(false), Judged(true));
        Assert.Equal(AccessJson.Write(all.Result), AccessJson.Write(way.Result)); Assert.Equal(NpcAccessCheck.Answers(all.Result), NpcAccessCheck.Answers(way.Result));
        Assert.True(all.Depths > depths, $"the premise fails: {all.Depths} depths with every solid asked"); Assert.Equal(depths, way.Depths);
        var first = way.Result.Uses.Single(u => s.InFocus(u.Use.Target) && AccessActors.IsToken(u.Use.ActorOrClass)).Outcome.Reason!;
        if (box is null) return;
        Assert.Equal((NotAssessedCode.NpcWayClosedUnmeasured, name + "Mod.esp", "16"), (first.Code, first.Parts["mod"], first.Parts["depth"])); Assert.Contains(box.Key.ToString(), first.Parts["object"], StringComparison.Ordinal);
    }

    /// <summary>Two objects cross the one way, and the one that only hangs over it is met first: a beam of the later plugin over the one passage, and a chest that fills it. Both have their depth measured, and the chest is what closes the way.</summary>
    [Fact]
    public void A_second_solid_across_the_one_way_is_still_measured_and_still_closes_it()
    {
        using var s = new Scene("Lof");
        var hall = s.BuildHall(omitNav: (x, y) => x is > 448 and < 576 && y is not (> 192 and < 320), outsideDoor: false);
        s.Focus(s.Chairs(hall, 1, 960, 960, 440, s.F.Chair("Bed", [new FixtureEntry(new Vector3(0, -2, 34), 0, "Lay", "Left, Right")]))[0]);
        s.L(s.F.Master.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, 256, 0)), "guest");
        var mod = s.F.Plugin("Mod"); var beam = mod.Solid(hall, new Vector3(512, 256, 100), new Vector3(16, 128, 16)); var chest = s.F.Master.Solid(hall, new Vector3(512, 256, 0), new Vector3(16, 128, 90));
        (AccessCheckResult Result, List<AccessNpcGround> Grounds) Judged(bool every)
        {
            var grounds = new List<AccessNpcGround>();
            return (NpcAccessCheck.Run(s.Input(Cal.Shipped, [s.F.Master, mod]), new NpcAccessOptions { GroundBuilt = g => { g.AskEverySolid = every; grounds.Add(g); } }) with { SearchWork = AccessSearchWork.None }, grounds);
        }
        var (way, all) = (Judged(false), Judged(true)); Assert.Equal(AccessJson.Write(all.Result), AccessJson.Write(way.Result));
        var first = way.Grounds[0]; var inside = first.Reach([first.Near(new Vector3(200, 256, 0), 24, 16)[0]], AccessPass.Strict); FormKey Key(int w) => first.Scene.Refs[w].Key;
        var edge = first.FrontierSolids(inside, AccessPass.Strict, null).Select(Key).ToList();
        var on = first.OnOneWay(inside, first.Near(new Vector3(700, 256, 0), 24, 64)).Select(Key).ToList(); var asked = edge.Where(on.Contains).ToList(); Assert.Equal([beam.Key, chest.Key], asked); Assert.True(edge.Count > 2);
        Assert.Equal(2, way.Grounds.Max(g => g.DepthsRead));
        var why = way.Result.Uses.Single(u => s.InFocus(u.Use.Target) && AccessActors.IsToken(u.Use.ActorOrClass)).Outcome.Reason!;
        Assert.Equal((NotAssessedCode.NpcWayClosedUnmeasured, "16"), (why.Code, why.Parts["depth"])); Assert.Contains(chest.Key.ToString(), why.Parts["object"], StringComparison.Ordinal);
    }

    /// <summary>The dearest order: a beam over the whole hall is the first object at the edge of the walk, and two boxes and two walls of the hall come after it. Whether one of them stands across the way has to be known before
    /// the beam's height is said. One way to the bed is crossed by the beam alone, so none of the other four can close it and none of them has its depth measured.</summary>
    [Fact]
    public void After_an_object_that_only_hangs_over_the_way_no_other_at_the_edge_is_measured()
    {
        using var s = new Scene("Lnl");
        // no navmesh near the hall's end wall: the beam is met on more steps than any other object
        var hall = s.BuildHall(omitNav: (x, _) => x < 128, outsideDoor: false);
        s.Focus(s.Chairs(hall, 1, 960, 960, 440, s.F.Chair("Bed", [new FixtureEntry(new Vector3(0, -2, 34), 0, "Lay", "Left, Right")]))[0]);
        s.L(s.F.Master.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, 256, 0)), "guest");
        var mod = s.F.Plugin("Mod"); var beam = mod.Solid(hall, new Vector3(344, 256, 100), new Vector3(16, 512, 16));
        foreach (int y in new[] { 120, 392 }) mod.Solid(hall, new Vector3(264, y, 0), new Vector3(16, 16, 90));
        var grounds = new List<AccessNpcGround>();
        NpcAccessCheck.Run(s.Input(Cal.Shipped, [s.F.Master, mod]), new NpcAccessOptions { GroundBuilt = grounds.Add });
        var counted = grounds.Select(g => (g.FrontiersRead, g.DepthsRead)).ToList();
        var first = grounds[0]; int at = first.Near(new Vector3(200, 256, 0), 24, 16)[0];
        var edge = first.FrontierSolids(first.Reach([at], AccessPass.Strict), AccessPass.Strict, null).ToList();
        Assert.Equal((beam.Key, 5), (first.Scene.Refs[edge[0]].Key, edge.Count));
        Assert.Equal(("1 0 0 1 0 0", "1 0 0 1 0 0"), (string.Join(" ", counted.Select(c => c.FrontiersRead)), string.Join(" ", counted.Select(c => c.DepthsRead))));
        Assert.All(counted, c => Assert.True(c.DepthsRead <= edge.Count));
    }
}
