using System.Numerics;
using System.Text.Json.Nodes;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>The planted room (Moorside Inn, Morthal): two parts joined by one narrow piece of walking ground, and a mod's wardrobe, 162 u wide, 65 u
/// deep and 184 u high, across it, for Jonna (a woman of RedguardRace) and Lurbuk (a man of OrcRace, 1.045 high). The wall row is asked of
/// each object, with its own collision layer and depth and whether it closes the whole way.</summary>
public class AccessWallPerObjectTests
{
    internal static readonly FormKey Redguard = FormKey.Factory("013748:Skyrim.esm"), Orc = FormKey.Factory("013747:Skyrim.esm");
    const string Wall = AccessBehaviours.NpcWallOnWalkingGround;

    internal static JsonObject Count(string cls, float depth, string layer, FormKey race, string name, string sex, float height, int stopped = 4) => new()
    {
        ["class"] = cls, ["numerator"] = stopped, ["denominator"] = 4, ["scored"] = true, ["depth"] = depth, ["solidLayer"] = layer,
        ["conditions"] = new JsonArray(AccessScopeConditions.SolidClosesTheWay),
        ["games"] = new JsonArray(new JsonObject { ["game"] = "T1", ["trials"] = 2 }, new JsonObject { ["game"] = "T2", ["trials"] = 2 }),
        ["actor"] = new JsonObject { ["body"] = "adult", ["race"] = race.ToString(), ["raceName"] = name, ["sex"] = sex, ["raceHeight"] = height, ["ownHeight"] = 1, ["placedScale"] = 1, ["underside"] = "flat", ["gait"] = "walk" },
    };

    /// <summary>The diagnostic calibration, whose wall row is read by cases and holds only these.</summary>
    internal static AccessCalibration Cases(params JsonObject[] counts) => Cases(false, counts);

    /// <summary>The same, with <paramref name="openGap"/> the row of gaps in walking ground open too, so that the generous body crosses them.</summary>
    internal static AccessCalibration Cases(bool openGap, params JsonObject[] counts)
    {
        var path = Path.Combine(Path.GetDirectoryName(Contracts.AccessCalibrationTests.TestPath())!, "test-diagnostic-solids.json");
        var doc = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var row = doc["behaviours"]!.AsArray().Select(n => n!.AsObject()).Single(o => (string?)o["id"] == Wall);
        row.Remove("answer"); row["status"] = "cases"; row["counts"] = new JsonArray([.. counts]);
        if (openGap)
        {
            var gap = doc["behaviours"]!.AsArray().Select(n => n!.AsObject()).Single(o => (string?)o["id"] == AccessBehaviours.NpcWalkingGroundGap);
            gap["status"] = "open"; gap["generous"] = null; gap["strict"] = null;
        }
        return AccessCalibration.Parse(System.Text.Encoding.UTF8.GetBytes(doc.ToJsonString()), "test-wardrobe.json", allowTest: true);
    }

    static AccessCalibration Wardrobe(float depth = 65, string layer = AccessFixture.Static) =>
        Cases(Count("wardrobe, Jonna", depth, layer, Redguard, "RedguardRace", "female", 1f), Count("wardrobe, Lurbuk", depth, layer, Orc, "OrcRace", "male", 1.045f));

    /// <summary>The planted room: the door in the west part, a chair in the east part, the wardrobe over the link (or beside it).</summary>
    static (Scene S, FixtureRef Chair, FixturePlugin Mod, FixtureRef Wardrobe) Room(string prefix, float wardrobeY = 256, bool secondWay = false, FormKey? lurbuk = null, bool roofed = false, string? sides = null, bool halves = false, bool gap = false)
    {
        var s = new Scene(prefix);
        // walking ground everywhere but a band x 448..576, crossed by one link 128 u wide at y 192..320 (and by a second one in the north)
        var hall = s.BuildHall(omitNav: (x, y) => x is > 448 and < 576 && y is not (> 192 and < 320) && !(secondWay && y > 384) || gap && x is > 704 and < 768);
        var chair = s.Chairs(hall, 1, 960, 960, 440, sides is null ? null : s.F.Chair("Bed", [new FixtureEntry(new Vector3(0, -2, 34), 0, "Lay", sides)]))[0];
        s.Focus(chair);
        foreach (var (name, race, kin, sex, height, y) in new[] { ("Jonna", Redguard, "RedguardRace", AccessNpcSex.Female, 1f, 150f), ("Lurbuk", lurbuk ?? Orc, "OrcRace", AccessNpcSex.Male, 1.045f, 350f) })
        {
            var (npc, _) = s.F.Npc(name);
            s.L(s.F.Master.Actor(hall, npc, new Vector3(200, y, 0)), name.ToLowerInvariant());
            s.Bodies[npc] = (height, 1f, AccessNpcBodyKind.Adult); s.Races[npc] = (race, kin, sex);
        }
        // as in the inn: a roof over everything, and a post where the door brings an NPC in
        if (roofed) s.L(s.F.Master.Solid(hall, new Vector3(s.Width / 2, s.Depth / 2, 700), new Vector3(s.Width, s.Depth, 16)), "roof");
        if (roofed) s.L(s.F.Master.Solid(hall, new Vector3(64, 256, 0), new Vector3(24, 24, 200)), "door post");
        var mod = s.F.Plugin("Mod");
        var wardrobe = s.L(mod.Solid(hall, new Vector3(512, wardrobeY, 0), new Vector3(halves ? 81 : 162, 65, 184), MathF.PI / 2), "wardrobe");
        if (halves) s.L(mod.Solid(hall, new Vector3(512, wardrobeY + 81, 0), new Vector3(81, 65, 184), MathF.PI / 2), "other half");
        return (s, chair, mod, wardrobe);
    }

