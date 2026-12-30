using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Contracts;
using SkyWright.TestKit;
using Xunit;
using static SkyWright.Engine.Tests.Access.Acceptance.S2;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Stage S2's cases 13 to 17 (plan 12.8, 13.4, 12.9 (4)), on the one saved-room reader (plan 13.187): AccessSavedRun, as
// npcaccessprobe --check --evaluated-rooms --saved-results runs it, with the ways to each room's named uses from
// AccessEvaluatedRooms and the parts of its key from AccessRunParts.Of. A saved answer is reused only while every input of its key
// is unchanged; every run is held against the check's own answers on the same order without saved results.
//
// The town: Home, Inn and Shop are 512 x 512 rooms, each with one load door at (8, 256) to the fixture's one exterior cell
// (doors outside at (-512, 256), (2048, 256) and (-512, 2048)). The exterior has no navmesh and no ground, so no outdoor leg is
// proved and every walk across the outside is withheld. The barmaid stands in Home with a task on the Inn's chair; the clerk
// stands in Home with a task on the Shop's chair.

static class Town
{
    public static (Scene S, FixtureRoom Home, FixtureRoom Inn, FixtureRoom Shop, FixtureRef InnChair, FixtureRef ShopChair) Build(string prefix)
    {
        var s = new Scene(prefix);
        var m = s.F.Master;
        FixtureRoom Room(string name, Vector3 outside)
        {
            var room = s.L(s.F.Room(name));
            m.Floor(room, 0, 0, 512, 512);
            var (inside, outer) = m.LoadDoorOutside(room, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0),
                                                    outside, Scene.FacingYaw(new Vector2(-1, 0)), outside + new Vector3(-88, 0, 0));
            s.L(inside, name.ToLowerInvariant() + " door"); s.L(outer, name.ToLowerInvariant() + " door outside");
            m.Navmesh(room, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), inside.Key));
            return room;
        }
        var home = Room("Home", new Vector3(-512, 256, 0));
        var inn = Room("Inn", new Vector3(2048, 256, 0));
        var shop = Room("Shop", new Vector3(-512, 2048, 0));
        var innChair = s.L(m.Place(inn, s.F.Chair(), new Vector3(448, 470, 0), MathF.PI), "inn chair");
        var shopChair = s.L(m.Place(shop, s.F.Chair(), new Vector3(448, 470, 0), MathF.PI), "shop chair");
        var (barmaid, bp) = s.F.Npc("Barmaid", innChair); s.L(m.Actor(home, barmaid, new Vector3(256, 256, 0)), "barmaid"); s.L(bp[0], "barmaid task");
        var (clerk, cp) = s.F.Npc("Clerk", shopChair); s.L(m.Actor(home, clerk, new Vector3(256, 128, 0)), "clerk"); s.L(cp[0], "clerk task");
        s.Focus(innChair, shopChair);
        return (s, home, inn, shop, innChair, shopChair);
    }

    /// <summary>A plugin that sets one small crate in a room, away from every way (a geometric no-op that changes the cell).</summary>
    public static FixturePlugin Crate(Scene s, FixtureRoom room, string name, float x = 100)
    {
        var p = s.F.Plugin(name);
        s.L(p.Solid(room, new Vector3(x, 450, 0), new Vector3(32, 32, 32)), name.ToLowerInvariant() + " crate");
        return p;
    }
}

