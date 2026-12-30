using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Findings;
using SkyWright.TestKit;
using Xunit;
using Xunit.Abstractions;
using Hall = SkyWright.Engine.Tests.Access.Acceptance.AccessPossibleNpcsTests.Hall;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>An invisible box no measured rule settles: a use is judged only where the box being solid and the box being absent give the same answer.</summary>
public class AccessUnsettledBoxTests(ITestOutputHelper output)
{
    const float Size = 768, Deg = MathF.PI / 180;
    static readonly Vector3 At = new(392, 392, 0), Guest = new(600, 200, 0);

    /// <summary>One object: an invisible box on a base nothing was measured of, or a solid with a model. The mod adds it; a <paramref name="Own"/> one is the room's.</summary>
    sealed record Thing(Vector3 Centre, Vector3 Whole, bool Solid = false, float Yaw = 0, float Scale = 1, bool Sphere = false, bool Own = false);

    static Thing Wall(float height = 100, float end = 800) => new(new(480, (end - 32) / 2, height / 2), new(16, end + 32, height), Solid: true);
    /// <summary>A box that touches the wall on the guest's side.</summary>
    static Thing Step(float height = 50, float end = 800) => new(new(504, (end - 32) / 2, height / 2), new(32, end + 32, height));
    /// <summary>A box right across the room between two heights.</summary>
    static Thing Across(float low, float high, bool solid = false, float x = 496) => new(new(x, 384, (low + high) / 2), new(12, 832, high - low), solid);

    sealed record Said(string Line, AccessUseResult Use, IReadOnlyList<string> Boxes, int Rows, int Warnings)
    {
        public string Short => $"{Use.Outcome.Kind} {Use.Outcome.Reason?.Code}".TrimEnd();
        public bool Names(int box) => Use.Outcome.Reason?.Parts.GetValueOrDefault("boxes")?.Contains(Boxes[box] + " from ", StringComparison.Ordinal) == true;
    }

    Said Run(IReadOnlyList<Thing> things, float turn = 0, Vector3 move = default, Vector2? island = null, AccessCalibration? cal = null, List<(string Arm, int Undone)>? builds = null, bool seat = false)
    {
        using var s = new Scene("Aub"); var m = s.F.Master; var by = SpatialOverlap.RefrRotation(new Vec3(0, 0, turn));
        Vector3 W(Vector3 p) => Vector3.Transform(p, by) + move;
        var room = s.L(s.F.Room("Room"));
        s.L(m.Solid(room, W(new(Size / 2, Size / 2, -16)), new(Size, Size, 16), turn), "floor");
        var nav = NavShape.Grid(0, 0, Size, Size, 0, 64);
        for (int i = 0; i < nav.Triangles.Count; i++) { var t = nav.Triangles[i]; nav.Triangles[i] = (W(t.A), W(t.B), W(t.C), t.Deleted); }
        if (island is { } off)
        {
            float x = nav.Triangles.Min(t => MathF.Min(t.A.X, MathF.Min(t.B.X, t.C.X))) - 256 - off.X, y = nav.Triangles.Min(t => MathF.Min(t.A.Y, MathF.Min(t.B.Y, t.C.Y))) - 256 - off.Y;
            nav.AddGrid(x, y, x + 64, y + 64, 0);
        }
        m.Navmesh(room, nav);
        s.Focus(seat ? s.L(m.Place(room, s.F.Chair(), W(At), turn + MathF.PI), "seat")
                     : s.L(m.Place(room, s.F.IdleMarker("Idle"), W(At), turn), "idle"));
        s.L(m.Actor(room, s.F.Npc("Guest").Npc, W(Guest)), "guest");
        var mod = s.F.Plugin("Mod"); s.L(mod.Solid(room, W(new(700, 60, 0)), new Vector3(8, 8, 8)), "crate");
        var bare = s.F.BareStatic("Bare"); var boxes = new List<string>();
        foreach (var t in things)
        {
            var yaw = SpatialOverlap.RefrAngles(SpatialOverlap.RefrRotation(new Vec3(0, 0, t.Yaw)) * by).Z; var plugin = t.Own ? m : mod;
            if (t.Solid) s.L(plugin.Solid(room, W(t.Centre - new Vector3(0, 0, t.Whole.Z / 2)), t.Whole, yaw), "solid");
            else boxes.Add(s.Name(s.L(plugin.Marker(room, bare, W(t.Centre), t.Whole, null, new(0, 0, yaw), t.Scale, t.Sphere), "box")));
        }
        var run = cal is null && builds is null ? s.Run(Cal.Test, [m, mod]) : null; var input = s.Input(Cal.Test, [m, mod]); if (cal is not null) input = input with { Calibration = cal };
        var use = Assert.Single((run?.Npc ?? NpcAccessCheck.Run(input)).Uses, u => s.InFocus(u.Use.Target) && u.Use.OriginOrPackage is null);
        builds?.AddRange(((FixtureSceneSource)input.Scenes!).Builds);
        var said = new Said(AccessHeadRoomTests.Line(s, use), use, boxes, run?.Join.Rows.Count ?? 0, run?.Join.Warnings.Count ?? 0);
        output.WriteLine(said.Line); if (use.Outcome.Reason is { } why) output.WriteLine("SAID " + s.Sub(why.Sentence));
        return said;
    }

    static void Withheld(Said x, int box = 0) { Assert.Equal("NotAssessed NpcBoxUnsettled", x.Short); Assert.True(x.Names(box), x.Line); Assert.Equal((0, 0), (x.Rows, x.Warnings)); }

    public static TheoryData<float, float, float, float, float> Ways => new() { { 0, 0, 0, 0, 0 }, { 90, 0, 0, 0, 0 }, { 37, 1000.5f, -333.25f, 0, 0 }, { 0, 0, 0, 5, 11 }, { 0, 0, 0, 8, 8 }, { 0, 0, 0, 13, 2 } };
    Said Run(IReadOnlyList<Thing> things, (float Turn, float X, float Y, float IslandX, float IslandY) w) => Run(things, w.Turn * Deg, new(w.X, w.Y, 0), w.IslandX == 0 ? null : new(w.IslandX, w.IslandY));

