using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

// Stage S1's order walk, scene reader, baselines, populations and cell rule on fixture plugins written to disk and read back
// through Mutagen (the same path the probe reads a load order by). Walls are axis-aligned or placed through the engine's own
// rotation (FixturePlugin.Wall); no case depends on the acceptance cases' scenes.
public class AccessOrderReadTests
{
    sealed class Opened : IDisposable
    {
        public readonly FixtureOrder Order; public readonly List<ISkyrimModGetter> Mods = new(); public readonly AccessOrderRead Read;
        public Opened(AccessFixture f, params FixturePlugin[] order)
        {
            Order = f.Write();
            foreach (var p in order) Mods.Add(SkyrimMod.CreateFromBinaryOverlay(Order.Paths[p.Key], AccessFixture.Rel));
            Read = AccessOrderRead.Walk(Mods, order.Select(p => p.FileName).ToList());
        }
        public void Dispose() { foreach (var m in Mods) (m as IDisposable)?.Dispose(); Order.Dispose(); }
    }

    static AccessShapeSource Shapes(AccessFixture f) => path =>
    {
        if (f.Lookup(path) is not { } m) return new AccessShapeRead(path, null, null, null, "no file of this path is in the load order");
        var facts = new AccessMeshFacts(m.Collision.Select(b => new AccessBox(b.Min, b.Max, b.Layer)).ToList(),
                                        m.Triangles.Select(t => new AccessTriangle(t.A, t.B, t.C, t.Layer)).ToList(),
                                        m.Entries.Select(e => new FurnitureEntry(e.Offset, e.Heading, e.Animation, e.EntryPoints)).ToList(), m.Complete, m.Provider);
        return new AccessShapeRead(path, m.Provider, AccessSceneBuilder.FactsSha256(facts), facts, null);
    };

    static AccessScene Scene(Opened o, AccessFixture f, AccessOrderRead.View v) =>
        AccessSceneBuilder.Build(v.Cell, v.Set.Name, o.Read.SceneInputs(v), v.Navmeshes, v.BorderMismatch, Shapes(f),
                                 new AccessSceneBuilder.Options(CollisionLayers.IsActorSolid, CollisionLayerTable.Of(o.Mods), null));

    // ---- the scene reader ------------------------------------------------------------------------------------------------

    [Fact]
    public void A_missing_entry_field_and_a_field_naming_no_side_stay_distinct_through_the_saved_read()
    {
        var f = new AccessFixture("En");
        var room = f.Room("Hall");
        var marker = new FixtureRecordMarker(true, Furniture.AnimationType.Sit, 0, Furniture.Entry.Right);
        var point = new FixtureEntry(new Vector3(-20, 0, 34), 0, "Sleep", "Left, Right");
        var key = f.ChairWithRecordMarkers("Bench", [point], [marker with { Field = false }]);
        var second = f.ChairWithRecordMarkers("Stool", [point], [marker]);
        f.Master.Place(room, key, new Vector3(128, 128, 0));
        f.Master.Place(room, second, new Vector3(256, 128, 0));
        using var order = f.Write();
        using var mod = SkyrimMod.CreateFromBinaryOverlay(order.Paths[f.Master.Key], AccessFixture.Rel);
        var fresh = AccessOrderRead.Extract(mod, f.Master.FileName, null);
        var basis = Assert.Single(fresh.Bases, b => b.Key == key);
        var missing = Assert.Single(basis.Markers, m => m.Index == 0);
        var other = Assert.Single(fresh.Bases, b => b.Key == second);
        var zero = Assert.Single(other.Markers, m => m.Index == 0);
        Assert.Null(missing.Sides);
        Assert.Equal(AccessEntrySides.None, zero.Sides);
        Assert.Equal((true, AccessEntrySides.Right), (missing.Enabled, missing.Disabled));

        // With everything else held fixed, the field's absence changes the comparison of the two records.
        Assert.NotEqual(AccessArmCompare.BaseToken(basis), AccessArmCompare.BaseToken(basis with
        {
            Markers = [missing with { Sides = AccessEntrySides.None }, .. basis.Markers.Skip(1)]
        }));

        using var bytes = new MemoryStream();
        using (var writer = new BinaryWriter(bytes, System.Text.Encoding.UTF8, leaveOpen: true)) AccessOrderRead.WriteExtract(writer, fresh);
        bytes.Position = 0;
        using var reader = new BinaryReader(bytes);
        var loaded = AccessOrderRead.ReadExtract(reader, null, _ => throw new InvalidOperationException(), () => fresh.Cells.Select(c => c.Cp).ToList());
        var saved = Assert.Single(loaded.Bases, b => b.Key == key);
        Assert.Equal(basis.Markers.ToArray(), saved.Markers.ToArray());
        Assert.Equal(other.Markers.ToArray(), Assert.Single(loaded.Bases, b => b.Key == second).Markers.ToArray());
        Assert.Equal(AccessArmCompare.BaseToken(basis), AccessArmCompare.BaseToken(saved));
        var read = AccessOrderRead.Walk([mod], [f.Master.FileName]);
        var units = AccessOrderRead.Units(read.ViewOf(room.Cell, read.Combined));
        Assert.Equal(AccessArmCompare.BaseToken(saved), units[(AccessUnitKind.BaseRecord, key.ToString())]);
    }

