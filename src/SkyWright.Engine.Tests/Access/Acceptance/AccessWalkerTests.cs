using System.Reflection;
using System.Text.Json.Nodes;
using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Brief S2 turn 14 items 7 to 10: the calibration's rows are asked with the conditions a walk really meets, each setup is measured
// with its own NPCs, and an unknown entry side or an unknown start never makes a loss.

public class AccessWalkerTests
{
    /// <summary>The diagnostic calibration, with a change to one row's JSON.</summary>
    static AccessCalibration With(Action<Func<string, JsonObject>> change)
    {
        var path = Path.Combine(Path.GetDirectoryName(Contracts.AccessCalibrationTests.TestPath())!, "test-diagnostic-solids.json");
        var doc = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        change(id => doc["behaviours"]!.AsArray().Select(n => n!.AsObject()).Single(o => (string?)o["id"] == id));
        return AccessCalibration.Parse(System.Text.Encoding.UTF8.GetBytes(doc.ToJsonString()), "test-walker.json", allowTest: true);
    }

    static JsonObject Conditions(params string[] names) => new() { ["conditions"] = new JsonArray([.. names.Select(n => (JsonNode)n)]) };

    /// <summary>The guest's task on a chair the hall's cross wall, a selected plugin's, cuts off.</summary>
    static string Walled(string prefix, AccessCalibration cal, (float Race, float Own, AccessNpcBodyKind Body)? body = null)
    {
        var s = new Scene(prefix);
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var (npc, packs) = s.F.Npc("Guest", chair);
        s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
        s.L(packs[0], "guest task");
        if (body is { } b) s.Bodies[npc] = b;
        var wall = s.F.Plugin("Wall");
        s.L(wall.Wall(hall, new Vector2(600, 0), new Vector2(600, 512)), "wall");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, wall]) with { Calibration = cal });
        return AccessHeadRoomTests.Line(s, r.Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.OriginOrPackage is not null));
    }

    [Fact]
    public void A_wall_row_measured_on_the_standard_body_stops_that_body_and_is_open_for_another()
    {
        var cal = With(row => row(AccessBehaviours.NpcWallOnWalkingGround)["appliesTo"] = Conditions(AccessScopeConditions.StandardBodyWalking));
        Assert.StartsWith("Lost at OnTheWay", Walled("Wk1", cal));
        Assert.StartsWith("NotAssessed at OnTheWay", Walled("Wk2", cal, (1.03f, 1.15f, AccessNpcBodyKind.Adult)));
    }

    [Fact]
    public void A_wall_row_measured_on_one_box_across_the_only_way_is_open_for_every_wall_of_a_room()
    {
        var cal = With(row => row(AccessBehaviours.NpcWallOnWalkingGround)["appliesTo"] =
            Conditions(AccessScopeConditions.FullWidthBoxNoLayer, AccessScopeConditions.StandardBodyWalking));
        Assert.StartsWith("NotAssessed at OnTheWay", Walled("Wk3", cal));
    }

    [Fact]
    public void A_layer_row_measured_on_the_standard_body_is_open_for_another()
    {
        var cal = With(row => row("layers.static.blocks-npc-body")["appliesTo"] = Conditions(AccessScopeConditions.StandardBodyWalking));
        Assert.StartsWith("Lost at OnTheWay", Walled("Wk4", cal));
        Assert.StartsWith("NotAssessed at OnTheWay", Walled("Wk5", cal, (1.03f, 1.15f, AccessNpcBodyKind.Adult)));
    }

    [Theory]
    [InlineData(60, 56)]
    [InlineData(48, 44)]
    public void The_opening_each_body_needs_is_read_from_the_corridor_rows_two_ends(float passed, float refused)
    {
        var cal = With(row =>
        {
            var gap = row(AccessBehaviours.NpcCorridorGap);
            gap["status"] = "band"; gap["strict"] = passed; gap["strictInclusive"] = true; gap["generous"] = refused; gap["generousInclusive"] = false;
            gap.Remove("appliesTo");
            if (gap["evidence"] is JsonArray ev && ev.Count == 0) ev.Add("test: ends declared");
        });
        Assert.Equal(passed, 2 * AccessNpcBody.Of(cal, AccessPass.Strict).Radius);
        Assert.Equal(refused, 2 * AccessNpcBody.Of(cal, AccessPass.Generous).Radius);
    }

    [Fact]
    public void The_shipped_corridor_row_gives_the_strict_body_48_and_no_width_a_room_could_lose_a_use_on()
    {
        var shipped = AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath);
        Assert.Equal(48, 2 * AccessNpcBody.Of(shipped, AccessPass.Strict).Radius);
        Assert.Equal(0, AccessNpcBody.Of(shipped, AccessPass.Generous).Radius);
    }

    /// <summary>A scene source whose earlier setup gives a use's NPCs as <paramref name="then"/> makes them.</summary>
    sealed class ThenActors(IAccessSceneSource inner, Func<AccessUseActor, AccessUseActor> then) : IAccessSceneSource
    {
        public AccessArmBuild Build(string arm, IReadOnlyList<RepairUnit> undo) => Hook(arm, inner.Build(arm, undo));
        public AccessArmBuild Build(string arm, IReadOnlyList<RepairUnit> undo, string baseline) => Hook(arm, inner.Build(arm, undo, baseline));
        AccessArmBuild Hook(string arm, AccessArmBuild b) => b.View is null || arm == AccessArms.Combined ? b : b with { View = new View(b.View, then) };

        sealed class View(IAccessArmView v, Func<AccessUseActor, AccessUseActor> then) : IAccessArmView
        {
            public IReadOnlyList<string> Cells => v.Cells;
            public AccessScene? Scene(string cell) => v.Scene(cell);
            public IReadOnlyList<AccessCandidateUse> Uses(string cell) => [.. v.Uses(cell).Select(u => u with { Actors = u.Actors?.Select(then).ToList() })];
            public IReadOnlyList<AccessArrival> Arrivals(string cell) => v.Arrivals(cell);
            public string? CellOf(Mutagen.Bethesda.Plugins.FormKey reference) => v.CellOf(reference);
            public string Name(Mutagen.Bethesda.Plugins.FormKey reference) => v.Name(reference);
            public string Place(string cell) => v.Place(cell);
        }
    }

    [Fact]
    public void The_earlier_setup_is_measured_with_the_earlier_setups_own_body()
    {
        // A beam of the master's 150 u over the hall; the head room is known for the standard body alone. A mod makes the guest taller
        // and shuts the hall. Before the mod the guest was the standard body and walked under the beam, so the walk is lost. With
        // the taller guest put into the earlier setup nothing would be known of the way there, and the loss would be missed.
        var s = new Scene("Wk6");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var (npc, packs) = s.F.Npc("Guest", chair);
        s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
        s.L(packs[0], "guest task");
        s.Bodies[npc] = (1.03f, 1.15f, AccessNpcBodyKind.Adult);
        s.L(s.F.Master.Solid(hall, new Vector3(600, 256, 150), new Vector3(32, 512, 16)), "beam");
        var wall = s.F.Plugin("Wall");
        s.L(wall.Wall(hall, new Vector2(700, 0), new Vector2(700, 512)), "wall");
        var input = s.Input(Cal.Test, [s.F.Master, wall]) with { Calibration = HeadRoom.Given(scoped: true) };
        string Line(AccessCheckInput i) => AccessHeadRoomTests.Line(s, NpcAccessCheck.Run(i).Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.OriginOrPackage is not null));
        Assert.StartsWith("NotAssessed", Line(input));
        Assert.StartsWith("Lost at OnTheWay", Line(input with { Scenes = new ThenActors(input.Scenes!, a => a with { OwnHeight = 1f }) }));
    }

    /// <summary>One room's own use of a chair with the given entries, its front closed off by a selected plugin's walls where
    /// <paramref name="front"/>, else the hall cut across.</summary>
    static string Seat(string prefix, AccessCalibration cal, string? sides, bool front)
    {
        var s = new Scene(prefix);
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 300, s.F.Chair("Seat", sides is null ? [] : [new FixtureEntry(new Vector3(0, -2, 34), 0, "Sit", sides)]))[0];
        s.Focus(chair);
        var mod = s.F.Plugin("Mod");
        if (front)
        {
            // a solid that fills the ground before the seat and just round it: nobody gets within the entry band of its front, and
            // the ground behind it stays open, near enough for a side entry
            s.L(mod.Solid(hall, new Vector3(960, 258, 0), new Vector3(120, 144, 256)), "front block");
        }
        else s.L(mod.Wall(hall, new Vector2(600, 0), new Vector2(600, 512)), "wall");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod]) with { Calibration = cal });
        return string.Join(" / ", r.Uses.Where(x => s.InFocus(x.Use.Target)).Select(u => AccessHeadRoomTests.Line(s, u)));
    }

    internal static AccessCalibration SidesOpen() => With(row =>
    {
        var e = row(AccessBehaviours.SeatEntrySideSense);
        e["status"] = "open"; e.Remove("answer");
    });

    [Fact]
    public void A_seat_whose_only_entry_side_is_unknown_is_not_settled_and_not_out_of_reach_before()
    {
        var line = Seat("Wk7", SidesOpen(), "Left", front: false);
        Assert.StartsWith("NotAssessed at WalkingGroundAtUsePoint: EntrySideSenseUnmeasured", line);
    }

    [Fact]
    public void A_seat_that_names_no_entry_side_is_not_settled_with_a_reason_of_its_own()
    {
        var line = Seat("Wk8", With(_ => { }), null, front: false);
        Assert.StartsWith("NotAssessed at WalkingGroundAtUsePoint: SeatNamesNoEntrySide", line);
    }

    [Fact]
    public void A_seat_whose_front_is_closed_and_whose_other_side_is_unknown_is_not_lost()
    {
        var line = Seat("Wk9", SidesOpen(), "Front, Left", front: true);
        Assert.True(line.StartsWith("NotAssessed at WalkingGroundAtUsePoint: EntrySideSenseUnmeasured", StringComparison.Ordinal), line);
        // where nobody gets near the seat at all, the unknown side changes nothing: the loss stands
        Assert.StartsWith("Lost at OnTheWay", Seat("Wka", SidesOpen(), "Front, Left", front: false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_use_whose_only_NPC_now_starts_inside_an_object_is_not_lost(bool named)
    {
        var s = new Scene("Wkb");
        using var _s = s;
        var room = RealShapes.Plain(s, "Room");
        var chair = s.L(s.F.Master.Place(room, s.F.Chair(), new Vector3(296, 200, 0), MathF.PI), "chair01");
        s.Focus(chair);
        var npc = named ? s.F.Npc("Guest", chair).Npc : s.F.Npc("Guest").Npc;
        s.L(s.F.Master.Actor(room, npc, new Vector3(96, 128, 0)), "guest");
        var cover = s.F.Plugin("Cover");
        s.L(cover.Solid(room, new Vector3(96, 128, 0), new Vector3(96, 96, 128)), "cover");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, cover]));
        var line = AccessHeadRoomTests.Line(s, r.Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.OriginOrPackage is null != named));
        Assert.StartsWith("NotAssessed at Start: NpcStartObstructed actor=guest", line);
        Assert.Contains("object=cover", line);
    }

    /// <summary>A crate of panels round the guest, 96 u wide and 128 u high inside its lid: closed, it is what the guest starts inside; without a lid
    /// nothing hangs over the guest and its sides are what it cannot get past; with the side towards the chair missing the guest walks clear of it
    /// under the lid, and head room is the question.</summary>
    [Theory]
    [InlineData("closed", "NotAssessed at Start: NpcStartObstructed", true)]
    [InlineData("no lid", null, false)]
    [InlineData("one side missing", "NotAssessed at Start: NpcHeadRoomUnmeasured", true)]
    public void Head_room_is_read_at_a_start_only_where_the_NPC_walks_clear_of_what_it_is_under(string crate, string? says, bool lid)
    {
        var s = new Scene("Wkc");
        using var _s = s;
        var room = RealShapes.Plain(s, "Room");
        var chair = s.L(s.F.Master.Place(room, s.F.Chair(), new Vector3(296, 200, 0), MathF.PI), "chair01");
        s.Focus(chair);
        s.L(s.F.Master.Actor(room, s.F.Npc("Guest", chair).Npc, new Vector3(96, 128, 0)), "guest");
        var panels = new List<FixtureBox>
        {
            new(new(-48, -48, 0), new(-44, 48, 128), AccessFixture.Static),
            new(new(-48, -48, 0), new(48, -44, 128), AccessFixture.Static), new(new(-48, 44, 0), new(48, 48, 128), AccessFixture.Static),
        };
        if (crate != "one side missing") panels.Add(new(new(44, -48, 0), new(48, 48, 128), AccessFixture.Static));
        if (lid) panels.Add(new(new(-48, -48, 124), new(48, 48, 128), AccessFixture.Static));
        var cover = s.F.Plugin("Cover");
        s.L(cover.Place(room, s.F.StaticOf("Crate", new FixtureMesh(panels, [])), new Vector3(96, 128, 0)), "cover");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, cover]));
        var line = AccessHeadRoomTests.Line(s, r.Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.OriginOrPackage is not null));
        if (says is null) Assert.True(!line.Contains("HeadRoom") && !line.Contains("NpcStartObstructed") && !line.StartsWith("Accessible"), line);
        else Assert.True(line.StartsWith(says) && line.Contains("cover"), line);
    }

    [Fact]
    public void A_front_entered_seat_replaced_by_one_entered_from_an_unknown_side_is_not_lost()
    {
        var s = new Scene("Wkd");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 300)[0];
        s.Focus(chair);
        AccessSavedMovesTests.Guest(s, hall, "Guest", new Vector3(200, 256, 0), chair);
        var mod = s.F.Plugin("Mod");
        mod.Rebase(chair, s.F.Chair("SideSeat", [new FixtureEntry(new Vector3(0, -2, 34), 0, "Sit", "Left")]));
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod]) with { Calibration = SidesOpen() });
        Assert.All(r.Uses.Where(x => s.InFocus(x.Use.Target)), u => Assert.StartsWith("NotAssessed at WalkingGroundAtUsePoint: EntrySideSenseUnmeasured", AccessHeadRoomTests.Line(s, u)));
    }

    /// <summary>The uses of a chair in a plain room, a guest placed at <paramref name="guest"/> (null: none), beside a change that
    /// has nothing to do with it.</summary>
    static IReadOnlyList<(string Line, AccessOutcome Outcome)> PlainRoom(string prefix, Vector3? guest, bool wall = false, Func<AccessCandidateUse, AccessCandidateUse>? hook = null)
    {
        var s = new Scene(prefix);
        using var _s = s;
        var room = RealShapes.Plain(s, "Room");
        var chair = s.L(s.F.Master.Place(room, s.F.Chair(), new Vector3(296, 200, 0), MathF.PI), "chair01");
        s.Focus(chair);
        if (guest is { } at) s.L(s.F.Master.Actor(room, s.F.Npc("Guest").Npc, at), "guest");
        if (hook is not null) s.UseHook = hook;
        var mod = s.F.Plugin("Mod");
        if (wall) s.L(mod.Wall(room, new Vector2(200, 0), new Vector2(200, RealShapes.RoomY)), "wall");
        else s.L(mod.Solid(room, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod]));
        return r.Uses.Where(x => s.InFocus(x.Use.Target)).Select(u => (AccessHeadRoomTests.Line(s, u), u.Outcome)).ToList();
    }

    [Fact]
    public void A_use_in_a_room_nobody_is_in_or_comes_into_is_not_settled_and_says_so()
    {
        var (line, _) = Assert.Single(PlainRoom("Wke", null));
        Assert.StartsWith("NotAssessed at Start: NpcNoStart", line);
    }

    [Fact]
    public void An_NPC_whose_start_has_no_navmesh_in_either_setup_does_not_make_the_use_out_of_reach_before()
    {
        var (line, _) = Assert.Single(PlainRoom("Wkf", new Vector3(5000, 128, 0)));
        Assert.StartsWith("NotAssessed at Start: NpcStartOffWalkingGround", line);
    }

    [Fact]
    public void A_use_shut_off_before_and_now_stays_so_where_only_the_strict_body_has_no_place_at_the_start()
    {
        // a slab 132 u over the guest: the strict body (136 u) does not stand there, the generous one (128 u) does and is stopped by the
        // master's own wall in both setups, so the way is measured shut and the use was out of reach before
        var s = new Scene("Wkj");
        using var _s = s;
        var room = RealShapes.Plain(s, "Room");
        var chair = s.L(s.F.Master.Place(room, s.F.Chair(), new Vector3(296, 200, 0), MathF.PI), "chair01");
        s.Focus(chair);
        s.F.Master.Solid(room, new Vector3(96, 128, 132), new Vector3(96, 96, 16));
        s.F.Master.Wall(room, new Vector2(200, 0), new Vector2(200, RealShapes.RoomY));
        s.L(s.F.Master.Actor(room, s.F.Npc("Guest").Npc, new Vector3(96, 128, 0)), "guest");
        var mod = s.F.Plugin("Mod"); s.L(mod.Solid(room, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod]));
        var u = Assert.Single(r.Uses, x => s.InFocus(x.Use.Target));
        Assert.True(u.Outcome.Kind == AccessOutcomeKind.AlreadyOutOfReachBefore, AccessHeadRoomTests.Line(s, u));
    }

    [Fact]
    public void Every_outcome_of_a_use_no_NPC_is_tied_to_says_so()
    {
        static AccessCandidateUse Nobody(AccessCandidateUse c) => c.Use.OriginOrPackage is null ? c with { Actors = [] } : c;
        foreach (var (prefix, wall, kind) in new[] { ("Wkg", false, AccessOutcomeKind.Accessible), ("Wkh", true, AccessOutcomeKind.Lost) })
        {
            // NPCs come in by the hall's door; nobody is placed in the hall and no record names anybody for the chair
            using var s = new Scene(prefix);
            var hall = s.BuildHall();
            s.Focus(s.Chairs(hall, 1, 960, 960, 440)[0]);
            s.UseHook = Nobody;
            var mod = s.F.Plugin("Mod");
            if (wall) mod.Wall(hall, new Vector2(512, 0), new Vector2(512, Scene.HallY)); else mod.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16));
            var o = Assert.Single(NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod])).Uses, u => s.InFocus(u.Use.Target)).Outcome;
            Assert.Equal(kind, o.Kind);
            Assert.True(o.TiedToNobody?.StartsWith("No NPC is tied to", StringComparison.Ordinal) == true, $"{kind}: the outcome says \"{o.TiedToNobody}\"");
        }
        Assert.Null(Assert.Single(PlainRoom("Wki", new Vector3(96, 128, 0))).Outcome.TiedToNobody);
    }

    /// <summary>Fails until the comparison itself is told which plugins are the fix (the findings lane's
    /// <see cref="AccessConfigurationIdentity.RefuseComparison"/>): a recheck compares the same selection apart from them, and any
    /// other difference refuses it with a sentence that names it.</summary>
    [Fact]
    public void Two_results_whose_selections_differ_only_by_the_plugins_named_as_the_fix_are_comparable()
    {
        var by = typeof(AccessConfigurationIdentity).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .SingleOrDefault(m => m.Name == nameof(AccessConfigurationIdentity.RefuseComparison) && m.GetParameters().Length == 3);
        Assert.True(by is not null, "RefuseComparison takes no list of the plugins named as the fix, so a recheck with a fix added is refused");
        using var s = new Scene("Wkc");
        s.BuildHall();
        var mod = s.F.Plugin("Mod"); var fix = s.F.Plugin("Fix"); var other = s.F.Plugin("Other");
        AccessConfigurationIdentity Of(params FixturePlugin[] order) => NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, .. order])).Configuration!;
        string? Refused(AccessConfigurationIdentity a, AccessConfigurationIdentity b) => ((AccessSentence?)by!.Invoke(null, [a, b, new[] { fix.FileName }]))?.Text;
        Assert.Null(Refused(Of(mod), Of(mod, fix)));
        Assert.Contains(other.FileName, Refused(Of(mod), Of(mod, other, fix)));
    }
}
