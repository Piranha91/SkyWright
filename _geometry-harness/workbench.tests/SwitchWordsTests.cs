using System.Text;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 44, the list half: a row of "Clashes after a switch" says in one short line which object switches,
/// whether it appears or goes away, which switch (its editor ID and plugin), what then happens to the other object and
/// whether SkyWright knows what flips the switch; what it saw flip it is behind the row's toggle.</summary>
[Trait("tier", "unit")]
public sealed class SwitchWordsTests
{
    static readonly string[] Internal = { "StateConditional", "host", "dependent", "Triggered", "Unknown", "something else", "as authored", "capsule", "controller", "Q25" };

    static void Plain(string s)
    {
        foreach (var w in Internal) Assert.DoesNotContain(w, s, StringComparison.Ordinal);
    }

    static FindingRow Row(string kind, string summary, string? other, string? otherEd) =>
        new("state.conditional-geometry", kind, "SurWR.esp", "SkyrimSewers.esp", summary, "259CA7:SurWR.esp", "01A270:Skyrim.esm", null, "finding", "x")
        { RefBaseEditorId = "WRScafGuardTowerBase01Test", OtherKey = other, OtherBaseEditorId = otherEd };

    [Theory]
    [InlineData("Gone", "resolved")]
    [InlineData("Holds", "still there")]
    [InlineData("Unmeasured", "unmeasured")]
    [InlineData("missing", "unmeasured")]
    public void Clearance_needs_every_original_condition_and_the_matching_surface(string last, string outcome)
    {
        const string a = "000821:House.esp", b = "00090C:Town.esp";
        string[] names = ["000802:House.esp", "stage:House:10", "stage:House:20", "stage:House:30"];
        var rows = new List<HarnessShared.Conflict>();
        var proofs = new List<HarnessShared.Predicate>();
        foreach (string name in names)
        foreach (string check in new[] { "Contact", "Overlap" })
        {
            string kind = $"STATE-{check.ToUpperInvariant()}@{name}@Triggered";
            string prefix = $"{check} StateConditional under Rebuilt (House.esp): {a} [Static Scaffold] arrives — ";
            rows.Add(new(kind, "House.esp", "Town.esp", prefix + (check == "Contact"
                ? "Sunk: the arriving host encloses the dependent 38.8u deep in Morthal"
                : "the placed model surfaces intersect after the switch in Morthal"),
                [new(a, "placed-ref", null, HarnessShared.PhysicalState.Holds)], [new(b, "placed-ref", null)]));
            string reading = name == names[^1] && check == "Overlap" ? last : "Gone";
            if (reading != "missing") proofs.Add(new(kind, "House.esp", "Town.esp", a, b,
                Enum.Parse<HarnessShared.PhysicalState>(reading), reading == "Unmeasured" ? "model failed to load" : "surface test"));
        }
        var before = new HarnessShared.ConflictFile("stateprobe", "lab", "fixture", rows);
        var after = before with { Conflicts = [], Predicates = proofs };
        var finding = Assert.Single(SwitchWords.GroupContacts(BundleConflicts.FindingRowsOf(before, SwitchWords.CheckId, null)));
        Assert.Equal(4, finding.Conditions.Count);
        Assert.All(finding.Conditions, c => Assert.NotNull(c.SurfaceIdentity));
        Assert.Equal(names[0], SwitchWords.DrawState(finding));
        var joint = finding with { Conditions = [finding.Conditions[1]] };
        Assert.Null(SwitchWords.DrawState(joint));
        Assert.Equal("A,B", SwitchWords.DrawState(joint with { StageSwitches = "A,B" }));
        Assert.Null(SwitchWords.DrawState(finding with { Switch = finding.Switch! with { Appears = false } }));
        var normal = new LoadOrderSpec("lab", "fixture", "game", null, "Combined");
        var changed = normal with { DrawState = SwitchWords.DrawState(finding) };
        Assert.False(SceneDirector.SameScene(normal, "", changed, ""));
        Assert.Equal(changed.Key, LoadOrderSpec.FromArgs(changed.Args().ToArray(), "Read back")!.Key);
        Assert.DoesNotContain("--state", normal.Args());
        Assert.Equal("stateprobe", Recheck.ProbeOfCheck.GetValueOrDefault(finding.CheckId));
        var selected = SwitchWords.Selection(new RankedFinding(3, finding, true, "new", 1))!;
        Assert.Same(finding, selected.Row.SwitchFinding);
        Assert.Equal(3, selected.Rank);
        Assert.Equal(a, selected.Row.RefKey);
        Assert.Equal(b, selected.Row.OtherKey);
        Assert.Equal(names, selected.Row.SwitchFinding!.Conditions.Select(c => c.Kind.Split('@')[1]));
        var fewer = before with { Conflicts = rows.Take(6).ToList() };
        var stale = RecheckRule.ForFinding(HarnessShared.DifferentialRows.Credit(fewer, after), selected.Row.SwitchFinding);
        Assert.NotEqual("resolved", stale.Word);
        var verdict = RecheckRule.ForFinding(HarnessShared.DifferentialRows.Credit(before, after), finding);
        Assert.Equal(outcome, verdict.Word);
        if (outcome != "resolved") Assert.Contains("stage 30", verdict.Sentence);
    }