    static string FurnitureAction(AccessFurnitureMarkerRecord[] record, params FurnitureEntry[] positions)
    {
        var basis = new AccessBaseRecord(FormKey.Null, "Furniture", null, "Any.nif", false, record, null, "Room.esp");
        var model = new AccessMeshFacts([], [], positions, true, "Room");
        return AccessActions.For(AccessTargetKind.Furniture, AccessSeatRead.Of(basis, model).FirstAnimation);
    }

    [Fact]
    public void Furniture_whose_record_states_no_marker_is_lain_on_where_its_model_says_sleep()
    {
        var point = new FurnitureEntry(new Vector3(3, 11, 32), 0, "Sleep", "Left");
        Assert.Equal(AccessActions.Lay, FurnitureAction([], point));
        Assert.Equal(AccessActions.Sit, FurnitureAction([], point with { AnimationType = "Sit" }));
    }

    [Fact]
    public void A_switched_off_first_marker_leaves_the_action_to_the_next_one_only_the_model_has()
    {
        var first = new AccessFurnitureMarkerRecord(0, false, "Sit", AccessEntrySides.Front, AccessEntrySides.None);
        var seat = new FurnitureEntry(new Vector3(-28, 0, 34), 0, "Sit", "Front");
        var bed = new FurnitureEntry(new Vector3(28, 0, 34), MathF.PI, "Sleep", "Left");
        Assert.Equal(AccessActions.Lay, FurnitureAction([first], seat, bed));
        Assert.Equal(AccessActions.Sit, FurnitureAction([first with { Enabled = true }], seat, bed));
    }

    [Fact]
    public void A_marker_only_the_record_has_names_no_action_before_one_that_can_be_used()
    {
        var absent = new AccessFurnitureMarkerRecord(1, true, "Sit", AccessEntrySides.Front, AccessEntrySides.None);
        var bed = new FurnitureEntry(new Vector3(0, 20, 33), MathF.PI, "Sleep", "Left");
        Assert.Equal(AccessActions.Lay, FurnitureAction([absent], bed));
        Assert.Equal(AccessActions.Sit, FurnitureAction([absent with { Index = 0 }], bed));
    }