    /// <summary>A wall 100 high shuts the room; a box 50 high against it may be a step over it. With no box, and with one that nothing on the walk is beside, the loss stands.</summary>
    [Theory, MemberData(nameof(Ways))]
    public void A_wall_is_no_loss_where_a_box_may_be_a_step_over_it(float turn, float x, float y, float ix, float iy)
    {
        var w = (turn, x, y, ix, iy);
        var alone = Run([Wall()], w); Assert.Equal("Lost", alone.Short); Assert.True(alone.Warnings > 0, alone.Line);
        Withheld(Run([Wall(), Step()], w));
        var apart = Run([Wall(), new(new(200, 200, 25), new(32, 32, 50))], w); Assert.Equal("Lost", apart.Short); Assert.Equal(alone.Warnings, apart.Warnings);
        Assert.Equal("Lost", Run([Wall(256), Step(200)], w).Short);
    }

    /// <summary>A wall and a box against it on the far side of the room, off the straight way: that way needs neither and is clear. Where the box ends on the straight way it is no more clear than with a solid
    /// there, though another way round is open, because no NPC was seen to walk round an object put in its straight way.</summary>
    [Theory, MemberData(nameof(Ways))]
    public void A_way_clear_of_the_wall_and_of_the_box_is_clear(float turn, float x, float y, float ix, float iy)
    {
        var w = (turn, x, y, ix, iy);
        Thing Off(float at, float wide, float tall) => new(new(at, 600, tall / 2), new(wide, 400, tall));
        Assert.Equal("Accessible", Run([Off(480, 16, 100) with { Solid = true }, Off(504, 32, 50)], w).Short);
        Assert.Equal("NotAssessed NpcWayRoundUnmeasured", Run([Wall(end: 500) with { Own = true }, Step(100, 500) with { Solid = true }], w).Short);
        Withheld(Run([Wall(end: 500) with { Own = true }, Step(end: 500)], w));
    }

    /// <summary>A box across the only way, then the same box out of the way, then none.</summary>
    [Theory, MemberData(nameof(Ways))]
    public void A_box_across_the_only_way_leaves_the_use_open_and_one_beside_it_does_not(float turn, float x, float y, float ix, float iy)
    {
        var w = (turn, x, y, ix, iy);
        Withheld(Run([Across(0, 120)], w));
        Assert.Equal("Accessible", Run([new(new(200, 200, 60), new(32, 300, 120))], w).Short);
        Assert.Equal("Accessible", Run([], w).Short);
    }

    /// <summary>A low box on the floor and one on top of it. Both solid they are one step, and with neither the way is clear; with the upper one alone solid it hangs in the way. That third answer is why the walk is
    /// credited with no way that crosses such a box at any height.</summary>
    [Fact]
    public void A_box_on_a_low_box_is_not_answered_by_all_solid_and_none()
    {
        Assert.Equal("Accessible", Run([Across(0, 30, true), Across(30, 50, true)]).Short);
        Assert.NotEqual("Accessible", Run([Across(30, 50, true)]).Short);
        Assert.Equal("Accessible", Run([]).Short);
        Withheld(Run([Across(0, 30), Across(30, 50)]));
    }

    /// <summary>A box sunk in the floor across the only way, its top a little above the walking ground. Up to the strict end of npc.float-wall no solid of any shape stops the strict body there, so the answer does not
    /// rest on the box; above that it is met, though a solid so low is a step.</summary>
    [Theory]
    [InlineData(-5, false, true)] [InlineData(0.7f, false, true)] [InlineData(3.4f, false, true)] [InlineData(0, true, true)] [InlineData(1, true, false)] [InlineData(12, true, false)]
    public void A_box_flush_with_the_walking_ground_is_not_met(float at, bool overWall, bool clear)
    {
        float top = at + (overWall ? Scene.Calibration(Cal.Test).ForVerdict(AccessBehaviours.NpcFloatWall).Band.Strict!.Value : 0);
        Assert.Equal("Accessible", Run([Across(top - 25, top, true)]).Short);
        var x = Run([Across(top - 25, top)]); if (clear) Assert.Equal("Accessible", x.Short); else Withheld(x);
        // deep enough that the body sees only its top
        Thing deep = new(new(500, 384, top - 12.5f), new(150, 832, 25)); var y = Run([deep]); if (clear) { Assert.Equal("Accessible", y.Short); Assert.Equal("Accessible", Run([deep with { Solid = true }]).Short); } else Withheld(y);
    }

    /// <summary>A flush box under an overhead that leaves room from the walking ground (136 units are needed) and not from the box's top: the smaller clearance decides. A settled solid of that height is read from the
    /// walking ground alone, which is the check as it stands and is held here so that a change of it is seen.</summary>
    [Theory, InlineData(140, false), InlineData(150, true)]
    public void Head_room_over_a_flush_box_is_read_from_its_top_too(float underside, bool clear)
    {
        Thing over = Across(underside, underside + 20, true), low = Across(0, 10);
        Assert.Equal("Accessible", Run([over], cal: HeadRoom.Given()).Short);
        Assert.Equal("Accessible", Run([over, low with { Solid = true }], cal: HeadRoom.Given()).Short);
        var x = Run([over, low], cal: HeadRoom.Given()); if (clear) Assert.Equal("Accessible", x.Short); else Withheld(x);
    }

    /// <summary>The same with neither settled: each box alone leaves the use clear, and the two together may leave 130 units where 136 are needed.</summary>
    [Theory, InlineData(140, false), InlineData(150, true)]
    public void Head_room_over_a_flush_box_counts_an_unsettled_box_overhead(float underside, bool clear)
    {
        Thing over = Across(underside, underside + 20), low = Across(0, 10);
        Assert.Equal("Accessible", Run([over], cal: HeadRoom.Given()).Short); Assert.Equal("Accessible", Run([low], cal: HeadRoom.Given()).Short);
        var x = Run([over, low], cal: HeadRoom.Given()); if (clear) Assert.Equal("Accessible", x.Short); else Withheld(x, 1);
    }

    /// <summary>The same pair on the straight way alone, with room to go round it: an NPC the box and the overhead may stop there was not measured to take the way round, so the use is no more clear than with the pair right across.</summary>
    [Theory, InlineData(140, false, false)] [InlineData(140, true, false)] [InlineData(150, false, true)]
    public void Head_room_over_a_flush_box_on_the_straight_way_counts_where_there_is_a_way_round(float underside, bool bothUnsettled, bool clear)
    {
        Thing over = new(new(496, 384, underside + 10), new(12, 200, 20), !bothUnsettled), low = new(new(496, 384, 5), new(12, 200, 10));
        Assert.Equal("Accessible", Run([over], cal: HeadRoom.Given()).Short); Assert.Equal("Accessible", Run([low], cal: HeadRoom.Given()).Short);
        var x = Run([over, low], cal: HeadRoom.Given()); if (clear) Assert.Equal("Accessible", x.Short); else Withheld(x, bothUnsettled ? 1 : 0);
    }

