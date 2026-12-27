using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;
using static SkyWright.Engine.Tests.Access.Acceptance.Say;
using Step = SkyWright.Engine.AccessStep;
using Code = SkyWright.Engine.NotAssessedCode;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Plan section 5, "Further fixtures", with the test calibration unless a line says otherwise.

public class AccessFurtherGeometryTests
{
    /// <summary>The unread bridge: the hall's floor leaves out a pit with nothing below, which the master bridges with a
    /// readable slab; a later plugin changes the bridge's base to a static whose model cannot be read (its record bounds are
    /// the slab's). <paramref name="pitWidth"/> 224 is wider than the test calibration's ordinary jump (gap 160), so the bridge
    /// is the only way across; 64 is the jumpable control.</summary>
    internal static (Scene S, FixtureRoom Hall, FixtureRef Chair, FixturePlugin NewBridge, FixtureRef Bridge) BuildUnreadBridge(float pitWidth)
    {
        var s = new Scene(pitWidth > 160 ? "Af1" : "Af1j");
        float x0 = 544 - pitWidth / 2, x1 = 544 + pitWidth / 2;
        var hall = s.BuildHall(pitX: (x0, x1));
        var bridge = s.L(s.F.Master.Floor(hall, x0, 0, x1, Scene.HallY, 0, 8), "bridge");
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var p = s.F.Plugin("NewBridge");
        var rebased = p.Rebase(bridge, s.F.UnreadStatic("NewBridge", (new Vector3(-pitWidth / 2, -256, -8), new Vector3(pitWidth / 2, 256, 0))));
        return (s, hall, chair, p, rebased);
    }

    [Fact]
    public void An_unread_bridge_over_a_pit_wider_than_a_jump_is_named_for_the_player() =>
        An_unread_bridge_over_a_pit_wider_than_a_jump_is_named_for_the_player_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void An_unread_bridge_over_a_pit_wider_than_a_jump_is_named_for_the_player_player_half() =>
        An_unread_bridge_over_a_pit_wider_than_a_jump_is_named_for_the_player_in(Half.Both);

    static void An_unread_bridge_over_a_pit_wider_than_a_jump_is_named_for_the_player_in(Half half)
    {
        var (s, _, chair, p, rebased) = BuildUnreadBridge(224);
        using var _s = s;
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        // NPCs: the navmesh over the pit is the master's and unchanged, and the bridge's model says nothing about walking ground
        if (half == Half.Npc) { s.CheckNoNpcLoss(run, judged: ["NPC-ACCESS|sit|chair01|npcs-in-room|-: Accessible at Completion"]); return; }
        s.Check(new Expect().Warnings(0)
                 .Player(1, (1, NA(Step.StanceReached, Code.ShapeUnread, ("object", s.Name(rebased)), ("file", "af1\\unread_newbridge.nif"),
                                    ("why", NotAssessedReason.WhyNoFile), ("target", s.Name(chair))))),
                run, Show.Warnings | Show.PlayerUses);
    }

    [Fact]
    public void Over_a_pit_the_player_can_jump_the_unread_bridge_does_not_withhold_the_use() =>
        Over_a_pit_the_player_can_jump_the_unread_bridge_does_not_withhold_the_use_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void Over_a_pit_the_player_can_jump_the_unread_bridge_does_not_withhold_the_use_player_half() =>
        Over_a_pit_the_player_can_jump_the_unread_bridge_does_not_withhold_the_use_in(Half.Both);

    static void Over_a_pit_the_player_can_jump_the_unread_bridge_does_not_withhold_the_use_in(Half half)
    {
        // The control: the pit is 64 u, within the ordinary jump, so the use is reached by a jump whatever the bridge is.
        var (s, _, _, p, _) = BuildUnreadBridge(64);
        using var _s = s;
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        // NPCs: the navmesh over the pit is the master's and unchanged, and the bridge's model says nothing about walking ground
        if (half == Half.Npc) { s.CheckNoNpcLoss(run, judged: ["NPC-ACCESS|sit|chair01|npcs-in-room|-: Accessible at Completion"]); return; }
        s.Check(new Expect().Warnings(0).Player(1, (1, "Accessible at Completion (if MovementSetup ordinary: Active); move Jump")),
                run, Show.Warnings | Show.PlayerUses | Show.Moves);
    }

    // A full-height partition at x 544 with one doorway centred at y 256 + offset. The master's doorway is 128 wide; a later
    // plugin sets one static in it whose model is two jambs leaving <width> units. The test calibration's NPC body radius is
    // 22 (44 across) and the player's 20 (40 across). The opening row (npc.corridor-gap) is open in the test file; this test alone
    // declares the shipped row's ends for it, for an opening the lab saw refused. The lab's 48 u openings were walked on their centre
    // line, which no walk over a raster states, so for a room the shipped row is open: the test below holds that.
    [Theory]
    [InlineData(48f, 0f)] [InlineData(48f, 5f)] [InlineData(48f, 11f)]
    [InlineData(36f, 0f)] [InlineData(36f, 5f)] [InlineData(36f, 11f)]
    public void A_narrow_doorway_is_judged_the_same_wherever_it_sits_on_the_grid(float width, float offset)
    {
        if (width > 44) An_opening_the_lab_walked_through_is_never_a_loss(offset, Cal.Test);
        else A_narrow_doorway_is_judged_the_same_wherever_it_sits_on_the_grid_in(Half.Npc, width, offset);
    }

    /// <summary>An opening of 48 u, which the lab's NPC walked through on its centre line: under the shipped file and with the row open it is not
    /// settled, wherever it sits on the grid, and never a loss.</summary>
    [Theory]
    [InlineData(0f, Cal.Test)] [InlineData(5f, Cal.Test)] [InlineData(11f, Cal.Test)]
    [InlineData(0f, Cal.Shipped)] [InlineData(5f, Cal.Shipped)] [InlineData(11f, Cal.Shipped)]
    public void An_opening_the_lab_walked_through_is_never_a_loss(float offset, Cal cal)
    {
        var (s, _, p) = NarrowDoorway(48, offset);
        using var _s = s;
        var run = s.Run(Half.Npc, cal, [s.F.Master, p]);
        Assert.DoesNotContain(run.Join.Warnings, w => w.Impacts.Any(i => i.Use.Kind == AccessCheckKind.NpcAccess));
        Assert.All(run.Npc.Uses.Where(u => s.InFocus(u.Use.Target)), u => Assert.Contains(u.Outcome.Kind, new[] { AccessOutcomeKind.NotAssessed, AccessOutcomeKind.Accessible }));
    }

    [Theory(Skip = PlayerDeferred.Why)]
    [InlineData(48f, 0f)] [InlineData(48f, 5f)] [InlineData(48f, 11f)]
    [InlineData(36f, 0f)] [InlineData(36f, 5f)] [InlineData(36f, 11f)]
    public void A_narrow_doorway_is_judged_the_same_wherever_it_sits_on_the_grid_player_half(float width, float offset) =>
        A_narrow_doorway_is_judged_the_same_wherever_it_sits_on_the_grid_in(Half.Both, width, offset);

    static (Scene S, FixtureRef Chair, FixturePlugin P) NarrowDoorway(float width, float offset)
    {
        var s = new Scene("Af2");
        float cy = 256 + offset;
        var hall = s.BuildHall(omitNav: (x, y) => x > 512 && x < 576 && MathF.Abs(y - cy) > 64);
        s.F.Master.Wall(hall, new Vector2(544, 0), new Vector2(544, cy - 64));
        s.F.Master.Wall(hall, new Vector2(544, cy + 64), new Vector2(544, Scene.HallY));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        float jamb = (128 - width) / 2;
        var jambs = s.F.StaticOf($"Jambs{width:0}", new FixtureMesh(
            [new FixtureBox(new(-8, -64, 0), new(8, -64 + jamb, 256), AccessFixture.Static),
             new FixtureBox(new(-8, 64 - jamb, 0), new(8, 64, 256), AccessFixture.Static)], []));
        var p = s.F.Plugin("Narrow");
        s.L(p.Place(hall, jambs, new Vector3(544, cy, 0)), "jambs");
        return (s, chair, p);
    }

