using System.Numerics;
using System.Text.Json;
using Xunit;

namespace SkyWright.Engine.Tests;

/// <summary>Known answers for the lighting check (<see cref="LightCheck"/>, <see cref="LightCheckSceneIndex"/>): each case builds the four
/// arrangements of one scene by hand (D the dependencies, S the selection over them, R the rest over them, C the combination) and names
/// the wrong answer it rejects. Case ids follow the Gate B plan (run folder C:/hc-runs/2026-11-26-lighting-check, GATE-A.md section 8 and
/// GATE-A-REVIEW.md's findings).</summary>
[Trait("tier", "unit")]
public sealed class LightCheckTests
{
    const string Base = "Skyrim.esm", Sel = "SelMod.esp", RestB = "RestB.esp", RestC = "RestC.esp";
    const string Scene = "TestCell";

    static LightCheckSides Sides() => new(
        new Dictionary<string, LightSide> { [Base] = LightSide.Base, [Sel] = LightSide.Selection, [RestB] = LightSide.Rest, [RestC] = LightSide.Rest },
        new Dictionary<string, string> { [Sel] = "Selected Mod", [RestB] = "Rest Mod B", [RestC] = "Rest Mod C" });

    static LightCheckReading D() => new(new[] { Base });
    static LightCheckReading S() => new(new[] { Base, Sel });
    static LightCheckReading R() => new(new[] { Base, RestC, RestB });
    static LightCheckReading C() => new(new[] { Base, Sel, RestC, RestB });

    /// <summary>Each of these plugins changed the reference (a plugin that only copies a record is left out by the reader).</summary>
    static LightCheckChange[] Changed(IEnumerable<string> plugins, LightCheckEdit what = LightCheckEdit.Any) => plugins.Select(p => new LightCheckChange(p, what)).ToArray();

    static string K(int id, string plugin) => $"{id:X6}:{plugin}";

    /// <summary>A candle: a Static whose one emissive part (2 u box) sits 10 u above where it stands.</summary>
    static LightCheckRef Candle(string key, Vector3 at, bool on = true, bool deleted = false, params string[] touchers) =>
        new(key, "Static", "CandleHornTable01", true, at, 1, on && !deleted)
        {
            Deleted = deleted, Obnd = new Vector3(10, 10, 20), Changes = Changed(touchers.Length > 0 ? touchers : new[] { LightCheck.PluginOf(key) }),
            Emitters = new[] { new LightCheckEmitter("Flame", "emissive", 0.5, at + new Vector3(-1, -1, 9), new Vector3(2, 0, 0), new Vector3(0, 2, 0), new Vector3(0, 0, 2)) },
        };

    static LightCheckRef Solid(string key, Vector3 at, bool on = true, params string[] touchers) =>
        new(key, "Static", "WallStone01", true, at, 1, on) { Obnd = new Vector3(200, 20, 200), Changes = Changed(touchers.Length > 0 ? touchers : new[] { LightCheck.PluginOf(key) }) };

    /// <summary>Add a light to a reading: its reference (model-less) and its light reading (by default in an open room: 60 front hits).</summary>
    static LightCheckReading Light(LightCheckReading a, string key, Vector3 at, bool enabled = true, FacingResult? facing = null, double lit = 100,
                                   float radius = 256, string[]? touchers = null, IReadOnlyDictionary<string, int>? back = null,
                                   IReadOnlyDictionary<string, double>? litBy = null)
    {
        a.Add(new LightCheckRef(key, "Light", "TestLight01", false, at, 1, enabled) { Changes = Changed(touchers ?? new[] { LightCheck.PluginOf(key) }) });
        a.Add(new LightCheckLight(key, "TestLight01", enabled, at, radius, false)
        {
            Facing = facing ?? new FacingResult(64, 60, 0, 4), Lit = lit, BackByRef = back ?? new Dictionary<string, int>(),
            LitByRef = litBy ?? new Dictionary<string, double>(),
        });
        return a;
    }

    static LightCheckSceneResult Eval(LightCheckReading d, LightCheckReading s, LightCheckReading r, LightCheckReading c, bool exterior = false)
    {
        var full = LightCheck.Evaluate(Scene, exterior, d, s, r, c, Sides());
        LightCheckReading Decisions(LightCheckReading input, LightCheckMeasurementRequest request)
        {
            var output = new LightCheckReading(input.Plugins) { LlfInstalled = input.LlfInstalled };
            output.SurfaceGaps.AddRange(input.SurfaceGaps);
            foreach (var (owner, by) in input.Ground) output.Ground[owner] = by;
            output.Swapped.UnionWith(input.Swapped);
            foreach (var reference in input.Refs.Values) output.Add(reference);
            foreach (var shape in input.Shapes.Values) output.Add(shape);
            foreach (var l in input.Lights.Values)
            {
                bool facing = request.NeedsFacing(l.Key);
                bool areas = request.NeedsAreas(l.Key) || (facing && l.Facing is { Front: 0, Back: 0 } && l.Lit + l.Leak == 0);
                output.Add(l with
                {
                    Facing = facing ? l.Facing : null,
                    BackByRef = facing ? l.BackByRef : new Dictionary<string, int>(),
                    ReceiverPresent = facing ? l.Lit + l.Leak != 0 : null,
                    AreasMeasured = areas,
                    Lit = areas ? l.Lit : 0, Leak = areas ? l.Leak : 0,
                    LitByRef = areas ? l.LitByRef : new Dictionary<string, double>(),
                });
            }
            return output;
        }
        var combined = Decisions(c, LightCheckMeasurementRequest.Decisions(facingKeys: c.Lights.Values.Where(l => l.Subject).Select(l => l.Key)));
        var decisions = LightCheck.Evaluate(Scene, exterior,
            Decisions(d, LightCheck.CounterfactualMeasurements(combined, Sides(), LightSide.Base)),
            Decisions(s, LightCheck.CounterfactualMeasurements(combined, Sides(), LightSide.Selection)),
            Decisions(r, LightCheck.CounterfactualMeasurements(combined, Sides(), LightSide.Rest)), combined, Sides());
        var json = new JsonSerializerOptions { IncludeFields = true };
        Assert.Equal(JsonSerializer.Serialize(full, json), JsonSerializer.Serialize(decisions, json));
        return full;
    }

    static List<LightCheckRow> Rows(LightCheckSceneResult res, string cls) => res.Rows.Where(x => x.Class == cls).ToList();

    // ---------------------------------------------------------------- a light left with no fixture

    static readonly Vector3 At0 = Vector3.Zero, Above = new(0, 0, 20);

