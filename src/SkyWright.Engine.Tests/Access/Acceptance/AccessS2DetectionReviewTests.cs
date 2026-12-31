using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;
using static SkyWright.Engine.Tests.Access.Acceptance.S2;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Plan 13.17: the reviewer's counterexamples to the NPC detection code (Access-S2-early.md). Every case follows the review's
// method: an irrelevant subject is added (a crate a selected plugin stands in a far corner) and the inputs are permuted, and
// the whole outcome, its reason, the starts it was reached from and the actors named are compared.

static class Review
{
    public const string Guest = "NPC-ACCESS|sit|chair01|guest|guest task";

    /// <summary>The guest's named use of the hall's chair only (the room's own use is left out).</summary>
    public static string Named(Scene s, IReadOnlyList<FixturePlugin> order, Part parts) =>
        LossBeforeMod.NpcUses(s, order, parts, u => u.Use.OriginOrPackage is not null);

    /// <summary>The irrelevant subject of the review's method: Rug, a selected plugin, stands a crate in the hall's south-west
    /// corner, away from every way and use.</summary>
    public static FixturePlugin Rug(Scene s, FixtureRoom hall)
    {
        var rug = s.F.Plugin("Rug");
        s.L(rug.Solid(hall, new Vector3(200, 100, 0), new Vector3(32, 32, 32)), "crate");
        return rug;
    }

    /// <summary>Replace the hall's navmesh with the standard one, its outside door's triangle and <paramref name="doors"/>.</summary>
    public static void HallNav(Scene s, FixtureRoom hall, params (Vector2 At, FixtureRef Door)[] doors)
    {
        var m = s.F.Master;
        var navs = m.Cell(hall).NavigationMeshes;
        navs.RemoveAt(navs.Select((n, i) => (n, i)).Single(x => x.n.FormKey == hall.Navmesh).i);
        var nav = s.HallNavWithDoor();
        foreach (var (at, door) in doors) nav.DoorAt(at, door.Key);
        m.Navmesh(hall, nav);
    }

    /// <summary>The guest placed in <paramref name="room"/> at <paramref name="at"/>, with a task on <paramref name="chair"/>.</summary>
    public static void PlaceGuest(Scene s, FixtureRoom room, Vector3 at, FixtureRef chair)
    {
        var (npc, packs) = s.F.Npc("Guest", chair);
        s.L(s.F.Master.Actor(room, npc, at), "guest");
        s.L(packs[0], "guest task");
    }

    /// <summary>The hall's pocket: the north-west corner x 0..256, y 384..512, closed by two master walls.</summary>
    public static void Pocket(Scene s, FixtureRoom hall)
    {
        s.F.Master.Wall(hall, new Vector2(0, 384), new Vector2(256, 384));
        s.F.Master.Wall(hall, new Vector2(256, 384), new Vector2(256, 512));
    }

    public static float Facing(float x, float y) => Scene.FacingYaw(new Vector2(x, y));

    /// <summary>Replace a room's navmesh with <paramref name="nav"/>.</summary>
    public static void Nav(Scene s, FixtureRoom room, NavShape nav)
    {
        var navs = s.F.Master.Cell(room).NavigationMeshes;
        navs.RemoveAt(navs.Select((n, i) => (n, i)).Single(x => x.n.FormKey == room.Navmesh).i);
        s.F.Master.Navmesh(room, nav);
    }
}

