using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>Where the only head room the walk ends at leads nowhere this check can show, an object that closes the whole way to the use is what is said first.</summary>
public class AccessClosedBeforeHeadRoomTests
{
    const string Slab = "slab", Across = "across", Chest = "chest";

    /// <summary>A hall with a slab 129 u up over open floor, with nothing under it but the way back out, and what <paramref name="put"/> places across the hall between the NPC and its chair.</summary>
    static (NotAssessedReason First, string Line, AccessNpcGround Ground) Hall(string name, Action<Scene, FixtureRoom, FixturePlugin> put, AccessNpcGround.HeadRoomChoice chosen = AccessNpcGround.HeadRoomChoice.NoRouteShown)
    {
        using var s = new Scene(name); var hall = s.BuildHall(outsideDoor: false);
        s.Focus(s.Chairs(hall, 1, 960, 960, 440)[0]);
        s.L(s.F.Master.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, 256, 0)), "guest");
        var mod = s.F.Plugin("Mod"); s.L(mod.Solid(hall, new Vector3(264, 380, 129), new Vector3(64, 64, 16)), Slab);
        put(s, hall, mod);
        var grounds = new List<AccessNpcGround>();
        var u = NpcAccessCheck.Run(s.Input(Cal.Shipped, [s.F.Master, mod]), new NpcAccessOptions { GroundBuilt = grounds.Add }).Uses.Single(x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass));
        // the premise, asked of the walk itself and not of what is said: the head room the strict walk from the guest ends at is this one, chosen by this rule
        var g = grounds[0]; int At(float x, float y) => g.Near(new Vector3(x, y, 0), 24, 16)[0];
        var edge = g.HeadRoomAtEdge(g.Reach([At(200, 256)], AccessPass.Strict), new HashSet<int> { At(960, 400) }, () => [], null);
        Assert.Equal(chosen, edge?.By); Assert.Equal(chosen == AccessNpcGround.HeadRoomChoice.NoRouteShown ? 129f : 130f, edge!.Value.Height);
        Assert.Equal(AccessOutcomeKind.NotAssessed, u.Outcome.Kind);
        return (u.Outcome.Reason!, AccessHeadRoomTests.Line(s, u) + " | chosen=" + u.Outcome.Reason!.Parts.GetValueOrDefault("chosen") + " | " + u.Outcome.Reason.Sentence, grounds[0]);
    }

    static void Closes((NotAssessedReason First, string Line, AccessNpcGround) x, string label, string depth) =>
        Assert.True(x.First.Code == NotAssessedCode.NpcWayClosedUnmeasured && x.Line.Contains($"object={label} ", StringComparison.Ordinal) && x.First.Parts["depth"] == depth
                    && x.Line.StartsWith("NotAssessed at OnTheWay", StringComparison.Ordinal) && x.First.Sentence.Contains($"about {depth} units deep, stands across the whole of the only way to", StringComparison.Ordinal), x.Line);

    static void HeadRoom((NotAssessedReason First, string Line, AccessNpcGround) x, string label, string height, string chosen) =>
        Assert.True(x.First.Code == NotAssessedCode.NpcHeadRoomUnmeasured && x.Line.Contains($"object={label} ", StringComparison.Ordinal) && x.First.Parts["height"] == height && x.First.Parts["chosen"] == chosen, x.Line);

    /// <summary>A wardrobe from side to side of the hall is said, and not the slab over the open floor.</summary>
    [Fact]
    public void An_object_that_closes_the_whole_way_is_said_before_head_room_that_leads_nowhere() =>
        Closes(Hall("Cba", (s, hall, mod) => s.L(mod.Solid(hall, new Vector3(512, 256, 0), new Vector3(65, 512, 184)), Across)), Across, "65");

    /// <summary>What hangs across the whole hall closes it no higher than an NPC steps up, that height itself with it; higher, it is a question of head room, and what was said stays.</summary>
    [Theory]
    [InlineData("Cbb", -16, true)] [InlineData("Cbc", -1, true)] [InlineData("Cbd", 0, true)] [InlineData("Cbe", 1, false)] [InlineData("Cbf", 24, false)]
    public void What_only_hangs_across_the_way_is_not_said_to_close_it(string name, float over, bool closes)
    {
        float step = AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath).ForVerdict(AccessBehaviours.NpcStepUp).Band.Generous!.Value;
        var x = Hall(name, (s, hall, mod) => s.L(mod.Solid(hall, new Vector3(512, 256, step + over), new Vector3(32, 512, 100)), Across));
        Assert.Equal(step, x.Ground.Body(AccessPass.Generous).StepUp);
        if (closes) Closes(x, Across, "32"); else HeadRoom(x, Slab, "129", "NoRouteShown");
    }

    /// <summary>A table whose top is higher than that still closes the way by its legs, where they stand in the body's width and beside the line it walks on; without them it does not.</summary>
    [Theory]
    [InlineData("Cbg", true)] [InlineData("Cbh", false)]
    public void Legs_beside_the_line_the_body_walks_on_make_a_table_close_the_way(string name, bool legs)
    {
        const int apart = 16;
        var x = Hall(name, (s, hall, mod) => RealShapes.Piece(s, hall, Across, [.. AccessStartPlacesTests.Box(new(496, 0, 100), new(528, 512, 110)),
            .. legs ? Enumerable.Range(0, 512 / apart + 1).SelectMany(i => AccessStartPlacesTests.Box(new(496, i * apart - 1, 0), new(528, i * apart + 1, 100))) : []]));
        // no line the body walks on goes through a leg, and each has one within the body's width
        var lines = x.Ground.Samples.Where(k => k.P.X is > 460 and < 564).Select(k => MathF.Abs(k.P.Y - apart * MathF.Round(k.P.Y / apart))).ToList();
        Assert.True(lines.Count > 0 && lines.All(d => d > 2 && d < x.Ground.Body(AccessPass.Strict).Radius - 1), string.Join(" ", lines.Distinct()));
        if (legs) Closes(x, Across, "32"); else HeadRoom(x, Slab, "129", "NoRouteShown");
    }

    /// <summary>Two objects over one another: the one on the floor closes the way, and the one over it is not taken for it.</summary>
    [Fact]
    public void Of_two_objects_one_over_the_other_the_one_on_the_floor_closes_the_way() =>
        Closes(Hall("Cbi", (s, hall, mod) => { s.L(mod.Solid(hall, new Vector3(512, 256, 100), new Vector3(48, 512, 100)), "beam"); s.L(mod.Solid(hall, new Vector3(512, 256, 0), new Vector3(32, 512, 90)), Chest); }), Chest, "32");

    /// <summary>Head room on a way that does lead on is still said first, whatever closes the way behind it.</summary>
    [Fact]
    public void Head_room_on_a_way_that_leads_on_is_said_before_what_closes_the_way_behind_it()
    {
        var x = Hall("Cbj", (s, hall, mod) => { s.L(mod.Solid(hall, new Vector3(400, 256, 130), new Vector3(32, 512, 16)), "beam"); s.L(mod.Solid(hall, new Vector3(640, 256, 0), new Vector3(65, 512, 184)), Across); }, AccessNpcGround.HeadRoomChoice.LeadsOn);
        HeadRoom(x, "beam", "130", "LeadsOn");
    }

    /// <summary>With nothing across the way but a box that leaves an opening of no settled width, no object is said to close it and the slab stays.</summary>
    [Fact]
    public void With_nothing_that_closes_the_whole_way_the_head_room_that_leads_nowhere_is_said_as_before() =>
        HeadRoom(Hall("Cbk", (s, hall, mod) => s.L(mod.Solid(hall, new Vector3(512, 233, 0), new Vector3(65, 466, 184)), Across)), Slab, "129", "NoRouteShown");
}
