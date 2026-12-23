using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Stage S3 part a, turn 3: the order walk's reading for named rooms (AccessOrderRead.Walk with a RoomsScope). It keeps the
// global record pass, every reference's last sighting, enable facts, placed actors, load doors and locks, keeps of the
// outdoors only load doors and placed actors, and reads a room's walking ground only for the named rooms during the walk
// (any other room's when it is first viewed). The check's inputs for each room must be the same as the whole reading's.

public class AccessRoomsReadingTests
{
    sealed class Closer(IEnumerable<ISkyrimModGetter> mods) : IDisposable
    {
        public void Dispose() { foreach (var m in mods) (m as IDisposable)?.Dispose(); }
    }

    internal static (AccessReadArmView View, AccessOrderRead Read) Open(Scene s, FixturePlugin[] order, AccessOrderRead.RoomsScope? scope)
    {
        var mods = order.Select(p => (ISkyrimModGetter)SkyrimMod.CreateFromBinaryOverlay(s.Order.Paths[p.Key], AccessFixture.Rel)).ToList();
        s.Opened.Add(new Closer(mods));
        var read = scope is null ? AccessOrderRead.Walk(mods, order.Select(p => p.FileName).ToList())
                                 : AccessOrderRead.Walk(mods, order.Select(p => p.FileName).ToList(), scope);
        var view = new AccessReadArmView(read, read.Combined, path => new AccessShapeRead(path, null, null, null, "not read here"),
                                         CollisionLayerTable.Of(mods), null, null);
        return (view, read);
    }

    /// <summary>A chair hall (named by form key) with a locked door and a load door to a side room (named by editor id), the
    /// side room's load door to a far room (not named) where a sitter for one of the hall's chairs stands, the hall's door
    /// outdoors, a solid outdoors, and an actor a later plugin moves outdoors. The later plugin moves a chair,
    /// removes another, replaces the side room's walking ground and disables the far room's door; a third plugin turns one of
    /// the side room's outdoor doors into a plain door and deletes another. <paramref name="change"/>, when given, adds to the
    /// master and the later plugin after everything else (so every other record keeps its key): another fixture of the same
    /// plugins with one plugin's bytes changed.</summary>
    internal static (Scene S, FixturePlugin[] Order, FixtureRoom Hall, FixtureRoom Side, FixtureRoom Far, FixtureRef SolidOut, FixtureRef ActorOut, FixtureRef Crate) Build(
        Action<Scene, FixturePlugin, FixturePlugin, FixtureRoom>? change = null)
    {
        var s = new Scene("Rr1");
        var m = s.F.Master;
        var hall = s.BuildChairHall();
        var chairs = s.Chairs(hall, count: 4);
        var side = s.F.Room("Side");
        m.Navmesh(side, NavShape.Grid(0, 0, 512, 512, 0));
        var far = s.F.Room("Far");
        m.Navmesh(far, NavShape.Grid(0, 0, 256, 256, 0));
        m.LockedDoor(hall, s.F.DoorBase, new Vector3(600, 40, 0), 0, LockLevel.Expert);
        m.LoadDoors(hall, new Vector3(900, 40, 0), 0, new Vector3(900, 120, 0), side, new Vector3(64, 64, 0), 0, new Vector3(128, 128, 0));
        var (toFar, _) = m.LoadDoors(side, new Vector3(400, 400, 0), 0, new Vector3(380, 380, 0), far, new Vector3(64, 64, 0), 0, new Vector3(100, 100, 0));
        var (npc, _) = s.F.Npc("Sitter", chairs[1]);
        m.Actor(far, npc, new Vector3(120, 120, 0));
        var (_, outside) = m.LoadDoorOutside(hall, new Vector3(256, 0, 0), 0, new Vector3(256, 256, 0), new Vector3(4096, 4096, 0), 0, new Vector3(4096, 3968, 0));
        var solidOut = m.SolidOutside(new Vector3(3500, 3500, 0), new Vector3(16, 16, 16));
        var (wanderer, _) = s.F.Npc("Wanderer");
        var wandering = m.Actor(far, wanderer, new Vector3(30, 30, 0));
        var later = s.F.Plugin("Later");
        var actorOut = later.MoveActorOutside(wandering, new Vector3(3000, 3000, 0));
        later.Move(chairs[0], new Vector3(1100, 700, 0));
        later.Remove(chairs[2]);
        later.Navmesh(side, NavShape.Grid(0, 0, 512, 448, 0));
        later.Disable(toFar);
        // a crate in the side room whose enable parent no plugin places: its presence rests on a chain not read to its end
        var crate = m.Solid(side, new Vector3(300, 100, 0), new Vector3(32, 32, 32));
        later.Disable(crate, new FixtureRef(m.NewKey(), crate.Base, side, new Vector3(0, 0, 0), 0));
        // two more doors outdoors into the side room: a third plugin keeps the first as a plain door (no teleport) and deletes
        // the second, so the named reading must follow later sightings of a door it keeps
        var (_, plain) = m.LoadDoorOutside(side, new Vector3(256, 500, 0), 0, new Vector3(256, 440, 0), new Vector3(5000, 5000, 0), 0, new Vector3(5000, 4900, 0));
        var (_, gone) = m.LoadDoorOutside(side, new Vector3(500, 256, 0), 0, new Vector3(440, 256, 0), new Vector3(5200, 5200, 0), 0, new Vector3(5200, 5100, 0));
        var outdoors = s.F.Plugin("Outdoors");
        var cell = OutdoorCell(s, outdoors);
        var o = new PlacedObject(plain.Key, AccessFixture.Rel) { Placement = new Placement { Position = new(plain.Position.X, plain.Position.Y, plain.Position.Z), Rotation = new(0, 0, plain.Yaw) } };
        o.Base.SetTo(plain.Base);
        cell.Persistent.Add(o);
        cell.Persistent.Add(new PlacedObject(gone.Key, AccessFixture.Rel) { IsDeleted = true });
        change?.Invoke(s, m, later, hall);
        return (s, [m, later, outdoors], hall, side, far, solidOut, actorOut, crate);
    }