/// <summary>Test calibrations with one row under the lab's rule. The rule binds only a shipped file, and only the rows its
/// "earlierSourceRows" does not name (plan 13.25 (1)), so the test file is read as a shipped one that names every other row
/// there; each other row that claims measured trials gets one count per stated end at that end's own value, which changes
/// none of its ends. Plan 13.71 (3): Short is a test helper, not a calibration field; an open row it makes short still gives a
/// verdict no end (pinned for every open threshold row by AccessLabRuleShortTests).</summary>
static class LabRule
{
    /// <summary>The test calibration with <paramref name="row"/> measured, strict end <paramref name="strict"/> passed 3 of 3
    /// and generous end <paramref name="generous"/> failed 0 of 3, each in one game: short of the lab's rule at both ends. The
    /// band as measured has both ends; the band a verdict may use has neither (asserted here as each case's premise).</summary>
    public static AccessCalibration Short(string row, float strict, float generous)
    {
        var cal = Build(row, o =>
        {
            o["status"] = "measured";
            o["strict"] = strict; o["strictInclusive"] = true;
            o["generous"] = generous; o["generousInclusive"] = false;
            o["counts"] = new System.Text.Json.Nodes.JsonArray(Count($"{row} at {strict}", 3, 3, strict, "t1"), Count($"{row} at {generous}", 0, 3, generous, "t1"));
            // a jump's counts say what they landed on
            if (AccessBehaviours.StatesLanding.Contains(row))
                foreach (var c in o["counts"]!.AsArray())
                {
                    c!["landing"] = new System.Text.Json.Nodes.JsonObject { ["kind"] = "step", ["height"] = 60, ["depth"] = 48 };
                    c["technique"] = "running jump onto the step";
                }
            // the jump under a roof speaks for one depth of the top landed on
            if (row == AccessBehaviours.PlayerJumpStepRoof)
            {
                var scope = o["appliesTo"] as System.Text.Json.Nodes.JsonObject ?? new System.Text.Json.Nodes.JsonObject();
                scope["topDepth"] = new System.Text.Json.Nodes.JsonArray(48, 48);
                o["appliesTo"] = scope;
            }
            // a row the test file leaves open has no evidence, and values or counts need some
            if (o["evidence"] is System.Text.Json.Nodes.JsonArray ev && ev.Count == 0) ev.Add("test: a short row");
        });
        var raw = cal.Band(row);
        Assert.Equal((strict, generous), (raw.Strict!.Value, raw.Generous!.Value));
        Assert.Equal(((float?)null, (float?)null), (cal.StrictEnd(row), cal.GenerousEnd(row)));
        Assert.True(cal.Entry(row).UnderLabRule);
        return cal;
    }

    static System.Text.Json.Nodes.JsonObject Count(string cls, int n, int d, float at, string? game) => new()
    {
        ["class"] = cls, ["numerator"] = n, ["denominator"] = d, ["scored"] = true, ["at"] = new System.Text.Json.Nodes.JsonArray(at),
        ["games"] = game is null ? null : new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["game"] = game, ["trials"] = d }),
    };

    static AccessCalibration Build(string row, Action<System.Text.Json.Nodes.JsonObject> edit)
    {
        var doc = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Contracts.AccessCalibrationTests.TestPath()))!.AsObject();
        doc["purpose"] = "shipped";
        doc["inferences"] = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Contracts.AccessCalibrationTests.ShippedPath))!["inferences"]!.DeepClone();   // a shipped file states them
        doc["earlierSourceRows"] = new System.Text.Json.Nodes.JsonArray([.. AccessBehaviours.All.Where(b => b != row).Select(b => (System.Text.Json.Nodes.JsonNode?)b)]);
        foreach (var o in doc["behaviours"]!.AsArray().Select(n => n!.AsObject()))
        {
            if ((string?)o["id"] == row) { edit(o); continue; }
            if (o["counts"] is not System.Text.Json.Nodes.JsonArray c || c.Count > 0 || (string?)o["status"] is not ("measured" or "band" or "model")) continue;
            if (o["strict"] is System.Text.Json.Nodes.JsonValue sv) c.Add(Count("strict end", 2, 2, sv.GetValue<float>(), null));
            if (o["generous"] is System.Text.Json.Nodes.JsonValue gv) c.Add(Count("generous end", 0, 1, gv.GetValue<float>(), null));
            if (c.Count == 0) c.Add(new System.Text.Json.Nodes.JsonObject { ["class"] = "trials", ["numerator"] = 1, ["denominator"] = 1, ["scored"] = true });
        }
        return AccessCalibration.Parse(System.Text.Encoding.UTF8.GetBytes(doc.ToJsonString()), "test-under-lab-rule.json", allowTest: true);
    }
}

public class AccessS2DetectionReviewTests
{
    // ---- turn 8 (a): a short row the test file leaves open -----------------------------------------------------------------