    /// <summary>A use at the far end of a hall whose only doorway (x 512..576, 128 u wide, its middle on a row of samples) holds a sheet 1 u thick with
    /// a slit from <paramref name="south"/> below that middle to <paramref name="north"/> above it, at <paramref name="x"/>. The samples of the walk
    /// stand at x 536 and 552. The answer for the chair is read with the seat's rows settled and the opening row holding the lab's two ends, so that
    /// only the walk decides; the answer for the idle marker is read under the shipped file, which holds nothing open at a marker but the walk.</summary>
    internal static AccessUseResult PastASheet(float x, float south, float north, bool marker, out Scene scene, out FixtureRef sheet, AccessCalibration? cal = null, float cy = 280,
                                                bool waysRound = false, float? useY = null, float guestY = 256, Action<AccessNpcGround>? built = null)
    {
        var s = scene = new Scene("Af9");
        var hall = s.BuildHall(omitNav: (px, py) => px > 512 && px < 576 && MathF.Abs(py - cy) > 64);
        s.F.Master.Wall(hall, new Vector2(544, 0), new Vector2(544, cy - 64));
        s.F.Master.Wall(hall, new Vector2(544, cy + 64), new Vector2(544, Scene.HallY));
        var use = marker ? s.L(s.F.Master.Place(hall, s.F.IdleMarker("Idle"), new Vector3(960, useY ?? 440, 0)), "idle01") : s.Chairs(hall, 1, 960, 960, useY ?? 440)[0];
        if (marker) s.L(s.F.Master.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, guestY, 0)), "guest");
        s.Focus(use);
        var boxes = new List<FixtureBox> { new(new(-0.5f, -64, 0), new(0.5f, -south, 256), AccessFixture.Static) };
        if (north < 64) boxes.Add(new(new(-0.5f, north, 0), new(0.5f, 64, 256), AccessFixture.Static));
        var p = s.F.Plugin("Sheet");
        sheet = s.L(p.Place(hall, s.F.StaticOf("Sheet", new FixtureMesh(boxes, [])), new Vector3(x, cy, 0)), "sheet");
        var how = new NpcAccessOptions { WaysRound = waysRound, GroundBuilt = built };
        var run = marker ? s.Run(Half.Npc, Cal.Shipped, [s.F.Master, p], npcOptions: how)
            : s.Run(Half.Npc, cal is null ? Cal.Test : Cal.Shipped, [s.F.Master, p], calibration: cal ?? BodyRows.With((AccessBehaviours.NpcCorridorGap, 48, 44)), npcOptions: how);
        return Assert.Single(run.Npc.Uses, u => s.InFocus(u.Use.Target) && u.Use.OriginOrPackage is null);
    }

    static readonly float[] AlongALeg = [536, 537, 540, 543.5f, 544, 546, 549, 551, 552];

    /// <summary>Which of the two uses gets a clear answer past a slit of this width (0: a sheet on one side only), at each place along the leg.</summary>
    static List<string> Clear(float width, float cy, List<string> others)
    {
        var clear = new List<string>();
        foreach (bool marker in new[] { false, true })
            foreach (float x in AlongALeg)
            {
                var u = PastASheet(x, width > 0 ? width / 2 : 23, width > 0 ? width / 2 : 64, marker, out var s, out _, cy: cy);
                string at = $"{(marker ? "marker" : "chair")} {x.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
                using (s) if (u.Outcome.Kind == AccessOutcomeKind.Accessible) clear.Add(at); else others.Add($"{at}: {u.Outcome.Kind} {u.Outcome.Reason}");
            }
        return clear;
    }

    /// <summary>The strict body is 48 u across, so it never walks through a slit it does not fit, wherever the sheet stands between two samples of
    /// the walk: at one of them, a unit from it or halfway. At exactly 48 u it touches both sides, and touching stops it. Under the shipped file
    /// (the marker) as with the seat's rows settled (the chair). This is the check's own model of the space between its samples and says nothing of
    /// how the game crosses a slit.</summary>
    [Theory]
    [InlineData(44f, 280f)] [InlineData(46f, 280f)] [InlineData(47.99f, 280f)] [InlineData(48f, 280f)]
    [InlineData(44f, 264f)] [InlineData(46f, 264f)] [InlineData(47.99f, 264f)] [InlineData(48f, 264f)]
    public void A_slit_the_body_does_not_fit_stops_it_wherever_it_stands_between_two_samples(float width, float cy)
    {
        var clear = Clear(width, cy, []);
        Assert.True(clear.Count == 0, $"a slit of {width} u is walked through at {string.Join(", ", clear)}");
    }

    /// <summary>The controls: a slit 2 u wider than the body, and a sheet with one side only, are walked past at all nine places.</summary>
    [Theory]
    [InlineData(50f)] [InlineData(0f)]
    public void A_slit_the_body_fits_is_walked_through_wherever_it_stands_between_two_samples(float width)
    {
        var others = new List<string>(); var clear = Clear(width, 280, others);
        Assert.True(clear.Count == 2 * AlongALeg.Length, string.Join(" | ", others));
    }

    /// <summary>A LIMIT OF THE CHECK, and no answer it should give: with the slit's middle on the row y 264 the samples at x 520 and 584 lie on a
    /// diagonal of the navmesh, so the walk has to turn off the row beside the slit, and the 50 u slit leaves it 1 u for that. It finds the way only
    /// where the sheet is as far as can be from both turns; elsewhere the use is withheld, never lost.</summary>
    [Fact]
    public void A_slit_two_units_wider_than_the_body_is_withheld_where_the_navmesh_makes_the_walk_turn_beside_it()
    {
        var others = new List<string>(); var clear = Clear(50, 264, others);
        Assert.Equal(["chair 543.5", "chair 544", "marker 543.5", "marker 544"], clear);
        Assert.All(others, o => Assert.Contains(": NotAssessed ", o));
    }

    /// <summary>The same 22 slits the body gets through, asked with the ways themselves. In every one the way that was there before bends at the corner of the navmesh beyond the doorway (648, 328) and meets
    /// the sheet north of the slit (at y 310 to 316, the slit ending at 305 or 289), and the way left bends into the slit: whether an NPC steers there was not measured, so none is called clear.</summary>
    [Theory]
    [InlineData(280f)] [InlineData(264f)]
    public void A_slit_beside_the_way_that_was_there_is_not_called_clear(float cy)
    {
        var said = new List<string>(); int cases = 0;
        foreach (bool marker in new[] { false, true })
            foreach (float x in cy == 280 ? AlongALeg : [543.5f, 544])
            {
                AccessNpcGround? now = null;
                var u = PastASheet(x, 25, 25, marker, out var s, out var sheet, cy: cy, waysRound: true, built: g => now ??= g); using var _s = s; cases++;
                Assert.Equal((AccessOutcomeKind.NotAssessed, NotAssessedCode.NpcWayRoundUnmeasured, s.Name(sheet)), (u.Outcome.Kind, u.Outcome.Reason!.Code, u.Outcome.Reason.Parts["object"]));
                foreach (var from in marker ? [new Vector3(200, 256, 0), new(64, 256, 0)] : new[] { new Vector3(64, 256, 0) })
                {
                    var way = now!.ShortWays(from, new Vector3(960, marker ? 440 : 416, 0), null).First();
                    int i = Enumerable.Range(1, way.Count - 1).First(i => way[i].X >= x);
                    float y = way[i - 1].Y + (way[i].Y - way[i - 1].Y) * (x - way[i - 1].X) / (way[i].X - way[i - 1].X);
                    said.Add(FormattableString.Invariant($"{(marker ? "marker" : "chair")} {x} from {from.X}: {string.Join(" > ", way.Select(p => FormattableString.Invariant($"{p.X:0},{p.Y:0}")))} meets the sheet at y {y:0.0}{(y > cy - 25 && y < cy + 25 ? " IN THE SLIT" : "")}"));
                }
            }
        Assert.Equal(cy == 280 ? 18 : 4, cases);
        if (Environment.GetEnvironmentVariable("ACCESS_TRACE_TO") is { Length: > 0 } to) File.AppendAllLines(to, said.Select(l => $"slit y {cy} {l}"));
        Assert.DoesNotContain(said, l => l.EndsWith("IN THE SLIT", StringComparison.Ordinal));
    }

    /// <summary>The control: with the NPC and the use both level with the slit's middle the straight way goes through it, before and now, and nothing is taken away.</summary>
    [Fact]
    public void A_slit_on_the_straight_way_is_called_clear()
    {
        var others = new List<string>();
        foreach (float x in AlongALeg)
        {
            var u = PastASheet(x, 25, 25, true, out var s, out _, waysRound: true, useY: 280, guestY: 280); using var _s = s;
            if (u.Outcome.Kind != AccessOutcomeKind.Accessible) others.Add($"{x}: {u.Outcome.Reason}");
        }
        Assert.True(others.Count == 0, string.Join(" | ", others));
    }

    /// <summary>A guest whose way to an idle marker starts with a leg of 128 u inside one large navmesh triangle, and an object 2 u thick across the whole
    /// room halfway along that leg, more than the body's width from both its ends. Where its model cannot be read, its record's bounds close the way
    /// and the reason names it; it never comes out clear.</summary>
    [Theory]
    [InlineData("none", "Accessible")]
    [InlineData("loaded", null)]
    [InlineData("unread", "NotAssessed ShapeUnread")]
    [InlineData("unread, off the way", "Accessible")]
    [InlineData("unread, after another", "NotAssessed ShapeUnread")]
    [InlineData("unread, before another", "NotAssessed ShapeUnread")]
    public void An_unread_object_across_a_long_first_leg_is_named_and_never_walked_through(string what, string? says)
    {
        var s = new Scene("Af7");
        using var _s = s;
        var m = s.F.Master;
        var room = s.L(s.F.Room("Room"));
        m.Floor(room, 0, 0, 512, 256);
        m.Navmesh(room, NavShape.Grid(0, 0, 512, 256, 0, 256));
        var marker = s.L(m.Place(room, s.F.IdleMarker("Idle"), new Vector3(440, 40, 0)), "idle01");
        s.Focus(marker);
        s.L(m.Actor(room, s.F.Npc("Guest").Npc, new Vector3(40, 40, 0)), "guest");
        var p = s.F.Plugin("Veil");
        bool off = what.EndsWith("off the way");
        var (low, high) = (new Vector3(-1, off ? -8 : -128, 0), new Vector3(1, off ? 8 : 128, 200));
        var veil = what.StartsWith("unread") ? s.F.UnreadStatic("Veil", (low, high)) : s.F.StaticOf("Veil", new FixtureMesh([new FixtureBox(low, high, AccessFixture.Static)], []));
        void Another() => s.L(p.Place(room, s.F.UnreadStatic("Other", (new Vector3(-8, -8, 0), new Vector3(8, 8, 200))), new Vector3(300, 236, 0)), "other");
        if (what.EndsWith("after another")) Another();
        if (what == "none") p.Solid(room, new Vector3(480, 220, 0), new Vector3(16, 16, 16));
        else s.L(p.Place(room, veil, new Vector3(104, off ? 236 : 128, 0)), "veil");
        if (what.EndsWith("before another")) Another();
        var u = Assert.Single(s.Run(Half.Npc, Cal.Shipped, [m, p]).Npc.Uses, u => s.InFocus(u.Use.Target) && u.Use.OriginOrPackage is null);
        string got = $"{u.Outcome.Kind} {u.Outcome.Reason?.Code}".Trim(), line = AccessHeadRoomTests.Line(s, u);
        if (says is null) Assert.True(u.Outcome.Kind != AccessOutcomeKind.Accessible, line);
        else Assert.True(got == says && (!says.Contains("Shape") || u.Outcome.Reason!.Parts["object"].Contains("Veil")), line);
    }

    /// <summary>What a record's bounds say of an object without a readable model, in three states: no size, a size of zero, a span. A panel flat in one
    /// direction is a span.</summary>
    [Fact]
    public void A_records_bounds_are_no_size_a_size_of_zero_or_a_span()
    {
        Assert.Equal((null, "its record gives no size"), AccessUnreadShape.SizeOf(null));
        Assert.Equal((null, "its record gives a size of zero"), AccessUnreadShape.SizeOf((Vector3.Zero, Vector3.Zero)));
        var flat = AccessUnreadShape.SizeOf((new(0, -128, 0), new(0, 128, 200)));
        Assert.Null(flat.NoSize); Assert.Equal((0f, 256f, 200f), (flat.Span!.Value.Max.X - flat.Span.Value.Min.X, flat.Span.Value.Max.Y - flat.Span.Value.Min.Y, flat.Span.Value.Max.Z - flat.Span.Value.Min.Z));
    }

    /// <summary>An object whose model could not be read and whose record gives a size of zero may stand anywhere: nothing in its room is called clear,
    /// wherever it is placed. A flat panel is as large as its record says, and stops the walk only where it is.</summary>
    [Theory]
    [InlineData("size of zero, across", NotAssessedCode.ShapeUnboundedInCell)]
    [InlineData("size of zero, off the way", NotAssessedCode.ShapeUnboundedInCell)]
    [InlineData("flat panel, across", NotAssessedCode.ShapeUnread)]
    [InlineData("flat panel, off the way", null)]
    public void An_unread_object_of_no_known_size_leaves_nothing_in_its_room_clear(string what, NotAssessedCode? says)
    {
        bool off = what.EndsWith("off the way");
        var u = ToTheMarker((s, room, m, p) => s.L(p.Place(room, s.F.UnreadStatic("Veil", what.StartsWith("flat") ? (new Vector3(0, off ? -8 : -128, 0), new Vector3(0, off ? 8 : 128, 200)) : null),
            new Vector3(104, off ? 236 : 128, 0)), "veil"), out string line);
        if (says is null) Assert.True(u.Outcome.Kind == AccessOutcomeKind.Accessible, line);
        else Assert.True((u.Outcome.Kind, u.Outcome.Reason?.Code) == (AccessOutcomeKind.NotAssessed, says) && u.Outcome.Reason!.Parts["object"].Contains("Veil"), line);
        if (says == NotAssessedCode.ShapeUnboundedInCell)
        {
            Assert.Contains("could not be read", u.Outcome.Reason!.Sentence); Assert.Contains("its record gives a size of zero, so how far it reaches is not known", u.Outcome.Reason.Sentence);
            Assert.Contains("the check cannot say that the way to", u.Outcome.Reason.Sentence);
        }
    }

    /// <summary>A mod's wall closes the only way. Where an object of no known size stood in the room before as well, whether anyone got there before is
    /// not known: no loss, no repair and no blame. Where the mod brought that object too, the loss stands on what was read.</summary>
    [Theory]
    [InlineData("before as well")] [InlineData("with the wall")] [InlineData("wall before as well")]
    public void An_object_of_no_known_size_leaves_a_loss_standing_only_where_it_came_with_it(string when)
    {
        var u = ToTheMarker((s, room, m, p) =>
        {
            s.L((when == "with the wall" ? p : m).Place(room, s.F.UnreadStatic("Lump", null), new Vector3(300, 236, 0)), "lump");
            s.L((when == "wall before as well" ? m : p).Solid(room, new Vector3(240, 128, 0), new Vector3(32, 256, 200)), "wall");
            if (when == "wall before as well") p.Solid(room, new Vector3(480, 220, 0), new Vector3(16, 16, 16));
        }, out string line);
        if (when == "with the wall") { Assert.True(u.Outcome.Kind == AccessOutcomeKind.Lost, line); return; }
        if (when == "wall before as well") { Assert.True(u.Outcome.Kind == AccessOutcomeKind.AlreadyOutOfReachBefore, line); return; }
        Assert.True((u.Outcome.Kind, u.Outcome.Reason?.Code) == (AccessOutcomeKind.NotAssessed, NotAssessedCode.ShapeUnboundedInCell), line);
        Assert.Matches("NPCs cannot get to .* now\\. Whether they got there before these mods is not known, because that object could not be read\\.", u.Outcome.Reason!.Sentence);
        Assert.Empty(u.Repairs); Assert.Empty(u.Needed);
    }

    /// <summary>The bounds of an object without a readable model say where it may be. Across a chair's one entry they withhold the sit and claim
    /// no solid and no width; the same box read says what stands there.</summary>
    [Fact]
    public void Unread_bounds_across_a_chairs_entry_are_not_said_to_be_an_object_standing_there()
    {
        NotAssessedReason Of(bool read)
        {
            using var s = new Scene("Af6");
            var hall = s.BuildHall();
            var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
            s.Focus(chair);
            var p = s.F.Plugin("Cupboard");
            var (low, high) = (new Vector3(-48, -20, 0), new Vector3(48, 20, 180));
            s.L(p.Place(hall, read ? s.F.StaticOf("Box", new FixtureMesh([new FixtureBox(low, high, AccessFixture.Static)], [])) : s.F.UnreadStatic("Box", (low, high)),
                new Vector3(chair.Position.X, chair.Position.Y - 56, 0)), "box");
            var u = Assert.Single(s.Run(Half.Npc, Cal.Test, [s.F.Master, p]).Npc.Uses, u => s.InFocus(u.Use.Target) && u.Use.OriginOrPackage is null);
            Assert.True(u.Outcome.Kind == AccessOutcomeKind.NotAssessed, AccessHeadRoomTests.Line(s, u));
            return u.Outcome.Reason!;
        }
        var loaded = Of(true); var bounds = Of(false);
        Assert.Equal(NotAssessedCode.SeatOpenSideUnmeasured, loaded.Code);
        Assert.Equal(NotAssessedCode.ShapeUnread, bounds.Code);
        Assert.Contains("its bounds lie across the front entry of", bounds.Sentence);
        Assert.DoesNotContain("stands", bounds.Sentence); Assert.False(bounds.Parts.ContainsKey("width"));
    }

    /// <summary>A chair with a front and a left entry, 200 units clear of the wall on its left. A read box across the front is said to stand there; the bounds of a box
    /// whose model could not be read are said to lie there. Both leave the use clear, by the left: with a read box at the left stand as well, it is clear no more.</summary>
    [Theory]
    [InlineData(true, false)] [InlineData(false, false)] [InlineData(true, true)] [InlineData(false, true)]
    public void Unread_bounds_across_the_front_of_a_chair_used_from_its_left_are_said_as_bounds(bool read, bool leftClosed)
    {
        var u = TwoSided((s, hall, chair, p) =>
        {
            var (low, high) = (new Vector3(-40, -8, 0), new Vector3(40, 8, 180));
            s.L(p.Place(hall, read ? s.F.StaticOf("Box", new FixtureMesh([new FixtureBox(low, high, AccessFixture.Static)], [])) : s.F.UnreadStatic("Box", (low, high)),
                chair + new Vector3(0, -48, 0)), "box");
            // the seated actor faces south, so their left is the way x grows
            if (leftClosed) s.L(p.Solid(hall, chair + new Vector3(48, 0, 0), new Vector3(16, 48, 180)), "left box");
        }, out string line);
        if (leftClosed) { Assert.True(u.Outcome.Kind != AccessOutcomeKind.Accessible, line); Assert.Empty(u.Notes); return; }
        Assert.True(u.Outcome.Kind == AccessOutcomeKind.Accessible, line);
        string note = Assert.Single(u.Notes);
        Assert.Contains("the space on its left is still open", note, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(read, note.Contains("stands in front of")); Assert.Equal(!read, note.Contains("could not be read; its bounds lie across the front of"));
    }

    /// <summary>A ramp whose one step from (8, y, 0) to (24, y, 8) passes over the bounds of an object without a readable model, x 36..40 and 6 high: the lower end stands 28 units
    /// short of them and the upper end above them, so only the step between meets them. The room table and a walk that tests each move apart both
    /// refuse it, up and down; with such objects left out, and with the bounds moved away, both take it.</summary>
    [Theory]
    [InlineData(true, false)] [InlineData(true, true)] [InlineData(false, false)] [InlineData(false, true)]
    public void A_step_up_a_ramp_over_unread_bounds_is_refused_by_the_table_as_by_the_walk(bool table, bool down)
    {
        foreach (bool across in new[] { true, false })
        {
            using var s = new Scene(across ? "Afa" : "Afb");
            var room = s.L(s.F.Room("Ramp"));
            var nav = NavShape.Grid(24, 0, 120, 64, 8);
            Vector3 a = new(0, 0, -4), b = new(24, 0, 8), c = new(24, 64, 8), d = new(0, 64, -4);
            nav.Triangles.Add((a, b, c, false)); nav.Triangles.Add((a, c, d, false));
            s.F.Master.Navmesh(room, nav);
            s.F.Master.Place(room, s.F.UnreadStatic("Sill", (new Vector3(-2, -64, 0), new Vector3(2, 64, 6))), new Vector3(across ? 38 : 400, 32, 0));
            var scene = new FixtureSceneSource(s, [s.F.Master], []).Build(AccessArms.Combined, []).View!.Scene(room.Cell.ToString())!;
            var g = new AccessNpcGround(scene, Scene.Calibration(Cal.Test)) { Table = table };
            int low = Enumerable.Range(0, g.Samples.Count).Single(k => g.Samples[k].P is { X: 8, Y: 24 }), high = Enumerable.Range(0, g.Samples.Count).Single(k => g.Samples[k].P is { X: 24, Y: 24 });
            Assert.Equal(0, g.Samples[low].P.Z, 0.001f); Assert.Equal(8, g.Samples[high].P.Z, 0.001f);
            Assert.Empty(g.StoppersAt(g.Samples[low].P, AccessPass.Strict)); Assert.Empty(g.StoppersAt(g.Samples[high].P, AccessPass.Strict));
            var (from, to) = down ? (high, low) : (low, high);
            Assert.True(g.Reach([from], AccessPass.Strict, unread: false).Contains(to), "the step is not open with such objects left out");
            Assert.Equal(!across, g.Reach([from], AccessPass.Strict).Contains(to));
        }
    }

    /// <summary>An unread post is named only on a leg from a piece of ground to the end that ground belongs to, and only where no read solid stops that leg.
    /// "another end": the leg to its own end is walled off, and the post lies toward the stand of an end whose ground is beyond the wall. "beyond a wall": the
    /// post lies on the leg to its own end, behind a read wall. "its own": no wall, and the post on that leg.</summary>
    [Theory]
    [InlineData("another end", false)] [InlineData("beyond a wall", false)] [InlineData("its own", true)]
    public void An_unread_object_is_named_only_on_a_leg_to_the_end_that_ground_belongs_to(string where, bool isNamed)
    {
        using var s = new Scene("Af4");
        var room = RealShapes.Plain(s, "Room");
        const float mid = RealShapes.RoomX / 2, y = 136;
        if (where != "its own") s.F.Master.Solid(room, new Vector3(mid, RealShapes.RoomY / 2, 0), new Vector3(8, RealShapes.RoomY, 200));
        var post = s.F.Master.Place(room, s.F.UnreadStatic("Post", (new Vector3(-2, -2, 0), new Vector3(2, 2, 200))), where == "another end" ? new Vector3(mid - 40, y - 48, 0) : new Vector3(mid + 40, y, 0));
        var g = RealShapes.Ground(s, room);
        int At(float x, float y1) => Enumerable.Range(0, g.Samples.Count).MinBy(k => Vector2.DistanceSquared(new(g.Samples[k].P.X, g.Samples[k].P.Y), new(x, y1)));
        int near = At(mid - 40, y), far = At(mid + 40, y - 96);
        var ends = new List<(IReadOnlySet<int>, Vector3)> { (new HashSet<int> { near }, new Vector3(mid + 80, y, 0)) };
        if (where == "another end") ends.Add((new HashSet<int> { far }, new Vector3(mid - 40, y - 96, 0)));
        var named = g.UnreadOnTheWays(new HashSet<int> { near }, ends, null);
        Assert.Equal(isNamed ? [post.Key] : [], named.Select(i => g.Scene.Refs[i].Key));
    }

    static AccessUseResult TwoSided(Action<Scene, FixtureRoom, Vector3, FixturePlugin> place, out string line)
    {
        using var s = new Scene("Af5");
        var hall = s.BuildHall();
        var at = new Vector3(800, 440, 0);
        var chair = s.Chairs(hall, 1, at.X, at.X, at.Y, s.F.Chair("Two", [new FixtureEntry(new Vector3(0, -2, 34), 0, "Sit", "Front, Left")]))[0];
        s.Focus(chair);
        var p = s.F.Plugin("Pieces");
        place(s, hall, chair.Position, p);
        var u = Assert.Single(s.Run(Half.Npc, Cal.Test, [s.F.Master, p]).Npc.Uses, u => s.InFocus(u.Use.Target) && u.Use.OriginOrPackage is null);
        line = AccessHeadRoomTests.Line(s, u);
        return u;
    }

    /// <summary>Two ways, each past another object without a readable model: both are named and neither is said to be on the only way. One way: it is.</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void Two_ways_past_two_unread_objects_name_both(bool two)
    {
        var u = ToTheMarker((s, room, m, p) =>
        {
            // a block in the middle leaves a way north and a way south of it
            s.L(p.Solid(room, two ? new Vector3(240, 128, 0) : new Vector3(240, 176, 0), two ? new Vector3(32, 64, 200) : new Vector3(32, 160, 200)), "block");
            s.L(p.Place(room, s.F.UnreadStatic("South", (new Vector3(-8, -48, 0), new Vector3(8, 48, 200))), new Vector3(240, 48, 0)), "south");
            if (two) s.L(p.Place(room, s.F.UnreadStatic("North", (new Vector3(-8, -48, 0), new Vector3(8, 48, 200))), new Vector3(240, 208, 0)), "north");
        }, out string line);
        Assert.True((u.Outcome.Kind, u.Outcome.Reason?.Code) == (AccessOutcomeKind.NotAssessed, NotAssessedCode.ShapeUnread), line);
        string says = u.Outcome.Reason!.Sentence;
        Assert.Contains("South", says);
        Assert.Equal(two, says.Contains("North")); Assert.Equal(!two, says.Contains("the only way to"));
    }

    /// <summary>Three parts of a room in a row with a guest in the middle one, each side part behind an object without a readable model and with a marker in it. Each
    /// marker's row names its own object. With <paramref name="other"/>, an NPC in the east part has the west marker as their task: they meet the east object first,
    /// and their row names that one, though the target is the same.</summary>
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Uses_of_one_room_each_name_the_unread_object_on_their_own_way(bool other)
    {
        using var s = new Scene("Af8");
        var m = s.F.Master;
        var room = s.L(s.F.Room("Room"));
        m.Floor(room, 0, 0, 640, 256);
        m.Navmesh(room, NavShape.Grid(0, 0, 640, 256, 0, 256));
        var west = s.L(m.Place(room, s.F.IdleMarker("West"), new Vector3(72, 136, 0)), "west"); var east = s.L(m.Place(room, s.F.IdleMarker("East"), new Vector3(568, 136, 0)), "east");
        s.Focus(west, east);
        s.L(m.Actor(room, s.F.Npc("Guest").Npc, new Vector3(328, 136, 0)), "guest");
        if (other) s.L(m.Actor(room, s.F.Npc("Other", west).Npc, new Vector3(568, 200, 0)), "other");
        var p = s.F.Plugin("Veil");
        foreach (var (x, name) in new[] { (200f, "WestVeil"), (440f, "EastVeil") })
            s.L(p.Place(room, s.F.UnreadStatic(name, (new Vector3(-8, -128, 0), new Vector3(8, 128, 200))), new Vector3(x, 128, 0)), name);
        var uses = s.Run(Half.Npc, Cal.Test, [m, p]).Npc.Uses.Where(u => s.InFocus(u.Use.Target)).ToList();
        string Named(FixtureRef target, bool own) => uses.Single(u => u.Use.Target == target.Key.ToString() && AccessActors.IsToken(u.Use.ActorOrClass) != own).Outcome is { Reason: { Code: NotAssessedCode.ShapeUnread } r } ? r.Parts["object"] : "-";
        Assert.Contains("WestVeil", Named(west, false));
        if (other) Assert.Contains("EastVeil", Named(west, true));
        else Assert.Contains("EastVeil", Named(east, false));
    }

    /// <summary>The same three parts asked on one ground, one question after another: from the middle and from the east part to the west end, and from the middle to the
    /// east end. Each names the object met first on its own way, whatever was asked before, and again when it is asked twice.</summary>
    [Fact]
    public void One_grounds_questions_from_different_places_do_not_answer_each_other()
    {
        using var s = new Scene("Afc");
        var room = s.L(s.F.Room("Room"));
        s.F.Master.Navmesh(room, NavShape.Grid(0, 0, 640, 256, 0, 256));
        var veils = new[] { 200f, 440f }.Select((x, i) => s.F.Master.Place(room, s.F.UnreadStatic("Veil" + i, (new Vector3(-8, -128, 0), new Vector3(8, 128, 200))), new Vector3(x, 128, 0))).ToArray();
        var g = RealShapes.Ground(s, room);
        IReadOnlySet<int> Part(float from, float to) => Enumerable.Range(0, g.Samples.Count).Where(k => g.Samples[k].P.X > from && g.Samples[k].P.X < to).ToHashSet();
        IReadOnlySet<int> west = Part(0, 160), east = Part(480, 640);
        // what is asked from is a whole reach, as the check asks it
        IReadOnlySet<int> From(float x) => g.Reach([Enumerable.Range(0, g.Samples.Count).MinBy(k => Vector2.DistanceSquared(new(g.Samples[k].P.X, g.Samples[k].P.Y), new(x, 136)))], AccessPass.Strict);
        IReadOnlySet<int> middle = From(320), inEast = From(568);
        Assert.False(middle.Overlaps(west) || middle.Overlaps(inEast));
        string[] Named(IReadOnlySet<int> inside, IReadOnlySet<int> end, float x) => [.. g.UnreadOnTheWays(inside, [(end, new Vector3(x, 136, 0))], null).Select(i => g.Scene.Refs[i].Key.ToString())];
        for (int again = 0; again < 2; again++)
        {
            Assert.Equal([veils[0].Key.ToString()], Named(middle, west, 72));
            Assert.Equal([veils[1].Key.ToString()], Named(inEast, west, 72));
            Assert.Equal([veils[1].Key.ToString()], Named(middle, east, 568));
        }
    }

    static AccessUseResult ToTheMarker(Action<Scene, FixtureRoom, FixturePlugin, FixturePlugin> place, out string line)
    {
        using var s = new Scene("Af7");
        var m = s.F.Master;
        var room = s.L(s.F.Room("Room"));
        m.Floor(room, 0, 0, 512, 256);
        m.Navmesh(room, NavShape.Grid(0, 0, 512, 256, 0, 256));
        var marker = s.L(m.Place(room, s.F.IdleMarker("Idle"), new Vector3(440, 40, 0)), "idle01");
        s.Focus(marker);
        s.L(m.Actor(room, s.F.Npc("Guest").Npc, new Vector3(40, 40, 0)), "guest");
        var p = s.F.Plugin("Veil");
        place(s, room, m, p);
        var u = Assert.Single(s.Run(Half.Npc, Cal.Test, [m, p]).Npc.Uses, u => s.InFocus(u.Use.Target) && u.Use.OriginOrPackage is null);
        line = AccessHeadRoomTests.Line(s, u);
        return u;
    }

    static void A_narrow_doorway_is_judged_the_same_wherever_it_sits_on_the_grid_in(Half half, float width, float offset)
    {
        var (s, _, p) = NarrowDoorway(width, offset);
        using var _s = s;
        var run = s.Run(half, Cal.Test, [s.F.Master, p], calibration: BodyRows.With((AccessBehaviours.NpcCorridorGap, 48, 44)));
        var e = width > 44
            ? new Expect().Warnings(0).Npc(1, (1, Ok(Step.Completion))).Player(1, (1, Ok(Step.Completion)))
            : new Expect().Warnings(1).Finding($"finding OneUnit [jambs by {p.FileName}] npc 1 player 1")
                          .Npc(1, (1, Lost(Step.WalkingGroundAtUsePoint))).Player(1, (1, Lost(Step.StanceReached)));
        s.Check(half, e, run, Show.Warnings | Show.Uses);
    }

    [Theory]
    [InlineData(0f)] [InlineData(5f)] [InlineData(11f)]
    public void A_thin_partition_closes_the_hall_wherever_it_sits_on_the_grid(float offset) =>
        A_thin_partition_closes_the_hall_wherever_it_sits_on_the_grid_in(Half.Npc, offset);

    [Theory(Skip = PlayerDeferred.Why)]
    [InlineData(0f)] [InlineData(5f)] [InlineData(11f)]
    public void A_thin_partition_closes_the_hall_wherever_it_sits_on_the_grid_player_half(float offset) =>
        A_thin_partition_closes_the_hall_wherever_it_sits_on_the_grid_in(Half.Both, offset);

    static void A_thin_partition_closes_the_hall_wherever_it_sits_on_the_grid_in(Half half, float offset)
    {
        var s = new Scene("Af3");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var p = s.F.Plugin("Partition");
        s.L(p.Wall(hall, new Vector2(544 + offset, 0), new Vector2(544 + offset, Scene.HallY), thickness: 2), "partition");
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        s.Check(half, new Expect().Warnings(1).Finding($"finding OneUnit [partition by {p.FileName}] npc 1 player 1")
                 .Npc(1, (1, Lost(Step.WalkingGroundAtUsePoint))).Player(1, (1, Lost(Step.StanceReached))), run, Show.Warnings | Show.Uses);
    }

    [Theory]
    [InlineData(0f)] [InlineData(5f)] [InlineData(11f)]
    public void A_narrow_diagonal_gap_wider_than_a_body_stays_open_wherever_it_sits_on_the_grid(float offset) =>
        A_narrow_diagonal_gap_wider_than_a_body_stays_open_wherever_it_sits_on_the_grid_in(Half.Npc, offset);

    [Theory(Skip = PlayerDeferred.Why)]
    [InlineData(0f)] [InlineData(5f)] [InlineData(11f)]
    public void A_narrow_diagonal_gap_wider_than_a_body_stays_open_wherever_it_sits_on_the_grid_player_half(float offset) =>
        A_narrow_diagonal_gap_wider_than_a_body_stays_open_wherever_it_sits_on_the_grid_in(Half.Both, offset);

    static void A_narrow_diagonal_gap_wider_than_a_body_stays_open_wherever_it_sits_on_the_grid_in(Half half, float offset)
    {
        // A later plugin closes the hall with a partition at 45 degrees, from (288 + offset, 0) to (800 + offset, 512), in two
        // pieces leaving a gap 48 wide (along the partition) at its middle; the navmesh is unchanged.
        var s = new Scene("Af4");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var p = s.F.Plugin("Diagonal");
        var c = new Vector2(544 + offset, 256);
        var d = Vector2.Normalize(new Vector2(1, 1));
        s.L(p.Wall(hall, c - new Vector2(256, 256), c - d * 24), "south piece");
        s.L(p.Wall(hall, c + d * 24, c + new Vector2(256, 256)), "north piece");
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        s.Check(half, new Expect().Warnings(0).Npc(1, (1, Ok(Step.Completion))).Player(1, (1, Ok(Step.Completion))), run, Show.Warnings | Show.Uses);
    }

    /// <summary>The scene of Af5: a chair turned a quarter (yaw pi/2) and a later plugin's wall 48 u in front of it.</summary>
    internal static (Scene S, FixtureRoom Hall, FixtureRef Chair, FixturePlugin WallPlugin, FixtureRef Wall) BuildRotatedChair()
    {
        var s = new Scene("Af5");
        var hall = s.BuildHall();
        var chair = s.L(s.F.Master.Place(hall, s.F.Chair(), new Vector3(800, 256, 0), MathF.PI / 2), "chair");
        s.Focus(chair);
        // the front at heading 0 through the engine's one owner of a seat's facing (the REFR rotation turns clockwise)
        var front = FurnitureEntrySides.Front(MathF.PI / 2);
        var at = new Vector2(800, 256) + front * 48;
        var side = new Vector2(-front.Y, front.X) * 64;
        var p = s.F.Plugin("Wall");
        var wall = s.L(p.Wall(hall, at - side, at + side), "wall");
        return (s, hall, chair, p, wall);
    }

    [Fact]
    public void A_rotated_chairs_entry_is_turned_with_it()
    {
        // The master's chair is turned a quarter (yaw pi/2), so its one front entry is turned with it. A later plugin stands a
        // wall 48 u from the chair on the turned front side only, within the last stretch the test file declares (64 u); an
        // entry left unturned would face open floor and the use would pass. Plan 11.7: its sides stay physically open, so the
        // chair is not enclosed, but its only entry is blocked and the open side alone earns no sit: the use is not assessed at
        // the body room at the entry, naming the space still open on its left.
        var (s, _, chair, p, wall) = BuildRotatedChair();
        using var _s = s;
        var run = s.Run(Cal.Test, [s.F.Master, p]);
        s.Check(new Expect().Warnings(0)
                 .Npc(1, (1, NA(Step.BodyRoomAtEntry, Code.SeatOpenSideUnmeasured, ("object", s.Name(wall)), ("mod", p.FileName), ("side", "left"), ("target", s.Name(chair))))),
                 run, Show.Warnings | Show.NpcUses);
    }

    [Fact]
    public void A_stair_ramp_inside_the_slope_band_carries_the_player() =>
        A_stair_ramp_inside_the_slope_band_carries_the_player_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void A_stair_ramp_inside_the_slope_band_carries_the_player_player_half() =>
        A_stair_ramp_inside_the_slope_band_carries_the_player_in(Half.Both);

    static void A_stair_ramp_inside_the_slope_band_carries_the_player_in(Half half)
    {
        // A platform 96 u high with a ramp of 30 degrees up its west side, both in the master; a later plugin adds a box
        // elsewhere in the hall, so the hall is in question but the way up is unchanged.
        var s = new Scene("Af6");
        using var _s = s;
        var hall = s.BuildHall();
        s.F.Master.Solid(hall, new Vector3(896, 384, 0), new Vector3(256, 256, 96));
        float run30 = 96 / MathF.Tan(MathF.PI / 6);
        var ramp = s.F.StaticOf("Stairs", new FixtureMesh([], []) with
        {
            Triangles = [new FixtureTriangle(new(-run30, -64, 0), new(0, -64, 96), new(0, 64, 96), AccessFixture.Static),
                         new FixtureTriangle(new(-run30, -64, 0), new(0, 64, 96), new(-run30, 64, 0), AccessFixture.Static)],
        });
        s.F.Master.Place(hall, ramp, new Vector3(768, 384, 0));
        var chair = s.L(s.F.Master.Place(hall, s.F.Chair(), new Vector3(960, 440, 96), MathF.PI), "chair");
        s.Focus(chair);
        var p = s.F.Plugin("Box");
        p.Solid(hall, new Vector3(200, 100, 0), new Vector3(32, 32, 32));
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        // NPCs: the master's navmesh lies flat under the platform and never led up to the chair, with or without the box
        if (half == Half.Npc) { s.CheckNoNpcLoss(run, judged: ["NPC-ACCESS|sit|chair|npcs-in-room|-: AlreadyOutOfReachBefore at WalkingGroundAtUsePoint"]); return; }
        s.Check(new Expect().Warnings(0).Player(1, (1, Ok(Step.Completion))), run, Show.Warnings | Show.PlayerUses);
    }
}