    [Fact]
    public void The_scene_reader_holds_what_one_fixture_cell_places()
    {
        var f = new AccessFixture("Sr");
        var room = f.Room("Hall"); var m = f.Master;
        m.Navmesh(room, NavShape.Grid(0, 0, 512, 512, 0));
        var floor = m.Floor(room, 0, 0, 512, 512);
        var wall = m.Wall(room, new Vector2(0, 512), new Vector2(512, 512));                       // axis-aligned, along y 512
        var chairBase = f.ChairWithRecordMarkers("Chair",
            [new FixtureEntry(new Vector3(0, -2, 34), 0, "Sit", "Front, Right, Left")],
            [new FixtureRecordMarker(true, Furniture.AnimationType.Sit, Furniture.Entry.Front | Furniture.Entry.Right | Furniture.Entry.Left,
                                     Furniture.Entry.Right | Furniture.Entry.Left)]);
        var chair = m.Place(room, chairBase, new Vector3(256, 256, 0), MathF.PI);
        var key = f.KeyBase();
        var door = m.LockedDoor(room, f.InteriorDoorBase, new Vector3(100, 500, 0), 0, LockLevel.RequiresKey, key);
        var idle = m.Place(room, f.IdleMarker(), new Vector3(300, 100, 0), 1.5f);
        var marker = m.Marker(room, f.CollisionMarker, new Vector3(400, 300, 64), new Vector3(64, 64, 128));
        var unread = m.Place(room, f.UnreadStatic("Broken", (new Vector3(-10, -10, 0), new Vector3(10, 10, 50))), new Vector3(50, 50, 0));
        var gone = m.Place(room, f.ChestBase, new Vector3(450, 450, 0));
        var off = f.Plugin("Off");
        off.Disable(gone);
        var (npc, _) = f.Npc("Guest");
        var actor = m.Actor(room, npc, new Vector3(200, 200, 0));
        using var o = new Opened(f, m, off);
        var s = Scene(o, f, o.Read.ViewOf(room.Cell, o.Read.Combined));

        // present references only; the disabled chest is not in the scene
        Assert.DoesNotContain(s.Refs, r => r.Key == gone.Key);
        Assert.Contains(s.Refs, r => r.Key == wall.Key && r.Role == AccessRefRole.Solid && r.Shape == AccessShapeState.Read && r.Layers.SequenceEqual(["SKYL_STATIC"]));
        // the wall's collision in world space (a 16 u slab, faces at y 504 and 520): a body of radius 6 at y 500 meets its face,
        // one at y 490 does not, and a line through it is stopped by it
        var wallIdx = s.Refs.Single(r => r.Key == wall.Key).Index;
        Assert.Contains(s.Collision.Column(256, 500, 6, 10, 100), h => h.Owner == wallIdx);
        Assert.DoesNotContain(s.Collision.Column(256, 490, 6, 10, 100), h => h.Owner == wallIdx);
        Assert.Contains(s.Collision.Segment(new Vector3(256, 480, 50), new Vector3(256, 540, 50)), h => h.Owner == wallIdx);
        // the floor slab is a floor at z 0
        Assert.Equal(0, s.Floors.FloorAt(150, 350, 0), 0.01f);
        Assert.Equal(floor.Key, s.Floors.Supplier(150, 350, 0));
        // the navmesh view
        Assert.Single(s.Navmeshes); Assert.Empty(s.NavmeshBorderMismatch);
        // the seat: the record allows only the front; one entry, turned with the reference (yaw pi: the front faces south)
        var seat = Assert.Single(s.Seats);
        var e = Assert.Single(seat.Entries);
        Assert.Equal(AccessEntrySides.Front, e.Allowed); Assert.Equal("record", e.SidesFrom);
        Assert.Equal(256, e.Point.X, 0.1f); Assert.Equal(258, e.Point.Y, 0.1f); Assert.Equal(34, e.Point.Z, 0.1f);
        Assert.Equal(MathF.PI, e.Heading, 1e-4f); Assert.True(e.HeadingAssumed);
        // the locked door: the lock record as stored
        var d = Assert.Single(s.Doors);
        Assert.Equal(door.Key, s.Refs[d.Ref].Key);
        Assert.Equal(new AccessLockRecord(255, key, false), d.Lock);
        Assert.Equal(1.5f, Assert.Single(s.Idles).Heading, 1e-5f);
        Assert.Equal(actor.Key, s.Refs[Assert.Single(s.Actors).Ref].Key);
        // the box marker with no marker table: kept, not settled, with the table's reason
        var bm = Assert.Single(s.Markers);
        Assert.False(bm.Settled); Assert.Equal("refused", bm.Status); Assert.Equal(marker.Key, s.Refs[bm.Ref].Key);
        // the unread static: listed with why and its record's bounds
        var u = Assert.Single(s.Unread);
        Assert.Equal(unread.Key, s.Refs[u.Ref].Key);
        Assert.NotNull(u.KnownBounds);
        // every shape read names its file, provider and content hash (the configuration identity's inputs)
        Assert.All(s.ShapesRead, x => { Assert.False(string.IsNullOrEmpty(x.Path)); Assert.Matches("^[0-9a-f]{64}$", x.Sha256!); });
        Assert.Contains(s.ShapesRead, x => x.Path.EndsWith("chair.nif", StringComparison.OrdinalIgnoreCase));
        _ = chair; _ = idle;
    }