public class AccessS2ReuseTests
{
    [Fact]
    public void A_saved_room_uses_the_same_action_and_does_not_reuse_a_different_or_contradictory_entry()
    {
        using var store = new AccessSavedRunTests.StoreDir();
        string cell = "";
        AccessSavedRunTests.Ran Read(bool field)
        {
            using var s = new Scene("S2entry");
            var m = s.F.Master; var room = s.L(s.F.Room("Hall"));
            cell = room.Cell.ToString();
            m.Floor(room, 0, 0, 512, 384);
            m.Navmesh(room, NavShape.Grid(0, 0, 512, 384, 0, 64));
            var key = s.F.ChairWithRecordMarkers("Bench", [new FixtureEntry(new Vector3(0, 0, 34), 0, "Sleep", "Left, Right")],
                [new FixtureRecordMarker(true, Furniture.AnimationType.Sit, 0, Furniture.Entry.Right, Field: field)]);
            var bench = s.L(m.Place(room, key, new Vector3(296, 200, 0), MathF.PI), "bench");
            s.Focus(bench);
            s.L(m.Actor(room, s.F.Npc("Guest", bench).Npc, new Vector3(72, 72, 0)), "guest");
            var rug = s.F.Plugin("Rug");
            s.L(rug.Solid(room, new Vector3(440, 40, 0), new Vector3(16, 16, 16)), "crate");
            FixturePlugin[] order = [m, rug];
            return AccessSavedRunTests.Go(s, s.Input(Cal.Test, order), order, store,
                i => AccessRunParts.Of(i, AccessCalibrationTests.TestPath("test-measured.json"), "engine", "reader"), _ => null);
        }

        void Check(AccessSavedRunTests.Ran run, bool reused, bool field)
        {
            Assert.Equal(reused, run.Of(cell).Reused);
            Assert.Equal(run.Fresh, AccessSavedRun.Answers(run.Result));
            var u = Assert.Single(run.Result.Uses, u => u.Use.OriginOrPackage is not null);
            Assert.Equal(field ? AccessActions.Use : AccessActions.Lay, u.Use.Action);
            var entry = Assert.Single(u.Furniture!.Markers);
            Assert.Equal(field ? AccessEntrySides.None : (AccessEntrySides?)null, entry.Record);
            Assert.Equal(field ? AccessEntrySides.None : AccessEntrySides.Left, entry.Allowed);
        }

        Check(Read(false), false, false);
        Check(Read(false), true, false);
        // Save a well-formed room under its own key. The entry alone contradicts the record's disabled sides.
        var path = Assert.Single(Directory.GetFiles(AccessSavedResults.FolderOf(store, cell), "*.json"));
        var body = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!["body"]!.GetValue<string>();
        var parts = System.Text.Json.Nodes.JsonNode.Parse(body)!["parts"]!.AsObject().ToDictionary(p => p.Key, p => p.Value!.GetValue<string>());
        var saved = Assert.IsType<AccessSavedRoom>(AccessSavedResults.Find(store, cell, "Hall", new AccessSavedKey(parts)).Hit);
        var cached = AccessJson.Read<AccessSavedRun.RoomAnswers>(saved.Result);
        var bad = cached with { Uses = cached.Uses.Select(u => u.Furniture is { } f
            ? u with { Furniture = f with { Markers = [f.Markers[0] with { Allowed = AccessEntrySides.Right }] } } : u).ToList() };
        AccessSavedResults.Save(store, saved with { Result = AccessJson.Write(bad) });
        var repaired = Read(false);
        Check(repaired, false, false);
        Assert.Contains("furniture entry", repaired.Of(cell).Why);
        Check(Read(false), true, false);
        Check(Read(true), false, true);
        Check(Read(true), true, true);
        Check(Read(false), true, false);
    }

    /// <summary>One run over the saved results in <paramref name="store"/>, its key and the ways to its named uses made as the
    /// probe makes them; the answers are a fresh run's whatever was reused.</summary>
    internal static AccessSavedRunTests.Ran Run(Scene s, IReadOnlyList<FixturePlugin> order, string store, Func<AccessCheckInput, AccessCheckInput>? edit = null,
                                       string testFile = "test-measured.json", Action<AccessCheckInput>? judged = null)
    {
        var input = s.Input(Cal.Test, order, testFile: testFile);
        var run = AccessSavedRunTests.Go(s, edit?.Invoke(input) ?? input, order, store,
            i => AccessRunParts.Of(i, AccessCalibrationTests.TestPath(testFile), "engine-1", "reader-1"),
            source =>
            {
                var (prev, comb) = source.Pair();
                var rooms = AccessEvaluatedRooms.Of(new AccessArmDifferences(prev.Side(AccessArms.WithoutSelection), comb.Side(AccessArms.Combined)), AccessLimits.Default.DoorFollowDepth);
                return rooms.Ways;
            }, inputs: judged);
        Assert.Equal(run.Fresh, AccessSavedRun.Answers(run.Result));
        return run;
    }