    [Fact]
    public void KP1_other_side_removes_the_candle_lists_the_light_and_names_that_mod()
    {
        // rejects: a host looked for in the combination (where the candle is gone, so the light reads free-standing and no row)
        string candle = K(0x801, Base), light = K(0x802, Sel);
        var d = D().Add(Candle(candle, At0));
        var s = Light(S().Add(Candle(candle, At0)), light, Above);
        var r = R().Add(Candle(candle, At0, deleted: true, touchers: new[] { Base, RestB }));
        var c = Light(C().Add(Candle(candle, At0, deleted: true, touchers: new[] { Base, RestB })), light, Above);
        var rows = Rows(Eval(d, s, r, c), LightCheck.LightNoFixture);
        var row = Assert.Single(rows);
        Assert.Equal("listed", row.Verdict);
        Assert.Equal(light, row.Subject);
        Assert.Equal(candle, row.Fixture);
        Assert.Equal(new LightCheckMod("Selected Mod", Sel), row.SubjectMod);
        Assert.Equal(new LightCheckMod("Rest Mod B", RestB), Assert.Single(row.OtherMods));
        Assert.Contains("Rest Mod B removes", row.Summary);
        Assert.DoesNotContain("nothing burns", row.Summary);
        Assert.Equal(At0, row.FixtureAt);   // the view marks where the removed candle stood
    }

    [Fact]
    public void Disabled_fixture_has_no_current_distance_or_claim_about_visible_flames()
    {
        string candle = K(0x801, Base), light = K(0x802, Sel);
        var disabled = Candle(candle, At0, on: false, touchers: new[] { Base, RestB });
        var row = Assert.Single(Rows(Eval(D().Add(Candle(candle, At0)), Light(S().Add(Candle(candle, At0)), light, Above),
            R().Add(disabled), Light(C().Add(disabled), light, Above)), LightCheck.LightNoFixture));
        Assert.Equal("listed", row.Verdict);
        Assert.Equal(RestB, Assert.Single(row.OtherMods).Plugin);
        Assert.Null(row.Readings["distanceCombined"]);
        Assert.Contains("Rest Mod B disables", row.Summary);
        Assert.DoesNotContain("units", row.Summary);
        Assert.DoesNotContain("nothing burns", row.Summary);
    }

    [Theory]
    [InlineData(63.99f, false)]
    [InlineData(64f, false)]
    [InlineData(64.01f, true)]
    [InlineData(70f, true)]
    [InlineData(102f, true)]
    [InlineData(299.99f, true)]
    [InlineData(300f, true)]
    [InlineData(300.01f, true)]
    public void Host_radius_includes_the_boundary_and_uses_the_emitting_box(float gap, bool listed)
    {
        string candle = K(0x801, Base), light = K(0x802, Sel);
        // The emitter spans x = centre ± 1. The light is level with its centre.
        var at = new Vector3(0, 0, 10);
        var moved = Candle(candle, new Vector3(gap + 1, 0, 0), touchers: new[] { Base, RestB });
        var own = Light(S().Add(Candle(candle, At0)), light, at);
        var combined = Light(C().Add(moved), light, at);
        var rows = Rows(Eval(D().Add(Candle(candle, At0)), own, R().Add(moved), combined), LightCheck.LightNoFixture);
        Assert.Equal(listed ? 1 : 0, rows.Count);
        var distance = Assert.IsType<double>(LightCheck.Stranded(light, own, combined).DistHere);
        Assert.Equal(gap, distance, 4);
        Assert.False(LightCheck.Stranded(light, own, combined, new LightCheckOptions(distance)).Positive);
        Assert.True(LightCheck.Stranded(light, own, combined, new LightCheckOptions(distance - .001)).Positive);
        if (listed)
        {
            var row = Assert.Single(rows);
            Assert.Equal("listed", row.Verdict);
            Assert.Equal("fixture", row.Readings["moved"]);
            Assert.DoesNotContain("nothing burns", row.Summary);
            Assert.Contains("units apart", row.Summary);
            if (gap < 64.5f) Assert.Contains("just over 64 units apart", row.Summary);
        }
    }

    [Fact]
    public void KP1_rest_holds_two_mods_and_names_only_the_one_whose_record_removed_the_candle()
    {
        // finding 6; rejects: naming the first other-side mod with a record of the candle (Rest Mod C's identical copy, which changes nothing)
        string candle = K(0x801, Base), light = K(0x802, Sel);
        var gone = new[] { Base, RestC, RestB };
        var d = D().Add(Candle(candle, At0));
        var s = Light(S().Add(Candle(candle, At0)), light, Above);
        var r = R().Add(Candle(candle, At0, deleted: true, touchers: gone));
        var c = Light(C().Add(Candle(candle, At0, deleted: true, touchers: gone)), light, Above);
        var row = Assert.Single(Rows(Eval(d, s, r, c), LightCheck.LightNoFixture));
        Assert.Equal(RestB, Assert.Single(row.OtherMods).Plugin);
    }

    [Fact]
    public void KP1m_the_other_side_moves_the_candle_away_and_the_row_says_the_candle_moved()
    {
        // Gate B review finding 2 (the fixture half); rejects: a row that names no mod, or says the light moved, when the candle did
        string candle = K(0x801, Base), light = K(0x802, Sel);
        var away = new Vector3(300, 0, 0);
        var d = D().Add(Candle(candle, At0));
        var s = Light(S().Add(Candle(candle, At0)), light, Above);
        var r = R().Add(Candle(candle, away, touchers: new[] { Base, RestB }));
        var c = Light(C().Add(Candle(candle, away, touchers: new[] { Base, RestB })), light, Above);
        var row = Assert.Single(Rows(Eval(d, s, r, c), LightCheck.LightNoFixture));
        Assert.Equal("listed", row.Verdict);
        Assert.Equal(new LightCheckMod("Rest Mod B", RestB), Assert.Single(row.OtherMods));
        Assert.Contains("which Rest Mod B moves", row.Summary);
        Assert.DoesNotContain("another mod", row.Summary);
        Assert.DoesNotContain("moves the light", row.Summary);
        Assert.Equal("fixture", row.Readings.GetValueOrDefault("moved"));
        Assert.Contains("The light and the nearest emitting part of the fixture are 299 units apart.", row.Summary);
        Assert.DoesNotContain("nothing burns", row.Summary);
        Assert.DoesNotContain("units away", Assert.IsType<string>(row.Readings["fixtureClause"]));
    }

    [Fact]
    public void KP1m_the_other_side_moves_the_light_away_from_its_candle_and_the_row_says_the_light_moved()
    {
        // Gate B review finding 2; rejects: "<candle>, which another mod moves N units away" about a candle nobody moved (the mover looked
        // for on the fixture's records only). Rest Mod B carries a record of the selection's light that puts it 300 u from the candle.
        string candle = K(0x801, Base), light = K(0x802, Sel);
        var d = D().Add(Candle(candle, At0));
        var s = Light(S().Add(Candle(candle, At0)), light, Above);
        var r = R().Add(Candle(candle, At0));
        var c = Light(C().Add(Candle(candle, At0)), light, new Vector3(300, 0, 20), touchers: new[] { Sel, RestB });
        var row = Assert.Single(Rows(Eval(d, s, r, c), LightCheck.LightNoFixture));
        Assert.Equal("listed", row.Verdict);
        Assert.Equal(new LightCheckMod("Rest Mod B", RestB), Assert.Single(row.OtherMods));
        Assert.Contains("Rest Mod B moves the light", row.Summary);
        Assert.DoesNotContain("another mod", row.Summary);
        Assert.DoesNotContain("which Rest Mod B moves", row.Summary);
        Assert.Equal("light", row.Readings.GetValueOrDefault("moved"));
        Assert.Contains("The light and the nearest emitting part of the fixture are 299 units apart.", row.Summary);
        Assert.DoesNotContain("nothing burns", row.Summary);
        Assert.DoesNotContain("units away", Assert.IsType<string>(row.Readings["fixtureClause"]));
        Assert.Null(row.FixtureAt);   // the candle still stands where it did: no marker for a gone fixture
    }