    [Fact]
    public void A_left_out_field_uses_the_model_at_that_number_and_still_applies_the_records_mask()
    {
        var f = new AccessFixture("Ec");
        var room = f.Room("Hall"); var m = f.Master;
        var marker = new FixtureRecordMarker(true, Furniture.AnimationType.Sit, 0, Furniture.Entry.Right, Field: false);
        var point = new FixtureEntry(new Vector3(-20, 0, 34), 0, "Sleep", "Left, Right");
        var key = f.ChairWithRecordMarkers("Bench", [point, point with { Heading = MathF.PI }],
            [marker with { Field = true }, marker]);
        m.Place(room, key, new Vector3(128, 128, 0), MathF.PI);
        using var o = new Opened(f, m);
        var seat = Assert.Single(Scene(o, f, o.Read.ViewOf(room.Cell, o.Read.Combined)).Seats);
        var entry = Assert.Single(seat.Entries);
        Assert.Equal((1, "Sleep", "model", AccessEntrySides.Left), (entry.Index, entry.Animation, entry.SidesFrom, entry.Allowed));
        Assert.Equal(148, entry.Point.X, 0.01f);
        Assert.Equal(2 * MathF.PI, entry.Heading, 0.0001f);
        Assert.Equal([0], seat.DisabledMarkers);
        Assert.Null(seat.Markers[1].Record);
        Assert.Equal(AccessEntrySides.None, seat.Markers[0].Record);
    }

    [Fact]
    public void An_earlier_empty_field_is_explicit_on_disk_when_the_writer_fills_the_gap_before_a_later_field()
    {
        var f = new AccessFixture("Ed");
        var room = f.Room("Hall"); var m = f.Master;
        var marker = new FixtureRecordMarker(true, Furniture.AnimationType.Sit, 0, Furniture.Entry.Right, Field: false);
        var point = new FixtureEntry(new Vector3(-20, 0, 34), 0, "Sleep", "Left, Right");
        var key = f.ChairWithRecordMarkers("Bench", [point, point with { Heading = MathF.PI }],
            [marker, marker with { Field = true }]);
        m.Place(room, key, new Vector3(128, 128, 0));
        using var o = new Opened(f, m);
        var seat = Assert.Single(Scene(o, f, o.Read.ViewOf(room.Cell, o.Read.Combined)).Seats);
        // FNPR is sequential. Mutagen wrote two fields, both stating zero. There is no gap to infer from the model.
        Assert.Equal(2, seat.Markers.Count);
        Assert.All(seat.Markers, e => Assert.Equal(AccessEntrySides.None, e.Record));
        Assert.Empty(seat.Entries);
    }

    [Fact]
    public void A_mixed_bench_keeps_the_action_at_its_own_position()
    {
        var f = new AccessFixture("Ee");
        var room = f.Room("Hall"); var m = f.Master;
        var point = new FixtureEntry(new Vector3(-20, 0, 34), 0, "Sleep", "Left");
        var key = f.ChairWithRecordMarkers("Bench",
            [point, point with { Offset = new Vector3(20, 0, 34), Heading = MathF.PI }],
            [new FixtureRecordMarker(true, Furniture.AnimationType.Sit, Furniture.Entry.Front)]);
        m.Place(room, key, new Vector3(128, 128, 0));
        using var o = new Opened(f, m);
        var view = o.Read.ViewOf(room.Cell, o.Read.Combined);
        var seat = Assert.Single(Scene(o, f, view).Seats);
        int reads = 0;
        var uses = o.Read.Population(view, o.Read.NamedTargets(), model: file => { reads++; return Shapes(f)(file).Facts; }).Uses;
        var action = Assert.Single(uses, u => u.Use.Kind == AccessCheckKind.NpcAccess).Use.Action;
        Assert.Equal(1, reads);
        Assert.Equal(AccessActions.Sit, action);
        var sit = Assert.Single(seat.ForAction(action).Entries);
        Assert.Equal((0, 108f, 0f, AccessEntrySides.Front), (sit.Index, sit.Point.X, sit.Heading, sit.Allowed));
        var lie = Assert.Single(seat.ForAction(AccessActions.Lay).Entries);
        Assert.Equal((1, 148f, MathF.PI, AccessEntrySides.Left), (lie.Index, lie.Point.X, lie.Heading, lie.Allowed));
        Assert.Equal(("Sit", "Sleep"), (seat.Markers[0].RecordAnimation, seat.Markers[0].ModelAnimation));
    }