    /// <summary>The town with one selected plugin that sets a crate in Home and one that sets a crate in the Inn, and one run over
    /// <paramref name="store"/>. Two towns of the same crates have the same records, so a later town is the earlier one edited.</summary>
    static T InTown<T>(string store, float homeCrate, float innCrate, Func<Scene, FixtureRoom, FixtureRoom, FixtureRoom, AccessSavedRunTests.Ran, T> then)
    {
        var (s, home, inn, shop, _, _) = Town.Build("S2t");
        using var _s = s;
        var innEdit = Town.Crate(s, inn, "InnEdit", innCrate);
        var homeEdit = Town.Crate(s, home, "HomeEdit", homeCrate);
        return then(s, home, inn, shop, Run(s, [s.F.Master, innEdit, homeEdit], store));
    }

    static string Inputs(FixtureRoom room) => new AccessKeyPart(AccessKeyPart.Inputs, AccessArms.Combined, room.Cell.ToString()).Name;

    // why a room is judged again, in the words of AccessReuseReason
    const string OwnChanged = "what the mods place in this room changed", ScanChanged = "the rooms included in the scan or their contents changed",
                 LimitsChanged = "the check's measured limits changed", SettingsChanged = "the check's settings changed", FileChanged = "the contents of the model file";
    static void ChangedIn(FixtureRoom room, string? why) { Assert.Contains("what the mods place changed in ", why); Assert.Contains(room.Cell.ToString(), why); }

    static AccessUseResult Barmaids(Scene s, AccessCheckResult r) =>
        Assert.Single(r.Uses, u => s.Sub(u.Use.Target) == "inn chair" && u.Use.ActorOrClass != AccessActors.NpcsInRoom && s.Sub(u.Use.ActorOrClass) == "barmaid");

    [Fact]
    public void Case13_home_stays_a_dependency_of_the_barmaids_use_at_the_inn_when_the_inn_is_edited_too()
    {
        using var store = new AccessSavedRunTests.StoreDir();
        InTown(store, 100, 100, (_, home, inn, shop, _) =>
        {
            var parts = AccessSavedResults.LatestParts(store, inn.Cell.ToString())!;
            Assert.Contains(Inputs(inn), parts); Assert.Contains(Inputs(home), parts); Assert.DoesNotContain(Inputs(shop), parts);
            var clerks = AccessSavedResults.LatestParts(store, shop.Cell.ToString())!;
            Assert.Contains(Inputs(shop), clerks); Assert.Contains(Inputs(home), clerks); Assert.DoesNotContain(Inputs(inn), clerks);
            return 0;
        });
    }

    [Fact]
    public void Case14_a_home_only_edit_refuses_reuse_of_the_inns_answer_while_the_inns_own_edit_persists()
    {
        using var store = new AccessSavedRunTests.StoreDir();
        InTown(store, 100, 100, (_, _, _, _, _) => 0);
        InTown(store, 100, 100, (_, _, _, _, same) => { Assert.All(same.Rooms, r => Assert.True(r.Reused, $"{r.Place} was judged again with nothing changed: {r.Why}")); return 0; });
        InTown(store, 140, 100, (s, home, inn, _, run) =>
        {
            var at = run.Of(inn.Cell.ToString());
            Assert.False(at.Reused, "the inn's answer was reused after an edit of the barmaid's home");
            ChangedIn(home, at.Why); Assert.DoesNotContain(OwnChanged, at.Why);
            // the use the refusal concerns is in the result, judged in this run
            Assert.Equal(inn.Cell.ToString(), Barmaids(s, run.Result).Cell);
            return 0;
        });
    }