    static AccessRun Run(Scene s, FixturePlugin mod, AccessCalibration cal)
    {
        var input = s.Input(Cal.Test, [s.F.Master, mod]) with { Calibration = cal, PastHeadRoom = true };
        var npc = NpcAccessCheck.Run(input);
        var player = PlayerAccessCheck.Run(input);
        var arms = s.Selection([s.F.Master, mod]);
        string setup = Scene.Ordinary.Setup!.Name;
        return new(npc, player, AccessCauses.Findings([npc, player]), AccessJoin.Join(Scene.Receipt(npc, setup: setup, arms: arms), Scene.Receipt(player, setup: setup, arms: arms), []));
    }

    static AccessUseResult ByRoom(Scene s, AccessCheckResult r) => r.Uses.Single(u => s.InFocus(u.Use.Target));

    [Fact]
    public void A_wardrobe_measured_for_these_two_NPCs_gives_one_warning_that_names_it()
    {
        var (s, chair, mod, wardrobe) = Room("Wo1");
        using var _s = s;
        var run = Run(s, mod, Wardrobe());
        var u = ByRoom(s, run.Npc);
        Assert.Equal((AccessOutcomeKind.Lost, AccessStep.OnTheWay), (u.Outcome.Kind, u.Outcome.Step));
        var unit = Assert.Single(Assert.Single(run.Join.Warnings, w => w.Impacts.Any(i => i.Use.Kind == AccessCheckKind.NpcAccess)).Units);
        Assert.Equal((wardrobe.Key.ToString(), mod.FileName), (unit.FormKey, unit.Plugin));
    }

    [Theory]
    [InlineData("another depth")]
    [InlineData("another layer")]
    [InlineData("another NPC")]
    [InlineData("the shipped file")]
    public void A_wardrobe_nobody_tried_is_not_settled_and_the_sentence_says_what_was_not_tried(string what)
    {
        var (s, chair, mod, wardrobe) = Room("Wo2", lurbuk: what == "another NPC" ? FormKey.Factory("013746:Skyrim.esm") : null);
        using var _s = s;
        var cal = what switch { "another depth" => Wardrobe(depth: 80), "another layer" => Wardrobe(layer: "SKYL_CLUTTER"), "another NPC" => Wardrobe(), _ => Scene.Calibration(Cal.Shipped) };
        var run = Run(s, mod, cal);
        Assert.DoesNotContain(run.Join.Warnings, w => w.Impacts.Any(i => i.Use.Kind == AccessCheckKind.NpcAccess));
        var why = ByRoom(s, run.Npc).Outcome.Reason;
        var also = ByRoom(s, run.Npc).Outcome.AlsoWithheldBy.Select(w => w.Reason);
        var closed = Assert.Single(also.Prepend(why!), x => x.Code == NotAssessedCode.NpcWayClosedUnmeasured);
        Assert.Equal((s.Name(wardrobe), mod.FileName, "65", s.Name(chair)), (closed.Parts["object"], closed.Parts["mod"], closed.Parts["depth"], closed.Parts["target"]));
        Assert.Contains("jonna", s.Sub(closed.Parts["actor"])); Assert.Contains("lurbuk", s.Sub(closed.Parts["actor"]));
    }