    [Fact]
    public void A_marker_the_record_disables_has_no_entry_and_a_marker_without_record_sides_reads_the_model()
    {
        var f = new AccessFixture("Sm");
        var room = f.Room("Hall"); var m = f.Master;
        m.Navmesh(room, NavShape.Grid(0, 0, 256, 256, 0));
        // two NIF markers; the record states only the first, and disables it
        var b = f.ChairWithRecordMarkers("Bench",
            [new FixtureEntry(new Vector3(-20, 0, 34), 0, "Sit", "Front"), new FixtureEntry(new Vector3(20, 0, 34), 0, "Sit", "Front, Left")],
            [new FixtureRecordMarker(false, Furniture.AnimationType.Sit, Furniture.Entry.Front)]);
        m.Place(room, b, new Vector3(128, 128, 0));
        using var o = new Opened(f, m);
        var seat = Assert.Single(Scene(o, f, o.Read.ViewOf(room.Cell, o.Read.Combined)).Seats);
        Assert.Equal([0], seat.DisabledMarkers);
        var e = Assert.Single(seat.Entries);
        Assert.Equal(1, e.Index); Assert.Equal("model", e.SidesFrom); Assert.Equal(AccessEntrySides.Front | AccessEntrySides.Left, e.Allowed);
    }

    // ---- baselines ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void An_ordinary_placers_baseline_is_its_plugin_and_masters_and_the_cell_differs_by_the_other_mods_wall()
    {
        var f = new AccessFixture("Bo");
        var room = f.Room("Hall");
        f.Master.Navmesh(room, NavShape.Grid(0, 0, 512, 512, 0));
        var a = f.Plugin("Chairs"); var b = f.Plugin("Walls");
        var chair = a.Place(room, f.Chair(), new Vector3(256, 256, 0));
        var wall = b.Wall(room, new Vector2(0, 300), new Vector2(512, 300));
        using var o = new Opened(f, f.Master, a, b);
        var r = o.Read;
        var combined = r.ViewOf(room.Cell, r.Combined);
        int placer = r.PlacerOf(combined, chair.Key);
        Assert.Equal(1, placer);
        var set = r.BaselineOf(placer);
        Assert.Equal(new HashSet<int> { 0, 1 }, set.Plugins.ToHashSet());
        var baseline = r.ViewOf(room.Cell, set);
        Assert.Null(baseline.Of(wall.Key));
        var diff = AccessCellRule.Differing(AccessOrderRead.Units(baseline), AccessOrderRead.Units(combined));
        Assert.True(AccessCellRule.Measured(diff));
        Assert.Contains(diff, u => u.Kind == AccessUnitKind.Solid && u.Key == wall.Key.ToString() && u.Baseline is null && u.Combined is not null);
        // the saved origins: the placement from the chair's plugin in both orders
        var named = r.NamedTargets();
        var (uses, _) = r.Population(combined, named);
        var use = uses.First(x => x.Use.Target == chair.Key.ToString());
        var bl = r.Baseline(use, combined, baseline);
        Assert.Contains(bl.Origins, x => x.Thing == "placement" && x.Baseline == a.FileName && x.Combined == a.FileName);
        Assert.True(bl.TargetPresent);
        Assert.False(bl.StartExists);   // no load door and no named actor in the room: no start (structural qualification fails)
    }

    [Fact]
    public void A_base_game_targets_baseline_is_every_base_game_plugin_and_a_mod_that_moves_it_becomes_its_placer()
    {
        var f = new AccessFixture("Bg", masterName: "Skyrim");
        var room = f.Room("Hall");
        f.Master.Navmesh(room, NavShape.Grid(0, 0, 512, 512, 0));
        var chair = f.Master.Place(room, f.Chair(), new Vector3(256, 256, 0));
        var other = f.Master.Place(room, f.Chair("Stool"), new Vector3(100, 100, 0));
        var mod = f.Plugin("Mod");
        mod.Move(other, new Vector3(120, 100, 0));
        using var o = new Opened(f, f.Master, mod);
        var r = o.Read;
        var combined = r.ViewOf(room.Cell, r.Combined);
        var bg = r.BaselineOf(r.PlacerOf(combined, chair.Key));
        Assert.Equal("base game", bg.Name);
        Assert.Equal(new HashSet<int> { 0 }, bg.Plugins.ToHashSet());
        var moved = r.BaselineOf(r.PlacerOf(combined, other.Key));
        Assert.Equal(mod.FileName, moved.Name);
        Assert.Equal(new HashSet<int> { 0, 1 }, moved.Plugins.ToHashSet());
    }