    [Fact]
    public void KP1m_light_and_candle_apart_with_no_record_to_explain_it_names_no_mover()
    {
        // Gate B review finding 2: "another mod" only when no record explains it, and then the sentence asserts no mover
        string candle = K(0x801, Base), light = K(0x802, Sel);
        var away = new Vector3(300, 0, 0);
        var d = D().Add(Candle(candle, At0));
        var s = Light(S().Add(Candle(candle, At0)), light, Above);
        var r = R().Add(Candle(candle, away));
        var c = Light(C().Add(Candle(candle, away)), light, Above);
        var row = Assert.Single(Rows(Eval(d, s, r, c), LightCheck.LightNoFixture));
        Assert.Empty(row.OtherMods);
        Assert.DoesNotContain(" moves ", row.Summary);
        Assert.Contains("299 units apart", row.Summary);
        Assert.Contains("The records do not show what changed", row.Summary);
        Assert.DoesNotContain("nothing burns", row.Summary);
        Assert.Null(row.Readings.GetValueOrDefault("moved"));
    }

    [Theory]
    [InlineData("fixture", 64.49f, "just over 64")]
    [InlineData("fixture", 64.50f, "65")]
    [InlineData("light", 64.49f, "just over 64")]
    [InlineData("light", 64.50f, "65")]
    [InlineData(null, 64.49f, "just over 64")]
    [InlineData(null, 64.50f, "65")]
    public void KF4_the_merged_row_reports_the_emitter_gap_even_when_both_origins_stay_put(string? moved, float gap, string shown)
    {
        string candle = K(0x801, Base), room = K(0x803, Base), light = K(0x802, Sel);
        var at = new Vector3(0, 0, 10);
        var offset = new Vector3(gap + 1, 0, 0);
        var touchers = new[] { Base, RestB };
        var fixture = Candle(candle, At0);
        var shifted = Candle(candle, offset, touchers: touchers);
        var combined = moved switch
        {
            "fixture" => shifted,
            "light" => fixture,
            // Only the burning part shifts. A record touches the fixture but neither origin moves.
            _ => Candle(candle, At0, touchers: touchers) with { Emitters = shifted.Emitters },
        };
        var d = D().Add(fixture).Add(Solid(room, At0));
        var s = Light(S().Add(fixture).Add(Solid(room, At0)), light, at, litBy: new Dictionary<string, double> { [room] = 100 });
        var r = R().Add(combined).Add(Solid(room, At0, on: false, touchers: touchers));
        var c = Light(C().Add(combined).Add(Solid(room, At0, on: false, touchers: touchers)), light, moved == "light" ? at + offset : at,
                      facing: new FacingResult(64, 0, 0, 64), lit: 0, touchers: moved == "light" ? new[] { Sel, RestB } : null);
        var result = Eval(d, s, r, c);
        var stranded = Assert.Single(Rows(result, LightCheck.LightNoFixture));
        Assert.Equal(moved, stranded.Readings.GetValueOrDefault("moved"));
        var nothing = Assert.Single(Rows(result, LightCheck.LightLightsNothing));
        string clause = moved switch
        {
            "fixture" => "CandleHornTable01, which Rest Mod B moves.",
            "light" => "CandleHornTable01 in its own setup. Rest Mod B moves the light.",
            _ => "CandleHornTable01 in its own setup.",
        };
        clause += $" The light and the nearest emitting part of the fixture are {shown} units apart.";
        if (moved is null) clause += " The records do not show what changed.";
        Assert.Contains(clause, stranded.Summary);
        Assert.EndsWith(clause + " With Rest Mod B installed, the light reaches no measured surface.",
                        Assert.IsType<string>(nothing.Readings["strandedSummary"]));
    }

    [Fact]
    public void KF4_a_stranded_light_that_lights_nothing_carries_the_fixture_fact_on_its_lights_nothing_row_and_is_counted()
    {
        // Gate B review finding 4: one light, one row (the app merges by the registry's data); rejects: the lights-nothing row without the
        // fixture fact, the stranded row not marked, or the light missing from the stranded class's count
        string candle = K(0x801, Base), room = K(0x803, Base), light = K(0x802, Sel);
        var gone = new[] { Base, RestB };
        var d = D().Add(Candle(candle, At0)).Add(Solid(room, At0));
        var s = Light(S().Add(Candle(candle, At0)).Add(Solid(room, At0)), light, Above, litBy: new Dictionary<string, double> { [room] = 100 });
        var r = R().Add(Candle(candle, At0, deleted: true, touchers: gone)).Add(Solid(room, At0, on: false, touchers: gone));
        var c = Light(C().Add(Candle(candle, At0, deleted: true, touchers: gone)).Add(Solid(room, At0, on: false, touchers: gone)), light, Above,
                      facing: new FacingResult(64, 0, 0, 64), lit: 0);
        var res = Eval(d, s, r, c);
        var stranded = Assert.Single(Rows(res, LightCheck.LightNoFixture));
        Assert.Equal(true, stranded.Readings.GetValueOrDefault("alsoLightsNothing"));
        var nothing = Assert.Single(Rows(res, LightCheck.LightLightsNothing));
        Assert.Equal(candle, nothing.Fixture);
        Assert.Equal(At0, nothing.FixtureAt);
        var merged = Assert.IsType<string>(nothing.Readings.GetValueOrDefault("strandedSummary"));
        Assert.Contains("CandleHornTable01, which Rest Mod B removes", merged);
        Assert.Contains("reaches no measured surface", merged);
        Assert.DoesNotContain("safe to disable", merged);
        Assert.Equal(1, res.Counts[LightCheck.LightNoFixture].Listed);
        Assert.Equal(1, res.Counts[LightCheck.LightNoFixture].AlsoLightsNothing);
    }