    /// <summary>A wall 100 high that ends at 500, with a way round it, and against it something of one height that ends there too: nothing, a solid, or a box nobody measured. What each gives, and by whom the wall was put there, is told apart.
    /// With a mod's wall the way round it is not measured, whatever stands before it. With the master's own wall a solid 50 high takes nothing from the walk and an unsettled box of that height does: a way is credited only where no such box
    /// is met, one low enough to step over as well. That is a limit of this check, and no finding about the way round. A mod's solid 100 high before the master's wall is itself what the way round is not measured for.</summary>
    [Theory, MemberData(nameof(Ways))]
    public void What_stands_before_a_wall_with_a_way_round_is_told_apart_by_kind_height_and_owner(float turn, float x, float y, float ix, float iy)
    {
        var w = (turn, x, y, ix, iy);
        foreach (bool own in new[] { true, false })
        {
            string At(string what, params Thing[] more) { var u = Run([Wall(end: 500) with { Own = own }, .. more], w); output.WriteLine($"Y500 turn {turn} {(own ? "master" : "mod")} wall, {what}: {u.Short}, rows {u.Rows}, warnings {u.Warnings}"); return u.Short; }
            string without = own ? "Accessible" : "NotAssessed NpcWayRoundUnmeasured";
            Assert.Equal((without, without, own ? "NotAssessed NpcBoxUnsettled" : without), (At("nothing"), At("solid 50", Step(50, 500) with { Solid = true }), At("unsettled 50", Step(50, 500))));
            Assert.Equal(("NotAssessed NpcWayRoundUnmeasured", own ? "NotAssessed NpcBoxUnsettled" : without), (At("solid 100", Step(100, 500) with { Solid = true }), At("unsettled 100", Step(100, 500))));
        }
    }

    /// <summary>The room with boxes standing is laid over the room without them. Beside a box and far from one it says what the same room built from nothing says: what stops either body at a place and on a line, what stands
    /// across a way, and what is reached.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void A_room_laid_over_the_bare_one_answers_as_one_built_from_nothing(bool headRoom)
    {
        using var s = new Scene("Auh"); var m = s.F.Master; var room = s.F.Room("Room"); m.Solid(room, new(Size / 2, Size / 2, -16), new(Size, Size, 16)); m.Navmesh(room, NavShape.Grid(0, 0, Size, Size, 0, 64)); var mod = s.F.Plugin("Mod"); var bare = s.F.BareStatic("Bare");
        mod.Solid(room, new(200, 200, 0), new(40, 40, 120)); mod.Solid(room, new(496, 300, 0), new(30, 60, 120)); mod.Solid(room, new(640, 500, 140), new(60, 60, 20)); mod.Solid(room, new(300, 600, 0), new(80, 16, 30));
        mod.Marker(room, bare, new(496, 380, 60), new(12, 200, 120)); mod.Marker(room, bare, new(640, 500, 5), new(80, 80, 10)); mod.Marker(room, bare, new(300, 620, 6), new(60, 60, 12), null, new(0.2f, 0, 0.5f)); mod.Marker(room, bare, new(120, 640, 40), new(50, 50, 50), sphere: true);
        var input = s.Input(Cal.Test, [m, mod]); if (headRoom) input = input with { Calibration = HeadRoom.Given() };
        var without = input.Scenes!.Build(AccessArms.Combined, []).View!.Scene(room.Cell.ToString())!; var with = without.WithBoxesStanding(); Assert.Equal(4, with.BoxesStanding.Count);
        var who = new AccessNpcWalker(headRoom ? new AccessBand(128, false, 136, true) : null);
        var under = new AccessNpcGround(without, input.Calibration, who); var laid = new AccessNpcGround(under, with, new AccessNpcMoveStore(with, input.Calibration)); var whole = new AccessNpcGround(with, input.Calibration, who);
        Assert.Equal(whole.Samples, laid.Samples); int near = 0, far = 0, stops = 0; var all = whole.Samples;
        bool Near(Vector3 p) => with.UnsettledBoxes.Any(b => Vector2.Distance(new(p.X, p.Y), new(b.Middle.X, b.Middle.Y)) < 140);
        foreach (var pass in new[] { AccessPass.Strict, AccessPass.Generous })
        {
            for (int i = 0; i < all.Count; i += 3)
            {
                var p = all[i].P; if (Near(p)) near++; else far++;
                var at = whole.StoppersAt(p, pass).Order().ToList(); if (at.Any(with.BoxesStanding.Contains)) stops++;
                Assert.True(at.SequenceEqual(laid.StoppersAt(p, pass).Order()), $"what stops a {pass} body at {p}");
                foreach (var to in all.Where(x => x.I - all[i].I is 0 or 1 && x.J - all[i].J is 0 or 1 && x.P != p))
                    Assert.True(whole.StoppersOn(p, to.P, pass).Order().SequenceEqual(laid.StoppersOn(p, to.P, pass).Order()), $"what stops a {pass} body from {p} to {to.P}");
            }
            foreach (int from in new[] { 0, all.Count / 2, all.Count - 1 }) Assert.True(whole.Reach([from], pass).Order().SequenceEqual(laid.Reach([from], pass).Order()), $"what a {pass} body reaches from {all[from].P}");
        }
        int across = 0;
        for (int i = 0; i < all.Count; i += 37)
            foreach (var to in new[] { new Vector3(800, 380, 0), new Vector3(60, 700, 0) })
            {
                var by = whole.Across([all[i].P, to], null, true)!; if (by.Any(x => with.BoxesStanding.Contains(x.Object))) across++;
                Assert.True(by.Order().SequenceEqual(laid.Across([all[i].P, to], null, true)!.Order()), $"what stands across the way from {all[i].P} to {to}");
            }
        output.WriteLine($"{near} places near a box, {far} far from one, {stops} where one stops the body, {across} ways one stands across"); Assert.True(near > 100 && far > 100 && stops > 20 && across > 5);
    }

