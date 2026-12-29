using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>The head-room series in a room: a beam across the only way, on the shipped file's ends, for one NPC or two of different
/// bodies, measured fresh and read again from the saved results.</summary>
public class AccessHeadRoomSeriesTests
{
    internal static (float Race, uint Form, string Kin, AccessNpcSex Sex) Body(string who) => who switch
    {
        "Nord man" => (1.03f, 0x013746, "NordRace", AccessNpcSex.Male), "Nord woman" => (1.03f, 0x013746, "NordRace", AccessNpcSex.Female),
        "Breton woman" => (0.95f, 0x013741, "BretonRace", AccessNpcSex.Female), "Wood Elf man" => (0.98f, 0x013749, "WoodElfRace", AccessNpcSex.Male),
        "Orc man" => (1.045f, 0x013747, "OrcRace", AccessNpcSex.Male), _ => throw new ArgumentException(who),
    };

    /// <summary>The test file's rows, all settled, beside the shipped file's own head-room row, each file read under its own rules: nothing but the
    /// head room can hold the use open. A test file may not state a shipped row (the lab's rule binds shipped rows alone), so the two are joined after reading.</summary>
    internal static AccessCalibration WithShippedHeadRoom()
    {
        var shipped = AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath);
        var test = AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.TestPath(), allowTest: true);
        var rows = new Dictionary<string, AccessCalibrationEntry>(test.Entries, StringComparer.Ordinal) { [AccessBehaviours.NpcHeadRoom] = shipped.Entry(AccessBehaviours.NpcHeadRoom) };
        var make = typeof(AccessCalibration).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Single(c => c.GetParameters().Length == 3);
        var both = (AccessCalibration)make.Invoke([test.Sha256 + shipped.Sha256, "test", rows]);
        typeof(AccessCalibration).GetProperty(nameof(AccessCalibration.HeadRoomByHeight))!.SetValue(both, shipped.HeadRoomByHeight ?? throw new InvalidOperationException("the shipped file infers nothing by height"));
        return both;
    }

    /// <summary>Writes the race record, and the NPC's race, sex and own height, as the plugins hold them: the check reads the body from there.</summary>
    internal static void Dress(FixturePlugin plugin, FormKey npc, (float Height, uint Form, string Kin, AccessNpcSex Sex) body)
    {
        var mod = plugin.Mod; var people = mod.Keywords.FirstOrDefault(k => k.EditorID == "ActorTypeNPC");
        if (people is null) mod.Keywords.Add(people = new Keyword(plugin.NewKey(), AccessFixture.Rel) { EditorID = "ActorTypeNPC" });
        var key = FormKey.Factory($"{body.Form:X6}:Skyrim.esm");
        mod.Races.Add(new Race(key, AccessFixture.Rel) { EditorID = body.Kin, Height = new Mutagen.Bethesda.Plugins.Records.GenderedItem<float>(body.Height, body.Height), Keywords = [new FormLink<IKeywordGetter>(people)], Flags = Race.Flag.Playable });
        var r = mod.Npcs.Single(n => n.FormKey == npc); r.Race.SetTo(key); r.Height = 1f;
        if (body.Sex == AccessNpcSex.Female) r.Configuration.Flags |= NpcConfiguration.Flag.Female;
    }

    [Theory]
    [InlineData(128, "Lost", "Nord woman")] [InlineData(130, "head room", "Nord woman")] [InlineData(131, "Accessible", "Nord woman")]
    [InlineData(130, "head room", "Nord man")] [InlineData(131, "Accessible", "Nord man")]
    [InlineData(128, "Lost", "Wood Elf man")] [InlineData(130, "head room", "Wood Elf man")] [InlineData(131, "Accessible", "Wood Elf man")] [InlineData(135, "Accessible", "Wood Elf man")] [InlineData(136, "Accessible", "Wood Elf man")]
    [InlineData(100, "head room", "Breton woman")] [InlineData(130, "head room", "Breton woman")] [InlineData(135, "Accessible", "Breton woman")] [InlineData(136, "Accessible", "Breton woman")]
    [InlineData(128, "head room", "Nord woman", "Breton woman")] [InlineData(128, "head room", "Breton woman", "Nord woman")]
    [InlineData(131, "Accessible", "Nord woman", "Breton woman")] [InlineData(131, "Accessible", "Breton woman", "Nord woman")]
    [InlineData(136, "Accessible", "Nord woman", "Breton woman")] [InlineData(136, "Accessible", "Breton woman", "Nord woman")]
    [InlineData(131, "Accessible", "Nord man", "Wood Elf man")] [InlineData(131, "Accessible", "Wood Elf man", "Nord man")]
    [InlineData(135, "head room", "Orc man")] [InlineData(135, "head room", "Nord woman", "Orc man")] [InlineData(200, "Accessible", "Orc man")] [InlineData(200, "Accessible", "Nord woman", "Orc man")]
    public void A_beam_is_judged_by_the_ends_that_hold_for_every_NPC_of_the_use(float underside, string want, string first, string? second = null)
    {
        using var s = new Scene("Hs" + underside + first[..1] + first[^5] + second?[..1]);
        var hall = s.BuildHall(); var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        string[] who = second is null ? [first] : [first, second];
        for (int i = 0; i < who.Length; i++)
        {
            var (npc, _) = s.F.Npc("Guest" + i); Dress(s.F.Master, npc, Body(who[i]));
            s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 150 + 200 * i, 0)), "guest" + i);
        }
        var bar = s.F.Plugin("Bar"); s.L(bar.Solid(hall, new Vector3(600, 256, underside), new Vector3(32, 512, 16)), "beam");
        var shipped = WithShippedHeadRoom();
        using var store = new AccessSavedRunTests.StoreDir();
        string? answers = null;
        foreach (bool saved in new[] { false, true })
        {
            int read = 0; var run = AccessS2ReuseTests.Run(s, [s.F.Master, bar], store, i => i with { Calibration = shipped }, judged: i => { JudgedAs(s, i, who); read++; });
            var room = run.Of(hall.Cell.ToString());
            // a loss is judged again on every scan, because its causes rest on other rooms as well; every other answer is read again
            Assert.Equal(saved && want != "Lost", room.Reused);
            if (saved && want == "Lost") Assert.Contains("it holds lost uses, whose causes rest on other rooms as well", room.Why, StringComparison.Ordinal);
            Assert.Equal(answers ??= AccessSavedRun.Answers(run.Result), AccessSavedRun.Answers(run.Result));
            var u = Assert.Single(run.Result.Uses, x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass));
            Assert.Equal((int?)who.Length, u.SpeaksFor); Assert.Equal(want == "Lost", u.Search is not null);
            Assert.Equal(2, read); string line = AccessHeadRoomTests.Line(s, u);
            Assert.True(want == "head room" ? u.Outcome.Reason?.Code == NotAssessedCode.NpcHeadRoomUnmeasured && u.Outcome.Reason.Parts["height"] == underside.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
                                            : u.Outcome.Kind.ToString() == want, $"{(saved ? "read again" : "fresh")}: wanted {want}, got {line}");
        }
    }

    /// <summary>The bodies the check itself reads for the room's use for any NPC are the ones the case names, in the saved scan and in the fresh one it is
    /// compared with: a stand-in would answer for someone else.</summary>
    static void JudgedAs(Scene s, AccessCheckInput judged, params string[] who)
    {
        var view = judged.Scenes!.Build(AccessArms.Combined, []).View!;
        var actors = view.Cells.SelectMany(view.Uses).Single(c => c.Use.Kind == AccessCheckKind.NpcAccess && s.InFocus(c.Use.Target) && AccessActors.IsToken(c.Use.ActorOrClass)).Actors!;
        Assert.Equal(who.Select(w => Body(w)).Select(b => ((uint?)b.Form, (AccessNpcSex?)b.Sex, (float?)b.Race, (float?)1f, (float?)1f)).Order(),
                     actors.Select(a => (a.Walking?.Race?.ID, a.Walking?.Sex, a.Walking?.RaceHeight, a.Walking?.OwnHeight, a.Walking?.PlacedScale)).Order());
    }

    /// <summary>The room's use for any NPC, judged through the reader that takes the NPC's body from its records: an input made without it judges a
    /// standard Nord man in every NPC's place.</summary>
    internal static AccessUseResult Judged(Scene s, FixturePlugin bar, AccessCalibration cal, string who, Action<AccessCheckInput>? also = null, bool lookPast = false)
    {
        using var store = new AccessSavedRunTests.StoreDir(); int read = 0;
        var u = Assert.Single(AccessS2ReuseTests.Run(s, [s.F.Master, bar], store, i => i with { Calibration = cal, PastHeadRoom = lookPast }, judged: i => { JudgedAs(s, i, who); also?.Invoke(i); read++; }).Result.Uses, x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass));
        Assert.Equal((int?)1, u.SpeaksFor); Assert.Equal(2, read);
        return u;
    }

    /// <summary>Where the strict body of the NPC the check judges walks in the room it was given, from <paramref name="from"/> to each place of <paramref name="to"/>.
    /// <paramref name="under"/> puts another height in place of the one the shipped file gives its body: the lowest it walks under.</summary>
    static string Walks(Scene s, FixtureRoom hall, AccessCheckInput judged, Vector2 from, float? under, params (string Name, Vector2 At)[] to)
    {
        var (g, at) = Judging(s, hall, judged, under); var reach = g.Reach([at(from)], AccessPass.Strict);
        return Named(to.Where(t => reach.Contains(at(t.At))));
    }

    /// <summary>The same for the generous body; <paramref name="gaps"/>: whether it walks over breaks in the navmesh.</summary>
    static string WalksWide(Scene s, FixtureRoom hall, AccessCheckInput judged, Vector2 from, bool gaps, params (string Name, Vector2 At)[] to)
    {
        var (g, at) = Judging(s, hall, judged, null); var reach = g.Reach([at(from)], AccessPass.Generous, gaps: gaps);
        return Named(to.Where(t => reach.Contains(at(t.At))));
    }

    /// <summary>Which places join <paramref name="from"/> over neighbouring places that the strict walk from <paramref name="start"/> does not get to, whatever stands on them:
    /// with no break in the navmesh, no walk gets further than these without coming back over ground the strict walk has.</summary>
    static string Beside(Scene s, FixtureRoom hall, AccessCheckInput judged, Vector2 start, Vector2 from, params (string Name, Vector2 At)[] to)
    {
        var (g, at) = Judging(s, hall, judged, null); var inside = g.Reach([at(start)], AccessPass.Strict);
        var seen = new HashSet<int> { at(from) }; var q = new Queue<int>(seen); Assert.DoesNotContain(at(from), inside);
        while (q.TryDequeue(out var k))
            foreach (int n in Enumerable.Range(0, g.Samples.Count).Where(n => !inside.Contains(n) && Vector3.Distance(g.Samples[n].P, g.Samples[k].P) < 2 * AccessNpcGround.Step)) if (seen.Add(n)) q.Enqueue(n);
        return Named(to.Where(t => seen.Contains(at(t.At))));
    }

    static string Named(IEnumerable<(string Name, Vector2 At)> to) => string.Join(", ", to.Select(t => t.Name).DefaultIfEmpty("neither"));

    static (AccessNpcGround G, Func<Vector2, int> At) Judging(Scene s, FixtureRoom hall, AccessCheckInput judged, float? under)
    {
        var view = judged.Scenes!.Build(AccessArms.Combined, []).View!; string cell = hall.Cell.ToString();
        var actors = view.Uses(cell).Single(c => c.Use.Kind == AccessCheckKind.NpcAccess && s.InFocus(c.Use.Target) && AccessActors.IsToken(c.Use.ActorOrClass)).Actors!;
        var hers = AccessNpcWalker.Of(judged.Calibration, actors, AccessNpcBody.HeadRoomSpeaksFor(judged.Calibration, actors));
        Assert.True(hers.HeadRoom is { Strict: 131, Generous: 128 }, $"the body judged has the ends {hers.HeadRoom}");
        var g = new AccessNpcGround(view.Scene(cell)!, judged.Calibration, under is { } u ? hers with { HeadRoom = hers.HeadRoom! with { Strict = u, StrictInclusive = true } } : hers);
        return (g, p => Enumerable.Range(0, g.Samples.Count).MinBy(k => Vector2.DistanceSquared(new(g.Samples[k].P.X, g.Samples[k].P.Y), p)));
    }

    [Theory]
    [InlineData("Orc man", 100, true)] [InlineData("Orc man", 135, true)] [InlineData("Orc man", 200, false)]
    [InlineData("Breton woman", 100, true)] [InlineData("Breton woman", 130, true)] [InlineData("Breton woman", 135, false)] [InlineData("Wood Elf man", 130, true)] [InlineData("Wood Elf man", 131, false)] [InlineData("Nord woman", 130, true)]
    [InlineData("Breton woman", 136, false)] [InlineData("Nord woman", 131, false)]
    public void A_height_that_stays_open_hides_no_other_thing_in_the_way(string who, float underside, bool open)
    {
        // the shipped file does not settle how near this chair the walking ground must come, so the chair holds the use open by itself
        var alone = Codes(null); var both = Codes(underside);
        Assert.True(alone.Count > 0 && !alone.Contains(NotAssessedCode.NpcHeadRoomUnmeasured), "without the beam: " + string.Join(", ", alone));
        Assert.True(alone.All(both.Contains), $"without the beam {string.Join(", ", alone)}; with it {string.Join(", ", both)}");
        Assert.True(open == both.Contains(NotAssessedCode.NpcHeadRoomUnmeasured), $"the beam at {underside}: {string.Join(", ", both)}");

        List<NotAssessedCode> Codes(float? beam)
        {
            using var s = new Scene("Hsb" + beam + who[..1] + who[^5]);
            var hall = s.BuildHall(); var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
            var (npc, _) = s.F.Npc("Guest"); Dress(s.F.Master, npc, Body(who));
            s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
            var bar = s.F.Plugin("Bar"); bar.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16));
            if (beam is { } u) s.L(bar.Solid(hall, new Vector3(500, 256, u), new Vector3(32, 512, 16)), "beam");
            var o = Judged(s, bar, AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath), who, lookPast: true).Outcome;
            return [.. (o.Reason is { } first ? new[] { first.Code } : []).Concat(o.AlsoWithheldBy.Select(w => w.Reason.Code))];
        }
    }

    /// <summary>The Nord woman of the tests here under a beam at 130 u, which is not settled for her. Without the setting the head room is all that is said, the use's own row says that what else blocks the way was not looked for
    /// and which setting looks, and the count the modder sees, read back from the saved result, holds the use; with it the other reasons are named and nothing is said to be skipped. A result saved without the setting is not used again with it.</summary>
    [Fact]
    public void Without_the_setting_a_use_held_at_an_open_height_says_that_what_else_blocks_was_not_looked_for()
    {
        using var s = new Scene("Hso");
        var hall = s.BuildHall(); var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        var (npc, _) = s.F.Npc("Guest"); Dress(s.F.Master, npc, Body("Nord woman"));
        s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
        var bar = s.F.Plugin("Bar"); s.L(bar.Solid(hall, new Vector3(500, 256, 130), new Vector3(32, 512, 16)), "beam");
        var cal = AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath);
        using var store = new AccessSavedRunTests.StoreDir();
        AccessSavedRunTests.Ran Scan(bool past) => AccessS2ReuseTests.Run(s, [s.F.Master, bar], store, i => i with { Calibration = cal, PastHeadRoom = past }, judged: i => JudgedAs(s, i, "Nord woman"));
        bool Reused(AccessSavedRunTests.Ran r) => r.Of(hall.Cell.ToString()).Reused;
        // the use alone, as the saved result gives it back
        AccessCheckResult One(AccessSavedRunTests.Ran r) => AccessJson.Read<AccessCheckResult>(AccessJson.Write(r.Result with { Uses = [Assert.Single(r.Result.Uses, x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass))] }));
        static AccessJoinResult Join(AccessCheckResult r) => AccessJoin.Join(Scene.Receipt(r, arms: r.Configuration!.Arms), Scene.Receipt(r with { Kind = AccessCheckKind.PlayerAccess, Uses = [] }, AccessProgramState.Skipped), []);
        static List<NotAssessedCode> Codes(AccessCheckResult r) => [r.Uses[0].Outcome.Reason!.Code, .. r.Uses[0].Outcome.AlsoWithheldBy.Select(w => w.Reason.Code)];

        var first = Scan(false); var again = Scan(false); var looked = Scan(true);
        Assert.Equal((false, true, false), (Reused(first), Reused(again), Reused(looked)));
        const string left = "For 1 of them the check skipped the extra walk past the head room, which shows what else blocks the way; the setting \"look past head room\" (--look-past-head-room) turns it on.";
        foreach (var off in new[] { One(first), One(again) })
        {
            Assert.Equal([NotAssessedCode.NpcHeadRoomUnmeasured], Codes(off));
            Assert.Equal((bool?)false, off.Uses[0].WalkedPastHeadRoom);
            Assert.EndsWith(" " + left, Join(off).Words!.NotSettled);
            Assert.Contains(left, AccessReasons.Page(off.Uses, off.Configuration), StringComparison.Ordinal);
            Assert.Contains("What else blocks the way was not looked for, because the setting \"look past head room\" was off. |", AccessReasons.Page(off.Uses, off.Configuration), StringComparison.Ordinal);
        }
        var on = One(looked);
        Assert.True(Codes(on).Count > 1 && Codes(on).Contains(NotAssessedCode.NpcHeadRoomUnmeasured), string.Join(", ", Codes(on)));
        Assert.Equal((bool?)true, on.Uses[0].WalkedPastHeadRoom);
        Assert.DoesNotContain("look past head room", Join(on).Words!.NotSettled + AccessReasons.Page(on.Uses, on.Configuration), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void With_the_open_height_left_aside_a_beam_the_NPC_is_known_not_to_pass_still_stops_it(bool lowBeam)
    {
        // one way holds a beam at 100 u, which stops a Nord by measurement; the other a beam at 130 u, not settled for her, and past it a box that leaves 46 u:
        // the way under the low beam is no way, so the narrow opening is on the only one left
        using var s = new Scene("Hsk" + lowBeam);
        var hall = s.BuildHall(); var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        var (npc, _) = s.F.Npc("Guest"); Dress(s.F.Master, npc, Body("Nord woman"));
        s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
        var bar = s.F.Plugin("Bar"); s.L(bar.Solid(hall, new Vector3(560, 256, 0), new Vector3(320, 32, 200)), "divider");
        s.L(bar.Solid(hall, new Vector3(480, 392, 130), new Vector3(32, 240, 16)), "open beam");
        s.L(bar.Solid(hall, new Vector3(620, 369, 0), new Vector3(32, 194, 96)), "box");
        if (lowBeam) s.L(bar.Solid(hall, new Vector3(560, 120, 100), new Vector3(32, 240, 16)), "low beam");
        // with the low beam she does not get to the chair even if she passes under the one at 130 u: a box past it is in her way; without it she needs neither beam
        var o = Judged(s, bar, AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath), "Nord woman", i =>
        {
            foreach (float? under in new float?[] { null, 130 }) Assert.Equal(lowBeam ? "neither" : "chair", Walks(s, hall, i, new(200, 256), under, ("chair", new(960, 400))));
            Assert.Equal("chair", WalksWide(s, hall, i, new(200, 256), true, ("chair", new(960, 400))));
        }, lookPast: true).Outcome;
        var codes = o.AlsoWithheldBy.Select(w => w.Reason.Code).Append(o.Reason!.Code).ToList();
        Assert.True(lowBeam == codes.Contains(NotAssessedCode.NpcWallUnmeasured), string.Join(", ", codes));
        // with the other way clear, the beam over this one is not in hers
        Assert.Equal(lowBeam, codes.Contains(NotAssessedCode.NpcHeadRoomUnmeasured));
    }

    [Theory]
    [InlineData("over the way", 130f)] [InlineData("over the chair", 130f)] [InlineData("nothing", null)]
    public void A_beam_over_a_dead_end_is_not_named_for_the_way_to_the_chair(string other, float? want)
    {
        // a corner closed on three sides, its mouth under a beam at 129 u; the way to the chair goes past it: under a beam at 130 u, up to one over the chair's front, or clear.
        // The Nord woman is stopped at 128 u and passes at 131 u: neither height is settled for her
        using var s = new Scene("Hsd" + other.Split(' ')[^1]);
        var hall = s.BuildHall(); var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        var (npc, _) = s.F.Npc("Guest"); Dress(s.F.Master, npc, Body("Nord woman"));
        s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
        var bar = s.F.Plugin("Bar"); s.L(bar.Solid(hall, new Vector3(240, 432, 0), new Vector3(32, 160, 200)), "corner wall");
        s.L(bar.Solid(hall, new Vector3(112, 368, 129), new Vector3(224, 32, 16)), "corner beam");
        var named = other switch
        {
            "over the way" => s.L(bar.Solid(hall, new Vector3(600, 256, 130), new Vector3(32, 512, 16)), "way beam"),
            "over the chair" => s.L(bar.Solid(hall, new Vector3(960, 410, 130), new Vector3(64, 8, 16)), "chair beam"),
            _ => null,
        };
        var o = Judged(s, bar, AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath), "Nord woman", i =>
        {
            Vector2 guest = new(200, 256), corner = new(112, 440); (string, Vector2)[] to = [("chair", new(960, 400)), ("corner", corner)];
            // she gets to neither under a beam that is not settled for her; one who passes at 130 u and not at 129 u gets to the chair without the corner,
            // so the walk needs the other beam's height and not the corner's; the corner's beam is all that shuts it, and nothing leads out of it but its mouth
            Assert.Equal(other == "nothing" ? "chair" : "neither", Walks(s, hall, i, guest, null, to));
            Assert.Equal("chair", Walks(s, hall, i, guest, 130, to));
            Assert.Equal("chair, corner", Walks(s, hall, i, guest, 129, to));
            Assert.Equal("corner", Walks(s, hall, i, corner, null, [("guest", guest), .. to]));
            // the generous body passes under both beams
            Assert.Equal("chair, corner", WalksWide(s, hall, i, guest, true, to));
            AccessSavedMovesTests.Same(s, i);
        }).Outcome;
        Assert.Equal(want is { } h ? $"{h} {named!.Key}" : "none", Heights(o));
    }

    [Fact]
    public void Of_two_steps_onto_one_place_only_the_one_the_generous_walk_takes_makes_a_route()
    {
        // the lower solid is over a step from 1 to 3 that is not taken, the higher over the one from 2 to 3 that is; 3 leads on
        (int, int, (int, float))[] stops = [(1, 3, (7, 129f)), (2, 3, (8, 130f))]; bool Taken(int from, int to) => (from, to) == (2, 3);
        Assert.Equal((8, 130f), AccessNpcGround.OnRoute(stops, Taken, new HashSet<int> { 3 }));
        Assert.Null(AccessNpcGround.OnRoute(stops, Taken, new HashSet<int> { 4 }));
        Assert.Null(AccessNpcGround.OnRoute(stops[..1], Taken, new HashSet<int> { 3 }));
    }

    [Fact]
    public void An_object_lower_elsewhere_is_named_as_high_as_it_hangs_over_the_seat()
    {
        // one object of two slabs: over the chair at 130 u, and beside the way at 129 u, where a step under it leads only back out from under it
        using var s = new Scene("Hsl");
        var hall = s.BuildHall(); var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        var (npc, _) = s.F.Npc("Guest"); Dress(s.F.Master, npc, Body("Nord woman"));
        s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
        var bar = s.F.Plugin("Bar");
        var two = s.F.StaticOf("TwoSlabs", new FixtureMesh([new FixtureBox(new(-24, 452, 130), new(24, 468, 146), AccessFixture.Static), new FixtureBox(new(-584, 232, 129), new(-536, 280, 146), AccessFixture.Static)], []));
        var both = s.L(bar.Place(hall, two, new Vector3(960, 0, 0)), "two slabs");
        var o = Judged(s, bar, AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath), "Nord woman", i =>
        {
            Vector2 guest = new(200, 256), low = new(400, 256); (string, Vector2)[] to = [("chair", new(960, 400)), ("under the low slab", low)];
            foreach (float? under in new float?[] { null, 130 }) Assert.Equal("chair", Walks(s, hall, i, guest, under, to));
            Assert.Equal("chair, under the low slab", WalksWide(s, hall, i, guest, true, to));
            Assert.Equal("under the low slab", Beside(s, hall, i, guest, low, to));
            // asked for ground at the chair that the walk is at already, nothing is left but what hangs over the last stretch: this object, 129 u beside the way and 130 u over the chair
            var (g, at) = Judging(s, hall, i, null); int Ref(FixtureRef r) => g.Scene.Refs.Single(x => x.Key == r.Key).Index;
            Vector3 stand = g.Samples[at(new(960, 400))].P, seat = new(960, 440, stand.Z); var inside = g.Reach([at(guest)], AccessPass.Strict); Assert.Contains(at(new(960, 400)), inside);
            Assert.Equal((Ref(both), 129f), Assert.Single(g.HeadRoomOn(g.Samples[at(low)].P, g.Samples[at(low)].P, null).Distinct()));
            Assert.Equal((Ref(both), 130f), Assert.Single(g.HeadRoomOn(stand, seat, Ref(chair)).Distinct()));
            Assert.Equal((Ref(both), 130f, AccessNpcGround.HeadRoomChoice.LastStretch), g.HeadRoomAtEdge(inside, new HashSet<int> { at(new(960, 400)) }, () => g.HeadRoomOn(stand, seat, Ref(chair)), Ref(chair)));
            Assert.Null(g.HeadRoomAtEdge(inside, new HashSet<int> { at(new(960, 400)) }, () => [], Ref(chair)));
        }).Outcome;
        Assert.Equal($"130 {both.Key}", Heights(o));
    }

    /// <summary>Each height an answer names, with its object.</summary>
    static string Heights(AccessOutcome o) => string.Join(" and ", o.AlsoWithheldBy.Select(w => w.Reason).Prepend(o.Reason!).Where(r => r.Code == NotAssessedCode.NpcHeadRoomUnmeasured)
        .Select(r => $"{r.Parts["height"]} {r.Parts["object"].Split('(')[^1].TrimEnd(')')}").DefaultIfEmpty("none"));

    /// <summary>Two ways to the chair, one shut by a beam at 100 u, the other under a beam at 130 u (where <paramref name="beam"/>) and then past a box that leaves 46 u.</summary>
    internal static (Scene S, FixtureRoom Hall, FixturePlugin Bar, FixtureRef? Way) TwoWays(string name, Func<float, float, bool>? omitNav = null, bool beam = true)
    {
        var s = new Scene(name);
        var hall = s.BuildHall(omitNav: omitNav); var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        var (npc, _) = s.F.Npc("Guest"); Dress(s.F.Master, npc, Body("Nord woman"));
        s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
        var bar = s.F.Plugin("Bar"); s.L(bar.Solid(hall, new Vector3(560, 256, 0), new Vector3(320, 32, 200)), "divider");
        var way = beam ? s.L(bar.Solid(hall, new Vector3(480, 392, 130), new Vector3(32, 240, 16)), "open beam") : null;
        s.L(bar.Solid(hall, new Vector3(620, 369, 0), new Vector3(32, 194, 96)), "box");
        s.L(bar.Solid(hall, new Vector3(560, 120, 100), new Vector3(32, 240, 16)), "low beam");
        return (s, hall, bar, way);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void A_slab_over_a_dead_end_gives_way_to_a_beam_on_a_way_that_another_thing_also_closes(bool broken)
    {
        // beside the guest a small slab hangs at 129 u over open floor: a step under it leads only back out from under it. With a break in the navmesh beside it, over whole floor, it may lead on:
        // how wide a break an NPC walks over is not measured, and past this one is the ground past the open beam
        var (s, hall, bar, way) = TwoWays("Hsp" + broken, broken ? (x, y) => x > 320 && x < 576 && y > 384 && y < 448 : null); using var _s = s;
        var low = s.L(bar.Solid(hall, new Vector3(264, 408, 129), new Vector3(64, 64, 16)), "slab");
        var o = Judged(s, bar, AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath), "Nord woman", i =>
        {
            Vector2 guest = new(200, 256), slab = new(264, 408), past = new(540, 480); (string, Vector2)[] to = [("chair", new(960, 400)), ("past the open beam", past), ("under the slab", slab)];
            // passing at 130 u gets her past that beam but not to the chair; passing at 129 u as well adds the place under the slab alone
            Assert.Equal("neither", Walks(s, hall, i, guest, null, to));
            Assert.Equal("past the open beam", Walks(s, hall, i, guest, 130, to));
            Assert.Equal("past the open beam, under the slab", Walks(s, hall, i, guest, 129, to));
            Assert.Equal("chair, past the open beam, under the slab", WalksWide(s, hall, i, guest, true, to));
            // whatever a body passes, from one neighbouring place to the next the slab's place leads nowhere else and the open beam's leads to the chair: only the break joins the two
            Assert.Equal("under the slab", Beside(s, hall, i, guest, slab, to));
            Assert.Equal("chair, past the open beam", Beside(s, hall, i, guest, new(584, 424), to));
            var (g, at) = Judging(s, hall, i, null);
            Assert.Equal(broken, g.Gaps(at(new(312, 424)), AccessPass.Generous, true).Any(x => x.To == at(new(584, 424))));
            Assert.Equal("under the slab", Beside(s, hall, i, guest, new(312, 424), to));
            // how the beam was chosen travels with it: under the slab alone nothing but its height is in question, past the open beam a box stands too, and to no ground no way is claimed
            if (!broken)
            {
                int Ref(FixtureRef r) => g.Scene.Refs.Single(x => x.Key == r.Key).Index; var inside = g.Reach([at(guest)], AccessPass.Strict);
                (int, float, AccessNpcGround.HeadRoomChoice)? To(params Vector2[] goal) => g.HeadRoomAtEdge(inside, goal.Select(at).ToHashSet(), () => [], null);
                Assert.Equal((Ref(low), 129f, AccessNpcGround.HeadRoomChoice.OnlyHeadRoom), To(slab));
                Assert.Equal((Ref(way!), 130f, AccessNpcGround.HeadRoomChoice.OnlyHeadRoom), To(past));
                Assert.Equal((Ref(way!), 130f, AccessNpcGround.HeadRoomChoice.LeadsOn), To(new Vector2(960, 400)));
                Assert.Equal((Ref(low), 129f, AccessNpcGround.HeadRoomChoice.NoRouteShown), To());
            }
            AccessSavedMovesTests.Same(s, i);
        }).Outcome;
        Assert.Equal(broken ? $"129 {low.Key}" : $"130 {way!.Key}", Heights(o));
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void The_moves_read_to_name_a_height_are_kept_and_counted_only_where_moves_are_saved(bool saved)
    {
        var (s, _, bar, _) = TwoWays("Hsm" + saved); using var _s = s;
        var grounds = new List<AccessNpcGround>(); int named = 0;
        Judged(s, bar, AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath), "Nord woman", i =>
        {
            var u = NpcAccessCheck.Run(i, new NpcAccessOptions { SavedMoves = saved, GroundBuilt = grounds.Add }).Uses.Single(x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass));
            named += Heights(u.Outcome).StartsWith("130 ", StringComparison.Ordinal) ? 1 : 0;
        });
        Assert.Equal(2, named);
        Assert.Equal(saved, grounds.Any(g => g.WideMovesHeld.Places > 0));
        foreach (var g in grounds)
        {
            var (places, bytes) = g.WideMovesHeld; long all = g.HeldBytes; Assert.True(bytes >= places * 56L);
            ((Dictionary<int, int[]>)typeof(AccessNpcGround).GetField("_wideMoves", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(g)!).Clear();
            Assert.Equal(bytes, all - g.HeldBytes);
        }
    }

    [Theory]
    [InlineData(100, "one way", "Accessible")] [InlineData(200, "one way", "Accessible")]
    [InlineData(100, "none", "Accessible")] [InlineData(200, "none", "Accessible")]
    [InlineData(0, "one beam", "head room")] [InlineData(100, "one beam", "head room")] [InlineData(200, "one beam", "head room")]
    [InlineData(100, "two beams", "head room")] [InlineData(200, "two beams", "head room")]
    public void A_low_beam_matters_only_when_it_hangs_over_every_way(int divider, string beams, string want)
    {
        // a wall down the middle makes two ways to the chair: 116.9 u beams hang over neither, over one, or over both, as one beam or as two that touch a wall higher than they are
        using var s = new Scene("Hsw" + divider + beams.Replace(" ", ""));
        var hall = s.BuildHall(); var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        var (npc, _) = s.F.Npc("Guest"); Dress(s.F.Master, npc, Body("Breton woman"));
        s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
        var bar = s.F.Plugin("Bar"); bar.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16));
        if (divider > 0) s.L(bar.Solid(hall, new Vector3(560, 256, 0), new Vector3(320, 32, divider)), "divider");
        if (beams == "one beam") s.L(bar.Solid(hall, new Vector3(560, 256, 116.9f), new Vector3(32, 512, 16)), "beam");
        if (beams is "one way" or "two beams") s.L(bar.Solid(hall, new Vector3(560, 120, 116.9f), new Vector3(32, 240, 16)), "beam 1");
        if (beams == "two beams") s.L(bar.Solid(hall, new Vector3(560, 392, 116.9f), new Vector3(32, 240, 16)), "beam 2");
        var u = Judged(s, bar, WithShippedHeadRoom(), "Breton woman");
        Assert.True((u.Outcome.Reason?.Code == NotAssessedCode.NpcHeadRoomUnmeasured ? "head room" : u.Outcome.Kind.ToString()) == want, $"{divider} {beams}: {AccessHeadRoomTests.Line(s, u)}");
    }

    [Fact]
    public void Answers_saved_before_a_body_was_measured_at_a_height_are_judged_again_on_the_new_file()
    {
        // the shipped file, and the same file without the 131 u of the Nord man and woman, from which any body of that height is judged, both read from disk as a scan reads them
        using var files = new AccessSavedRunTests.StoreDir(); using var store = new AccessSavedRunTests.StoreDir();
        string now = Contracts.AccessCalibrationTests.ShippedPath, before = Path.Combine(files, "before.json");
        var doc = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(now))!;
        var bodies = doc["behaviours"]!.AsArray().Single(b => (string?)b!["id"] == AccessBehaviours.NpcHeadRoom)!["appliesTo"]!["actor"]!.AsArray();
        var own = bodies.Select(b => b!.AsObject()).Where(b => b.ContainsKey("strict")).ToList(); Assert.Equal(["male", "female"], own.Select(b => (string?)b["sex"]));
        foreach (var b in own) Assert.True(b.Remove("strict") && b.Remove("strictInclusive"));
        Directory.CreateDirectory(files); File.WriteAllText(before, doc.ToJsonString());

        using var s = new Scene("Hsk");
        var hall = s.BuildHall(); var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        var (npc, _) = s.F.Npc("Guest"); Dress(s.F.Master, npc, Body("Nord woman"));
        s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
        var bar = s.F.Plugin("Bar"); s.L(bar.Solid(hall, new Vector3(600, 256, 131), new Vector3(32, 512, 16)), "beam");
        FixturePlugin[] order = [s.F.Master, bar];
        (AccessRoomReuse Room, NotAssessedCode? Reason) Scan(string file)
        {
            var run = AccessSavedRunTests.Go(s, s.Input(Cal.Test, order) with { Calibration = AccessCalibration.ReadFile(file) }, order, store,
                i => AccessRunParts.Of(i, file, "engine-1", "reader-1"), _ => null);
            Assert.Equal(run.Fresh, AccessSavedRun.Answers(run.Result));
            return (run.Of(hall.Cell.ToString()), Assert.Single(run.Result.Uses, x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass)).Outcome.Reason?.Code);
        }
        var first = Scan(before);
        Assert.Equal((false, (NotAssessedCode?)NotAssessedCode.NpcHeadRoomUnmeasured), (first.Room.Reused, first.Reason));
        Assert.True(Scan(before).Room.Reused, "the same file: the saved answer is used");
        var then = Scan(now);
        Assert.False(then.Room.Reused, "another file: the saved answer is not used");
        Assert.EndsWith(" again because the check's measured limits changed.", then.Room.Why, StringComparison.Ordinal);
        Assert.NotEqual(NotAssessedCode.NpcHeadRoomUnmeasured, then.Reason);
    }
}