    [Fact]
    public void KF4_a_stranded_light_that_reaches_surfaces_says_how_many_checks_hit_and_no_more()
    {
        // Gate B review finding 4; rejects: a sentence claiming the light still lights the room, or one with no measured hit count
        string candle = K(0x801, Base), light = K(0x802, Sel);
        var d = D().Add(Candle(candle, At0));
        var s = Light(S().Add(Candle(candle, At0)), light, Above);
        var r = R().Add(Candle(candle, At0, deleted: true, touchers: new[] { Base, RestB }));
        var c = Light(C().Add(Candle(candle, At0, deleted: true, touchers: new[] { Base, RestB })), light, Above);
        var row = Assert.Single(Rows(Eval(d, s, r, c), LightCheck.LightNoFixture));
        Assert.Contains("60 of 64 checks from the light hit a surface", row.Summary);
        Assert.DoesNotContain("lights the room", row.Summary);
        Assert.DoesNotContain("very little", row.Summary);
        Assert.Equal(60, row.Readings.GetValueOrDefault("hits"));
        Assert.Null(row.Readings.GetValueOrDefault("alsoLightsNothing"));
        var few = Light(C().Add(Candle(candle, At0, deleted: true, touchers: new[] { Base, RestB })), light, Above, facing: new FacingResult(64, 3, 0, 61));
        var fewRow = Assert.Single(Rows(Eval(d, s, r, few), LightCheck.LightNoFixture));
        Assert.Contains("3 of 64 checks from the light hit a surface; it reaches very little", fewRow.Summary);
    }

    [Fact]
    public void KP1_a_replacement_candle_at_the_spot_keeps_the_light_hosted()
    {
        // finding 1; rejects: "stranded" from the original host alone, when the other mod put its own burning candle in the same place
        string candle = K(0x801, Base), light = K(0x802, Sel), theirs = K(0x900, RestB);
        var d = D().Add(Candle(candle, At0));
        var s = Light(S().Add(Candle(candle, At0)), light, Above);
        var r = R().Add(Candle(candle, At0, deleted: true, touchers: new[] { Base, RestB })).Add(Candle(theirs, At0));
        var c = Light(C().Add(Candle(candle, At0, deleted: true, touchers: new[] { Base, RestB })).Add(Candle(theirs, At0)), light, Above);
        var res = Eval(d, s, r, c);
        Assert.Empty(Rows(res, LightCheck.LightNoFixture));
        Assert.Equal(1, res.Counts[LightCheck.LightNoFixture].Subjects);
        Assert.Equal(1, res.Counts[LightCheck.LightNoFixture].NoClash);
    }

    [Fact]
    public void KP1_the_light_is_stranded_by_one_side_alone_so_it_is_not_the_pair()
    {
        // rejects: attribution that ignores the single arrangements (the selection alone already strands the base game's light)
        string candle = K(0x801, Base), light = K(0x803, Base);
        var d = Light(D().Add(Candle(candle, At0)), light, Above);
        var s = Light(S().Add(Candle(candle, At0, deleted: true, touchers: new[] { Base, Sel })), light, Above);
        var r = Light(R().Add(Candle(candle, At0)), light, Above);
        var c = Light(C().Add(Candle(candle, At0, deleted: true, touchers: new[] { Base, Sel })), light, Above);
        var res = Eval(d, s, r, c);
        Assert.Empty(Rows(res, LightCheck.LightNoFixture));
        Assert.Equal(1, res.Counts[LightCheck.LightNoFixture].NotThePair);
    }

    [Fact]
    public void KP1_an_unreadable_model_by_the_light_is_not_judged()
    {
        // rejects: an undecided host folded into "no clash"
        string obj = K(0x804, Base), light = K(0x805, Base);
        LightCheckRef Unread() => new(obj, "Static", "MysteryLamp01", true, At0, 1, true) { Obnd = new Vector3(20, 20, 20), EmitterStatus = "refused: missing_asset: meshes\\x.nif", Changes = Changed(new[] { Base }) };
        var d = Light(D().Add(Unread()), light, Above);
        var s = Light(S().Add(Unread()), light, Above);
        var r = Light(R().Add(Unread()), light, Above);
        var c = Light(C().Add(Unread()), light, Above);
        var res = Eval(d, s, r, c);
        var row = Assert.Single(Rows(res, LightCheck.LightNoFixture));
        Assert.Equal("not judged", row.Verdict);
        Assert.Contains("could not be read", row.Reason);
        Assert.Equal(1, res.Counts[LightCheck.LightNoFixture].NotJudged);
    }

    [Fact]
    public void KAI_a_mod_that_swaps_the_base_light_for_its_own_lists_nothing()
    {
        // author intent: a light its own mod switches off is not lit in its own arrangement; rejects a row for a deliberate replacement
        string candle = K(0x871, Base), old = K(0x870, Base), mine = K(0x872, Sel), rug = K(0x873, RestB);
        var d = Light(D().Add(Candle(candle, At0)), old, Above);
        var s = Light(Light(S().Add(Candle(candle, At0)), old, Above, enabled: false, touchers: new[] { Base, Sel }), mine, new Vector3(0, 5, 20));
        var r = Light(R().Add(Candle(candle, At0)).Add(Solid(rug, new Vector3(500, 0, 0))), old, Above);
        var c = Light(Light(C().Add(Candle(candle, At0)).Add(Solid(rug, new Vector3(500, 0, 0))), old, Above, enabled: false, touchers: new[] { Base, Sel }),
                      mine, new Vector3(0, 5, 20));
        var res = Eval(d, s, r, c);
        Assert.DoesNotContain(res.Rows, x => x.Verdict == "listed");
    }

    // ---------------------------------------------------------------- a fixture left with no light

    [Fact]
    public void KP1b_the_other_side_disables_the_light_that_lit_the_fixture()
    {
        // rejects: the fixture read in its own arrangement only, or the light's mod named instead of the one that switched it off
        string fx = K(0x810, Sel), light = K(0x811, Base);
        var at = new Vector3(100, 0, 0); var above = at + new Vector3(0, 0, 20);
        var d = Light(D(), light, above);
        var s = Light(S().Add(Candle(fx, at)), light, above);
        var r = Light(R(), light, above, enabled: false, touchers: new[] { Base, RestB });
        var c = Light(C().Add(Candle(fx, at)), light, above, enabled: false, touchers: new[] { Base, RestB });
        var row = Assert.Single(Rows(Eval(d, s, r, c), LightCheck.FixtureNoLight));
        Assert.Equal("listed", row.Verdict);
        Assert.Equal(fx, row.Subject);
        Assert.Equal(RestB, Assert.Single(row.OtherMods).Plugin);
    }

    [Fact]
    public void KP1b_the_rest_alone_already_leaves_the_base_candle_unlit_so_it_is_not_the_pair()
    {
        string fx = K(0x820, Base), light = K(0x821, Base);
        var at = new Vector3(200, 0, 0); var above = at + new Vector3(0, 0, 20);
        var d = Light(D().Add(Candle(fx, at)), light, above);
        var s = Light(S().Add(Candle(fx, at)), light, above);
        var r = Light(R().Add(Candle(fx, at)), light, above, enabled: false, touchers: new[] { Base, RestB });
        var c = Light(C().Add(Candle(fx, at)), light, above, enabled: false, touchers: new[] { Base, RestB });
        var res = Eval(d, s, r, c);
        Assert.Empty(Rows(res, LightCheck.FixtureNoLight));
        Assert.Equal(1, res.Counts[LightCheck.FixtureNoLight].NotThePair);
    }