    /// <summary>The inn as it is, under the shipped calibration: the lab measured no NPC of these two bodies under a ceiling and tried no such
    /// wardrobe. The wardrobe that closes the way is said first, the head room beside it, and the door, whose own arrival stands in a
    /// post, is no reason for the two NPCs who start in the room.</summary>
    [Theory]
    [InlineData(256f)]
    [InlineData(60f)]
    public void Under_a_ceiling_nobody_measured_the_wardrobe_across_the_way_is_still_named(float wardrobeY)
    {
        var (s, chair, mod, wardrobe) = Room("Wo4", wardrobeY, roofed: true);
        using var _s = s;
        var run = Run(s, mod, Scene.Calibration(Cal.Shipped));
        Assert.DoesNotContain(run.Join.Warnings, w => w.Impacts.Any(i => i.Use.Kind == AccessCheckKind.NpcAccess));
        var o = ByRoom(s, run.Npc).Outcome;
        Assert.Equal(AccessOutcomeKind.NotAssessed, o.Kind);
        var said = o.AlsoWithheldBy.Select(w => w.Reason).Prepend(o.Reason!).ToList();
        Assert.DoesNotContain(said, r => r.Code == NotAssessedCode.NpcStartObstructed);
        var head = Assert.Single(said, r => r.Code == NotAssessedCode.NpcHeadRoomUnmeasured);
        Assert.Contains("jonna", s.Sub(head.Parts["actor"])); Assert.Contains("lurbuk", s.Sub(head.Parts["actor"]));
        if (wardrobeY != 256f) { Assert.DoesNotContain(said, r => r.Code == NotAssessedCode.NpcWayClosedUnmeasured); return; }
        Assert.Equal(NotAssessedCode.NpcWayClosedUnmeasured, o.Reason!.Code);
        Assert.Equal((s.Name(wardrobe), "65", s.Name(chair)), (o.Reason.Parts["object"], o.Reason.Parts["depth"], o.Reason.Parts["target"]));
    }

    /// <summary>The same measured wardrobe with a second way past it, or standing beside the link: it closes nothing, so the row that was
    /// measured on a closed way says nothing of it.</summary>
    [Theory]
    [InlineData(true, 256)]
    [InlineData(false, 60)]
    public void A_measured_wardrobe_that_leaves_a_way_open_is_no_loss(bool secondWay, float y)
    {
        var (s, _, mod, _) = Room("Wo3", y, secondWay);
        using var _s = s;
        var run = Run(s, mod, Wardrobe());
        Assert.DoesNotContain(run.Join.Warnings, w => w.Impacts.Any(i => i.Use.Kind == AccessCheckKind.NpcAccess));
        Assert.NotEqual(AccessOutcomeKind.Lost, ByRoom(s, run.Npc).Outcome.Kind);
    }

    /// <summary>Two halves of the wardrobe that close the link only together. Neither closes the way alone, and the measured case is one object that
    /// does, so it says nothing of either and there is no measured loss.</summary>
    [Fact]
    public void Two_objects_that_close_the_way_only_together_are_not_taken_for_the_measured_one()
    {
        var (s, _, mod, _) = Room("Wo6", 215.5f, halves: true);
        using var _s = s;
        var run = Run(s, mod, Wardrobe());
        Assert.DoesNotContain(run.Join.Warnings, w => w.Impacts.Any(i => i.Use.Kind == AccessCheckKind.NpcAccess));
        Assert.Equal(AccessOutcomeKind.NotAssessed, ByRoom(s, run.Npc).Outcome.Kind);
    }

    /// <summary>The wardrobe across the link, and a break in the navmesh further on: with the wardrobe gone the navmesh still does not join up, so the
    /// break is what is said, and the wardrobe is not said to close the only way.</summary>
    [Fact]
    public void A_wardrobe_before_a_break_in_the_navmesh_is_not_said_to_close_the_only_way()
    {
        var (s, _, mod, _) = Room("Wo7", gap: true);
        using var _s = s;
        var o = ByRoom(s, Run(s, mod, Scene.Calibration(Cal.Shipped)).Npc).Outcome;
        var said = o.AlsoWithheldBy.Select(w => w.Reason).Prepend(o.Reason!).ToList();
        Assert.Equal("NpcGapUnmeasured", string.Join(", ", said.Select(r => r.Code)));
    }

    /// <summary>A scene source that takes its time to name one object.</summary>
    sealed class SlowToName(IAccessSceneSource inner, FormKey slow, int milliseconds) : IAccessSceneSource
    {
        public AccessArmBuild Build(string arm, IReadOnlyList<RepairUnit> undo) => Hook(inner.Build(arm, undo));
        public AccessArmBuild Build(string arm, IReadOnlyList<RepairUnit> undo, string baseline) => Hook(inner.Build(arm, undo, baseline));
        AccessArmBuild Hook(AccessArmBuild b) => b.View is null ? b : b with { View = new View(b.View, slow, milliseconds) };