public class AccessFurtherAttributionTests
{
    [Fact]
    public void A_wall_in_two_pieces_meeting_the_NPCs_way_and_the_players_way_is_two_warnings() =>
        A_wall_in_two_pieces_meeting_the_NPCs_way_and_the_players_way_is_two_warnings_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void A_wall_in_two_pieces_meeting_the_NPCs_way_and_the_players_way_is_two_warnings_player_half() =>
        A_wall_in_two_pieces_meeting_the_NPCs_way_and_the_players_way_is_two_warnings_in(Half.Both);

    static void A_wall_in_two_pieces_meeting_the_NPCs_way_and_the_players_way_is_two_warnings_in(Half half)
    {
        // The divided hall. The master's navmesh crosses only the south opening, which has a 50 u step the player cannot climb
        // (player step 40) and NPC walking ground ramps over (NPC step 64). So NPCs go south and the player goes north. One
        // plugin closes both openings with one piece each.
        var s = new Scene("Ag1");
        using var _s = s;
        var hall = s.BuildHall(omitNav: (x, y) => x > 512 && x < 576 && y > 128);
        s.F.Master.Wall(hall, new Vector2(544, 128), new Vector2(544, 384));
        s.F.Master.Solid(hall, new Vector3(544, 64, 0), new Vector3(64, 128, 50));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var p = s.F.Plugin("Walls");
        DividedHall.South(s, p, hall, "south piece", 600);
        DividedHall.North(s, p, hall, "north piece");
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        s.Check(half, new Expect().Warnings(2)
                 .Finding($"finding OneUnit [north piece by {p.FileName}] npc 0 player 1")
                 .Finding($"finding OneUnit [south piece by {p.FileName}] npc 1 player 0")
                 .Totals(2, 2, 1, 1), run, Show.Warnings | Show.Totals);
    }