    [Fact]
    public void Case15_two_unrelated_outdoor_doors_lend_each_other_no_route()
    {
        // Only the Inn's crate moves. The barmaid's walk to the Inn and the clerk's walk to the Shop both leave Home by the same
        // door; neither borrows the other's way in, so the Shop's own dependencies do not name the Inn. The clerk goes outdoors,
        // where any door leads on, so the Shop's key rests on every room of the scan too: it is judged again for that alone, and
        // its answers are the same (Run asserts it).
        using var store = new AccessSavedRunTests.StoreDir();
        InTown(store, 100, 100, (_, _, _, _, _) => 0);
        InTown(store, 100, 140, (_, home, inn, shop, run) =>
        {
            Assert.False(run.Of(inn.Cell.ToString()).Reused);
            Assert.Contains(OwnChanged, run.Of(inn.Cell.ToString()).Why); Assert.DoesNotContain(home.Cell.ToString(), run.Of(inn.Cell.ToString()).Why);
            Assert.DoesNotContain(Inputs(inn), AccessSavedResults.LatestParts(store, shop.Cell.ToString())!);
            var at = run.Of(shop.Cell.ToString());
            Assert.False(at.Reused); Assert.Contains(ScanChanged, at.Why); Assert.DoesNotContain(inn.Cell.ToString(), at.Why);
            Assert.True(run.Of(home.Cell.ToString()).Reused, $"home was judged again: {run.Of(home.Cell.ToString()).Why}");
            return 0;
        });
    }

    [Fact]
    public void Case16_a_walk_through_the_outside_that_cannot_be_followed_keeps_its_dependency_and_withholds_the_result()
    {
        // The reason is plan 13.23 (1)'s: a way that goes on outdoors, where no leg is followed, is open for that leg. (The case first
        // expected OriginNotFollowed, which that section replaced; the barmaid's own place is read here.)
        using var store = new AccessSavedRunTests.StoreDir();
        string Withheld(Scene s, AccessSavedRunTests.Ran run)
        {
            var use = Barmaids(s, run.Result);
            Assert.Equal(AccessOutcomeKind.NotAssessed, use.Outcome.Kind);
            return $"{use.Outcome.Reason!.Code}";
        }
        Assert.Equal("OutdoorLegUnmeasured", InTown(store, 100, 100, (s, _, _, _, run) => Withheld(s, run)));
        // read back from the saved result it keeps its reason, and the edit of Home it depends on refuses it
        InTown(store, 100, 100, (s, _, inn, _, run) => { Assert.True(run.Of(inn.Cell.ToString()).Reused); Assert.Equal("OutdoorLegUnmeasured", Withheld(s, run)); return 0; });
        InTown(store, 140, 100, (s, home, inn, _, run) =>
        {
            Assert.False(run.Of(inn.Cell.ToString()).Reused); ChangedIn(home, run.Of(inn.Cell.ToString()).Why);
            Assert.Equal("OutdoorLegUnmeasured", Withheld(s, run));
            return 0;
        });
    }

