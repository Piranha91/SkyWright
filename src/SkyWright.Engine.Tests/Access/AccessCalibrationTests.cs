using System.Text;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>The access calibration file and its reader (plan section 4): the shipped file reads, holds every behaviour with the
/// figures of its source records, and the reader refuses what it cannot read with one plain sentence.</summary>
public partial class AccessCalibrationTests
{
    internal static string Fixture(params string[] parts) => Path.Combine([AppContext.BaseDirectory, "fixtures", .. parts]);
    internal static string ShippedPath => Fixture("shipped", AccessCalibration.FileName);
    internal static string TestPath(string name = "test-measured.json") => Fixture("access-calibration", name);

    [Fact]
    public void The_shipped_file_reads_and_holds_every_behaviour()
    {
        var refused = Record.Exception(() => AccessCalibration.ReadFile(ShippedPath));
        Assert.True(refused is null, $"the shipped file is refused: {refused?.Message}");
        var cal = AccessCalibration.ReadFile(ShippedPath);
        Assert.Equal("shipped", cal.Purpose);
        Assert.Equal(AccessBehaviours.All.Order(), cal.Entries.Keys.Order());
        Assert.Empty(cal.CalibratedSetups);
        Assert.Equal(72, cal.Entry(AccessBehaviours.NpcStepUp).Counts.Sum(c => c.Denominator));
    }