    /// <summary>An overhead on a post at exactly the head room walked under (136 units), walked under beside the post, and a sill 10 units high that touches the post: by the rule for solids the three are one shape, which stops the body where neither the sill nor the
    /// arch alone does. With an unsettled sill it is stopped there as well, and the sill is what is named.
    /// At 150 units the lintel is above everything a run holds, so nothing joins it to the sill and the body passes with each of the three.</summary>
    [Theory, InlineData("none", 136, false), InlineData("solid", 136, true), InlineData("unsettled", 136, true), InlineData("none", 150, false), InlineData("solid", 150, false), InlineData("unsettled", 150, false)]
    public void A_flush_box_that_joins_an_arch_is_judged_as_a_solid_there(string sill, int lintel, bool stops)
    {
        using var s = new Scene("Aug"); var m = s.F.Master; var room = s.F.Room("Room"); m.Navmesh(room, NavShape.Grid(0, 0, Size, Size, 0, 64)); var mod = s.F.Plugin("Mod");
        mod.Solid(room, new(496, 360, lintel), new(12, 112, 20)); mod.Solid(room, new(496, 404, 0), new(12, 24, lintel));
        if (sill == "solid") mod.Solid(room, new(496, 360, 0), new(12, 112, 10)); else if (sill == "unsettled") mod.Marker(room, s.F.BareStatic("Bare"), new(496, 360, 5), new(12, 112, 10));
        var input = s.Input(Cal.Test, [m, mod]) with { Calibration = HeadRoom.Given() }; var scene = input.Scenes!.Build(AccessArms.Combined, []).View!.Scene(room.Cell.ToString())!.WithBoxesStanding();
        var g = new AccessNpcGround(scene, input.Calibration, new AccessNpcWalker(new AccessBand(128, false, 136, true)));
        var by = g.RunsAt(new(496, 385, 0), AccessPass.Strict, null, 4).Where(r => r.Stops).SelectMany(r => r.Named).ToList();
        Assert.Equal(stops, by.Count > 0); if (sill == "unsettled" && stops) Assert.Contains(scene.UnsettledBoxes[0].Ref, by);
    }

    /// <summary>The same arch over a sill whose top is level with the walking ground: what hangs over the sill is as high from its top as from the ground, so only the joining of the sill, the post on it and the lintel into one shape stops the body.
    /// A settled and an unsettled sill are answered alike. A sill that ends 8 units short of the post is joined to nothing, and the body passes.</summary>
    [Theory, InlineData("none", true, false), InlineData("solid", true, true), InlineData("unsettled", true, true), InlineData("solid", false, false), InlineData("unsettled", false, false)]
    public void A_sill_level_with_the_ground_stops_the_body_only_by_joining_the_arch(string sill, bool touches, bool stops)
    {
        using var s = new Scene("Auj"); var m = s.F.Master; var room = s.F.Room("Room"); m.Navmesh(room, NavShape.Grid(0, 0, Size, Size, 0, 64)); var mod = s.F.Plugin("Mod");
        mod.Solid(room, new(496, 360, 136), new(12, 112, 20)); mod.Solid(room, new(496, 404, 0), new(12, 24, 136));
        float to = touches ? 416 : 384, y = (304 + to) / 2, deep = to - 304;
        if (sill == "solid") mod.Solid(room, new(496, y, -10), new(12, deep, 10)); else if (sill == "unsettled") mod.Marker(room, s.F.BareStatic("Bare"), new(496, y, -5), new(12, deep, 10));
        var input = s.Input(Cal.Test, [m, mod]) with { Calibration = HeadRoom.Given() }; var scene = input.Scenes!.Build(AccessArms.Combined, []).View!.Scene(room.Cell.ToString())!.WithBoxesStanding();
        var g = new AccessNpcGround(scene, input.Calibration, new AccessNpcWalker(new AccessBand(128, false, 136, true)));
        var by = g.RunsAt(new(496, 380, 0), AccessPass.Strict, null, 4).Where(r => r.Stops).SelectMany(r => r.Named).ToList();
        Assert.True(stops == by.Count > 0, $"stopped by {by.Count} object(s)"); if (sill == "unsettled" && stops) Assert.Contains(scene.UnsettledBoxes[0].Ref, by);
    }

    /// <summary>A solid overhead that is walked under from the floor, and a low box under it an NPC would have to stand on.</summary>
    [Fact]
    public void A_low_box_under_a_solid_overhead_leaves_the_use_open()
    {
        Assert.Equal("Accessible", Run([Across(150, 170, true)], cal: HeadRoom.Given()).Short);
        Withheld(Run([Across(150, 170, true), Across(0, 40)], cal: HeadRoom.Given()));
    }

    /// <summary>Whether the game scales such a box is not known. The marker stands on the side away from the guest; the box's near face is 40 units from its middle at its own size.
    /// Between the two sizes the use is open, beyond both it is clear.</summary>
    [Theory]
    [InlineData(0.5f, 55, true)] [InlineData(0.5f, 100, false)] [InlineData(2f, 90, true)] [InlineData(2f, 135, false)]
    public void A_scaled_box_may_have_either_size(float scale, float away, bool open)
    {
        var x = Run([new(At + new Vector3(-away, 0, 60), new(80, 80, 120), Scale: scale)]);
        if (open) Withheld(x); else Assert.Equal("Accessible", x.Short);
    }

    /// <summary>A long box turned 45 degrees: the way passes its upright bounds and not the box.</summary>
    [Fact]
    public void The_box_is_taken_as_it_is_turned()
    {
        var off = new Vector3(-1, 1, 0) / MathF.Sqrt(2);
        Assert.Equal("Accessible", Run([new(At + off * 50 + new Vector3(0, 0, 60), new(240, 12, 120), Yaw: -45 * Deg)]).Short);
        Withheld(Run([new(At + off * 10 + new Vector3(0, 0, 60), new(240, 12, 120), Yaw: -45 * Deg)]));
    }

    /// <summary>One box shuts the way beside the guest, another stands beside the target and shuts nothing: the one that does it is named, whichever comes first in the room.</summary>
    [Fact]
    public void The_box_named_is_the_one_the_answer_turns_on()
    {
        Thing shuts = Across(0, 120, x: 560), idle = new(At + new Vector3(-90, 0, 60), new(20, 20, 120));
        var one = Run([shuts, idle]); Withheld(one, 0); Assert.False(one.Names(1), one.Line);
        var two = Run([idle, shuts]); Withheld(two, 1); Assert.False(two.Names(0), two.Line);
        Assert.Equal(one.Line, two.Line);
    }