    [Theory]
    [InlineData("none", "")]
    [InlineData(nameof(AccessReuseInputKind.UnitAccessContent), FileChanged)]
    [InlineData(nameof(AccessReuseInputKind.RecordToken), OwnChanged)]
    [InlineData(nameof(AccessReuseInputKind.UseInput), OwnChanged)]
    [InlineData(nameof(AccessReuseInputKind.Calibration), LimitsChanged)]
    [InlineData(nameof(AccessReuseInputKind.ModelVersion), SettingsChanged)]
    [InlineData(nameof(AccessReuseInputKind.MovementSetup), SettingsChanged)]
    public void Case17_each_kind_of_single_edit_of_the_reuse_key_refuses_the_saved_answer(string edit, string named)
    {
        // The hall with its chair, a guest with a task on it, and the master's crate (a static of its own model) at (200, 100).
        // Base, selected in both runs, sets a stool far from every way. The second run makes exactly one edit: Base's own file
        // changes the crate's collision; Nudge (not selected) moves the crate 8 u; Visitor (not selected) places another actor in
        // the hall (a new start); or the calibration, the model version or the movement setup differs.
        var s = new Scene("S2c17" + edit[..Math.Min(4, edit.Length)]);
        using var _s = s;
        using var store = new AccessSavedRunTests.StoreDir();
        var hall = s.BuildHall();
        var m = s.F.Master;
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        var (guest, gp) = s.F.Npc("Guest", chair); s.L(m.Actor(hall, guest, new Vector3(256, 256, 0)), "guest"); s.L(gp[0], "guest task");
        var crateMesh = new FixtureMesh([new FixtureBox(new(-16, -16, 0), new(16, 16, 32), AccessFixture.Static)], []);
        var crate = s.L(m.Place(hall, s.F.StaticOf("Crate", crateMesh), new Vector3(200, 100, 0)), "crate");
        var cratePath = s.F.Meshes.Keys.Single(k => k.EndsWith("\\crate.nif", StringComparison.Ordinal));
        var b = s.F.Plugin("Base"); b.Solid(hall, new Vector3(300, 100, 0), new Vector3(32, 32, 32));
        var nudge = s.F.Plugin("Nudge"); nudge.Move(crate, new Vector3(208, 100, 0));
        var (visitor, _) = s.F.Npc("Visitor");
        var visit = s.F.Plugin("Visitor"); visit.Actor(hall, visitor, new Vector3(700, 100, 0));
        s.NotSelected.Add(nudge); s.NotSelected.Add(visit);
        Assert.All(Run(s, [m, b], store).Rooms, r => { Assert.False(r.Reused); Assert.True(r.Complete); });

        if (edit == nameof(AccessReuseInputKind.UnitAccessContent))
            s.ArmMeshes.Add((cratePath, crateMesh with { Collision = [new FixtureBox(new(-16, -16, 0), new(16, 16, 48), AccessFixture.Static)] }, b.FileName));
        var second = Run(s, edit switch
        {
            nameof(AccessReuseInputKind.RecordToken) => [m, b, nudge],
            nameof(AccessReuseInputKind.UseInput) => [m, b, visit],
            _ => [m, b],
        }, store, input => edit switch
        {
            nameof(AccessReuseInputKind.ModelVersion) => input with { ModelVersion = AccessConfigurationIdentity.CurrentModelVersion + "-next" },
            nameof(AccessReuseInputKind.MovementSetup) => input with { Setup = Scene.C1 },
            _ => input,
        }, edit == nameof(AccessReuseInputKind.Calibration) ? "test-measured-step60.json" : "test-measured.json");
        var at = second.Of(hall.Cell.ToString());
        Assert.Equal(edit == "none", at.Reused);
        // the reason names the kind of input that changed and no other
        var kinds = new[] { FileChanged, OwnChanged, "what the mods place changed in", LimitsChanged, SettingsChanged, "the check's list of markers changed",
            "the version of the check changed", ScanChanged, "something else that the check rests on changed" }.Where(k => at.Why?.Contains(k, StringComparison.Ordinal) == true);
        Assert.Equal(named, string.Join(", ", kinds));
        // the affected uses are in the result, whether they were reused or judged again
        Assert.Contains(second.Result.Uses, u => u.Cell == at.Room && u.Use.Target == chair.Key.ToString());
    }