    [Fact]
    public void The_shipped_bands_are_the_source_records_figures()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        Assert.Equal(new AccessBand(76, false, 64, true), cal.Band(AccessBehaviours.NpcStepUp));
        Assert.Equal(new AccessBand(0, false, null, false), cal.Band(AccessBehaviours.NpcNarrowing));
        Assert.Equal(new AccessBand(48.4f, false, 43.7f, true), cal.Band(AccessBehaviours.PlayerSlopeTerrain));
        var narrowing = cal.Entry(AccessBehaviours.NpcNarrowing).Counts.Select(c => (c.Numerator, c.Denominator)).ToList();
        Assert.Equal([(10, 10), (0, 5), (3, 11), (7, 11), (5, 11)], narrowing);
        Assert.True(cal.IsSettled(AccessBehaviours.WarpNotAccess));
        foreach (var id in new[] { AccessBehaviours.NpcWalkingGroundStrip, AccessBehaviours.SeatLastStretch })
            Assert.Equal(new AccessBand(null, false, null, false), cal.Band(id));
        // the player's step and jumped gap follow the lab (plan 13.13): the step from
        // C:/hc-runs/2026-12-21-interaction-access/lab/RESULTS-tables.md (P1 step; Step table, row K) and RESULTS-step.md
        // (closed box surface 27.3 u climbed 18 of 18; open-sheet ledge 48 u 0 of 23), the gap from RESULTS-tables.md
        // (P6b/c: 320 u crossed 3 of 3, 384 u 0 of 2)
        Assert.Equal(("band", new AccessBand(null, false, 27, true)), (cal.Entry(AccessBehaviours.PlayerStepUp).Status, cal.Band(AccessBehaviours.PlayerStepUp)));
        Assert.Equal(("band", new AccessBand(384, false, 320, true)), (cal.Entry(AccessBehaviours.PlayerJumpGap).Status, cal.Band(AccessBehaviours.PlayerJumpGap)));
    }

    [Fact]
    public void A_floating_wall_is_its_own_row_with_counts_that_leave_out_a_beam_resting_on_the_floor()
    {
        var e = AccessCalibration.ReadFile(ShippedPath).Entry(AccessBehaviours.NpcFloatWall);
        Assert.Equal(new AccessBand(22, false, 14, true), e.Band);
        Assert.Equal(AccessFavours.Higher, e.Favours);
        // the 8-14 u rungs are split so the strict end 14 rests on its own rung (3 of 3; plan 13.16 (3)); the record's figures are unchanged
        Assert.Equal([(3, 3), (16, 16), (12, 12), (5, 8), (0, 14)], e.Counts.Select(c => (c.Numerator, c.Denominator)));
    }

    [Fact]
    public void The_NPC_body_radius_is_observations_and_only_the_path_line_test_has_a_model_radius()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        var body = cal.Entry(AccessBehaviours.NpcBodyRadius);
        Assert.Equal("observed", body.Status);
        Assert.Equal(new AccessBand(null, false, null, false), body.Band);
        Assert.Equal([(24.9f, 28.1f, 12, 12)], body.Observations.Select(o => (o.Low, o.High, o.Numerator, o.Denominator)));
        Assert.False(cal.IsSettled(AccessBehaviours.NpcBodyRadius));
        Assert.Equal(22f, cal.ModelValue(AccessBehaviours.NpcPathLineModelRadius, "strict path-line test"));
        Assert.Null(cal.ModelValue(AccessBehaviours.NpcPathLineModelRadius, "exclusion width"));
        Assert.Null(cal.ModelValue(AccessBehaviours.NpcBodyRadius, "strict path-line test"));
        Assert.Equal([(10, 10)], cal.Entry(AccessBehaviours.NpcPathLineModelRadius).Counts.Select(c => (c.Numerator, c.Denominator)));
    }

    [Fact]
    public void The_pick_length_is_measured_to_the_first_collision_triangle_for_panels_and_chairs_and_keeps_the_chair_walks_to_a_box()
    {
        // plan 13.15: C:/hc-runs/2026-12-21-interaction-access/lab/RESULTS-b5-pick.md (flat panel and chair, first person:
        // 41 of 41 looks at or under 180 u shown, 0 of 65 over), with the edge rungs counted by impl/Scal/pick-edges.py:
        // strict 173 (chair sneaking, 4 of 4 at 173.7 u), generous 183 (chair standing, 0 of 4 at 182.5 u)
        var e = AccessCalibration.ReadFile(ShippedPath).Entry(AccessBehaviours.PlayerPickLength);
        Assert.Equal("band", e.Status);
        Assert.Equal(new AccessBand(183, false, 173, true), e.Band);
        Assert.Contains("first collision triangle", e.Quantity, StringComparison.Ordinal);
        // the three shapes whose picked surface is not placed stay without a verdict, and the bounding-box figure is withdrawn
        foreach (var shape in new[] { "chest", "lever", "door", "third person" })
            Assert.Contains(shape, e.Withholds, StringComparison.Ordinal);
        Assert.Contains("180.3 / 184.0 for the chest was measured to its bounding box and is withdrawn", e.Known, StringComparison.Ordinal);
        Assert.Equal([(47.4f, 61.25f, 6, 6), (46.6f, 48.0f, 4, 4)], e.Observations.Select(o => (o.Low, o.High, o.Numerator, o.Denominator)));
    }

    [Fact]
    public void Terrain_is_standing_only_and_climbing_a_mesh_ramp_is_its_own_row()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        Assert.Contains("standing only", cal.Entry(AccessBehaviours.PlayerSlopeTerrain).Quantity, StringComparison.Ordinal);
        Assert.Contains("walks up", cal.Entry(AccessBehaviours.PlayerSlopeMesh).Quantity, StringComparison.Ordinal);
        // the climb follows the lab (plan 13.13): C:/hc-runs/2026-12-21-interaction-access/lab/RESULTS-tables.md (P4 ramp
        // climb) and RESULTS-b1b-tables.md (P4b): a tile ramp of 46 degrees walked up 4 of 4, 47 degrees 0 of 6
        Assert.Equal("band", cal.Entry(AccessBehaviours.PlayerSlopeMesh).Status);
        Assert.Equal(new AccessBand(47, false, 46, true), cal.Band(AccessBehaviours.PlayerSlopeMesh));
    }

    [Fact]
    public void The_static_layer_is_split_by_actor_and_effect_and_only_a_record_that_shows_a_row_fills_it()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        var rows = cal.Entries.Values.Where(e => e.Layer == "SKYL_STATIC").ToList();
        Assert.Equal(5, rows.Count);
        Assert.Equal(LayerAnswer.Yes, cal.LayerEffect("SKYL_STATIC", AccessActorField.Npc, AccessLayerEffect.Supports));
        Assert.Equal([(4, 4), (12, 12)], cal.Entry(AccessBehaviours.LayerStaticSupportsNpc).Counts.Select(c => (c.Numerator, c.Denominator)));
        // the player's three rows follow the lab (plan 13.13): blocks the body from
        // C:/hc-runs/2026-12-21-interaction-access/lab/RESULTS-tables.md (P2 corridor; P3 ceiling) and RESULTS-b5.md (Screens by
        // collision layer), 14 of 14 stopped; supports from RESULTS-tables.md (control: flat run; Running jump onto a box ledge)
        // and RESULTS-step.md, 95 of 95 held; stops the aim from RESULTS-b5.md (Aim line through a slit), 40 of 40 lines stopped with the closed panels of c1 and c2
        foreach (var effect in new[] { AccessLayerEffect.BlocksBody, AccessLayerEffect.Supports, AccessLayerEffect.StopsAim })
            Assert.Equal(LayerAnswer.Yes, cal.LayerEffect("SKYL_STATIC", AccessActorField.Player, effect));
        Assert.Equal([14, 95, 43], new[] { AccessBehaviours.LayerStaticBlocksPlayerBody, AccessBehaviours.LayerStaticSupportsPlayer, AccessBehaviours.LayerStaticStopsAim }
                     .Select(id => cal.Entry(id).Counts.Sum(c => c.Numerator)));
        Assert.Equal(LayerAnswer.Yes, cal.LayerEffect("SKYL_STATIC", AccessActorField.Npc, AccessLayerEffect.BlocksBody));
        Assert.DoesNotContain(rows, r => r.Status == "open");
    }

    [Fact]
    public void Which_side_an_entry_flag_names_is_open_in_the_shipped_file_and_declared_in_the_test_file()
    {
        Assert.Null(FurnitureEntrySides.Sense(AccessCalibration.ReadFile(ShippedPath)));
        Assert.Null(FurnitureEntrySides.ApproachFrom(null, 0, 0, "Left"));
        var sense = FurnitureEntrySides.Sense(AccessCalibration.ReadFile(TestPath(), allowTest: true));
        Assert.Equal(FurnitureEntrySides.ClockwiseActorSides, sense);
        // a seat at yaw 0 faces +y; the engine's yaw is clockwise, so at yaw pi/2 it faces +x
        Assert.Equal(new System.Numerics.Vector2(0, 1), Round(FurnitureEntrySides.ApproachFrom(sense, 0, 0, "Front")!.Value));
        Assert.Equal(new System.Numerics.Vector2(1, 0), Round(FurnitureEntrySides.ApproachFrom(sense, MathF.PI / 2, 0, "Front")!.Value));
        Assert.Equal(new System.Numerics.Vector2(-1, 0), Round(FurnitureEntrySides.ApproachFrom(sense, 0, 0, "Left")!.Value));
        Assert.Equal(new System.Numerics.Vector2(1, 0), Round(FurnitureEntrySides.ApproachFrom(FurnitureEntrySides.ClockwiseFacingSides, 0, 0, "Left")!.Value));
        static System.Numerics.Vector2 Round(System.Numerics.Vector2 v) => new(MathF.Round(v.X, 4) + 0f, MathF.Round(v.Y, 4) + 0f);
    }

    [Fact]
    public void Changing_only_the_words_of_a_blocked_layer_never_turns_it_into_a_pass()
    {
        var test = File.ReadAllText(TestPath());
        var doc = System.Text.Json.Nodes.JsonNode.Parse(test)!.AsObject();
        var row = doc["behaviours"]!.AsArray().Select(n => n!.AsObject()).Single(o => (string?)o["id"] == AccessBehaviours.LayerStaticBlocksNpcBody);
        row["known"] = "Declared: SKYL_STATIC does not stop a walking NPC; it passes through.";
        row["quantity"] = "whether a walking NPC passes through SKYL_STATIC collision";
        row["row"] = "Layers: which let the body pass";
        var cal = AccessCalibration.Parse(Encoding.UTF8.GetBytes(doc.ToJsonString()), "edited.json", allowTest: true);
        Assert.Equal(LayerAnswer.Yes, cal.LayerEffect("SKYL_STATIC", AccessActorField.Npc, AccessLayerEffect.BlocksBody));
    }

    [Fact]
    public void A_count_is_never_written_as_words()
    {
        var text = File.ReadAllText(ShippedPath);
        foreach (var vague in new[] { "about half", "most of the time", "usually", "often" })
            Assert.DoesNotContain(vague, text, StringComparison.OrdinalIgnoreCase);
    }

    static string Refused(string json) =>
        Assert.Throws<AccessCalibrationException>(() => AccessCalibration.Parse(Encoding.UTF8.GetBytes(json), @"C:\x\access-calibration.json")).Message;

    /// <summary>The shipped file with one behaviour's JSON changed.</summary>
    static string ShippedWith(string id, Action<System.Text.Json.Nodes.JsonObject> change)
    {
        var doc = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(ShippedPath))!.AsObject();
        var hits = doc["behaviours"]!.AsArray().Select(n => n!.AsObject()).Where(o => (string?)o["id"] == id).ToList();
        Assert.True(hits.Count == 1, $"the behaviour '{id}' occurs {hits.Count} times in the shipped file, not once");
        change(hits[0]);
        return doc.ToJsonString();
    }

    const string Tail = "; restore access-calibration.json from a fresh build of SkyWright.";
    static string Because(string what) => "The access calibration file access-calibration.json could not be read because " + what + Tail;

    [Fact]
    public void Each_unreadable_file_is_refused_in_one_plain_sentence()
    {
        Assert.StartsWith("The access calibration file access-calibration.json could not be read because it is not valid JSON", Refused("{ nope"));
        Assert.EndsWith(Tail, Refused("{ nope"));
        Assert.Equal(Because("its schema is not skywright-access-calibration"), Refused("{\"schema\":\"other\"}"));
        Assert.Equal(Because("it has no entry for player.drop-no-damage"), Refused(ShippedWith("player.drop-no-damage", o => o["id"] = "player.drop-no-damage@C1")));
        Assert.Equal(Because("the count 'underside 16 u' of 'npc.float-wall' is not a whole number of trials out of a positive whole number"),
                     Refused(ShippedWith("npc.float-wall", o => o["counts"]!.AsArray().Single(c => (string?)c!["class"] == "underside 16 u")!["numerator"] = 9)));
        Assert.Equal(Because("the points behaviour 'npc.walking-ground.strip' states a band end"),
                     Refused(ShippedWith("npc.walking-ground.strip", o => { o["generous"] = 40; o["generousInclusive"] = true; })));
        Assert.Equal(Because("it names an unknown behaviour 'npc.step-up@C1'"), Refused(ShippedWith("npc.step-up", o => o["id"] = "npc.step-up@C1")));
        var missing = Assert.Throws<AccessCalibrationException>(() => AccessCalibration.ReadFile(@"C:\no-such-folder-access\access-calibration.json")).Message;
        Assert.StartsWith("The access calibration file access-calibration.json could not be read because it could not be opened", missing);
        Assert.EndsWith(Tail, missing);
    }

    [Fact]
    public void Invalid_units_reversed_or_negative_ends_and_a_type_that_does_not_fit_are_refused()
    {
        Assert.Equal(Because("the threshold 'npc.step-up' states the unit 'cm', which is not one of degrees, u"), Refused(ShippedWith("npc.step-up", o => o["unit"] = "cm")));
        Assert.Equal(Because("the category 'npc.seat-use' states a unit, which only a threshold has"), Refused(ShippedWith("npc.seat-use", o => o["unit"] = "u")));
        Assert.Equal(Because("the ends of 'npc.step-up' are reversed: its generous end must be at least its strict end"),
                     Refused(ShippedWith("npc.step-up", o => { o["generous"] = 60; })));
        Assert.Equal(Because("the ends of 'npc.narrowing' are reversed: its generous end must be at most its strict end"),
                     Refused(ShippedWith("npc.narrowing", o => { o["generous"] = 50; o["strict"] = 44; o["strictInclusive"] = true; })));
        Assert.Equal(Because("the strict end of 'npc.step-up' is negative, which a length or an angle cannot be"), Refused(ShippedWith("npc.step-up", o => o["strict"] = -1)));
        Assert.Equal(Because("the category 'npc.seat-use' cannot have the status 'band'"), Refused(ShippedWith("npc.seat-use", o => o["status"] = "band")));
        Assert.Equal(Because("the rule 'rule.warp-not-access' cannot have the status 'measured'"), Refused(ShippedWith("rule.warp-not-access", o => o["status"] = "measured")));
        Assert.Equal(Because("the threshold 'npc.step-up' does not say whether a higher or a lower value favours access"), Refused(ShippedWith("npc.step-up", o => o.Remove("favours"))));
        Assert.Equal(Because("the behaviour 'npc.step-up' states the type 'number', which is not one of threshold, category, rule"), Refused(ShippedWith("npc.step-up", o => o["type"] = "number")));
        Assert.Equal(Because("the model value 'npc.path-line-model-radius' must state one value and the one rule that may use it"),
                     Refused(ShippedWith(AccessBehaviours.NpcPathLineModelRadius, o => o.Remove("scope"))));
        Assert.Equal(Because("the layer behaviour 'layers.static.supports-npc' must be a category naming one actor (npc or player) and one effect"),
                     Refused(ShippedWith(AccessBehaviours.LayerStaticSupportsNpc, o => o["actor"] = "both")));
        Assert.Equal(Because("the measured category 'layers.static.supports-npc' does not state its answer (no or yes)"),
                     Refused(ShippedWith(AccessBehaviours.LayerStaticSupportsNpc, o => o.Remove("answer"))));
    }

    [Fact]
    public void A_shipped_row_claiming_measured_trials_without_counts_is_refused()
    {
        Assert.Equal(Because("the shipped behaviour 'npc.step-up' claims measured trials but gives no counts"),
                     Refused(ShippedWith("npc.step-up", o => o["counts"] = new System.Text.Json.Nodes.JsonArray())));
        Assert.Equal(Because("'layers.static.supports-npc' is marked settled, and no count of it holds at least four attempts across at least two games with the one outcome 'yes'"),
                     Refused(ShippedWith(AccessBehaviours.LayerStaticSupportsNpc, o => o["counts"] = new System.Text.Json.Nodes.JsonArray())));
    }

    [Fact]
    public void A_setup_entry_may_not_substitute_another_quantity()
    {
        var doc = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(TestPath()))!.AsObject();
        var row = doc["behaviours"]!.AsArray().Select(n => n!.AsObject()).Single(o => (string?)o["id"] == "player.jump.gap@C1");
        row["unit"] = "degrees";
        var e = Assert.Throws<AccessCalibrationException>(() => AccessCalibration.Parse(Encoding.UTF8.GetBytes(doc.ToJsonString()), "test-measured.json", allowTest: true));
        Assert.Equal("The access calibration file test-measured.json could not be read because the setup entry 'player.jump.gap@C1' does not measure the same quantity, in the same unit and sense, as 'player.jump.gap', and a setup may not substitute another quantity"
                     + Tail.Replace("access-calibration.json", "access-calibration.json"), e.Message);
    }

    [Fact]
    public void The_jump_headroom_and_the_gap_without_a_jump_are_calibrated_per_setup()
    {
        // plan 13.13 (4): both depend on the movement setup, like the other jump rows
        var doc = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(TestPath()))!.AsObject();
        var rows = doc["behaviours"]!.AsArray();
        System.Text.Json.Nodes.JsonObject ForC1(string id, float generous, float strict)
        {
            var row = rows.Select(n => n!.AsObject()).Single(o => (string?)o["id"] == id).DeepClone().AsObject();
            row["id"] = id + "@C1"; row["status"] = "measured";
            row["generous"] = generous; row["generousInclusive"] = true; row["strict"] = strict; row["strictInclusive"] = true;
            row["evidence"] = new System.Text.Json.Nodes.JsonArray("test fixture: declared for setup C1, not a game measurement");
            return row;
        }
        rows.Add(ForC1(AccessBehaviours.PlayerJumpCeiling, 240, 240));
        rows.Add(ForC1(AccessBehaviours.PlayerGapWithoutJump, 176, 176));
        AccessCalibration? cal = null;
        var refused = Record.Exception(() => cal = AccessCalibration.Parse(Encoding.UTF8.GetBytes(doc.ToJsonString()), "test-measured.json", allowTest: true));
        Assert.True(refused is null, refused?.Message);
        Assert.Equal(240f, cal!.ForSetup(AccessBehaviours.PlayerJumpCeiling, "C1")!.Band.Strict);
        Assert.Equal(176f, cal.ForSetup(AccessBehaviours.PlayerGapWithoutJump, "C1")!.Band.Strict);
        Assert.Equal("open", cal.ForSetup(AccessBehaviours.PlayerJumpCeiling, MovementSetup.OrdinaryName)!.Status);
        // a row that does not depend on the setup still takes no setup entry
        Assert.Throws<ArgumentException>(() => AccessBehaviours.ForSetup(AccessBehaviours.PlayerStepUp, "C1"));
    }

    // ---- the rules the lab's player rows rely on (B1a-B6b, 2026-12-21) ----

    static System.Text.Json.Nodes.JsonObject Count(string cls, int n, int d, bool scored = true) =>
        new() { ["class"] = cls, ["numerator"] = n, ["denominator"] = d, ["scored"] = scored };

    [Fact]
    public void A_strict_end_resting_only_on_single_trials_is_refused()
    {
        // the corridor ladder with only its one-attempt rungs: 52 u passed once, 56 u passed once, 44 u refused four times
        string single = ShippedWith(AccessBehaviours.PlayerBodyRadius, o => o["counts"] = new System.Text.Json.Nodes.JsonArray(
            CountAt("corridor 52 u", 1, 1, 26), CountAt("corridor 56 u", 1, 1, 28), CountAt("corridor 44 u", 0, 4, 22)));
        Assert.Equal(Because("the strict end 24 of 'player.body-radius' rests on no scored count at that value in which every one of at least two trials did what its quantity names"), Refused(single));
        // an unscored run of passes does not set it either
        string unscored = ShippedWith(AccessBehaviours.PlayerBodyRadius, o => o["counts"] = new System.Text.Json.Nodes.JsonArray(
            Unscored(CountAt("corridor 48 u", 4, 4, 24)), CountAt("corridor 44 u", 0, 4, 22)));
        Assert.Equal(Because("the strict end 24 of 'player.body-radius' rests on no scored count at that value in which every one of at least two trials did what its quantity names"), Refused(unscored));
        // two passes in two trials set the measured end (the lab's rule then holds it open for verdicts: two attempts, plan 13.19)
        string two = ShippedWith(AccessBehaviours.PlayerBodyRadius, o => o["counts"] = new System.Text.Json.Nodes.JsonArray(
            InGames(CountAt("corridor 48 u", 2, 2, 24), ("b1a", 1), ("b2", 1)), InGames(CountAt("corridor 44 u", 0, 4, 22), ("b1a", 1), ("b2", 3))));
        Assert.Equal(24f, AccessCalibration.Parse(Encoding.UTF8.GetBytes(two), "two.json").Band(AccessBehaviours.PlayerBodyRadius).Strict);
        // the gap crossed without a jump: its strict end rests on four sprints at 128 u over b3 and c1 (plan 13.52 (1)), not
        // on b3's single attempts at 64 and 96 u
        var gap = AccessCalibration.ReadFile(ShippedPath).Entry(AccessBehaviours.PlayerGapWithoutJump);
        Assert.Equal(128f, gap.Band.Strict);
        Assert.Equal(160f, gap.Band.Generous);
    }

    [Fact]
    public void A_generous_end_with_no_count_in_which_every_trial_failed_is_refused()
    {
        // the drop ladder with its first all-loss rung (640 u, 0 of 4 without damage) mixed instead
        string mixed = ShippedWith(AccessBehaviours.PlayerDropNoDamage, o =>
        {
            foreach (var k in o["counts"]!.AsArray().Select(n => n!.AsObject()).Where(k => (int)k["numerator"]! == 0))
                k["numerator"] = 1;
        });
        Assert.Equal(Because("the generous end 640 of 'player.drop-no-damage' rests on no scored count at that value in which every trial failed"), Refused(mixed));
    }

    static System.Text.Json.Nodes.JsonObject Unscored(System.Text.Json.Nodes.JsonObject c) { c["scored"] = false; return c; }

    static System.Text.Json.Nodes.JsonObject CountAt(string cls, int n, int d, params float[] at)
    {
        var c = Count(cls, n, d);
        c["technique"] = "test trials";
        c["at"] = new System.Text.Json.Nodes.JsonArray([.. at.Select(v => (System.Text.Json.Nodes.JsonNode?)v)]);
        return c;
    }

    [Fact]
    public void A_strict_end_needs_an_all_pass_count_of_more_than_one_trial_at_its_own_value()
    {
        // Codex's fault (plan 13.16 (3)): the body radius's strict end moved to 22.5 (a 45 u corridor), where one trial passed,
        // while the four passes stand at 24 (48 u): a count at another value admits no end
        string fault = ShippedWith(AccessBehaviours.PlayerBodyRadius, o =>
        {
            o["strict"] = 22.5;
            o["counts"] = new System.Text.Json.Nodes.JsonArray(
                CountAt("corridor 44 u", 0, 4, 22), CountAt("corridor 45 u", 1, 1, 22.5f), CountAt("corridor 48 u", 4, 4, 24));
        });
        Assert.Equal(Because("the strict end 22.5 of 'player.body-radius' rests on no scored count at that value in which every one of at least two trials did what its quantity names"),
                     Refused(fault));
        // a count that also holds an easier value does not set it: its trials at the end itself may be one (here corridors
        // 48 and 60 u, radius 24 and 30)
        string spans = ShippedWith(AccessBehaviours.PlayerBodyRadius, o => o["counts"] = new System.Text.Json.Nodes.JsonArray(
            CountAt("corridor 44 u", 0, 4, 22), CountAt("corridors 48 and 60 u", 4, 4, 24, 30)));
        Assert.Equal(Because("the strict end 24 of 'player.body-radius' rests on no scored count at that value in which every one of at least two trials did what its quantity names"),
                     Refused(spans));
        // the count at the end's own value sets it; a value a fraction past it in the strict direction rounds to it
        string own = ShippedWith(AccessBehaviours.PlayerBodyRadius, o => o["counts"] = new System.Text.Json.Nodes.JsonArray(
            InGames(CountAt("corridor 44 u", 0, 4, 22), ("b1a", 1), ("b2", 3)), InGames(CountAt("corridor 47.4 u", 2, 2, 23.7f), ("b1a", 1), ("b2", 1))));
        Assert.Equal(24f, AccessCalibration.Parse(Encoding.UTF8.GetBytes(own), "own.json").Band(AccessBehaviours.PlayerBodyRadius).Strict);
    }

    [Fact]
    public void A_generous_end_needs_an_all_fail_count_at_its_own_value()
    {
        // the mirror fault: the body radius's generous end moved to 23 (a 46 u corridor, never run) while the failures stand
        // at 22 (44 u)
        string fault = ShippedWith(AccessBehaviours.PlayerBodyRadius, o =>
        {
            o["generous"] = 23;
            o["counts"] = new System.Text.Json.Nodes.JsonArray(CountAt("corridor 44 u", 0, 4, 22), CountAt("corridor 48 u", 4, 4, 24));
        });
        Assert.Equal(Because("the generous end 23 of 'player.body-radius' rests on no scored count at that value in which every trial failed"), Refused(fault));
        // a count without values stands for no value
        string bare = ShippedWith(AccessBehaviours.PlayerBodyRadius, o => o["counts"] = new System.Text.Json.Nodes.JsonArray(
            Count("corridor 44 u", 0, 4), CountAt("corridor 48 u", 4, 4, 24)));
        Assert.Equal(Because("the generous end 22 of 'player.body-radius' rests on no scored count at that value in which every trial failed"), Refused(bare));
    }

    [Fact]
    public void Each_shipped_band_end_rests_on_a_count_at_its_own_value()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        foreach (var e in cal.Entries.Values.Where(e => e.Type == AccessEntryType.Threshold && e.Status is "band" or "measured"))
        {
            if (e.Band.Strict is { } s) Assert.Contains(e.Counts, k => k.Numerator == k.Denominator && k.Denominator >= 2 && k.At.Count > 0);
            if (e.Band.Generous is { } g) Assert.Contains(e.Counts, k => k.Numerator == 0 && k.At.Count > 0);
        }
    }

    [Fact]
    public void An_open_row_keeps_its_lab_counts_and_evidence_and_still_gives_no_end()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        foreach (var id in new[] { AccessBehaviours.PlayerPickLineStops, AccessBehaviours.PlayerLoadDoorLanding, AccessBehaviours.LayersOther })
        {
            var e = cal.Entry(id);
            Assert.Equal("open", e.Status);
            Assert.Equal(new AccessBand(null, false, null, false), e.Band);
            Assert.NotEmpty(e.Counts);
            Assert.NotEmpty(e.Evidence);
            Assert.False(cal.IsSettled(id));
        }
    }

    [Fact]
    public void The_player_rows_hold_the_lab_figures()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        Assert.Equal(new AccessBand(22, false, 24, true), cal.Band(AccessBehaviours.PlayerBodyRadius));
        Assert.Equal(new AccessBand(140, false, 144, true), cal.Band(AccessBehaviours.PlayerBodyHeight));
        Assert.Equal(new AccessBand(640, false, 560, true), cal.Band(AccessBehaviours.PlayerDropNoDamage));
        Assert.Equal(new AccessBand(47, false, 46, true), cal.Band(AccessBehaviours.PlayerSlopeMeshStand));
        Assert.Equal(new AccessBand(160, false, 128, true), cal.Band(AccessBehaviours.PlayerGapWithoutJump));
        Assert.Equal(new AccessBand(192, false, 224, true), cal.Band(AccessBehaviours.PlayerJumpCeiling));
        Assert.Equal(new AccessBand(0, false, 1, true), cal.Band(AccessBehaviours.PlayerAimLineSlit));
        // the jump heights (plan 13.13): standing from C:/hc-runs/2026-12-21-interaction-access/lab/RESULTS-tables.md (P5;
        // Standing jump onto L064 from a distance: 6 of 6), running from RESULTS-tables.md (P6a; Running jump onto a box ledge:
        // box surface 99.3 u 3 of 3; an open-sheet tile ledge was landed once at 112 u and never at 120-144 u, 0 of 8, row P6a)
        // and RESULTS-b6.md
        Assert.Equal(("band", new AccessBand(null, false, 64, true)), (cal.Entry(AccessBehaviours.PlayerJumpStandingHeight).Status, cal.Band(AccessBehaviours.PlayerJumpStandingHeight)));
        Assert.Equal(("band", new AccessBand(null, false, 99, true)), (cal.Entry(AccessBehaviours.PlayerJumpRunningHeight).Status, cal.Band(AccessBehaviours.PlayerJumpRunningHeight)));
        foreach (var id in new[] { AccessBehaviours.PlayerPromptNeedsCollision, AccessBehaviours.PlayerLockKeyOnly, AccessBehaviours.PlayerLockPickable })
            Assert.Equal(("single game", (string?)null, "yes"), (cal.Entry(id).Status, cal.Entry(id).Answer, cal.Entry(id).Seen));
        Assert.Equal([(0, 4), (4, 4)], cal.Entry(AccessBehaviours.PlayerBodyRadius).Counts.Take(2).Select(c => (c.Numerator, c.Denominator)));
        Assert.Equal([(4, 4), (3, 4), (0, 4)], cal.Entry(AccessBehaviours.PlayerDropNoDamage).Counts.Take(3).Select(c => (c.Numerator, c.Denominator)));
        Assert.Empty(cal.CalibratedSetups);
    }

    // ---- the games behind the lab's counts (plan 13.19 (1)) ----

    static System.Text.Json.Nodes.JsonObject InGames(System.Text.Json.Nodes.JsonObject c, params (string Game, int Trials)[] games)
    {
        c["games"] = new System.Text.Json.Nodes.JsonArray([.. games.Select(g => (System.Text.Json.Nodes.JsonNode?)new System.Text.Json.Nodes.JsonObject { ["game"] = g.Game, ["trials"] = g.Trials })]);
        return c;
    }

    [Fact]
    public void Each_count_from_the_lab_names_its_games_and_their_trials()
    {
        // taken from C:/hc-runs/2026-12-21-interaction-access/lab/RESULTS-tables.md lane by lane (impl/Scal/t4/games.py):
        // the walking ceiling of 144 u passed in b1a once and in b2 twice; the generous 140 u was refused in b2 twice and b4 three times
        var cal = AccessCalibration.ReadFile(ShippedPath);
        var height = cal.Entry(AccessBehaviours.PlayerBodyHeight).Counts;
        Assert.Equal([("b1a", 1), ("b2", 2), ("c1", 6), ("c2", 2)], height.Single(c => c.Class == "ceiling 144 u, standing (b1a 1, b2 2, c1 6, c2 2)").Games.Select(g => (g.Game, g.Trials)));
        Assert.Equal([("b2", 2), ("b4", 3), ("c1", 6)], height.Single(c => c.Class == "ceiling 140 u, standing (b2 2, b4 3, c1 6)").Games.Select(g => (g.Game, g.Trials)));
        // every count of a player band row rests on the lab's games, and its games hold all its trials
        foreach (var e in cal.Entries.Values.Where(e => e.Id.StartsWith("player.", StringComparison.Ordinal) && e.Type == AccessEntryType.Threshold
                                                        && e.Status == "band" && e.Id != AccessBehaviours.PlayerSlopeTerrain))
            foreach (var c in e.Counts)
                Assert.True(c.Games.Count > 0 && c.Games.Sum(g => g.Trials) == c.Denominator, $"the count '{c.Class}' of '{e.Id}' does not name the games of its {c.Denominator} trials");
        // a count whose games do not hold its trials is refused
        string wrong = ShippedWith(AccessBehaviours.PlayerBodyRadius, o => o["counts"] = new System.Text.Json.Nodes.JsonArray(
            InGames(CountAt("corridor 44 u", 0, 4, 22), ("b1a", 1), ("b2", 2)), InGames(CountAt("corridor 48 u", 4, 4, 24), ("b1a", 1), ("b2", 3))));
        Assert.Equal(Because("the games of the count 'corridor 44 u' of 'player.body-radius' hold 3 trials, not the 4 it counts"), Refused(wrong));
        string nameless = ShippedWith(AccessBehaviours.PlayerBodyRadius, o => o["counts"] = new System.Text.Json.Nodes.JsonArray(
            InGames(CountAt("corridor 44 u", 0, 4, 22), ("", 4)), InGames(CountAt("corridor 48 u", 4, 4, 24), ("b1a", 1), ("b2", 3))));
        Assert.Equal(Because("a game of the count 'corridor 44 u' of 'player.body-radius' does not give its name and a positive whole number of trials"), Refused(nameless));
    }

    // ---- the lab's rule: an end is settled by at least four attempts across at least two games at its own value (plan 13.19, 13.20) ----

    /// <summary>The shipped file with the body radius's counts replaced: 44 u refused 0 of 4 in b1a and b2, and the given
    /// count at the strict end.</summary>
    static AccessCalibration RadiusWith(System.Text.Json.Nodes.JsonObject strictCount, System.Text.Json.Nodes.JsonObject? generousCount = null) =>
        AccessCalibration.Parse(Encoding.UTF8.GetBytes(ShippedWith(AccessBehaviours.PlayerBodyRadius, o => o["counts"] = new System.Text.Json.Nodes.JsonArray(
            generousCount ?? InGames(CountAt("corridor 44 u", 0, 4, 22), ("b1a", 1), ("b2", 3)), strictCount))), "rule.json");

    static string HeldOpen(string side, string end, string rest, string needs) =>
        $"The {side} end {end} u of '{Q("player.body-radius")}' is open for verdicts: it rests on {rest}, and the lab's rule asks for at least four attempts across at least two games, so it needs {needs}.";

    [Fact]
    public void Three_attempts_over_two_games_do_not_settle_an_end()
    {
        var cal = RadiusWith(InGames(CountAt("corridor 48 u", 3, 3, 24), ("b1a", 1), ("b2", 2)));
        var v = cal.ForVerdict(AccessBehaviours.PlayerBodyRadius);
        Assert.Null(v.Band.Strict);
        Assert.Equal(HeldOpen("strict", "24", "3 attempts in two games, every one passed", "one more attempt"), v.StrictHeldOpen);
        Assert.Equal(24f, cal.Band(AccessBehaviours.PlayerBodyRadius).Strict);
        Assert.Equal((22f, (string?)null), (v.Band.Generous!.Value, v.GenerousHeldOpen));
    }

    [Fact]
    public void Four_attempts_in_one_game_do_not_settle_an_end()
    {
        var v = RadiusWith(InGames(CountAt("corridor 48 u", 4, 4, 24), ("b2", 4))).ForVerdict(AccessBehaviours.PlayerBodyRadius);
        Assert.Null(v.Band.Strict);
        Assert.Equal(HeldOpen("strict", "24", "4 attempts in one game, every one passed", "a second game"), v.StrictHeldOpen);
        // the generous end follows the same rule: 0 of 3 in b4 alone
        var g = RadiusWith(InGames(CountAt("corridor 48 u", 4, 4, 24), ("b1a", 1), ("b2", 3)), InGames(CountAt("corridor 44 u", 0, 3, 22), ("b4", 3)))
                    .ForVerdict(AccessBehaviours.PlayerBodyRadius);
        Assert.Null(g.Band.Generous);
        Assert.Equal(HeldOpen("generous", "22", "3 attempts in one game, every one failed", "one more attempt and a second game"), g.GenerousHeldOpen);
    }

    [Fact]
    public void Four_attempts_over_two_games_settle_an_end()
    {
        var cal = RadiusWith(InGames(CountAt("corridor 48 u", 4, 4, 24), ("b1a", 1), ("b2", 3)));
        var v = cal.ForVerdict(AccessBehaviours.PlayerBodyRadius);
        Assert.Equal((new AccessBand(22, false, 24, true), (string?)null, (string?)null), (v.Band, v.GenerousHeldOpen, v.StrictHeldOpen));
        Assert.True(v.GenerousScope is not null && v.StrictScope is not null, $"the settled ends carry no scope: {v}");
        Assert.Equal(("test trials", "test trials"), (v.GenerousScope.Technique, v.StrictScope.Technique));
        Assert.Equal((22f, 24f), (cal.GenerousEnd(AccessBehaviours.PlayerBodyRadius)!.Value, cal.StrictEnd(AccessBehaviours.PlayerBodyRadius)!.Value));
    }

    [Fact]
    public void A_game_named_twice_counts_once()
    {
        // the reviewer's fault (plan 13.20 C): four attempts in b2 written as two entries for b2 are one game
        var v = RadiusWith(InGames(CountAt("corridor 48 u", 4, 4, 24), ("b2", 2), ("b2", 2))).ForVerdict(AccessBehaviours.PlayerBodyRadius);
        Assert.Null(v.Band.Strict);
        Assert.Equal(HeldOpen("strict", "24", "4 attempts in one game, every one passed", "a second game"), v.StrictHeldOpen);
    }

    [Fact]
    public void A_count_pooled_over_several_values_never_settles_an_end()
    {
        // the reviewer's fault (plan 13.20 C): 4 of 4 over corridors 46 and 48 u is not four attempts at 48 u
        var v = RadiusWith(InGames(CountAt("corridors 46 and 48 u", 4, 4, 23, 24), ("b1a", 1), ("b2", 3))).ForVerdict(AccessBehaviours.PlayerBodyRadius);
        Assert.Null(v.Band.Strict);
        Assert.Equal($"The strict end 24 u of '{Q("player.body-radius")}' is open for verdicts: no count of this lab's games holds attempts at that value alone, and the lab's rule asks for at least four attempts across at least two games.",
                     v.StrictHeldOpen);
        // the running jump's generous 120 u before game c1: 0 of 2 at 120 u alone, not the 0 of 8 at 120-144 u
        var running = AccessCalibration.Parse(Encoding.UTF8.GetBytes(ShippedWith(AccessBehaviours.PlayerJumpRunningHeight, o =>
        {
            o.Remove("generousKeptOpen"); o["generous"] = 120;
            var counts = o["counts"]!.AsArray();
            foreach (var near in counts.Select(n => n!.AsObject()).Where(c => ((string?)c["class"])!.StartsWith("tile ledge 120 u, take-off near", StringComparison.Ordinal)).ToList())
                counts.Remove(near);
            var c = counts.Select(n => n!.AsObject()).Single(c => (string?)c["class"] == "tile ledge 120 u (b4 2, c1 2, c2 2)");
            c.Remove("heldOpen"); c["denominator"] = 2; c["games"]!.AsArray().RemoveAt(2); c["games"]!.AsArray().RemoveAt(1);
        })), "before-c1.json").ForVerdict(AccessBehaviours.PlayerJumpRunningHeight);
        Assert.Equal($"The generous end 120 u of '{Q("player.jump.running-height")}' is open for verdicts: it rests on 2 attempts in one game, every one failed, and the lab's rule asks for at least four attempts across at least two games, so it needs two more attempts and a second game.",
                     running.GenerousHeldOpen);
    }

    [Fact]
    public void A_row_that_follows_an_earlier_source_record_is_exempt()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        foreach (var id in new[] { AccessBehaviours.NpcStepUp, AccessBehaviours.NpcFloatWall, AccessBehaviours.NpcNarrowing, AccessBehaviours.PlayerSlopeTerrain })
        {
            Assert.False(cal.Entry(id).UnderLabRule);
            Assert.Equal(new AccessVerdictBand(cal.Band(id), null, null), cal.ForVerdict(id));
        }
        Assert.True(cal.Entry(AccessBehaviours.PlayerBodyRadius).UnderLabRule);
        // a lab row whose counts lose their games is not exempt: it is refused (plan 13.25 (1); before, it read as before the rule)
        string bare = ShippedWith(AccessBehaviours.PlayerBodyRadius, o => o["counts"] = new System.Text.Json.Nodes.JsonArray(
            CountAt("corridor 44 u", 0, 4, 22), CountAt("corridor 48 u", 3, 3, 24)));
        Assert.Equal(Because("the count 'corridor 44 u' of 'player.body-radius' names no games, and every count of a row that rests on this lab's games must name them"), Refused(bare));
        // a shipped file must name its earlier source records
        var doc = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(ShippedPath))!.AsObject();
        doc.Remove("earlierSourceRows");
        Assert.Equal(Because("it does not list the rows that follow earlier source records"), Refused(doc.ToJsonString()));
        // the file says so
        string about = System.Text.Json.JsonDocument.Parse(File.ReadAllText(ShippedPath)).RootElement.GetProperty("about").GetString()!;
        Assert.Contains("Ends that follow an earlier source record (the NPC and seat rows and the player's terrain slope) carry no games and are exempt from that rule.", about, StringComparison.Ordinal);
    }

    [Fact]
    public void A_lab_row_stripped_of_its_games_is_refused_and_never_exempt()
    {
        // plan 13.25 (1): exemption follows the row's named source, never a missing game tag
        string stripped = ShippedWith(AccessBehaviours.PlayerJumpRunningHeight, o =>
        {
            foreach (var c in o["counts"]!.AsArray().Select(n => n!.AsObject())) c.Remove("games");
        });
        Assert.Equal(Because("the count 'closed box, surface 67.5 u' of 'player.jump.running-height' names no games, and every count of a row that rests on this lab's games must name them"),
                     Refused(stripped));
        // one count without its games is enough
        string one = ShippedWith(AccessBehaviours.PlayerJumpRunningHeight, o =>
            o["counts"]!.AsArray().Select(n => n!.AsObject()).Single(c => (string?)c["class"] == "tile ledge 120 u (b4 2, c1 2, c2 2)").Remove("games"));
        Assert.Equal(Because("the count 'tile ledge 120 u (b4 2, c1 2, c2 2)' of 'player.jump.running-height' names no games, and every count of a row that rests on this lab's games must name them"),
                     Refused(one));
    }

    [Fact]
    public void The_player_rows_as_the_detectors_read_them()
    {
        // plan 13.19 (6): the measured values stay pinned in The_player_rows_hold_the_lab_figures; here each end reads as a
        // verdict may use it. After game c1 (plan 13.42 (1)) every short end of impl/Scal/SHORT-ENDS.md is settled but the
        // running jump's generous 120 u, kept open against its 0 of 4 (plan 13.42 (2)) until c2s and c2 settled it (plan 13.57).
        var cal = AccessCalibration.ReadFile(ShippedPath);
        var expected = new Dictionary<string, AccessBand>
        {
            [AccessBehaviours.PlayerStepUp] = new(null, false, 27, true),
            [AccessBehaviours.PlayerStepUpOpenSheet] = new(48, false, 24, true),
            [AccessBehaviours.PlayerBodyRadius] = new(22, false, 24, true),
            [AccessBehaviours.PlayerBodyHeight] = new(140, false, 144, true),
            [AccessBehaviours.PlayerSlopeTerrain] = new(48.4f, false, 43.7f, true),
            [AccessBehaviours.PlayerSlopeMesh] = new(47, false, 46, true),
            [AccessBehaviours.PlayerSlopeMeshStand] = new(47, false, 46, true),
            [AccessBehaviours.PlayerJumpStandingHeight] = new(null, false, 64, true),
            [AccessBehaviours.PlayerJumpRunningHeight] = new(null, false, 99, true),
            [AccessBehaviours.PlayerJumpGap] = new(384, false, 320, true),
            [AccessBehaviours.PlayerGapWithoutJump] = new(160, false, 128, true),
            [AccessBehaviours.PlayerJumpCeiling] = new(192, false, 224, true),
            [AccessBehaviours.PlayerDropNoDamage] = new(640, false, 560, true),
            [AccessBehaviours.PlayerPickLength] = new(183, false, 173, true),
            [AccessBehaviours.PlayerAimLineSlit] = new(0, false, 1, true),
        };
        foreach (var (id, band) in expected)
        {
            var v = AtTrialScope(cal, id);
            Assert.True(band == v.Band, $"'{id}' reads as {v.Band} for verdicts, not {band}");
            // an end held open always says why, and a settled or unmeasured end never does
            Assert.Equal(cal.Band(id).Generous is not null && band.Generous is null, v.GenerousHeldOpen is not null);
            Assert.Equal(cal.Band(id).Strict is not null && band.Strict is null, v.StrictHeldOpen is not null);
        }
        Assert.Empty(expected.Keys.Where(id => AtTrialScope(cal, id).StrictHeldOpen is not null));
        Assert.Empty(expected.Keys.Where(id => AtTrialScope(cal, id).GenerousHeldOpen is not null));
    }

    [Fact]
    public void A_detector_reads_a_short_end_of_the_shipped_file_as_open_with_its_reason()
    {
        // the walking ceiling of 144 u as it stood before game c1, 3 of 3 standing (b1a 1, b2 2) and the same sneaking:
        // measured, kept, and open for verdicts
        var cal = AccessCalibration.Parse(Encoding.UTF8.GetBytes(ShippedWith(AccessBehaviours.PlayerBodyHeight, o =>
        {
            var c = o["counts"]!.AsArray().Select(n => n!.AsObject()).Single(c => (string?)c["class"] == "ceiling 144 u, standing (b1a 1, b2 2, c1 6, c2 2)");
            c["numerator"] = 3; c["denominator"] = 3;
            c["games"]!.AsArray().RemoveAt(3); c["games"]!.AsArray().RemoveAt(2);
        })), "before-c1.json");
        Assert.Equal(144f, cal.Band(AccessBehaviours.PlayerBodyHeight).Strict);
        Assert.Null(cal.StrictEnd(AccessBehaviours.PlayerBodyHeight));
        Assert.Equal($"The strict end 144 u of '{Q("player.body-height")}' is open for verdicts: it rests on 3 attempts in two games, every one passed, and the lab's rule asks for at least four attempts across at least two games, so it needs one more attempt.",
                     cal.ForVerdict(AccessBehaviours.PlayerBodyHeight).StrictHeldOpen);
        // its generous end, 0 of 5 at 140 u in b2 and b4, is settled
        Assert.Equal(140f, cal.GenerousEnd(AccessBehaviours.PlayerBodyHeight));
    }

    // ---- the rows the detectors need next (plan 13.38 (2), 13.36 (1), 13.39) ----

    /// <summary>The shipped file and every test file, each read as a test may read it.</summary>
    static IEnumerable<(string Name, AccessCalibration Cal)> EveryFile() =>
        new[] { ("shipped", AccessCalibration.ReadFile(ShippedPath)) }
            .Concat(new[] { "test-measured.json", "test-measured-step60.json", "test-before-player-lab.json" }
                        .Select(f => (f, AccessCalibration.ReadFile(TestPath(f), allowTest: true))));

    static readonly AccessVerdictBand OpenForVerdicts = new(new AccessBand(null, false, null, false), null, null);

    /// <summary>The NPC body the overhead ladder measured (lab/phaseD/OVERHEAD-TOTALS-H1H2.md, "standard"): an adult Nord,
    /// race height 1.03, its own height setting 1.0, no placed scale, under a flat underside, walking to a chair.</summary>
    static Mutagen.Bethesda.Plugins.FormKey RaceOf(uint id) => new(Mutagen.Bethesda.Plugins.ModKey.FromNameAndExtension("Skyrim.esm"), id);
    static Mutagen.Bethesda.Plugins.FormKey NordRace => RaceOf(0x013746);
    static readonly AccessActorScope LadderNpc = new(AccessNpcBodyKind.Adult, 1.03f, 1.0f, 1.0f, AccessUnderside.Flat, AccessGait.Walk) { Race = NordRace, RaceName = "NordRace", Sex = AccessNpcSex.Male };

    /// <summary>The two 1.3 bodies the v4 fixture measured (lab/phaseD/HANDBACK-V4H1.md, HANDBACK-V4H2.md): own height 1.3 on
    /// the record, and placed scale 1.3 in the plugin; each its own entry, never merged (plan 13.69).</summary>
    static readonly AccessActorScope OwnHeight13 = LadderNpc with { OwnHeight = 1.3f };
    static readonly AccessActorScope PlacedScale13 = LadderNpc with { PlacedScale = 1.3f };
    const string StdBody = "standard body (race height 1.03, own height 1.0, placed scale 1.0)";
    const string Own13Body = "own height 1.3 (race height 1.03, placed scale 1.0)";
    const string Placed13Body = "placed scale 1.3 (race height 1.03, own height 1.0)";
    const string Own09Body = "own height 0.9 (race height 1.03, placed scale 1.0)";
    const string SetScaleBody = "the standard body with SetScale 1.3 called in the running game";
    const string ChairWalk = "the default walk to a chair at walking pace";
    const string SetApart = "set apart, changes no count";

    [Fact]
    public void An_NPCs_head_room_counts_count_B_on_the_line_and_settles_both_ends_for_four_measured_bodies()
    {
        // plan 13.108, 13.118, 13.119: count B of lab/phaseD/THREEWAY-V4H4.md, every head-room game without V4H3's round 3 and
        // without the three attempts whose recording lost samples; on the line only (RETAB-ONLINE.md, SCORE-V5*.md)
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.NpcHeadRoom;
        var e = cal.Entry(id);
        Assert.Equal(("band", AccessEntryType.Threshold, (AccessFavours?)AccessFavours.Lower, "u"), (e.Status, e.Type, e.Favours, e.Unit));
        Assert.Equal(new AccessBand(128, false, 136, true), e.Band);
        Assert.True(e.UnderLabRule);
        // the counts: one per body and value, attempts on the line only, games as count B gives them
        (string, int)[] h1 = [("H1overhead", 1), ("H2overhead", 1)], h2 = [("H1overhead", 2), ("H2overhead", 2)], v2 = [("V4H1", 2), ("V4H2", 2)];
        var expected = new List<(string Body, float At, int N, int D, (string, int)[] Games)>();
        foreach (var at in new[] { 96f, 104f, 112f }) expected.Add((StdBody, at, 0, 2, h1));
        expected.Add((StdBody, 120f, 0, 6, [("H1overhead", 1), ("H2overhead", 1), ("V4H3", 2), ("V4H4", 2)]));
        expected.Add((StdBody, 128f, 0, 7, [("H1overhead", 1), ("H2overhead", 1), ("V4H3", 2), ("V4H4", 3)]));
        expected.Add((StdBody, 136f, 8, 8, [("H1overhead", 2), ("H2overhead", 2), ("V4H3", 2), ("V4H4", 2)]));
        foreach (var at in new[] { 144f, 160f }) expected.Add((StdBody, at, 4, 4, h2));
        expected.Add((Own13Body, 120f, 0, 6, [("V4H1", 1), ("V4H2", 1), ("V4H3", 2), ("V4H4", 2)]));
        expected.Add((Own13Body, 128f, 0, 5, [("V4H1", 1), ("V4H2", 1), ("V4H3", 2), ("V4H4", 1)]));
        foreach (var at in new[] { 136f, 144f }) expected.Add((Own13Body, at, 4, 4, v2));
        expected.Add((Placed13Body, 120f, 0, 5, [("V4H1", 1), ("V4H2", 1), ("V4H3", 1), ("V4H4", 2)]));
        expected.Add((Placed13Body, 128f, 0, 5, [("V4H1", 1), ("V4H2", 1), ("V4H3", 2), ("V4H4", 1)]));
        foreach (var at in new[] { 136f, 144f }) expected.Add((Placed13Body, at, 4, 4, v2));
        foreach (var at in new[] { 104f, 112f, 120f, 128f }) expected.Add((Own09Body, at, 0, 6, [("V4H1", 1), ("V4H2", 1), ("V4H3", 2), ("V4H4", 2)]));
        foreach (var at in new[] { 136f, 144f }) expected.Add((Own09Body, at, 4, 4, [("V4H3", 2), ("V4H4", 2)]));
        Assert.Equal(expected.Select(x => (x.Body, x.At, x.N, x.D, string.Join(" ", x.Games))),
                     e.Counts.Where(c => c.At.Count > 0 && c.Lane is null).Select(c => (c.Class[..c.Class.IndexOf(':')], c.At.Single(), c.Numerator, c.Denominator,
                                                                      string.Join(" ", c.Games.Select(g => (g.Game, g.Trials))))));
        Assert.All(e.Counts, c => Assert.Equal(ChairWalk, c.Scope?.Technique));
        // item 1f: the scope of the trials, carried by every count at a value and so by every settled end
        Assert.All(e.Counts.Where(c => c.At.Count > 0 && c.Lane is null), c => Assert.Equal(BeamTarget, c.Scope?.Target));
        // the attempts that lost samples, V4H3's unrecorded wall control and V4H3's round 3 are cited by no count
        foreach (var name in new[] { "PD5S120", "PD5N128", "PD5S128", "PD5Wall a2", "round 3", "a2", "a3", "re-entered", "order effect" })
            Assert.All(e.Counts, c => Assert.DoesNotContain(name, c.Class, StringComparison.Ordinal));
        var lost = e.Observations.Where(o => o.Context.StartsWith(LostSamples, StringComparison.Ordinal)).ToList();
        Assert.Equal([("V4H3 PD5S120 a2", 120f), ("V4H4 PD5N128 a2", 128f), ("V4H4 PD5S128 a2", 128f), ("V4H3 PD5Wall a2", 0f)],
                     lost.Select(o => (o.Context.Substring(LostSamples.Length + 2, 15), o.Low)));
        Assert.All(lost, o => Assert.False(o.Scored));
        Assert.Single(e.Observations, o => o.Context.Contains("V4H3's round 3, PD5H128 a3", StringComparison.Ordinal) && o.Low == 128 && o.Denominator == 1);
        // item 1e: the order effect is an observation with its source and no calibration use
        var order = Assert.Single(e.Observations, o => o.Context.StartsWith("the order effect", StringComparison.Ordinal));
        Assert.Contains("no calibration use", order.Context, StringComparison.Ordinal);
        Assert.Contains("HANDBACK-V4H4.md", order.Context, StringComparison.Ordinal);
        // the controls are counts of another condition: no value, so they settle nothing
        Assert.Equal([(4, 4), (0, 2), (4, 4), (0, 3)], e.Counts.Where(c => c.At.Count == 0).Select(c => (c.Numerator, c.Denominator)));

        // each measured body: both ends settled on its own counts, with the scope of its trials
        foreach (var body in new[] { LadderNpc, OwnHeight13, PlacedScale13, OwnHeight09 })
        {
            var v = cal.ForScope(id, new AccessScopeClaim(body, Pace: AccessPace.Walk));
            // the head-room series settled 131 u for the standard body (Each_body_of_the_head_room_series_has_its_own_ends_and_no_other)
            Assert.True(new AccessBand(128, false, body == LadderNpc ? 131 : 136, true) == v.Band, $"{body}: the head room reads as {v.Band}");
            Assert.Equal(((string?)null, (string?)null), (v.GenerousHeldOpen, v.StrictHeldOpen));
            Assert.Equal((ChairWalk, body == LadderNpc ? MeshBeamTarget : BeamTarget, ChairWalk, body == LadderNpc ? MeshBeamTarget : BeamTarget), (v.StrictScope?.Technique, v.StrictScope?.Target, v.GenerousScope?.Technique, v.GenerousScope?.Target));
        }
        // item 1c: own height 0.9 under 136 and 144 u is settled and carries both counts in what a caller reads
        foreach (var at in new[] { 136f, 144f })
        {
            var c = e.Counts.Single(k => k.Actor is { } a && a.Matches(OwnHeight09) && k.At.Single() == at);
            Assert.Contains("4 attempts over 2 games; 3 if the first game's second round is also set aside", c.Class, StringComparison.Ordinal);
        }
        Assert.Contains("4 attempts over 2 games; 3 if the first game's second round is also set aside", e.Known, StringComparison.Ordinal);

        // every other body, and a caller that states none, gets the row open: race height, own height and placed scale apart
        string why = $"The ends of '{Q("npc.head-room")}' hold only for the NPC bodies its trials measured, each on its own counts ("
                     + "an adult male of NordRace, race height 1.03, own height setting 1 and placed scale 1, so load-time scale 1.03, under a flat underside, walking; "
                     + "an adult male of NordRace, race height 1.03, own height setting 1.3 and placed scale 1, so load-time scale 1.339, under a flat underside, walking; "
                     + "an adult male of NordRace, race height 1.03, own height setting 1 and placed scale 1.3, so load-time scale 1.339, under a flat underside, walking; "
                     + "an adult male of NordRace, race height 1.03, own height setting 0.9 and placed scale 1, so load-time scale 0.927, under a flat underside, walking; "
                     + "an adult male of WoodElfRace, race height 0.98, own height setting 1 and placed scale 1, so load-time scale 0.98, under a flat underside, walking; "
                     + "an adult male of HighElfRace, race height 1.08, own height setting 1 and placed scale 1, so load-time scale 1.08, under a flat underside, walking; "
                     + "an adult male of NordRace, race height 1.03, own height setting 1 and placed scale 1.0485, so load-time scale 1.07996 by these numbers and 1.0815 as the game loaded it, under a flat underside, walking; "
                     + "an adult female of NordRace, race height 1.03, own height setting 1 and placed scale 1, so load-time scale 1.03, under a flat underside, walking; "
                     + "an adult male of ImperialRace, race height 1, own height setting 1 and placed scale 1, so load-time scale 1, under a flat underside, walking; "
                     + "an adult male of BretonRace, race height 1, own height setting 1 and placed scale 1, so load-time scale 1, under a flat underside, walking; "
                     + "an adult female of BretonRace, race height 0.95, own height setting 1 and placed scale 1, so load-time scale 0.95, under a flat underside, walking; "
                     + "an adult female of DarkElfRace, race height 1, own height setting 1 and placed scale 1, so load-time scale 1, under a flat underside, walking; "
                     + "an adult male of ArgonianRace, race height 1.01, own height setting 1 and placed scale 1, so load-time scale 1.01, under a flat underside, walking"
                     + "); this NPC's body was not measured, so neither end is settled for it.";
        var others = new (string Name, AccessScopeClaim? Claim)[]
        {
            ("no scope", null),
            ("no body", new AccessScopeClaim()),
            ("own height 1.15", new(LadderNpc with { OwnHeight = 1.15f })),
            ("placed scale 1.15", new(LadderNpc with { PlacedScale = 1.15f })),
            ("placed scale 0.9", new(LadderNpc with { PlacedScale = 0.9f })),
            ("own height 1.3 and placed scale 1.3 together", new(LadderNpc with { OwnHeight = 1.3f, PlacedScale = 1.3f })),
            ("race height 1.0", new(LadderNpc with { RaceHeight = 1.0f })),
            ("race 1.0, own 1.03: the standard load-time scale", new(LadderNpc with { RaceHeight = 1.0f, OwnHeight = 1.03f })),
            ("race 1.339: the 1.3 bodies' load-time scale", new(LadderNpc with { RaceHeight = 1.339f })),
            ("a child", new(LadderNpc with { Body = AccessNpcBodyKind.Child })),
            ("a creature", new(LadderNpc with { Body = AccessNpcBodyKind.Creature })),
            ("a round underside", new(LadderNpc with { Underside = AccessUnderside.Round })),
            ("a child, running", new(LadderNpc with { Body = AccessNpcBodyKind.Child, Gait = AccessGait.Run })),
        };
        foreach (var (name, claim) in others)
        {
            var v = claim is null ? cal.ForVerdict(id) : cal.ForScope(id, claim);
            Assert.True(new AccessBand(null, false, null, false) == v.Band, $"{name}: the head room reads as {v.Band}");
            // a Nord with the numbers of the Imperial, the Breton man and the Dark Elf the series measured is told that it is the race that differs
            string said = name == "race height 1.0" ? why.Replace("this NPC's body was not measured,", "this body was not measured: the lab measured these numbers on ImperialRace and BretonRace and DarkElfRace only,", StringComparison.Ordinal) : why;
            Assert.Equal((said, said), (v.GenerousHeldOpen, v.StrictHeldOpen));
            Assert.Equal(((AccessTrialScope?)null, (AccessTrialScope?)null), (v.GenerousScope, v.StrictScope));
        }
        // a measured body at a run, or fighting: the sentence names the gait that was not measured (plan 13.90 ruling 2)
        foreach (var (name, body, words) in new[] { ("running", LadderNpc with { Gait = AccessGait.Run }, "at a run"),
                                                    ("own height 0.9, running", OwnHeight09 with { Gait = AccessGait.Run }, "at a run"),
                                                    ("fighting", LadderNpc with { Gait = AccessGait.Fight }, "while fighting") })
        {
            var v = cal.ForScope(id, new AccessScopeClaim(body, Pace: AccessPace.Walk));
            string gait = $"The ends of '{Q("npc.head-room")}' were measured on walking NPCs only; an NPC {words} was not measured, so neither end is settled for it.";
            Assert.True(new AccessBand(null, false, null, false) == v.Band, $"{name}: the head room reads as {v.Band}");
            Assert.Equal((gait, gait), (v.GenerousHeldOpen, v.StrictHeldOpen));
        }
        // a use at a run reads open through the pace as well
        Assert.Null(cal.ForScope(id, new AccessScopeClaim(OwnHeight09, Pace: AccessPace.Run)).Band.Strict);
        Assert.Null(cal.StrictEnd(id));
        Assert.Null(cal.GenerousEnd(id));
        Assert.False(cal.IsSettled(id));

        // item 1d: the open cases, each with the sentence a report shows; item 1f: the scope stated
        foreach (var sentence in new[]
        {
            "Between 128 and 136 u only 131 u was measured, and only for the Nord man and the Nord woman of race height 1.03 at own height and placed scale 1: both walk under it.",
            "Head room at a run was not measured: every trial was a walking NPC (plan 13.90).",
            "A height changed while the game runs was measured in one game only: the standard record resized with SetScale 1.3 in game H3overheadN, so it settles nothing; a detector reads the plugins and judges such an NPC by the body its plugins give it.",
            "Own height 1.3 under 145.6, 166.4 and 187.2 u was measured in one game only (H3overheadN, 2 of 2 walked under each): observations, never an end.",
            "The standard body under 96, 104 and 112 u has 2 attempts on the line over two games at each value (H1overhead, H2overhead), all stopped, short of the lab's rule at those values; it reads as not walked under only through the settled generous end 128 u, because the row is a threshold (no reading credits a walk under a beam at or below its generous end).",
            "Scope of every end: a walking NPC of the bodies named; a solid flat beam across the whole lane; a level floor; the beam's underside height measured from the floor the NPC walks on.",
        })
            Assert.Contains(sentence, e.Known, StringComparison.Ordinal);

        // the 28 attempts that left the line: observations set apart, 0 of n each, counted nowhere
        var apart = e.Observations.Where(o => o.Context.StartsWith(SetApart, StringComparison.Ordinal)).ToList();
        var apartExpected = new List<(string Body, float At, int D)>();
        foreach (var at in new[] { 96f, 104f, 112f, 120f, 128f }) apartExpected.Add((StdBody, at, 2));
        foreach (var body in new[] { Own13Body, Placed13Body }) foreach (var at in new[] { 120f, 128f }) apartExpected.Add((body, at, 2));
        foreach (var at in new[] { 104f, 112f, 120f, 128f }) apartExpected.Add((Own09Body, at, 2));
        foreach (var at in new[] { 120f, 128f }) apartExpected.Add((SetScaleBody, at, 1));
        Assert.Equal(apartExpected.Count, apart.Count);
        for (int i = 0; i < apart.Count; i++)
        {
            var (body, at, d) = apartExpected[i];
            Assert.True(apart[i].Context.Contains(body, StringComparison.Ordinal), $"set-apart observation {i} is not about {body}: {apart[i].Context}");
            Assert.Equal((at, at, 0, d, true), (apart[i].Low, apart[i].High, apart[i].Numerator, apart[i].Denominator, apart[i].Scored));
            Assert.Contains("left the line", apart[i].Context, StringComparison.Ordinal);
        }
        Assert.Equal(28, apart.Sum(o => o.Denominator));
        // own height 0.9 is in the scope now: no observation of it outside the set-apart ones
        Assert.Empty(e.Observations.Where(o => o.Context.StartsWith(Own09Body, StringComparison.Ordinal)));
        // game H3overheadN: own height 1.3 higher walks and SetScale 1.3, observations only
        foreach (var h in new[] { 145.6f, 166.4f, 187.2f })
            Assert.Single(e.Observations.Where(o => MathF.Abs(o.Low - h) < 1e-3f && o.Context.Contains("own height setting is 1.3", StringComparison.Ordinal) && o.Numerator == 2 && o.Denominator == 2));
        foreach (var (h, n, d) in new[] { (120f, 0, 1), (128f, 0, 1), (136f, 2, 2), (144f, 2, 2) })
            Assert.Single(e.Observations.Where(o => o.Low == h && o.Context.StartsWith(SetScaleBody, StringComparison.Ordinal) && o.Numerator == n && o.Denominator == d));
        // the placed reference's higher walks in H1overhead and H2overhead stay observations
        foreach (var h in new[] { 145.6f, 166.4f, 187.2f })
            Assert.Single(e.Observations.Where(o => MathF.Abs(o.Low - h) < 1e-3f && o.Context.Contains("placed reference carries scale 1.3", StringComparison.Ordinal) && o.Numerator == 4 && o.Denominator == 4));
        // the one earlier trial (Ratway hall)
        foreach (var (lo, hi, n) in new[] { (100f, 110f, 0), (120f, 130f, 1), (140f, 150f, 1), (160f, 170f, 1) })
            Assert.Contains(e.Observations, o => o.Low == lo && o.High == hi && o.Numerator == n && o.Denominator == 1);
        Assert.Equal(3 + 4 + 3 + 4 + 15 + 4 + 1 + 1, e.Observations.Count);
        foreach (var f in new[] { "RETAB-ONLINE.md", "THREEWAY-V4H4.md", "THREEWAY-V4H4.json", "SCORE-V5.md", "SCORE-V5-V4H4.md", "HANDBACK-V4H3.md", "HANDBACK-V4H4.md", "OVERHEAD-TOTALS-H1H2.md" })
            Assert.Contains(e.Evidence, x => x.StartsWith(LabPhaseD + f, StringComparison.Ordinal));
        Assert.Contains("own height 1.3 and placed scale 1.3 are separate entries", e.Known, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("standing height", e.Quantity, StringComparison.Ordinal);
    }

    /// <summary>Own height 0.9 on the record (GetScale 0.927), the fourth body the head-room games measured (V4H1 to V4H4).</summary>
    static readonly AccessActorScope OwnHeight09 = LadderNpc with { OwnHeight = 0.9f };
    const string BeamTarget = "a solid flat beam across the whole lane, over a level floor; its underside's height is measured from the floor the NPC walks on";
    const string MeshBeamTarget = "a static mesh beam of three counters across the whole lane, 54.1 u deep, over a level floor; its underside's height is measured from the floor the NPC walks on";
    const string LostSamples = "not scored, the recording lost samples";

    const string LabPhaseD = "C:/hc-runs/2026-12-21-interaction-access/lab/phaseD/";

    [Fact]
    public void The_test_files_keep_the_head_room_open_in_units_with_the_one_earlier_trial()
    {
        foreach (var (name, cal) in EveryFile().Skip(1))
        {
            var e = cal.Entry(AccessBehaviours.NpcHeadRoom);
            Assert.Equal(("open", "u"), (e.Status, e.Unit));
            Assert.Equal(new AccessBand(null, false, null, false), e.Band);
            Assert.True(new AccessBand(null, false, null, false) == cal.ForScope(AccessBehaviours.NpcHeadRoom, new AccessScopeClaim(LadderNpc)).Band, name);
            Assert.Equal([(100f, 110f), (120f, 130f), (140f, 150f), (160f, 170f)], e.Observations.Select(o => (o.Low, o.High)));
        }
    }

    [Fact]
    public void A_fraction_of_standing_height_is_no_longer_a_unit_and_a_bad_scope_is_refused()
    {
        // plan 13.44 (2): the head room is a height in u; no row is measured in standing heights
        Assert.DoesNotContain("times standing height", AccessCalibration.Units);
        Assert.Equal(Because("the threshold 'npc.head-room' states the unit 'times standing height', which is not one of degrees, u"),
                     Refused(ShippedWith(AccessBehaviours.NpcHeadRoom, o => o["unit"] = "times standing height")));
        Assert.Equal(Because("the behaviour 'npc.head-room' states the body 'teen', which is not one of adult, child, creature"),
                     Refused(ShippedWith(AccessBehaviours.NpcHeadRoom, o => FirstBody(o["appliesTo"]!["actor"]!)["body"] = "teen")));
        Assert.Equal(Because("the behaviour 'npc.head-room' does not state its actor's placedScale as a positive number"),
                     Refused(ShippedWith(AccessBehaviours.NpcHeadRoom, o => FirstBody(o["appliesTo"]!["actor"]!).Remove("placedScale"))));
        Assert.Equal(Because("the behaviour 'npc.head-room' states a scope of trials that names nothing"),
                     Refused(ShippedWith(AccessBehaviours.NpcHeadRoom, o => o["appliesTo"] = new System.Text.Json.Nodes.JsonObject())));
        Assert.Equal(Because("the category 'npc.seat-use' states a scope of trials other than the conditions a use must meet"),
                     Refused(ShippedWith(AccessBehaviours.NpcSeatUse, o => o["appliesTo"] = System.Text.Json.Nodes.JsonNode.Parse("{\"actor\":{\"body\":\"adult\",\"raceHeight\":1,\"ownHeight\":1,\"placedScale\":1,\"underside\":\"flat\",\"gait\":\"walk\"}}"))));
    }

    /// <summary>The scope a pick test states for a body of the animated-static layer with both conditions of the scan's trials.</summary>
    static readonly AccessScopeClaim AnimStaticPick = new(Layer: "SKYL_ANIMSTATIC",
        Holds: new HashSet<string>(StringComparer.Ordinal) { AccessScopeConditions.TargetInViewAtTrialDistance, AccessScopeConditions.AimLineToBodyUnobstructed }, EyeDistance: 100);

    [Fact]
    public void The_crosshairs_side_reach_is_a_row_with_each_targets_fit_apart_and_its_one_game_held_open()
    {
        // plan 13.45 (3), 13.47: lab/scan-shapes/REPORT.md (tables B and D), model-thinbare-cyl.out; looks of game c1
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.PlayerPickSideReach;
        var e = cal.Entry(id);
        Assert.Equal(("band", AccessEntryType.Threshold, (AccessFavours?)AccessFavours.Higher, "u"), (e.Status, e.Type, e.Favours, e.Unit));
        // strict: the game's own pick radius; generous: the largest fitted R (the door's 16.58) + the eye-position error 0.32 +
        // the bracket error, the larger figure 0.4, not rounded down
        Assert.Equal(16.0f, e.Band.Strict);
        Assert.True(e.Band.Generous is { } g && g >= 16.58f + 0.32f + 0.4f - 1e-4f && MathF.Abs(g - 17.3f) < 1e-4f, $"the generous end is {e.Band.Generous}");
        Assert.Equal((false, true), (e.Band.GenerousInclusive, e.Band.StrictInclusive));
        Assert.True(e.UnderLabRule);
        // each target's counts apart; all from game c1
        var strict = e.Counts.Where(c => c.At.SequenceEqual([16.0f])).Select(c => (c.Class[..c.Class.IndexOf(':')], c.Numerator, c.Denominator)).ToList();
        Assert.Equal([("RChest", 135, 135), ("RDoor", 192, 192)], strict);
        var generous = e.Counts.Where(c => c.At.Contains(17.3f)).Select(c => (c.Class[..c.Class.IndexOf(':')], c.Numerator, c.Denominator)).ToList();
        Assert.Equal([("RChest", 0, 3)], generous);
        // the blocked side of games c3 and c3c (turn 11) is the only other game's count, and it gives no value of R
        Assert.All(e.Counts.Where(c => !c.Class.StartsWith("blocked side", StringComparison.Ordinal)), c => Assert.Equal([("c1", c.Denominator)], c.Games.Select(x => (x.Game, x.Trials))));
        Assert.All(e.Counts, c => Assert.StartsWith("first person standing", c.Scope?.Technique ?? ""));
        // the residuals apart: the chest's and the door's brackets are disjoint, so no common fit is entered
        var chest = e.Observations.Single(o => o.Context.StartsWith("RChest, closed", StringComparison.Ordinal));
        var door = e.Observations.Single(o => o.Context.StartsWith("RDoor, closed", StringComparison.Ordinal));
        Assert.Equal((16.33f, 16.39f, 187, 187), (chest.Low, chest.High, chest.Numerator, chest.Denominator));
        Assert.Equal((16.42f, 16.58f, 226, 226), (door.Low, door.High, door.Numerator, door.Denominator));
        Assert.True(chest.High < door.Low);
        Assert.Equal(door.High, e.Observations.Max(o => o.Context.Contains("closed", StringComparison.Ordinal) ? o.High : 0));
        // the lever is an observation, not an end
        var lever = e.Observations.Single(o => o.Context.StartsWith("RLever", StringComparison.Ordinal));
        Assert.Equal((16.45f, 198, 201), (lever.Low, lever.Numerator, lever.Denominator));
        Assert.Empty(e.Counts.Where(c => c.Class.Contains("RLever", StringComparison.Ordinal)));
        // the scope: the animated-static layer, the target as in its trials, the stretch to the body unobstructed
        Assert.Equal("SKYL_ANIMSTATIC", e.AppliesTo?.Layer);
        Assert.Equal([AccessScopeConditions.TargetInViewAtTrialDistance, AccessScopeConditions.AimLineToBodyUnobstructed], e.AppliesTo!.Conditions);
        Assert.Empty(e.AppliesTo.Actors);
        Assert.Contains("16.58 + 0.32 + 0.4 = 17.30", string.Join(" ", e.Evidence), StringComparison.Ordinal);
        Assert.Contains("c2s and c2", string.Join(" ", e.Evidence), StringComparison.Ordinal);
        Assert.Contains("Whether a static wall in that stretch cuts the reach is not measured", e.Known, StringComparison.Ordinal);

        // one game: the settled view holds both ends open for the matching scope, by the lab's rule
        var v = cal.ForScope(id, AnimStaticPick);
        Assert.True(new AccessBand(null, false, null, false) == v.Band, $"the side reach reads as {v.Band}");
        Assert.Equal($"The strict end 16 u of '{Q("player.pick-side-reach")}' is open for verdicts: it rests on 192 attempts in one game, every one passed, and the lab's rule asks for at least four attempts across at least two games, so it needs a second game.", v.StrictHeldOpen);
        Assert.EndsWith("no count of this lab's games holds attempts at that value alone, and the lab's rule asks for at least four attempts across at least two games.", v.GenerousHeldOpen);
        // a caller that states no scope, a static body, an unsampled layer or one missing condition reads it open with its reason
        string layerWhy(string stated) => $"The ends of '{Q("player.pick-side-reach")}' hold only on bodies of the collision layer SKYL_ANIMSTATIC, the one its trials measured; {stated}, so neither end is settled for it.";
        Assert.Equal(layerWhy("no layer was stated"), cal.ForVerdict(id).StrictHeldOpen);
        Assert.Equal(layerWhy("the layer SKYL_STATIC was not measured"), cal.ForScope(id, AnimStaticPick with { Layer = "SKYL_STATIC" }).StrictHeldOpen);
        Assert.Equal(layerWhy("the layer SKYL_CLUTTER was not measured"), cal.ForScope(id, AnimStaticPick with { Layer = "SKYL_CLUTTER" }).GenerousHeldOpen);
        var noWall = AnimStaticPick with { Holds = new HashSet<string>(StringComparer.Ordinal) { AccessScopeConditions.TargetInViewAtTrialDistance } };
        Assert.Equal($"The ends of '{Q("player.pick-side-reach")}' hold only under the condition of its trials 'stretch between the aim line and the body unobstructed'; that was not stated for this use, so neither end is settled for it.",
                     cal.ForScope(id, noWall).StrictHeldOpen);
        Assert.Null(cal.StrictEnd(id));
        Assert.Null(cal.GenerousEnd(id));
        // a condition the reader does not know is refused: a detector could never state it
        Assert.Equal(Because("the behaviour 'player.pick-side-reach' states a condition of its trials that is not one of " + string.Join(", ", AccessScopeConditions.All.Order().Select(c => "'" + c + "'"))),
                     Refused(ShippedWith(id, o => o["appliesTo"]!["conditions"]!.AsArray().Add("lit"))));

        // once a second game's scans are in, the matching scope gets both ends and nothing else does
        var two = AccessCalibration.Parse(Encoding.UTF8.GetBytes(ShippedWith(id, o =>
        {
            foreach (var c in o["counts"]!.AsArray().Select(n => n!.AsObject()))
            {
                c["games"]!.AsArray().Add(new System.Text.Json.Nodes.JsonObject { ["game"] = "c2", ["trials"] = 4 });
                c["denominator"] = (int)c["denominator"]! + 4;
                if ((int)c["numerator"]! > 0) c["numerator"] = (int)c["numerator"]! + 4;
                if (c["at"] is System.Text.Json.Nodes.JsonArray atList && atList.Any(v => Math.Abs((double)v! - 17.3) < 1e-3)) c["at"] = new System.Text.Json.Nodes.JsonArray(17.3);
            }
        })), "two-games.json");
        var both = two.ForScope(id, AnimStaticPick);
        Assert.Equal(new AccessBand(17.3f, false, 16, true), both.Band);
        Assert.StartsWith("RDoor (NorDoorSm01.nif, closed)", both.StrictScope?.Target ?? "");
        Assert.True(new AccessBand(null, false, null, false) == two.ForVerdict(id).Band);
        Assert.True(new AccessBand(null, false, null, false) == two.ForScope(id, AnimStaticPick with { Layer = "SKYL_STATIC" }).Band);
    }

    [Fact]
    public void The_test_files_hold_the_side_reach_open()
    {
        foreach (var (name, cal) in EveryFile().Skip(1))
        {
            var e = cal.Entry(AccessBehaviours.PlayerPickSideReach);
            Assert.Equal(("open", "u"), (e.Status, e.Unit));
            Assert.True(OpenForVerdicts == cal.ForVerdict(AccessBehaviours.PlayerPickSideReach), name);
            Assert.True(new AccessBand(null, false, null, false) == cal.ForScope(AccessBehaviours.PlayerPickSideReach, AnimStaticPick).Band, name);
        }
        Assert.DoesNotContain(AccessBehaviours.PlayerPickSideReach, AccessBehaviours.PerSetup);
    }

    [Fact]
    public void The_running_jumps_run_up_is_an_open_row_that_withholds_a_use_reached_only_by_a_running_jump()
    {
        // in the test files; the shipped file holds the run-ups game c1 measured (plan 13.43 (1), the test below)
        foreach (var (name, cal) in EveryFile().Skip(1))
        {
            Assert.Contains(AccessBehaviours.PlayerJumpRunUp, cal.Entries.Keys);
            var e = cal.Entry(AccessBehaviours.PlayerJumpRunUp);
            // a shorter run-up favours access
            Assert.Equal(("open", AccessEntryType.Threshold, (AccessFavours?)AccessFavours.Lower, "u"), (e.Status, e.Type, e.Favours, e.Unit));
            Assert.Equal(new AccessBand(null, false, null, false), e.Band);
            Assert.True(OpenForVerdicts == cal.ForVerdict(AccessBehaviours.PlayerJumpRunUp), $"{name}: the run-up reads as {cal.ForVerdict(AccessBehaviours.PlayerJumpRunUp)} for verdicts");
            Assert.Null(cal.StrictEnd(AccessBehaviours.PlayerJumpRunUp));
            Assert.Null(cal.GenerousEnd(AccessBehaviours.PlayerJumpRunUp));
            Assert.False(cal.IsSettled(AccessBehaviours.PlayerJumpRunUp));
            Assert.Empty(e.Counts);
            Assert.Empty(e.Observations);
            Assert.Equal("a use the player reaches only by a running jump", e.Withholds);
            Assert.Equal("the player lab lane", e.Owner);
        }
        Assert.DoesNotContain(AccessBehaviours.PlayerJumpRunUp, AccessBehaviours.PerSetup);
    }

    // ---- game c1 (plan 13.41, 13.42) ----

    [Fact]
    public void A_model_row_reads_as_open_for_verdicts_and_its_value_only_through_the_scoped_accessor()
    {
        // plan 13.41 (3): the path-line model radius (22 u) is never two settled physical ends; the strict path-line test
        // alone reads it, through ModelValue
        string id = AccessBehaviours.NpcPathLineModelRadius;
        foreach (var (name, cal) in EveryFile())
        {
            var e = cal.Entry(id);
            Assert.Equal(("model", "strict path-line test"), (e.Status, e.Scope));
            var v = cal.ForVerdict(id);
            Assert.True(new AccessBand(null, false, null, false) == v.Band, $"{name}: the model row reads as {v.Band} for verdicts");
            Assert.Null(cal.StrictEnd(id));
            Assert.Null(cal.GenerousEnd(id));
            string why = $"'{Q("npc.path-line-model-radius")}' is a model value that only the rule 'strict path-line test' may use, so it gives no settled end.";
            Assert.Equal((why, why), (v.GenerousHeldOpen, v.StrictHeldOpen));
            // the scoped accessor is unchanged: the row's own one value, for its own rule only
            Assert.Equal(e.Band.Strict, e.Band.Generous);
            Assert.Equal(e.Band.Strict, cal.ModelValue(id, "strict path-line test"));
            Assert.NotNull(cal.ModelValue(id, "strict path-line test"));
            Assert.Null(cal.ModelValue(id, "exclusion width"));
            Assert.False(cal.IsSettled(id));
        }
        // a model row read in any test file the same way: none of them gives a model value as an end
        foreach (var (name, cal) in EveryFile())
            foreach (var m in cal.Entries.Values.Where(x => x.Status == "model"))
                Assert.True(cal.ForVerdict(m.Id).Band == new AccessBand(null, false, null, false), $"{name}: the model row '{m.Id}' gives an end for verdicts");
    }

    /// <summary>The short ends of impl/Scal/SHORT-ENDS.md that game c1 completes (plan 13.42 (1)), each with the class of the
    /// count it rests on in the shipped file. The running jump's generous 120 u is the sixteenth, kept open (13.42 (2)) until c2s and c2 settled it (13.57).</summary>
    static readonly (string Id, string Side, string Class)[] ShortEndsOfC1 =
    [
        (AccessBehaviours.PlayerStepUp, "strict", "closed box K024x, nominal 24 u, stood 27.3 u up (b4 6, c1 4, c2 4; standing start 64 u from the face and 464 u run-up)"),
        (AccessBehaviours.PlayerBodyHeight, "strict", "ceiling 144 u, standing (b1a 1, b2 2, c1 6, c2 2)"),
        (AccessBehaviours.PlayerSlopeMeshStand, "strict", "tile ramp 46 degrees, placed (b2 2, b4 1, c1 2, c2 2)"),
        (AccessBehaviours.PlayerJumpStandingHeight, "strict", "onto a 64 u tile ledge from 96 u and 128 u back (b6b 6, c1 4, c2 2)"),
        (AccessBehaviours.PlayerJumpRunningHeight, "strict", "closed box K096x, surface 99.3 u (b6b 3, c1 2, c2 2)"),
        (AccessBehaviours.PlayerJumpGap, "strict", "gap 320 u (b3 1, b4 2, c1 2, c2 2)"),
        (AccessBehaviours.PlayerJumpCeiling, "strict", "ceiling 224 u, running (b3 1, b4 2, c1 2, c2 2)"),
        (AccessBehaviours.PlayerPickLength, "strict", "chair, first person sneaking: prompt at 173.7 u eye to collision, fine passes (b5 4), the same ray repeated (c1 2, c2 2)"),
        (AccessBehaviours.PlayerSlopeMeshStand, "generous", "tile ramp 47 degrees, placed (b2 2, b4 1, c1 2, c2 2)"),
        (AccessBehaviours.PlayerJumpGap, "generous", "gap 384 u (b4 2, c1 2, c2 2; one b3 attempt unscored)"),
        (AccessBehaviours.PlayerGapWithoutJump, "generous", "sprint, no jump, gap 160 u (b3 1, c1 5, c2 2)"),
        (AccessBehaviours.PlayerJumpCeiling, "generous", "ceiling 192 u, running (b3 1, b4 2, c1 2, c2 2)"),
        (AccessBehaviours.PlayerPickLength, "generous", "chair, first person standing: no prompt at 182.5 u, fine passes (b5 4), the same ray repeated (c1 2, c2 2)"),
        (AccessBehaviours.PlayerAimLineSlit, "generous", "closed panels, 0 u, vertical and horizontal (b5 8, c1 16, c2 16)"),
    ];

    [Fact]
    public void Game_c1_settles_fifteen_short_ends_by_the_lab_rule_each_with_the_scope_of_its_trials()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        foreach (var (id, side, cls) in ShortEndsOfC1)
        {
            var e = cal.Entry(id);
            var k = e.Counts.Single(c => c.Class == cls);
            bool strict = side == "strict";
            float end = (strict ? e.Band.Strict : e.Band.Generous)!.Value;
            // worked out from the count itself: c1 is among its games, it holds at least four attempts over at least two
            // distinct games, every one passed (strict) or failed (generous), and every value is the end's own
            int attempts = k.Games.Sum(g => g.Trials);
            int games = k.Games.Select(g => g.Game).Distinct().Count();
            Assert.Contains(k.Games, g => g.Game == "c1");
            Assert.True(attempts >= 4 && games >= 2, $"'{id}' {side} {end}: {attempts} attempts in {games} games");
            Assert.Equal(attempts, k.Denominator);
            Assert.Equal(strict ? k.Denominator : 0, k.Numerator);
            Assert.True(k.Scored);
            Assert.All(k.At, v => Assert.True(MathF.Abs(v - end) < 1f, $"'{id}': the count '{cls}' holds {v}, not only {end}"));
            // so the settled view gives the end, with no reason, and the scope of the trials that settled it
            var v = AtTrialScope(cal, id);
            Assert.Equal(end, strict ? v.Band.Strict : v.Band.Generous);
            Assert.Null(strict ? v.StrictHeldOpen : v.GenerousHeldOpen);
            var scope = strict ? v.StrictScope : v.GenerousScope;
            Assert.True(scope is not null && scope == k.Scope && scope.Technique.Length > 0, $"'{id}' {side}: the settled end carries no scope");
        }
        // each jump's scope, as measured (lab/RESULTS-c1.md, "Run-ups": start to edge and take-off to edge of every trial)
        var running = Settled(cal, AccessBehaviours.PlayerJumpRunningHeight).StrictScope!;
        Assert.Equal(("running jump", new AccessSpan(464, 464), new AccessSpan(201.7f, 213.6f)), (running.Technique, running.Start, running.TakeOff));
        var gap = Settled(cal, AccessBehaviours.PlayerJumpGap);
        Assert.Equal((new AccessSpan(700, 700), new AccessSpan(32.8f, 38.5f)), (gap.StrictScope!.Start, gap.StrictScope.TakeOff));
        Assert.Equal(new AccessSpan(31.3f, 37.9f), gap.GenerousScope!.TakeOff);
        var ceiling = cal.ForScope(AccessBehaviours.PlayerJumpCeiling, OnLedge64);
        Assert.Equal((new AccessSpan(142.0f, 149.4f), new AccessSpan(139.5f, 148.8f)), (ceiling.StrictScope!.TakeOff, ceiling.GenerousScope!.TakeOff));
        Assert.Equal(new AccessSpan(64, 464), Settled(cal, AccessBehaviours.PlayerStepUp).StrictScope!.Start);
        Assert.Null(Settled(cal, AccessBehaviours.PlayerStepUp).StrictScope!.TakeOff);
        // the slit's 3 u short end met the rule too (24 of 24 over b5 and c1, 40 of 40 with c2); plan 13.42 (3) then moves the strict end to 1 u
        var three = cal.Entry(AccessBehaviours.PlayerAimLineSlit).Counts.Single(c => c.Class == "slit 3 u, vertical and horizontal (b5 8, c1 16, c2 16)");
        Assert.Equal((40, 40, 3), (three.Numerator, three.Denominator, three.Games.Select(g => g.Game).Distinct().Count()));
    }

    [Fact]
    public void A_settled_end_whose_count_does_not_state_its_technique_is_refused()
    {
        string bare = ShippedWith(AccessBehaviours.PlayerBodyRadius, o =>
        {
            foreach (var c in o["counts"]!.AsArray().Select(n => n!.AsObject()).Where(c => (string?)c["class"] == "corridor 48 u, tile walls (b1a 1, b2 3)"))
            {
                c.Remove("technique"); c.Remove("pace"); // the pace re-read after the games (plan 13.95 B) is a pace of a technique
            }
        });
        Assert.Equal(Because("the count 'corridor 48 u, tile walls (b1a 1, b2 3)' of 'player.body-radius' settles its strict end and does not state the technique its trials used"), Refused(bare));
        // distances without a technique, or not a low and a high, are refused too
        string noTech = ShippedWith(AccessBehaviours.PlayerJumpGap, o =>
            o["counts"]!.AsArray().Select(n => n!.AsObject()).Single(c => (string?)c["class"] == "gap 96 u")["takeOff"] = new System.Text.Json.Nodes.JsonArray(30, 40));
        Assert.Equal(Because("the count 'gap 96 u' of 'player.jump.gap' gives distances without the technique its trials used"), Refused(noTech));
        string reversed = ShippedWith(AccessBehaviours.PlayerJumpGap, o =>
            o["counts"]!.AsArray().Select(n => n!.AsObject()).Single(c => (string?)c["class"] == "gap 320 u (b3 1, b4 2, c1 2, c2 2)")["takeOff"] = new System.Text.Json.Nodes.JsonArray(40, 30));
        Assert.Equal(Because("the count 'gap 320 u (b3 1, b4 2, c1 2, c2 2)' of 'player.jump.gap' gives its takeOff distance as something other than a low and a high number of u, low first and neither negative"), Refused(reversed));
    }

    [Fact]
    public void The_standing_jumps_c1_ladder_is_kept_and_reached_112_u()
    {
        // plan 13.42 (2): from 96 or 128 u before the face every rung of c1's ladder up to 112 u was landed at least once
        var e = AccessCalibration.ReadFile(ShippedPath).Entry(AccessBehaviours.PlayerJumpStandingHeight);
        Assert.Null(e.Band.Generous);   // 120 u stays open (plan 13.140 B3)
        var ladder = e.Counts.Where(c => c.Games.Any(g => g.Game == "c1") && c.At.Count == 1 && c.At[0] > 64).ToList();
        Assert.Equal([68f, 72, 76, 80, 88, 96, 104, 112], ladder.Select(c => c.At[0]));
        Assert.All(ladder, c => Assert.True(c.Numerator > 0, $"'{c.Class}' has no landing"));
        Assert.All(ladder, c => Assert.Equal((new AccessSpan(96, 128), (AccessSpan?)null), (c.Scope!.Start, c.Scope.TakeOff)));
        var top = ladder.Single(c => c.At[0] == 112);
        Assert.Equal((8, 8), (top.Numerator, top.Denominator));   // c1 4, with games c3 and c3c 2 each (turn 11)
        Assert.Contains("no failing height was found up to 112 u", e.Known, StringComparison.Ordinal);
    }

    [Fact]
    public void The_aim_line_slits_strict_end_is_one_u_scoped_to_the_view_and_target_of_its_looks()
    {
        // plan 13.42 (3), 13.43 (3): 16 of 16 looks through 1 u over c1s and c1; the closed panels stopped 40 of 40 (b5, c1, c2)
        var cal = AccessCalibration.ReadFile(ShippedPath);
        var e = cal.Entry(AccessBehaviours.PlayerAimLineSlit);
        var one = e.Counts.Single(c => c.At.SequenceEqual([1f]));
        var closed = e.Counts.Single(c => c.At.SequenceEqual([0f]));
        Assert.Equal((16, 16), (one.Numerator, one.Denominator));
        Assert.Equal(["c1s", "c1"], one.Games.Select(g => g.Game));
        Assert.Equal((0, 40, 3), (closed.Numerator, closed.Denominator, closed.Games.Select(g => g.Game).Distinct().Count()));
        Assert.Equal(new AccessBand(0, false, 1, true), e.Band);
        var v = cal.ForVerdict(AccessBehaviours.PlayerAimLineSlit);
        Assert.Equal(new AccessBand(0, false, 1, true), v.Band);
        Assert.True(v.StrictScope is not null, "the slit's settled strict end carries no scope");
        Assert.Equal("first person standing, four looks per read", v.StrictScope.Technique);
        Assert.Contains("SV01 and SH01", v.StrictScope.Target, StringComparison.Ordinal);
        Assert.Contains("SV03 and SH03", v.StrictScope.Target, StringComparison.Ordinal);
        Assert.Contains("under 1 u is not measured", e.Known, StringComparison.Ordinal);
    }

    [Fact]
    public void Game_c1s_other_readings_are_entered_where_a_row_exists_and_the_rule_decides()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        // the walking ceiling (RESULTS-c1.md, "Head room"): 140 u refused 0 of 11 over b2, b4 and c1; 142 u mixed; 148 u 4 of 4
        var height = cal.Entry(AccessBehaviours.PlayerBodyHeight).Counts;
        var h140 = height.Single(c => c.Class == "ceiling 140 u, standing (b2 2, b4 3, c1 6)");
        Assert.Equal((0, 11), (h140.Numerator, h140.Denominator));
        // with games c3 and c3c (turn 11): 142 u 5 of 6 over all games, 148 u 8 of 8
        Assert.Equal((5, 6), height.Where(c => c.At.SequenceEqual([142f])).Select(c => (c.Numerator, c.Denominator)).Single());
        Assert.Equal((8, 8), height.Where(c => c.At.SequenceEqual([148f])).Select(c => (c.Numerator, c.Denominator)).Single());
        Assert.Equal(new AccessBand(140, false, 144, true), cal.ForVerdict(AccessBehaviours.PlayerBodyHeight).Band);
        // the gap crossed sprinting with no jump: 3 of 3 at 136 and 144 u in c1 alone stay counts; 128 u 4 of 4 over b3 and
        // c1 settles the strict end (plan 13.52 (1), the test below), and 152 u, 3 of 3 in c1 alone, is an observation
        var gap = cal.Entry(AccessBehaviours.PlayerGapWithoutJump);
        Assert.Empty(gap.Counts.Where(c => c.At.Contains(152f)));
        Assert.Equal((3, 3, 1), (gap.Counts.Single(c => c.At.SequenceEqual([144f])).Numerator, gap.Counts.Single(c => c.At.SequenceEqual([144f])).Denominator,
                                  gap.Counts.Single(c => c.At.SequenceEqual([144f])).Games.Count));
        var v = Settled(cal, AccessBehaviours.PlayerGapWithoutJump);
        Assert.Equal(((float?)128f, (string?)null), (v.Band.Strict, v.StrictHeldOpen));
        Assert.Equal(160f, v.Band.Generous);
        // the mixed box rungs (plan 13.42 (7)) stand for no value and move no end of the step
        var step = cal.Entry(AccessBehaviours.PlayerStepUp);
        Assert.Contains(step.Counts, c => c.Class.StartsWith("closed box K036m (mesh)", StringComparison.Ordinal) && c.Numerator == 2 && c.Denominator == 8 && c.At.Count == 0);
        Assert.Contains(step.Counts, c => c.Class.StartsWith("closed box K040m (mesh)", StringComparison.Ordinal) && c.Numerator == 4 && c.Denominator == 6 && c.At.Count == 0);
        Assert.Equal(new AccessBand(null, false, 27, true), cal.ForScope(AccessBehaviours.PlayerStepUp, ClosedStep).Band);
        // the falls by difficulty multiplier (plan 13.42 (5)): kept as counts of another condition; no end moves
        var drop = cal.Entry(AccessBehaviours.PlayerDropNoDamage);
        Assert.Equal(4, drop.Counts.Count(c => c.Games.Any(g => g.Game == "c1") && c.At.Count == 0));
        Assert.Contains("no machine field reads the multiplier", drop.Known, StringComparison.Ordinal);
        Assert.Equal(new AccessBand(640, false, 560, true), Settled(cal, AccessBehaviours.PlayerDropNoDamage).Band);
    }

    // ---- turn 8 (plan 13.52, 13.48, 13.49, 13.45, 13.47) ----

    [Fact]
    public void The_sprint_gaps_strict_end_is_128_u_settled_with_its_start_and_152_u_is_an_observation()
    {
        // plan 13.52 (1): 128 u crossed 4 of 4 sprinting with no jump (b3 1, c1 3), every sprint started 700 u before the
        // edge (the move records' start points in lab/runs/b3 and lab/runs/c1, log.jsonl); 152 u crossed 3 of 3 in c1 alone
        var cal = AccessCalibration.ReadFile(ShippedPath);
        var e = cal.Entry(AccessBehaviours.PlayerGapWithoutJump);
        Assert.Equal(new AccessBand(160, false, 128, true), e.Band);
        var at128 = e.Counts.Single(c => c.At.SequenceEqual([128f]));
        Assert.Equal((4, 4), (at128.Numerator, at128.Denominator));
        Assert.Equal([("b3", 1), ("c1", 3)], at128.Games.Select(g => (g.Game, g.Trials)));
        var v = Settled(cal, AccessBehaviours.PlayerGapWithoutJump);
        Assert.Equal(((float?)128f, (string?)null), (v.Band.Strict, v.StrictHeldOpen));
        Assert.True(v.StrictScope is not null, "the sprint gap's settled strict end carries no scope");
        Assert.Equal(("sprinted across with no jump", new AccessSpan(700, 700)), (v.StrictScope.Technique, v.StrictScope.Start));
        Assert.Null(v.StrictScope.TakeOff);
        // 152 u is an observation until its second game, never a count and never an end
        Assert.Empty(e.Counts.Where(c => c.At.Contains(152f)));
        var o = e.Observations.Single(x => x.Low == 152f);
        Assert.Equal((152f, 3, 3, true), (o.High, o.Numerator, o.Denominator, o.Scored));
        Assert.Contains("c1", o.Context, StringComparison.Ordinal);
        // the row speaks for a sprint with its run-up and does not clear a seam for a walking player (plan 13.50 (1))
        Assert.Contains("does not clear a seam for a walking player", e.Known, StringComparison.Ordinal);
    }

    // ---- turn 9: games c2s and c2 (plan 13.57, 13.59) and game H3overheadN (plan 13.53) ----

    [Fact]
    public void The_running_jump_has_a_second_strict_entry_at_112_u_with_the_take_off_near_the_face()
    {
        // plan 13.57: from the same 464 u start, taking off 92.7 to 126.8 u before the face (RESULTS-c2add.md, P6nL112), the
        // running jump landed on the 112 u tile ledge 4 of 4 over c2s and c2; the 99 u entry with its far take-off stays
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.PlayerJumpRunningHeight;
        var e = cal.Entry(id);
        var near = Assert.Single(e.Counts.Where(c => c.At.SequenceEqual([112f]) && c.Scope?.TakeOff is { High: < 150 }));
        Assert.Equal((4, 4), (near.Numerator, near.Denominator));
        Assert.Equal([("c2s", 2), ("c2", 2)], near.Games.Select(g => (g.Game, g.Trials)));
        var v = Settled(cal, id);
        var more = Assert.Single(v.MoreStrict);
        Assert.Equal(new AccessScopedEnd(112f, true, near.Scope, null), more);
        Assert.Equal((new AccessSpan(464, 464), new AccessSpan(92.7f, 126.8f)), (more.Scope!.Start, more.Scope.TakeOff));
        // both strict entries, each with its own take-off band: neither replaces the other
        Assert.Equal([(99f, new AccessSpan(201.7f, 213.6f)), (112f, new AccessSpan(92.7f, 126.8f))],
                     v.StrictEntries.Select(x => (x.Value!.Value, x.Scope!.TakeOff!)));
        Assert.Equal(99f, Settled(cal, id).Band.Strict);
        // the far take-off's own 112 u count is mixed (1 of 3) and stays a count
        Assert.Single(e.Counts.Where(c => c.At.SequenceEqual([112f]) && c.Numerator == 1 && c.Denominator == 3));
        // the measured view keeps it too
        Assert.Equal([112f], e.MoreStrict.Select(m => m.Value!.Value));
    }

    [Fact]
    public void Another_strict_end_follows_the_lab_rule_on_its_own_count_and_is_refused_without_one()
    {
        string id = AccessBehaviours.PlayerJumpRunningHeight;
        static System.Text.Json.Nodes.JsonObject More(float v) => new() { ["strict"] = v, ["strictInclusive"] = true };
        // the shipped file holds the count this test thins out
        Assert.Single(AccessCalibration.ReadFile(ShippedPath).Entry(id).Counts.Where(c => c.Class.StartsWith("tile ledge 112 u, take-off near", StringComparison.Ordinal)));
        // one game's two attempts at 112 u: held open with the rule's reason, and the row's own strict end still given
        var oneGame = AccessCalibration.Parse(Encoding.UTF8.GetBytes(ShippedWith(id, o =>
        {
            o["moreStrict"] = new System.Text.Json.Nodes.JsonArray(More(112));
            foreach (var c in o["counts"]!.AsArray().Select(n => n!.AsObject()).Where(c => ((string?)c["class"])!.StartsWith("tile ledge 112 u, take-off near", StringComparison.Ordinal)))
            { c["numerator"] = 2; c["denominator"] = 2; c["games"]!.AsArray().RemoveAt(1); }
        })), "one-game.json");
        var held = Assert.Single(Settled(oneGame, id).MoreStrict);
        Assert.Equal(new AccessScopedEnd(null, false, null,
            $"The strict end 112 u of '{Q("player.jump.running-height")}' is open for verdicts: it rests on 2 attempts in one game, every one passed, and the lab's rule asks for at least four attempts across at least two games, so it needs two more attempts and a second game."), held);
        Assert.Equal([99f], Settled(oneGame, id).StrictEntries.Select(x => x.Value!.Value));
        // no count at the value, the row's own value repeated, or past the generous end: refused
        Assert.Equal(Because("the strict end 108 of 'player.jump.running-height' rests on no scored count at that value in which every one of at least two trials did what its quantity names"),
                     Refused(ShippedWith(id, o => o["moreStrict"] = new System.Text.Json.Nodes.JsonArray(More(108)))));
        Assert.Equal(Because("the other strict end 99 of 'player.jump.running-height' repeats a strict end the row already states"),
                     Refused(ShippedWith(id, o => o["moreStrict"] = new System.Text.Json.Nodes.JsonArray(More(99)))));
        Assert.Equal(Because("the ends of 'player.jump.running-height' are reversed: its generous end must be at least its strict ends"),
                     Refused(ShippedWith(id, o => { o["generous"] = 120; o["moreStrict"] = new System.Text.Json.Nodes.JsonArray(More(130)); })));
        Assert.Equal(Because("the other strict end 30 of 'player.jump.run-up' stands beside no strict end of the row's own"),
                     Refused(ShippedWith(AccessBehaviours.PlayerJumpRunUp, o => { o["strict"] = null; o["strictInclusive"] = false; o["moreStrict"] = new System.Text.Json.Nodes.JsonArray(More(30)); })));
        // a row with no other strict end reads exactly as before
        Assert.Empty(Settled(AccessCalibration.ReadFile(ShippedPath), AccessBehaviours.PlayerJumpGap).MoreStrict);
    }
    [Fact]
    public void A_120_u_ledge_stays_open_for_the_running_and_the_standing_jump_though_every_measured_jump_failed()
    {
        // plan 13.140 B3 (over 13.57): no technique reached 120 u, and the take-offs near 60, 150 and 180 u were not tried
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string run = AccessBehaviours.PlayerJumpRunningHeight, stand = AccessBehaviours.PlayerJumpStandingHeight;
        var rv = Settled(cal, run);
        Assert.Null(rv.Band.Generous);
        Assert.Contains("take-offs near 60, 150 and 180 u were not tried, so whether the player can get up there is open", cal.ForScope(run, new AccessScopeClaim(Pace: AccessPace.Run)).GenerousHeldOpen, StringComparison.Ordinal);
        Assert.Contains("other starts were not tried, so whether the player can get up there is open", cal.ForScope(stand, new AccessScopeClaim(Pace: AccessPace.Standing)).GenerousHeldOpen, StringComparison.Ordinal);
        // the 122 u figure is a note and no end
        foreach (var id in new[] { run, stand })
        {
            Assert.Contains("Planning estimate, not an end", cal.Entry(id).Known, StringComparison.Ordinal);
            Assert.DoesNotContain(cal.Entry(id).Counts, c => c.At.Contains(122f));
        }
        Assert.Equal(("open", 0), (cal.Entry(AccessBehaviours.PlayerJumpHighLedgeTakeOffs).Status, cal.Entry(AccessBehaviours.PlayerJumpHighLedgeTakeOffs).Counts.Count));
        var e = cal.Entry(run);
        var far = Assert.Single(e.Counts.Where(c => c.At.SequenceEqual([120f]) && c.Scope?.TakeOff is { Low: > 200 }));
        Assert.Equal((0, 6), (far.Numerator, far.Denominator));
        Assert.Equal(["b4", "c1", "c2"], far.Games.Select(g => g.Game));
        Assert.Null(rv.GenerousScope);
        foreach (var h in new[] { 120f, 128, 136, 144 })
        {
            var near = Assert.Single(e.Counts.Where(c => c.At.SequenceEqual([h]) && c.Scope?.TakeOff is { High: < 150 }));
            Assert.Equal((0, 4, "c2s,c2"), (near.Numerator, near.Denominator, string.Join(",", near.Games.Select(g => g.Game))));
        }
        // no end of the shipped file is kept open against its counts any more
        Assert.Empty(cal.Entries.Values.Where(x => x.Verdict.GenerousHeldOpen?.Contains("is open for verdicts. ") == true
                                                   || x.Verdict.StrictHeldOpen?.Contains("is open for verdicts. ") == true).Select(x => x.Id));
        // the standing jump's own generous end, on its own counts from the placed starts
        var sv = Settled(cal, stand);
        Assert.Equal(new AccessBand(null, false, 64, true), sv.Band);
        var s = cal.Entry(stand);
        foreach (var h in new[] { 120f, 128, 136, 144 })
        {
            var k = Assert.Single(s.Counts.Where(c => c.At.SequenceEqual([h])));
            Assert.Equal((0, 4, "c2s,c2"), (k.Numerator, k.Denominator, string.Join(",", k.Games.Select(g => g.Game))));
            Assert.Equal(new AccessSpan(96, 128), k.Scope?.Start);
        }
        Assert.Null(sv.GenerousScope);
    }

    [Fact]
    public void An_end_kept_open_against_its_counts_needs_its_sentence()
    {
        // the reader keeps its kept-open field (plan 13.42 (2)); no shipped row uses it now
        string id = AccessBehaviours.PlayerJumpGap;
        var kept = AccessCalibration.Parse(Encoding.UTF8.GetBytes(ShippedWith(id, o => o["generousKeptOpen"] = "One technique was tried.")), "kept.json");
        Assert.Null(kept.GenerousEnd(id));
        Assert.Equal($"The generous end 384 u of '{Q("player.jump.gap")}' is open for verdicts. One technique was tried.", Settled(kept, id).GenerousHeldOpen);
        Assert.Equal(Because("the behaviour 'player.jump.gap' keeps its generous end open without one plain sentence that says why"),
                     Refused(ShippedWith(id, o => o["generousKeptOpen"] = " ")));
        Assert.Equal(Because("the behaviour 'player.jump.gap-run-up' keeps its generous end open but states no generous end"),
                     Refused(ShippedWith(AccessBehaviours.PlayerJumpGapRunUp, o => o["generousKeptOpen"] = "No failing run-up was found.")));
    }
    [Fact]
    public void Standing_jumps_from_a_placed_96_u_refused_at_88_and_96_u_are_observations_that_move_no_end()
    {
        // plan 13.57: from a placed 96 u, 88 and 96 u refused 0 of 5 over c1, c2s and c2; 76 u mixed (1 of 5)
        var cal = AccessCalibration.ReadFile(ShippedPath);
        var e = cal.Entry(AccessBehaviours.PlayerJumpStandingHeight);
        foreach (var (h, n) in new[] { (76f, 1), (88f, 0), (96f, 0) })
        {
            var o = Assert.Single(e.Observations.Where(x => x.Low == h && x.Context.Contains("placed start 96 u before", StringComparison.Ordinal)));
            Assert.Equal((h, n, 5, true), (o.High, o.Numerator, o.Denominator, o.Scored));
        }
        // the counts at 88 and 96 u stay c1's (one landing from 128 u, one miss from 96 u), and the strict end does not move
        foreach (var h in new[] { 88f, 96f })
            Assert.Equal((1, 2, "c1"), e.Counts.Where(c => c.At.SequenceEqual([h])).Select(c => (c.Numerator, c.Denominator, string.Join(",", c.Games.Select(g => g.Game)))).Single());
        Assert.Equal(64f, Settled(cal, AccessBehaviours.PlayerJumpStandingHeight).Band.Strict);
    }
    [Fact]
    public void The_standing_rows_scope_names_the_placed_start_and_exposes_no_take_off()
    {
        // plan 13.57 (3) as corrected by 13.59: placement stays placement; nothing in a standing row is a take-off
        var cal = AccessCalibration.ReadFile(ShippedPath);
        var e = cal.Entry(AccessBehaviours.PlayerJumpStandingHeight);
        var withTechnique = e.Counts.Where(c => c.Scope is not null && !c.Class.StartsWith("another condition", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(withTechnique);
        Assert.Empty(withTechnique.Where(c => c.Scope!.TakeOff is not null).Select(c => c.Class));
        Assert.All(withTechnique, c => Assert.Equal(new AccessSpan(96, 128), c.Scope!.Start));
        // no standing jump of any row exposes a take-off value, in the measured or the settled view
        foreach (var x in cal.Entries.Values)
        {
            Assert.Empty(x.Counts.Where(c => c.Scope?.Technique.StartsWith("standing jump", StringComparison.Ordinal) == true && c.Scope.TakeOff is not null).Select(c => x.Id + ": " + c.Class));
            foreach (var sc in new[] { x.Verdict.StrictScope, x.Verdict.GenerousScope })
                Assert.False(sc?.Technique.StartsWith("standing jump", StringComparison.Ordinal) == true && sc.TakeOff is not null, $"'{x.Id}' gives a standing jump a take-off");
        }
        var v = Settled(cal, AccessBehaviours.PlayerJumpStandingHeight);
        Assert.Equal((new AccessSpan(96, 128), (AccessSpan?)null), (v.StrictScope?.Start, v.StrictScope?.TakeOff));
        Assert.Contains("displacement at the first airborne reading 56.5 to 75.9 u forward of the placed spot (58 of 58 standing jumps before c2's race block); the take-off was not recorded", e.Known, StringComparison.Ordinal);
        Assert.DoesNotContain("on the ground", e.Known, StringComparison.Ordinal);
        Assert.DoesNotContain("Taking off 96 to 128 u", e.Known, StringComparison.Ordinal);
    }
    [Fact]
    public void Each_running_jump_familys_run_up_is_the_longest_at_its_shortest_settled_start_and_the_112_u_ledge_keeps_its_own()
    {
        // the brief of turn 9 (plan 13.57): run-up = start less take-off; the value is the longest run-up among the landings at
        // the shortest start settled (4 of 4 over c2s and c2); figures from RESULTS-c2s-add.md and RESULTS-c2add.md
        var cal = AccessCalibration.ReadFile(ShippedPath);
        const string box = "closed box K096x, surface 99.3 u", gap = "gap G320, 320 u", ledge = "tile ledge 112 u";
        foreach (var (id, target, starts, end, shortStart, runUps, takeOff) in new[]
        {
            (AccessBehaviours.PlayerJumpRunUp, box, new[] { 464f, 374, 294 }, 87.0f, 294f, new[] { 85.7f, 87.0f, 80.3f, 81.6f }, new AccessSpan(207.0f, 213.7f)),
            (AccessBehaviours.PlayerJumpGapRunUp, gap, new[] { 700f, 370, 200 }, 172.3f, 200f, new[] { 171.8f, 164.9f, 172.3f, 165.9f }, new AccessSpan(27.7f, 35.1f)),
        })
        {
            var v = Settled(cal, id);
            Assert.Equal(new AccessBand(null, false, end, true), v.Band);
            Assert.Equal(((string?)"running jump from rest", (string?)target, (AccessSpan?)new AccessSpan(shortStart, shortStart), (AccessSpan?)takeOff),
                         (v.StrictScope?.Technique, v.StrictScope?.Target, v.StrictScope?.Start, v.StrictScope?.TakeOff));
            var e = cal.Entry(id);
            var mine = e.Counts.Where(c => c.Scope?.Target == target).ToList();
            Assert.Equal(starts, mine.Select(c => c.Scope!.Start!.Low));
            // each count stands at the longest run-up of its landings, all from its one start
            var shortest = Assert.Single(mine.Where(c => c.Scope!.Start!.Low == shortStart));
            Assert.Equal([end], shortest.At);
            Assert.Equal((4, 4, "c2s,c2"), (shortest.Numerator, shortest.Denominator, string.Join(",", shortest.Games.Select(g => g.Game).Distinct())));
            var landings = e.Observations.Where(o => o.Context.Contains($"start {shortStart} u before", StringComparison.Ordinal)).ToList();
            Assert.Equal(runUps, landings.Select(o => o.Low));
            Assert.Equal(end, runUps.Max());
            Assert.Contains($"the longest {end:0.0} u", string.Join(" ", e.Evidence), StringComparison.Ordinal);
            Assert.Contains("a matching speed alone, never passes a different take-off", e.Known, StringComparison.Ordinal);
        }
        // the 112 u ledge's own run-up, with the take-off near the face: 337.2 to 371.3 u from 464 u
        var more = Assert.Single(Settled(cal, AccessBehaviours.PlayerJumpRunUp).MoreStrict);
        Assert.Equal(((float?)371.3f, (string?)ledge, (AccessSpan?) new AccessSpan(464, 464), new AccessSpan(92.7f, 126.8f)), (more.Value, more.Scope?.Target, more.Scope?.Start, more.Scope?.TakeOff));
        Assert.Empty(Settled(cal, AccessBehaviours.PlayerJumpGapRunUp).MoreStrict);
        // the test files keep both rows open
        foreach (var (name, cal2) in EveryFile().Skip(1))
            foreach (var id in new[] { AccessBehaviours.PlayerJumpRunUp, AccessBehaviours.PlayerJumpGapRunUp })
                Assert.True(OpenForVerdicts == cal2.ForVerdict(id), $"{name}: '{id}' reads as {cal2.ForVerdict(id)}");
    }
    [Fact]
    public void The_drop_rows_multipliers_from_c2s_and_c2_are_evidence_text_and_no_field()
    {
        // plan 13.52 (3), 13.57 (4): the loss at 800 u is the Adept figure at 1.5 and 2.0, three quarters at 0.75, a quarter at 0.25
        var cal = AccessCalibration.ReadFile(ShippedPath);
        var e = cal.Entry(AccessBehaviours.PlayerDropNoDamage);
        foreach (var s in new[] { "at 2.0 the Adept figure", "at 1.5 the Adept figure", "at 0.75 three quarters of it", "at 0.25 a quarter", "no machine field reads the multiplier" })
            Assert.Contains(s, e.Known, StringComparison.Ordinal);
        Assert.DoesNotContain("Not measured: 0.75", e.Known, StringComparison.Ordinal);
        Assert.Empty(e.Counts.Where(c => c.Games.Any(g => g.Game is "c2s" or "c2")));
        Assert.Equal(new AccessBand(640, false, 560, true), Settled(cal, AccessBehaviours.PlayerDropNoDamage).Band);
    }
    [Fact]
    public void Game_c2s_attempts_after_its_race_block_are_marked_observations_and_change_no_count()
    {
        // plan 13.57 (1), (2): the 46 attempts after the race block count neither for nor against any value
        var cal = AccessCalibration.ReadFile(ShippedPath);
        var stand = cal.Entry(AccessBehaviours.PlayerJumpStandingHeight);
        var height = cal.Entry(AccessBehaviours.PlayerBodyHeight);
        static bool Marked(AccessObservation o) => o.Context.StartsWith("changed player state: game c2, after its race block", StringComparison.Ordinal);
        Assert.Equal([112f, 64, 68, 72, 76, 80, 88, 96, 104], stand.Observations.Where(Marked).Select(o => o.Low));
        Assert.Equal([(142f, 1, 2), (148f, 2, 2)], height.Observations.Where(Marked).Select(o => (o.Low, o.Numerator, o.Denominator)));
        Assert.Equal(14, cal.Entries.Values.SelectMany(x => x.Observations).Where(Marked).Sum(o => o.Denominator));
        Assert.All(stand.Observations.Where(Marked), o => Assert.Contains("0.1 to 3.2 u forward of the placed spot", o.Context, StringComparison.Ordinal));
        // and they change no count: 112 u standing and the 142 and 148 u ceilings stay c1's, and no count of either row names c2
        // c2's set-apart attempts joined neither count; games c3 and c3c did (turn 11)
        Assert.Equal((8, 8, "c1,c3,c3c"), stand.Counts.Where(c => c.At.SequenceEqual([112f])).Select(c => (c.Numerator, c.Denominator, string.Join(",", c.Games.Select(g => g.Game)))).Single());
        Assert.Equal((8, 8, "c1,c3,c3c"), height.Counts.Where(c => c.At.SequenceEqual([148f])).Select(c => (c.Numerator, c.Denominator, string.Join(",", c.Games.Select(g => g.Game)))).Single());
        Assert.Equal((5, 6, "c1,c3,c3c"), height.Counts.Where(c => c.At.SequenceEqual([142f])).Select(c => (c.Numerator, c.Denominator, string.Join(",", c.Games.Select(g => g.Game)))).Single());
        // (the 64 u standing count and the 144 u ceiling hold c2's attempts from before its race block: ruling (4), turn 10)
        Assert.Empty(stand.Counts.Where(c => c.Games.Any(g => g.Game == "c2") && c.At.Any(v => v <= 112) && !c.At.SequenceEqual([64f])).Select(c => c.Class));
        Assert.Empty(height.Counts.Where(c => c.Games.Any(g => g.Game == "c2") && !c.At.SequenceEqual([144f])).Select(c => c.Class));
        Assert.Equal(new AccessBand(140, false, 144, true), cal.ForVerdict(AccessBehaviours.PlayerBodyHeight).Band);
        Assert.Contains("no row of this file counts the 60 u step", stand.Known, StringComparison.Ordinal);
    }
    [Fact]
    public void The_side_reachs_ends_stay_open_and_name_what_a_second_game_must_give()
    {
        // the vertical scans of c2s and c2 give edge points, not looks scored at R 16.0 or 17.3 (plan 13.20, 13.45)
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.PlayerPickSideReach;
        var e = cal.Entry(id);
        Assert.Empty(e.Counts.Where(c => c.Games.Any(g => g.Game is "c2s" or "c2")).Select(c => c.Class));
        var v = cal.ForScope(id, new AccessScopeClaim(Layer: "SKYL_ANIMSTATIC", Holds: AccessScopeConditions.All, EyeDistance: 100));
        Assert.Equal(((float?)null, (float?)null), (v.Band.Generous, v.Band.Strict));
        Assert.Contains("so it needs a second game", v.StrictHeldOpen, StringComparison.Ordinal);
        Assert.Contains("The vertical scans of games c2s and c2 are in and do not settle them", e.Known, StringComparison.Ordinal);
        Assert.Contains("What is missing for each end is a second game's count at that value", e.Known, StringComparison.Ordinal);
        Assert.DoesNotContain("until the vertical scans of games c2s and c2 are in", e.Known, StringComparison.Ordinal);
        Assert.Contains(e.Evidence, x => x.EndsWith("HANDBACK-C2.md (5. Vertical crosshair scan)", StringComparison.Ordinal));
    }

    [Fact]
    public void The_side_reachs_generous_end_rests_on_looks_per_target_and_distance_and_no_pooled_count()
    {
        // the reviewer's finding on 1a050896: "none of 143 named looks beyond 17.3 u" answers where the named looks end, not
        // how many looks aimed outside the end were taken; the c1 looks outside 17.3 u per target and distance band instead
        var cal = AccessCalibration.ReadFile(ShippedPath);
        var e = cal.Entry(AccessBehaviours.PlayerPickSideReach);
        Assert.Empty(e.Counts.Where(c => c.At.SequenceEqual([17.3f])).Select(c => c.Class));
        var gen = Assert.Single(e.Counts.Where(c => c.At.Contains(17.3f)));
        Assert.Equal([17.3f, 17.84f], gen.At);
        Assert.Equal((0, 3, "c1"), (gen.Numerator, gen.Denominator, string.Join(",", gen.Games.Select(g => g.Game))));
        Assert.StartsWith("RChest:", gen.Class, StringComparison.Ordinal);
        foreach (var (target, bands) in new[]
        {
            ("RChest", new[] { (17.3f, 3), (18f, 6), (20f, 7), (25f, 9), (35f, 4) }),
            ("RDoor", new[] { (18f, 6), (20f, 2), (25f, 6) }),
        })
            Assert.Equal(bands.Select(b => (b.Item1, 0, b.Item2)),
                         e.Observations.Where(o => o.Context.StartsWith(target + ", game c1: looks whose aim line passed", StringComparison.Ordinal)).Select(o => (o.Low, o.Numerator, o.Denominator)));
        // the generous end stays open: three looks in one game near it
        var v = cal.ForScope(AccessBehaviours.PlayerPickSideReach, new AccessScopeClaim(Layer: "SKYL_ANIMSTATIC", Holds: AccessScopeConditions.All, EyeDistance: 100));
        Assert.Equal($"The generous end 17.3 u of '{Q("player.pick-side-reach")}' is open for verdicts: no count of this lab's games holds attempts at that value alone, and the lab's rule asks for at least four attempts across at least two games.", v.GenerousHeldOpen);
        Assert.Contains("looks aimed 17.3 to 18.0 u to the side of each target", e.Known, StringComparison.Ordinal);
    }

    [Fact]
    public void A_caller_with_no_eye_distance_or_one_outside_the_trials_gets_the_side_reach_open_with_the_reason()
    {
        // the reviewer's finding: the scope guard is tested when the caller's camera distance is missing and outside the range
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.PlayerPickSideReach;
        Assert.Equal(new AccessSpan(76.3f, 157.1f), cal.Entry(id).AppliesTo?.EyeDistance);
        var all = AccessScopeConditions.All;
        foreach (var (eye, says) in new (float?, string)[] { (null, "no eye distance was stated for this use"), (60f, "this use looks from 60 u"), (157.2f, "this use looks from 157.2 u"), (float.NaN, "no eye distance was stated for this use") })
        {
            var v = cal.ForScope(id, new AccessScopeClaim(Layer: "SKYL_ANIMSTATIC", Holds: all, EyeDistance: eye));
            Assert.Equal(new AccessBand(null, false, null, false), v.Band);
            Assert.Equal($"The ends of '{Q(id)}' hold only for an eye 76.3 to 157.1 u from the target, the distances its trials looked from; {says}, so neither end is settled for it.", v.StrictHeldOpen);
            Assert.Equal(v.StrictHeldOpen, v.GenerousHeldOpen);
        }
        // inside the range the row reads as its own settled view (both ends open on the lab's rule, not on the scope)
        foreach (var eye in new[] { 76.3f, 100f, 157.1f })
            Assert.DoesNotContain("eye", cal.ForScope(id, new AccessScopeClaim(Layer: "SKYL_ANIMSTATIC", Holds: all, EyeDistance: eye)).StrictHeldOpen ?? "", StringComparison.Ordinal);
        // the field is read as a low and a high distance
        Assert.Equal(Because("the scope of trials of 'player.pick-side-reach' gives its eyeDistance distance as something other than a low and a high number of u, low first and neither negative"),
                     Refused(ShippedWith(id, o => o["appliesTo"]!["eyeDistance"] = new System.Text.Json.Nodes.JsonArray(157.1, 76.3))));
    }

    // ---- a row's scope may list several exact NPC bodies, each settled on its own counts (plan 13.67 (2), 13.69) ----

    static System.Text.Json.Nodes.JsonObject BodyJson(AccessActorScope a) => new()
    {
        ["body"] = a.Body.ToString().ToLowerInvariant(), ["raceHeight"] = a.RaceHeight, ["ownHeight"] = a.OwnHeight, ["placedScale"] = a.PlacedScale,
        ["race"] = a.Race?.ToString(), ["raceName"] = a.RaceName, ["sex"] = a.Sex?.ToString().ToLowerInvariant(),
        ["underside"] = a.Underside.ToString().ToLowerInvariant(), ["gait"] = a.Gait.ToString().ToLowerInvariant(),
    };

    /// <summary>The first NPC body of a scope of trials, whether the file gives one body or a list.</summary>
    static System.Text.Json.Nodes.JsonObject FirstBody(System.Text.Json.Nodes.JsonNode actor) =>
        actor is System.Text.Json.Nodes.JsonArray list ? list[0]!.AsObject() : actor.AsObject();

    static bool IsStandardBody(System.Text.Json.Nodes.JsonNode? actor) =>
        actor is null || ((string?)actor["sex"] == "male" && Math.Abs((double)actor["raceHeight"]! - 1.03) < 1e-6 && (double)actor["ownHeight"]! == 1.0 && (double)actor["placedScale"]! == 1.0);

    /// <summary>The shipped head-room row with its scope listing <paramref name="bodies"/>: every count at a value keeps (or gets)
    /// the standard body and the counts of other bodies are dropped; then <paramref name="extra"/> are added, each a count of the
    /// walk to a chair at its one value for the body it names (none: no body named).</summary>
    static string HeadRoomListing(AccessActorScope[] bodies, params (AccessActorScope? Body, float At, int N, int D, (string Game, int Trials)[] Games)[] extra) =>
        ShippedWith(AccessBehaviours.NpcHeadRoom, o =>
        {
            o["appliesTo"]!["actor"] = new System.Text.Json.Nodes.JsonArray(bodies.Select(b => (System.Text.Json.Nodes.JsonNode)BodyJson(b)).ToArray());
            var counts = o["counts"]!.AsArray();
            foreach (var c in counts.Select(n => n!.AsObject()).ToList())
            {
                if (c["at"] is not System.Text.Json.Nodes.JsonArray { Count: > 0 }) continue;
                if (!IsStandardBody(c["actor"])) counts.Remove(c);
                else c["actor"] = BodyJson(LadderNpc);
            }
            foreach (var (body, at, n, d, games) in extra)
            {
                var c = new System.Text.Json.Nodes.JsonObject
                {
                    ["class"] = $"test count at {at} u", ["at"] = new System.Text.Json.Nodes.JsonArray(at), ["numerator"] = n, ["denominator"] = d,
                    ["scored"] = true, ["technique"] = "the default walk to a chair at walking pace",
                    ["games"] = new System.Text.Json.Nodes.JsonArray(games.Select(g => (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject { ["game"] = g.Game, ["trials"] = g.Trials }).ToArray()),
                };
                if (body is { } b) c["actor"] = BodyJson(b);
                counts.Add(c);
            }
        });

    /// <summary>The file read, or a failed assertion that names the refusal.</summary>
    static AccessCalibration ReadOrFail(string json)
    {
        try { return AccessCalibration.Parse(Encoding.UTF8.GetBytes(json), "bodies.json"); }
        catch (AccessCalibrationException x) { Assert.Fail("the file was refused: " + x.Message); throw; }
    }

    [Fact]
    public void A_row_may_list_several_exact_bodies_and_each_reads_its_ends_from_its_own_counts_only()
    {
        string id = AccessBehaviours.NpcHeadRoom;
        AccessActorScope own = LadderNpc with { OwnHeight = 1.3f };
        AccessActorScope[] two = [LadderNpc, own];
        var cal = ReadOrFail(HeadRoomListing(two, (own, 136f, 4, 4, [("V4H1", 2), ("V4H2", 2)])));
        foreach (var body in two)
        {
            // the added body's count names no pace, so its end belongs to none
            var v = cal.ForScope(id, new AccessScopeClaim(body, Pace: body == own ? null : AccessPace.Walk));
            Assert.Equal(((float?)136f, true, (string?)null), (v.Band.Strict, v.Band.StrictInclusive, v.StrictHeldOpen));
            Assert.Equal("the default walk to a chair at walking pace", v.StrictScope?.Technique);
        }
        // a body the row does not list gets the row open, even one between the listed bodies or with the same load-time scale
        string why = $"The ends of '{Q("npc.head-room")}' hold only for the NPC bodies its trials measured, each on its own counts ("
                     + "an adult male of NordRace, race height 1.03, own height setting 1 and placed scale 1, so load-time scale 1.03, under a flat underside, walking; "
                     + "an adult male of NordRace, race height 1.03, own height setting 1.3 and placed scale 1, so load-time scale 1.339, under a flat underside, walking"
                     + "); this NPC's body was not measured, so neither end is settled for it.";
        foreach (var other in new[] { LadderNpc with { OwnHeight = 1.15f }, LadderNpc with { PlacedScale = 1.3f }, LadderNpc with { RaceHeight = 1.339f } })
        {
            var v = cal.ForScope(id, new AccessScopeClaim(other));
            Assert.True(new AccessBand(null, false, null, false) == v.Band, $"{other}: the head room reads as {v.Band}");
            Assert.Equal((why, why), (v.GenerousHeldOpen, v.StrictHeldOpen));
        }
        // own height 1.3 with 2 attempts in one game at 136 u: its strict end is open; the standard body's count does not lend it one
        var one = ReadOrFail(HeadRoomListing(two, (own, 136f, 2, 2, [("V4H1", 2)])));
        Assert.Equal(136f, one.ForScope(id, new AccessScopeClaim(LadderNpc, Pace: AccessPace.Walk)).Band.Strict);
        var ov = one.ForScope(id, new AccessScopeClaim(own, Pace: AccessPace.Walk));
        Assert.Null(ov.Band.Strict);
        Assert.Equal($"The strict end 136 u of '{Q("npc.head-room")}' is open for verdicts: it rests on 2 attempts in one game, every one passed, and the lab's rule asks for at least four attempts across at least two games, so it needs two more attempts and a second game.",
                     ov.StrictHeldOpen);
        // a listed body with no count of its own
        Assert.Equal($"The strict end 136 u of '{Q("npc.head-room")}' is open for verdicts: no count of this lab's games holds attempts at that value alone, and the lab's rule asks for at least four attempts across at least two games.",
                     ReadOrFail(HeadRoomListing(two)).ForScope(id, new AccessScopeClaim(own, Pace: AccessPace.Walk)).StrictHeldOpen);
    }

    [Fact]
    public void A_list_of_bodies_or_a_counts_body_that_does_not_fit_is_refused()
    {
        string id = AccessBehaviours.NpcHeadRoom;
        AccessActorScope own = LadderNpc with { OwnHeight = 1.3f };
        (string, int)[] games = [("V4H1", 2), ("V4H2", 2)];
        Assert.Equal(Because("the behaviour 'npc.head-room' states an empty list of NPC bodies"),
                     Refused(ShippedWith(id, o => o["appliesTo"]!["actor"] = new System.Text.Json.Nodes.JsonArray())));
        Assert.Equal(Because("the behaviour 'npc.head-room' names the same NPC body twice in its scope of trials, and each measured body is one entry"),
                     Refused(HeadRoomListing([LadderNpc, own, LadderNpc])));
        Assert.Equal(Because("the behaviour 'npc.head-room' does not state its actor's ownHeight as a positive number"),
                     Refused(ShippedWith(id, o => o["appliesTo"]!["actor"] = new System.Text.Json.Nodes.JsonArray(BodyJson(LadderNpc), BodyJson(own with { OwnHeight = 0 })))));
        Assert.Equal(Because("the count 'test count at 136 u' of 'npc.head-room' names an NPC body that is not one of the bodies its scope of trials lists"),
                     Refused(HeadRoomListing([LadderNpc], (own, 136f, 4, 4, games))));
        Assert.Equal(Because("the count 'test count at 136 u' of 'npc.head-room' does not name which of the row's NPC bodies its trials ran on"),
                     Refused(HeadRoomListing([LadderNpc, own], (null, 136f, 4, 4, games))));
        Assert.Equal(Because("the count 'test count at 136 u' of 'player.jump.running-height' names an NPC body, and its row states none"),
                     Refused(ShippedWith(AccessBehaviours.PlayerJumpRunningHeight, o =>
                     {
                         var c = o["counts"]!.AsArray()[0]!.AsObject();
                         c["class"] = "test count at 136 u"; c["actor"] = BodyJson(own);
                     })));
    }
    [Fact]
    public void Game_c2s_attempts_at_the_short_ends_before_its_race_block_are_counted()
    {
        // ruling (4) of the calibration brief, turn 10: lab/RESULTS-c2.md, short ends; every one of these ran before c2's race block
        var cal = AccessCalibration.ReadFile(ShippedPath);
        foreach (var (id, at, n, d, c2) in new (string, float, int, int, int)[]
        {
            (AccessBehaviours.PlayerStepUp, 27.3f, 14, 14, 4), (AccessBehaviours.PlayerBodyHeight, 144f, 11, 11, 2),
            (AccessBehaviours.PlayerSlopeMeshStand, 46f, 7, 7, 2), (AccessBehaviours.PlayerSlopeMeshStand, 47f, 0, 7, 2),
            (AccessBehaviours.PlayerJumpStandingHeight, 64f, 12, 12, 2), (AccessBehaviours.PlayerJumpRunningHeight, 99.3f, 7, 7, 2),
            (AccessBehaviours.PlayerJumpRunningHeight, 120f, 0, 6, 2), (AccessBehaviours.PlayerJumpGap, 320f, 7, 7, 2), (AccessBehaviours.PlayerJumpGap, 384f, 0, 6, 2),
            (AccessBehaviours.PlayerGapWithoutJump, 160f, 0, 8, 2), (AccessBehaviours.PlayerJumpCeiling, 224f, 7, 7, 2), (AccessBehaviours.PlayerJumpCeiling, 192f, 0, 7, 2),
            (AccessBehaviours.PlayerPickLength, 173.662f, 8, 8, 2), (AccessBehaviours.PlayerPickLength, 182.544f, 0, 8, 2),
            (AccessBehaviours.PlayerAimLineSlit, 3f, 40, 40, 16), (AccessBehaviours.PlayerAimLineSlit, 0f, 0, 40, 16),
        })
        {
            var k = cal.Entry(id).Counts.Where(c => c.At.Count == 1 && MathF.Abs(c.At[0] - at) < 1e-3f && c.Games.Any(g => g.Game == "c2")
                                                    && !c.Class.Contains("take-off near", StringComparison.Ordinal) && !c.Class.Contains("from a start", StringComparison.Ordinal)).ToList();
            Assert.True(k.Count == 1, $"{id} at {at}: {k.Count} counts with game c2");
            Assert.Equal((n, d, c2), (k[0].Numerator, k[0].Denominator, k[0].Games.Single(g => g.Game == "c2").Trials));
        }
        // c2's take-offs widen the scope of the counts they join
        var ceiling = cal.Entry(AccessBehaviours.PlayerJumpCeiling).Counts.Single(c => c.At.SequenceEqual([224f]));
        Assert.Equal(new AccessSpan(142.0f, 149.4f), ceiling.Scope?.TakeOff);
        // the PU landings on K096x: counts of the 99 u entry, each with its own start; the entry's scope stays the 464 u start
        var run = cal.Entry(AccessBehaviours.PlayerJumpRunningHeight);
        foreach (var start in new[] { 374f, 294f })
        {
            var pu = run.Counts.Single(c => c.At.SequenceEqual([99.3f]) && c.Scope?.Start == new AccessSpan(start, start));
            Assert.Equal((4, 4), (pu.Numerator, pu.Denominator));
            Assert.Equal([("c2s", 2), ("c2", 2)], pu.Games.Select(g => (g.Game, g.Trials)));
        }
        Assert.Equal(new AccessSpan(464, 464), Settled(cal, AccessBehaviours.PlayerJumpRunningHeight).StrictScope?.Start);
    }
    /// <summary>The shipped file with every count of <paramref name="id"/> that states a technique given <paramref name="pace"/>
    /// (null: the field removed).</summary>
    static string WithPace(string id, string? pace) => ShippedWith(id, o =>
    {
        foreach (var c in o["counts"]!.AsArray().Select(n => n!.AsObject()).Where(c => c["technique"] is not null))
            if (pace is null) c.Remove("pace"); else c["pace"] = pace;
    });

    [Fact]
    public void A_scopes_pace_is_a_machine_field_and_an_end_at_another_pace_or_none_is_open_for_a_use_that_needs_one()
    {
        // plan 13.61 (2): walk, run, sprint, standing; the walk reads it
        string id = AccessBehaviours.PlayerGapWithoutJump;
        var sprint = AccessCalibration.Parse(Encoding.UTF8.GetBytes(WithPace(id, "sprint")), "pace.json");
        var settled = Settled(sprint, id);
        Assert.NotNull(settled.Band.Strict);
        Assert.Equal(AccessPace.Sprint, settled.StrictScope?.Pace);
        // a use at the trials' pace reads the settled band; one that states no pace reads both ends open (coordinator, turn 14 item 11a)
        Assert.Equal(settled.Band, sprint.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Sprint)).Band);
        Assert.Equal(new AccessBand(null, false, null, false), sprint.ForScope(id, new AccessScopeClaim()).Band);
        // a walking use gets both ends open, each with one sentence
        var walking = sprint.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Walk));
        Assert.True(new AccessBand(null, false, null, false) == walking.Band, $"a walking use reads {walking.Band}");
        Assert.Equal($"The strict end {settled.Band.Strict} u of '{Q("player.gap-without-jump")}' is open for this use: its trials were at a sprint, and this use is at a walk.", walking.StrictHeldOpen);
        Assert.Equal(((AccessTrialScope?)null, (AccessTrialScope?)null), (walking.GenerousScope, walking.StrictScope));
        // a row whose pace was not recorded: open for any use that needs a pace
        var none = AccessCalibration.Parse(Encoding.UTF8.GetBytes(WithPace(id, null)), "nopace.json");
        Assert.Null(none.ForVerdict(id).StrictScope?.Pace);
        var running = none.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Run));
        Assert.Null(running.Band.Strict);
        Assert.Equal($"The strict end {settled.Band.Strict} u of '{Q("player.gap-without-jump")}' is open for this use: pace not recorded for its trials, and this use is at a run.", running.StrictHeldOpen);
        Assert.Equal(settled.Band, none.ForScope(id, new AccessScopeClaim()).Band);
        // an unknown pace, or a pace without a technique, is refused in one sentence
        Assert.Equal(Because("the behaviour 'player.gap-without-jump' states the pace 'jog', which is not one of walk, run, sprint, standing"),
                     Refused(WithPace(id, "jog")));
        Assert.Equal(Because("the count 'pace test' of 'player.gap-without-jump' gives a pace without the technique its trials used"),
                     Refused(ShippedWith(id, o => o["counts"]!.AsArray().Add(new System.Text.Json.Nodes.JsonObject
                     {
                         ["class"] = "pace test", ["numerator"] = 1, ["denominator"] = 1, ["scored"] = true, ["pace"] = "walk",
                         ["games"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["game"] = "c1", ["trials"] = 1 }),
                     }))));
    }
    [Fact]
    public void The_shipped_rows_carry_the_pace_their_lab_record_fixes_and_no_other()
    {
        // plan 13.61 (2): lab/CAL-PLAN.md (W alone is the run, Shift the walk, Alt the sprint) and the speed before take-off of
        // every running and sprint jump (lab/RESULTS-c1.md, RESULTS-c2.md, "Run-ups"); every other technique: pace not recorded
        var cal = AccessCalibration.ReadFile(ShippedPath);
        var paces = new Dictionary<string, AccessPace>(StringComparer.Ordinal)
        {
            ["the default walk to a chair at walking pace"] = AccessPace.Walk,
            // lab/phaseD/HANDBACK-V4G2.md: the package held on every sample of every attempt
            ["the default walk to a chair on the far side, on the opening's centre line (within 2 u at first contact)"] = AccessPace.Walk,
            ["standing jump from rest (forward and jump pressed together)"] = AccessPace.Standing,
            ["running jump"] = AccessPace.Run, ["running jump with the take-off near the face"] = AccessPace.Run,
            ["running jump onto a 64 u ledge under the ceiling"] = AccessPace.Run, ["running jump from rest"] = AccessPace.Run,
            ["sprinted across with no jump"] = AccessPace.Sprint,
            ["walked straight across the seam with no jump key (W with Left Shift)"] = AccessPace.Walk,
            ["ran straight across the seam with no jump key (W alone)"] = AccessPace.Run,
            // the NPC games: every walk on its sit package
            ["stood at its start with its sit package running, the chair beyond the gap"] = AccessPace.Walk,
            ["stood at its start with its sit package running"] = AccessPace.Walk,
            ["switched on with its sit package and no package evaluation, the chair beyond the gap"] = AccessPace.Walk,
            ["walked on its sit package from its start to the chair"] = AccessPace.Walk,
            ["walked on its sit package from its start to the chair, watched for 45 s"] = AccessPace.Walk,
            ["walked on its sit package from its start to the chair, watched for 60 s"] = AccessPace.Walk,
            ["walked on its sit package at a wall across the only way"] = AccessPace.Walk,
            ["walked on its sit package at the obstacle"] = AccessPace.Walk,
            ["walked on its sit package at a chair with a blocker before it"] = AccessPace.Walk,
            // games c4a2 and c4b (turn 14)
            ["standing jump onto the ledge, the forward key held"] = AccessPace.Standing,
            ["standing jump onto the step, the forward key let go as the player left the ground"] = AccessPace.Standing,
            ["standing jump onto the step, the forward key let go at the top of the jump"] = AccessPace.Standing,
            ["standing jump onto the ledge under the roof, the forward key held"] = AccessPace.Standing,
            ["standing jump onto the ledge, the forward key held, the roof over the run-up only"] = AccessPace.Standing,
            ["standing jump onto the ledge, the forward key held, the roof over the top only"] = AccessPace.Standing,
            ["running jump across the gap, the jump key 40 u before the edge, the forward key held"] = AccessPace.Run,
            ["ran straight off the edge with no jump, the forward key held until the player was across, had fallen, or had stopped moving"] = AccessPace.Run,
            ["running jump onto the step, the forward key let go as the player left the ground"] = AccessPace.Run,
            ["running jump onto the step, the forward key let go at the top of the jump"] = AccessPace.Run,
            ["running jump onto the ledge under the roof, the forward key held"] = AccessPace.Run,
            ["running jump onto the ledge, the forward key held, the roof over the run-up only"] = AccessPace.Run,
            ["running jump onto the ledge, the forward key held, the roof over the top only"] = AccessPace.Run,
            ["walked straight off the edge with no jump, the forward key held until the player was across, had fallen, or had stopped moving"] = AccessPace.Walk,
            ["standing jump from rest onto the step, the forward key held until a reading showed the player level on the top (a release request: where the player was when the key came up was not recorded), or until the player stopped moving, or for at most 2.5 s (2.69 to 2.72 s real) on the sampling clock"] = AccessPace.Standing,
            ["running jump onto the step, the forward key held until a reading showed the player level on the top (a release request: where the player was when the key came up was not recorded), or until the player stopped moving, or for at most 3.5 s on the sampling clock"] = AccessPace.Run,
        };
        foreach (var e in cal.Entries.Values)
            foreach (var c in e.Counts.Where(c => c.Scope is not null))
            {
                var fixedPace = paces.TryGetValue(c.Scope!.Technique, out var p) ? p : (AccessPace?)null;
                // plan 13.95 B: where the record fixes none, the pace read from the recorded approach after the games, when every
                // trial of the count read at that one pace (its paceRead names it and nothing else)
                bool reRead = fixedPace is null && c.Scope.Pace is { } rp && c.PaceRead is { } pr
                              && pr.Contains($" read there: {rp.ToString().ToLowerInvariant()} ", StringComparison.Ordinal) && !pr.Contains("; no speed", StringComparison.Ordinal) && !pr.Contains("; pace not", StringComparison.Ordinal);
                Assert.True(fixedPace == c.Scope.Pace || reRead, $"'{e.Id}' count '{c.Class}' has the pace {c.Scope.Pace}");
            }
        // the sprint row: a walking use gets its ends open, a sprinting use gets them
        string gwj = AccessBehaviours.PlayerGapWithoutJump;
        var walking = cal.ForScope(gwj, new AccessScopeClaim(Pace: AccessPace.Walk));
        Assert.Null(walking.Band.Strict);
        Assert.Contains("its trials were at a sprint, and this use is at a walk.", walking.StrictHeldOpen, StringComparison.Ordinal);
        Assert.Equal(Settled(cal, gwj).Band, cal.ForScope(gwj, new AccessScopeClaim(Pace: AccessPace.Sprint)).Band);
        // the running jump at a run keeps both strict entries; at a sprint neither holds
        string run = AccessBehaviours.PlayerJumpRunningHeight;
        Assert.Equal([99f, 112f], cal.ForScope(run, new AccessScopeClaim(Pace: AccessPace.Run)).StrictEntries.Select(x => x.Value!.Value));
        Assert.Empty(cal.ForScope(run, new AccessScopeClaim(Pace: AccessPace.Sprint)).StrictEntries);
        // a row whose trials have no one pace reads how their pace was read for a use that needs one
        Assert.Contains("no one pace was read for its trials", cal.ForScope(AccessBehaviours.PlayerStepUp, ClosedStep with { Pace = AccessPace.Walk }).StrictHeldOpen, StringComparison.Ordinal);
        // the NPC head room: its walk
        Assert.Equal(131f, cal.ForScope(AccessBehaviours.NpcHeadRoom, new AccessScopeClaim(LadderNpc, Pace: AccessPace.Walk)).Band.Strict);
        Assert.Null(cal.ForScope(AccessBehaviours.NpcHeadRoom, new AccessScopeClaim(LadderNpc, Pace: AccessPace.Run)).Band.Strict);
    }
    [Fact]
    public void The_corridor_gap_settles_44_u_blocked_and_48_u_passed_for_the_centred_standard_body_walking_through_a_32_u_wall_only()
    {
        // games V4G1 and V4G2 (lab/phaseD/HANDBACK-V4G2.md section 3; plan 13.100, agreed in 13.101), on-line attempts only
        var cal = ReadOrFail(File.ReadAllText(ShippedPath));
        const string id = "npc.corridor-gap";
        var e = cal.Entry(id);
        var nord = new AccessActorScope(AccessNpcBodyKind.Adult, 1.03f, 1.0f, 1.0f, AccessUnderside.Flat, AccessGait.Walk) { Race = NordRace, RaceName = "NordRace", Sex = AccessNpcSex.Male };
        var holds = new HashSet<string>(StringComparer.Ordinal) { AccessScopeConditions.ApproachOnCentreLine, AccessScopeConditions.FlatWall32Deep };
        Assert.Equal([24f, 28f, 32f, 36f, 40f, 44f, 48f, 56f, 64f], e.Counts.Select(k => k.At.Single()));
        Assert.Equal([0, 0, 0, 0, 0, 0, 4, 4, 4], e.Counts.Select(k => k.Numerator));
        Assert.All(e.Counts, k => Assert.Equal((4, AccessPace.Walk), (k.Denominator, k.Scope!.Pace!.Value)));
        Assert.All(e.Counts.Take(6), k => Assert.Equal([("V4G1", 1), ("V4G2", 3)], k.Games.Select(g => (g.Game, g.Trials))));
        Assert.All(e.Counts.Skip(6), k => Assert.Equal([("V4G1", 2), ("V4G2", 2)], k.Games.Select(g => (g.Game, g.Trials))));
        var v = cal.ForScope(id, new AccessScopeClaim(nord, Holds: holds, Pace: AccessPace.Walk));
        Assert.Equal(new AccessBand(44, false, 48, true), v.Band);
        Assert.Equal(((string?)null, (string?)null), (v.GenerousHeldOpen, v.StrictHeldOpen));
        // 44 to 48 stays open inside those bounds: a width over 44 and under 48 u is neither credited nor lost
        static bool Passes(AccessVerdictBand b, float w) => b.Band.Strict is { } s && w >= s;
        static bool Blocks(AccessVerdictBand b, float w) => b.Band.Generous is { } g && w <= g;
        Assert.True(Blocks(v, 44f) && Passes(v, 48f));
        Assert.False(Passes(v, 46f) || Blocks(v, 46f) || Passes(v, 47.9f) || Blocks(v, 44.1f));
        Assert.Contains("Openings between 44 and 48 u wide were not measured.", e.Known, StringComparison.Ordinal);
        // any other body, a run, another wall or an off-centre approach reads open, naming what was not measured
        var taller = cal.ForScope(id, new AccessScopeClaim(nord with { OwnHeight = 1.3f }, Holds: holds, Pace: AccessPace.Walk));
        Assert.Equal(new AccessBand(null, false, null, false), taller.Band);
        Assert.Contains("this NPC's body was not measured", taller.StrictHeldOpen, StringComparison.Ordinal);
        var run = cal.ForScope(id, new AccessScopeClaim(nord, Holds: holds, Pace: AccessPace.Run));
        Assert.Equal(new AccessBand(null, false, null, false), run.Band);
        Assert.Equal($"The strict end 48 u of '{Q("npc.corridor-gap")}' is open for this use: its trials were at a walk, and this use is at a run.", run.StrictHeldOpen);
        foreach (var (missing, other) in new[] { (AccessScopeConditions.ApproachOnCentreLine, AccessScopeConditions.FlatWall32Deep), (AccessScopeConditions.FlatWall32Deep, AccessScopeConditions.ApproachOnCentreLine) })
        {
            var off = cal.ForScope(id, new AccessScopeClaim(nord, Holds: new HashSet<string>(StringComparer.Ordinal) { other }, Pace: AccessPace.Walk));
            Assert.Equal(new AccessBand(null, false, null, false), off.Band);
            Assert.Equal($"The ends of '{Q("npc.corridor-gap")}' hold only under the condition of its trials '{missing}'; that was not stated for this use, so neither end is settled for it.", off.StrictHeldOpen);
        }
        // the six swerves of V4G1's guest 1 are listed apart, count for nothing and are no finding; the drift is an observation only
        Assert.Equal(36, e.Counts.Sum(k => k.Denominator));
        Assert.Empty(e.Observations);
        Assert.Contains("the cause of each swerve is unresolved", e.Known, StringComparison.Ordinal);
        Assert.Contains("1.2 to 4.8 u", e.Known, StringComparison.Ordinal);
    }
    [Fact]
    public void A_count_whose_trials_have_no_one_pace_says_how_their_pace_was_read()
    {
        // plan 13.95 B: a count with no single pace by the re-read carries the reading; a use that needs a pace reads the end open
        // with that reading in place of "pace not recorded"
        string id = AccessBehaviours.PlayerGapWithoutJump;
        const string read = "Pace read from the recorded approach after the games: run 2; no speed can be read 2.";
        var cal = ReadOrFail(ShippedWith(id, o =>
        {
            var c = o["counts"]!.AsArray().Select(c => c!.AsObject()).Single(c => c["at"]!.AsArray().Select(v => (float)v!).SequenceEqual([128f]));
            c.Remove("pace"); c["paceRead"] = read;
        }));
        var k = cal.Entry(id).Counts.Single(c => c.At.SequenceEqual([128f]));
        Assert.Equal((read, read, (AccessPace?)null), (k.PaceRead, k.Scope?.PaceRead, k.Scope?.Pace));
        var walking = cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Walk));
        Assert.Null(walking.Band.Strict);
        Assert.Equal($"The strict end 128 u of '{Q("player.gap-without-jump")}' is open for this use: no one pace was read for its trials, and this use is at a walk. " + read,
                     walking.StrictHeldOpen);
        Assert.Null(cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Sprint)).Band.Strict);
    }

    [Fact]
    public void The_older_games_counts_carry_the_pace_their_recorded_approach_was_read_at()
    {
        // lab/RESULTS-pace-reread.md (plan 13.95 B, ruling 6): every count of the rows that read "pace not recorded" now says
        var cal = ReadOrFail(File.ReadAllText(ShippedPath));
        string[] rows = [AccessBehaviours.PlayerStepUp, AccessBehaviours.PlayerStepUpOpenSheet, AccessBehaviours.PlayerBodyHeight, AccessBehaviours.PlayerBodyRadius, AccessBehaviours.PlayerSlopeMesh,
                         AccessBehaviours.PlayerSlopeMeshStand, AccessBehaviours.PlayerDropNoDamage, AccessBehaviours.PlayerPickLength,
                         AccessBehaviours.PlayerPickSideReach, AccessBehaviours.PlayerAimLineSlit];
        foreach (var id in rows)
        {
            var e = cal.Entry(id);
            Assert.Contains(e.Evidence, p => p.Contains("RESULTS-pace-reread.md (sha256 40aaaf96c4b8b8a8a7d09f35c900f97f0de9d6a4e5f5777f36e95293510abcc7;", StringComparison.Ordinal));
            foreach (var k in e.Counts)
            {
                Assert.True(k.Scope?.Pace is not null || k.PaceRead is not null, $"'{id}' count '{k.Class}' says nothing of its pace");
                // the rule's "walk" for trials accelerating from a standing start or missing readings is never a walk (ruling 6)
                Assert.NotEqual(AccessPace.Walk, k.Scope?.Pace);
                if (k.PaceRead is { } pr && pr.Contains(" walk ", StringComparison.Ordinal))
                    Assert.Contains("ruled after the data, plan 13.95 ruling 6", pr, StringComparison.Ordinal);
            }
        }
        // the seven trials of ruling 6, in the counts that hold them
        Assert.Equal(1, new[] { AccessBehaviours.PlayerStepUp, AccessBehaviours.PlayerStepUpOpenSheet }.SelectMany(id => cal.Entry(id).Counts).Count(k => k.PaceRead?.Contains("pace not determined (accelerating from a standing start) 1", StringComparison.Ordinal) == true));
        Assert.Single(cal.Entry(AccessBehaviours.PlayerBodyHeight).Counts, k => k.PaceRead?.Contains("pace not determined (readings missing) 1", StringComparison.Ordinal) == true);
        // looks and placements: no pace applies
        Assert.All(cal.Entry(AccessBehaviours.PlayerPickLength).Counts, k => Assert.StartsWith("no speed can be read: these are looks from a placed station", k.PaceRead, StringComparison.Ordinal));
        Assert.All(cal.Entry(AccessBehaviours.PlayerSlopeMeshStand).Counts.Where(k => k.Games.Any(g => g.Game != "b1a")),
                   k => Assert.StartsWith("no speed can be read: the player is placed on the ramp", k.PaceRead, StringComparison.Ordinal));
        // ends whose every attempt ran: scoped to a run, open at a walk
        foreach (var (id, band) in new[] { (AccessBehaviours.PlayerBodyRadius, new AccessBand(22, false, 24, true)), (AccessBehaviours.PlayerDropNoDamage, new AccessBand(640, false, 560, true)) })
        {
            var run = cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Run));
            Assert.Equal(band, run.Band);
            Assert.Equal((AccessPace.Run, AccessPace.Run), (run.StrictScope?.Pace, run.GenerousScope?.Pace));
            var walk = cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Walk));
            Assert.Equal(new AccessBand(null, false, null, false), walk.Band);
            Assert.StartsWith($"The strict end {band.Strict} u of '{Q(id)}' is open for this use: its trials were at a run, and this use is at a walk.", walk.StrictHeldOpen, StringComparison.Ordinal);
        }
        // the head room: 140 u refused at a run every time; 144 u passed by trials of no one pace
        var hRun = cal.ForScope(AccessBehaviours.PlayerBodyHeight, new AccessScopeClaim(Pace: AccessPace.Run));
        Assert.Equal(((float?)140f, (float?)null), (hRun.Band.Generous, hRun.Band.Strict));
        Assert.StartsWith($"The strict end 144 u of '{Q("player.body-height")}' is open for this use: no one pace was read for its trials, and this use is at a run. Pace read from the recorded approach after the games:", hRun.StrictHeldOpen, StringComparison.Ordinal);
        Assert.Contains("no speed can be read 1 (approach shorter than 0.3 s: 1)", hRun.StrictHeldOpen, StringComparison.Ordinal);
        // the step: 27 u passed from standing starts and run-ups, so no one pace; a use with no pace reads it as before
        var sWalk = cal.ForScope(AccessBehaviours.PlayerStepUp, ClosedStep with { Pace = AccessPace.Walk });
        Assert.Null(sWalk.Band.Strict);
        Assert.Contains("no one pace was read for its trials, and this use is at a walk. Pace read from the recorded approach after the games: the 14 trials of its lane and start in b4, c1, c2 read there: run 7; no speed can be read 7 (approach shorter than 0.3 s: 7).", sWalk.StrictHeldOpen, StringComparison.Ordinal);
        Assert.Equal(new AccessBand(null, false, 27, true), cal.ForScope(AccessBehaviours.PlayerStepUp, ClosedStep).Band);
    }
    [Fact]
    public void A_count_held_open_settles_no_end_and_a_use_at_its_pace_is_shown_why()
    {
        // plan 13.95, 13.96: a count whose trials say nothing of the end's kind is held open with one sentence; the rule settles
        // no end on it, and a use at its pace that reads an end open is shown that sentence after the reason
        string id = AccessBehaviours.PlayerGapWithoutJump;
        const string why = "The measured sprints held the forward key past the far edge; a shorter press was not measured.";
        var cal = ReadOrFail(ShippedWith(id, o =>
        {
            foreach (var c in o["counts"]!.AsArray().Select(c => c!.AsObject()).Where(c => c["at"]!.AsArray().Select(v => (float)v!).SequenceEqual([128f])))
                c["heldOpen"] = why;
            // a walk count settles the same end, so the end stands for a walk and the sprint reads it open
            o["counts"]!.AsArray().Add(new System.Text.Json.Nodes.JsonObject
            {
                ["class"] = "walk test at 128 u", ["at"] = new System.Text.Json.Nodes.JsonArray(128), ["numerator"] = 4, ["denominator"] = 4, ["scored"] = true,
                ["technique"] = "walked across with no jump", ["pace"] = "walk", ["games"] = Games(("w1", 2), ("w2", 2)), ["player"] = PlayerJson(LabPlayer),
            });
        }));
        Assert.Equal(why, cal.Entry(id).Counts.Single(k => k.HeldOpen is not null).HeldOpen);
        var sprint = cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Sprint));
        Assert.Null(sprint.Band.Strict);
        Assert.Empty(sprint.StrictSettledBy);
        Assert.Equal($"The strict end 128 u of '{Q("player.gap-without-jump")}' is open for this use: its trials were at a walk, and this use is at a sprint. " + why, sprint.StrictHeldOpen);
        Assert.Equal([AccessPace.Walk], Settled(cal, id).StrictSettledBy.Select(s => s.Pace!.Value));
        // a use at another pace is not shown it
        var walk = cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Walk));
        Assert.Equal(((float?)128f, (string?)null), (walk.Band.Strict, walk.StrictHeldOpen));
        // without the mark the same count settles the end
        Assert.Equal(128f, ReadOrFail(File.ReadAllText(ShippedPath)).ForScope(id, new AccessScopeClaim(Pace: AccessPace.Sprint)).Band.Strict);
    }

    [Fact]
    public void A_second_fact_of_a_counts_trials_is_read_beside_its_own_and_never_merged_into_it()
    {
        // plan 13.95 A: "rose above the top over the top" beside "came to rest on the top", over the same attempts
        string id = AccessBehaviours.PlayerGapWithoutJump;
        System.Text.Json.Nodes.JsonObject At160(System.Text.Json.Nodes.JsonObject o) =>
            o["counts"]!.AsArray().Select(c => c!.AsObject()).Single(c => c["at"]!.AsArray().Select(v => (float)v!).SequenceEqual([160f]));
        var cal = ReadOrFail(ShippedWith(id, o => At160(o)["alsoCounted"] = new System.Text.Json.Nodes.JsonObject { ["outcome"] = "left the runway", ["numerator"] = 8 }));
        var k = cal.Entry(id).Counts.Single(c => c.At.SequenceEqual([160f]));
        Assert.Equal((0, 8), (k.Numerator, k.Denominator));
        Assert.Equal(new AccessAlsoCounted("left the runway", 8), k.AlsoCounted);
        Assert.Equal(160f, cal.Band(id).Generous);
        Assert.All(cal.Entry(id).Counts.Where(c => c != k), c => Assert.Null(c.AlsoCounted));
        // more than the count's trials, or no outcome, is refused in one sentence
        Assert.Equal(Because("the count '" + k.Class + "' of 'player.gap-without-jump' counts a second fact without its outcome and a whole number of its 8 trials"),
                     Refused(ShippedWith(id, o => At160(o)["alsoCounted"] = new System.Text.Json.Nodes.JsonObject { ["outcome"] = "left the runway", ["numerator"] = 9 })));
        Assert.Equal(Because("the count '" + k.Class + "' of 'player.gap-without-jump' counts a second fact without its outcome and a whole number of its 8 trials"),
                     Refused(ShippedWith(id, o => At160(o)["alsoCounted"] = new System.Text.Json.Nodes.JsonObject { ["numerator"] = 2 })));
    }

    static readonly AccessScopeClaim ClosedStep = new(Holds: new HashSet<string>(StringComparer.Ordinal) { AccessScopeConditions.ClosedRiser });
    static readonly AccessScopeClaim OpenSheetStep = new(Holds: new HashSet<string>(StringComparer.Ordinal) { AccessScopeConditions.OpenSheetLedge });

    [Fact]
    public void The_step_up_speaks_only_for_the_step_surface_its_trials_measured()
    {
        // plan 13.140 B6: 27 u on a closed riser, 24 u on a ledge of open sheets
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string closed = AccessBehaviours.PlayerStepUp, sheet = AccessBehaviours.PlayerStepUpOpenSheet;
        Assert.Equal(new AccessBand(null, false, 27, true), cal.ForScope(closed, ClosedStep).Band);
        Assert.Equal(new AccessBand(48, false, 24, true), cal.ForScope(sheet, OpenSheetStep).Band);
        foreach (var v in new[] { cal.ForScope(closed, OpenSheetStep), cal.ForScope(closed, new AccessScopeClaim()), cal.ForScope(sheet, ClosedStep), cal.ForScope(sheet, new AccessScopeClaim()), cal.ForVerdict(closed), cal.ForVerdict(sheet) })
        {
            Assert.Equal(new AccessBand(null, false, null, false), v.Band);
            Assert.NotNull(v.StrictHeldOpen);
        }
        Assert.DoesNotContain(cal.Entry(closed).Counts, c => c.Class.Contains("tile", StringComparison.Ordinal));
        Assert.All(cal.Entry(sheet).Counts, c => Assert.Contains("tile", c.Class, StringComparison.Ordinal));
        Assert.Contains("those three heights have 2 attempts each and settle nothing of their own", cal.Entry(AccessBehaviours.NpcHeadRoom).Known, StringComparison.Ordinal);
    }

    static readonly AccessScopeClaim OnLedge64 = new(LedgeHeight: 64, Pace: AccessPace.Run);
    /// <summary>A row's settled view before any caller's pace: what the lab's rule gives on its counts, each end with the scope of its trials.</summary>
    static AccessVerdictBand Settled(AccessCalibration cal, string id) => cal.Entry(id).ScopedVerdict;

    /// <summary>The band a detector reads for <paramref name="id"/> in the shipped file at the trials' own scope: the ceiling's
    /// jump onto a 64 u ledge (plan 13.72 B), every other row as it reads for verdicts.</summary>
    static AccessVerdictBand AtTrialScope(AccessCalibration cal, string id) =>
        id == AccessBehaviours.PlayerJumpCeiling ? cal.ForScope(id, OnLedge64) : Settled(cal, id);

    [Fact]
    public void A_rows_ledge_height_is_a_field_of_its_scope_and_a_jump_onto_another_ledge_reads_it_open()
    {
        // plan 13.72 B: a row whose trials jumped onto ledges 48 to 64 u high gives its ends only for a ledge in that span
        string id = AccessBehaviours.PlayerJumpCeiling;
        var cal = ReadOrFail(ShippedWith(id, o =>
            o["appliesTo"] = new System.Text.Json.Nodes.JsonObject { ["ledgeHeight"] = new System.Text.Json.Nodes.JsonArray(48, 64) }));
        Assert.Equal(new AccessSpan(48, 64), cal.Entry(id).AppliesTo?.LedgeHeight);
        var band = new AccessBand(192, false, 224, true);
        Assert.Equal(band, cal.ForScope(id, new AccessScopeClaim(LedgeHeight: 64, Pace: AccessPace.Run)).Band);
        Assert.Equal(band, cal.ForScope(id, new AccessScopeClaim(LedgeHeight: 48, Pace: AccessPace.Run)).Band);
        var higher = cal.ForScope(id, new AccessScopeClaim(LedgeHeight: 112));
        Assert.Equal(new AccessBand(null, false, null, false), higher.Band);
        Assert.Equal($"The ends of '{Q("player.jump.ceiling")}' hold only for a jump onto a ledge 48 to 64 u high, the ledges its trials jumped onto; "
                     + "this use's ledge is 112 u, and jumps onto a ledge this high were not measured under a roof, so neither end is settled for it.", higher.StrictHeldOpen);
        Assert.Equal(higher.StrictHeldOpen, higher.GenerousHeldOpen);
        Assert.Equal($"The ends of '{Q("player.jump.ceiling")}' hold only for a jump onto a ledge 48 to 64 u high, the ledges its trials jumped onto; "
                     + "this use's ledge is 32 u, lower than any its trials jumped onto, so neither end is settled for it.",
                     cal.ForScope(id, new AccessScopeClaim(LedgeHeight: 32)).StrictHeldOpen);
        Assert.Equal($"The ends of '{Q("player.jump.ceiling")}' hold only for a jump onto a ledge 48 to 64 u high, the ledges its trials jumped onto; "
                     + "no ledge height was stated for this use, so neither end is settled for it.", cal.ForScope(id, new AccessScopeClaim()).StrictHeldOpen);
        Assert.Null(cal.ForVerdict(id).Band.Strict);
        // a ledge height given as something other than a low and a high is refused
        Assert.Equal(Because("the scope of trials of 'player.jump.ceiling' gives its ledgeHeight distance as something other than a low and a high number of u, low first and neither negative"),
                     Refused(ShippedWith(id, o => o["appliesTo"] = new System.Text.Json.Nodes.JsonObject { ["ledgeHeight"] = new System.Text.Json.Nodes.JsonArray(64, 48) })));
    }

    [Fact]
    public void The_ceiling_rows_ends_hold_for_a_jump_onto_the_64_u_ledge_its_trials_used_and_not_for_a_112_u_ledge()
    {
        // every ceiling trial jumped onto a 64 u ledge (lab/RESULTS-tables.md, "Jump onto a 64 ledge under a ceiling"; RESULTS-c1.md)
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.PlayerJumpCeiling;
        Assert.Equal(new AccessSpan(64, 64), cal.Entry(id).AppliesTo?.LedgeHeight);
        var on64 = cal.ForScope(id, OnLedge64);
        Assert.Equal(new AccessBand(192, false, 224, true), on64.Band);
        Assert.Null(on64.StrictHeldOpen);
        var on112 = cal.ForScope(id, new AccessScopeClaim(LedgeHeight: 112));
        Assert.True(on112.Band.Strict is null, $"the ceiling end is given for a 112 u ledge: {on112.Band}");
        Assert.Null(on112.Band.Generous);
        Assert.Contains("jumps onto a ledge this high were not measured under a roof", on112.StrictHeldOpen, StringComparison.Ordinal);
    }

    static System.Text.Json.Nodes.JsonArray Games(params (string Game, int Trials)[] games) =>
        new(games.Select(g => (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject { ["game"] = g.Game, ["trials"] = g.Trials }).ToArray());

    [Fact]
    public void An_end_settled_at_two_paces_holds_for_a_use_at_either_and_for_no_other_pace()
    {
        // turn 11 (the floor seams of games c3 and c3c): one end settled by a count at a sprint and by another at a walk, each
        // on its own attempts, holds for a use at either pace and for no third
        string id = AccessBehaviours.PlayerGapWithoutJump;
        var cal = ReadOrFail(ShippedWith(id, o => o["counts"]!.AsArray().Add(new System.Text.Json.Nodes.JsonObject
        {
            ["class"] = "walk test at 128 u", ["at"] = new System.Text.Json.Nodes.JsonArray(128), ["numerator"] = 4, ["denominator"] = 4, ["scored"] = true,
            ["technique"] = "walked across with no jump", ["pace"] = "walk", ["games"] = Games(("w1", 2), ("w2", 2)), ["player"] = PlayerJson(LabPlayer),
        })));
        foreach (var pace in new[] { AccessPace.Sprint, AccessPace.Walk })
        {
            var v = cal.ForScope(id, new AccessScopeClaim(Pace: pace));
            Assert.Equal(((float?)128f, (string?)null), (v.Band.Strict, v.StrictHeldOpen));
            Assert.Equal(pace, v.StrictScope?.Pace);
        }
        var run = cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Run));
        Assert.Null(run.Band.Strict);
        Assert.Equal($"The strict end 128 u of '{Q("player.gap-without-jump")}' is open for this use: its trials were at a sprint and at a walk, and this use is at a run.", run.StrictHeldOpen);
        // a walk count short of the rule lends the walk nothing
        var short1 = ReadOrFail(ShippedWith(id, o => o["counts"]!.AsArray().Add(new System.Text.Json.Nodes.JsonObject
        {
            ["class"] = "walk test at 128 u", ["at"] = new System.Text.Json.Nodes.JsonArray(128), ["numerator"] = 2, ["denominator"] = 2, ["scored"] = true,
            ["technique"] = "walked across with no jump", ["pace"] = "walk", ["games"] = Games(("w1", 2)), ["player"] = PlayerJson(LabPlayer),
        })));
        Assert.Null(short1.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Walk)).Band.Strict);
    }

    [Fact]
    public void The_floor_seams_settle_32_u_crossed_and_384_u_dropped_at_a_walk_and_at_a_run_and_nothing_at_another_pace()
    {
        // games c3 and c3c (lab/RESULTS-c3c.md, "Seam ladder"; plan 13.88): every rung at each pace 4 of 4 over the two games
        var cal = ReadOrFail(File.ReadAllText(ShippedPath));
        const string id = "player.floor-seam";
        var e = cal.Entry(id);
        Assert.Equal(("band", (AccessFavours?)AccessFavours.Higher, "u"), (e.Status, e.Favours, e.Unit));
        foreach (var pace in new[] { AccessPace.Walk, AccessPace.Run })
        {
            var v = cal.ForScope(id, new AccessScopeClaim(Pace: pace));
            Assert.Equal(new AccessBand(383.998f, false, 31.998f, true), v.Band);
            Assert.Equal((pace, pace), (v.StrictScope?.Pace, v.GenerousScope?.Pace));
            Assert.Equal(((string?)null, (string?)null), (v.StrictHeldOpen, v.GenerousHeldOpen));
            foreach (var at in new[] { 0.098f, 0.498f, 0.998f, 1.998f, 3.998f, 7.998f, 15.998f, 23.998f, 31.998f, 383.998f })
            {
                var k = e.Counts.Single(c => c.At.Count == 1 && MathF.Abs(c.At[0] - at) < 1e-3f && c.Scope?.Pace == pace);
                Assert.Equal((at < 100 ? 4 : 0, 4), (k.Numerator, k.Denominator));
                Assert.Equal([("c3", 2), ("c3c", 2)], k.Games.Select(g => (g.Game, g.Trials)));
            }
            Assert.Single(e.Counts, c => c.At.Count == 0 && c.Scope?.Pace == pace && c.Numerator == 4);
        }
        // another pace: both ends open, naming the two paces its trials used
        foreach (var (pace, words) in new[] { (AccessPace.Sprint, "at a sprint"), (AccessPace.Standing, "from standing still") })
        {
            var v = cal.ForScope(id, new AccessScopeClaim(Pace: pace));
            Assert.Equal(new AccessBand(null, false, null, false), v.Band);
            Assert.Equal($"The strict end 31.998 u of '{Q("player.floor-seam")}' is open for this use: its trials were at a walk and at a run, and this use is {words}.", v.StrictHeldOpen);
            Assert.Equal($"The generous end 383.998 u of '{Q("player.floor-seam")}' is open for this use: its trials were at a walk and at a run, and this use is {words}.", v.GenerousHeldOpen);
        }
        // the walking dips are observations, never ends; the 0.35 u sheet radius is a recorded fixture fact, not an engine value
        Assert.Equal([7.998f, 15.998f, 23.998f, 31.998f], e.Observations.Where(o => o.Context.StartsWith("walk,", StringComparison.Ordinal)).Select(o => o.Low));
        Assert.All(e.Observations, o => Assert.EndsWith("an observation, not an end", o.Context, StringComparison.Ordinal));
        Assert.Contains("radius of 0.35 u as read from the mesh", e.Known, StringComparison.Ordinal);
        Assert.Contains("a recorded fact of this fixture, not a settled engine value", e.Known, StringComparison.Ordinal);
    }

    [Fact]
    public void The_60_u_step_counts_two_facts_per_attempt_and_a_jump_that_came_down_beyond_the_top_is_never_a_loss()
    {
        // games c3 and c3c re-read (lab/RESULTS-c3c-release-stop.md; plan 13.95 A as limited by 13.96 and corrected by 13.97)
        var cal = ReadOrFail(File.ReadAllText(ShippedPath));
        const string id = "player.jump.step-landing";
        var e = cal.Entry(id);
        Assert.Equal(new AccessSpan(60, 60), e.AppliesTo?.LedgeHeight);
        // each count: came to rest on the top (its own), rose above the top (a second fact), never merged
        // (the jumps of games c4a2 and c4b with the forward key let go early are counts of their own, at no value)
        var byDepth = e.Counts.Where(k => k.At.Count > 0).ToList();
        Assert.Equal((8, 10), (byDepth.Count, e.Counts.Count - byDepth.Count));
        var expected = new Dictionary<(float, AccessPace), (int Landed, int Rose)>
        {
            [(47.991f, AccessPace.Standing)] = (1, 4), [(47.991f, AccessPace.Run)] = (0, 4), [(63.988f, AccessPace.Standing)] = (4, 4), [(63.988f, AccessPace.Run)] = (1, 4),
            [(79.985f, AccessPace.Standing)] = (4, 4), [(79.985f, AccessPace.Run)] = (1, 4), [(127.977f, AccessPace.Standing)] = (4, 4), [(127.977f, AccessPace.Run)] = (1, 4),
        };
        foreach (var k in byDepth)
        {
            var (rest, rose) = expected[(k.At.Single(), k.Scope!.Pace!.Value)];
            Assert.Equal((rest, 4, "rose above the top over the top", rose), (k.Numerator, k.Denominator, k.AlsoCounted?.Outcome, k.AlsoCounted?.Numerator));
            Assert.Equal([("c3", 2), ("c3c", 2)], k.Games.Select(g => (g.Game, g.Trials)));
            Assert.Contains("a release request", k.Scope.Technique, StringComparison.Ordinal);
            Assert.DoesNotContain("released on top", k.Class, StringComparison.Ordinal);
            // a count is held open exactly when it is not one outcome of coming to rest, so no mixed count and no jump that came
            // down beyond the top settles anything
            Assert.Equal(rest < 4, k.HeldOpen is not null);
        }
        Assert.Empty(e.Counts.Where(k => k.Class.Contains("under a roof", StringComparison.Ordinal)));
        // standing: the strict end 64 u with its scope; the generous end open, never a loss
        var standing = cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Standing, LedgeHeight: 60));
        Assert.Equal(((float?)64f, true, (string?)null), (standing.Band.Strict, standing.Band.StrictInclusive, standing.StrictHeldOpen));
        Assert.Equal((new AccessSpan(112, 112), AccessPace.Standing), (standing.StrictScope?.Start, standing.StrictScope?.Pace));
        Assert.Null(standing.Band.Generous);
        Assert.StartsWith($"The generous end 47.991 u of '{Q("player.jump.step-landing")}' is open for verdicts. No count of this row is a 'the player cannot get onto this top'", standing.GenerousHeldOpen, StringComparison.Ordinal);
        Assert.EndsWith("the test held the forward key until the player was past the top; shorter presses are counts of their own (games c4a2 and c4b).", standing.GenerousHeldOpen, StringComparison.Ordinal);
        // running: both ends open; the reader names, per depth, what the running jumps did
        var running = cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Run, LedgeHeight: 60));
        Assert.Equal(new AccessBand(null, false, null, false), running.Band);
        const string press = "the test held the forward key until the player was past the top; shorter presses are counts of their own (games c4a2 and c4b).";
        Assert.Equal($"The strict end 64 u of '{Q("player.jump.step-landing")}' is open for this use: its trials were from standing still, and this use is at a run."
                     + " At a run onto a top 47.991 u deep the measured jumps rose above the top 4 of 4 and came to rest on it 0 of 4 over games c3 and c3c, each coming down beyond its far edge, which is never a 'the player cannot get up here'; whether the player can stop on that top at a run is open: " + press
                     + " At a run onto a top 63.988 u deep the measured jumps rose above the top 4 of 4 and came to rest on it 1 of 4 over games c3 and c3c, so whether the player can stop on that top at a run is open: " + press
                     + " At a run onto a top 79.985 u deep the measured jumps rose above the top 4 of 4 and came to rest on it 1 of 4 over games c3 and c3c, so whether the player can stop on that top at a run is open: " + press
                     + " At a run onto a top 127.977 u deep the measured jumps rose above the top 4 of 4 and came to rest on it 1 of 4 over games c3 and c3c, so whether the player can stop on that top at a run is open: " + press
                     + " " + Assert.Single(e.Counts, k => k.At.Count == 0 && k.HeldOpen is not null).HeldOpen,
                     running.StrictHeldOpen);
        // the generous end is open at any pace for the row's own reason; each pace also reads what its own held-open counts showed
        string rowReason = cal.ForScope(id, new AccessScopeClaim(TopDepth: 63.988f, LedgeHeight: 60)).GenerousHeldOpen!;
        foreach (var (v, pace, n) in new[] { (standing, AccessPace.Standing, 1), (running, AccessPace.Run, 5) })
        {
            var held = e.Counts.Where(k => k.HeldOpen is not null && k.Scope!.Pace == pace).Select(k => " " + k.HeldOpen).ToList();
            Assert.Equal(n, held.Count);
            Assert.Equal(rowReason + string.Concat(held), v.GenerousHeldOpen);
        }
        Assert.Null(cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Standing, LedgeHeight: 64)).Band.Strict);
        Assert.Null(cal.ForVerdict(id).Band.Strict);
        // game c1 released the key by time: observations of one game, joining no count
        Assert.Equal(16, e.Observations.Count(o => o.Context.StartsWith("game c1,", StringComparison.Ordinal) && o.Context.Contains("one game, so it settles nothing alone", StringComparison.Ordinal)));
    }

    [Fact]
    public void Under_a_roof_over_the_60_u_step_207_65_u_settles_a_standing_jump_and_the_lower_roofs_give_no_loss()
    {
        // plan 13.95 rulings 1 and 4 with Codex's limit (13.96): "never rose above the top" says only that the measured jumps did not
        var cal = ReadOrFail(File.ReadAllText(ShippedPath));
        const string id = "player.jump.step-roof";
        var e = cal.Entry(id);
        Assert.Equal(("band", (AccessFavours?)AccessFavours.Lower, new AccessSpan(60, 60)), (e.Status, e.Favours, e.AppliesTo?.LedgeHeight));
        Assert.Equal([223.65f, 223.65f, 207.65f, 207.65f, 191.65f, 191.65f, 175.65f, 175.65f], e.Counts.Select(k => k.At.Single()));
        Assert.Equal([4, 0, 4, 4, 0, 0, 0, 0], e.Counts.Select(k => k.Numerator));
        Assert.Equal([4, 4, 4, 4, 0, 0, 0, 0], e.Counts.Select(k => k.AlsoCounted!.Numerator));
        Assert.All(e.Counts, k => Assert.Equal([("c3", 2), ("c3c", 2)], k.Games.Select(g => (g.Game, g.Trials))));
        static bool Credited(AccessVerdictBand v, float roof) => v.Band.Strict is { } s && roof >= s;
        static bool Lost(AccessVerdictBand v, float roof) => v.Band.Generous is { } g && roof <= g;
        // standing: 207.65 u settled with its scope; the strict pass credits nothing lower
        var standing = cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Standing, TopDepth: 63.988f, LedgeHeight: 60));
        Assert.Equal(((float?)207.65f, true, AccessPace.Standing), (standing.Band.Strict, standing.Band.StrictInclusive, standing.StrictScope?.Pace));
        Assert.True(Credited(standing, 207.65f) && Credited(standing, 223.65f));
        Assert.False(Credited(standing, 191.65f) || Credited(standing, 175.65f) || Credited(standing, 200f));
        // the lower roofs give no loss at either pace: a jump that was not measured remains open
        var running = cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Run, TopDepth: 63.988f, LedgeHeight: 60));
        foreach (var v in new[] { standing, running })
        {
            Assert.False(Lost(v, 191.65f) || Lost(v, 175.65f) || Lost(v, 200f));
            Assert.StartsWith($"The generous end 191.65 u of '{Q("player.jump.step-roof")}' is open for verdicts. Under roofs 191.65 and 175.65 u above the placed feet the measured jumps", v.GenerousHeldOpen, StringComparison.Ordinal);
            Assert.Contains("never rose above the top", v.GenerousHeldOpen, StringComparison.Ordinal);
            Assert.Contains("a jump that was not measured remains open, so these counts give no 'the player cannot get up here'", v.GenerousHeldOpen, StringComparison.Ordinal);
        }
        // running: no roof height is settled, and the reader says what the running jumps did under each roof
        Assert.Null(running.Band.Strict);
        Assert.False(Credited(running, 207.65f) || Credited(running, 300f));
        Assert.Equal($"The strict end 207.65 u of '{Q("player.jump.step-roof")}' is open for this use: its trials were from standing still, and this use is at a run."
                     + " At a run the measured jumps came to rest on the 64 u deep top under a roof 207.65 u above the placed feet 4 of 4, and under a roof 223.65 u rose above the top 4 of 4 and came down beyond it, over games c3 and c3c, so no roof height is settled for a running jump: the test held the forward key until the player was past the top; a shorter press was not measured."
                     + " Under a roof 191.65 u above the placed feet the measured jumps (this run-up from 464 u, the default body, this press) never rose above the top, 0 of 4 over games c3 and c3c; a jump that was not measured remains open, so this is no 'the player cannot get up here'."
                     + " Under a roof 175.65 u above the placed feet the measured jumps (this run-up from 464 u, the default body, this press) never rose above the top, 0 of 4 over games c3 and c3c; a jump that was not measured remains open, so this is no 'the player cannot get up here'.",
                     running.StrictHeldOpen);
        // the 142.35 u relation: three observations that lend no end; a ledge not measured reads open
        Assert.Equal([207.65f, 191.65f, 175.65f], e.Observations.Select(o => o.Low));
        Assert.All(e.Observations, o => Assert.Contains("the roof's underside less 142.35 u", o.Context, StringComparison.Ordinal));
        Assert.All(e.Observations, o => Assert.Contains("lends no end to any other roof or ledge height", o.Context, StringComparison.Ordinal));
        var on64 = cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Standing, TopDepth: 63.988f, LedgeHeight: 64));
        Assert.Equal(new AccessBand(null, false, null, false), on64.Band);
        Assert.Contains("hold only for a jump onto a ledge 60 u high", on64.StrictHeldOpen, StringComparison.Ordinal);
        Assert.Equal(new AccessBand(null, false, null, false), cal.ForVerdict(id).Band);
        // the ceiling row stays the 64 u ledge's: a 60 u step reads it open
        Assert.Null(cal.ForScope(AccessBehaviours.PlayerJumpCeiling, new AccessScopeClaim(Pace: AccessPace.Run, LedgeHeight: 60)).Band.Strict);
    }

    [Fact]
    public void No_count_rests_on_a_window_across_a_release_or_on_a_released_on_top_reading()
    {
        // plan 13.97 rulings 1 and 2, 13.98: c1 P4bS46#1 and b3 ActP6eSprG128#2 have no calibration use, and nothing is concluded
        // from the scorer's "released on top" (a release request)
        var cal = ReadOrFail(File.ReadAllText(ShippedPath));
        foreach (var e in cal.Entries.Values)
        {
            foreach (var k in e.Counts)
                foreach (var text in new[] { k.Class, k.Scope?.Technique ?? "", k.HeldOpen ?? "" })
                {
                    Assert.DoesNotContain("P4bS46#1", text, StringComparison.Ordinal);
                    Assert.DoesNotContain("ActP6eSprG128#2", text, StringComparison.Ordinal);
                    Assert.DoesNotContain("released on top", text, StringComparison.Ordinal);
                }
            Assert.All(e.Observations, o => Assert.DoesNotContain("P4bS46#1", o.Context, StringComparison.Ordinal));
            Assert.All(e.Observations, o => Assert.DoesNotContain("ActP6eSprG128#2", o.Context, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Games_c3_and_c3c_add_their_112_u_landings_their_head_room_walks_and_the_blocked_side()
    {
        // plan 13.88: c3's attempts count re-scored where c3c passes its controls and agrees
        var cal = AccessCalibration.ReadFile(ShippedPath);
        AccessCount At(string id, float v) => cal.Entry(id).Counts.Single(c => c.At.SequenceEqual([v]) && c.Scope is not null);
        var l112 = At(AccessBehaviours.PlayerJumpStandingHeight, 112);
        Assert.Equal((8, 8), (l112.Numerator, l112.Denominator));
        Assert.Equal([("c1", 4), ("c3", 2), ("c3c", 2)], l112.Games.Select(g => (g.Game, g.Trials)));
        Assert.Contains("c3 re-scored after the game with the corrected control", l112.Class, StringComparison.Ordinal);
        Assert.Equal(64f, Settled(cal, AccessBehaviours.PlayerJumpStandingHeight).Band.Strict);
        var h148 = At(AccessBehaviours.PlayerBodyHeight, 148);
        Assert.Equal((8, 8), (h148.Numerator, h148.Denominator));
        var h142 = At(AccessBehaviours.PlayerBodyHeight, 142);
        Assert.Equal((5, 6), (h142.Numerator, h142.Denominator));
        Assert.Equal([("c1", 2), ("c3", 2), ("c3c", 2)], h142.Games.Select(g => (g.Game, g.Trials)));
        Assert.Contains("a frequency and never one outcome", h142.Class, StringComparison.Ordinal);
        Assert.Equal(new AccessBand(140, false, 144, true), cal.ForVerdict(AccessBehaviours.PlayerBodyHeight).Band);
        // item 8: counts with no value of R, so the side reach's ends and condition stay as they were
        var reach = cal.Entry(AccessBehaviours.PlayerPickSideReach);
        var bs = reach.Counts.Where(c => c.Class.StartsWith("blocked side", StringComparison.Ordinal)).ToList();
        Assert.Equal(8, bs.Count);
        Assert.All(bs, c => Assert.Empty(c.At));
        Assert.Equal(5, bs.Count(c => c.Class.EndsWith("not cut", StringComparison.Ordinal) && c.Numerator == 4 && c.Denominator == 4));
        Assert.Single(bs, c => c.Class.EndsWith("no side reach here", StringComparison.Ordinal) && c.Numerator == 0);
        Assert.Contains(AccessScopeConditions.AimLineToBodyUnobstructed, reach.AppliesTo!.Conditions);
    }

    [Fact]
    public void No_row_gives_or_lends_a_loss_where_the_only_failing_evidence_is_an_overshoot()
    {
        // plan 13.104 point 8: "The overshoot alone cannot justify a lost approach warning." Across the whole shipped file: a
        // count in which attempts rose above a top and came down beyond it without resting settles no end, and no generous end
        // (the "cannot get onto this top" end) of such a row is settled, at any pace
        var cal = AccessCalibration.ReadFile(ShippedPath);
        var overshot = cal.Entries.Values.SelectMany(e => e.Counts.Where(k => k.AlsoCounted is { } a && a.Outcome.Contains("rose above the top", StringComparison.Ordinal)
                                                                               && a.Numerator > k.Numerator).Select(k => (e.Id, Count: k))).ToList();
        Assert.True(overshot.Count >= 6, $"only {overshot.Count} counts record an overshoot");
        Assert.All(overshot, x => Assert.False(x.Count.HeldOpen is null, $"{x.Id}: '{x.Count.Class}' could settle an end"));
        foreach (var id in overshot.Select(x => x.Id).Distinct())
        {
            var e = cal.Entry(id);
            float? ledge = e.AppliesTo?.LedgeHeight?.Low;
            foreach (var pace in new AccessPace?[] { null, AccessPace.Standing, AccessPace.Run, AccessPace.Walk, AccessPace.Sprint })
            {
                var v = cal.ForScope(id, new AccessScopeClaim(LedgeHeight: ledge, Pace: pace));
                Assert.True(v.Band.Generous is null, $"{id} at {pace}: a generous end {v.Band.Generous} is settled");
                Assert.DoesNotContain(v.GenerousSettledBy, s => overshot.Any(x => x.Id == id && ReferenceEquals(x.Count.Scope, s)));
            }
        }
    }

    [Fact]
    public void A_caller_at_a_pace_reads_what_each_held_open_count_at_that_pace_showed_on_an_end_already_open()
    {
        // reviewer, turn 13 item 5 point 1: where a count at the caller's pace is held open and the end it bears on is already open
        // (kept open by the row), the caller still reads the count's sentence on that side, after the row's own reason
        var cal = AccessCalibration.ReadFile(ShippedPath);
        int checkedSides = 0;
        foreach (var id in new[] { AccessBehaviours.PlayerJumpStepLanding, AccessBehaviours.PlayerJumpStepRoof })
        {
            var e = cal.Entry(id);
            var plain = cal.ForScope(id, new AccessScopeClaim(TopDepth: 63.988f, LedgeHeight: 60));
            Assert.Null(plain.Band.Generous);
            foreach (var pace in new[] { AccessPace.Run, AccessPace.Standing })
            {
                var held = e.Counts.Where(k => k.HeldOpen is not null && k.Scope?.Pace == pace).Select(k => k.HeldOpen!).Distinct().ToList();
                Assert.NotEmpty(held);
                var v = cal.ForScope(id, new AccessScopeClaim(TopDepth: 63.988f, LedgeHeight: 60, Pace: pace));
                Assert.Null(v.Band.Generous);
                Assert.StartsWith(plain.GenerousHeldOpen!, v.GenerousHeldOpen);
                foreach (var h in held) { Assert.Contains(h, v.GenerousHeldOpen, StringComparison.Ordinal); checkedSides++; }
                // each sentence once
                foreach (var h in held) Assert.Equal(v.GenerousHeldOpen!.IndexOf(h, StringComparison.Ordinal), v.GenerousHeldOpen.LastIndexOf(h, StringComparison.Ordinal));
            }
        }
        Assert.True(checkedSides >= 6, $"only {checkedSides} held sentences were checked");
        // a caller stating no pace reads the row's own reason alone, as before
        var none = cal.ForScope(AccessBehaviours.PlayerJumpStepLanding, new AccessScopeClaim(TopDepth: 63.988f, LedgeHeight: 60));
        Assert.Equal(cal.Entry(AccessBehaviours.PlayerJumpStepLanding).ScopedVerdict.GenerousHeldOpen, none.GenerousHeldOpen);
        Assert.All(cal.Entry(AccessBehaviours.PlayerJumpStepLanding).Counts.Where(k => k.HeldOpen is not null),
                   k => Assert.DoesNotContain(k.HeldOpen!, none.GenerousHeldOpen, StringComparison.Ordinal));
    }

    /// <summary>The words a sentence names a shipped row by: what it measures.</summary>
    static string Q(string id) => ShippedWords.Value.Entry(id).Quantity;
    static readonly Lazy<AccessCalibration> ShippedWords = new(() => AccessCalibration.ReadFile(ShippedPath));

    [Fact]
    public void Every_sentence_a_caller_reads_for_an_open_end_names_no_row_id_and_no_file_field()
    {
        // reviewer, turn 13 item 5 point 2: the reason must survive to what a report shows, so it is in the modder's words
        var cal = AccessCalibration.ReadFile(ShippedPath);
        var ids = cal.Entries.Keys.ToList();
        var camel = new System.Text.RegularExpressions.Regex(@"\b[a-z]+[A-Z][A-Za-z]*\b");
        var other = LadderNpc with { OwnHeight = 1.7f };
        var claims = new List<AccessScopeClaim> { new() };
        foreach (var pace in Enum.GetValues<AccessPace>()) claims.Add(new(Pace: pace));
        int read = 0;
        void Check(string where, string? s)
        {
            if (s is null) return;
            read++;
            foreach (var id in ids) Assert.False(s.Contains(id, StringComparison.Ordinal), $"{where} names the row id '{id}': {s}");
            Assert.False(camel.IsMatch(s), $"{where} names a field '{camel.Match(s).Value}': {s}");
        }
        void CheckBand(string where, AccessVerdictBand v)
        {
            Check(where + " generous", v.GenerousHeldOpen); Check(where + " strict", v.StrictHeldOpen); Check(where + " player", v.PlayerBody);
            foreach (var m in v.MoreStrict) Check(where + " other strict", m.HeldOpen);
        }
        foreach (var e in cal.Entries.Values)
        {
            CheckBand(e.Id + " verdict", e.Verdict); CheckBand(e.Id + " scoped", e.ScopedVerdict); Check(e.Id + " player", e.PlayerBody);
            foreach (var b in e.BodyVerdicts) CheckBand(e.Id + " body", b.Verdict);
            foreach (var m in e.MoreStrict) Check(e.Id + " other strict", m.HeldOpen);
            float? ledge = e.AppliesTo?.LedgeHeight?.Low;
            var bodies = e.AppliesTo?.Actors ?? [];
            foreach (var c in claims)
            {
                foreach (var claim in new[] { c, c with { LedgeHeight = ledge }, c with { LedgeHeight = 500 }, c with { Actor = other }, c with { Actor = other with { Gait = AccessGait.Run } },
                                              c with { LedgeHeight = ledge, Player = LabPlayer with { Scale = 0.9f } }, c with { LedgeHeight = ledge, Player = LabPlayer }, c with { Layer = "SKYL_CLUTTER" }, c with { Value = 128 }, c with { Value = 138, LedgeHeight = 60, TopDepth = 63.988f }, c with { Value = 146, LedgeHeight = 32, TopDepth = 768 } })
                    CheckBand($"{e.Id} for {claim}", cal.ForScope(e.Id, claim));
                foreach (var a in bodies)
                    foreach (var g in Enum.GetValues<AccessGait>())
                        CheckBand($"{e.Id} for {a with { Gait = g }}", cal.ForScope(e.Id, c with { Actor = a with { Gait = g }, Holds = e.AppliesTo!.Conditions.ToHashSet() }));
            }
        }
        Assert.True(read > 500, $"only {read} sentences were read");
        // pins: the row is named by what it measures
        var roof = cal.ForScope(AccessBehaviours.PlayerJumpStepRoof, new AccessScopeClaim(TopDepth: 63.988f, LedgeHeight: 60, Pace: AccessPace.Run));
        Assert.StartsWith($"The strict end 207.65 u of '{cal.Entry(AccessBehaviours.PlayerJumpStepRoof).Quantity}' is open for this use", roof.StrictHeldOpen);
        var corridor = cal.ForScope(AccessBehaviours.NpcCorridorGap, new AccessScopeClaim());
        Assert.StartsWith("The ends of 'the narrowest opening in a flat-faced wall 32 u deep that a walking NPC passes through, approaching on its centre line' hold only", corridor.GenerousHeldOpen);
    }

    [Fact]
    public void The_corridor_conclusion_holds_only_with_its_centre_line_wall_depth_body_and_walk_each_established()
    {
        // reviewer, turn 13 item 5 point 3: 44 u blocks and 48 u passes only for the standard body walking on the opening's centre
        // line through a flat-faced wall 32 u deep; each condition missing or different reads open, saying which
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.NpcCorridorGap;
        var nord = new AccessActorScope(AccessNpcBodyKind.Adult, 1.03f, 1.0f, 1.0f, AccessUnderside.Flat, AccessGait.Walk) { Race = NordRace, RaceName = "NordRace", Sex = AccessNpcSex.Male };
        var both = new HashSet<string>(StringComparer.Ordinal) { AccessScopeConditions.ApproachOnCentreLine, AccessScopeConditions.FlatWall32Deep };
        var settled = new AccessBand(44, false, 48, true);
        var open = new AccessBand(null, false, null, false);
        string name = $"'{cal.Entry(id).Quantity}'";
        Assert.Equal(settled, cal.ForScope(id, new AccessScopeClaim(nord, Holds: both, Pace: AccessPace.Walk)).Band);
        // no pace stated: open at both ends, though the body's gait is a walk (coordinator, turn 14 item 11a)
        var noPace = cal.ForScope(id, new AccessScopeClaim(nord, Holds: both));
        Assert.Equal(open, noPace.Band);
        Assert.Equal($"The strict end 48 u of {name} is open for this use: the pace was not stated, and its trials were at a walk.", noPace.StrictHeldOpen);
        Assert.Equal($"The generous end 44 u of {name} is open for this use: the pace was not stated, and its trials were at a walk.", noPace.GenerousHeldOpen);
        foreach (var (gait, words) in new[] { (AccessGait.Run, "at a run"), (AccessGait.Fight, "while fighting") })
        {
            var v = cal.ForScope(id, new AccessScopeClaim(nord with { Gait = gait }, Holds: both));
            Assert.Equal(open, v.Band);
            Assert.Equal($"The ends of {name} were measured on walking NPCs only; an NPC {words} was not measured, so neither end is settled for it.",
                         v.StrictHeldOpen);
            Assert.Equal(v.StrictHeldOpen, v.GenerousHeldOpen);
        }
        // nothing stated: no body, so neither end
        var nothing = cal.ForScope(id, new AccessScopeClaim());
        Assert.Equal(open, nothing.Band);
        Assert.Contains("this NPC's body was not measured", nothing.StrictHeldOpen, StringComparison.Ordinal);
        Assert.Equal(open, cal.ForVerdict(id).Band);
        // a pace other than the walk, with the walking body
        foreach (var pace in new[] { AccessPace.Run, AccessPace.Sprint, AccessPace.Standing })
        {
            var v = cal.ForScope(id, new AccessScopeClaim(nord, Holds: both, Pace: pace));
            Assert.Equal(open, v.Band);
            Assert.StartsWith($"The strict end 48 u of {name} is open for this use: its trials were at a walk, and this use is ", v.StrictHeldOpen);
            Assert.StartsWith($"The generous end 44 u of {name} is open for this use: its trials were at a walk, and this use is ", v.GenerousHeldOpen);
        }
        // the centre line or the 32 u wall not established (another wall depth is a wall this condition does not hold for), with
        // or without a pace
        foreach (var pace in new AccessPace?[] { null, AccessPace.Walk })
        {
            foreach (var (holds, missing) in new[] { (new[] { AccessScopeConditions.FlatWall32Deep }, AccessScopeConditions.ApproachOnCentreLine),
                                                      (new[] { AccessScopeConditions.ApproachOnCentreLine }, AccessScopeConditions.FlatWall32Deep),
                                                      (Array.Empty<string>(), AccessScopeConditions.ApproachOnCentreLine) })
            {
                var v = cal.ForScope(id, new AccessScopeClaim(nord, Holds: holds.ToHashSet(StringComparer.Ordinal), Pace: pace));
                Assert.Equal(open, v.Band);
                Assert.Equal($"The ends of {name} hold only under the condition of its trials '{missing}'; that was not stated for this use, so neither end is settled for it.", v.StrictHeldOpen);
            }
            Assert.Equal(open, cal.ForScope(id, new AccessScopeClaim(nord, Pace: pace)).Band);
            // another body, at a walk or with no pace
            foreach (var body in new[] { nord with { OwnHeight = 1.3f }, nord with { OwnHeight = 0.9f }, nord with { PlacedScale = 1.3f }, nord with { RaceHeight = 1.0f },
                                         nord with { Body = AccessNpcBodyKind.Child }, nord with { Body = AccessNpcBodyKind.Creature }, nord with { Underside = AccessUnderside.Round } })
            {
                var v = cal.ForScope(id, new AccessScopeClaim(body, Holds: both, Pace: pace));
                Assert.Equal(open, v.Band);
                Assert.Equal($"The ends of {name} hold only for the NPC body its trials measured (", v.StrictHeldOpen![..($"The ends of {name} hold only for the NPC body its trials measured (").Length]);
                Assert.EndsWith("; this NPC's body was not measured, so neither end is settled for it.", v.StrictHeldOpen);
            }
        }
    }
}