    /// <summary>Two boxes one behind the other, either of which shuts the way: neither alone decides it, so both are named, and one that shuts nothing is not.</summary>
    [Fact]
    public void Boxes_that_only_together_decide_it_are_named_together()
    {
        Thing a = Across(0, 120, x: 480), b = Across(0, 120, x: 550), idle = new(At + new Vector3(-90, 0, 60), new(20, 20, 120));
        var x = Run([a, b, idle]); Withheld(x, 0); Assert.True(x.Names(1), x.Line); Assert.False(x.Names(2), x.Line);
        Assert.Contains("boxes", x.Use.Outcome.Reason!.Parts["boxes"], StringComparison.Ordinal);
    }

    /// <summary>A wall takes the use away; with a box standing behind it as well, taking the wall out is not shown to give it back. The loss stands, and the repair is not listed.</summary>
    [Fact]
    public void A_repair_proved_only_without_the_box_is_not_listed()
    {
        var alone = Run([Wall(256)]); Assert.Equal("Lost", alone.Short); Assert.Contains(alone.Use.Repairs, r => r.Strength == RepairStrength.Proved);
        var x = Run([Wall(256), Across(0, 200, x: 560)]); Assert.Equal("Lost", x.Short); Assert.Empty(x.Use.Repairs); Assert.Empty(x.Use.Needed);
        output.WriteLine(x.Use.Search!.StoppedAt!.Sentence); Assert.Equal(NotAssessedCode.RepairBoxUnsettled, x.Use.Search.StoppedAt.Code); Assert.Contains(x.Boxes[0], x.Use.Search.StoppedAt.Parts["boxes"], StringComparison.Ordinal);
    }

    /// <summary>With the box standing the search tries changes it does not try without it. The setup a set of changes is put back in is asked for with those changes, and never by its name alone: that asks for a setup nobody has, and
    /// the answer, that it could not be built, would be given to a later use that tries the same changes.</summary>
    [Fact]
    public void A_setup_with_changes_put_back_is_never_asked_for_without_them()
    {
        var builds = new List<(string Arm, int Undone)>(); Assert.Equal("Lost", Run([Wall(256), Across(0, 200, x: 560)], builds: builds).Short);
        foreach (var b in builds) output.WriteLine($"{b.Undone} put back: {b.Arm.Replace('\n', ' ')}");
        Assert.Contains(builds, b => b.Undone > 0); Assert.DoesNotContain(builds, b => b.Undone == 0 && b.Arm.Contains("|undo|", StringComparison.Ordinal));
    }