    /// <summary>What the check compares of a navmesh is its stored corners, its links from both sides and the doors its triangles belong to, so a saved room rests on each of them. The same plugin is written twice, the second time with one
    /// thing changed: a corner by less than a hundredth of a unit, the triangle a door belongs to, or a link that only the navmesh beside this one holds.</summary>
    [Theory]
    [InlineData("none")] [InlineData("by 0.004")] [InlineData("door")] [InlineData("incoming")]
    public void A_saved_room_is_judged_again_where_only_a_corner_a_door_or_a_link_into_the_navmesh_changed(string edit)
    {
        using var store = new AccessSavedRunTests.StoreDir();
        (AccessSavedRunTests.Ran Ran, string Hall, string Corners, string Doors, string Incoming) Once(bool changed)
        {
            var s = new Scene("S2nv"); using var _s = s;
            var hall = s.BuildHall(); var m = s.F.Master;
            var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
            var (guest, gp) = s.F.Npc("Guest", chair); s.L(m.Actor(hall, guest, new Vector3(256, 256, 0)), "guest"); s.L(gp[0], "guest task");
            var b = s.F.Plugin("Base"); b.Solid(hall, new Vector3(300, 100, 0), new Vector3(32, 32, 32));
            // a second navmesh north of the hall's, whose one link into it the hall's navmesh does not return
            var shape = s.HallNavWithDoor();
            if (changed && edit == "door") { shape.DoorTriangles.Clear(); shape.DoorAt(new Vector2(32, 320), s.HallDoor!.Key); }
            Vector3 p = new(512, Scene.HallY, 0), q = new(576, Scene.HallY, 0);
            var beside = NavShape.Grid(512, Scene.HallY, 576, Scene.HallY + 64, 0, 64);
            if (!(changed && edit == "incoming")) beside.LinkTo(p, q, hall.Navmesh, shape.TriangleAt(p, q));
            var nav = s.F.Plugin("Nav"); nav.Navmesh(hall, shape); var second = nav.Navmesh(hall, beside, nav.NewKey());
            if (changed && edit == "by 0.004")
            {
                var data = nav.Cell(hall).NavigationMeshes.Single(x => x.FormKey == hall.Navmesh).Data!;
                data.Vertices[0] = new Noggog.P3Float(data.Vertices[0].X + 0.004f, data.Vertices[0].Y, data.Vertices[0].Z);
            }
            s.NotSelected.Add(nav);
            FixturePlugin[] order = [m, nav, b];
            var ran = Run(s, order, store);
            // what the check is given of them, after the links are matched
            var given = AccessRoomsReadingTests.Open(s, order, null).Read is var read ? read.ViewOf(hall.Cell, read.Combined).Navmeshes.ToDictionary(x => x.Geometry.FormKey, x => x.Geometry) : null!;
            return (ran, hall.Cell.ToString(), string.Join(";", given[hall.Navmesh].Vertices.Select(v => $"{v.X:R} {v.Y:R} {v.Z:R}")), string.Join(";", given[hall.Navmesh].DoorTriangles ?? []), string.Join(";", given[second].EdgeLinks ?? []));
        }
        var first = Once(false);
        Assert.False(first.Ran.Of(first.Hall).Reused); Assert.True(first.Ran.Of(first.Hall).Complete);
        var then = Once(true);
        Assert.Equal(edit == "by 0.004", first.Corners != then.Corners);
        Assert.Equal(edit == "door", first.Doors != then.Doors);
        Assert.Equal(edit == "incoming", first.Incoming != then.Incoming);
        Assert.True((edit == "none") == then.Ran.Of(then.Hall).Reused, $"{edit}: reused {then.Ran.Of(then.Hall).Reused}, {then.Ran.Of(then.Hall).Why}");
        if (edit != "none") Assert.Contains(OwnChanged, then.Ran.Of(then.Hall).Why);
    }