    [Fact]
    public void Adjacent_shutters_serving_separate_routes_are_two_warnings() =>
        Adjacent_shutters_serving_separate_routes_are_two_warnings_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void Adjacent_shutters_serving_separate_routes_are_two_warnings_player_half() =>
        Adjacent_shutters_serving_separate_routes_are_two_warnings_in(Half.Both);

    static void Adjacent_shutters_serving_separate_routes_are_two_warnings_in(Half half)
    {
        var s = new Scene("Ag2");
        using var _s = s;
        var hall = s.BuildHall();
        foreach (var x in new[] { 704f, 832, 960 }) s.F.Master.Wall(hall, new Vector2(x, 512), new Vector2(x, 384));
        var chairs = new[] { 768f, 896 }.Select((x, i) => s.L(s.F.Master.Place(hall, s.F.Chair(), new Vector3(x, 470, 0), MathF.PI), $"chair{(char)('A' + i)}")).ToArray();
        s.Focus(chairs);
        var p = s.F.Plugin("Shutters");
        s.L(p.Solid(hall, new Vector3(768, 392, 0), new Vector3(128, 8, 256)), "shutter A");
        s.L(p.Solid(hall, new Vector3(896, 392, 0), new Vector3(128, 8, 256)), "shutter B");
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        s.Check(half, new Expect().Warnings(2)
                 .Finding($"finding OneUnit [shutter A by {p.FileName}] npc 1 player 1")
                 .Finding($"finding OneUnit [shutter B by {p.FileName}] npc 1 player 1")
                 .Totals(2, 4, 2, 2), run, Show.Warnings | Show.Totals);
    }