    // Two authors' navmeshes in one baseline view: the links across the records are matched again by border geometry. W's
    // right border (x 100) links into N's triangle 1, whose left border links back.
    static readonly FormKey WK = new(new ModKey("AuthorW", ModType.Plugin), 0x801), NK = new(new ModKey("AuthorN", ModType.Plugin), 0x802);
    static NavmeshGeometry Square(FormKey key, float x0, bool right, FormKey other)
    {
        var v = new List<Vec3> { new(x0, 0, 0), new(x0 + 100, 0, 0), new(x0 + 100, 100, 0), new(x0, 100, 0) };
        var t = right
            ? new List<NavTri> { new(0, 1, 2, 2, -1, 0, 1), new(0, 2, 3, 0, 0, -1, -1) }      // t0 edge 1-2 (x0+100) linked to entry 0
            : new List<NavTri> { new(0, 1, 2, 0, -1, -1, 1), new(0, 2, 3, 4, 0, -1, 0) };     // t1 edge 2-0 (x0) linked to entry 0
        return new NavmeshGeometry(key, v, t, new Vec3(x0, 0, 0), new Vec3(x0 + 100, 100, 0), [new NavEdgeLink(other, (short)(right ? 1 : 0))]);
    }

    [Fact]
    public void Two_authors_navmeshes_with_matching_borders_are_linked_again_and_a_mismatch_is_named()
    {
        var w = new AccessViewNavmesh(Square(WK, 0, right: true, NK), "AuthorW.esp");
        var n = new AccessViewNavmesh(Square(NK, 100, right: false, WK), "AuthorN.esp");
        var (navs, why) = AccessOrderRead.MatchLinks([w, n], "baseline");
        Assert.Empty(why);
        Assert.Equal(2, navs.Count);
        Assert.Equal(new NavEdgeLink(NK, 1), navs[0].Geometry.EdgeLinks![0]);
        Assert.Equal(new NavEdgeLink(WK, 0), navs[1].Geometry.EdgeLinks![0]);

        // N's author moved its square 60 u east: W's border edge has nothing along it
        var shifted = new AccessViewNavmesh(Square(NK, 160, right: false, WK), "AuthorN.esp");
        var (_, mismatch) = AccessOrderRead.MatchLinks([w, shifted], "baseline");
        Assert.NotEmpty(mismatch);
    }

    // ---- populations ---------------------------------------------------------------------------------------------------