    /// <summary>What a sentence says of a door is read from the door's record, so a saved room is judged again where only that a door starts open, its lock or its owner changed.</summary>
    [Theory]
    [InlineData("none")] [InlineData("starts open")] [InlineData("lock")] [InlineData("owner")]
    public void A_saved_room_is_judged_again_where_only_what_a_door_s_record_says_changed(string edit)
    {
        using var store = new AccessSavedRunTests.StoreDir();
        (AccessSavedRunTests.Ran Ran, string Hall) Once(bool changed)
        {
            var s = new Scene("S2dr"); using var _s = s;
            var hall = s.BuildHall(); var m = s.F.Master;
            var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
            var (guest, gp) = s.F.Npc("Guest", chair); s.L(m.Actor(hall, guest, new Vector3(256, 256, 0)), "guest"); s.L(gp[0], "guest task");
            m.DoorOf(hall, s.F.InteriorDoorBase, new Vector3(700, 100, 0), 0, startsOpen: changed && edit == "starts open", level: changed && edit == "lock" ? Mutagen.Bethesda.Skyrim.LockLevel.RequiresKey : null, owner: changed && edit == "owner" ? guest : null);
            var b = s.F.Plugin("Base"); b.Solid(hall, new Vector3(300, 100, 0), new Vector3(32, 32, 32));
            return (Run(s, [m, b], store), hall.Cell.ToString());
        }
        var first = Once(false); Assert.False(first.Ran.Of(first.Hall).Reused);
        var then = Once(true);
        Assert.True((edit == "none") == then.Ran.Of(then.Hall).Reused, $"{edit}: reused {then.Ran.Of(then.Hall).Reused}, {then.Ran.Of(then.Hall).Why}");
    }

    /// <summary>A room saved before the strict body took its full width between two samples (access-model-4), or before an object of no known size
    /// withheld its room (access-model-5), is measured again, and a room saved by this model is not.</summary>
    [Theory]
    [InlineData("access-model-4")] [InlineData("access-model-5")] [InlineData("access-model-7")] [InlineData("access-model-8")] [InlineData("access-model-9")] [InlineData("access-model-10")] [InlineData("access-model-11")] [InlineData("access-model-12")]
    [InlineData("access-model-1")] [InlineData("access-model-13")] [InlineData("access-model-15")] [InlineData("access-model-16")] [InlineData("access-model-17")] [InlineData("access-model-18")] [InlineData("access-model-22")] [InlineData("access-model-23")] [InlineData("access-model-24")] [InlineData("access-model-25")] [InlineData("access-model-26")]   // the first of the other branch and the last of this one before the two were put together
    [InlineData("access-model-33")] [InlineData("access-model-34")] [InlineData("access-model-35")]
    [InlineData("access-model-36")] [InlineData("access-model-37")] [InlineData("access-model-38")]
    [InlineData("access-model-32")] // different door positions could hide why a particular start fell short
    public void A_room_saved_by_the_model_before_the_body_kept_its_width_between_samples_is_judged_afresh(string earlier)
    {
        var s = new Scene("S2old");
        using var _s = s; using var store = new AccessSavedRunTests.StoreDir();
        var hall = s.BuildHall();
        s.Focus(s.Chairs(hall, 1, 960, 960, 440)[0]);
        var b = s.F.Plugin("Base"); b.Solid(hall, new Vector3(300, 100, 0), new Vector3(32, 32, 32));
        Run(s, [s.F.Master, b], store, input => input with { ModelVersion = earlier });
        var again = Run(s, [s.F.Master, b], store).Of(hall.Cell.ToString());
        Assert.False(again.Reused); Assert.Contains(SettingsChanged, again.Why);
        Assert.True(Run(s, [s.F.Master, b], store).Of(hall.Cell.ToString()).Reused);
    }

