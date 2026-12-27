extern alias npcaccessprobe;

using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Core;
using SkyWright.Engine.Tests.Access.Contracts;
using SkyWright.TestKit;
using Xunit;
using ProbeArmOpen = npcaccessprobe::HarnessShared.AccessArmOpen;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>npcaccessprobe --check started as the app starts it, over a mod folder instance on disk: the answers of a room rest on the
/// rooms a named NPC walks through, whether or not those rooms are judged in the same scan. Each scan with saved results is held
/// against one of the same load order without them.</summary>
public sealed class AccessRoomsBehindAWalkTests : IDisposable
{
    const string Profile = "P";
    readonly string _dir = Directory.CreateTempSubdirectory("sw-behind-a-walk-").FullName;
    string At(params string[] parts) => Path.Combine([_dir, .. parts]);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }

    string? _loft, _cellar;

    /// <summary>What the selected plugin does: the mark it places in Hall (at this x) and in Back, whether it cuts Back's walking ground
    /// between Back's two doors, whether it cuts Cellar's,
    /// whether it places a mark in Cellar, whether it takes away the walking ground
    /// under the guest in Loft, whether it gives Loft another name, and whether it places a mark in Loft's east part.</summary>
    sealed record Selected(float? HallMark, bool BackMark, bool BackCut, bool CellarCut = false, bool CellarMark = false, bool LoftCut = false, bool LoftRenamed = false, bool LoftMark = false);

    /// <summary>Hall's walking ground is cut in two in the master; the guest stands in the west part and is sent to a marker in the east
    /// part. Back has a door to each part, so the way is out of Hall, through Back and in again; with <paramref name="mid"/> and
    /// <paramref name="mid2"/>, that many rooms more stand in a row before Back and after it. With <paramref name="loft"/> the guest
    /// stands in Loft, a room that has no door at all. With <paramref name="cellar"/>, a room Cellar hangs on Back by one door, and
    /// <paramref name="oneWay"/> adds doors that lead one way only: from Cellar into Hall's east part, or outdoors from Cellar or into
    /// it, with one from outdoors into Hall's east part. Otherwise no room has a door outdoors. With
    /// <paramref name="shut"/> Back's walking ground is cut between its two doors in the master already, and with
    /// <paramref name="loftSplit"/> Loft's is, with the guest in its west part.</summary>
    (string Hall, string Back, string Target, string Guest) Write(Selected sel, int mid = 0, int mid2 = 0, bool cellar = false, string oneWay = "", bool loft = false, bool shut = false, bool loftSplit = false)
    {
        using var s = new Scene("Bw1");
        var m = s.F.Master;
        var hall = s.F.Room("Hall");
        m.Floor(hall, 0, 0, 1024, 512);
        var back = s.F.Room("Back");
        m.Floor(back, 0, 0, 512, 512);
        // doors at the west and east ends of each room, joined in a ring: Hall's west end, (Mid,) Back, Hall's east end
        (Vector3, float, Vector3) West() => (new(8, 256, 0), Scene.FacingYaw(new(1, 0)), new(64, 256, 0));
        (Vector3, float, Vector3) East(float width) => (new(width - 8, 256, 0), Scene.FacingYaw(new(-1, 0)), new(width - 64, 256, 0));
        (FixtureRef, FixtureRef) Join(FixtureRoom a, (Vector3 At, float Yaw, Vector3 In) x, FixtureRoom b, (Vector3 At, float Yaw, Vector3 In) y) =>
            m.LoadDoors(a, x.At, x.Yaw, x.In, b, y.At, y.Yaw, y.In);
        NavShape Ground(FixtureRef w, FixtureRef e, bool cut, FixtureRef? down = null) => (down is null ? (Func<NavShape, NavShape>)(n => n) : n => n.DoorAt(new Vector2(96, 480), down.Key))(NavShape.Grid(0, 0, 512, 512, 0, 64, cut ? (x, y) => x > 192 && x < 320 : null)
            .DoorAt(new Vector2(32, 256), w.Key).DoorAt(new Vector2(480, 256), e.Key));
        // a row of rooms from one door to another, each entered by its west door and left by its east one
        (FixtureRef First, FixtureRef Last) Row(FixtureRoom from, (Vector3, float, Vector3) at, int rooms, FixtureRoom to, (Vector3, float, Vector3) into)
        {
            FixtureRef? first = null; FixtureRef? entered = null; FixtureRoom here = from;
            for (int i = 0; i <= rooms; i++)
            {
                FixtureRoom? next = i == rooms ? null : s.F.Room($"Mid{from.EditorId}{i}");
                if (next is not null) m.Floor(next, 0, 0, 512, 512);
                var (a, b) = Join(here, i == 0 ? at : East(512), next ?? to, next is null ? into : West());
                first ??= a;
                if (entered is not null) m.Navmesh(here, Ground(entered, a, false));
                (entered, here) = (b, next ?? to);
            }
            return (first!, entered!);
        }
        var (hallWest, west) = Row(hall, West(), mid, back, West());
        var (east, hallEast) = Row(back, East(512), mid2, hall, East(1024));
        FixtureRoom? below = null; FixtureRef? toCellar = null;
        if (cellar)
        {
            below = s.F.Room("Cellar");
            _cellar = below.Cell.ToString();
            m.Floor(below, 0, 0, 512, 512);
            (toCellar, var cellarDoor) = m.LoadDoors(back, new Vector3(100, 504, 0), Scene.FacingYaw(new(0, -1)), new Vector3(100, 440, 0),
                                              below, new Vector3(8, 256, 0), Scene.FacingYaw(new(1, 0)), new Vector3(64, 256, 0));
            // the far door of a one-way door is there and leads nowhere
            void OneWay((FixtureRef From, FixtureRef Far) d) => m.LeadTo(d.Far, null);
            FixtureRef? exit = null;
            (Vector3, float, Vector3) n = (new(300, 504, 0), Scene.FacingYaw(new(0, -1)), new(300, 440, 0));
            // with "off the ground", it comes out where Hall has no walking ground (the cut between its two parts)
            if (oneWay.StartsWith("Cellar to Hall", StringComparison.Ordinal))
            {
                var d = m.LoadDoors(below, n.Item1, n.Item2, n.Item3, hall, new Vector3(800, 504, 0), Scene.FacingYaw(new(0, -1)),
                                   oneWay.EndsWith("off the ground", StringComparison.Ordinal) ? new Vector3(1500, 440, 0) : new Vector3(800, 440, 0));
                OneWay(d); exit = d.Here;
            }
            else if (oneWay != "")
            {
                var (inside, outside) = m.LoadDoorOutside(below, n.Item1, n.Item2, n.Item3, new Vector3(-512, 600, 0), Scene.FacingYaw(new(-1, 0)), new Vector3(-600, 600, 0));
                exit = inside;
                OneWay(oneWay != "outdoors to Cellar" ? (inside, outside) : (outside, inside));
                if (oneWay == "Cellar to a door no plugin places") m.LeadTo(inside, new FormKey(m.Key, 0xFFFFF));
                var (hallIn, hallOut) = m.LoadDoorOutside(hall, new Vector3(800, 504, 0), Scene.FacingYaw(new(0, -1)), new Vector3(800, 440, 0),
                                                          new Vector3(-512, 900, 0), Scene.FacingYaw(new(-1, 0)), new Vector3(-600, 900, 0));
                OneWay((hallOut, hallIn));
            }
            var ground = NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), cellarDoor.Key);
            m.Navmesh(below, exit is null ? ground : ground.DoorAt(new Vector2(288, 480), exit.Key));
        }
        m.Navmesh(back, Ground(west, east, shut, toCellar));
        m.Navmesh(hall, NavShape.Grid(0, 0, 1024, 512, 0, 64, (x, y) => x > 512 && x < 576).DoorAt(new Vector2(32, 256), hallWest.Key).DoorAt(new Vector2(992, 256), hallEast.Key));
        var idle = s.F.IdleMarker("Idle");
        var target = m.Place(hall, idle, new Vector3(800, 400, 0));
        var (npc, _) = s.F.Npc("Guest", target);
        var stands = hall;
        if (loft)
        {
            stands = s.F.Room("Loft");
            _loft = stands.Cell.ToString();
            m.Floor(stands, 0, 0, 512, 512);
            m.Navmesh(stands, NavShape.Grid(0, 0, 512, 512, 0, 64, loftSplit ? (x, y) => x > 320 && x < 384 : null));
        }
        var guest = m.Actor(stands, npc, new Vector3(200, 256, 0));
        var other = s.F.IdleMarker("Mark");
        var plugin = s.F.Plugin("Sel");
        if (sel.HallMark is { } x) plugin.Place(hall, other, new Vector3(x, 100, 0));
        if (sel.BackMark) plugin.Place(back, other, new Vector3(100, 400, 0));
        if (sel.BackCut) plugin.Navmesh(back, Ground(west, east, true, toCellar));
        if (sel.LoftRenamed) plugin.Cell(stands).EditorID = "Bw1Attic";
        if (sel.LoftCut) plugin.Navmesh(stands, NavShape.Grid(0, 0, 512, 512, 0, 64, (x, y) => x < 320));
        if (sel.LoftMark) plugin.Place(stands, other, new Vector3(450, 256, 0));
        if (sel.CellarMark) plugin.Place(below!, other, new Vector3(100, 400, 0));
        if (sel.CellarCut) plugin.Navmesh(below!, NavShape.Grid(0, 0, 512, 512, 0, 64, (x, y) => x > 192 && x < 320));
        OnDisk(s, plugin);
        return (hall.Cell.ToString(), back.Cell.ToString(), target.Key.ToString(), guest.Key.ToString());
    }

    /// <summary>A guest in Den's west part is sent to its east part, with the ground between them cut (in the master, or with
    /// <paramref name="cutByMod"/> by the selected plugin), and can leave by a door outdoors, or with
    /// <paramref name="porch"/> by a door into Porch, which has the door outdoors. No other door joins Den to a room. Shed has a
    /// door from outdoors and six rooms in a row behind it, more doors than are followed. The selected plugin places a mark in each room. With
    /// <paramref name="doorHidden"/> it places the guest too, and a plugin between it and the master makes the door outdoors lead nowhere: only
    /// the mod with its masters alone has a way out. With <paramref name="leads"/> the last room behind Shed has a door, one way only, into
    /// Den's east part, so the way outdoors may lead to the target; without it no door behind Shed leads there. With
    /// <paramref name="broken"/> the fourth of those rooms has no way on to the fifth, and <paramref name="row"/> counts Shed and the rooms behind it; with
    /// <paramref name="rowCut"/> the walking ground of the room behind Shed is cut between its two doors.
    /// <paramref name="last"/> says what the last door is where there is one: "in", "in off the ground" (it brings the guest out beside Den's
    /// walking ground), "in on an island" (on a piece of it that joins no other), "in beside an island" (2 units off that piece's edge), "in on the near side" (on the part of
    /// Den the guest starts in), "in under a crate on the near side" or "on the far side" (where a crate stands on the place), "in under a crate on an island" (the far side, where the ground round the crate joins no other),
    /// the same with "a beam over it" (over all the ground of that piece the crate leaves free, high enough for the generous body alone), "in, midway under a crate on an island" (the same crate
    /// and island, and beam, where the door from Shed comes out in the room behind it), or "out" (from Den's east part into the last room and not
    /// back). With <paramref name="loft"/> there is one more room, Bw2Loft, with a floor and nothing in it that NPCs use.</summary>
    (string Den, string Shed, string Target, string Guest) WriteOutdoors(bool cutByMod, bool porch, bool shedMoved = false, bool doorHidden = false, bool leads = false, bool broken = false, int row = 7, bool rowCut = false, string last = "in", string who = "person", bool loft = false)
    {
        using var s = new Scene("Bw2");
        var m = s.F.Master;
        var den = s.F.Room("Den");
        m.Floor(den, 0, 0, 1024, 512);
        (FixtureRef Inside, FixtureRef Outside) Out(FixtureRoom room, float y) => m.LoadDoorOutside(room, new Vector3(96, 504, 0), Scene.FacingYaw(new(0, -1)), new Vector3(96, 440, 0),
                                                                                                   new Vector3(-512, y, 0), Scene.FacingYaw(new(-1, 0)), new Vector3(-600, y, 0));
        void Beam(FixtureRoom room, params Vector2[] over) { foreach (var at in over) m.Solid(room, new Vector3(at, Crate * 1.5f), new Vector3(Crate, Crate, Crate)); }
        FixtureRef? denEast = null;
        NavShape Split(bool cut)
        {
            var nav = NavShape.Grid(0, 0, 1024, 512, 0, 64, cut ? (x, y) => x > 512 && x < 576 : null);
            if (last is "in on an island" or "in beside an island") nav.AddGrid(1408, 384, 1600, 512, 0);
            // the ground round the crate joins no other
            if (last.StartsWith("in under a crate on an island", StringComparison.Ordinal))
                nav = NavShape.Grid(0, 0, 1024, 512, 0, 64, (x, y) => cut && x > 512 && x < 576 || x > 704 && x < 960 && y > 320 && !(x > 768 && x < 896 && y > 384));
            return denEast is null ? nav : nav.DoorAt(new Vector2(800, 480), denEast.Key);
        }
        if (loft) { var bare = s.F.Room("Loft"); m.Floor(bare, 0, 0, 512, 512); m.Navmesh(bare, NavShape.Grid(0, 0, 512, 512, 0, 64)); }
        FixtureRoom? between = porch ? s.F.Room("Porch") : null;
        FixtureRef denOut;
        if (between is null) denOut = Out(den, 600).Inside;
        else
        {
            m.Floor(between, 0, 0, 512, 512);
            (denOut, var inPorch) = m.LoadDoors(den, new Vector3(96, 504, 0), Scene.FacingYaw(new(0, -1)), new Vector3(96, 440, 0), between, new Vector3(8, 256, 0), Scene.FacingYaw(new(1, 0)), new Vector3(64, 256, 0));
            m.Navmesh(between, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), inPorch.Key).DoorAt(new Vector2(96, 480), Out(between, 600).Inside.Key));
        }
        var rooms = Enumerable.Range(0, row).Select(i => s.F.Room(i == 0 ? "Shed" : $"Shed{i}")).ToList();
        foreach (var r in rooms) m.Floor(r, 0, 0, 512, 512);
        var shedOut = Out(rooms[0], 900).Inside;
        FixtureRef? entered = null;
        for (int i = 0; i < rooms.Count; i++)
        {
            var next = i + 1 == rooms.Count ? ((FixtureRef Here, FixtureRef There)?)null
                : m.LoadDoors(rooms[i], new Vector3(504, 256, 0), Scene.FacingYaw(new(-1, 0)), new Vector3(448, 256, 0), rooms[i + 1], new Vector3(8, 256, 0), Scene.FacingYaw(new(1, 0)), new Vector3(64, 256, 0));
            bool midway = i == 1 && last.StartsWith("in, midway under a crate on an island", StringComparison.Ordinal);
            if (midway)
            {
                m.Solid(rooms[i], new Vector3(64, 256, Crate / 2), new Vector3(Crate, Crate, Crate));
                if (last.EndsWith("a beam over it", StringComparison.Ordinal))
                    Beam(rooms[i], [new(64, 256), new(-42, 224), new(-42, 288), new(150, 224), new(150, 288), .. from x in new[] { 32, 96, 160 } from y in new[] { 32, 96, 160, 352, 416, 480 } select new Vector2(x, y)]);
            }
            var ground = NavShape.Grid(0, 0, 512, 512, 0, 64, midway ? (x, y) => x > 192 && x < 256 : rowCut && i == 1 ? (x, y) => x > 192 && x < 320 : null);
            if (i == 0) ground = ground.DoorAt(new Vector2(96, 480), shedOut.Key);
            if (entered is not null) ground = ground.DoorAt(new Vector2(32, 256), entered.Key);
            if (next is { } n) { ground = ground.DoorAt(new Vector2(480, 256), n.Here.Key); if (broken && i == 3) m.LeadTo(n.Here, null); }
            else if (leads)
            {
                var (here, far) = m.LoadDoors(rooms[i], new Vector3(256, 504, 0), Scene.FacingYaw(new(0, -1)), new Vector3(256, 440, 0), den, new Vector3(800, 504, 0), Scene.FacingYaw(new(0, -1)),
                                                last switch { "in off the ground" or "in on an island" => new Vector3(1500, 440, 0), "in beside an island" => new Vector3(1406, 440, 0),
                                                              "in on the near side" or "in under a crate on the near side" => new Vector3(200, 440, 0), _ => new Vector3(800, 440, 0) });
                m.LeadTo(last == "out" ? here : far, null);
                if (last == "out") denEast = far;
                if (last == "in under a crate on an island, a beam over it")
                    Beam(den, new(800, 440), new(878, 416), new(878, 480), new(800, 522));
                if (last.StartsWith("in under a crate", StringComparison.Ordinal)) m.Solid(den, new Vector3(last.EndsWith("near side", StringComparison.Ordinal) ? 200 : 800, 440, Crate / 2), new Vector3(Crate, Crate, Crate));
                ground = ground.DoorAt(new Vector2(224, 480), here.Key);
            }
            m.Navmesh(rooms[i], ground);
            entered = next?.There;
        }
        m.Navmesh(den, Split(!cutByMod).DoorAt(new Vector2(96, 480), denOut.Key));
        var target = m.Place(den, s.F.IdleMarker("Idle"), new Vector3(800, 256, 0));
        var (npc, _) = s.F.Npc("Guest", target);
        var other = s.F.IdleMarker("Mark");
        if (who == "no race") m.Mod.Npcs.Single(n => n.FormKey == npc).Race.Clear();
        if (who == "race not read") m.Mod.Npcs.Single(n => n.FormKey == npc).Race.SetTo(new FormKey(m.Key, 0xABC));
        if (who == "creature")
        {
            var bear = new Mutagen.Bethesda.Skyrim.Race(m.NewKey(), AccessFixture.Rel) { EditorID = "BearRace", Height = new Mutagen.Bethesda.Plugins.Records.GenderedItem<float>(1, 1) };
            m.Mod.Races.Add(bear); m.Mod.Npcs.Single(n => n.FormKey == npc).Race.SetTo(bear.FormKey);
        }
        FixturePlugin? hides = doorHidden ? s.F.Plugin("Hides") : null;
        hides?.Remove(denOut);
        var plugin = s.F.Plugin("Sel");
        var guest = (doorHidden ? plugin : m).Actor(den, npc, new Vector3(200, 256, 0));
        if (cutByMod) plugin.Navmesh(den, Split(true).DoorAt(new Vector2(96, 480), denOut.Key));
        plugin.Place(den, other, new Vector3(200, 100, 0));
        if (between is not null) plugin.Place(between, other, new Vector3(200, 100, 0));
        foreach (var r in rooms) plugin.Place(r, other, new Vector3(shedMoved && r == rooms[^1] ? 300 : 200, 100, 0));
        OnDisk(s, plugin, hides);
        return (den.Cell.ToString(), rooms[0].Cell.ToString(), target.Key.ToString(), guest.Key.ToString());
    }

    /// <summary>A guest who can get outdoors may come in again by any room with a door from outdoors, so what is said of the use rests on
    /// which rooms the scan reads and on what is in them: neither the answer of a wide scan is used in a narrow one nor the other way
    /// round, and a change in a room no door joins to the guest's is a change of the answer's inputs. A scan of the same rooms still uses it.</summary>
    [Theory]
    [InlineData(false, true, false, true)]
    [InlineData(false, false, false, true)]
    [InlineData(false, true, true, true)]
    // no door behind Shed leads to Den: the scan that reads those rooms says what the one without them says, and still rests on them
    [InlineData(false, true, false, false)]
    [InlineData(true, true, false, false)]
    public void A_guest_who_can_get_outdoors_rests_on_every_room_the_scan_reads(bool cutByMod, bool wideFirst, bool porch, bool leads)
    {
        // three rooms are within the doors a walk is followed through, seven are not; the way through the three is cut, which only the scan
        // that reads them can tell
        int row = leads ? 3 : 7;
        var (den, shed, target, guest) = WriteOutdoors(cutByMod, porch, leads: leads, row: row, rowCut: leads);
        // an evaluation adds the rooms on the way to the ones it is given, so a scan that leaves them out is one of named rooms alone
        string[] wide = leads ? [] : Evaluated, narrow = [.. wide, "--cells", den];
        var (first, second) = wideFirst ? (wide, narrow) : (narrow, wide);
        var asWide = Scan("wide", wide).Uses; var asNarrow = Scan("narrow", narrow).Uses;
        // the premise: the same room, and where a door behind Shed leads to it another answer, because the wide scan reads those rooms
        var far = Answer(asWide, target, guest); var near = Answer(asNarrow, target, guest);
        (AccessOutcomeKind, NotAssessedCode?) settled = (cutByMod ? AccessOutcomeKind.Lost : AccessOutcomeKind.AlreadyOutOfReachBefore, null);
        Assert.Equal((settled, leads ? (AccessOutcomeKind.NotAssessed, NotAssessedCode.RoomNotScanned) : settled),
                     ((far.Kind, far.Reason?.Code), (near.Kind, near.Reason?.Code)));
        Assert.Equal(row + (porch ? 2 : 1), asWide.Select(u => u.Cell).Distinct().Count());

        Assert.All(Scan("out", Saved(first)).Reused.Values, Assert.False);
        var other = Scan("out", Saved(second));
        Assert.Equal(Told(wideFirst ? asNarrow : asWide, den), Told(other.Uses, den));
        Assert.False(other.Reused[den]);
        if (!cutByMod && !porch && !leads)
            Assert.Equal([$"SkyWright checked Bw2Den ({den}) again because one of its NPCs may travel outdoors, and the rooms included in the scan or their contents changed.", "rooms this scan reads"], WhyAgain(den));
        // the same scan again: Den's answer is used, unless it is a lost use, which is always judged again
        var again = Scan("out", Saved(second));
        Assert.Equal(!cutByMod, again.Reused[den]);
        Assert.Equal(Told(wideFirst ? asNarrow : asWide, den), Told(again.Uses, den));
        if (cutByMod || leads) return;   // a scan of all rooms judges the joined ones together

        // a change in the last room behind Shed: a miss for Den in the wide scan alone; Shed has no guest, and rests on itself
        Scan("out", Saved(wide));
        WriteOutdoors(cutByMod, porch, shedMoved: true, leads: leads, row: row, rowCut: leads);
        var moved = Scan("out", Saved(wide));
        Assert.Equal((false, true), (moved.Reused[den], moved.Reused[shed]));
        Assert.Equal(2, moved.Reused.Values.Count(r => !r));
        Assert.Equal(Told(Scan("fresh", wide).Uses, den), Told(moved.Uses, den));
    }

    /// <summary>A door outdoors that another mod takes away is there in the setup of the selected mod with its masters alone, which the check
    /// asks for only when it needs it: what is said of the use then rests on the rooms the scan reads in that setup.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_way_outdoors_that_only_the_mod_with_its_masters_alone_has_rests_on_every_room_the_scan_reads_too(bool wideFirst)
    {
        var (den, _, target, guest) = WriteOutdoors(false, false, doorHidden: true);
        string[] wide = Evaluated, narrow = [.. Evaluated, "--cells", den];
        var (first, second) = wideFirst ? (wide, narrow) : (narrow, wide);
        var asWide = Scan("wide", wide).Uses; var asNarrow = Scan("narrow", narrow).Uses;
        Assert.Equal((AccessOutcomeKind.OutOfReachWithItsMastersAlone, null), (Answer(asNarrow, target, guest).Kind, Answer(asNarrow, target, guest).Reason?.Code));
        // no door behind Shed leads to Den, so the scan that reads those rooms says the same
        Assert.Equal((AccessOutcomeKind.OutOfReachWithItsMastersAlone, null), (Answer(asWide, target, guest).Kind, Answer(asWide, target, guest).Reason?.Code));
        // what the key of Den rests on is stated as saved, at the first save too, when the setup was not yet in the key looked up
        (string Lookup, string Saved, int PartsAtLookup, int PartsSaved, int DoorLists, int Stored) Said()
        {
            var keys = Keys("out"); var r = keys["rooms"]!.AsArray().Single(x => (string)x!["room"]! == den)!;
            string List(string name) => string.Join(", ", r[name]!.AsArray().Select(x => (string)x!));
            var stored = StoredFiles(den);   // one for each selection saved so far
            Assert.All(stored, parts =>
            {
                Assert.Equal((int)r["partsSaved"]!, parts.Length);
                Assert.Equal(["rooms this scan reads>ii:selmod"], parts.Where(p => p.StartsWith("rooms this scan reads", StringComparison.Ordinal)));
            });
            Assert.Equal(1, (int)keys["work"]!["roomsWithANamedUse"]!);
            return (List("everyRoomAtLookup"), List("everyRoomSaved"), (int)r["partsAtLookup"]!, (int)r["partsSaved"]!, (int)keys["work"]!["doorListsRead"]!, stored.Length);
        }
        Scan("out", Saved(first));
        // five parts of the run, Den's inputs in three setups and the model of its floor; then its inputs in the fourth setup, the models of
        // its floor and of the door that is there alone, and the rooms of the scan there. The doors of eight rooms are read in that setup alone
        Assert.Equal(("", "ii:selmod", 9, 13, 8, 1), Said());
        var other = Scan("out", Saved(second));
        Assert.Equal(Told(wideFirst ? asNarrow : asWide, den), Told(other.Uses, den));
        Assert.False(other.Reused[den]);
        // the way outdoors is not in the setups every key names, so the sentence claims none
        Assert.Equal([$"SkyWright checked Bw2Den ({den}) again because the rooms included in the scan or their contents changed.", "rooms this scan reads>ii:selmod"], WhyAgain(den));
        Assert.Equal(("ii:selmod", "ii:selmod", 13, 13, 8, 2), Said());
        Assert.True(Scan("out", Saved(second)).Reused[den]);
        Assert.Equal(("ii:selmod", "ii:selmod", 13, 13, 8, 2), Said());
    }

    /// <summary>A row of rooms the scan was not asked to read leads from outdoors into the guest's room by a door that has no door back. A way the
    /// check could not follow may be there, so the use is not assessed and says why, whether the way inside was cut before or by the selected
    /// mod; the scan that reads those rooms says what stands on it. No repair is named by either, in the result, the saved result or the page.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void A_way_in_through_rooms_not_read_by_a_door_with_none_back_leaves_the_use_open(bool cutByMod, bool porch)
    {
        var (den, _, target, guest) = WriteOutdoors(cutByMod, porch, leads: true, row: 3);
        Assert.Equal("NotAssessed OutdoorLegUnmeasured, 0 repairs", Short(Row(Scan("all").Uses, target, guest)));
        foreach (bool reused in new[] { false, true })
        {
            var scan = Scan("one", Saved(["--cells", den]));
            Assert.Equal(reused, scan.Reused[den]);
            var one = Row(scan.Uses, target, guest);
            Assert.Equal("NotAssessed RoomNotScanned, 0 repairs", Short(one));
            Assert.Equal("Bw2Shed", one.Outcome.Reason!.Parts["place"]);
            Assert.Null(one.Search);
            Assert.DoesNotContain(scan.Uses, u => u.Outcome.Kind == AccessOutcomeKind.Lost || u.Repairs.Count > 0);
            string page = File.ReadAllText(At("one", "npc-access.md"));
            Assert.Contains("| outcome NotAssessed | 1 |", page); Assert.DoesNotContain("| outcome Lost |", page);
        }
    }

    /// <summary>The same door the other way about: from the guest's room out into the last of those rooms, and not back. The doors' records are read
    /// whether the rooms are or not, and they give no way in: what is lost stays lost, with its repair, however few rooms are scanned.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void A_door_that_only_leads_out_to_rooms_not_read_is_no_way_in(bool cutByMod, bool porch)
    {
        var (den, _, target, guest) = WriteOutdoors(cutByMod, porch, leads: true, row: 3, last: "out");
        foreach (var how in new string[][] { [], ["--cells", porch ? den + ",Bw2Porch" : den] })
            Assert.Equal(cutByMod ? "Lost , 1 repairs" : "AlreadyOutOfReachBefore , 0 repairs", Short(Row(Scan("scan", how).Uses, target, guest)));
    }

    /// <summary>A door in that brings the guest out where there is no walking ground is a way the check could not follow to its end: the use is
    /// not assessed and says so, or names the room on the way that was not read. Beside the ground by less than the check searches, the place it starts from is assumed, and
    /// a way that fails from there is not assessed either. A door that brings it out on ground that joins no
    /// other was followed: that ground does not lead to the target.</summary>
    [Theory]
    [InlineData("in off the ground", "", "NotAssessed NpcDoorArrivalOffNavmesh, 0 repairs")]
    [InlineData("in off the ground", "Bw2Den,Bw2Shed", "NotAssessed RoomNotScanned, 0 repairs")]
    [InlineData("in off the ground", "Bw2Den", "NotAssessed RoomNotScanned, 0 repairs")]
    [InlineData("in beside an island", "", "NotAssessed NpcDoorArrivalOffNavmesh, 0 repairs")]
    [InlineData("in beside an island", "Bw2Den,Bw2Shed", "NotAssessed RoomNotScanned, 0 repairs")]
    [InlineData("in beside an island", "Bw2Den", "NotAssessed RoomNotScanned, 0 repairs")]
    [InlineData("in on an island", "", "Lost , 1 repairs")]
    [InlineData("in on an island", "Bw2Den,Bw2Shed", "Lost , 1 repairs")]
    [InlineData("in on an island", "Bw2Den", "Lost , 1 repairs")]
    public void A_door_in_that_lands_off_the_walking_ground_is_not_passed_over(string last, string rooms, string says)
    {
        var (_, _, target, guest) = WriteOutdoors(true, false, leads: true, row: 3, last: last);
        Assert.Equal(says, Short(Row(Scan("scan", rooms == "" ? [] : ["--cells", rooms]).Uses, target, guest)));
    }

    /// <summary>A crate over the place a door brings the guest out at leaves a way open only where the ground there leads on to the target. A
    /// blocked landing on ground the guest walks anyway hides nothing: the loss was measured without it and is kept, and the
    /// blocked landing is said beside it. The first door from outdoors and every later one are judged alike.</summary>
    [Theory]
    [InlineData("in on the near side", "", "Lost , 1 repairs", false)]
    [InlineData("in on the near side", "Bw2Den,Bw2Shed", "Lost , 1 repairs", false)]
    [InlineData("in on the near side", "Bw2Den", "Lost , 1 repairs", false)]
    [InlineData("in under a crate on the near side", "", "Lost , 1 repairs", true)]
    [InlineData("in under a crate on the near side", "Bw2Den,Bw2Shed", "Lost , 1 repairs", true)]
    [InlineData("in under a crate on the near side", "Bw2Den", "Lost , 1 repairs", true)]
    [InlineData("in under a crate on the far side", "", "NotAssessed NpcStartObstructed, 0 repairs", false)]
    [InlineData("in under a crate on the far side", "Bw2Den,Bw2Shed", "NotAssessed RoomNotScanned, 0 repairs", false)]
    [InlineData("in under a crate on the far side", "Bw2Den", "NotAssessed RoomNotScanned, 0 repairs", false)]
    // the ground nearest to the crate leads nowhere, and either body stands on it; the ground that leads on lies well past it and is no landing
    [InlineData("in under a crate on an island", "", "Lost , 1 repairs", true)]
    [InlineData("in, midway under a crate on an island", "", "Lost , 1 repairs", true)]
    // with a beam over that ground only the generous body stands there, so which ground the guest comes to is not known: no loss, and nothing
    // settled, for the crate the guest comes out inside of
    [InlineData("in under a crate on an island, a beam over it", "", "NotAssessed NpcStartObstructed, 0 repairs", false)]
    [InlineData("in, midway under a crate on an island, a beam over it", "", "NotAssessed NpcStartObstructed, 0 repairs", false)]
    public void A_blocked_landing_hides_no_loss_its_ground_has_no_part_in(string last, string rooms, string says, bool noted)
    {
        var (_, _, target, guest) = WriteOutdoors(true, false, leads: true, row: 3, last: last);
        if (last.Contains("on an island", StringComparison.Ordinal)) IslandPremise(last);
        string[] how = rooms == "" ? [] : ["--cells", rooms];
        var row = Row(Scan("scan", Saved(how)).Uses, target, guest);
        Assert.Equal(says, Short(row));
        if (noted) Assert.StartsWith("An NPC coming through Bw2LoadDoor", Assert.Single(row.Notes)); else Assert.Empty(row.Notes);
        string page = File.ReadAllText(At("scan", "npc-access.md"));
        Assert.Equal(noted, page.Contains("## Seen beside a lost use", StringComparison.Ordinal));
        if (noted) Assert.Contains(row.Notes[0], page);
        // a second scan of the same rooms, from the saved results where they are used, says the same
        Assert.Equal(AccessJson.Write(row), AccessJson.Write(Row(Scan("scan", Saved(how)).Uses, target, guest)));
    }

    /// <summary>A use named for an actor not known to be a person is not judged: the page and the result say why and offer no repair, in a first scan
    /// and in a second from the saved results. The mod's cut would be a person's loss with a repair. A room with a cause search in it is always
    /// judged again, so the uncut room is the one that shows a reuse.</summary>
    [Theory]
    [InlineData("creature", true, "NotAssessed NpcNotAPerson, 0 repairs", 0, 0, 1, "a creature, for ")]
    [InlineData("creature", false, "NotAssessed NpcNotAPerson, 0 repairs", 0, 0, 1, "a creature, for ")]
    [InlineData("no race", true, "NotAssessed NpcKindUnread, 0 repairs", 0, 1, 0, "names no race")]
    [InlineData("no race", false, "NotAssessed NpcKindUnread, 0 repairs", 0, 1, 0, "names no race")]
    [InlineData("race not read", true, "NotAssessed NpcKindUnread, 0 repairs", 0, 1, 0, "No plugin of this load order defines the race")]
    [InlineData("person", true, "Lost , 1 repairs", 1, 0, 0, null)]
    public void A_use_named_for_no_known_person_is_not_judged_first_or_from_the_saved_results(string who, bool cutByMod, string row, int npcs, int unread, int creatures, string? says)
    {
        var (den, _, target, guest) = WriteOutdoors(cutByMod, false, row: 3, who: who);
        var said = new List<string>();
        foreach (bool second in new[] { false, true })
        {
            var scan = Scan("who", Saved(["--cells", den]));
            var u = Row(scan.Uses, target, guest);
            Assert.Equal(row, Short(u));
            Assert.Equal((npcs, unread, creatures), (u.SpeaksFor, u.SpeaksForNotRead, u.CreaturesNotJudged));
            if (says is not null) Assert.Contains(says, File.ReadAllText(At("who", "npc-access.md")));
            bool searched = scan.Uses.Any(x => x.Cell == den && x.Search is not null);
            if (!cutByMod) Assert.False(searched);
            Assert.Equal(second && !searched, scan.Reused[den]);
            said.Add(AccessJson.Write(u));
        }
        Assert.Equal(said[0], said[1]);
    }

    /// <summary>What the check is given of a crate on an island, read from the disk as the check reads it: the guest comes out where no body starts;
    /// the generous body's nearest ground is the island, which joins no other; the ground that leads on lies more than a raster step past it.
    /// The beam alone decides whether the strict body's nearest ground is the island too.</summary>
    void IslandPremise(string last)
    {
        bool midway = last.StartsWith("in, midway", StringComparison.Ordinal), beam = last.EndsWith("a beam over it", StringComparison.Ordinal);
        var opener = new npcaccessprobe::HarnessShared.AccessMo2ArmOpener(Profile, At("game"), ProbeArmOpen.Layout.Of(At("instance"), At("game")), At("premise"), _ => { });
        using var source = npcaccessprobe::HarnessShared.AccessRealScenes.ForEvaluation(npcaccessprobe::HarnessShared.AccessArmOrders.Read(At("arm-orders.json")), opener, null, null);
        IAccessArmView view = source.Build(AccessArms.Combined, []).View!;
        string cell = view.Cells.Single(c => view.Place(c) == (midway ? "Bw2Shed1" : "Bw2Den"));
        var at = view.Arrivals(cell).Single(a => a.Point.X == (midway ? 64 : 800) && a.Point.Y == (midway ? 256 : 440)).Point;
        var g = new AccessNpcGround(view.Scene(cell)!, AccessCalibration.ReadFile(AccessCalibrationTests.TestPath("test-measured.json"), allowTest: true));
        var strict = g.NearestStanding(at, AccessPass.Strict); var generous = g.NearestStanding(at, AccessPass.Generous);
        float Away(IEnumerable<int> of) => of.Min(k => Vector3.Distance(g.Samples[k].P, at));
        string found = $"strict {strict.Count} from {Away(strict)}, generous {generous.Count} from {Away(generous)}, both {strict.Intersect(generous).Count()}";
        Assert.Empty(g.StartAt(at, AccessPass.Strict));
        Assert.True(strict.Intersect(generous).Any() != beam, found);
        // the ground that leads on, by either body: to the target, or to the next door
        var on = Enumerable.Range(0, g.Samples.Count).Where(k => Vector2.Distance(new(g.Samples[k].P.X, g.Samples[k].P.Y), midway ? new(448, 256) : new(800, 256)) <= AccessNpcGround.Step).ToHashSet();
        Assert.NotEmpty(on);
        foreach (int k in generous) Assert.Empty(g.StoppersAt(g.Samples[k].P, AccessPass.Generous));
        if (beam) Assert.All(generous, k => Assert.NotEmpty(g.StoppersAt(g.Samples[k].P, AccessPass.Strict)));
        Assert.False(g.Reach(generous, AccessPass.Generous).Overlaps(on), "the island leads on");
        if (!beam) return;
        Assert.True(Away(strict) > Away(generous) + AccessNpcGround.Step, found);
        Assert.True(g.Reach(strict, AccessPass.Strict).Overlaps(on), "the ground past the island does not lead on");
    }

    static string Short(AccessUseResult u) => $"{u.Outcome.Kind} {u.Outcome.Reason?.Code}, {u.Repairs.Count} repairs";

    /// <summary>Two rooms far behind an outdoor door are joined, and nothing in the guest's room or in a room joined to it changes: a way outdoors
    /// may now lead to the target, so the saved answer no longer holds, and it holds again when they are parted.</summary>
    [Fact]
    public void Two_rooms_joined_behind_an_outdoor_door_make_the_guests_room_judged_again()
    {
        var said = new List<(AccessOutcomeKind, NotAssessedCode?)>();
        foreach (bool broken in new[] { true, false, true })
        {
            var (den, _, target, guest) = WriteOutdoors(false, false, leads: true, broken: broken);
            var fresh = Scan("fresh", Evaluated); var saved = Scan("out", Saved(Evaluated));
            Assert.Equal(Told(fresh.Uses, den), Told(saved.Uses, den));
            said.Add((Answer(saved.Uses, target, guest).Kind, Answer(saved.Uses, target, guest).Reason?.Code));
            Assert.Equal(said.Count == 3, saved.Reused[den]);
        }
        Assert.Equal([(AccessOutcomeKind.AlreadyOutOfReachBefore, null), (AccessOutcomeKind.NotAssessed, NotAssessedCode.DoorFollowDepth), (AccessOutcomeKind.AlreadyOutOfReachBefore, null)], said);
    }

    /// <summary>Weighing every room for a way outdoors, the slow run the check is compared with, may say less of a use than the check does.</summary>
    [Fact]
    public void Weighing_every_room_for_a_way_outdoors_is_another_answer_for_the_same_rooms()
    {
        var (den, _, target, guest) = WriteOutdoors(false, false);
        var check = Scan("check", Evaluated).Uses; var every = Scan("every", [.. Evaluated, "--every-room-outdoors"]).Uses;
        Assert.Equal(check.Select(u => (u.Use, u.Cell)), every.Select(u => (u.Use, u.Cell)));
        Assert.NotEqual(Told(check, den), Told(every, den));
        Assert.Equal((AccessOutcomeKind.AlreadyOutOfReachBefore, null), (Answer(check, target, guest).Kind, Answer(check, target, guest).Reason?.Code));
        Assert.Equal((AccessOutcomeKind.NotAssessed, NotAssessedCode.DoorFollowDepth), (Answer(every, target, guest).Kind, Answer(every, target, guest).Reason?.Code));
    }

    /// <summary>What a run that weighs or walks otherwise than the check says is neither saved nor taken from what the check saved.</summary>
    [Theory] [InlineData("--every-room-outdoors")] [InlineData("--no-room-table")]
    public void A_run_the_check_is_compared_with_takes_no_part_in_the_saved_results(string option)
    {
        WriteOutdoors(false, false);
        var refused = Assert.Throws<Xunit.Sdk.TrueException>(() => Scan("out", [.. Saved(Evaluated), option]));
        Assert.Contains($"exit 2: npcaccessprobe could not finish: {option} is a run the check's answers are compared with, so it neither uses nor saves results; leave out --saved-results", refused.Message);
        Assert.False(Directory.Exists(At(Store)));
    }

    /// <summary>A run asked to compare the room tables with the walks that would compare none of the uses, or only some of them, is refused,
    /// each by its own name.</summary>
    [Theory]
    [InlineData("--budget", "--compare-walks compares nothing in a run that may stop at a budget; leave out --budget")]
    [InlineData("--saved-results", "--compare-walks compares only what this run checks, and a saved result is not checked; leave out --saved-results")]
    [InlineData("--inputs-only", "--compare-walks compares the answers of a check, and --inputs-only runs none; leave out one of them")]
    [InlineData("--rooms-only", "--compare-walks compares the answers of a check, and --rooms-only runs none; leave out one of them")]
    [InlineData("a room with no use", "nothing was compared: this scan holds no NPC use; name a room NPCs use something in, or leave out --compare-walks")]
    public void Comparing_the_walks_is_refused_where_it_would_leave_uses_out(string with, string says)
    {
        WriteOutdoors(false, false, loft: true);
        string[] how = with switch { "--budget" => [.. Evaluated, "--budget", "100000"], "--saved-results" => Saved(Evaluated), "a room with no use" => ["--cells", "Bw2Loft"], _ => [.. Evaluated, with] };
        if (with == "--saved-results")
        {
            // every room of this scan has a saved result that would be used, so none would be compared
            Scan("out", how);
            Assert.All(Scan("out", how).Reused.Values, Assert.True);
        }
        if (with == "a room with no use") Assert.Empty(Scan("alone", how).Uses);
        var ended = Record.Exception(() => Run("--check", "cmp", ["--diagnostic-calibration", "--compare-walks", .. how]));
        Assert.True(ended is not null, "the comparison was not refused");
        Assert.Contains($"exit 2: npcaccessprobe could not finish: {says}", ended.Message);
    }

    /// <summary>A comparison that is not refused covers every use, and says so.</summary>
    [Fact]
    public void Comparing_the_walks_covers_every_use()
    {
        WriteOutdoors(false, false);
        string said = Run("--check", "cmp", ["--diagnostic-calibration", "--compare-walks", .. Evaluated]);
        int uses = AccessJson.Read<AccessCheckResult>(File.ReadAllText(At("cmp", "npc-access.json")))!.Uses.Count;
        Assert.True(uses > 0);
        Assert.Contains($"room tables and walks compared for {uses} of {uses} uses: the same answers", said);
    }

    void OnDisk(Scene s, FixturePlugin sel, FixturePlugin? between = null)
    {
        foreach (var d in new[] { "instance", "game" }) if (Directory.Exists(At(d))) Directory.Delete(At(d), true);
        foreach (var d in new[] { At("game", "Data"), At("instance", "overwrite"), At("instance", "profiles", Profile) }) Directory.CreateDirectory(d);
        foreach (var (p, mod) in new[] { (s.F.Master, "BaseMod"), (between, "HidesMod"), (sel, "SelMod") }.Where(x => x.Item1 is not null).Select(x => (x.Item1!, x.Item2)))
        {
            Directory.CreateDirectory(At("instance", "mods", mod));
            File.Copy(s.Order.Paths[p.Key], At("instance", "mods", mod, p.FileName));
        }
        byte[] empty = EmptyModel();
        foreach (var model in s.F.Meshes.Keys)
        {
            string at = At("instance", "mods", "BaseMod", model.StartsWith("meshes", StringComparison.OrdinalIgnoreCase) ? model : Path.Combine("meshes", model));
            Directory.CreateDirectory(Path.GetDirectoryName(at)!);
            File.WriteAllBytes(at, Path.GetFileName(model).StartsWith($"box_{Crate}x{Crate}x{Crate}_", StringComparison.OrdinalIgnoreCase) ? CrateModel() : empty);
        }
        string[] names = between is null ? [s.F.Master.FileName, sel.FileName] : [s.F.Master.FileName, between.FileName, sel.FileName];
        string[] without = between is null ? ["BaseMod"] : ["HidesMod", "BaseMod"];
        File.WriteAllLines(At("instance", "profiles", Profile, "modlist.txt"), ["+SelMod", .. without.Select(x => "+" + x)]);
        File.WriteAllLines(At("instance", "profiles", Profile, "plugins.txt"), names.Select(n => "*" + n));
        File.WriteAllLines(At("instance", "profiles", Profile, "loadorder.txt"), names);
        void Order(string arm, string[] list, string[] mods) =>
            new CandidateFile(ConfigurationIdentity.CurrentSchema, arm, Profile, list, mods, [], CandidateFile.TextProvenance(new Dictionary<string, string> { ["arm"] = arm })).Write(At(arm + ".json"));
        Order(AccessArms.Combined, names, ["SelMod", .. without]);
        Order(AccessArms.WithoutSelection, names[..^1], without);
        new AccessArmOrders(AccessArmOrders.CurrentSchema, AccessArmOrders.InPlace, new(AccessArms.WithoutSelection, AccessArms.WithoutSelection + ".json"), new(AccessArms.Combined, AccessArms.Combined + ".json"),
                            [new AccessArmSelectionMod("SelMod", [sel.FileName], ["SelMod"])]).Write(At("arm-orders.json"));
    }

    /// <summary>A model file with nothing solid in it.</summary>
    const int Crate = 64;

    /// <summary>A model whose one solid is a box about its own place; every other model on the disk is empty.</summary>
    static byte[] CrateModel()
    {
        var f = new NiflySharp.NifFile();
        f.Create(new NiflySharp.NiVersion { FileVersion = NiflySharp.NiVersion.ToFile("20.2.0.7"), UserVersion = 12, StreamVersion = 100 }, withRootNode: true);
        var root = f.GetRootNodes().First();
        var body = new NiflySharp.Blocks.bhkRigidBody { Shape = new(f.AddBlock(new NiflySharp.Blocks.bhkBoxShape { Dimensions = new Vector3(Crate / 2f / 69.99125f) })) };
        var info = body.RigidBodyInfo_bRBCI2010;
        var inner = info.HavokFilter; inner.Layer_SL = NiflySharp.Enums.SkyrimLayer.SKYL_STATIC; info.HavokFilter = inner;
        body.RigidBodyInfo_bRBCI2010 = info;
        var outer = body.HavokFilter; outer.Layer_SL = NiflySharp.Enums.SkyrimLayer.SKYL_STATIC; body.HavokFilter = outer;
        root.CollisionObject = new(f.AddBlock(new NiflySharp.Blocks.bhkCollisionObject { Body = new(f.AddBlock(body)), Target = new(f.Blocks.IndexOf(root)) }));
        using var ms = new MemoryStream();
        Assert.Equal(0, f.Save(ms));
        return ms.ToArray();
    }

    static byte[] EmptyModel()
    {
        var f = new NiflySharp.NifFile();
        f.Create(new NiflySharp.NiVersion { FileVersion = NiflySharp.NiVersion.ToFile("20.2.0.7"), UserVersion = 12, StreamVersion = 100 }, withRootNode: true);
        using var ms = new MemoryStream();
        Assert.Equal(0, f.Save(ms));
        return ms.ToArray();
    }

    /// <summary>One run of the program, ended without an error, writing into an emptied folder; what it printed.</summary>
    string Run(string mode, string output, params string[] more)
    {
        if (output == Store) throw new ArgumentException("a scan's output is emptied first, so it cannot be the folder of saved results", nameof(output));
        if (Directory.Exists(At(output))) Directory.Delete(At(output), true);
        var start = new System.Diagnostics.ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (string a in new[] { typeof(npcaccessprobe::AccessNpcCheckRun).Assembly.Location,
            mode, "--arm-orders", At("arm-orders.json"), "--instance", At("instance"), "--profile", Profile, "--game", At("game"), "--output", At(output),
            "--calibration", AccessCalibrationTests.TestPath("test-measured.json"),
            "--primitive-solidity", Path.Combine(AccessTestCalibrationGuardTests.BuildData(), "primitive-solidity.json") }.Concat(more)) start.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(start)!;
        var said = p.StandardOutput.ReadToEndAsync(); var errors = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(TimeSpan.FromMinutes(5))) { p.Kill(true); Assert.Fail("the check did not end in five minutes"); }
        Assert.True(p.ExitCode == 0 && errors.Result == "", $"exit {p.ExitCode}: {errors.Result}\n{said.Result}");
        return said.Result;
    }

    /// <summary>One scan, ended without an error: its uses, and what became of each room (empty without saved results).</summary>
    (IReadOnlyList<AccessUseResult> Uses, IReadOnlyDictionary<string, bool> Reused) Scan(string output, params string[] more)
    {
        Run("--check", output, ["--diagnostic-calibration", .. more]);
        var result = AccessJson.Read<AccessCheckResult>(File.ReadAllText(At(output, "npc-access.json")))!;
        var reused = !File.Exists(At(output, "reuse.tsv")) ? new Dictionary<string, bool>()
            : File.ReadAllLines(At(output, "reuse.tsv")).Skip(1).Select(l => l.Split('\t')).ToDictionary(l => l[0], l => bool.Parse(l[2]));
        if (reused.Count > 0) Assert.All(File.ReadAllLines(At(output, "reuse.tsv")).Skip(1).Select(l => l.Split('\t')), l => AccessSavedResultsTests.Plain(l[6]));
        // the check's own work, room by room, holds no room whose saved result was used: such a room is not judged beside it
        Assert.DoesNotContain(result.SearchWork.Rooms, w => reused.GetValueOrDefault(w.Cell));
        return (result.Uses, reused);
    }

    /// <summary>Every use of <paramref name="room"/> with its answer and every reason, as the result file holds them.</summary>
    static string Told(IReadOnlyList<AccessUseResult> uses, string room) => string.Join("\n", uses.Where(u => u.Cell == room).Select(u => AccessJson.Write(u)));

    static AccessUseResult Row(IReadOnlyList<AccessUseResult> uses, string target, string guest) => uses.Single(u => u.Use.Target == target && u.Use.ActorOrClass == guest);
    static AccessOutcome Answer(IReadOnlyList<AccessUseResult> uses, string target, string guest) => Row(uses, target, guest).Outcome;

    /// <summary>What a row says of the change that would bring the use back: each repair, and whether and why the search
    /// stopped (how many undos it measured is work, and is not compared).</summary>
    static string Repair(IReadOnlyList<AccessUseResult> uses, string target, string guest)
    {
        var u = Row(uses, target, guest);
        return AccessJson.Write(new { u.Repairs, Complete = u.Search?.Complete, StoppedAt = u.Search?.StoppedAt, UntestedUndos = u.Search?.UntestedUndos });
    }

    static readonly string[] Evaluated = ["--evaluated-rooms"];
    const string Store = "saved";
    string[] Saved(string[] route) => [.. route, "--saved-results", At(Store)];

    /// <summary>The way out of Hall and in again is closed in Back, and nothing in Hall changes between the scans: Hall's saved answer no
    /// longer holds.</summary>
    [Fact]
    public void A_way_out_of_a_room_and_back_into_it_is_judged_again_when_the_room_behind_it_changes()
    {
        var (hall, back, target, guest) = Write(new Selected(700, true, false));
        var cold = Scan("cold", Saved(Evaluated));
        Assert.Equal(new[] { (hall, false), (back, false) }.Order(), cold.Reused.Select(p => (p.Key, p.Value)).Order());
        Assert.Equal(AccessOutcomeKind.Accessible, Answer(cold.Uses, target, guest).Kind);

        Write(new Selected(700, true, true));
        var fresh = Scan("fresh", Evaluated);
        Assert.Equal(AccessOutcomeKind.Lost, Answer(fresh.Uses, target, guest).Kind);
        var again = Scan("again", Saved(Evaluated));
        Assert.False(again.Reused[back]);
        Assert.Equal(AccessOutcomeKind.Lost, Answer(again.Uses, target, guest).Kind);
        Assert.Equal(Told(fresh.Uses, hall), Told(again.Uses, hall));
    }

    /// <summary>Back's saved result is used while Hall is judged again: Back is still a room of the scan, so the way through it is followed.</summary>
    [Fact]
    public void A_room_whose_saved_result_is_used_is_still_walked_through_when_another_room_is_judged_again()
    {
        var (hall, back, target, guest) = Write(new Selected(700, true, false));
        Scan("cold", Saved(Evaluated));
        Write(new Selected(720, true, false));
        var fresh = Scan("fresh", Evaluated);
        Assert.Equal(AccessOutcomeKind.Accessible, Answer(fresh.Uses, target, guest).Kind);
        var again = Scan("again", Saved(Evaluated));
        Assert.Equal((false, true), (again.Reused[hall], again.Reused[back]));
        Assert.Equal(Told(fresh.Uses, hall), Told(again.Uses, hall));
    }

    /// <summary>The selected mod changes nothing in Hall itself: Hall is still judged, since a walk of its own guest leads through Back,
    /// alone or after another room.</summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(1, 1)]   // Back is two doors from Hall each way: the longest way out and back the check follows, four doors
    public void A_room_is_judged_when_only_a_room_on_its_own_guests_way_out_and_back_changes(int mid, int mid2)
    {
        var (hall, _, target, guest) = Write(new Selected(null, false, true), mid, mid2);
        var all = Scan("all");
        Assert.Equal(AccessOutcomeKind.Lost, Answer(all.Uses, target, guest).Kind);
        var some = Scan("some", Evaluated);
        Assert.Equal(Told(all.Uses, hall), Told(some.Uses, hall));
    }

    /// <summary>The control: a room that hangs by one door on a room of that way is not on it, so a change there puts Hall's uses in no
    /// question.</summary>
    [Fact]
    public void A_room_beside_the_way_out_and_back_puts_no_other_room_in_question()
    {
        var (hall, back, _, _) = Write(new Selected(null, false, false, CellarCut: true), cellar: true);
        Assert.DoesNotContain(Scan("some", Evaluated).Uses, u => u.Cell == hall || u.Cell == back);
    }

    /// <summary>The way is cut in Back; Cellar hangs on Back's near part by its one door, so no way leads through it: the use is lost
    /// whether Cellar is judged in the scan, its saved result is used, or it is not one of the scan's rooms.</summary>
    [Theory]
    [InlineData("judged")]
    [InlineData("reused")]
    [InlineData("not in the scan")]
    public void A_room_no_way_leads_through_never_withholds_a_lost_use(string cellar)
    {
        bool changed = cellar != "not in the scan";
        if (cellar == "reused") { Write(new Selected(null, false, false, CellarCut: true), cellar: true); Scan("cold", Saved(Evaluated)); }
        var (hall, _, target, guest) = Write(new Selected(null, false, true, CellarCut: changed), cellar: true);
        var all = Scan("all");
        Assert.Equal(AccessOutcomeKind.Lost, Answer(all.Uses, target, guest).Kind);
        var fresh = Scan("fresh", Evaluated);
        Assert.Equal(AccessOutcomeKind.Lost, Answer(fresh.Uses, target, guest).Kind);
        // and the change a modder could undo is the same one, with nothing left untried in any of them
        Assert.NotEmpty(Row(all.Uses, target, guest).Repairs);
        Assert.Equal(Repair(all.Uses, target, guest), Repair(fresh.Uses, target, guest));
        // only a scan that read Cellar may say that no other change differs in the rooms behind the doors
        Assert.Equal(cellar == "not in the scan" ? (1, 0) : (0, 0), (Row(all.Uses, target, guest).Needed.Count, Row(fresh.Uses, target, guest).Needed.Count));
        // where that is not said because Cellar was not scanned, the result file says so and names it
        string? Told(string output) => System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(At(output, "npc-access.json")))!["uses"]!.AsArray()
            .Single(u => (string?)u!["use"]!["target"] == target && (string?)u["use"]!["actorOrClass"] == guest)!["search"]!["neededNotTold"]?.GetValue<string>();
        Assert.Null(Told("all"));
        Assert.Equal(cellar == "not in the scan" ? "Whether another change would do instead could not be told, because Bw1Cellar was not scanned." : null, Told("fresh"));
        if (cellar != "reused") return;
        var some = Scan("some", Saved(Evaluated));
        Assert.Equal([_cellar!], some.Reused.Where(p => p.Value).Select(p => p.Key));
        Assert.Equal(AccessJson.Write(Answer(fresh.Uses, target, guest)), AccessJson.Write(Answer(some.Uses, target, guest)));
        Assert.Equal(Repair(all.Uses, target, guest), Repair(some.Uses, target, guest));
        Assert.Empty(Row(some.Uses, target, guest).Needed);
    }

    /// <summary>The control: a room that was not scanned and that a way may lead through leaves the use open, and is named.</summary>
    [Fact]
    public void A_room_a_way_may_lead_through_still_leaves_the_use_open_when_it_was_not_scanned()
    {
        var (hall, _, target, guest) = Write(new Selected(null, false, true));
        var reason = Answer(Scan("hall", "--cells", hall).Uses, target, guest).Reason;
        Assert.Equal((NotAssessedCode.RoomNotScanned, "Bw1Back"), (reason?.Code, reason?.Parts["place"]));
    }

    /// <summary>A door is one record and may lead one way only. Cellar is not one of the scan's rooms: a way out of it into the part of Hall
    /// where the marker is leaves the use open and names Cellar, though no door there leads back; a door that only leads into Cellar is no
    /// way out, so the use is lost.</summary>
    [Theory]
    [InlineData("Cellar to Hall", true)]
    [InlineData("Cellar to Hall off the ground", true)]
    [InlineData("Cellar to outdoors", true)]
    [InlineData("Cellar to a door no plugin places", true)]
    [InlineData("outdoors to Cellar", false)]
    public void A_door_that_leads_one_way_only_is_a_way_in_that_direction_alone(string oneWay, bool open)
    {
        var (hall, back, target, guest) = Write(new Selected(null, false, true), cellar: true, oneWay: oneWay);
        // the truth first: with every room read, the way through Cellar is walked to its end
        Assert.Equal(oneWay == "Cellar to Hall" ? AccessOutcomeKind.Accessible : open ? AccessOutcomeKind.NotAssessed : AccessOutcomeKind.Lost, Answer(Scan("all").Uses, target, guest).Kind);
        // and Cellar is a room the walk comes to: with it left out and nothing said of its doors, it is what the use waits for
        var use = Answer(Scan("two", "--cells", $"{hall},{back}").Uses, target, guest);
        Assert.Equal(open ? (AccessOutcomeKind.NotAssessed, NotAssessedCode.RoomNotScanned, "Bw1Cellar") : (AccessOutcomeKind.Lost, (NotAssessedCode?)null, null),
                     (use.Kind, use.Reason?.Code, use.Reason?.Parts["place"]));
    }

    /// <summary>A way out and back of more doors than the rooms in question are searched along is not followed: when a room on it changes, Hall
    /// is judged all the same, and the use says that the way was not followed to its end, before the change and after it.</summary>
    [Fact]
    public void A_way_out_and_back_past_the_door_limit_leaves_the_use_open_and_says_so()
    {
        var (hall, _, target, guest) = Write(new Selected(null, false, true), 5, 5);
        var all = Answer(Scan("all").Uses, target, guest);
        Assert.Equal((AccessOutcomeKind.NotAssessed, NotAssessedCode.DoorFollowDepth), (all.Kind, all.Reason?.Code));
        var some = Scan("some", Evaluated).Uses;
        Assert.Contains(some, u => u.Use.Target == target && u.Use.ActorOrClass == guest);
        Assert.Equal(AccessJson.Write(all), AccessJson.Write(Answer(some, target, guest)));
        Scan("cold", Saved(Evaluated));
        var again = Scan("again", Saved(Evaluated));
        Assert.True(again.Reused[hall], string.Join(" | ", WhyAgain(hall, "again")));
        Assert.Equal(AccessJson.Write(all), AccessJson.Write(Answer(again.Uses, target, guest)));
    }

    /// <summary>The rooms of a one-way ring are on the way when the doors out to them and on from them are no more than the limit.</summary>
    [Theory]
    [InlineData(5, "BCDE", "")]
    [InlineData(6, "", "BCDEF")]
    public void A_way_out_and_back_is_followed_up_to_the_door_limit(int doors, string on, string beyond)
    {
        string[] rooms = Enumerable.Range(0, doors).Select(i => ((char)('A' + i)).ToString()).ToArray();
        var edges = rooms.Select((r, i) => new AccessDoorEdge(r, rooms[(i + 1) % doors], $"d{i}", null) { Far = $"f{i}" }).ToList();
        var fwd = edges.ToDictionary(e => e.From, e => new List<string> { e.To }); var rev = edges.ToDictionary(e => e.To, e => new List<string> { e.From });
        var found = new HashSet<string>();
        var past = AccessMeasuredSet.AddRoundWays(found, AccessMeasuredSet.RoundWays(edges), fwd, rev, "A", "A", 2 * 2 + 1);
        Assert.Equal((on, beyond), (string.Concat(found.Where(r => r != "A").Order()), string.Concat(past.Where(r => r != "A").Order())));
    }

    /// <summary>The guest stands in Loft, which no door joins to Hall. Loft's saved result is used while Hall is judged again: Loft is
    /// still a room of the scan, so what is said of the guest is what a scan that reads every room says.</summary>
    [Fact]
    public void A_room_whose_saved_result_is_used_is_a_room_of_the_scan_though_no_door_joins_it()
    {
        var (hall, _, target, guest) = Write(new Selected(700, false, false), loft: true);
        Scan("cold", Saved([]));
        Write(new Selected(720, false, false), loft: true);
        var fresh = Scan("fresh");
        Assert.Equal((AccessOutcomeKind.NotAssessed, NotAssessedCode.NpcRouteNotFound), (Answer(fresh.Uses, target, guest).Kind, Answer(fresh.Uses, target, guest).Reason?.Code));
        var again = Scan("again", Saved([]));
        Assert.False(again.Reused[hall]);
        Assert.Single(again.Reused, p => p.Value);
        Assert.Equal(Told(fresh.Uses, hall), Told(again.Uses, hall));
    }

    /// <summary>What is said of the guest in Hall rests on the room the guest stands in, though no door joins it to Hall and Hall's own
    /// records stay the same: with Loft among the scan's rooms or not, and with the walking ground under the guest or without it, a scan
    /// with saved results says what one without them says, whatever was saved before.</summary>
    [Theory]
    [InlineData("the list of rooms")]
    [InlineData("the ground under the guest")]
    public void A_saved_result_rests_on_the_room_the_guest_stands_in(string changes)
    {
        bool list = changes == "the list of rooms";
        var before = new List<string>(); var hits = new List<bool>();
        foreach (bool second in new[] { false, true, false })
        {
            var (hall, back, target, guest) = Write(new Selected(null, false, false, LoftCut: !list && second), loft: true);
            string[] rooms = !list ? [] : ["--cells", string.Join(",", second ? [hall, back, _loft!] : new[] { hall, back })];
            var fresh = Scan("fresh", rooms); var saved = Scan("kept", Saved(rooms));
            before.Add(AccessJson.Write(Answer(fresh.Uses, target, guest)));
            Assert.Equal(Told(fresh.Uses, hall), Told(saved.Uses, hall));
            hits.Add(saved.Reused[hall]);
            // nothing changed since: the saved results are used, and say the same
            var again = Scan("again", Saved(rooms));
            Assert.True(again.Reused[hall]);
            Assert.Equal(Told(fresh.Uses, hall), Told(again.Uses, hall));
        }
        Assert.NotEqual(before[0], before[1]);   // the scans without saved results do differ, so the comparison shows something
        Assert.Equal(before[0], before[2]);
        Assert.Equal([false, false, true], hits);   // the third scan has what the first one saved
    }

    /// <summary>A reason that names the guest's room, which was not scanned, names it as it is called now, also from a saved result.</summary>
    [Fact]
    public void A_saved_reason_names_a_room_by_the_name_it_has_now()
    {
        var hits = new List<bool>();
        foreach (var (renamed, name) in new[] { (false, "Bw1Loft"), (true, "Bw1Attic"), (false, "Bw1Loft") })
        {
            var (hall, back, target, guest) = Write(new Selected(null, false, false, LoftRenamed: renamed), loft: true);
            var scan = Scan("kept", Saved(["--cells", $"{hall},{back}"]));
            var saved = Answer(scan.Uses, target, guest);
            Assert.Equal((NotAssessedCode.RoomNotScanned, name), (saved.Reason!.Code, saved.Reason.Parts["place"]));
            hits.Add(scan.Reused[hall]);
        }
        Assert.Equal([false, false, true], hits);
    }

    /// <summary>A use left open for a room that was not scanned rests on that room's doors: when its door outdoors is gone, so is the reason,
    /// and the saved result is not used.</summary>
    [Fact]
    public void A_saved_result_rests_on_the_doors_of_a_room_that_was_not_scanned()
    {
        var hits = new List<bool>();
        foreach (var (way, kind) in new[] { ("Cellar to outdoors", AccessOutcomeKind.NotAssessed), ("outdoors to Cellar", AccessOutcomeKind.AlreadyOutOfReachBefore), ("Cellar to outdoors", AccessOutcomeKind.NotAssessed) })
        {
            // the way through Back was shut before the mod too, so no use is lost and nothing else makes a room be judged again
            var (hall, back, target, guest) = Write(new Selected(null, false, false), cellar: true, oneWay: way, shut: true);
            string[] rooms = ["--cells", $"{hall},{back}"];
            var fresh = Scan("fresh", rooms); var saved = Scan("kept", Saved(rooms));
            Assert.Equal(kind, Answer(fresh.Uses, target, guest).Kind);
            Assert.Equal(Told(fresh.Uses, hall), Told(saved.Uses, hall));
            hits.Add(saved.Reused[hall]);
        }
        Assert.Equal([false, false, true], hits);   // the third scan has what the first one saved
    }

    /// <summary>keys.json says what each saved room's key names beyond the room, and what making the keys read: the homes of the named NPCs once
    /// per setup, however many rooms there are, and the rest once per room and setup.</summary>
    [Theory]
    [InlineData("the guest's room is not scanned")]
    [InlineData("the guest's room is scanned")]
    [InlineData("a room beside the guest's is not scanned")]
    public void The_file_of_keys_names_the_other_rooms_of_each_key_and_counts_what_was_read_for_them(string what)
    {
        bool cellar = what == "a room beside the guest's is not scanned", asked = what == "the guest's room is scanned";
        var (hall, back, _, _) = Write(new Selected(null, false, false), loft: !cellar, cellar: cellar);
        string[] rooms = asked ? [hall, back, _loft!] : [hall, back];
        foreach (bool again in new[] { false, true })
        {
            var scan = Scan("out", Saved(["--cells", string.Join(",", rooms)]));
            Assert.Equal(rooms.Order(), scan.Reused.Where(p => p.Value == again).Select(p => p.Key).Order());
            var keys = Keys("out");
            string[] Names(string room, string list) => keys["rooms"]!.AsArray().Single(r => (string?)r!["room"] == room)![list]!.AsArray().Select(x => (string)x!).ToArray();
            int Elsewhere(string room) => (int)keys["rooms"]!.AsArray().Single(r => (string?)r!["room"] == room)!["homesElsewhere"]!;
            Assert.Equal(rooms.Order(), keys["rooms"]!.AsArray().Select(r => (string)r!["room"]!).Order());
            Assert.Equal(asked ? new[] { back, _loft! }.Order() : [back], Names(hall, "otherRooms").Order());
            Assert.Equal(cellar ? [_cellar!] : asked ? [] : [_loft!], Names(hall, "doorsOf"));
            // Back has no use named for an NPC: its key names the room judged with it alone
            Assert.Equal(([hall], []), (Names(back, "otherRooms"), Names(back, "doorsOf")), PairComparer.Of);
            Assert.Equal((cellar ? 0 : 1, 0), (Elsewhere(hall), Elsewhere(back)));
            int Work(string count) => (int)keys["work"]![count]!;
            // three setups: with the selected mod, without it, and with it as the only selected one
            Assert.Equal((3, 3, 1, 3 * rooms.Length, asked ? 0 : 1),
                         (Work("baseSetups"), Work("namedHomesReads"), Work("namedHomes"), Work("roomInputsWritten"), Work("roomsOutsideTheScan")));
            foreach (string room in rooms)
            {
                string[] stored = StoredParts(room);
                Assert.Equal((stored.Length, stored.Length), Parts(keys, room));
                Assert.Equal((room == _loft ? 1 : Models) + RunParts + 3 * (1 + Names(room, "otherRooms").Length) + Names(room, "doorsOf").Length, stored.Length);
            }
        }
    }

    /// <summary>What a key of these rooms holds beside its rooms: the two builds, the calibration, the marker table and the options; and the
    /// model files Hall and the rooms beside it place: Hall's floor, the floor of every other room, and the door. Loft has a floor alone.</summary>
    const int RunParts = 5, Models = 3;

    /// <summary>The first scan asks for a setup no key named yet, the mod with its masters alone: the key saved holds more parts than the one
    /// looked up. The next scan changes nothing: it looks up the key that was saved, uses it, and counts it the same.</summary>
    [Fact]
    public void The_parts_of_a_saved_key_are_counted_as_saved_when_the_check_asked_for_another_setup()
    {
        // Loft has no door and its ground was cut before the mod, which places a marker behind the cut: only the mod with its masters alone
        // can tell whether that marker was ever within the guest's reach
        Write(new Selected(null, false, false, LoftMark: true), loft: true, loftSplit: true);
        string room = _loft!;
        var seen = new List<(int? AtLookup, int? Saved)>(); var kept = new List<string>(); var written = new List<int>();
        foreach (bool again in new[] { false, true })
        {
            var scan = Scan("out", Saved(Evaluated));
            Assert.Equal([(room, again)], scan.Reused.Select(p => (p.Key, p.Value)));
            Assert.Contains(scan.Uses, u => u.Cell == room && u.Outcome.Kind == AccessOutcomeKind.OutOfReachWithItsMastersAlone);
            string[] stored = StoredParts(room);
            Assert.Equal([$"inputs>ii:selmod>{room}"], stored.Where(p => p.StartsWith("inputs>ii:", StringComparison.Ordinal)));
            seen.Add(Parts(Keys("out"), room)); kept.Add(string.Join("; ", stored));
            written.Add((int)Keys("out")["work"]!["roomInputsWritten"]!);
            Assert.Equal(stored.Length, seen[^1].Saved);
        }
        Assert.Equal(kept[0], kept[1]);
        // looked up at first: five parts of the run, Loft's inputs in three setups and its one model; the setup asked for adds Loft's inputs
        // and that model in it
        Assert.Equal([(9, 11), (11, 11)], seen);
        // the mod with its masters alone is the whole order here, the same reading as the combined setup, so its inputs are written with that one's
        Assert.Equal([3, 3], written);
    }

    System.Text.Json.Nodes.JsonNode Keys(string output)
    {
        Assert.True(File.Exists(At(output, "keys.json")), "the scan wrote no keys.json");
        return System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(At(output, "keys.json")))!;
    }
    static (int? AtLookup, int? Saved) Parts(System.Text.Json.Nodes.JsonNode keys, string room)
    {
        var r = keys["rooms"]!.AsArray().Single(x => (string?)x!["room"] == room)!;
        return ((int?)r["partsAtLookup"], (int?)r["partsSaved"]);
    }

    /// <summary>The names of the parts of a room's one saved key, read from the file itself.</summary>
    /// <summary>What reuse.tsv says of a room judged again: the sentence, and the parts of the key beside it.</summary>
    string[] WhyAgain(string room, string output = "out") => File.ReadAllLines(At(output, "reuse.tsv")).Select(l => l.Split('\t')).Single(l => l[0] == room)[6..];

    string[] StoredParts(string room) => Assert.Single(StoredFiles(room));

    /// <summary>The names of the parts of every saved result of a room.</summary>
    string[][] StoredFiles(string room) => [.. Directory.GetFiles(AccessSavedResults.FolderOf(At(Store), room), "*.json").Select(PartsIn)];

    static string[] PartsIn(string file)
    {
        var body = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!["body"]!.GetValue<string>())!;
        return body["parts"]!.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal).ToArray();
    }

    sealed class PairComparer : IEqualityComparer<(string[], string[])>
    {
        public static readonly PairComparer Of = new();
        public bool Equals((string[], string[]) x, (string[], string[]) y) => x.Item1.SequenceEqual(y.Item1) && x.Item2.SequenceEqual(y.Item2);
        public int GetHashCode((string[], string[]) x) => 0;
    }

    /// <summary>footprint.md and rooms.tsv say of each room whether it is selected for the check, and what became of it in this run: a room is
    /// said to be checked only when it was. A run asked for the rooms alone, one stopped by its time limit before a room, and one that used a
    /// saved result did not check that room.</summary>
    [Fact]
    public void The_footprint_says_what_became_of_each_room_and_never_calls_a_room_checked_that_was_not()
    {
        // Hall and Back differ and are selected; Cellar, behind Back's door, is in question for the player only
        var (hall, back, _, _) = Write(new Selected(700, true, false), cellar: true);
        (string Hall, string Back, string Cellar) States(string output)
        {
            var lines = File.ReadAllLines(At(output, "rooms.tsv")).Select(l => l.Split('\t')).ToList();
            Assert.Equal(["room", "place", "in closure", "NPC check", "why selected or screened", "differing units", "NPC uses", "player uses", "selected for the NPC check", "in this run"], lines[0]);
            string Of(string room, bool selected) { var l = lines.Single(x => x[0] == room); Assert.Equal(selected.ToString(), l[8]); return l[9]; }
            return (Of(hall, true), Of(back, true), Of(_cellar!, false));
        }
        string[] Page(string output) => File.ReadAllLines(At(output, "footprint.md"));
        string Counts(string output) => Page(output).Single(l => l.StartsWith("| of the selected rooms: ", StringComparison.Ordinal)).Split('|')[2].Trim();
        const string Only = "**Footprint only.** No room was checked for this page. It was written before the check, and the run was asked for the rooms alone or ended before its check did.";

        // no check runs: nothing on the page may say that a room was judged
        Run("--check", "out", "--diagnostic-calibration", "--evaluated-rooms", "--rooms-only");
        Assert.Empty(Page("out").Where(l => l.Contains("judged", StringComparison.Ordinal)));
        Assert.Equal(("footprint only", "footprint only", "-"), States("out"));
        Assert.Contains(Only, Page("out"));
        Assert.Equal("0; 0; 0; 0; 2", Counts("out"));

        Scan("out", [.. Evaluated, "--budget", "0.000001"]);
        Assert.Equal(("footprint only", "footprint only", "-"), States("out"));
        Assert.Equal("0; 0; 0; 0; 2", Counts("out"));

        Scan("out", Saved(Evaluated));
        Assert.Equal(("checked", "checked", "-"), States("out"));
        Assert.Equal("2; 0; 0; 0; 0", Counts("out"));
        Assert.DoesNotContain(Only, Page("out"));
        // a use's cause is searched for in the check, so its seconds are in the check's
        Assert.Contains("Not in these figures: the player check, which is not part of this program. The seconds of the NPC check include its search for what causes a lost use.", Page("out"));

        string Reused(string room) => $"reused: saved {File.GetLastWriteTime(Assert.Single(Directory.GetFiles(AccessSavedResults.FolderOf(At(Store), room), "*.json"))):yyyy-MM-dd HH:mm}";
        Scan("out", Saved(Evaluated));
        Assert.Equal((Reused(hall), Reused(back), "-"), States("out"));
        Assert.Equal("0; 0; 2; 0; 0", Counts("out"));
        Assert.DoesNotContain(Page("out"), l => l.Contains("judged", StringComparison.Ordinal));

        string kept = Reused(back);
        Write(new Selected(720, true, false), cellar: true);
        Scan("out", Saved(Evaluated));
        Assert.Equal(("checked", kept, "-"), States("out"));
        Assert.Equal("1; 0; 1; 0; 0", Counts("out"));
    }

    /// <summary>The table of the changes put back names the change that is needed, or says why that is not told.</summary>
    [Fact]
    public void The_table_of_changes_put_back_says_why_a_change_is_not_called_needed()
    {
        var (hall, back, _, _) = Write(new Selected(null, false, true), cellar: true);
        Run("--undo-cost", "part", "--cells", $"{hall},{back}");
        Assert.Equal(["Whether another change would do instead could not be told, because Bw1Cellar was not scanned."], Needed("part"));

        // the cells of the column "needed" of the uses Hall's guest lost
        string[] Needed(string output) => File.ReadAllLines(At(output, "undo.md")).SkipWhile(l => l != "## Lost uses").Skip(4).TakeWhile(l => l.StartsWith("| ", StringComparison.Ordinal))
            .Where(l => l.StartsWith("| Bw1Hall ", StringComparison.Ordinal)).Select(l => l.Split('|')[5].Trim()).ToArray();
    }

    /// <summary>The way stays cut in Back while only Cellar, off the way, changes, or changes back, or nothing does: what a scan with saved
    /// results says of the lost use, its repairs, what every repair holds and what is needed is what a scan without them says. Whether Back's
    /// change is the one needed rests on Cellar too.</summary>
    [Fact]
    public void The_repairs_of_a_lost_use_follow_a_change_in_a_room_off_the_way()
    {
        var needed = new List<int>();
        foreach (bool cellarCut in new[] { false, true, false, false })
        {
            var (hall, _, target, guest) = Write(new Selected(null, false, true, CellarCut: cellarCut), cellar: true);
            var fresh = Scan("fresh"); var saved = Scan("again", Saved([]));
            Assert.Equal(AccessOutcomeKind.Lost, Answer(fresh.Uses, target, guest).Kind);
            Assert.Equal(Told(fresh.Uses, hall), Told(saved.Uses, hall));
            needed.Add(Row(saved.Uses, target, guest).Needed.Count);
            Assert.DoesNotContain(true, saved.Reused.Values);
            Assert.True(needed.Count == 1 || Directory.EnumerateFiles(At(Store), "*.json", SearchOption.AllDirectories).Any());
        }
        Assert.Equal([1, 0, 1, 1], needed);
        // every room of this scan is joined to Hall by doors, so all are judged again with it
        Assert.DoesNotContain(true, Scan("last", Saved([])).Reused.Values);
        // the same for the rooms an evaluation puts in question, twice over the same inputs: Hall is judged each time (a lost use is
        // searched for its cause again) and Cellar is reused
        var (room, _, to, who) = Write(new Selected(700, false, true, CellarMark: true), cellar: true);
        var once = Scan("fresh", Evaluated);
        Assert.Equal(AccessOutcomeKind.Lost, Answer(once.Uses, to, who).Kind);
        Scan("cold", Saved(Evaluated));
        var twice = Scan("again", Saved(Evaluated));
        Assert.False(twice.Reused[room]);
        Assert.True(twice.Reused[_cellar!], string.Join(" | ", WhyAgain(_cellar!, "again")));
        Assert.Equal([_cellar!], twice.Reused.Where(p => p.Value).Select(p => p.Key));
        Assert.Contains(twice.Reused, p => p.Value && twice.Uses.Any(u => u.Cell == p.Key));   // and it has uses that could have been judged
        Assert.Equal(Told(once.Uses, room), Told(twice.Uses, room));
    }

    /// <summary>The rooms on a way out of a room by one door and back by another, over small door graphs: each door as from-to:its name, with the
    /// door it leads to after a comma where that is not the one of the same number.</summary>
    [Theory]
    [InlineData("A-B:1 A-B:2", "A:B B:A")]                                       // two doors to one room
    [InlineData("A-B:1", "")]                                                   // one door, out and back through itself
    [InlineData("A-B:1 B-A:1',1", "")]                                          // the same door taken from each side
    [InlineData("A-B:1 B-C:2 C-D:3", "")]                                       // a chain
    [InlineData("A-B:1,x A-C:1,y", "")]                                        // one door that leads to B in one load order and to C in the other
    [InlineData("A-B:1,x A-C:1,y B-C:2", "A:BC B:AC C:AB")]                      // the same, with B and C joined: a way over both load orders
    [InlineData("A-B:1 B-C:2 C-A:3 B-D:4", "A:BC B:AC C:AB")]                      // D hangs on B
    [InlineData("A-o:1 o-C:2 C-A:3 o-D:4", "A:C C:A")]                            // through outdoors; D's only door is outdoors
    [InlineData("A-o:1 A-o:2 o-D:3", "A:")]                                      // two doors outdoors: no room between
    [InlineData("A-B:1 A-B:2 B-C:3 B-C:4", "A:B B:AC C:B")]                        // two rings that share only B
    public void The_rooms_on_a_way_out_and_back_are_those_no_single_door_or_room_cuts_off(string doors, string expected)
    {
        static string Place(string x) => x == "o" ? AccessDoorEdge.Outside : x;
        var round = AccessMeasuredSet.RoundWays(doors.Split(' ').Select(d => (From: d[..1], To: d[2..3], Doors: d[4..].Split(',')))
            .Select(d => new AccessDoorEdge(Place(d.From), Place(d.To), d.Doors[0], null) { Far = d.Doors.Length > 1 ? d.Doors[1] : d.Doors[0] + "'" }));
        Assert.Equal(expected, string.Join(" ", round.Where(p => p.Key != AccessDoorEdge.Outside).OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => $"{p.Key}:{string.Concat(p.Value.Order(StringComparer.Ordinal))}")));
    }
}