    [Theory]
    [InlineData("Holds", "Reclassified")]
    [InlineData("Gone", "Created")]
    [InlineData("Unmeasured", "Unmeasured")]
    public void Moving_the_scaffold_into_another_plugin_does_not_by_itself_create_a_crossing(string measured, string expected)
    {
        const string a = "000821:House.esp", b = "00086B:House.esp";
        const string kind = "STATE-OVERLAP@stage:HouseQuest:20@Triggered";
        var baseline = new HarnessShared.ConflictFile("stateprobe", "lab", "test", [])
        {
            OutsideClass = [new(kind, "House.esp", "House.esp", b, a, Enum.Parse<HarnessShared.PhysicalState>(measured), "original pair")]
        };
        var after = new HarnessShared.ConflictFile("stateprobe", "lab", "test", [
            new(kind, "Patch.esp", "House.esp", "surface crossing", [new(a, "placed-ref", null, HarnessShared.PhysicalState.Holds)], [new(b, "placed-ref", null)])]);
        var result = HarnessShared.DifferentialRows.Credit(baseline, after);
        Assert.Empty(result.Before);
        Assert.Equal(expected, Assert.Single(result.Outcome.Values).ToString());
        Assert.Equal(expected == "Created" ? 1 : 0, RecheckRule.NewRows(result).Count);
        var different = baseline with { OutsideClass = [baseline.OutsideClass[0] with { Kind = kind.Replace(":20", ":30") }] };
        Assert.Equal("Created", Assert.Single(HarnessShared.DifferentialRows.Credit(different, after).Outcome.Values).ToString());
    }