    /// <summary>A use withheld for an object without a readable model across its only way is withheld for that object in the saved answer too, when
    /// the room is read back and not walked again.</summary>
    [Fact]
    public void An_unread_object_across_the_only_way_is_still_named_when_the_room_is_read_back()
    {
        var s = new Scene("S2veil");
        using var _s = s; using var store = new AccessSavedRunTests.StoreDir();
        var m = s.F.Master; var room = s.L(s.F.Room("Room"));
        m.Floor(room, 0, 0, 512, 256);
        m.Navmesh(room, NavShape.Grid(0, 0, 512, 256, 0, 256));
        var marker = s.L(m.Place(room, s.F.IdleMarker("Idle"), new Vector3(440, 40, 0)), "idle01");
        s.Focus(marker);
        s.L(m.Actor(room, s.F.Npc("Guest").Npc, new Vector3(40, 40, 0)), "guest");
        var p = s.F.Plugin("Veil");
        s.L(p.Place(room, s.F.UnreadStatic("Other", (new Vector3(-8, -8, 0), new Vector3(8, 8, 200))), new Vector3(300, 236, 0)), "other");
        s.L(p.Place(room, s.F.UnreadStatic("Veil", (new Vector3(-1, -128, 0), new Vector3(1, 128, 200))), new Vector3(104, 128, 0)), "veil");
        foreach (bool reused in new[] { false, true })
        {
            var run = Run(s, [m, p], store);
            Assert.Equal(reused, run.Of(room.Cell.ToString()).Reused);
            var u = Assert.Single(run.Result.Uses, u => s.InFocus(u.Use.Target) && u.Use.OriginOrPackage is null);
            Assert.True(u.Outcome is { Kind: AccessOutcomeKind.NotAssessed, Reason: { Code: NotAssessedCode.ShapeUnread } why } && why.Parts["object"].Contains("Veil"),
                $"{(reused ? "read back" : "judged")}: {u.Outcome.Kind} {u.Outcome.Reason?.ToString() ?? "with no reason"}");
        }
    }

    /// <summary>A marker at the top of the only ramp, whose one step passes over the bounds of a mod's object without a readable model (both ends of the step
    /// clear of them). The use is withheld for that object, judged and read back from the saved room alike, and the same in the run the two checks are joined from. With the object
    /// away from the ramp the use is clear.</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void A_use_at_the_top_of_a_ramp_over_unread_bounds_is_withheld_for_that_object_fresh_and_read_back(bool across)
    {
        var s = new Scene(across ? "S2ramp" : "S2rampb");
        using var _s = s; using var store = new AccessSavedRunTests.StoreDir();
        var m = s.F.Master; var room = s.L(s.F.Room("Room"));
        var nav = NavShape.Grid(0, 0, 96, 64, -4).AddGrid(120, 0, 280, 64, 8);
        Vector3 a = new(96, 0, -4), b = new(120, 0, 8), c = new(120, 64, 8), d = new(96, 64, -4);
        nav.Triangles.Add((a, b, c, false)); nav.Triangles.Add((a, c, d, false));
        m.Navmesh(room, nav);
        var marker = s.L(m.Place(room, s.F.IdleMarker("Idle"), new Vector3(216, 40, 8)), "idle01");
        s.Focus(marker);
        s.L(m.Actor(room, s.F.Npc("Guest").Npc, new Vector3(40, 40, -4)), "guest");
        var p = s.F.Plugin("Sill");
        s.L(p.Place(room, s.F.UnreadStatic("Sill", (new Vector3(-2, -64, 0), new Vector3(2, 64, 6))), new Vector3(across ? 134 : 600, 32, 0)), "sill");
        AccessUseResult Of(IEnumerable<AccessUseResult> uses) => Assert.Single(uses, u => s.InFocus(u.Use.Target) && u.Use.OriginOrPackage is null);
        var said = new List<string>();
        foreach (bool reused in new[] { false, true })
        {
            var run = Run(s, [m, p], store);
            Assert.Equal(reused, run.Of(room.Cell.ToString()).Reused);
            var u = Of(run.Result.Uses);
            if (across) Assert.True(u.Outcome is { Kind: AccessOutcomeKind.NotAssessed, Reason: { Code: NotAssessedCode.ShapeUnread } why } && why.Parts["object"].Contains("Sill"), u.Outcome.ToString());
            else Assert.True(u.Outcome.Kind == AccessOutcomeKind.Accessible, u.Outcome.ToString());
            said.Add(AccessJson.Write(u.Outcome));
        }
        Assert.Equal(said[0], said[1]);
        var joined = s.Run(Half.Npc, Cal.Test, [m, p]);
        var own = Of(joined.Npc.Uses);
        Assert.Equal(said[0], AccessJson.Write(own.Outcome));
        // the join counts the use under its reason; the words are the use's own
        Assert.Equal(across, joined.Join.Totals.NotAssessed.ContainsKey(NotAssessedCode.ShapeUnread));
    }
}