    // ---------------------------------------------------------------- a light behind a wall; a light that lights nothing

    [Fact]
    public void KP2_the_other_sides_wall_puts_the_light_behind_it()
    {
        // rejects: no row (the class missing), or the wall's mod not named
        string light = K(0x830, Sel), wall = K(0x831, RestB);
        var s = Light(S(), light, At0);
        var r = R().Add(Solid(wall, new Vector3(50, 0, 0)));
        var c = Light(C().Add(Solid(wall, new Vector3(50, 0, 0))), light, At0, facing: new FacingResult(64, 10, 40, 14), lit: 50,
                      back: new Dictionary<string, int> { [wall] = 40 });
        var row = Assert.Single(Rows(Eval(D(), s, r, c), LightCheck.LightBehindWall));
        Assert.Equal("listed", row.Verdict);
        Assert.Equal(RestB, Assert.Single(row.OtherMods).Plugin);
    }

    [Fact]
    public void KP2_already_behind_a_wall_in_its_own_arrangement_is_not_the_pair()
    {
        string light = K(0x830, Sel);
        var s = Light(S(), light, At0, facing: new FacingResult(64, 10, 40, 14));
        var c = Light(C(), light, At0, facing: new FacingResult(64, 10, 40, 14));
        var res = Eval(D(), s, R(), c);
        Assert.Empty(Rows(res, LightCheck.LightBehindWall));
        Assert.Equal(1, res.Counts[LightCheck.LightBehindWall].NotThePair);
    }

    [Fact]
    public void KP2_three_hits_are_too_few_to_judge()
    {
        // rejects: a back-face majority read from 3 of 64 hits (the 8-hit floor dropped)
        string light = K(0x832, Sel);
        var s = Light(S(), light, At0);
        var c = Light(C(), light, At0, facing: new FacingResult(64, 1, 2, 61), lit: 10);
        var row = Assert.Single(Rows(Eval(D(), s, R(), c), LightCheck.LightBehindWall));
        Assert.Equal("not judged", row.Verdict);
        Assert.Contains("3 of 64", row.Reason);
    }

    [Fact]
    public void KP2v_the_other_side_removes_the_room_the_light_lit()
    {
        // rejects: the void reading switched off, or the room's remover not named
        string light = K(0x840, Sel), room = K(0x841, Base);
        var d = D().Add(Solid(room, At0));
        var s = Light(S().Add(Solid(room, At0)), light, At0, litBy: new Dictionary<string, double> { [room] = 100 });
        var r = R().Add(Solid(room, At0, on: false, touchers: new[] { Base, RestB }));
        var c = Light(C().Add(Solid(room, At0, on: false, touchers: new[] { Base, RestB })), light, At0, facing: new FacingResult(64, 0, 0, 64), lit: 0);
        var res = Eval(d, s, r, c);
        var row = Assert.Single(Rows(res, LightCheck.LightLightsNothing));
        Assert.Equal("listed", row.Verdict);
        Assert.Equal(RestB, Assert.Single(row.OtherMods).Plugin);
        Assert.Contains("reaches no measured surface", row.Summary);
        Assert.DoesNotContain("safe to disable", row.Summary);
        Assert.Empty(Rows(res, LightCheck.LightBehindWall));
    }

    [Fact]
    public void LM6_lights_nothing_names_the_largest_changed_owner_and_requires_its_areas()
    {
        string light = K(0x803, Sel), small = K(0x801, Base), large = K(0x802, Base);
        var s = Light(S().Add(Solid(small, At0)).Add(Solid(large, At0)), light, At0,
            litBy: new Dictionary<string, double> { [small] = 1, [large] = 100 });
        var c = Light(C().Add(Solid(small, At0, on: false, touchers: new[] { Base, RestC }))
            .Add(Solid(large, At0, on: false, touchers: new[] { Base, RestB })), light, At0, facing: new(64, 0, 0, 64), lit: 0);
        var row = Assert.Single(Rows(Eval(D(), s, R(), c), LightCheck.LightLightsNothing));
        Assert.Equal(RestB, Assert.Single(row.OtherMods).Plugin);
        s.Lights[light] = s.Lights[light] with { AreasMeasured = false };
        Assert.Throws<InvalidOperationException>(() => LightCheck.Evaluate(Scene, false, D(), s, R(), c, Sides()));
    }

    [Fact]
    public void LM7_other_arrangement_ground_gap_refuses_even_a_healthy_combination()
    {
        string light = K(0x804, Sel);
        var c = Light(C(), light, At0);
        var r = R();
        r.SurfaceGaps.Add("unreadable neighbour terrain");
        var result = Eval(D(), Light(S(), light, At0), r, c, exterior: true);
        Assert.Equal(1, result.Counts[LightCheck.LightBehindWall].NotJudged);
        Assert.Equal(1, result.Counts[LightCheck.LightLightsNothing].NotJudged);
        Assert.Contains("unreadable neighbour terrain", Assert.Single(Rows(result, LightCheck.LightBehindWall)).Reason);
    }

    [Fact]
    public void LM8_context_lights_still_light_a_subject_fixture()
    {
        string fx = K(0x850, Base), a = K(0x851, Sel), b = K(0x852, RestB);
        var d = D().Add(Candle(fx, At0));
        var s = Light(S().Add(Candle(fx, At0)), a, Above);
        var r = Light(R().Add(Candle(fx, At0)), b, Above);
        var c = Light(Light(C().Add(Candle(fx, At0)), a, Above), b, Above);
        foreach (var reading in new[] { s, r, c })
            foreach (var key in reading.Lights.Keys.ToArray()) reading.Lights[key] = reading.Lights[key] with { Subject = false };
        var result = Eval(d, s, r, c);
        Assert.Single(Rows(result, LightCheck.FixtureLitTwice));
        Assert.Equal(0, result.Counts[LightCheck.LightBehindWall].Subjects);
    }

    [Fact]
    public void KRadius_an_implausible_radius_is_not_judged()
    {
        // finding 5 (the two Dragonborn test lights in QASmoke read 844,822.9 u); rejects: such a light judged like any other
        string light = K(0x880, Sel);
        var s = Light(S(), light, At0, radius: 844822.9f);
        var c = Light(C(), light, At0, radius: 844822.9f, facing: new FacingResult(64, 10, 40, 14));
        var row = Assert.Single(Rows(Eval(D(), s, R(), c), LightCheck.LightBehindWall));
        Assert.Equal("not judged", row.Verdict);
        Assert.Contains("radius", row.Reason);
    }

    [Fact]
    public void KExtReach_an_exterior_light_reaching_past_the_neighbour_cells_is_not_judged()
    {
        string light = K(0x881, Sel);
        var s = Light(S(), light, At0, radius: 5000);
        var c = Light(C(), light, At0, radius: 5000, facing: new FacingResult(64, 10, 40, 14));
        var row = Assert.Single(Rows(Eval(D(), s, R(), c, exterior: true), LightCheck.LightBehindWall));
        Assert.Equal("not judged", row.Verdict);
        Assert.Contains("neighbouring cells", row.Reason);
    }