        sealed class View(IAccessArmView v, FormKey slow, int milliseconds) : IAccessArmView
        {
            public IReadOnlyList<string> Cells => v.Cells;
            public AccessScene? Scene(string cell) => v.Scene(cell);
            public IReadOnlyList<AccessCandidateUse> Uses(string cell) => v.Uses(cell);
            public IReadOnlyList<AccessArrival> Arrivals(string cell) => v.Arrivals(cell);
            public string? CellOf(FormKey reference) => v.CellOf(reference);
            public string Name(FormKey reference) { if (reference == slow) Thread.Sleep(milliseconds); return v.Name(reference); }
            public string Place(string cell) => v.Place(cell);
        }
    }

    /// <summary>Puzzle room 00268C read 222.89 s in all beside 437.75 s "naming why": the second walk was timed as naming, and the naming inside it
    /// once more. The wardrobe is named only in the reason the second walk finds, slowly here, so time counted twice passes the room's.</summary>
    /// <summary>Looking for other obstacles past unmeasured head room is asked for and off otherwise: it changes what is said of a use that is not settled,
    /// and no verdict, comparison or repair.</summary>
    [Fact]
    public void Past_unmeasured_head_room_other_obstacles_are_looked_for_only_where_asked()
    {
        var (s, _, mod, wardrobe) = Room("Wo9", roofed: true);
        using var _s = s;
        var input = s.Input(Cal.Shipped, [s.F.Master, mod]);
        Assert.False(input.PastHeadRoom);
        var off = NpcAccessCheck.Run(input); var on = NpcAccessCheck.Run(input with { PastHeadRoom = true });
        AccessUseResult a = ByRoom(s, off), b = ByRoom(s, on);
        Assert.Equal((AccessOutcomeKind.NotAssessed, NotAssessedCode.NpcHeadRoomUnmeasured), (a.Outcome.Kind, a.Outcome.Reason!.Code));
        Assert.Equal((AccessOutcomeKind.NotAssessed, NotAssessedCode.NpcWayClosedUnmeasured), (b.Outcome.Kind, b.Outcome.Reason!.Code));
        Assert.Contains(wardrobe.Key.ToString(), b.Outcome.Reason.Sentence);
        Assert.Equal(AccessJson.Write(a.Comparisons), AccessJson.Write(b.Comparisons));
        Assert.Equal((0, 0), (a.Repairs.Count, b.Repairs.Count));
        Assert.Equal((0, 0L), (off.SearchWork!.Rooms.Sum(r => r.SecondWalks), off.SearchWork.Tables.Sum(t => t.BodyTestsHeadRoomAside)));
        // said once, with the number of uses it goes for: in the list of what is not settled, which the app and the report print, and on the check's page
        const string left = "For 1 of them the check skipped the extra walk past the head room, so what else blocks the way there was not looked for.";
        static AccessJoinResult Join(AccessCheckResult r) => AccessJoin.Join(Scene.Receipt(r, arms: r.Configuration!.Arms), Scene.Receipt(r with { Kind = AccessCheckKind.PlayerAccess, Uses = [] }, AccessProgramState.Skipped), []);
        AccessCheckResult One(AccessCheckResult r) => AccessJson.Read<AccessCheckResult>(AccessJson.Write(r with { Uses = [ByRoom(s, r)] }));
        Assert.EndsWith(" " + left, Join(One(off)).Words!.NotSettled);
        Assert.DoesNotContain("not looked for", Join(One(on)).Words!.NotSettled);
        Assert.Contains(left, AccessReasons.Page(One(off).Uses, One(off).Configuration));
        Assert.DoesNotContain("not looked for", AccessReasons.Page(One(on).Uses, One(on).Configuration));
        // a result that does not say how it was made is not said to have looked, nor to have left nothing out
        const string unsaid = "This result does not record whether the check also looked for obstacles past head room the lab has not measured.";
        var old = One(off); old = old with { Configuration = old.Configuration! with { PastHeadRoom = null } };
        Assert.EndsWith(" " + unsaid, Join(old).Words!.NotSettled);
        Assert.Contains(unsaid, AccessReasons.Page(old.Uses, old.Configuration));
        Assert.True(on.SearchWork!.Rooms.Sum(r => r.SecondWalks) > 0 && on.SearchWork.Tables.Sum(t => t.BodyTestsHeadRoomAside) > 0);
    }