    [Fact]
    public void Several_pieces_any_one_of_which_reopens_the_doorway_are_one_joint_warning() =>
        Several_pieces_any_one_of_which_reopens_the_doorway_are_one_joint_warning_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void Several_pieces_any_one_of_which_reopens_the_doorway_are_one_joint_warning_player_half() =>
        Several_pieces_any_one_of_which_reopens_the_doorway_are_one_joint_warning_in(Half.Both);

    static void Several_pieces_any_one_of_which_reopens_the_doorway_are_one_joint_warning_in(Half half)
    {
        // A partition at x 544 with one doorway 192 wide (y 160..352); a later plugin fills it with three boxes 64 wide; taking
        // any one away leaves 64 u, wide enough for both bodies.
        var s = new Scene("Ag3");
        using var _s = s;
        var hall = s.BuildHall(omitNav: (x, y) => x > 512 && x < 576 && (y < 160 || y > 352));
        s.F.Master.Wall(hall, new Vector2(544, 0), new Vector2(544, 160));
        s.F.Master.Wall(hall, new Vector2(544, 352), new Vector2(544, Scene.HallY));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var p = s.F.Plugin("Barricade");
        for (int i = 0; i < 3; i++) s.L(p.Solid(hall, new Vector3(544, 192 + 64 * i, 0), new Vector3(32, 64, 256)), $"piece {i + 1}");
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        // after output (turn 20): two of the pieces are alternatives that are likely and not proved, because the piece on the shorter way then still stands there
        var use = run.Npc!.Uses.Single(u => s.Sub(u.Use.Target) == "chair01");
        Assert.Equal("piece 1 Likely NpcWayRoundUnmeasured, piece 2 Likely NpcWayRoundUnmeasured, piece 3 Proved", string.Join(", ", use.Repairs.Select(r => $"{s.Sub(r.Combination)} {r.Strength} {r.Unknown?.Code}".Trim()).Order(StringComparer.Ordinal)));
        s.Check(half, new Expect().Warnings(1)
                 .Finding($"finding Alternatives [piece 3 by {p.FileName}] or likely [piece 1 by {p.FileName} | piece 2 by {p.FileName}] npc 1 player 1")
                 .Totals(1, 2, 1, 1), run, Show.Warnings | Show.Totals);
    }