    /// <summary>The fixture's exterior cell in a plugin that places nothing else outdoors through the fixture's helpers.</summary>
    static Mutagen.Bethesda.Skyrim.Cell OutdoorCell(Scene s, FixturePlugin plugin)
    {
        var ws = new Worldspace(s.F.WorldKey, AccessFixture.Rel) { EditorID = "AxWorld" };
        var cell = new Mutagen.Bethesda.Skyrim.Cell(s.F.ExteriorCellKey, AccessFixture.Rel) { EditorID = "AxOutside", Grid = new CellGrid { Point = new(0, 0) } };
        var sub = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock };
        var blk = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock };
        sub.Items.Add(cell); blk.Items.Add(sub); ws.SubCells.Add(blk); plugin.Mod.Worldspaces.Add(ws);
        return cell;
    }

    /// <summary>Plan 13.70 (1): each plugin file read once and replayed in every setup's own order gives each setup the same
    /// inputs as the setup reading its plugins itself: the full order, an earlier setup without one plugin, and the same plugins
    /// in another order, for the whole reading and the named rooms' reading; another file under a plugin's name is read, not
    /// assumed to be the same.</summary>
    [Fact]
    public void Each_setup_replaying_shared_plugin_reads_gets_the_same_inputs_as_reading_its_plugins_itself()
    {
        var (s, order, hall, side, far, _, _, _) = Build();
        using var _s = s;
        var (m, later, outdoors) = (order[0], order[1], order[2]);
        var rooms = new AccessOrderRead.RoomsScope(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { hall.Cell.ToString(), side.EditorId });
        using var reads = new AccessPluginReads();
        int setups = 0;
        foreach (var scope in new[] { null, rooms })
            foreach (var o in new[] { order, new[] { m, later }, new[] { m, outdoors, later } })
            {
                var (alone, aloneRead) = Open(s, o, scope);
                var names = o.Select(p => p.FileName).ToList();
                var paths = o.Select(p => s.Order.Paths[p.Key]).ToList();
                AccessOrderRead sharedRead = null!;
                // the walk must take every shared extraction it is given: a refusal here means the shared reads handed it one
                // read for another plugin or reading
                var refused = Record.Exception(() => sharedRead = AccessOrderRead.Walk(names, scope, p => reads.Extract(paths[p], names[p], scope)));
                Assert.True(refused is null, $"the shared walk refused an extraction it should have been given right: {refused?.Message}");
                var shared = new AccessReadArmView(sharedRead, sharedRead.Combined, path => new AccessShapeRead(path, null, null, null, "not read here"),
                                                   CollisionLayerTable.Of(o.Select(p => reads.Open(s.Order.Paths[p.Key])).ToList()), null, null);
                foreach (var room in new[] { hall, side, far })
                    Assert.Equal(AccessRoomsReading.Text(AccessRoomsReading.Digest(alone, room.Cell.ToString())),
                                 AccessRoomsReading.Text(AccessRoomsReading.Digest(shared, room.Cell.ToString())));
                Assert.Equal(aloneRead.ExteriorRefs.OrderBy(x => x.Key.ToString()).Select(x => (x.Key, x.Value.P, x.Value.R)),
                             sharedRead.ExteriorRefs.OrderBy(x => x.Key.ToString()).Select(x => (x.Key, x.Value.P, x.Value.R)));
                setups++;
            }
        // three plugin files read once per reading; every other ask reused
        Assert.Equal(6, setups);
        Assert.Equal(6, reads.Reads);
        Assert.Equal(16 - 6, reads.Reuses);
        // another file under the same plugin name is read for itself
        string copy = Path.Combine(Path.GetDirectoryName(s.Order.Paths[later.Key])!, "copy", later.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.Copy(s.Order.Paths[later.Key], copy);
        reads.Extract(copy, later.FileName, null);
        Assert.Equal(7, reads.Reads);
    }

    /// <summary>A walk given an extraction read for another reading refuses it, with its type and one sentence.</summary>
    [Fact]
    public void A_walk_refuses_an_extraction_read_for_another_reading()
    {
        var (s, order, hall, side, _, _, _, _) = Build();
        using var _s = s;
        var m = order[0];
        var rooms = new AccessOrderRead.RoomsScope(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { hall.Cell.ToString(), side.EditorId });
        using var reads = new AccessPluginReads();
        var ex = Assert.Throws<ArgumentException>(() => AccessOrderRead.Walk([m.FileName], rooms, _ => reads.Extract(s.Order.Paths[m.Key], m.FileName, null)));
        Assert.Equal($"The extraction given for {m.FileName} is of {m.FileName} read for another reading; read the plugin for this order. (Parameter 'extractOf')", ex.Message);
    }

    [Fact]
    public void The_named_rooms_reading_gives_each_room_the_same_check_inputs_as_the_whole_reading_and_keeps_less()
    {
        var (s, order, hall, side, far, solidOut, actorOut, crate) = Build();
        using var _s = s;
        var rooms = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { hall.Cell.ToString(), side.EditorId };
        var (wholeView, whole) = Open(s, order, null);
        var (namedView, named) = Open(s, order, new AccessOrderRead.RoomsScope(rooms));

        // what it keeps less of: outdoors, only load doors and placed actors; the far room's walking ground is not read yet
        Assert.Contains(solidOut.Key, whole.ExteriorRefs.Keys);
        Assert.DoesNotContain(solidOut.Key, named.ExteriorRefs.Keys);
        foreach (var (k, e) in whole.ExteriorRefs.Where(e => e.Value.R is { Teleport: not null } or { RecordType: "PlacedNpc" }))
            Assert.Equal(e, named.ExteriorRefs[k]);
        foreach (var (k, e) in named.ExteriorRefs) Assert.Equal(whole.ExteriorRefs[k], e);
        Assert.Contains(actorOut.Key, named.ExteriorRefs.Keys);
        Assert.Equal(1, named.CellsWithNavmeshesNotRead);
        // in the whole reading neither door the third plugin changed brings anyone into the side room
        Assert.DoesNotContain(AccessRoomsReading.Digest(wholeView, side.Cell.ToString()), l => l.StartsWith("arrival ", StringComparison.Ordinal) && l.Contains("from outdoors", StringComparison.Ordinal));

        // the same inputs for the named rooms, and for the far room once it is viewed
        foreach (var room in new[] { hall, side, far })
        {
            string cell = room.Cell.ToString();
            Assert.Equal(AccessRoomsReading.Text(AccessRoomsReading.Digest(wholeView, cell)), AccessRoomsReading.Text(AccessRoomsReading.Digest(namedView, cell)));
        }
        Assert.Equal(0, named.CellsWithNavmeshesNotRead);
        // the digest reads what it claims to: navmeshes, a lock, uses and arrivals are in it
        var hallLines = AccessRoomsReading.Digest(namedView, hall.Cell.ToString());
        Assert.Contains(hallLines, l => l.StartsWith("navmesh ", StringComparison.Ordinal));
        Assert.Contains(hallLines, l => l.StartsWith("ref ", StringComparison.Ordinal) && !l.EndsWith("lock -", StringComparison.Ordinal));
        Assert.Contains(hallLines, l => l.StartsWith("use ", StringComparison.Ordinal));
        Assert.Contains(hallLines, l => l.StartsWith("arrival ", StringComparison.Ordinal) && l.Contains("from outdoors", StringComparison.Ordinal));
        Assert.Contains(AccessRoomsReading.Digest(namedView, side.Cell.ToString()), l => l.StartsWith("arrival ", StringComparison.Ordinal));
        // a presence resting on an enable chain not read to its end stays unsettled with the reference in the named room's
        // inputs (the side room is asked for by its editor id)
        var sideLines = AccessRoomsReading.Digest(namedView, side.Cell.ToString());
        Assert.Contains(sideLines, l => l.StartsWith($"ref {crate.Key} ", StringComparison.Ordinal) && l.Contains("/False lock", StringComparison.Ordinal));
        Assert.Contains(sideLines, l => l.StartsWith("input ", StringComparison.Ordinal) && l.Contains("\"presenceSettled\":false", StringComparison.Ordinal));

        // the global facts: every cell, each reference's last sighting and presence, who names what
        Assert.Equal(whole.Cells.Order(), named.Cells.Order());
        foreach (var c in whole.Cells) Assert.Equal(whole.CellEditorId(c), named.CellEditorId(c));
        foreach (var c in whole.Cells)
            foreach (var r in whole.ViewOf(c, whole.Combined, matchLinks: false).Refs)
                Assert.Equal((whole.LastOf(r.Ref.FormKey), whole.PresenceOf(r.Ref.FormKey)), (named.LastOf(r.Ref.FormKey), named.PresenceOf(r.Ref.FormKey)));
        foreach (var k in whole.ExteriorRefs.Keys) Assert.Equal((whole.LastOf(k), whole.PresenceOf(k)), (named.LastOf(k), named.PresenceOf(k)));
        string Named(AccessOrderRead r) => string.Join("\n", r.NamedTargets().OrderBy(x => x.Key.ToString()).Select(x => $"{x.Key} {string.Join(";", x.Value)}"));
        Assert.Equal(Named(whole), Named(named));
        Assert.Contains("Sitter", Named(named));
    }
    /// <summary>Stage S3 part a, turn 4, item 3: the rooms are judged in the order the list gives them (form keys and editor ids
    /// mixed), whatever that order; rooms the list does not name follow in form key order; no list keeps form key order.</summary>
    [Fact]
    public void Named_rooms_are_judged_in_the_order_given()
    {
        var (s, order, hall, side, far, _, _, _) = Build();
        using var _s = s;
        var mods = order.Select(p => (ISkyrimModGetter)SkyrimMod.CreateFromBinaryOverlay(s.Order.Paths[p.Key], AccessFixture.Rel)).ToList();
        s.Opened.Add(new Closer(mods));
        var read = AccessOrderRead.Walk(mods, order.Select(p => p.FileName).ToList());
        AccessReadArmView View(IReadOnlyList<string>? list) =>
            new(read, read.Combined, path => new AccessShapeRead(path, null, null, null, "not read here"), CollisionLayerTable.Of(mods), null,
                list?.ToHashSet(StringComparer.OrdinalIgnoreCase), list);
        string H = hall.Cell.ToString(), S = side.Cell.ToString(), F = far.Cell.ToString();
        foreach (var (list, judged) in new (string[], string[])[]
                 {
                     ([far.EditorId, H, side.EditorId], [F, H, S]),
                     ([side.EditorId, far.EditorId, H], [S, F, H]),
                     ([H, side.EditorId], [H, S]),
                 })
        {
            var v = View(list);
            Assert.Equal(judged, v.Cells.Where(v.Judged).ToArray());
            // every room stays readable, the named ones first
            Assert.Equal(judged, v.Cells.Take(judged.Length).ToArray());
            Assert.Equal(read.Cells.Select(c => c.ToString()).Except(judged).OrderBy(c => c, StringComparer.Ordinal), v.Cells.Skip(judged.Length));
        }
        var all = View(null);
        Assert.Equal(read.Cells.Select(c => c.ToString()).OrderBy(c => c, StringComparer.Ordinal), all.Cells);
    }
}
