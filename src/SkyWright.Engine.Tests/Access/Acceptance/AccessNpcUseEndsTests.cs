using System.Numerics;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Every NPC use in exactly one end state, with what ended its walk and what stands at a start no body can stand at (brief S3
// turn 10 item 1). The halls are flat and their numbers are worked by hand; an NPC's body is 22 u round its middle.

public class AccessNpcUseEndsTests
{
    static NpcUseEnd Of(Scene s, NpcUseEndsResult r, Func<NpcUseEnd, bool>? which = null) => Assert.Single(r.Ends, e => s.InFocus(e.Use.Use.Target) && (which?.Invoke(e) ?? true));
    static bool Named(NpcUseEnd e) => e.Use.Use.OriginOrPackage is not null;

    [Fact]
    public void Every_use_has_one_end_and_its_answer_is_the_checks_own()
    {
        var (s, _, _, strip) = StrandedHall.Build();
        using var _s = s;
        var input = s.Input(Cal.Test, [s.F.Master, strip]);
        var r = NpcAccessUseEnds.Run(input);
        var check = NpcAccessCheck.Run(input);
        Assert.Equal(check.Uses.Select(u => (u.Use, u.Outcome.Kind, u.Outcome.Step)), r.Ends.Select(e => (e.Use.Use, e.Use.Outcome.Kind, e.Use.Outcome.Step)));
        Assert.Equal(20, r.Ends.Count(e => e.State == NpcUseState.Lost));
    }

    [Fact]
    public void A_way_cut_in_the_walking_ground_ends_for_want_of_a_linked_way_and_the_earlier_setup_reaches()
    {
        // the squares from x 512 to 576 are gone: no solid is in the way, and the ground goes on at least 64 u further on
        var (s, _, _, strip) = StrandedHall.Build();
        using var _s = s;
        foreach (var e in NpcAccessUseEnds.Run(s.Input(Cal.Test, [s.F.Master, strip])).Ends.Where(e => e.State == NpcUseState.Lost))
        {
            Assert.Equal([NpcWalkEndKind.NoLinkedWay, NpcWalkEndKind.Reached], e.Walks.Select(w => w.Kind));
            Assert.InRange(e.Walks[0].Gap!.Value, 64, 128);
            Assert.Empty(e.Walks[0].Solids);
        }
    }

    /// <summary>Two halls of one chair each, the walking ground cut in both by one plugin.</summary>
    static (Scene S, FixtureRoom[] Halls, FixtureRef[] Chairs, FixturePlugin Strip) TwoHalls(string prefix)
    {
        var s = new Scene(prefix);
        var halls = new List<FixtureRoom>(); var chairs = new List<FixtureRef>(); var cut = new List<NavShape>();
        foreach (string name in new[] { "First", "Second" })
        {
            var hall = s.BuildHall(name);
            halls.Add(hall); chairs.Add(s.Chairs(hall, 1, 960, 960, 440)[0]);
            cut.Add(s.HallNavWithDoor((x, _) => x > 512 && x < 576));
        }
        var strip = s.F.Plugin("Strip");
        for (int i = 0; i < 2; i++) strip.Navmesh(halls[i], cut[i]);
        return (s, [.. halls], [.. chairs], strip);
    }

    static string Text(NpcUseEndsResult r) => string.Join("\n", r.Ends.Select(e => $"{e.Use.Use.Target} {e.State} " + string.Join(" | ", e.Walks.Select(w => $"{w.Setup} {w.Kind} {w.Starts}/{w.StartsWithGround} {w.Gap} {w.Solids.Count}"))))
                                                     + "\n" + string.Join("\n", r.Starts.Select(x => $"{x.Room} {x.Place.Kind} {x.Place.Start} {x.Place.Found}"));

    [Theory]
    [InlineData(true, true)]     // as a scan runs: each room's table is let go of when its last use is judged
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Every_use_keeps_both_its_walks_after_the_check_let_go_of_them_and_of_its_room(bool table, bool savedMoves)
    {
        var (s, halls, chairs, strip) = TwoHalls("Uea");
        using var _s = s;
        var input = s.Input(Cal.Test, [s.F.Master, strip]);
        var options = new NpcAccessOptions { Table = table, SavedMoves = savedMoves };
        var r = NpcAccessUseEnds.Run(input, options);
        foreach (var chair in chairs)
        {
            var e = Assert.Single(r.Ends, x => x.Use.Use.Target == chair.Key.ToString() && x.State == NpcUseState.Lost);
            Assert.Equal([NpcWalkEndKind.NoLinkedWay, NpcWalkEndKind.Reached], e.Walks.Select(w => w.Kind));
        }
        Assert.Equal(halls.Select(h => h.Cell.ToString()).Order(), r.Starts.Select(x => x.Room).Distinct().Order());
        Assert.Equal(Text(NpcAccessUseEnds.Run(input)), Text(r));
        // explaining changes no answer
        Assert.Equal(NpcAccessCheck.Answers(NpcAccessCheck.Run(input, options)), NpcAccessCheck.Answers(r.Result));
    }

    [Fact]
    public void A_use_left_out_of_the_run_has_no_end_and_one_the_budget_stopped_has_no_walk()
    {
        var (s, halls, chairs, strip) = TwoHalls("Ueb");
        using var _s = s;
        var input = s.Input(Cal.Test, [s.F.Master, strip]);
        var one = NpcAccessUseEnds.Run(input with { Cells = new HashSet<string> { halls[1].Cell.ToString() } });
        Assert.DoesNotContain(one.Ends, e => e.Use.Use.Target == chairs[0].Key.ToString());
        Assert.Equal(2, Assert.Single(one.Ends, e => e.Use.Use.Target == chairs[1].Key.ToString() && e.State == NpcUseState.Lost).Walks.Count);
        Assert.Equal([halls[1].Cell.ToString()], one.Starts.Select(x => x.Room).Distinct());
        var none = NpcAccessUseEnds.Run(input, new NpcAccessOptions { Budget = TimeSpan.Zero });
        Assert.Equal(none.Result.Uses.Count, none.Ends.Count);
        Assert.NotEmpty(none.Ends);
        Assert.All(none.Ends, e => Assert.Equal((NpcUseState.NotAssessed, NotAssessedCode.RunBudgetReached, 0), (e.State, e.Use.Outcome.Reason!.Code, e.Walks.Count)));
    }

    /// <summary>A hall with one chair behind a cut in its ground, two packages sending one guest to that chair.</summary>
    static (Scene S, AccessCheckInput Input, string Room) TwoPackages(string prefix)
    {
        var s = new Scene(prefix);
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var (guest, packs) = s.F.Npc("Guest", chair, chair);
        s.L(s.F.Master.Actor(hall, guest, new Vector3(200, 256, 0)), "guest");
        s.L(packs[0], "first task"); s.L(packs[1], "second task");
        var strip = s.F.Plugin("Strip");
        strip.Navmesh(hall, s.HallNavWithDoor((x, _) => x > 512 && x < 576));
        return (s, s.Input(Cal.Test, [s.F.Master, strip]), hall.Cell.ToString());
    }

    /// <summary>The run stopped while it works out the end of one use (null: its last): the check says that use is judged just before,
    /// and only from then on is the answer to "stop?" yes. A room in which nothing asks after that does not test this, and fails here.</summary>
    static NpcUseEndsResult StoppedWhileExplaining(AccessCheckInput input, int? use = null)
    {
        bool judged = false; int asked = 0;
        var r = NpcAccessUseEnds.Run(input, new NpcAccessOptions
        {
            Progress = p => judged |= p.Judged && p.UsesDone == (use ?? p.UsesTotal),
            Stop = () => { if (judged) asked++; return judged; },
        });
        Assert.True(asked > 0, "the explanation never asked whether to stop, so this room does not test a stop there");
        return r;
    }

    /// <summary>Two guests of one hall, each sent to a chair of their own. Before the mod a crate stands on the first one's place; the mod moves it away, so both
    /// get to their chairs now, and only the explanation of the first one's end walks the earlier setup and names what stood there.</summary>
    static (Scene S, AccessCheckInput Input, FixtureRef[] Guests) CrateOnTheFirstGuestBefore(string prefix)
    {
        var s = new Scene(prefix);
        var hall = s.BuildHall();
        var m = s.F.Master;
        var chairs = new[] { s.Chairs(hall, 1, 960, 960, 440)[0], s.Chairs(hall, 1, 960, 960, 200)[0] };
        var guests = chairs.Select((c, i) => m.Actor(hall, s.F.Npc("Guest" + i, c).Npc, new Vector3(200, 128 + 256 * i, 0))).ToArray();
        var crate = m.Solid(hall, new Vector3(200, 128, 0), new Vector3(96, 96, 200));
        var sel = s.F.Plugin("Sel");
        sel.Move(crate, new Vector3(480, 40, 0));
        return (s, s.Input(Cal.Test, [m, sel]) with { CompareWalks = false }, guests);
    }

    /// <summary>A fault while a reason is named for the explanation of an end leaves the judgement as it is and says that the end is missing and why. The
    /// next use is judged and explained as ever. The room is gone over again by a later run, and is not said to have run out of time.</summary>
    [Fact]
    public void A_fault_while_an_end_is_explained_keeps_the_judgement_and_goes_on()
    {
        var (s, input, guests) = CrateOnTheFirstGuestBefore("Uef");
        using var _s = s;
        var whole = NpcAccessUseEnds.Run(input);
        int thrown = 0;
        NpcUseEndsResult? ran = null;
        var ended = Record.Exception(() => ran = NpcAccessUseEnds.Run(input, new NpcAccessOptions { Naming = use => { if (use.Contains(guests[0].Key.ToString(), StringComparison.Ordinal)) { thrown++; throw new InvalidOperationException("the test's own fault."); } } }));
        Assert.True(thrown > 0, "no reason was named for the first guest, so nothing was tried");
        Assert.True(ended is null, $"the fault ended the scan: {ended?.Message}");
        Assert.Equal(NpcAccessCheck.Answers(whole.Result), NpcAccessCheck.Answers(ran!.Result));
        var first = ran.Ends.Single(e => e.Use.Use.ActorOrClass == guests[0].Key.ToString()); var next = ran.Ends.Single(e => e.Use.Use.ActorOrClass == guests[1].Key.ToString());
        Assert.Equal(AccessOutcomeKind.Accessible, first.Use.Outcome.Kind);
        Assert.StartsWith("A reason could not be named while this was worked out (the test's own fault), so ", first.Unexplained);
        Assert.Equal((AccessOutcomeKind.Accessible, NpcUseState.WorksBeforeAndAfter, null), (next.Use.Outcome.Kind, next.State, next.Unexplained));
        Assert.Equal((false, true), (whole.Unfinished, ran.Unfinished));
    }

    /// <summary>One room stopped at the time limit and one with a reason that could not be named are two lines with a number each.</summary>
    [Fact]
    public void A_room_left_for_a_name_is_not_counted_as_left_at_the_time_limit()
    {
        var (s, input, guests) = CrateOnTheFirstGuestBefore("Uei"); using var _s = s;
        var (o, other, _) = TwoPackages("Uej"); using var _o = o;
        var left = new HarnessShared.AccessEndStatesLeft();
        Assert.True(left.Add(StoppedWhileExplaining(other, use: 1)));
        Assert.True(left.Add(NpcAccessUseEnds.Run(input, new NpcAccessOptions { Naming = use => { if (use.Contains(guests[0].Key.ToString(), StringComparison.Ordinal)) throw new InvalidOperationException("the test's own fault."); } })));
        Assert.False(left.Add(NpcAccessUseEnds.Run(input)));
        Assert.Equal(["1 room was left at the time limit; the next run goes on with it.", "1 use could not be explained, because a reason could not be named (the test's own fault); the next run checks it again."], left.Lines());
    }

    [Fact]
    public void A_stop_asked_for_while_an_end_is_explained_still_stops_the_run()
    {
        var (s, input, guests) = CrateOnTheFirstGuestBefore("Ueg");
        using var _s = s;
        Assert.Throws<OperationCanceledException>(() => NpcAccessUseEnds.Run(input, new NpcAccessOptions { Naming = use => { if (use.Contains(guests[0].Key.ToString(), StringComparison.Ordinal)) throw new OperationCanceledException(); } }));
    }

    /// <summary>What names things may be what failed: a use whose reason could not be named is then told of by its keys.</summary>
    [Fact]
    public void A_use_whose_names_cannot_be_read_either_is_told_of_by_its_keys()
    {
        var s = new Scene("Ueh");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        var strip = s.F.Plugin("Strip");
        strip.Navmesh(hall, s.HallNavWithDoor((x, _) => x > 512 && x < 576));
        bool failing = false; int thrown = 0;
        var input = s.Input(Cal.Test, [s.F.Master, strip]) with { CompareWalks = false };
        input = input with { Scenes = new ViewsAnswering(input.Scenes!, (_, method, _, ask) =>
            failing && method is nameof(IAccessArmView.Name) or nameof(IAccessArmView.Place) && failing ? throw new InvalidOperationException("the names cannot be read") : ask()) };
        AccessCheckResult? r = null;
        var ended = Record.Exception(() => r = NpcAccessCheck.Run(input, new NpcAccessOptions
        {
            Naming = use => { if (use.Contains(chair.Key.ToString(), StringComparison.Ordinal) && thrown++ == 0) { failing = true; throw new InvalidOperationException("the test's own fault"); } },
            Progress = _ => failing = false,
        }));
        Assert.True(thrown > 0, "no reason was named for the chair, so nothing was tried");
        Assert.True(ended is null, $"the fault ended the scan: {ended?.Message}");
        var why = Assert.Single(r!.Uses, u => u.Outcome.Reason?.Code == NotAssessedCode.ReasonNotNamed).Outcome.Reason!;
        Assert.Equal((chair.Key.ToString(), hall.Cell.ToString(), "the test's own fault"), (why.Parts["target"], why.Parts["place"], why.Parts["why"]));
    }

    [Fact]
    public void A_stop_while_the_last_end_is_worked_out_keeps_the_judgement_and_says_what_is_missing()
    {
        // one use, so its end is the first to walk the ground without its solids: a later use of the room finds that walk made
        var s = new Scene("Uec");
        using var _s = s;
        var hall = s.BuildHall();
        s.Focus(s.Chairs(hall, 1, 960, 960, 440)[0]);
        var strip = s.F.Plugin("Strip");
        strip.Navmesh(hall, s.HallNavWithDoor((x, _) => x > 512 && x < 576));
        var input = s.Input(Cal.Test, [s.F.Master, strip]);
        var whole = NpcAccessUseEnds.Run(input);
        var cut = StoppedWhileExplaining(input);
        Assert.False(whole.Unfinished);
        Assert.All(whole.Ends, e => Assert.Null(e.Unexplained));
        Assert.Equal(NpcAccessCheck.Answers(whole.Result), NpcAccessCheck.Answers(cut.Result));     // every use was judged
        var last = cut.Ends[^1];
        Assert.Equal((NpcUseState.Lost, 0), (last.State, last.Walks.Count));
        Assert.StartsWith("The run reached its time limit while it was working this out, so what ended the walk is not known here; ", last.Unexplained);
        Assert.All(cut.Ends.SkipLast(1), e => Assert.Null(e.Unexplained));
        Assert.True(cut.Unfinished);
    }

    [Fact]
    public void A_room_gone_on_with_after_a_stop_holds_each_use_once()
    {
        var (s, input, room) = TwoPackages("Ued");
        using var _s = s;
        string dir = Path.Combine(Path.GetTempPath(), "sw-ends-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            const string head = "room\taction\ttarget\tactor or class\tnamed by\tstate";
            string uses = Path.Combine(dir, "uses.tsv"), notes = Path.Combine(dir, "room-notes.tsv");
            (string, string)[] tables = [(uses, head)];
            IEnumerable<string> Lines(NpcUseEndsResult r) => r.Ends.Where(e => e.Use.Outcome.Reason?.Code != NotAssessedCode.RunBudgetReached).Select(e => string.Join('\t', room, e.Use.Use.Action, e.Use.Use.Target, e.Use.Use.ActorOrClass, e.Use.Use.OriginOrPackage ?? "-", e.State));
            File.WriteAllLines(uses, [head, "000001:Done.esp\tsit\ta\tb\tc\tLost"]);
            // somebody's own notes beside the run's tables, about the room that is not finished
            byte[] kept = System.Text.Encoding.UTF8.GetBytes($"room\tnote\n{room}\tmove the chair\n000002:Else.esp\tlook again");
            File.WriteAllBytes(notes, kept);
            // stopped while the first use was explained: that use is written, the later ones were not judged
            var cut = StoppedWhileExplaining(input, use: 1);
            Assert.NotNull(cut.Ends[0].Unexplained);
            Assert.NotEqual(NotAssessedCode.RunBudgetReached, cut.Ends[0].Use.Outcome.Reason?.Code);
            Assert.All(cut.Ends.Skip(1), e => Assert.Equal(NotAssessedCode.RunBudgetReached, e.Use.Outcome.Reason?.Code));
            File.AppendAllLines(uses, Lines(cut));
            // the next run: the room was not marked done, so what stands of it goes and it is written whole
            var done = new HashSet<string> { "000001:Done.esp" };
            Assert.Equal(1, HarnessShared.AccessRoomTables.KeepRooms(tables, done));
            Assert.Equal(kept, File.ReadAllBytes(notes));
            var whole = NpcAccessUseEnds.Run(input);
            File.AppendAllLines(uses, Lines(whole));
            var rows = File.ReadAllLines(uses).Skip(1).ToList();
            Assert.Equal(1 + whole.Ends.Count, rows.Count);
            Assert.Equal(rows.Count, rows.Distinct().Count());
            // the uses of one chair that come from two packages are two uses
            Assert.Equal(2, rows.Select(r => r.Split('\t')).Where(r => s.InFocus(r[2]) && r[4] != "-").Select(r => (r[1], r[2], r[3])).GroupBy(k => k).Max(g => g.Count()));
            Assert.Contains("000001:Done.esp\tsit\ta\tb\tc\tLost", rows);
            Assert.Equal(0, HarnessShared.AccessRoomTables.KeepRooms(tables, new HashSet<string>(done) { room }));
            Assert.Equal(kept, File.ReadAllBytes(notes));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void The_list_of_NPCs_per_use_holds_each_once_across_a_stop_and_a_neighbouring_file_survives_byte_for_byte()
    {
        var (s, input, room) = TwoPackages("Uee");
        using var _s = s;
        string dir = Path.Combine(Path.GetTempPath(), "sw-actors-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // the run's own list of tables, not one made for the test
            var tables = HarnessShared.AccessEndStateTables.Of(dir);
            foreach (var (path, header) in tables) File.WriteAllText(path, header + "\n");
            // the last column of starts.tsv says which limit it used: the Nord man's own is 131 u
            Assert.EndsWith("\tclear using the row's common head-room limit, not a body's own", tables.Single(t => t.Path == Path.Combine(dir, "starts.tsv")).Header, StringComparison.Ordinal);
            var file = AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath);
            Assert.Equal(("no, at 136 u", "yes, at 136 u", "-"), (HarnessShared.AccessEndStateTables.ClearCell(false, file), HarnessShared.AccessEndStateTables.ClearCell(true, file), HarnessShared.AccessEndStateTables.ClearCell(null, file)));
            string actors = Path.Combine(dir, "actors.tsv"), notes = Path.Combine(dir, "room-notes.tsv"), ways = Path.Combine(dir, "named-ways.tsv");
            const string done = "000001:Done.esp\tDone\tsit\ta\tb\tc\t000002:Done.esp";
            File.AppendAllLines(actors, [done]);
            // two neighbours whose first column is a room too, one of them ending without a line break
            byte[] kept = System.Text.Encoding.UTF8.GetBytes($"room\tnote\n{room}\tmove the chair\r\n000002:Else.esp\tlook again");
            File.WriteAllBytes(notes, kept); File.WriteAllBytes(ways, kept);
            var of = input.Scenes!.Build(AccessArms.Combined, []).View!.Uses(room).Where(u => u.Use.Kind == AccessCheckKind.NpcAccess).ToLookup(u => u.Use);
            void Write(NpcUseEndsResult r) => File.AppendAllLines(actors, r.Ends.Where(e => e.Use.Outcome.Reason?.Code != NotAssessedCode.RunBudgetReached)
                .SelectMany(e => HarnessShared.AccessEndStateTables.ActorLines(room, "hall", e.Use, of[e.Use.Use].SelectMany(c => c.Actors ?? []), k => k, input.Calibration)));
            Write(StoppedWhileExplaining(input, use: 1));
            Assert.Contains(File.ReadAllLines(actors), l => l.StartsWith(room + "\t", StringComparison.Ordinal));     // the stopped run left lines behind
            Assert.True(HarnessShared.AccessRoomTables.KeepRooms(tables, new HashSet<string> { "000001:Done.esp" }) > 0);
            Write(NpcAccessUseEnds.Run(input));
            var lines = File.ReadAllLines(actors);
            Assert.Equal(tables.Single(t => t.Path == actors).Header, lines[0]);
            Assert.Equal(done, lines[1]);
            // a line per use and NPC: room, action, target, actor or class, package, NPC
            var rows = lines.Skip(2).Select(l => l.Split('\t')).Select(c => string.Join('|', c[0], c[2], c[3], c[4], c[5], c[6])).ToList();
            Assert.Equal(of.SelectMany(g => g).Sum(u => u.Actors?.Count ?? 0), rows.Count);
            Assert.Equal(rows.Count, rows.Distinct().Count());
            Assert.All(lines, l => Assert.Equal(lines[0].Split('\t').Length, l == done ? lines[0].Split('\t').Length : l.Split('\t').Length));
            Assert.Equal(kept, File.ReadAllBytes(notes));
            Assert.Equal(kept, File.ReadAllBytes(ways));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Only_the_runs_own_tables_are_rewritten_and_a_file_that_is_not_one_is_refused_untouched()
    {
        string dir = Path.Combine(Path.GetTempPath(), "sw-tables-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string uses = Path.Combine(dir, "uses.tsv"), walks = Path.Combine(dir, "walks.tsv"), notes = Path.Combine(dir, "room-notes.tsv");
            (string, string)[] tables = [(uses, "room\tuse"), (walks, "room\twalk")];
            byte[] kept = "room\tnote\n000003:Mine.esp\tnot finished"u8.ToArray();
            File.WriteAllBytes(notes, kept);
            // a first run: no room is done and none of its tables is there yet
            Assert.Equal(0, HarnessShared.AccessRoomTables.KeepRooms(tables, new HashSet<string>()));
            Assert.Equal([notes], Directory.GetFiles(dir));
            Assert.Equal(kept, File.ReadAllBytes(notes));
            // somebody's file under the name of a table: refused before any table is changed
            File.WriteAllText(uses, "room\tuse\n000003:Mine.esp\tsit\n");
            File.WriteAllBytes(walks, kept);
            var no = Assert.Throws<InvalidDataException>(() => HarnessShared.AccessRoomTables.KeepRooms(tables, new HashSet<string>()));
            Assert.Equal($"{walks} is not a table of this check, so it is left as it is; name an empty folder.", no.Message);
            Assert.Equal(kept, File.ReadAllBytes(walks));
            Assert.Equal("room\tuse\n000003:Mine.esp\tsit\n", File.ReadAllText(uses));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_way_filled_by_a_box_ends_at_that_solid_with_its_heights()
    {
        // the south gap is filled in the master, the north one by the selected plugin: 256 u high, standing on the floor
        var (s, hall, _) = DividedHall.Build("Ue2");
        using var _s = s;
        DividedHall.South(s, s.F.Master, hall, "south box");
        var north = s.F.Plugin("North"); var box = DividedHall.North(s, north, hall, "north box");
        var e = Of(s, NpcAccessUseEnds.Run(s.Input(Cal.Test, [s.F.Master, north])));
        Assert.Equal(NpcUseState.Lost, e.State);
        Assert.Equal([NpcWalkEndKind.Solid, NpcWalkEndKind.Reached], e.Walks.Select(w => w.Kind));
        // the partition and the two boxes stand side by side across the hall
        var named = Assert.Single(e.Walks[0].Solids, x => x.Object == s.Name(box));
        Assert.Equal(north.FileName, named.Plugin);
        Assert.Equal(0, named.Underside, 1f);
        Assert.Equal(256, named.Top, 1f);
    }

    [Fact]
    public void A_way_closed_by_a_beam_under_head_height_ends_for_head_room()
    {
        var s = new Scene("Ue3");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        AccessSavedMovesTests.Guest(s, hall, "Guest", new Vector3(200, 256, 0), chair);
        var bar = s.F.Plugin("Bar");
        var beam = s.L(bar.Solid(hall, new Vector3(600, 256, 100), new Vector3(32, 512, 16)), "beam");
        var e = Of(s, NpcAccessUseEnds.Run(s.Input(Cal.Test, [s.F.Master, bar]) with { Calibration = HeadRoom.Given() }), Named);
        Assert.Equal(NpcUseState.Lost, e.State);
        Assert.Equal(NpcWalkEndKind.HeadRoom, e.Walks[0].Kind);
        var hung = Assert.Single(e.Walks[0].Solids);
        Assert.Equal(s.Name(beam), hung.Object);
        Assert.Equal(100, hung.Underside, 1f);
    }

    [Theory]
    [InlineData(true, NpcUseState.WorksBeforeAndAfter)]
    [InlineData(false, NpcUseState.WorksNow)]
    public void A_use_that_works_is_told_apart_by_the_setup_without_the_mods(bool whole, NpcUseState want)
    {
        // the master's hall is whole, or lacks a strip the selected plugin puts back
        var s = new Scene("Ue4");
        using var _s = s;
        var hall = s.BuildHall(omitNav: whole ? null : (x, _) => x > 512 && x < 576);
        s.Focus(s.Chairs(hall, 1, 960, 960, 440)[0]);
        var fix = s.F.Plugin("Fix");
        fix.Navmesh(hall, s.HallNavWithDoor());
        var e = Of(s, NpcAccessUseEnds.Run(s.Input(Cal.Test, [s.F.Master, fix]) with { Calibration = HeadRoom.Given() }));
        Assert.Equal(AccessOutcomeKind.Accessible, e.Use.Outcome.Kind);
        Assert.Equal(want, e.State);
    }

    /// <summary>A guest placed in the attic is sent to the hall's chair; the attic's door leads down to the cellar, and nothing leads
    /// into the hall, which has an NPC of its own on good ground. With <paramref name="cut"/> the attic's navmesh lacks the squares from x
    /// 256 to 320, so the door at its east end is not walked to; with <paramref name="unknownSide"/> the chair's one entry is on its left,
    /// and which side the game reads that flag as is open.</summary>
    static (Scene S, NpcUseEnd End, FixtureRoom Attic, FixtureRoom Cellar, FixtureRef Down, FixtureRef Out) Away(string prefix, bool cut, bool unknownSide = false)
    {
        var s = new Scene(prefix);
        var hall = s.BuildHall(outsideDoor: false);
        var m = s.F.Master;
        FixtureRoom attic = s.L(s.F.Room("Attic")), cellar = s.L(s.F.Room("Cellar"));
        m.Floor(attic, 0, 0, 512, 512); m.Floor(cellar, 0, 0, 512, 512);
        var (down, up) = m.LoadDoors(attic, new Vector3(504, 256, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(440, 256, 0),
                                     cellar, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0));
        var (outside, _) = m.LoadDoorOutside(cellar, new Vector3(256, 504, 0), Scene.FacingYaw(new Vector2(0, -1)), new Vector3(256, 440, 0),
                                             new Vector3(-512, 600, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(-600, 600, 0));
        m.Navmesh(attic, NavShape.Grid(0, 0, 512, 512, 0, 64, cut ? (x, _) => x > 256 && x < 320 : null).DoorAt(new Vector2(480, 256), down.Key));
        m.Navmesh(cellar, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), up.Key).DoorAt(new Vector2(256, 480), outside.Key));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        AccessSavedMovesTests.Guest(s, attic, "Guest", new Vector3(100, 256, 0), chair);
        AccessSavedMovesTests.Guest(s, hall, "Host", new Vector3(200, 256, 0), chair);
        var other = s.F.Plugin("Other");
        s.L(other.Solid(hall, new Vector3(960, 100, 0), new Vector3(32, 32, 90)), "far box");
        if (unknownSide) other.Rebase(chair, s.F.Chair("SideSeat", [new FixtureEntry(new Vector3(0, -2, 34), 0, "Sit", "Left")]));
        var end = Of(s, NpcAccessUseEnds.Run(s.Input(Cal.Test, [m, other]) with { Calibration = unknownSide ? AccessWalkerTests.SidesOpen() : HeadRoom.Given() }), e => Named(e) && e.Walks.Count > 0);
        return (s, end, attic, cellar, down, outside);
    }

    [Fact]
    public void A_named_NPC_that_never_came_into_the_room_is_traced_from_its_own_place_and_not_counted_by_the_rooms_starts()
    {
        var (s, e, attic, cellar, down, outside) = Away("Ue8", cut: false);
        using var _s = s;
        // no route into the room was found in either setup, so the use is not settled, never "out of reach before"; what was measured is kept
        Assert.Equal((NpcUseState.NotAssessed, AccessStep.Start, NotAssessedCode.NpcRouteNotFound), (e.State, e.Use.Outcome.Step, e.Use.Outcome.Reason?.Code));
        Assert.Equal(2, e.Walks.Count);   // the setup with the mod and the one without it, each with its own legs
        foreach (var w in e.Walks)
        {
            Assert.Equal((NpcWalkEndKind.NeverCameIn, 1, 1, attic.Cell.ToString()), (w.Kind, w.Starts, w.StartsWithGround, w.StartsIn));
            Assert.Equal([(attic.Cell.ToString(), down.Key, cellar.Cell.ToString(), NpcWalkLegEnd.Walked, false), (cellar.Cell.ToString(), outside.Key, (string?)null, NpcWalkLegEnd.LeadsOutdoors, true)],
                         w.Legs.Select(l => (l.From, l.Door, l.To, l.End, l.Unexamined)));
        }
    }

    [Fact]
    public void An_NPC_that_never_came_into_the_room_is_said_so_whatever_is_open_about_the_seat()
    {
        // the use ends at the start, before the seat is looked at: an entry side nobody knows is not what ended the walk
        var (s, e, attic, cellar, down, outside) = Away("Uea1", cut: false, unknownSide: true);
        using var _s = s;
        Assert.Equal((NpcUseState.NotAssessed, AccessStep.Start, NotAssessedCode.NpcRouteNotFound), (e.State, e.Use.Outcome.Step, e.Use.Outcome.Reason?.Code));
        Assert.Equal(2, e.Walks.Count);
        Assert.All(e.Walks, w =>
        {
            Assert.Equal((NpcWalkEndKind.NeverCameIn, attic.Cell.ToString()), (w.Kind, w.StartsIn));
            Assert.Equal([(attic.Cell.ToString(), down.Key, cellar.Cell.ToString(), NpcWalkLegEnd.Walked, false), (cellar.Cell.ToString(), outside.Key, (string?)null, NpcWalkLegEnd.LeadsOutdoors, true)],
                         w.Legs.Select(l => (l.From, l.Door, l.To, l.End, l.Unexamined)));
        });
    }

    [Fact]
    public void A_named_NPC_that_cannot_walk_to_the_door_of_its_own_room_is_said_to_stop_there()
    {
        var (s, e, attic, cellar, down, _) = Away("Ue9", cut: true);
        using var _s = s;
        foreach (var w in e.Walks)
        {
            Assert.Equal((NpcWalkEndKind.NeverCameIn, 1, 1, attic.Cell.ToString()), (w.Kind, w.Starts, w.StartsWithGround, w.StartsIn));
            Assert.Equal((attic.Cell.ToString(), down.Key, cellar.Cell.ToString(), NpcWalkLegEnd.DoorNotReached), Assert.Single(w.Legs.Select(l => (l.From, l.Door, l.To, l.End))));
        }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Two_doors_into_one_room_each_keep_what_was_found_at_them(bool stepBlocked, bool badFirst)
    {
        // The attic has two doors into the cellar, at y 96 (bad) and y 400 (good), written in either order; nothing leads on to the
        // hall. The bad door's last step is stopped by a wall at x 444 to 452 between its ground and the place an NPC comes through
        // it (the ground is reached round the wall's end), or it brings an NPC out where the cellar has no navmesh.
        var s = new Scene("Ue10");
        using var _s = s;
        var hall = s.BuildHall(outsideDoor: false);
        var m = s.F.Master;
        FixtureRoom attic = s.L(s.F.Room("Attic")), cellar = s.L(s.F.Room("Cellar"));
        m.Floor(attic, 0, 0, 512, 512); m.Floor(cellar, 0, 0, 512, 512);
        (FixtureRef Down, FixtureRef Up) Doors(float y) => m.LoadDoors(attic, new Vector3(504, y, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(440, y, 0),
                                                                       cellar, new Vector3(8, y, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, y, 0));
        var first = Doors(badFirst ? 96 : 400); var second = Doors(badFirst ? 400 : 96);
        var (bad, good) = badFirst ? (first, second) : (second, first);
        m.Navmesh(attic, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(480, 96), bad.Down.Key).DoorAt(new Vector2(480, 400), good.Down.Key));
        var below = NavShape.Grid(0, 0, 512, 512, 0, 64, stepBlocked ? null : (x, y) => x < 192 && y < 256).DoorAt(new Vector2(32, 400), good.Up.Key);
        m.Navmesh(cellar, stepBlocked ? below.DoorAt(new Vector2(32, 96), bad.Up.Key) : below);
        if (stepBlocked) s.L(m.Solid(attic, new Vector3(448, 96, 0), new Vector3(8, 160, 200)), "wall");
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        AccessSavedMovesTests.Guest(s, attic, "Guest", new Vector3(100, 256, 0), chair);
        AccessSavedMovesTests.Guest(s, hall, "Host", new Vector3(200, 256, 0), chair);
        var other = s.F.Plugin("Other");
        s.L(other.Solid(hall, new Vector3(960, 100, 0), new Vector3(32, 32, 90)), "far box");
        var e = Of(s, NpcAccessUseEnds.Run(s.Input(Cal.Test, [m, other]) with { Calibration = HeadRoom.Given() }), e => Named(e) && e.Walks.Count > 0);
        foreach (var w in e.Walks)
        {
            Assert.Equal(NpcWalkEndKind.NeverCameIn, w.Kind);
            var ends = w.Legs.Where(l => l.From == attic.Cell.ToString()).ToDictionary(l => l.Door, l => l.End);
            Assert.Equal(2, ends.Count);
            Assert.Equal(stepBlocked ? NpcWalkLegEnd.LastStepBlocked : NpcWalkLegEnd.NoPlaceInside, ends[bad.Down.Key]);
            Assert.Equal(NpcWalkLegEnd.Walked, ends[good.Down.Key]);
        }
    }

    [Theory]
    [InlineData(0, 22)]     // the guest stands in the middle of the box
    [InlineData(42, 12)]    // the box's side is 10 u from the guest's middle: 12 u of the body's 22 are inside it
    public void A_start_inside_an_object_names_it_with_how_far_it_reaches_into_the_body(float aside, float overlap)
    {
        var s = new Scene("Ue5");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var (_, placed) = AccessSavedMovesTests.Guest(s, hall, "Guest", new Vector3(300, 256, 0), chair);
        var box = s.L(s.F.Master.Solid(hall, new Vector3(300 + aside, 256, 0), new Vector3(64, 64, 90)), "box");
        var other = s.F.Plugin("Other");
        s.L(other.Solid(hall, new Vector3(960, 100, 0), new Vector3(32, 32, 90)), "far box");
        var e = Of(s, NpcAccessUseEnds.Run(s.Input(Cal.Test, [s.F.Master, other]) with { Calibration = HeadRoom.Given() }), Named);
        Assert.Equal((NpcUseState.NotAssessed, NotAssessedCode.NpcStartObstructed), (e.State, e.Use.Outcome.Reason!.Code));
        var at = Assert.Single(e.AtStarts);
        Assert.Equal((AccessStartKind.NamedActor, placed.Key, box.Key, s.F.Master.FileName, true), (at.StartKind, at.Start, at.Object, at.Plugin, at.AtStart));
        Assert.InRange(at.Overlap!.Value, overlap - 1.01f, overlap + 1.01f);
        Assert.Equal(90, at.Top, 1f);
        Assert.Equal(22, at.BodyRadius);
        Assert.False(at.ClearWithMeasuredHeadRoom);
    }

    [Theory]
    [InlineData(300, 256, 40, true, -40f, null)]     // 40 u over the floor: within the range
    [InlineData(300, 256, 100, false, -100f, null)]  // straight over the ground, higher than the check looks
    [InlineData(1054, 256, 0, false, null, 30f)]     // 30 u past the navmesh's east edge at x 1024
    public void The_navmesh_round_a_start_is_measured_whether_or_not_the_check_found_any(float x, float y, float z, bool found, float? straight, float? beside)
    {
        var s = new Scene("Ue6");
        using var _s = s;
        var g = RealShapes.Ground(s, s.BuildHall());
        var p = NpcStartPlace.Of(g, AccessStartKind.DoorArrival, g.Scene.Refs[0].Key, new Vector3(x, y, z));
        Assert.Equal((found, 64f), (p.Found, p.Within));
        Assert.Equal(straight, p.Straight);
        if (x > 1024) Assert.Equal(beside!.Value, p.Beside!.Value, 0.1f); else Assert.Equal(z <= 64, p.Beside is not null);
        Assert.Equal((new Vector3(0, 0, 0), new Vector3(1024, 512, 0)), p.Navmesh);
    }

    [Fact]
    public void A_start_stopped_only_by_a_ceiling_joined_to_the_floor_is_told_apart_from_one_inside_an_object()
    {
        // one mesh holds a floor triangle and a roof triangle that meet in one corner, as a vaulted room piece does; at the guest's
        // place the roof is 200 u up. The guest's height is unread, so the check gives its body no top, takes the two for one solid
        // and says the guest starts inside it; with the head room measured (136 u) the place is clear
        var s = new Scene("Ue7");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var (npc, _) = AccessSavedMovesTests.Guest(s, hall, "Guest", new Vector3(300, 290, 0), chair);
        s.HeightFactors[npc] = null;
        var corner = new Vector3(100, 256, 1);
        var vault = RealShapes.Piece(s, hall, "vault", [new(corner, new(500, 0, 1), new(500, 512, 1), AccessFixture.Static),
                                                        new(corner, new(500, 0, 401), new(500, 512, 401), AccessFixture.Static)]);
        var other = s.F.Plugin("Other");
        s.L(other.Solid(hall, new Vector3(960, 100, 0), new Vector3(32, 32, 90)), "far box");
        var e = Of(s, NpcAccessUseEnds.Run(s.Input(Cal.Test, [s.F.Master, other]) with { Calibration = HeadRoom.Given() }), Named);
        Assert.Equal(NotAssessedCode.NpcStartObstructed, e.Use.Outcome.Reason!.Code);
        var at = Assert.Single(e.AtStarts);
        Assert.Equal((vault.Key, (bool?)true), (at.Object, at.ClearWithMeasuredHeadRoom));
    }

    /// <summary>What stands at a start is asked for the NPCs and the owner of the setup the answer comes from. The guest, the only start, has a height that is known, and the vault leaves room for it; Orla, who owns the chair and starts elsewhere, has a height that could not be read, so a body that must fit her too has no top and the vault holds it at the start.
    /// Where a mod takes the chair from her and closes the way as well, only the setup without the mod is open at the start, and its own owner is what fills the list. Where nobody ever owned it, the start is clear in both setups and the list is empty.</summary>
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void What_stands_at_a_start_is_asked_for_the_owner_of_the_setup_that_is_open(bool ownerLeaves)
    {
        (NpcUseEnd End, FormKey Guest, FormKey Vault) Made(string name, bool owned)
        {
            using var s = new Scene(name);
            var hall = s.BuildHall(outsideDoor: false);
            var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
            s.Focus(chair);
            var guest = s.F.Npc("Guest").Npc; AccessHeadRoomSeriesTests.Dress(s.F.Master, guest, AccessHeadRoomSeriesTests.Body("Nord woman"));
            var placed = s.L(s.F.Master.Actor(hall, guest, new Vector3(300, 290, 0)), "guest");
            var orla = s.F.Npc("Orla").Npc; s.F.Master.Mod.Npcs.Single(n => n.FormKey == orla).Race.SetTo(s.F.Master.NewKey());
            s.L(s.F.Master.Actor(RealShapes.Plain(s, "Cellar"), orla, new Vector3(152, 136, 0)), "orla");
            var cell = s.F.Master.Cell(hall);
            if (owned) cell.Temporary.Concat(cell.Persistent).OfType<PlacedObject>().Single(o => o.FormKey == chair.Key).Owner.SetTo(orla);
            var corner = new Vector3(100, 256, 1);
            var vault = RealShapes.Piece(s, hall, "vault", [new(corner, new(500, 0, 1), new(500, 512, 1), AccessFixture.Static),
                                                            new(corner, new(500, 0, 401), new(500, 512, 401), AccessFixture.Static)]);
            var bar = s.F.Plugin("Bar");
            // the record a move writes names no owner
            if (ownerLeaves) { s.L(bar.Solid(hall, new Vector3(700, 256, 0), new Vector3(32, 512, 256)), "wall"); bar.Move(chair, chair.Position); }
            else s.L(bar.Solid(hall, new Vector3(960, 100, 0), new Vector3(32, 32, 90)), "far box");
            // the input as a scan has it, with who owns what in each setup read from the records
            NpcUseEnd? end = null; using var store = new AccessSavedRunTests.StoreDir();
            AccessS2ReuseTests.Run(s, [s.F.Master, bar], store, i => i with { Calibration = AccessHeadRoomSeriesTests.WithShippedHeadRoom() }, judged: i => end ??= Of(s, NpcAccessUseEnds.Run(i), e => !Named(e)));
            return (end!, placed.Key, vault.Key);
        }
        string tag = ownerLeaves ? "a" : "b";
        var (nobody, _, _) = Made("Ue8" + tag, false); Assert.Equal(ownerLeaves ? AccessOutcomeKind.Lost : AccessOutcomeKind.Accessible, nobody.Use.Outcome.Kind); Assert.Empty(nobody.AtStarts);
        var (e, guest, vault) = Made("Ue9" + tag, true);
        Assert.Equal((AccessOutcomeKind.NotAssessed, (NotAssessedCode?)NotAssessedCode.NpcStartObstructed), (e.Use.Outcome.Kind, e.Use.Outcome.Reason?.Code));
        var at = Assert.Single(e.AtStarts);
        Assert.Equal((AccessStartKind.PlacedActor, guest, vault, (bool?)true), (at.StartKind, at.Start, at.Object, at.ClearWithMeasuredHeadRoom));
    }
}