    /// <summary>The scene of Ag4: the divided hall with its north opening closed by the master and two plugins each putting a
    /// box in the south opening, one behind the other; each box alone closes it.</summary>
    internal static (Scene S, FixtureRoom Hall, FixturePlugin A, FixturePlugin B) BuildPairOfBoxes()
    {
        var (s, hall, _) = DividedHall.Build("Ag4");
        DividedHall.North(s, s.F.Master, hall, "master box");
        var a = s.F.Plugin("BoxA"); DividedHall.South(s, a, hall, "box A", 528);
        var b = s.F.Plugin("BoxB"); DividedHall.South(s, b, hall, "box B", 560);
        return (s, hall, a, b);
    }

    [Fact]
    public void A_pair_of_undos_that_works_though_neither_alone_does_is_two_warnings_that_also_need_each_other()
    {
        // The divided hall with its north opening closed by the master; two plugins each put a box in the south opening, one
        // behind the other.
        var (s, _, a, b) = BuildPairOfBoxes();
        using var _s = s;
        var run = s.Run(Cal.Test, [s.F.Master, a, b]);
        s.Check(new Expect().Warnings(2)
                 .Finding($"finding OneUnit [box A by {a.FileName}] npc 1 player 0" +
                          $"\n  impact NPC-ACCESS|sit|chair01|npcs-in-room|-: {Lost(Step.WalkingGroundAtUsePoint)}; repaired by box A + box B; also needs box B; listed under 2 changes")
                 .Finding($"finding OneUnit [box B by {b.FileName}] npc 1 player 0" +
                          $"\n  impact NPC-ACCESS|sit|chair01|npcs-in-room|-: {Lost(Step.WalkingGroundAtUsePoint)}; repaired by box A + box B; also needs box A; listed under 2 changes")
                 .Npc(1, (1, Lost(Step.WalkingGroundAtUsePoint) + "; repairs: [box A + box B] Proved; needed: box A + box B")),
                AccessFurtherAttributionTests.NpcOnly(s, run), Show.Warnings | Show.Impacts | Show.NpcUses | Show.Repairs);
    }