    /// <summary>The number of uses said to be left without the further walk is the number the option walks once more on the same input, whatever
    /// reason each gives: where the NPCs start inside a crate the head room is not among the reasons, and the walk is left out all the same.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void As_many_uses_are_said_to_be_left_without_the_further_walk_as_the_option_walks_again(bool startsCovered)
    {
        var (s, chair, mod, _) = Room("Wo10" + (startsCovered ? "c" : ""), roofed: true);
        using var _s = s;
        if (startsCovered) foreach (float y in new[] { 150f, 350f }) s.L(mod.Solid(chair.Room, new Vector3(200, y, 0), new Vector3(64, 64, 100)), "crate " + y);
        var input = s.Input(Cal.Shipped, [s.F.Master, mod]);
        var off = NpcAccessCheck.Run(input);
        int walked = NpcAccessCheck.Run(input with { PastHeadRoom = true }).SearchWork!.Rooms.Sum(r => r.SecondWalks);
        Assert.True(walked > 0, "the option walked nothing again");
        if (startsCovered) Assert.Contains(off.Uses, u => u.Outcome.Reason?.Code == NotAssessedCode.NpcStartObstructed);
        Assert.Contains($"For {walked} of them the check skipped the extra walk", AccessReasons.Page(off.Uses, off.Configuration));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_rooms_phases_never_add_up_to_more_than_the_room_took(bool table)
    {
        const int Slow = 700;
        var (s, _, mod, wardrobe) = Room(table ? "Wo8" : "Wo9", roofed: true);
        using var _s = s;
        var input = s.Input(Cal.Shipped, [s.F.Master, mod]) with { PastHeadRoom = true };
        var r = NpcAccessCheck.Run(input with { Scenes = new SlowToName(input.Scenes!, wardrobe.Key, Slow) }, new NpcAccessOptions { Table = table });
        var room = Assert.Single(r.SearchWork.Rooms);
        Assert.True(room.NamingSeconds >= Slow / 1000.0 * 0.95, $"naming {room.NamingSeconds}");
        Assert.True(room.SecondWalkWholeSeconds >= Slow / 1000.0 * 0.95, $"second walk {room.SecondWalkWholeSeconds}");
        foreach (var phase in new[] { room.ReadingSeconds, room.TableSeconds, room.NamingSeconds, room.SecondWalkSeconds }) Assert.True(phase >= -0.001, $"{room}");
        Assert.True(room.PhaseSeconds <= room.Seconds + 0.005, $"the phases add up to {room.PhaseSeconds} s of {room.Seconds} s");
        Assert.True(room.SecondsPerUse >= -0.005, $"{room.SecondsPerUse} s per use");
        Assert.True(r.SearchWork.EvidenceSeconds <= room.Seconds + 0.005, $"evidence {r.SearchWork.EvidenceSeconds} s of {room.Seconds} s");
    }

    [Fact]
    public void A_case_of_a_solid_across_the_way_names_its_layer_its_depth_and_the_NPC()
    {
        foreach (var part in new[] { "solidLayer", "depth", "actor" })
        {
            var c = Count("wardrobe", 65, AccessFixture.Static, Redguard, "RedguardRace", "female", 1f);
            c.Remove(part);
            Assert.Contains("does not name its collision layer, its depth and the NPC body", Assert.ThrowsAny<Exception>(() => Cases(c)).Message, StringComparison.Ordinal);
        }
    }

    /// <summary>The inn's bed names its left and right as the sides a sleeper gets in from, and which side the game reads each as is not
    /// settled. The wardrobe closes the way to every side of it, which is measured whichever they are: it is said first, the unknown side
    /// and the head room beside it. Where the wardrobe closes nothing, nothing is said of it.</summary>
    [Theory]
    [InlineData(256f, true)]
    [InlineData(256f, false)]
    [InlineData(60f, true)]
    public void A_wardrobe_across_the_only_way_is_named_for_a_bed_whose_sides_are_not_known(float wardrobeY, bool roofed)
    {
        var (s, bed, mod, wardrobe) = Room("Wo5", wardrobeY, roofed: roofed, sides: "Left, Right");
        using var _s = s;
        var use = ByRoom(s, Run(s, mod, Scene.Calibration(Cal.Shipped)).Npc);
        Assert.Equal(AccessActions.Lay, use.Use.Action);
        var entry = Assert.Single(use.Furniture!.Markers);
        Assert.False(entry.InRecord);
        Assert.Equal(AccessSidesFrom.Model, entry.From);
        Assert.Equal(AccessEntrySides.Left | AccessEntrySides.Right, entry.Allowed);
        var o = use.Outcome;
        var said = o.AlsoWithheldBy.Select(w => w.Reason).Prepend(o.Reason!).ToList();
        var side = Assert.Single(said, r => r.Code == NotAssessedCode.EntrySideSenseUnmeasured);
        Assert.Equal($"For {s.Name(bed)}, the record has no matching marker and the model names Right, Left.", side.Established);
        Assert.DoesNotContain("sitter", side.Sentence, StringComparison.Ordinal);
        Assert.Equal(roofed, said.Any(r => r.Code == NotAssessedCode.NpcHeadRoomUnmeasured));
        if (wardrobeY != 256f) { Assert.DoesNotContain(said, r => r.Code == NotAssessedCode.NpcWayClosedUnmeasured); return; }
        Assert.Equal((AccessStep.OnTheWay, NotAssessedCode.NpcWayClosedUnmeasured), (o.Step, o.Reason!.Code));
        Assert.Equal((s.Name(wardrobe), "65", s.Name(bed)), (o.Reason.Parts["object"], o.Reason.Parts["depth"], o.Reason.Parts["target"]));
    }

    /// <summary>How deep a solid is across the way takes a walk over the room's steps. It is measured only where a solid may close the way: where the
    /// bed is come to already (the wardrobe stands aside) nothing closes it. The scan's time is asked in that walk too.</summary>
    [Theory]
    [InlineData(256f, true)]
    [InlineData(60f, false)]
    public void How_deep_a_solid_is_is_measured_only_where_it_may_close_the_way(float wardrobeY, bool measured)
    {
        var (s, bed, mod, _) = Room(measured ? "Wo11" : "Wo12", wardrobeY, sides: "Left, Right");
        using var _s = s;
        static bool Here() => Environment.StackTrace.Contains("DepthAcrossWay", StringComparison.Ordinal);
        bool inside = false;
        AccessOutcome Said(Func<bool> stop) => ByRoom(s, NpcAccessCheck.Run(s.Input(Cal.Shipped, [s.F.Master, mod]) with { PastHeadRoom = true }, new NpcAccessOptions { Stop = stop })).Outcome;
        var whole = Said(() => { inside |= Here(); return false; });
        Assert.Equal(measured, inside);
        Assert.Equal(measured ? NotAssessedCode.NpcWayClosedUnmeasured : NotAssessedCode.EntrySideSenseUnmeasured, whole.Reason!.Code);
        if (!measured) return;
        // time that ends there, or in the walk past a solid: nothing is said of the wardrobe, which was not worked out to the end
        foreach (var walk in new[] { "DepthAcrossWay", "PastSolid" })
        {
            var cut = Said(() => Environment.StackTrace.Contains(walk, StringComparison.Ordinal));
            Assert.True(cut.Reason!.Code == NotAssessedCode.RunBudgetReached, walk + ": " + cut.Reason);
            Assert.False(cut.Reason.Parts.ContainsKey("object"));
            Assert.Empty(cut.AlsoWithheldBy);
        }
    }

    /// <summary>Whether the navmesh joins up toward a use takes a walk that reads every step of the room from the collision. A low beam across the way ends the
    /// narrow-margin walk for want of head room, which is said whatever that walk finds: no step is read. Where the wardrobe closes the way the steps are read.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void No_step_is_read_to_tell_whether_the_navmesh_joins_up_where_the_head_room_ends_the_walk(bool beam)
    {
        var (s, chair, mod, _) = Room(beam ? "Wo13" : "Wo14", beam ? 60f : 256f);
        using var _s = s;
        if (beam) s.L(s.F.Master.Solid(chair.Room!, new Vector3(720, s.Depth / 2, 300), new Vector3(32, s.Depth, 16)), "beam");
        var grounds = new List<AccessNpcGround>();
        var o = ByRoom(s, NpcAccessCheck.Run(s.Input(Cal.Shipped, [s.F.Master, mod]) with { PastHeadRoom = true }, new NpcAccessOptions { GroundBuilt = grounds.Add })).Outcome;
        int read = grounds.Sum(g => g.StepsRead);
        if (beam)
        {
            // what the check was given: a place by the chair the narrow-margin body stands at, not come to by it, and come to by the wide-margin one
            var g = grounds[0];
            var from = g.Near(new Vector3(200, 256, 0), 24, 64);
            var strict = g.Reach(from, AccessPass.Strict); var generous = g.Reach(from, AccessPass.Generous);
            var goal = g.Near(chair.Position with { Y = chair.Position.Y - 64 }, 24, 64).Where(k => g.Reach([k], AccessPass.Strict).Contains(k)).ToList();
            Assert.NotEmpty(strict);
            Assert.NotEmpty(goal);
            Assert.DoesNotContain(goal, strict.Contains);
            Assert.Contains(goal, generous.Contains);
        }
        Assert.Equal(beam ? NotAssessedCode.NpcHeadRoomUnmeasured : NotAssessedCode.NpcWayClosedUnmeasured, o.Reason!.Code);
        if (beam) Assert.Equal(0, read); else Assert.True(read > 0);
    }

    /// <summary>What closes a way is asked of every solid beside it, for every use of the room. The steps of the room are read from the collision
    /// once, whichever solid is asked about and however often, and each solid still gets its own answer.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_steps_of_a_room_are_read_once_however_many_solids_and_uses_ask_what_closes_the_way(bool secondWay)
    {
        var (s, chair, mod, wardrobe) = Room("Wo9", secondWay: secondWay);
        using var _s = s;
        var view = new FixtureSceneSource(s, [s.F.Master, mod], []).Build(AccessArms.Combined, []).View!;
        var g = new AccessNpcGround(view.Scene(chair.Room!.Cell.ToString())!, Scene.Calibration(Cal.Test), (AccessBand?)null);
        int[] solids = [g.Scene.Refs.Single(r => r.Key == wardrobe.Key).Index, g.Scene.Refs.Single(r => r.Key == chair.Key).Index, -1];   // -1: no solid, the navmesh alone
        var west = g.Near(new Vector3(200, 150, 0), 24, 64); var east = g.Near(new Vector3(900, 256, 0), 24, 64);
        Assert.NotEmpty(west); Assert.NotEmpty(east);
        var inside = west.ToHashSet(); Assert.DoesNotContain(east, inside.Contains);   // the start alone, so that the walk itself has to get there
        bool[] Ask(IReadOnlySet<int> from, List<int> to) => [.. solids.Select(o => g.CutsOff(o, from, to))];
        bool[] expected = [!secondWay, false, false];
        Assert.Equal(expected, Ask(inside, east));
        int read = g.StepsRead;
        Assert.InRange(read, 1, 4 * g.Samples.Count);
        Assert.Equal(3, g.WaysWalked);   // one for each
        // the same ground as another set, and another goal beyond the solid: nothing is read again
        Assert.Equal(expected, Ask(inside.ToHashSet(), east));
        Assert.Equal(expected, Ask(inside, g.Near(new Vector3(800, 100, 0), 24, 64)));
        Assert.Equal((read, 3), (g.StepsRead, g.WaysWalked));
        // another place to start from has its own answer
        Assert.Equal([false, false, false], Ask(new HashSet<int>(g.Near(new Vector3(800, 100, 0), 24, 64)), east));
        Assert.Equal((read, 6), (g.StepsRead, g.WaysWalked));
    }

    /// <summary>Only the solids on one way to the goal are asked whether they close it. Whatever solid cuts the goal off is on that way, for each solid of the room, each place to start
    /// from and each goal; and each solid named as on the way does cross a step between the two.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Every_solid_that_cuts_the_goal_off_is_on_the_one_way_taken(bool secondWay, bool halves)
    {
        var (s, chair, mod, wardrobe) = Room("Wo15", secondWay: secondWay, halves: halves);
        using var _s = s;
        var view = new FixtureSceneSource(s, [s.F.Master, mod], []).Build(AccessArms.Combined, []).View!;
        var g = new AccessNpcGround(view.Scene(chair.Room!.Cell.ToString())!, Scene.Calibration(Cal.Test), (AccessBand?)null);
        int closet = g.Scene.Refs.Single(r => r.Key == wardrobe.Key).Index;
        Vector3[] spots = [new(200, 150, 0), new(200, 450, 0), new(800, 100, 0), new(900, 256, 0), new(900, 450, 0)];
        int cut = 0, asked = 0;
        foreach (var a in spots)
            foreach (var b in spots)
            {
                var inside = g.Near(a, 24, 64).ToHashSet(); var goal = g.Near(b, 24, 64);
                Assert.NotEmpty(inside); Assert.NotEmpty(goal);
                if (!AccessNpcGround.MayCutOff(inside, goal)) continue;
                Assert.False(g.CutsOff(-1, inside, goal), "the premise fails: the navmesh does not join the two");
                var on = g.OnOneWay(inside, goal);
                foreach (var r in g.Scene.Refs)
                {
                    asked++;
                    if (!g.CutsOff(r.Index, inside, goal)) continue;
                    cut++;
                    Assert.True(on.Contains(r.Index), $"{r.Key} cuts {b} off from {a} and is not on the way taken");
                }
                if (secondWay) Assert.DoesNotContain(closet, on);
            }
        Assert.True(asked > 0);
        if (secondWay || halves) Assert.Equal(0, cut); else Assert.True(cut > 0, "the premise fails: the wardrobe cuts nothing off");
    }

    /// <summary>The ways kept are in what the room says it holds: eight bytes for each place of the room, once for each place to start from, and they are counted when the room is let go.</summary>
    [Fact]
    public void The_ways_kept_are_counted_in_what_the_room_holds()
    {
        var (s, chair, mod, _) = Room("Wo18");
        using var _s = s;
        var view = new FixtureSceneSource(s, [s.F.Master, mod], []).Build(AccessArms.Combined, []).View!;
        var g = new AccessNpcGround(view.Scene(chair.Room!.Cell.ToString())!, Scene.Calibration(Cal.Test), (AccessBand?)null);
        var west = g.Near(new Vector3(200, 150, 0), 24, 64).ToHashSet(); var other = g.Near(new Vector3(800, 100, 0), 24, 64).ToHashSet(); var east = g.Near(new Vector3(900, 256, 0), 24, 64);
        foreach (var from in new[] { west, other }) g.CutsOff(-1, from, east);
        long set = g.Samples.Count * 8L, before = g.HeldBytes;
        g.OnOneWay(west, east); Assert.Equal(before + set, g.HeldBytes);
        g.OnOneWay(west.ToHashSet(), east); Assert.Equal(before + set, g.HeldBytes);
        g.OnOneWay(other, east); Assert.Equal(before + 2 * set, g.HeldBytes);
        Assert.Equal((2, 2 * set), g.WaysHeld);
        // in a run: the room let go of counts at least what its ground with the ways holds
        var grounds = new List<AccessNpcGround>();
        var work = NpcAccessCheck.Run(s.Input(Cal.Shipped, [s.F.Master, mod]) with { PastHeadRoom = true }, new NpcAccessOptions { GroundBuilt = grounds.Add }).SearchWork;
        Assert.True(grounds.Sum(x => x.WaysHeld.Bytes) > 0, "the premise fails: the run kept no way");
        var held = grounds.Where(x => x.WaysHeld.Bytes > 0).Max(x => x.HeldBytes);
        Assert.True(work.Tables.Max(t => t.BytesReleased) >= held, $"{work.Tables.Max(t => t.BytesReleased)} bytes let go, {held} held by a ground that keeps ways");
    }

    /// <summary>No way leads there at all: nothing is on it.</summary>
    [Fact]
    public void Where_no_way_leads_there_no_solid_is_on_one()
    {
        var (s, chair, mod, _) = Room("Wo16", gap: true);
        using var _s = s;
        var view = new FixtureSceneSource(s, [s.F.Master, mod], []).Build(AccessArms.Combined, []).View!;
        var g = new AccessNpcGround(view.Scene(chair.Room!.Cell.ToString())!, Scene.Calibration(Cal.Test), (AccessBand?)null);
        var inside = g.Near(new Vector3(200, 256, 0), 24, 64).ToHashSet(); var goal = g.Near(new Vector3(900, 256, 0), 24, 64);
        Assert.NotEmpty(inside); Assert.NotEmpty(goal);
        Assert.True(g.CutsOff(-1, inside, goal));
        Assert.Empty(g.OnOneWay(inside, goal));
    }

    /// <summary>Two halves of a wardrobe stand over most of the way across. A line passes beside them, so neither is on the way taken, and no walk past either is made.</summary>
    [Fact]
    public void No_walk_past_a_solid_is_made_for_one_beside_the_way_taken()
    {
        var (s, chair, mod, _) = Room("Wo17", halves: true, sides: "Left, Right");
        using var _s = s;
        var grounds = new List<AccessNpcGround>();
        var o = ByRoom(s, NpcAccessCheck.Run(s.Input(Cal.Shipped, [s.F.Master, mod]) with { PastHeadRoom = true }, new NpcAccessOptions { GroundBuilt = grounds.Add })).Outcome;
        Assert.DoesNotContain(o.AlsoWithheldBy.Select(w => w.Reason).Prepend(o.Reason!), r => r.Code == NotAssessedCode.NpcWayClosedUnmeasured);
        // the one walk with no solid in the way
        Assert.Equal(1, grounds.Max(g => g.WaysWalked));
    }

    /// <summary>One set filled again with other samples is another place to start from: the answer for what it held before is not given.</summary>
    [Fact]
    public void A_set_of_samples_filled_again_gets_the_answer_of_what_it_holds_now()
    {
        var (s, chair, mod, wardrobe) = Room("Wo10");
        using var _s = s;
        var view = new FixtureSceneSource(s, [s.F.Master, mod], []).Build(AccessArms.Combined, []).View!;
        var g = new AccessNpcGround(view.Scene(chair.Room!.Cell.ToString())!, Scene.Calibration(Cal.Test), (AccessBand?)null);
        int solid = g.Scene.Refs.Single(r => r.Key == wardrobe.Key).Index;
        var east = g.Near(new Vector3(900, 256, 0), 24, 64); var other = g.Near(new Vector3(800, 100, 0), 24, 64); var west = g.Near(new Vector3(200, 100, 0), 24, 64);
        west = west[..5]; other = other[..5]; Assert.NotEmpty(east);   // as many samples, so that only which they are tells them apart
        var set = west.ToHashSet();
        Assert.True(g.CutsOff(solid, set, east));
        set.Clear(); set.UnionWith(other);
        Assert.False(g.CutsOff(solid, set, east));
        set.Clear(); set.UnionWith(west);
        Assert.True(g.CutsOff(solid, set, east));
        Assert.Equal(2, g.WaysWalked);
    }
}