    [Fact]
    public void Populations_carry_their_reasons_and_evidence_classes_and_exclusions_theirs()
    {
        var f = new AccessFixture("Po");
        var room = f.Room("Hall"); var empty = f.Room("Empty"); var m = f.Master;
        m.Navmesh(room, NavShape.Grid(0, 0, 512, 512, 0));
        m.Navmesh(empty, NavShape.Grid(0, 0, 256, 256, 0));
        var free = m.Place(room, f.Chair(), new Vector3(100, 100, 0));
        var named = m.Place(room, f.Chair("Throne"), new Vector3(300, 300, 0));
        var off = m.Place(room, f.Chair("Off"), new Vector3(400, 100, 0));
        var dis = f.Plugin("Disabler");
        var never = m.PlaceDisabled(room, f.Chair("Never"), new Vector3(400, 400, 0));
        var xm = m.Place(room, f.EditorMarkerStatic(), new Vector3(50, 400, 0));
        var chest = m.Place(room, f.ChestBase, new Vector3(450, 450, 0));
        var idle = m.Place(room, f.IdleMarker(), new Vector3(200, 450, 0));
        var lonely = m.Place(empty, f.Chair("Lonely"), new Vector3(128, 128, 0));
        var (npc, packs) = f.Npc("Jarl", named);
        var actor = m.Actor(room, npc, new Vector3(250, 250, 0));
        dis.Disable(off);
        using var o = new Opened(f, m, dis);
        var r = o.Read; var nt = r.NamedTargets();
        var (uses, outs) = r.Population(r.ViewOf(room.Cell, r.Combined), nt);

        AccessCandidateUse One(FixtureRef t, AccessCheckKind k, string actorOrClass) =>
            Assert.Single(uses, u => u.Use.Target == t.Key.ToString() && u.Use.Kind == k && u.Use.ActorOrClass == actorOrClass);
        Assert.Equal(AccessEvidenceClass.FurnitureInCellWithActors, One(free, AccessCheckKind.NpcAccess, AccessActors.NpcsInRoom).Evidence);
        Assert.Equal(AccessActions.Sit, One(free, AccessCheckKind.PlayerAccess, AccessActors.Player).Use.Action);
        var byJarl = One(named, AccessCheckKind.NpcAccess, actor.Key.ToString());
        Assert.Equal(AccessEvidenceClass.NamedByPackageOrAlias, byJarl.Evidence);
        Assert.Equal(packs[0].ToString(), byJarl.Use.OriginOrPackage);
        Assert.Equal("PoJarlUse0", byJarl.OriginName);
        Assert.Equal(room.Cell.ToString(), byJarl.ActorPlace);
        Assert.Equal(AccessEvidenceClass.NamedByPackageOrAlias, One(named, AccessCheckKind.NpcAccess, AccessActors.NpcsInRoom).Evidence);
        Assert.Equal(AccessActions.Open, One(chest, AccessCheckKind.PlayerAccess, AccessActors.Player).Use.Action);
        Assert.Equal(AccessActions.Idle, One(idle, AccessCheckKind.NpcAccess, AccessActors.NpcsInRoom).Use.Action);
        Assert.All(uses, u => Assert.False(string.IsNullOrWhiteSpace(u.Inclusion)));

        Assert.Contains(outs, x => x.Target == off.Key.ToString() && x.Reason == AccessExclusionReason.StateChangedByMod && x.Detail == "state changed by PoDisabler.esp");
        Assert.Contains(outs, x => x.Target == never.Key.ToString() && x.Reason == AccessExclusionReason.NotThereAtLoad);
        Assert.Contains(outs, x => x.Target == xm.Key.ToString() && x.Reason == AccessExclusionReason.EditorMarker);
        Assert.DoesNotContain(uses, u => u.Use.Target == off.Key.ToString() || u.Use.Target == xm.Key.ToString());

        var (inEmpty, _) = r.Population(r.ViewOf(empty.Cell, r.Combined), nt);
        Assert.Equal(AccessEvidenceClass.FurnitureNpcsCouldUse, Assert.Single(inEmpty, u => u.Use.Kind == AccessCheckKind.NpcAccess && u.Use.Target == lonely.Key.ToString()).Evidence);
    }

    [Fact]
    public void One_package_an_NPC_has_by_two_names_is_one_use_that_keeps_both_names()
    {
        // A package the NPC carries itself and through a quest alias is one walk; another package to the same chair is another use.
        var f = new AccessFixture("Pt");
        var room = f.Room("Hall"); var m = f.Master;
        m.Navmesh(room, NavShape.Grid(0, 0, 512, 512, 0));
        var chair = m.Place(room, f.Chair("Throne"), new Vector3(300, 300, 0));
        var (npc, packs) = f.Npc("Jarl", chair, chair);
        var actor = m.Actor(room, npc, new Vector3(250, 250, 0));
        using var o = new Opened(f, m);
        var r = o.Read;
        var names = r.NamedTargets().ToDictionary(x => x.Key, x => x.Value.ToList());
        names[chair.Key].Add((actor.Key, "Court alias Jarl PtJarlUse0", room.Cell, true, packs[0]));
        var named = r.Population(r.ViewOf(room.Cell, r.Combined), names).Uses.Where(u => u.Use.Kind == AccessCheckKind.NpcAccess && u.Use.ActorOrClass == actor.Key.ToString()).ToList();
        Assert.Equal(new[] { packs[0].ToString(), packs[1].ToString() }.Order(StringComparer.Ordinal), named.Select(u => u.Use.OriginOrPackage).Order(StringComparer.Ordinal));
        var both = named.Single(u => u.Use.OriginOrPackage == packs[0].ToString());
        Assert.Equal("PtJarlUse0 and Court alias Jarl PtJarlUse0", both.OriginName);
        Assert.StartsWith("PtJarlUse0 and Court alias Jarl PtJarlUse0 name it for ", both.Inclusion);
        Assert.Equal("PtJarlUse1", named.Single(u => u != both).OriginName);
    }