    [Fact]
    public void KGap_unreadable_ground_leaves_the_light_readings_not_judged()
    {
        // finding 4; rejects: an exterior light read without the ground under it and reported as judged
        string light = K(0x882, Sel);
        var s = Light(S(), light, At0);
        var c = Light(C(), light, At0, facing: new FacingResult(64, 10, 40, 14));
        c.SurfaceGaps.Add("the terrain of cell 0, 0 says it has heights and gives none");
        var res = Eval(D(), s, R(), c, exterior: true);
        Assert.Equal("not judged", Assert.Single(Rows(res, LightCheck.LightBehindWall)).Verdict);
        Assert.Equal(1, res.Counts[LightCheck.LightLightsNothing].NotJudged);
    }

    // ---------------------------------------------------------------- the batch 3 review (L2 to L11)

    static readonly FacingResult Behind = new(64, 10, 40, 14);

    [Fact]
    public void L2_a_light_moved_behind_a_wall_that_was_always_there_blames_the_mover_and_names_the_walls_owner()
    {
        // rejects: "now sits behind Rest Mod B's wall" about Skyrim's wall
        string light = K(0x900, Sel), wall = K(0x901, Base);
        var at = new Vector3(100, 0, 0);
        var s = Light(S().Add(Solid(wall, at)), light, At0);
        var c = Light(C().Add(Solid(wall, at)), light, new Vector3(150, 0, 0), facing: Behind, touchers: new[] { Sel, RestB }, back: new Dictionary<string, int> { [wall] = 40 });
        var row = Assert.Single(Rows(Eval(D().Add(Solid(wall, at)), s, R().Add(Solid(wall, at)), c), LightCheck.LightBehindWall));
        Assert.Equal("listed", row.Verdict);
        Assert.Equal(RestB, Assert.Single(row.OtherMods).Plugin);
        Assert.Contains("Rest Mod B moves", row.Summary);
        Assert.Contains("behind WallStone01 from Skyrim", row.Summary);
        Assert.DoesNotContain("Rest Mod B's", row.Summary);
    }

    [Fact]
    public void L3_raised_ground_over_a_light_names_the_terrain_mod_and_never_says_wall()
    {
        string light = K(0x902, Sel), ground = LightCheck.GroundKey("00003C:Skyrim.esm", 0, 0);
        var c = Light(C(), light, At0, facing: Behind, back: new Dictionary<string, int> { [ground] = 40 });
        c.Ground[ground] = new[] { Base, RestB };
        var row = Assert.Single(Rows(Eval(D(), Light(S(), light, At0), R(), c, exterior: true), LightCheck.LightBehindWall));
        Assert.Equal(RestB, Assert.Single(row.OtherMods).Plugin);
        Assert.Contains("under ground that Rest Mod B raised", row.Summary);
        Assert.DoesNotContain("wall", row.Summary);
        Assert.DoesNotContain("LAND", row.Summary);
    }

    [Fact]
    public void L3_a_cell_where_the_other_side_only_changes_the_ground_is_read()
    {
        // rejects: the cell skipped as touched by one side only
        const string ws = "00003C:Skyrim.esm";
        var placed = new[] { P(K(1, Sel), null, ws, new Vector3(100, 100, 0), light: true) };
        Assert.Empty(new LightCheckSceneIndex(placed).TwoSide(Sides(), out int oneSide, out _));
        Assert.Equal(1, oneSide);
        var raised = new LightCheckSceneIndex(placed) { GroundChanges = new Dictionary<(string, int, int), IReadOnlyList<string>> { [(ws, 0, 0)] = new[] { Base, RestB } } };
        Assert.Contains(ws + "@0,0", raised.TwoSide(Sides(), out _, out _).Select(x => x.Id));
        var vanilla = new LightCheckSceneIndex(placed) { GroundChanges = new Dictionary<(string, int, int), IReadOnlyList<string>> { [(ws, 0, 0)] = new[] { Base } } };
        Assert.Empty(vanilla.TwoSide(Sides(), out _, out _));
    }

    [Fact]
    public void L7_a_lamp_replaced_by_an_unlit_one_is_not_an_unreadable_mesh()
    {
        string candle = K(0x903, Base), light = K(0x904, Sel), other = K(0x905, Base);
        var unlit = Candle(candle, At0, touchers: new[] { Base, RestB }) with { Edid = "CandleHornUnlit", Emitters = Array.Empty<LightCheckEmitter>(), EmitterStatus = null };
        LightCheckSceneResult Run(bool second)
        {
            LightCheckReading More(LightCheckReading a) => second ? a.Add(Candle(other, new Vector3(20, 0, 0))) : a;
            return Eval(More(D().Add(Candle(candle, At0))), Light(More(S().Add(Candle(candle, At0))), light, Above), More(R().Add(unlit)), Light(More(C().Add(unlit)), light, Above));
        }
        var row = Assert.Single(Rows(Run(false), LightCheck.LightNoFixture));
        Assert.Equal("listed", row.Verdict);
        Assert.Contains("Rest Mod B replaces with CandleHornUnlit, something that gives off no light", row.Summary);
        Assert.DoesNotContain("could not be read", row.Summary);
        Assert.Empty(Rows(Run(true), LightCheck.LightNoFixture));   // the candle beside it still hosts the light
    }

    [Fact]
    public void L8_a_light_that_starts_off_gives_no_light()
    {
        string light = K(0x906, Sel);
        var s = Light(S(), light, At0);
        var c = Light(C(), light, At0, facing: Behind);
        foreach (var a in new[] { s, c }) a.Lights[light] = a.Lights[light] with { StartsOff = true };
        var res = Eval(D(), s, R(), c);
        Assert.Empty(res.Rows);
        Assert.Equal(0, res.Counts[LightCheck.LightBehindWall].Subjects);
    }

    [Theory]
    [InlineData(40)]   // most of what it reaches is a back
    [InlineData(0)]    // it reaches nothing
    public void L9_a_side_that_could_not_be_read_alone_never_proves_that_it_takes_both(int backs)
    {
        // rejects: "needs both" from a null; the light exists in the rest's setup too, with an unread model in reach
        string light = K(0x907, Base), wall = K(0x908, RestB);
        var facing = backs > 0 ? Behind : new FacingResult(64, 0, 0, 64);
        var d = Light(D(), light, At0); var s = Light(S(), light, At0);
        var r = Light(R(), light, At0, facing: facing, lit: backs > 0 ? 100 : 0);
        r.Lights[light] = r.Lights[light] with { Incomplete = new[] { K(0x909, RestC) } };
        var c = Light(C().Add(Solid(wall, At0)), light, At0, facing: facing, lit: backs > 0 ? 100 : 0, back: new Dictionary<string, int> { [wall] = backs });
        var row = Assert.Single(Eval(d, s, r, c).Rows);
        Assert.Equal("not judged", row.Verdict);
        Assert.Contains("the rest of the load order alone", row.Reason);
        Assert.Contains(K(0x909, RestC), row.Reason);
    }

