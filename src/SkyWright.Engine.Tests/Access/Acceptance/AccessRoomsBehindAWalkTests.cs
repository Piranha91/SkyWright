extern alias npcaccessprobe;

using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Core;
using SkyWright.Engine.Tests.Access.Contracts;
using SkyWright.TestKit;
using Xunit;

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

    void OnDisk(Scene s, FixturePlugin sel)
    {
        foreach (var d in new[] { "instance", "game" }) if (Directory.Exists(At(d))) Directory.Delete(At(d), true);
        foreach (var d in new[] { At("game", "Data"), At("instance", "overwrite"), At("instance", "profiles", Profile) }) Directory.CreateDirectory(d);
        foreach (var (p, mod) in new[] { (s.F.Master, "BaseMod"), (sel, "SelMod") })
        {
            Directory.CreateDirectory(At("instance", "mods", mod));
            File.Copy(s.Order.Paths[p.Key], At("instance", "mods", mod, p.FileName));
        }
        byte[] empty = EmptyModel();
        foreach (var model in s.F.Meshes.Keys)
        {
            string at = At("instance", "mods", "BaseMod", model.StartsWith("meshes", StringComparison.OrdinalIgnoreCase) ? model : Path.Combine("meshes", model));
            Directory.CreateDirectory(Path.GetDirectoryName(at)!);
            File.WriteAllBytes(at, empty);
        }
        string[] names = [s.F.Master.FileName, sel.FileName];
        File.WriteAllLines(At("instance", "profiles", Profile, "modlist.txt"), ["+SelMod", "+BaseMod"]);
        File.WriteAllLines(At("instance", "profiles", Profile, "plugins.txt"), names.Select(n => "*" + n));
        File.WriteAllLines(At("instance", "profiles", Profile, "loadorder.txt"), names);
        void Order(string arm, string[] list, string[] mods) =>
            new CandidateFile(ConfigurationIdentity.CurrentSchema, arm, Profile, list, mods, [], CandidateFile.TextProvenance(new Dictionary<string, string> { ["arm"] = arm })).Write(At(arm + ".json"));
        Order(AccessArms.Combined, names, ["SelMod", "BaseMod"]);
        Order(AccessArms.WithoutSelection, names[..1], ["BaseMod"]);
        new AccessArmOrders(AccessArmOrders.CurrentSchema, AccessArmOrders.InPlace, new(AccessArms.WithoutSelection, AccessArms.WithoutSelection + ".json"), new(AccessArms.Combined, AccessArms.Combined + ".json"),
                            [new AccessArmSelectionMod("SelMod", [sel.FileName], ["SelMod"])]).Write(At("arm-orders.json"));
    }

    /// <summary>A model file with nothing solid in it.</summary>
    static byte[] EmptyModel()
    {
        var f = new NiflySharp.NifFile();
        f.Create(new NiflySharp.NiVersion { FileVersion = NiflySharp.NiVersion.ToFile("20.2.0.7"), UserVersion = 12, StreamVersion = 100 }, withRootNode: true);
        using var ms = new MemoryStream();
        Assert.Equal(0, f.Save(ms));
        return ms.ToArray();
    }

    /// <summary>One run of the program, ended without an error, writing into an emptied folder.</summary>
    void Run(string mode, string output, params string[] more)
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
    }

    /// <summary>One scan, ended without an error: its uses, and what became of each room (empty without saved results).</summary>
    (IReadOnlyList<AccessUseResult> Uses, IReadOnlyDictionary<string, bool> Reused) Scan(string output, params string[] more)
    {
        Run("--check", output, ["--diagnostic-calibration", .. more]);
        var result = AccessJson.Read<AccessCheckResult>(File.ReadAllText(At(output, "npc-access.json")))!;
        var reused = !File.Exists(At(output, "reuse.tsv")) ? new Dictionary<string, bool>()
            : File.ReadAllLines(At(output, "reuse.tsv")).Skip(1).Select(l => l.Split('\t')).ToDictionary(l => l[0], l => bool.Parse(l[2]));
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
        Assert.True(again.Reused[hall]);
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
        Assert.Equal(AccessOutcomeKind.AlreadyOutOfReachBefore, Answer(fresh.Uses, target, guest).Kind);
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
            Assert.Equal([$"inputs ii:selmod {room}"], stored.Where(p => p.StartsWith("inputs ii:", StringComparison.Ordinal)));
            seen.Add(Parts(Keys("out"), room)); kept.Add(string.Join("; ", stored));
            written.Add((int)Keys("out")["work"]!["roomInputsWritten"]!);
            Assert.Equal(stored.Length, seen[^1].Saved);
        }
        Assert.Equal(kept[0], kept[1]);
        // looked up at first: five parts of the run, Loft's inputs in three setups and its one model; the setup asked for adds Loft's inputs
        // and that model in it
        Assert.Equal([(9, 11), (11, 11)], seen);
        Assert.Equal([4, 4], written);   // and nothing is written twice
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
    string[] StoredParts(string room)
    {
        string file = Assert.Single(Directory.GetFiles(AccessSavedResults.FolderOf(At(Store), room), "*.json"));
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