    /// <summary>What a use rests on does not hang on which uses were judged before it. The far marker needs both walls gone, with or without the box, so its search registers that pair of changes; the near one needs one wall gone,
    /// and the pair is tried for it only with the box standing. Judged alone and judged after the far one, the near marker's use rests on the same setups and rooms and has the same row.</summary>
    [Fact]
    public void What_a_use_rests_on_is_the_same_alone_and_after_another_use()
    {
        (List<string> Judged, List<(string, string)> On, string Row) Near(bool farToo)
        {
            using var s = new Scene("Auo"); var m = s.F.Master; var room = s.F.Room("Room"); m.Solid(room, new(Size / 2, Size / 2, -16), new(Size, Size, 16)); m.Navmesh(room, NavShape.Grid(0, 0, Size, Size, 0, 64));
            FormKey idle = s.F.IdleMarker("Idle"), bare = s.F.BareStatic("Bare");
            var far = m.Place(room, farToo ? idle : bare, new(128, 392, 0)); var near = m.Place(room, idle, At); m.Actor(room, s.F.Npc("Guest").Npc, Guest);
            var mod = s.F.Plugin("Mod"); mod.Solid(room, new(480, 384, 0), new(16, 832, 256)); mod.Solid(room, new(256, 384, 0), new(16, 832, 256)); mod.Marker(room, bare, new(560, 384, 100), new(12, 832, 200));
            // each use is judged twice: the check compares its table with a walk from every start
            var judged = new List<string>(); var on = new List<(string, string)>();
            var r = NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod]), new NpcAccessOptions { RestsOn = (u, its) => { judged.Add(u.Target); if (u.Target == near.Key.ToString()) on.AddRange(its); } });
            foreach (var u in r.Uses) output.WriteLine($"{(u.Use.Target == far.Key.ToString() ? "far" : "near")} {u.Outcome.Kind} {u.Repairs.Count} {u.Search?.StoppedAt?.Code}");
            foreach (var (arm, _) in on) output.WriteLine($"  near rests on {arm.Replace('\n', ' ')}");
            return (judged.Select(k => k == far.Key.ToString() ? "far" : "near").Distinct().ToList(), on, AccessJson.Write(r.Uses.Single(u => u.Use.Target == near.Key.ToString())));
        }
        var (alone, after) = (Near(false), Near(true));
        Assert.Equal(["near"], alone.Judged); Assert.Equal(["far", "near"], after.Judged);
        Assert.True(alone.On.SequenceEqual(after.On), $"alone it rests on {alone.On.Distinct().Count()} setups and rooms, after another use on {after.On.Distinct().Count()}"); Assert.Equal(alone.Row, after.Row);
    }

    /// <summary>What each part of a use's row is where the use is withheld for a box. A part added later fails here until it is decided.</summary>
    [Fact]
    public void A_withheld_use_carries_nothing_the_walk_without_the_box_found()
    {
        string[] whose = ["Use", "Cell", "EvidenceClass", "OriginName", "TargetName", "PlaceName", "TargetPlugin", "SpeaksFor", "SpeaksForNotRead", "SpeaksForPossible", "FactionMembersRead", "CreaturesNotJudged",
                          "MannequinsNotJudged", "DeadNotJudged", "HeadRoom", "Users", "Furniture"];                                                                          // who and what is asked about, from the records
        string[] said = ["Outcome", "Assessment"];                                                                                                     // the withheld answer
        string[] none = ["BySetup", "Repairs", "Needed", "Search", "Notes", "WorkedTogether", "PreviousState", "ObstacleDepth", "WalkedPastHeadRoom", "WayNotProved", "Comparisons", "ReachedFrom", "DependsOn",
                         "Covers", "NotTraced", "NamedElsewhere", "NotReachedFrom", "StartsNotOneNpc", "UsersNotReaching", "DoorsNotInEveryCombination"];                                                                                     // what a walk found
        var parts = typeof(AccessUseResult).GetProperties().Where(p => p.CanWrite).ToDictionary(p => p.Name);
        Assert.Equal(parts.Keys.Order(StringComparer.Ordinal), whose.Concat(said).Concat(none).Order(StringComparer.Ordinal));
        AccessUseResult clear = Run([]).Use, open = Run([Across(0, 120)]).Use, lost = Run([Wall(256)]).Use, stepped = Run([Wall(), Step()]).Use;
        Assert.NotEmpty(clear.ReachedFrom); Assert.NotEmpty(lost.Repairs); Assert.NotEmpty(lost.Comparisons);
        foreach (var u in new[] { open, stepped })
        {
            foreach (var n in whose) Assert.True(AccessJson.Write(parts[n].GetValue(clear)) == AccessJson.Write(parts[n].GetValue(u)), n);
            foreach (var n in none) Assert.True(parts[n].GetValue(u) is null or System.Collections.ICollection { Count: 0 }, n);
            Assert.Equal((AccessOutcomeKind.NotAssessed, AccessAssessment.Unassessed), (u.Outcome.Kind, u.Assessment));
        }
    }

    [Fact]
    public void The_same_seat_entry_is_recorded_even_when_a_box_leaves_the_walk_open()
    {
        var clear = Run([], seat: true).Use;
        Assert.Equal(AccessOutcomeKind.Accessible, clear.Outcome.Kind);
        Assert.True(clear.Furniture?.Holds(AccessActions.Sit));
        var open = Run([Across(0, 120)], seat: true);
        Withheld(open);
        Assert.Empty(open.Use.ReachedFrom);
        Assert.Equal(AccessJson.Write(clear.Furniture!), AccessJson.Write(open.Use.Furniture!));
    }

    /// <summary>A warning rechecked after the wall is moved away: with an unsettled box now across the way the use is not said to work again, by the saved file or by the recheck; without the box it is.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void A_recheck_does_not_pass_a_use_that_is_clear_only_without_the_box(bool box)
    {
        using var s = new Scene("Aud"); var m = s.F.Master; var room = s.F.Room("Room"); m.Solid(room, new(Size / 2, Size / 2, -16), new(Size, Size, 16)); m.Navmesh(room, NavShape.Grid(0, 0, Size, Size, 0, 64));
        s.Focus(m.Place(room, s.F.IdleMarker("Idle"), At)); m.Actor(room, s.F.Npc("Guest").Npc, Guest);
        var mod = s.F.Plugin("Mod"); var wall = mod.Solid(room, new(480, 384, 0), new(16, 832, 256));
        var fix = s.F.Plugin("Fix", m, mod); fix.Move(wall, new(480, 3000, 0)); if (box) fix.Marker(room, s.F.BareStatic("Bare"), new(496, 384, 60), new(12, 832, 120));
        var before = s.Run(Cal.Test, [m, mod]); Assert.NotEmpty(before.Join.Warnings);
        var after = AccessJson.Read<AccessCheckResult>(AccessJson.Write(NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod, fix]))));
        var use = Assert.Single(after.Uses, u => s.InFocus(u.Use.Target) && u.Use.OriginOrPackage is null);
        Assert.Equal(box ? AccessOutcomeKind.NotAssessed : AccessOutcomeKind.Accessible, use.Outcome.Kind); Assert.Equal(box, use.ReachedFrom.Count == 0);
        Assert.DoesNotContain(after.Measurements, x => box && AccessIdentity.Same.Equals(x.UseKey, AccessIdentity.Use(use.Use)));
        var rec = AccessRecheck.Of(before.Join, after, null, fixPlugins: [fix.FileName]); output.WriteLine(s.RenderRecheck(before, rec));
        Assert.Null(rec.Refusal); Assert.All(rec.Rows.Values, r => Assert.Equal(box ? UseStatus.NotMeasured : UseStatus.WorksAgain, r.Use)); Assert.All(rec.Warnings, w => Assert.Equal(box ? 0 : 1, w.UsesWorkAgain));
    }

    /// <summary>The chair's owner comes from the cellar next door, where an unsettled box shuts the way or stands aside: the use in the hall is judged by it, and is judged again when the box in the cellar has moved.</summary>
    [Fact]
    public void A_box_in_another_room_on_the_way_is_part_of_what_the_use_rests_on()
    {
        using var store = new AccessSavedRunTests.StoreDir();
        (string Said, bool Reused) Once(float along)
        {
            using var h = new Hall("Aue", float.NaN);
            h.M.Actor(h.Room, h.Person("NordRace g"), new(850, 256, 0)); var npc = h.S.F.Npc("Owner", h.Chair).Npc; h.Record(npc).Race.SetTo(FormKey.Factory("013746:Skyrim.esm")); h.Record(npc).Height = 1; AccessPossibleNpcsTests.Own(h, npc);
            var cellar = h.S.F.Room("Cellar"); h.M.Floor(cellar, 0, 0, 304, 272);
            var (there, _) = h.M.LoadDoors(cellar, new(16, 136, 0), 0, new(64, 136, 0), h.Room, new(500, 40, 0), 0, new(500, 100, 0));
            h.M.Navmesh(cellar, NavShape.Grid(0, 0, 304, 272, 0).DoorAt(new Vector2(32, 136), there.Key)); string owner = h.M.Actor(cellar, npc, new(272, 136, 0)).Key.ToString();
            h.Bar.Marker(cellar, h.S.F.BareStatic("Bare"), new(150, 136 + along, 60), new(12, 300, 120));
            var ran = AccessS2ReuseTests.Run(h.S, [h.M, h.Bar], store); var u = Assert.Single(ran.Result.Uses, x => h.S.InFocus(x.Use.Target) && x.Use.ActorOrClass == owner);
            output.WriteLine($"{u.Outcome.Kind} {u.Outcome.Reason?.Sentence}");
            return ($"{u.Outcome.Kind} {u.Outcome.Reason?.Code} {u.Outcome.Reason?.Parts.GetValueOrDefault("place")}".TrimEnd(), ran.Of(h.Room.Cell.ToString()).Reused);
        }
        Assert.Equal(("NotAssessed NpcBoxUnsettled AueCellar", false), Once(0)); Assert.True(Once(0).Reused);
        Assert.Equal(("Accessible", false), Once(1000));
    }

    /// <summary>One selected mod adds two markers and another shuts the room with a wall. Without the wall the markers were within reach, unless a box across the room, of a mod that is not selected, is solid: only then does the check ask for the setup of the markers' mod with its masters alone.
    /// An object of which the records of that setup alone do not decide whether it is there is part of what both uses rest on, the one judged first and the one judged after it. Settled there, the box is all that is said, and without the box the loss stands.</summary>
    [Theory, InlineData(true, true, "NotAssessed ObjectPresenceUnread")] [InlineData(true, false, "NotAssessed NpcBoxUnsettled")] [InlineData(false, true, "Lost")]
    public void A_setup_read_only_with_the_box_standing_is_part_of_what_every_use_rests_on(bool box, bool undecided, string said)
    {
        using var s = new Scene("Aur"); var m = s.F.Master; var hall = s.L(s.F.Room("Room")); s.L(m.Solid(hall, new(Size / 2, Size / 2, -16), new(Size, Size, 16)), "floor"); m.Navmesh(hall, NavShape.Grid(0, 0, Size, Size, 0, 64));
        s.L(m.Actor(hall, s.F.Npc("Guest").Npc, Guest), "guest");
        var crate = s.L(m.Solid(hall, new(700, 60, 0), new(16, 16, 16)), "crate"); if (undecided) AccessRealScenesTests.Hang(m, crate, new FormKey(m.Key, 0xDEAD));
        var other = s.F.Plugin("Other"); s.NotSelected.Add(other); other.Move(crate, crate.Position + new Vector3(4, 0, 0));
        if (box) s.L(other.Marker(hall, s.F.BareStatic("Bare"), new(560, 384, 60), new(12, 832, 120)), "box");
        var mod = s.F.Plugin("Mod"); for (int i = 0; i < 2; i++) s.Focus(s.L(mod.Place(hall, s.F.IdleMarker("Idle" + i), At - new Vector3(80 * i, 0, 0)), "idle" + i));
        var shut = s.F.Plugin("Shut"); s.L(shut.Solid(hall, new(480, 384, 0), new(16, 832, 100)), "wall");
        var uses = NpcAccessCheck.Run(AccessRealScenesTests.RealInput(s, [m, other, mod, shut])).Uses.Where(u => s.InFocus(u.Use.Target) && u.Use.OriginOrPackage is null).ToList();
        foreach (var u in uses) output.WriteLine($"{s.Sub(u.Use.Target)} {u.Outcome.Kind} {s.Sub(u.Outcome.Reason?.Sentence ?? "")}");
        Assert.Equal([said, said], uses.Select(u => $"{u.Outcome.Kind} {u.Outcome.Reason?.Code}".TrimEnd()));
    }

    /// <summary>The table speaks of the four marker forms and of acoustic spaces, and of nothing else.</summary>
    [Fact]
    public void Every_base_the_table_speaks_of_is_a_reserved_marker_or_an_acoustic_space()
    {
        var (table, _) = PrimitiveSolidity.ReadFile(Path.Combine(SkyWright.Engine.Tests.Access.Contracts.AccessTestCalibrationGuardTests.BuildData(), PrimitiveSolidity.FileName));
        string[] acoustic = ["0FF495:Skyrim.esm", "02B961:Skyrim.esm"];
        var bases = table.Where(m => m.Kind == "base").Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Assert.Equal(PrimitiveSolidity.ReservedMarkers.Concat(acoustic).Order(StringComparer.OrdinalIgnoreCase), bases.Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(["AcousticSpace"], table.Where(m => m.Kind == "baseType").Select(m => m.Value).Distinct());
    }

    /// <summary>A sound's box stays no body and is no unsettled box; the same box on a base no plugin defines is one.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public void A_sounds_box_is_no_unsettled_box(bool sound)
    {
        var scene = AccessSceneBuilder.Build(FormKey.Factory("000800:A.esp"), "combined",
            [new(new PlacedRef(FormKey.Factory("000802:A.esp"), "PlacedObject", null, new Vec3(0, 0, 0), new Vec3(0, 0, 0), 1, FormKey.Factory("000801:A.esp"), false, false, false, Primitive: new("Box", new Vec3(240, 12, 120))),
                 "A.esp", null, true, true, null) { NoBody = sound }], [], [], path => new AccessShapeRead(path, null, null, null, "it is in no mod"), new AccessSceneBuilder.Options(CollisionLayers.IsActorSolid, new CollisionLayerTable(), []));
        Assert.Equal(sound ? 0 : 1, scene.UnsettledBoxes.Count); Assert.Empty(scene.Collision.Triangles);
        if (!sound) Assert.Equal(AccessBoxUnknown.BaseNotFound, scene.UnsettledBoxes[0].Why);
    }

    [Fact]
    public void A_sphere_is_said_to_be_a_sphere()
    {
        // the marker stands in a corner of the box round the sphere: 139 units from its middle, the nearest of the body 105, against a radius of 100
        Thing At(float off) => new(AccessUnsettledBoxTests.At + new Vector3(-off, off, 0), new(200, 200, 200), Sphere: true);
        Assert.Equal("Accessible", Run([At(98)]).Short);
        Withheld(Run([At(98) with { Sphere = false }]));
        var x = Run([At(60)]); Withheld(x);
        Assert.StartsWith("the invisible sphere ", x.Use.Outcome.Reason!.Parts["boxes"], StringComparison.Ordinal);
        Assert.DoesNotContain("box", x.Use.Outcome.Reason.StillOpen, StringComparison.Ordinal);
    }

    /// <summary>Two spheres over the way, either of which shuts it: both are named, and with one gone the other alone still leaves the use open.</summary>
    [Fact]
    public void Each_of_two_spheres_alone_leaves_the_use_open()
    {
        Thing a = new(At + new Vector3(-40, 40, 0), new(200, 200, 200), Sphere: true), b = new(At + new Vector3(40, 60, 0), new(220, 220, 220), Sphere: true);
        var both = Run([a, b]); Withheld(both, 0); Assert.True(both.Names(1), both.Line); Assert.StartsWith("the invisible spheres ", both.Use.Outcome.Reason!.Parts["boxes"], StringComparison.Ordinal);
        Withheld(Run([a])); Withheld(Run([b])); Assert.Equal("Accessible", Run([]).Short);
    }

    /// <summary>A marker with a sphere of its own, as the two in High Hrothgar are, that is itself where the NPC is sent: with no other object in the room the use rests on whether that sphere is solid.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void A_target_with_an_unsettled_volume_of_its_own_is_open(bool volume)
    {
        using var s = new Scene("Auf"); var m = s.F.Master; var room = s.F.Room("Room"); m.Solid(room, new(Size / 2, Size / 2, -16), new(Size, Size, 16)); m.Navmesh(room, NavShape.Grid(0, 0, Size, Size, 0, 64));
        var target = volume ? m.Marker(room, s.F.IdleMarker("Idle"), At, new(120, 120, 120), sphere: true) : m.Place(room, s.F.IdleMarker("Idle"), At); s.Focus(target); m.Actor(room, s.F.Npc("Guest").Npc, Guest);
        var mod = s.F.Plugin("Mod"); mod.Solid(room, new Vector3(700, 60, 0), new Vector3(8, 8, 8));
        var use = Assert.Single(NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod])).Uses, u => s.InFocus(u.Use.Target) && u.Use.OriginOrPackage is null); output.WriteLine($"{use.Outcome.Kind} {use.Outcome.Reason?.Sentence}");
        Assert.Equal(volume ? "NotAssessed NpcBoxUnsettled" : "Accessible ", $"{use.Outcome.Kind} {use.Outcome.Reason?.Code}");
    }

    /// <summary>One word for one object: the sentence that says what is not known uses the word of the saved shape, whatever is not known.</summary>
    [Theory, InlineData("Box", "box"), InlineData("PortalBox", "box"), InlineData("Sphere", "sphere"), InlineData("Line", "shape")]
    public void The_word_for_an_object_is_its_shape_throughout(string shape, string word)
    {
        foreach (var why in Enum.GetValues<AccessBoxUnknown>().Where(w => word != "box" || w != AccessBoxUnknown.Shape))
        {
            var b = new AccessUnsettledBox(0, why, shape, null, 5, 0.5f, [], []) { Middle = default, Half = default, Turn = Matrix4x4.Identity };
            Assert.Equal(word, b.Word); string said = AccessSentences.BoxUnknown(b);
            foreach (string other in new[] { "box", "sphere", "shape" }) if (other != word && !(word == "shape" && other == "box")) Assert.DoesNotContain(other, said, StringComparison.Ordinal);
        }
    }

    /// <summary>What is not known of a box comes from its records, one kind for each, and a stated layer of index 0 is not the same as none.</summary>
    [Theory]
    [InlineData(null, null, "Box", 1f, false, AccessBoxUnknown.NotMeasured, "on no collision layer")]
    [InlineData(null, 0u, "Box", 1f, false, AccessBoxUnknown.NotMeasured, "on the collision layer L_UNIDENTIFIED")]
    [InlineData(null, 77u, "Box", 1f, false, AccessBoxUnknown.LayerUnread, "number 77")]
    [InlineData(null, null, "Box", 0.5f, false, AccessBoxUnknown.Scale, "0.5 times its size")]
    [InlineData(null, null, "Sphere", 1f, false, AccessBoxUnknown.Shape, "Nothing measured shows whether it stops NPCs or carries them")]
    [InlineData("gone.nif", null, "Sphere", 1f, false, AccessBoxUnknown.BaseModelUnread, "could not be read")]
    [InlineData(null, null, "Line", 1f, false, AccessBoxUnknown.Shape, "Only the box round this shape")]
    [InlineData(null, null, "Box", 1f, true, AccessBoxUnknown.BaseDeleted, "deleted")]
    public void What_is_not_known_of_a_box_is_said_by_kind(string? model, uint? layer, string shape, float scale, bool deleted, AccessBoxUnknown why, string words)
    {
        var key = FormKey.Factory("000801:A.esp"); var layers = new CollisionLayerTable(); layers.Note(new CollisionLayerTable.Layer(0, FormKey.Factory("000850:A.esp"), "L_UNIDENTIFIED", 0, []));
        AccessScene At(bool present) => AccessSceneBuilder.Build(FormKey.Factory("000800:A.esp"), "combined",
            [new(new PlacedRef(FormKey.Factory("000802:A.esp"), "PlacedObject", null, new Vec3(10, 20, 30), new Vec3(0, 0, 0), scale, key, false, false, false, Primitive: new(shape, new Vec3(240, 12, 120))) { CollisionLayerIndex = layer },
                 "A.esp", new AccessBaseRecord(key, "Static", null, model, false, [], null, "A.esp") { Deleted = deleted }, present, true, null)], [], [],
            path => new AccessShapeRead(path, null, null, null, "it is in no mod"), new AccessSceneBuilder.Options(CollisionLayers.IsActorSolid, layers, []));
        var box = Assert.Single(At(true).UnsettledBoxes);
        Assert.Equal(why, box.Why); Assert.Contains(words, AccessSentences.BoxUnknown(box), StringComparison.Ordinal);
        Assert.Empty(At(true).Collision.Triangles); Assert.Equal(shape == "Sphere" ? 528 : 12, At(true).WithBoxesStanding().Collision.Count);
        Assert.Empty(At(false).UnsettledBoxes);
    }

    /// <summary>Whatever the calibration says of walls, a standing unsettled box stops the strict body and never the one a loss rests on.</summary>
    [Fact]
    public void A_standing_box_never_stops_the_generous_body()
    {
        using var s = new Scene("Auc"); var m = s.F.Master; var room = s.F.Room("Room"); m.Navmesh(room, NavShape.Grid(0, 0, Size, Size, 0, 64));
        var mod = s.F.Plugin("Mod"); mod.Solid(room, new(480, 384, 0), new(16, 832, 100)); mod.Marker(room, s.F.BareStatic("Bare"), new(600, 384, 60), new(32, 832, 120));
        var input = s.Input(Cal.Test, [m, mod]); var scene = input.Scenes!.Build(AccessArms.Combined, []).View!.Scene(room.Cell.ToString())!.WithBoxesStanding();
        var g = new AccessNpcGround(scene, input.Calibration, new AccessNpcWalker((AccessBand?)null));
        int box = Assert.Single(scene.UnsettledBoxes).Ref, wall = scene.Refs.Single(r => r.Shape == AccessShapeState.Read).Index;
        Assert.Equal((true, true), (g.LayerStops(wall, AccessPass.Strict), g.LayerStops(wall, AccessPass.Generous)));
        Assert.Equal((true, false), (g.LayerStops(box, AccessPass.Strict), g.LayerStops(box, AccessPass.Generous)));
        Vector3 a = new(560, 384, 0), b = new(640, 384, 0);
        Assert.Equal([box], g.StoppersOn(a, b, AccessPass.Strict).ToArray()); Assert.Empty(g.StoppersOn(a, b, AccessPass.Generous));
    }
}