    [Fact]
    public void L9_an_absent_subject_is_not_an_unread_one()
    {
        // the light is only the selection's: the dependencies and the rest have nothing to read, which is no gap
        Assert.Equal(LightCheck.NeedsBoth, LightCheck.Attribute(true, new bool?[] { false }));
        Assert.Equal(LightCheck.NeedsBoth, LightCheck.Attribute(true, Array.Empty<bool?>()));
        Assert.Equal(LightCheck.NotJudged, LightCheck.Attribute(true, new bool?[] { false, null }));
        Assert.Equal(LightCheck.NotThePair, LightCheck.Attribute(true, new bool?[] { null, true }));
    }

    [Fact]
    public void L9_an_unread_model_in_reach_leaves_back_hits_and_no_hits_undecided()
    {
        var l = new LightCheckLight(K(0x90A, Sel), "L", true, At0, 256, false) { Facing = Behind, Lit = 10, Incomplete = new[] { "x" } };
        Assert.Null(LightCheck.BehindWall(l));
        Assert.True(LightCheck.BehindWall(l with { Incomplete = Array.Empty<string>() }));
        var none = l with { Facing = new FacingResult(64, 0, 0, 64), Lit = 0 };
        Assert.Null(LightCheck.LightsNothing(none));
        Assert.Null(LightCheck.BehindWall(none));
        Assert.True(LightCheck.LightsNothing(none with { Incomplete = Array.Empty<string>() }));
    }

    [Theory]
    [InlineData(2000f, "emissive", false)]           // a house with lit windows
    [InlineData(700f, "emissive", false)]
    [InlineData(500f, "emissive", true)]             // a large chandelier
    [InlineData(760f, "particle emitter", true)]     // a forge
    public void L10_a_building_is_never_a_lamp_lit_twice(float size, string kind, bool listed)
    {
        string fx = K(0x90B, Base), a = K(0x90C, Sel), b = K(0x90D, RestB);
        var thing = Candle(fx, At0) with { Obnd = new Vector3(size, 100, 100) };
        thing = thing with { Emitters = thing.Emitters.Select(e => e with { Kind = kind }).ToArray() };
        var res = Eval(D().Add(thing), Light(S().Add(thing), a, Above), Light(R().Add(thing), b, Above), Light(Light(C().Add(thing), a, Above), b, Above));
        Assert.Equal(listed ? 1 : 0, Rows(res, LightCheck.FixtureLitTwice).Count);
    }

    [Fact]
    public void L11_a_row_says_how_far_the_nearest_other_glowing_thing_is()
    {
        string candle = K(0x90E, Base), light = K(0x90F, Sel), lamp = K(0x910, Base);
        var far = Candle(lamp, new Vector3(101, 0, 10));
        var gone = Candle(candle, At0, deleted: true, touchers: new[] { Base, RestB });
        var row = Assert.Single(Rows(Eval(D().Add(Candle(candle, At0)).Add(far), Light(S().Add(Candle(candle, At0)).Add(far), light, Above),
            R().Add(gone).Add(far), Light(C().Add(gone).Add(far), light, Above)), LightCheck.LightNoFixture));
        Assert.Contains("The nearest other thing that gives off light is CandleHornTable01, 100 units away.", row.Summary);
    }

    [Fact]
    public void L4_a_swapped_lamp_leaves_only_its_own_light_not_judged()
    {
        string candle = K(0x911, Base), light = K(0x912, Sel);
        var swapped = Candle(candle, At0) with { Emitters = Array.Empty<LightCheckEmitter>(), EmitterStatus = "changed by Base Object Swapper" };
        var c = Light(C().Add(swapped), light, Above);
        c.Swapped.Add(candle);
        var row = Assert.Single(Rows(Eval(D().Add(Candle(candle, At0)), Light(S().Add(Candle(candle, At0)), light, Above), R().Add(Candle(candle, At0)), c), LightCheck.LightNoFixture));
        Assert.Equal("not judged", row.Verdict);
        Assert.Contains("Base Object Swapper", row.Reason);
        Assert.DoesNotContain("installed and readable", row.Reason);
    }

    // ---------------------------------------------------------------- a fixture lit twice

    [Fact]
    public void KP3_one_light_from_each_side_on_one_candle()
    {
        string fx = K(0x850, Base), a = K(0x851, Sel), b = K(0x852, RestB);
        var at = new Vector3(300, 0, 0);
        var d = D().Add(Candle(fx, at));
        var s = Light(S().Add(Candle(fx, at)), a, at + new Vector3(0, 0, 20));
        var r = Light(R().Add(Candle(fx, at)), b, at + new Vector3(0, 0, 25));
        var c = Light(Light(C().Add(Candle(fx, at)), a, at + new Vector3(0, 0, 20)), b, at + new Vector3(0, 0, 25));
        var row = Assert.Single(Rows(Eval(d, s, r, c), LightCheck.FixtureLitTwice));
        Assert.Equal("listed", row.Verdict);
        Assert.Equal(new[] { Sel, RestB }, row.OtherMods.Select(m => m.Plugin).ToArray());
    }

    [Fact]
    public void KP3_two_lights_from_one_side_are_not_lit_twice()
    {
        // rejects: counting lights rather than sides
        string fx = K(0x850, Base), a = K(0x851, Sel), b = K(0x853, Sel);
        var at = new Vector3(300, 0, 0);
        var d = D().Add(Candle(fx, at));
        var s = Light(Light(S().Add(Candle(fx, at)), a, at + new Vector3(0, 0, 20)), b, at + new Vector3(0, 0, 25));
        var r = R().Add(Candle(fx, at)).Add(Solid(K(0x854, RestB), new Vector3(900, 0, 0)));
        var c = Light(Light(C().Add(Candle(fx, at)).Add(Solid(K(0x854, RestB), new Vector3(900, 0, 0))), a, at + new Vector3(0, 0, 20)), b, at + new Vector3(0, 0, 25));
        var res = Eval(d, s, r, c);
        Assert.Empty(Rows(res, LightCheck.FixtureLitTwice));
        Assert.Equal(1, res.Counts[LightCheck.FixtureLitTwice].NoClash);
    }

    // ---------------------------------------------------------------- over the light limit (a count)

    static LightCheckShape Shape(int count, params string[] lights) => new(K(0x860, Base), 0, "Frame", count, 0, 0, lights);

    [Fact]
    public void KP4_four_lights_from_each_side_is_a_count_that_cannot_tell()
    {
        // rejects: the count reported as a clash
        var c = C().Add(Shape(8, K(1, Sel), K(2, Sel), K(3, Sel), K(4, Sel), K(5, RestB), K(6, RestB), K(7, RestB), K(8, RestB)));
        var s = S().Add(Shape(4, K(1, Sel), K(2, Sel), K(3, Sel), K(4, Sel)));
        var r = R().Add(Shape(4, K(5, RestB), K(6, RestB), K(7, RestB), K(8, RestB)));
        var row = Assert.Single(Rows(Eval(D(), s, r, c), LightCheck.OverLightLimit));
        Assert.Equal("cannot tell", row.Verdict);
        Assert.StartsWith("Cannot tell", row.Summary);
    }