    /// <summary>The run with every player impact and use dropped, for a test that states the NPC side only.</summary>
    internal static AccessRun NpcOnly(Scene s, AccessRun r) => r with
    {
        Player = r.Player with { Uses = [] },
        Join = r.Join with { Warnings = r.Join.Warnings.Select(f => f with { Impacts = f.Impacts.Where(i => i.Use.Kind == AccessCheckKind.NpcAccess).ToList() }).ToList() },
    };

    /// <summary>Ag5: Skyrim.esm's chair in the hall's corner, walled off by one plugin whose only master is Skyrim.esm, so its
    /// own order (the plugin and its actual masters) is the combined order and the baseline is Skyrim.esm alone.</summary>
    internal static (Scene S, FixtureRoom Hall, FixtureRef Chair, FixturePlugin Walls, FixtureRef Wall) BuildOneModWall()
    {
        var s = new Scene("Ag5", masterName: "Skyrim");
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var p = s.F.Plugin("Walls");
        var wall = s.L(p.Wall(hall, Scene.CornerWall.From, Scene.CornerWall.To), "wall");
        return (s, hall, chair, p, wall);
    }

    [Fact]
    public void A_mod_that_walls_off_a_base_game_chair_on_its_own_is_out_of_reach_with_it_and_its_masters_alone_without_a_warning() =>
        A_mod_that_walls_off_a_base_game_chair_on_its_own_is_out_of_reach_with_it_and_its_masters_alone_without_a_warning_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void A_mod_that_walls_off_a_base_game_chair_on_its_own_is_out_of_reach_with_it_and_its_masters_alone_without_a_warning_player_half() =>
        A_mod_that_walls_off_a_base_game_chair_on_its_own_is_out_of_reach_with_it_and_its_masters_alone_without_a_warning_in(Half.Both);

    static void A_mod_that_walls_off_a_base_game_chair_on_its_own_is_out_of_reach_with_it_and_its_masters_alone_without_a_warning_in(Half half)
    {
        var (s, _, _, p, _) = BuildOneModWall();
        using var _s = s;
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        s.Check(half, new Expect().Warnings(0)
                 .Npc(1, (1, $"OutOfReachWithItsMastersAlone at WalkingGroundAtUsePoint by {p.FileName}"))
                 .Player(1, (1, $"OutOfReachWithItsMastersAlone at AimLine by {p.FileName}"))
                 .Totals(0, 0, 0, 0, inside: 2), run);
    }

    [Fact]
    public void A_vanilla_only_navmesh_fix_from_the_unofficial_patch_is_no_loss()
    {
        // Skyrim.esm's navmesh has a hole in the middle of the hall (x 448..576, y 192..320); the unofficial patch fills it.
        var s = new Scene("Ag6", masterName: "Skyrim");
        using var _s = s;
        bool Hole(float x, float y) => x > 448 && x < 576 && y > 192 && y < 320;
        var hall = s.BuildHall(omitNav: Hole);
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var patch = s.F.Plugin("Unofficial Skyrim Special Edition Patch", master: true, s.F.Master);
        patch.Navmesh(hall, s.HallNavWithDoor());
        var run = s.Run(Cal.Test, [s.F.Master, patch]);
        s.Check(new Expect().Warnings(0).Npc(1, (1, Ok(Step.Completion))).Totals(0, 0, 0, 0), run, Show.Warnings | Show.NpcUses | Show.Totals);
    }
}

public class AccessFurtherActorsAndDoorsTests
{
    /// <summary>Ah1: the guest stands in the Cellar, whose one load door leads into the hall; the guest's package names the
    /// hall's chair. A second actor (no package) stands beside the chair. A later plugin lays a block across the cellar's whole
    /// width between the guest and the door, so the guest's one start is cut off from every way to the chair.</summary>
    internal static (Scene S, FixtureRoom Hall, FixtureRoom Cellar, FixtureRef Chair, FixtureRef Guest, FixtureRef CellarDoor, FixturePlugin Block) BuildNamedActorOutside()
    {
        var s = new Scene("Ah1");
        var hall = s.BuildHall();
        var cellar = s.L(s.F.Room("Cellar"));
        var m = s.F.Master;
        m.Floor(cellar, 0, 0, 512, 512);
        var (hallSide, cellarSide) = m.LoadDoors(hall, new Vector3(1016, 128, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(960, 128, 0),
                                                 cellar, new Vector3(256, 8, 0), Scene.FacingYaw(new Vector2(0, 1)), new Vector3(256, 64, 0));
        s.L(hallSide, "hall cellar door"); s.L(cellarSide, "cellar door");
        m.Navmesh(cellar, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(256, 32), cellarSide.Key));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        var (guestNpc, packs) = s.F.Npc("Guest", chair);
        var guest = s.L(m.Actor(cellar, guestNpc, new Vector3(256, 400, 0)), "guest");
        var (otherNpc, _) = s.F.Npc("Other");
        s.L(m.Actor(hall, otherNpc, new Vector3(960, 380, 0)), "other");
        s.L(packs[0], "guest package");
        s.Focus(chair);
        var p = s.F.Plugin("Block");
        s.L(p.Solid(cellar, new Vector3(256, 96, 0), new Vector3(512, 16, 256)), "block");
        return (s, hall, cellar, chair, guest, cellarSide, p);
    }

    [Fact]
    public void A_named_actor_outside_the_room_is_not_credited_by_another_actor_beside_the_chair()
    {
        var (s, _, _, _, _, _, p) = BuildNamedActorOutside();
        using var _s = s;
        var m = s.F.Master;
        var run = s.Run(Cal.Test, [m, p]);
        // plan 13.170 (4): the load door the block cuts off is a use of its own, counted beside the chair behind it, one warning
        s.Check(new Expect().Warnings(1)
                 .Finding($"finding OneUnit [block by {p.FileName}] npc 2 player 0" +
                          $"\n  impact NPC-ACCESS|open|cellar door|npcs-in-room|-: {Lost(Step.WalkingGroundAtUsePoint)}; repaired by block" +
                          $"\n  impact NPC-ACCESS|sit|chair01|guest|guest package: {Lost(Step.Start)}; repaired by block")
                 .Totals(1, 2, 2, 0), run, Show.Warnings | Show.Impacts | Show.Totals);
    }

    [Fact]
    public void Two_doors_that_lead_only_to_each_other_give_no_strict_start() =>
        Two_doors_that_lead_only_to_each_other_give_no_strict_start_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void Two_doors_that_lead_only_to_each_other_give_no_strict_start_player_half() =>
        Two_doors_that_lead_only_to_each_other_give_no_strict_start_in(Half.Both);

    static void Two_doors_that_lead_only_to_each_other_give_no_strict_start_in(Half half)
    {
        var s = new Scene("Ah2");
        using var _s = s;
        var a = s.BuildHall("RoomA", outsideDoor: false);
        var b = s.L(s.F.Room("RoomB"));
        var m = s.F.Master;
        m.Floor(b, 0, 0, 512, 512);
        m.Navmesh(b, NavShape.Grid(0, 0, 512, 512, 0, 64));
        m.LoadDoors(a, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0), b, new Vector3(256, 8, 0), Scene.FacingYaw(new Vector2(0, 1)), new Vector3(256, 64, 0));
        var chair = s.Chairs(a, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var p = s.F.Plugin("Box");
        p.Solid(a, new Vector3(200, 100, 0), new Vector3(32, 32, 32));
        var run = s.Run(half, Cal.Test, [m, p]);
        // NPCs: one standing in room A walks to the chair whatever its doors lead to
        if (half == Half.Npc) { s.CheckNoNpcLoss(run, judged: ["NPC-ACCESS|sit|chair01|npcs-in-room|-: Accessible at Completion"]); return; }
        s.Check(new Expect().Warnings(0).Player(1, (1, NA(Step.Start, Code.NoProvenRoot, ("place", a.EditorId), ("start", b.EditorId)))), run, Show.Warnings | Show.PlayerUses);
    }