    [Fact]
    public void Addition8_a_lab_rule_short_reads_a_row_the_test_file_leaves_open()
    {
        // The test file leaves player.gap-without-jump open with no evidence. Made short under the lab's rule, the row states
        // values and counts, so it carries one test entry as its evidence; the premises of Short (raw band 128 / 160, no end
        // a verdict may use, under the lab's rule) hold.
        const string row = AccessBehaviours.PlayerGapWithoutJump;
        var before = AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.TestPath(), allowTest: true).Entry(row);
        Assert.Equal(("open", 0), (before.Status, before.Evidence.Count));
        AccessCalibration? cal = null;
        var error = Record.Exception(() => cal = LabRule.Short(row, 128, 160));
        Assert.Null(error?.Message);
        Assert.Equal(["test: a short row"], cal!.Entry(row).Evidence);
    }

    // ---- point 13 (plan 13.21 (1)): a search stopped by the depth budget is open in both passes ------------------------

    /// <summary>A small room of the master: a floor and a 64 u navmesh grid with a door triangle at each given point.</summary>
    static FixtureRoom Room(Scene s, string name, float w, float d)
    {
        var r = s.L(s.F.Room(name));
        s.F.Master.Floor(r, 0, 0, w, d);
        return r;
    }

    // ---- point 15 (plan 13.25 (2)): a verdict reads only the ends the lab's rule has settled -------------------------

    /// <summary>The test calibration with the NPC gap row measured in the lab but short of the lab's rule: 64 u crossed 3 of 3
    /// and 96 u refused 0 of 3, each in one game. The band as measured crosses a 64 u gap in both passes; the band a verdict may
    /// use holds both ends open.</summary>
    static AccessCalibration ShortGapEnds() => LabRule.Short(AccessBehaviours.NpcWalkingGroundGap, 64, 96);

    /// <summary>The calibration's own sentences for the ends of <paramref name="row"/> it holds open, strict first, as a reason
    /// carries them.</summary>
    static string Held(AccessCalibration cal, string row)
    {
        var v = cal.ForVerdict(row);
        Assert.NotNull(v.StrictHeldOpen);
        Assert.NotNull(v.GenerousHeldOpen);
        return v.StrictHeldOpen + " " + v.GenerousHeldOpen;
    }

    // ---- plan 13.23 (1): a door whose far side is outdoors or cannot be read is an open way, never a silent skip --------

    /// <summary>A scene source that leaves cells' scenes unread in every setup (their far side cannot be read): by default only
    /// their geometry, so their records (the cell and its doors, with where each comes out) are still known; with
    /// <paramref name="nothing"/>, no record of them either: they are not among the cells, no arrival into or out of them is
    /// known, and a door of a read room still names them as where it leads (plan 13.32 (2)).</summary>
    sealed class HideScene(IAccessSceneSource inner, string cell, bool nothing = false, string? also = null) : IAccessSceneSource
    {
        public AccessArmBuild Build(string arm, IReadOnlyList<RepairUnit> undo) => Hide(inner.Build(arm, undo));
        public AccessArmBuild Build(string arm, IReadOnlyList<RepairUnit> undo, string baseline) => Hide(inner.Build(arm, undo, baseline));

        AccessArmBuild Hide(AccessArmBuild b)
        {
            return b.View is null ? b : b with { View = new View(b.View, [cell, .. also is null ? [] : new[] { also }], nothing) };
        }

        sealed class View(IAccessArmView v, string[] hidden, bool nothing) : IAccessArmView
        {
            public IReadOnlyList<string> Cells => nothing ? [.. v.Cells.Where(c => !hidden.Contains(c))] : v.Cells;
            public AccessScene? Scene(string cell) => hidden.Contains(cell) ? null : v.Scene(cell);
            public IReadOnlyList<AccessCandidateUse> Uses(string cell) => nothing && hidden.Contains(cell) ? [] : v.Uses(cell);
            public IReadOnlyList<AccessArrival> Arrivals(string cell) =>
                !nothing ? v.Arrivals(cell) : hidden.Contains(cell) ? [] : [.. v.Arrivals(cell).Where(a => a.FromCell is null || !hidden.Contains(a.FromCell))];
            public string? CellOf(Mutagen.Bethesda.Plugins.FormKey reference) => v.CellOf(reference);
            public AccessAtLoad? AtLoad(Mutagen.Bethesda.Plugins.FormKey reference) => v.AtLoad(reference);
            public AccessUnreadSwitch? SwitchUnread(Mutagen.Bethesda.Plugins.FormKey reference) => v.SwitchUnread(reference);
            public IReadOnlyList<AccessSwitchNotRead>? SwitchesNotRead => v.SwitchesNotRead;
            public IReadOnlyList<string>? RoomsBeyond(string cell) => nothing && hidden.Contains(cell) ? ["beyond " + cell] : v.RoomsBeyond(cell);
            public string Name(Mutagen.Bethesda.Plugins.FormKey reference) => v.Name(reference);
            public string Place(string cell) => v.Place(cell);
        }
    }

    /// <summary>Home, reached from the hall by its west door, has a chair by its east wall. Gone, a selected plugin, stands a block across the room between the two.</summary>
    static (Scene S, FixtureRoom Hall, FixtureRoom Home, FixtureRef Chair, NavShape HomeNav, List<(Vector2, FixtureRef)> HallDoors, FixturePlugin Gone)
        BlockInHome(string prefix, bool block = true)
    {
        var s = new Scene(prefix);
        var hall = s.BuildHall();
        var m = s.F.Master;
        var home = Room(s, "Home", 512, 512);
        var chair = s.L(m.Place(home, s.F.Chair(), new Vector3(448, 256, 0), MathF.PI), "chair01");
        s.Focus(chair);
        var direct = m.LoadDoors(home, new Vector3(8, 256, 0), Review.Facing(1, 0), new Vector3(64, 256, 0),
                                 hall, new Vector3(1016, 128, 0), Review.Facing(-1, 0), new Vector3(960, 128, 0));
        var gone = s.F.Plugin("Gone");
        if (block) s.L(gone.Solid(home, new Vector3(256, 256, 0), new Vector3(16, 512, 256)), "block");
        return (s, hall, home, chair, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), direct.Here.Key),
                [(new Vector2(992, 128), direct.There)], gone);
    }

    /// <summary>The block across Home made the loss, and a fix takes it out. It is called gone only by a scan that read Home and did not find it there, and the use of the chair is a thing apart: where an object of
    /// no known size stands by the chair the block is gone and the use not measured. A scan that could not read Home, one that knows no room for the block (its mod places it no longer) and one that
    /// does not hold the use any more, because the chair went too, say so. Deleted, switched off and not known to be switched on are three things: the first two are measured, the third clears nothing, whether the
    /// scene leaves the block out (its enable parent, which no plugin places, is taken as on, and the block is the opposite of it) or keeps it: the use is not assessed either way.</summary>
    [Theory]
    [InlineData("read", "Cleared, WorksAgain", null)]
    [InlineData("read, a lump by the chair", "Cleared, NotMeasured", "The object it had placed is no longer there.")]
    [InlineData("home not read", "NotMeasured, NotMeasured", "Whether the object it had placed is gone was not looked up: S2goneHome could not be read.")]
    [InlineData("not placed, a lump by the chair", "NotMeasured, NotMeasured", "Whether the object it had placed is gone was not looked up: no room is known for it in this scan.")]
    [InlineData("switched off, a lump by the chair", "Cleared, NotMeasured", "The object it had placed is switched off when the room loads.")]
    [InlineData("switch not read, a lump by the chair", "NotMeasured, NotMeasured", "Whether {block} is there when the room loads is not known: it is switched on and off by 00DEAD:S2goneMaster.esm (opposite of parent), which is placed by no plugin of this load order.")]
    [InlineData("switch not read", "NotMeasured, NotMeasured", "Whether {block} is there when the room loads is not known: it is switched on and off by 00DEAD:S2goneMaster.esm (opposite of parent), which is placed by no plugin of this load order.")]
    [InlineData("switch not read, kept in the scene", "NotMeasured, NotMeasured", "Whether {block} is there when the room loads is not known: it is switched on and off by 00DEAD:S2goneMaster.esm, which is placed by no plugin of this load order.")]
    [InlineData("chair gone too", "NotMeasured, NotMeasured", null)]
    public void A_cause_is_gone_only_where_this_scan_read_its_room_and_did_not_find_it(string what, string said, string? cause)
    {
        (Scene S, FixtureRoom Home, FixtureRef Chair, FixturePlugin[] First, FixturePlugin[] Then, Mutagen.Bethesda.Plugins.FormKey Block) Make(bool block, bool changed)
        {
            var (s, hall, home, chair, homeNav, hallDoors, gone) = BlockInHome("S2gone", block);
            var m = s.F.Master;
            m.Navmesh(home, homeNav); Review.HallNav(s, hall, [.. hallDoors]);
            var key = gone.Cell(home).Temporary.Concat(gone.Cell(home).Persistent).SingleOrDefault()?.FormKey ?? default;
            var fix = s.F.Plugin("Fix", [m, gone]);
            var placed = gone.Cell(home).Temporary.Concat(gone.Cell(home).Persistent).OfType<Mutagen.Bethesda.Skyrim.PlacedObject>().SingleOrDefault();
            if (changed && what.StartsWith("switched off", StringComparison.Ordinal)) placed!.SkyrimMajorRecordFlags |= Mutagen.Bethesda.Skyrim.SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled;
            else if (changed && what.StartsWith("switch not read", StringComparison.Ordinal))
            {
                placed!.EnableParent = new Mutagen.Bethesda.Skyrim.EnableParent { Flags = what.EndsWith("kept in the scene", StringComparison.Ordinal) ? 0 : Mutagen.Bethesda.Skyrim.EnableParent.Flag.SetEnableStateToOppositeOfParent };
                placed.EnableParent.Reference.SetTo(new Mutagen.Bethesda.Plugins.FormKey(m.Key, 0xDEAD));
            }
            else if (block) fix.Remove(new FixtureRef(key, default, home, Vector3.Zero, 0));
            if (what == "chair gone too") fix.Remove(chair);
            if (what.EndsWith("a lump by the chair", StringComparison.Ordinal)) fix.Place(home, s.F.UnreadStatic("Lump", null), chair.Position + new Vector3(0, -60, 0));
            s.NotSelected.Add(fix);   // a fix beside the mod evaluated: the two scans can be compared
            return (s, home, chair, [m, gone], [m, gone, fix], key);
        }
        var first = Make(block: true, changed: false); using var _a = first.S;
        bool unplaced = what.StartsWith("not placed", StringComparison.Ordinal), switched = what.StartsWith("switch", StringComparison.Ordinal);
        var then = unplaced || switched ? Make(block: !unplaced, changed: true) : first; using var _b = then.S;
        Assert.Equal(first.Chair.Key, then.Chair.Key);
        var before = NpcAccessCheck.Run(first.S.Input(Cal.Test, first.First));
        var was = before.Uses.Single(u => u.Use.Target == first.Chair.Key.ToString() && u.Outcome.Kind == AccessOutcomeKind.Lost);
        Assert.Equal(first.Block.ToString(), Assert.Single(Assert.Single(was.Repairs, r => r.Strength == RepairStrength.Proved).Units).FormKey);
        var input = then.S.Input(Cal.Test, then.Then, baseResult: before);
        if (what == "home not read") input = input with { Scenes = new HideScene(input.Scenes!, then.Home.Cell.ToString()) };
        var after = NpcAccessCheck.Run(input);
        Assert.Null(AccessConfigurationIdentity.RefuseComparison(before.Configuration!, after.Configuration!));
        var status = after.BaseAnswers.Single(a => a.Use.Equals(was.Use)).Status!; var now = after.Uses.SingleOrDefault(u => u.Use.Equals(was.Use));
        Assert.Equal(what != "chair gone too", now is not null);
        Assert.Equal(said, $"{status.Cause}, {status.Use}");
        Assert.Equal(now is null ? AccessRecheck.UseMissing : now.Outcome.Kind == AccessOutcomeKind.Lost ? "it now stops at " + now.Outcome.Step
            : now.Now?.State == NpcAccessState.PotentiallyProblematic ? "It is not blocked any more, and may still be a problem: " + now.Now.Words : now.Outcome.Reason?.Sentence, status.UseWhy);
        if (cause is null) Assert.Null(status.CauseWhy); else Assert.EndsWith(cause.Replace("{block}", input.Scenes!.Build(AccessArms.Combined, []).View!.Name(first.Block)), status.CauseWhy);
    }

}