    [Fact]
    public void KP4_eight_from_one_side_is_not_the_pair()
    {
        var eight = Enumerable.Range(1, 8).Select(i => K(i, Sel)).ToArray();
        var res = Eval(D(), S().Add(Shape(8, eight)), R(), C().Add(Shape(8, eight)));
        Assert.Empty(Rows(res, LightCheck.OverLightLimit));
        Assert.Equal(1, res.Counts[LightCheck.OverLightLimit].NotThePair);
    }

    [Fact]
    public void Every_class_is_counted_even_with_no_subject()
    {
        var res = Eval(D(), S(), R(), C());
        Assert.Equal(LightCheck.Classes.OrderBy(x => x), res.Counts.Keys.OrderBy(x => x));
        Assert.Equal(6, res.Counts.Count);
    }

    // ---------------------------------------------------------------- the population: scenes, members, terrain, sides

    static LightCheckPlacement P(string key, string? cell, string? ws, Vector3 at, float reach = 50, bool light = false, params string[] touchers) =>
        new(key, cell, ws, at, reach, touchers.Length > 0 ? touchers : new[] { LightCheck.PluginOf(key) }, light);

    [Fact]
    public void KCell_an_interior_scene_reads_its_own_cell_only()
    {
        // rejects: every cell's references in one key space (lightclash.load_arm's fold: a candle in another house hosted the light)
        var idx = new LightCheckSceneIndex(new[] { P(K(1, Base), "cellA", null, At0), P(K(2, Sel), "cellB", null, At0, light: true) });
        var m = idx.Members(new LightCheckSceneKey(false, "cellB"));
        Assert.Equal(new[] { K(2, Sel) }, m.Select(x => x.P.Key).ToArray());
        Assert.All(m, x => Assert.True(x.Subject));
    }

    [Fact]
    public void KExt_an_exterior_scene_reads_its_ring_of_neighbours_and_the_large_references_that_reach_it()
    {
        // rejects: the centre cell alone (the neighbour's wall the light shines on dropped), or every large reference ignored
        const string ws = "00003C:Skyrim.esm";
        string light = K(1, Sel), wall = K(2, Base), edge = K(3, Base), far = K(4, Base), mountain = K(5, Base);
        var idx = new LightCheckSceneIndex(new[]
        {
            P(light, null, ws, new Vector3(2000, 2000, 0), light: true),
            P(wall, null, ws, new Vector3(5000, 2000, 0), 100),                // grid (1,0)
            P(edge, null, ws, new Vector3(2 * 4096 + 10, 2000, 0), 100),       // grid (2,0), reaching back into the square
            P(far, null, ws, new Vector3(3 * 4096 + 100, 2000, 0), 50),        // grid (3,0): out of reach
            P(mountain, null, ws, new Vector3(5 * 4096, 2000, 0), 30000),      // far away but large enough to reach
        });
        var m = idx.Members(new LightCheckSceneKey(true, ws, 0, 0)).Select(x => $"{x.P.Key} subject={x.Subject}").OrderBy(x => x, StringComparer.Ordinal);
        Assert.Equal(new[] { $"{light} subject=True", $"{wall} subject=False", $"{edge} subject=False", $"{mountain} subject=False" }
                         .OrderBy(x => x, StringComparer.Ordinal), m);
    }

    [Fact]
    public void KScenes_only_scenes_both_sides_touch_and_that_hold_a_light_are_read()
    {
        // rejects: reading a scene only one side touches (its subjects read the same in the combination as in that side alone)
        const string ws = "00003C:Skyrim.esm";
        var idx = new LightCheckSceneIndex(new[]
        {
            P(K(1, Base), "cellA", null, At0, touchers: new[] { Base, Sel }), P(K(2, Base), "cellA", null, At0, touchers: new[] { Base, RestB }),
            P(K(3, Base), "cellA", null, At0, light: true, touchers: new[] { Base }),
            P(K(4, Sel), "cellB", null, At0), P(K(5, Base), "cellB", null, At0, light: true),
            P(K(6, Sel), "cellC", null, At0), P(K(7, RestB), "cellC", null, At0),
            P(K(8, Sel), null, ws, new Vector3(100, 100, 0)), P(K(9, Base), null, ws, new Vector3(200, 100, 0), light: true),
            P(K(10, RestB), null, ws, new Vector3(4096 + 100, 100, 0)),
        });
        var got = idx.TwoSide(Sides(), out int oneSide, out int noLight).Select(s => s.Id).ToList();
        Assert.Equal(new[] { "cellA", ws + "@0,0", ws + "@1,0" }, got);
        Assert.Equal(1, oneSide);
        Assert.Equal(1, noLight);
    }

    [Fact]
    public void KTerrain_an_exterior_scene_reads_the_ground_of_all_nine_cells()
    {
        // finding 4; rejects: exterior lights read without terrain (a lamp over open ground then lights nothing)
        var scene = new LightCheckSceneKey(true, "00003C:Skyrim.esm", 0, 0);
        Assert.Equal(9, LightCheckSceneIndex.TerrainGrids(scene).Count());
        Assert.Empty(LightCheckSceneIndex.TerrainGrids(new LightCheckSceneKey(false, "cellA")));
        var flat = new float[LandHeight.Side, LandHeight.Side];
        var soup = LightCheckSceneIndex.TerrainSoup(0, 0, flat);
        Assert.Equal(32 * 32 * 2, soup.TriangleCount);
        var f = new LightScene(new[] { (soup, (string[]?)null, 0) }).Facing(new Vector3(2048, 2048, 100), 500);
        Assert.True(f.Front > 0);
        Assert.Equal(0, f.Back);
    }

    [Fact]
    public void KSides_the_sides_are_read_from_the_arms()
    {
        // finding 3; rejects: a plugin on both sides accepted, or the dependencies counted as the rest
        var mods = new Dictionary<string, string> { [Sel] = "Selected Mod", [RestB] = "Rest Mod B" };
        var ok = LightCheckSceneIndex.Sides(new[] { Base }, new[] { Base, Sel }, new[] { Base, RestB }, new[] { Base, Sel, RestB }, mods, out var none);
        Assert.Null(none);
        Assert.NotNull(ok);
        Assert.Equal(new[] { Sel }, ok!.PluginsOn(LightSide.Selection).ToArray());
        Assert.Equal(new[] { RestB }, ok.PluginsOn(LightSide.Rest).ToArray());
        Assert.Equal(LightSide.Base, ok.Of(Base));
        var bad = LightCheckSceneIndex.Sides(new[] { Base }, new[] { Base, Sel, RestB }, new[] { Base, RestB }, new[] { Base, Sel, RestB }, mods, out var why);
        Assert.Null(bad);
        Assert.Contains(RestB, why);
    }
}