    // ---- the cell rule -------------------------------------------------------------------------------------------------

    [Fact]
    public void The_cell_rule_lists_each_differing_unit_by_kind_and_nothing_when_the_views_agree()
    {
        var b = new Dictionary<(AccessUnitKind, string), string>
        { [(AccessUnitKind.WalkingGround, "N1")] = "x", [(AccessUnitKind.Solid, "R1")] = "s", [(AccessUnitKind.BaseRecord, "B1")] = "b" };
        Assert.Empty(AccessCellRule.Differing(b, new Dictionary<(AccessUnitKind, string), string>(b)));
        Assert.False(AccessCellRule.Measured([]));
        var c = new Dictionary<(AccessUnitKind, string), string>(b) { [(AccessUnitKind.WalkingGround, "N1")] = "y", [(AccessUnitKind.Solid, "R2")] = "t" };
        c.Remove((AccessUnitKind.BaseRecord, "B1"));
        var d = AccessCellRule.Differing(b, c);
        Assert.Equal([AccessUnitKind.WalkingGround, AccessUnitKind.Solid, AccessUnitKind.BaseRecord], d.Select(x => x.Kind));
        Assert.Equal(new AccessDifferingUnit(AccessUnitKind.Solid, "R2", null, "t"), d[1]);
        Assert.Equal(new AccessDifferingUnit(AccessUnitKind.BaseRecord, "B1", "b", null), d[2]);
    }

    [Fact]
    public void A_base_record_override_makes_the_cell_differ_without_any_placement_changing()
    {
        var f = new AccessFixture("Br");
        var room = f.Room("Hall");
        f.Master.Navmesh(room, NavShape.Grid(0, 0, 512, 512, 0));
        var chairBase = f.ChairWithRecordMarkers("Chair", [new FixtureEntry(new Vector3(0, -2, 34), 0, "Sit", "Front")],
            [new FixtureRecordMarker(true, Furniture.AnimationType.Sit, Furniture.Entry.Front)]);
        var chair = f.Master.Place(room, chairBase, new Vector3(256, 256, 0));
        var mod = f.Plugin("Sides");
        f.OverrideChairMarkers(mod, chairBase, f.Meshes.Keys.Single(k => k.EndsWith("chair.nif")),
            [new FixtureRecordMarker(true, Furniture.AnimationType.Sit, Furniture.Entry.Front, Furniture.Entry.Front)]);
        using var o = new Opened(f, f.Master, mod);
        var r = o.Read;
        var combined = r.ViewOf(room.Cell, r.Combined);
        var baseline = r.ViewOf(room.Cell, r.BaselineOf(r.PlacerOf(combined, chair.Key)));
        var d = AccessCellRule.Differing(AccessOrderRead.Units(baseline), AccessOrderRead.Units(combined));
        Assert.Equal(AccessUnitKind.BaseRecord, Assert.Single(d).Kind);
        // in the combined order the chair's only entry is disabled
        Assert.Empty(Assert.Single(Scene(o, f, combined).Seats).Entries);
        Assert.Single(Assert.Single(Scene(o, f, baseline).Seats).Entries);
    }

    [Fact]
    public void The_mesh_rule_makes_a_shape_unknown_in_the_baseline_only_when_its_provider_ships_a_plugin_outside_it()
    {
        Func<string, bool> combined = p => p is "A.esp" or "B.esp" or "Skyrim.esm", baseline = p => p is "A.esp" or "Skyrim.esm";
        Assert.False(AccessMeshRule.UnknownInBaseline([], combined, baseline));                    // a replacer with no plugin
        Assert.False(AccessMeshRule.UnknownInBaseline(["A.esp"], combined, baseline));
        Assert.False(AccessMeshRule.UnknownInBaseline(["C.esp"], combined, baseline));             // ships a plugin not loaded
        Assert.Equal(["B.esp"], AccessMeshRule.PluginsOutsideBaseline(["B.esp", "A.esp"], combined, baseline));
    }
}