    [Fact]
    public void A_door_blocking_a_chest_and_the_chest_blocking_the_door_are_two_distinct_rows() =>
        A_door_blocking_a_chest_and_the_chest_blocking_the_door_are_two_distinct_rows_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void A_door_blocking_a_chest_and_the_chest_blocking_the_door_are_two_distinct_rows_player_half() =>
        A_door_blocking_a_chest_and_the_chest_blocking_the_door_are_two_distinct_rows_in(Half.Both);

    static void A_door_blocking_a_chest_and_the_chest_blocking_the_door_are_two_distinct_rows_in(Half half)
    {
        // Two alcoves on the north wall: alcove 1 holds door A (an interior door), alcove 2 a chest. One plugin moves the
        // chest into the mouth of alcove 1 (blocking door A); another moves door A, turned, into the mouth of alcove 2
        // (blocking the chest). A sorted pair would give both rows one identity.
        var s = new Scene("Ah3");
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        foreach (var x in new[] { 704f, 832, 960 }) m.Wall(hall, new Vector2(x, 512), new Vector2(x, 384));
        var door = s.L(m.Place(hall, s.F.InteriorDoorBase, new Vector3(768, 500, 0), MathF.PI), "door A");
        var chest = s.L(m.Place(hall, s.F.ChestBase, new Vector3(896, 470, 0), MathF.PI), "chest");
        s.Focus(door, chest);
        var pc = s.F.Plugin("MoveChest"); pc.Move(chest, new Vector3(768, 392, 0));
        var pd = s.F.Plugin("MoveDoor"); pd.Move(door, new Vector3(896, 392, 0), MathF.PI / 2);
        var run = s.Run(half, Cal.Test, [m, pc, pd]);
        if (half == Half.Npc) { s.CheckNoNpcLoss(run); return; }
        s.Check(new Expect()
                 .Row("PLAYER-ACCESS|open|chest|player|-|door A")
                 .Row("PLAYER-ACCESS|open|door A|player|-|chest"), run, Show.Rows);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_door_lost_takes_the_room_behind_it_unless_the_room_has_a_second_entrance(bool secondEntrance) =>
        A_door_lost_takes_the_room_behind_it_unless_the_room_has_a_second_entrance_in(Half.Npc, secondEntrance);

    [Theory(Skip = PlayerDeferred.Why)]
    [InlineData(false)]
    [InlineData(true)]
    public void A_door_lost_takes_the_room_behind_it_unless_the_room_has_a_second_entrance_player_half(bool secondEntrance) =>
        A_door_lost_takes_the_room_behind_it_unless_the_room_has_a_second_entrance_in(Half.Both, secondEntrance);

    static void A_door_lost_takes_the_room_behind_it_unless_the_room_has_a_second_entrance_in(Half half, bool secondEntrance)
    {
        var (s, _, _, cellarDoor, _, p) = BuildDoorAndCellar(secondEntrance);
        using var _s = s;
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        // The cellar door itself costs NPCs nothing: the hall's navmesh never carried its door triangle, with or without the wall. An
        // NPC who comes in by it (a follower comes through any door with the player) stands at its arrival, on the wall's east side,
        // and no longer gets to the hall's own outdoor door at the other end. The cellar's second entrance changes neither.
        if (half == Half.Npc)
        {
            s.Check(new Expect().Warnings(1).Finding($"finding OneUnit [block by {p.FileName}] npc 1 player 0" +
                                                     $"\n  impact NPC-ACCESS|open|hall door|npcs-in-room|-: {Lost(Step.OnTheWay)}; repaired by block"),
                    run, Show.Warnings | Show.Impacts);
            Assert.Equal(AccessOutcomeKind.AlreadyOutOfReachBefore, run.Npc.Uses.Single(u => u.Use.Target == cellarDoor.Key.ToString() && AccessActors.IsToken(u.Use.ActorOrClass)).Outcome.Kind);
            return;
        }
        var e = new Expect().Warnings(1);
        if (secondEntrance)
            e.Finding($"finding OneUnit [block by {p.FileName}] npc 0 player 1")
             .Player(2, (1, Ok(Step.AimLine)), (1, Lost(Step.StanceReached)));
        else
            e.Finding($"finding OneUnit [block by {p.FileName}] npc 0 player 2")
             .Player(2, (1, Lost(Step.Start)), (1, Lost(Step.StanceReached)));
        s.Check(e, run, Show.Warnings | Show.PlayerUses);
    }

    internal static (Scene S, FixtureRoom Hall, FixtureRoom Cellar, FixtureRef HallSide, FixtureRef Chest, FixturePlugin Block) BuildDoorAndCellar(bool secondEntrance)
    {
        // Hall -> Cellar through a load door pair at the hall's east wall; a chest in the cellar. A later plugin walls off the
        // hall's east end (x 812..828, the full depth), so no stance within the 150 u pick length of the door is reached. With a
        // second entrance the cellar also has its own door from outdoors, whose ground joins the edge of the window.
        var s = new Scene("Ah4");
        var hall = s.BuildHall();
        var cellar = s.L(s.F.Room("Cellar"));
        var m = s.F.Master;
        m.Floor(cellar, 0, 0, 512, 512);
        var (hallSide, cellarSide) = m.LoadDoors(hall, new Vector3(1016, 256, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(960, 256, 0),
                                                 cellar, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0));
        s.L(hallSide, "cellar door"); s.L(cellarSide, "cellar door back");
        if (secondEntrance)
        {
            var (inside, outside) = m.LoadDoorOutside(cellar, new Vector3(504, 256, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(448, 256, 0),
                                                      new Vector3(512, -512, 0), Scene.FacingYaw(new Vector2(0, -1)), new Vector3(512, -600, 0));
            s.L(inside, "cellar outdoor door"); s.L(outside, "cellar outdoor door outside");
            m.SolidOutside(new Vector3(512, -512, -16), new Vector3(1024, 1024, 16));
        }
        m.Navmesh(cellar, NavShape.Grid(0, 0, 512, 512, 0, 64));
        var chest = s.L(m.Place(cellar, s.F.ChestBase, new Vector3(256, 470, 0), MathF.PI), "chest");
        s.Focus(hallSide, chest);
        var p = s.F.Plugin("Block");
        s.L(p.Wall(hall, new Vector2(820, 0), new Vector2(820, Scene.HallY)), "block");
        return (s, hall, cellar, hallSide, chest, p);
    }

    /// <summary>Ah5: two halls each with a chair closed off by a wall of one plugin. The second room (512 x 512, no walls, its
    /// floor's edge the only bound) has its chair at (448, 470) facing south, closed into its north-east corner by a wall from
    /// (300, 512) to (512, 300).</summary>
    internal static (Scene S, FixtureRoom Hall, FixtureRoom Second, FixtureRef Chair1, FixtureRef Chair2, FixturePlugin Walls) BuildTwoHalls()
    {
        var s = new Scene("Ah5");
        var hall = s.BuildHall();
        var second = s.L(s.F.Room("Second"));
        var m = s.F.Master;
        m.Floor(second, 0, 0, 512, 512);
        var (hs, ss) = m.LoadDoors(hall, new Vector3(1016, 128, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(960, 128, 0), second, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0));
        m.Navmesh(second, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), ss.Key));
        var c1 = s.Chairs(hall, 1, 960, 960, 440)[0];
        var c2 = s.L(m.Place(second, s.F.Chair(), new Vector3(448, 470, 0), MathF.PI), "chair02");
        s.Focus(c1, c2);
        var p = s.F.Plugin("Walls");
        p.Wall(hall, Scene.CornerWall.From, Scene.CornerWall.To);
        s.L(p.Wall(second, new Vector2(300, 512), new Vector2(512, 300)), "second wall");
        return (s, hall, second, c1, c2, p);
    }

    [Fact]
    public void A_subset_run_answers_only_the_cells_it_names() =>
        A_subset_run_answers_only_the_cells_it_names_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void A_subset_run_answers_only_the_cells_it_names_player_half() =>
        A_subset_run_answers_only_the_cells_it_names_in(Half.Both);

    static void A_subset_run_answers_only_the_cells_it_names_in(Half half)
    {
        // The run names only the second hall.
        var (s, _, second, _, _, p) = BuildTwoHalls();
        using var _s = s;
        var m = s.F.Master;
        var input = s.Input(Cal.Test, [m, p]) with { Cells = new HashSet<string> { second.Cell.ToString() } };
        var npc = NpcAccessCheck.Run(input);
        AccessRun Joint(AccessCheckResult player) => new(npc, player, AccessCauses.Findings([npc, player]),
                                                         AccessJoin.Join(Scene.Receipt(npc), Scene.Receipt(player), []));
        var run = half == Half.Both ? Joint(PlayerAccessCheck.Run(input)) : Scene.NpcAlone(npc);
        s.Check(half, new Expect().Warnings(1).Finding($"finding OneUnit [second wall by {p.FileName}] npc 1 player 1")
                 .Npc(1, (1, Lost(Step.WalkingGroundAtUsePoint))).Player(1, (1, Lost(Step.AimLine))), run, Show.Warnings | Show.Uses);
    }
}