    [Theory]
    [InlineData("Enable", false, false, 2)]
    [InlineData("Disable", false, false, 1)]
    [InlineData("Disable", true, false, -1)]
    [InlineData("Enable", false, true, -1)]
    public void Stage_requests_keep_switches_already_off_separate_from_changes(string op, bool conflicting, bool chained, int expected)
    {
        var file = Path.GetTempFileName();
        try
        {
            const string a = "000801:House.esp", b = "00085E:House.esp", c = "000802:House.esp";
            object Entry(string key, string edid, string call, bool multiple = false, string? parent = null)
            {
                var by = new List<string> { $"quest Q stage 20 (QF.Fragment_1: Marker.{call}()" };
                if (multiple) by.Add("quest Q stage 20 (QF.Fragment_1: Marker.EnableNoWait()");
                return new { key, edid, baselineEnabled = false, baselineResolved = true, parent, trigger = new { status = "Triggered", by } };
            }
            File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(new
            {
                switches = new[] { Entry(a, "Frame", "Enable"), Entry(b, "Progress", op, conflicting, chained ? a : null), Entry(c, "Built", "Disable") },
                jointFlips = new[] { new { stage = "Q:20", switches = new[] { "Frame", "Progress", "Built" } } }
            }));
            var map = HarnessShared.SwitchMap.Read(file);
            Assert.Equal(3, map.StageFlips("Q:20")!.Count);
            if (expected < 0)
            {
                Assert.Contains("Progress", map.RequestGaps["Q:20"]);
                Assert.False(map.Requested.ContainsKey("Q:20"));
            }
            else Assert.Equal(expected == 1 ? new[] { a } : new[] { a, b }, map.Requested["Q:20"]);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Surface_coverage_separates_missing_geometry_from_clear_pairs()
    {
        HarnessShared.CoverageLine a = new("state-overlap changed obstructing references", 435,
            new Dictionary<string, long> { ["2 visible shape(s) have unsupported live pose"] = 17,
                ["3 visible shape(s) have unsupported live pose"] = 10,
                ["2 visible shape(s) have unsupported live pose; 2 visible shape(s) have unreadable vertices; 2 visible shape(s) have incomplete triangles"] = 5 },
            new Dictionary<string, long> { ["OnlyEditorMarkers"] = 4 });
        HarnessShared.CoverageLine b = new("state-overlap placed surface pairs", 4375,
            new Dictionary<string, long> { ["self_intersecting_or_self_touching_mesh"] = 79, ["inconsistent_surface_orientation"] = 2 });
        var text = CheckStatusWords.SurfaceLine([b, a]);
        Assert.Contains("32", text);
        Assert.Contains("27", text);
        Assert.Contains("position in game", text);
        Assert.Contains("5", text);
        Assert.Contains("incomplete geometry", text);
        Assert.DoesNotContain("shape(s)", text);
        var status = new CheckStatus(SwitchWords.CheckId, "ran", 2, null, 1) { Lines = ["1 contact could not be assessed.", text] };
        Assert.DoesNotContain(".;", CheckStatusWords.Rows(status));
        Assert.Contains("81", text);
        Assert.Contains("79", text);
        Assert.Contains("face", text);
        Assert.Contains("editor", text);
        Assert.Contains("no surface", CheckStatusWords.SurfaceLine([]));
        // Each reason a pair went unchecked keeps its own words; only a model fault is called incomplete geometry.
        var mixed = CheckStatusWords.SurfaceLine([a with { Unjudgeable = null, SetAside = null }, b with { Unjudgeable = new Dictionary<string, long> {
            ["triangle_pair_budget_exhausted"] = 3, ["polygon_piece_budget"] = 2, ["the enable chain could not be resolved"] = 4,
            ["A: empty_mesh"] = 1, ["2 visible shape(s) have incomplete triangles"] = 6, ["some new reason."] = 7 } }]);
        Assert.Contains("SkyWright could not check 23 more pairs.", mixed);
        Assert.Contains("5 were too large to compare within this scan's limits", mixed);
        Assert.Contains("4 depended on a switch SkyWright could not follow", mixed);
        Assert.Contains("1 had a model with no surface to compare", mixed);
        Assert.Contains("6 had incomplete geometry.", mixed);
        Assert.Contains("7 could not be compared (some new reason).", mixed);
        Assert.DoesNotContain("incomplete geometry (", mixed);
        var complete = CheckStatusWords.SurfaceLine([a with { Unjudgeable = null, SetAside = null }, b with { Unjudgeable = null }]);
        Assert.Contains("pairs checked", complete);
        Assert.DoesNotContain("could not", complete);
    }

    [Fact]
    public void One_contact_keeps_every_trigger_and_separates_a_different_repair()
    {
        var summary = "Contact StateConditional under Rebuilt (My House.esp): 000821:My House.esp [Static Scaffold] arrives — Sunk: the arriving host encloses the dependent 38.8u deep in Morthal";
        var same = new[] { "000802:My House.esp", "stage:HouseQuest:10", "stage:HouseQuest:20", "stage:HouseQuest:30" }
            .Select(id => Row($"STATE-CONTACT@{id}@Triggered", summary, "00090C:Mod.esp", "Timber") with
                { Identity = id, NewOnArm = true, Physical = HarnessShared.PhysicalState.Holds }).ToList();
        var results = SwitchWords.GroupContacts([.. same, same[1] with { OtherKey = "00090D:Mod.esp" },
            same[2] with { NewOnArm = false }, same[3] with { Summary = summary.Replace("38.8", "39.8") }]);
        Assert.Equal(4, results.Count);
        Assert.Equal(4, results[0].Conditions.Count);
        Assert.Contains("stage 30", results[0].Summary);
        Assert.Contains("000802:My House.esp", results[0].Summary);
        Assert.Contains("4 conditions", FindingWords.Participants(results[0]));
        Assert.Contains("simulated", results[0].Summary, StringComparison.OrdinalIgnoreCase);
        var seen = new SwitchFacts(false, "Triggered", "quest stage",
            ["quest HouseQuest stage 10 (QF.Fragment_1: Marker.Disable())",
             "quest HouseQuest stage 20 (QF.Fragment_2: Marker.Disable())",
             "quest HouseQuest stage 30 (QF.Fragment_3: Marker.Enable())"]);
        var withScript = same.Select(row => row with { Switch = SwitchWords.Of(row.Kind, summary, _ => seen) }).ToList();
        var result = Assert.Single(SwitchWords.GroupContacts(withScript));
        Assert.Contains("stage 10 requests off", result.Summary);
        Assert.Contains("stage 20 requests off", result.Summary);
        Assert.Contains("stage 30 requests on", result.Summary);
        Assert.DoesNotContain("Seen flipping it", result.Summary);
    }

    [Fact]
    public void An_item_that_loses_its_support_is_one_row_with_every_condition()
    {
        const string summary = "If Rebuilt (My House.esp) flips in Morthal (int), the supporting object 000821:My House.esp [Static Shelf] disappears. "
            + "00090C:Mod.esp [MiscItem Kettle01] has no other measured contact within 4u. Whether it falls depends on in-game physics. SkyWright found a trigger for this switch.";
        var rows = new[] { "stage:HouseQuest:10", "stage:HouseQuest:20", "000802:My House.esp" }
            .Select(id => Row($"STATE-CONTACT@{id}@Triggered", summary, "00090C:Mod.esp", "Kettle01") with
                { Identity = id, NewOnArm = true, Physical = HarnessShared.PhysicalState.Holds }).ToList();
        var other = rows[0] with { Identity = "other item", OtherKey = "00090D:Mod.esp" };
        var cleared = rows[1] with { Identity = "cleared", Physical = HarnessShared.PhysicalState.Gone };
        var results = SwitchWords.GroupContacts([.. rows, other, cleared]);
        Assert.Equal(3, results.Count);
        Assert.Equal(new[] { "stage:HouseQuest:10", "stage:HouseQuest:20", "000802:My House.esp" }, results[0].Conditions.Select(c => c.Identity));
        Assert.Equal(summary + " Simulated switch changes include HouseQuest stage 10, HouseQuest stage 20, Rebuilt (000802:My House.esp).", results[0].Summary);
        // A different item, and a result that is no longer a defect, each stay their own row exactly as they were.
        Assert.Same(other, results[1]);
        Assert.Same(cleared, results[2]);
        Assert.Same(rows[0], Assert.Single(SwitchWords.GroupContacts([rows[0]])));
    }

    [Fact]
    public void EachShapeOfTheChecksSentenceReadsAsOneShortPlainLine()
    {
        var facts = new Dictionary<string, SwitchFacts> { ["2BA380:SurWR.esp"] = new(true, "Unknown", "no binding", Array.Empty<string>()) };
        SwitchFacts? Census(string k) => facts.GetValueOrDefault(k);

        // the modder's row: the scaffold goes away, the manhole door then sits inside what is there instead
        const string left = "Contact StateConditional under PlankwayDisabler (SurWR.esp): 259CA7:SurWR.esp [Static WRScafGuardTowerBase01Test] leaves — Sunk: the host leaves with the flip — hung from the host as authored (0u gap); under the winner it sits 32.7u inside something else in 01A270:Skyrim.esm (ext)";
        var r = Row("STATE-CONTACT@2BA380:SurWR.esp@Unknown", left, "035CB8:SkyrimSewers.esp", "SSewersSolitudeManhole");
        var c = SwitchWords.Of(r.Kind, r.Summary, Census)!;
        var row = r with { Switch = c, Summary = SwitchWords.Detail(r, c) };
        Assert.Equal("WRScafGuardTowerBase01Test (SurWR.esp) goes away when PlankwayDisabler (SurWR.esp), on when a game starts, flips; "
                     + "SSewersSolitudeManhole (SkyrimSewers.esp) then sits 32.7 u inside what is there instead. SkyWright could not tell what flips this.",
                     FindingWords.Participants(row));
        Assert.Contains("hung from WRScafGuardTowerBase01Test (SurWR.esp) with a 0 u gap", row.Summary);
        Assert.Contains("No script, quest stage or dialogue SkyWright read flips it", row.Summary);
        Assert.Contains("259CA7:SurWR.esp", FindingWords.Participants(row, true));
        Plain(FindingWords.Participants(row)); Plain(row.Summary);

        // an arriving object that closes over the other; its switch's trigger known, with what was seen flipping it
        facts["2BA380:SurWR.esp"] = new(false, "Triggered", "quest stage+ref event OnLoad", new[] { "quest SwQ stage 10 (SwQ_QF.Fragment_3: Alias_x.GetRef().Enable())" });
        var enc = Row("STATE-CONTACT@2BA380:SurWR.esp@Triggered", "Contact StateConditional under PlankwayDisabler (SurWR.esp): 259CA7:SurWR.esp [Static WRScafGuardTowerBase01Test] arrives — Sunk: the arriving host encloses the dependent 12.5u deep in WhiterunOrigin (ext)", "035CB8:SkyrimSewers.esp", "SSewersSolitudeManhole");
        var ce = SwitchWords.Of(enc.Kind, enc.Summary, Census)!;
        var encLine = SwitchWords.Line(enc, ce, false);
        Assert.Equal("WRScafGuardTowerBase01Test (SurWR.esp) appears when PlankwayDisabler (SurWR.esp), off when a game starts, flips and closes over SSewersSolitudeManhole (SkyrimSewers.esp), 12.5 u deep. "
                     + "What flips this is known: a quest stage or a script on an object.", encLine);
        Assert.Contains("Seen flipping it: quest SwQ stage 10 (SwQ_QF.Fragment_3: Alias_x.GetRef().Enable()).", SwitchWords.Detail(enc, ce));

        // an arriving object inside the other; no census: neither start state nor seen triggers are claimed
        var ins = Row("STATE-CONTACT@2BA380:SurWR.esp@Unknown", "Contact StateConditional under CWHeimskrNewHome (Skyrim.esm): 259CA7:SurWR.esp WhiterunHeimskrCampBed [Furniture Bedroll01F] arrives — Sunk: the arriving dependent sits 23.5u inside something enabled in the state in 01A270:Skyrim.esm (ext)", "035CB8:SkyrimSewers.esp", "SSewersSolitudeManhole");
        Assert.Equal("WRScafGuardTowerBase01Test (SurWR.esp) appears when CWHeimskrNewHome (Skyrim.esm) flips and sits 23.5 u inside SSewersSolitudeManhole (SkyrimSewers.esp). SkyWright could not tell what flips this.",
                     SwitchWords.Line(ins, SwitchWords.Of(ins.Kind, ins.Summary, null)!, false));

        // a blocked path after a switch: one object, no other
        var route = Row("STATE-ROUTE@2BA380:SurWR.esp@Unknown", "Route StateConditional under PlankwayDisabler (SurWR.esp): 259CA7:SurWR.esp [Static WRScafGuardTowerBase01Test] arrives — LikelyBlocked: cuts the path line at capsule width with 96 u open beside it in WhiterunWindDistrict03 (ext)", null, null);
        var rl = SwitchWords.Line(route, SwitchWords.Of(route.Kind, route.Summary, null)!, false);
        Assert.Equal("WRScafGuardTowerBase01Test (SurWR.esp) appears when PlankwayDisabler (SurWR.esp) flips and likely blocks a path NPCs walk. SkyWright could not tell what flips this.", rl);

        // a sentence of no shape this reads keeps the row as it was
        Assert.Null(SwitchWords.Of("STATE-CONTACT@x@Unknown", "something else entirely", Census));
    }

    /// <summary>The run copy (Piranha's manual test of 2026-12-08), read as the app reads it: the row he named says its
    /// line in full, and every row of the check is read, says when its switch is on and whether its trigger is known, in
    /// plain words, under the one section name both tabs use.</summary>
    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void TheRunCopysSwitchRowsSayWhatSwitchesHowAndWhatFlipsIt()
    {
        var dir = Environment.GetEnvironmentVariable("WB_RUNCOPY_BUNDLE")!;
        var whole = BundleConflicts.Read(dir, "candidate-01", Path.Combine(dir, "verify.json"), "verify: the run copy's own verdict").In(ReportMode.Everything);
        var rows = whole.Findings.Where(f => f.CheckId == SwitchWords.CheckId).ToList();
        Assert.Equal(14, rows.Count);   // the check's differential rows the app reads (85 in its file)
        var log = new StringBuilder();
        foreach (var f in rows)
        {
            Assert.NotNull(f.Switch);
            var line = FindingWords.Participants(f);
            Plain(line); Plain(f.Summary);
            Assert.True(line.Contains(" when a game starts, flips", StringComparison.Ordinal), line);
            Assert.True(line.EndsWith(SwitchWords.Unknown, StringComparison.Ordinal) || line.Contains("What flips this is known: ", StringComparison.Ordinal), line);
            Assert.Equal(f.Kind.EndsWith("@Triggered", StringComparison.Ordinal), f.Switch!.TriggerKnown);
            Assert.Equal("Clashes after a switch", FindingWords.KindTitle(f.Kind));
            if (log.Length < 6000) log.AppendLine($"{line}\n    {f.Summary}");
        }
        var manhole = rows.Single(f => f.RefKey == "259CA7:SurWR.esp" && f.OtherKey == "035CB8:SkyrimSewers.esp");
        Assert.Equal("WRScafGuardTowerBase01Test (SurWR.esp) goes away when PlankwayDisabler (SurWR.esp), on when a game starts, flips; "
                     + "SSewersSolitudeManhole (SkyrimSewers.esp) then sits 32.7 u inside what is there instead. SkyWright could not tell what flips this.",
                     FindingWords.Participants(manhole));
        if (Environment.GetEnvironmentVariable("WB_RUNCOPY_OUT") is { Length: > 0 } outDir)
            File.WriteAllText(Path.Combine(outDir, "switch-rows.txt"), $"{rows.Count} rows\n\n{log}");
    }
}

/// <summary>Item 44: an issue row that names two objects (a switch row) opens with both marked, keyed and kept by Isolate,
/// as an Overlap row's are: each is the other's partner, and an open conflict row's other object still comes first.</summary>
[Trait("tier", "unit")]
public sealed class IssuePartnerTests
{
    [Fact]
    public void AnIssueRowsTwoObjectsAreEachOthersPartner()
    {
        var scaffold = Mutagen.Bethesda.Plugins.FormKey.Factory("259CA7:SurWR.esp");
        var manhole = Mutagen.Bethesda.Plugins.FormKey.Factory("035CB8:SkyrimSewers.esp");
        var pair = Shell.PairOf("259CA7:SurWR.esp", "035CB8:SkyrimSewers.esp");
        Assert.Equal(manhole, Shell.PartnerOf(scaffold, null, pair));
        Assert.Equal(scaffold, Shell.PartnerOf(manhole, null, pair));
        Assert.Null(Shell.PartnerOf(Mutagen.Bethesda.Plugins.FormKey.Factory("000801:A.esp"), null, pair));
        // a row with one object names no partner
        Assert.Null(Shell.PairOf("259CA7:SurWR.esp", null));
        Assert.Null(Shell.PartnerOf(scaffold, null, null));
    }
}
