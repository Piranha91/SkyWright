using SkyWright.Engine;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The stranded check's rows in a modder's words (StrandedWords), every not-judged reason the rule gives, and the
/// held tile: a check without the registry's permission for individual selection is greyed with its reason.</summary>
[Trait("tier", "unit")]
public sealed class StrandedWordsTests
{
    [Fact]
    public void The_title_and_both_skip_reasons_describe_the_limit_of_the_player_evidence()
    {
        var id = StrandedWords.CheckId;
        var check = Assert.Single(Launcher.Registry(), c => c.Id == id);
        Assert.True(check.Held);
        Assert.Equal("Distance from NPC walking ground", ProbeNames.Title(id));
        Assert.Contains("NPC", check.Title);
        // The greyed tile reads the registry's sentence and the Details page says it in its own words
        // (LauncherUiTests: never the registry's quoted). Both must state the same limit.
        Assert.Equal(check.HeldReason, new Launcher().WhyNotHere(check));
        Assert.Contains("none of four", check.HeldReason);
        Assert.NotEqual(check.HeldReason, ProbeNames.HeldWhy(id));
        Assert.Contains("none of four", Launcher.HeldReasonOf(id));
        Assert.Contains("NPC", ProbeNames.Says(id));
    }

    [Fact]
    public void Help_separates_trials_of_the_rule_from_player_access_and_unreadable_cases()
    {
        string how = ProbeHelp.Of(StrandedWords.CheckId)!.How;
        foreach (var fact in new[] { "10 of 15", "15 of 16", "383 units", "138", "162", "Falkreath",
                     "three could not be assessed", "13 of 24", "two missed", "nine could not be assessed" })
            Assert.Contains(fact, how);
        Assert.DoesNotContain("the distance at which the player can use something", how);
    }

    // words a modder should never meet in the rows or the tile
    static readonly string[] Banned = { "own view", "form", "optIn", "opt-in", "bound", "emit", "predicate", "STRANDED", "Unmeasured", "Holds", "winning" };

    static void Plain(string text)
    {
        foreach (var b in Banned)
            Assert.False(System.Text.RegularExpressions.Regex.IsMatch(text, $@"\b{System.Text.RegularExpressions.Regex.Escape(b)}\b"), $"'{b}' in: {text}");
    }

    // strandprobe's summary shapes (StrandEmit.Summary)
    static string Reported(string cls) =>
        $"Light Lux_NorthFakeFlicker from Lux.esp in MorthalAlvasHouse: 612.8 u from walkable ground with COTN - Morthal.esp's navmesh, 99.9 u with the navmesh its mod was made with; {cls}";
    static string NotJudged(string why) => $"Static SfStatic from SfA.esp in SfRoom01: not judged, {why}";

    [Fact]
    public void Unreadable_pose_explains_the_count_and_identifies_the_object_in_both_filters()
    {
        var row = new ConflictRow("row", StrandedWords.CheckId, "STRANDED", "SfA.esp", "SfB.esp",
            NotJudged("its shape could not be read: its shape is posed at run time"), "000809:SfA.esp", null,
            HarnessShared.PhysicalState.Unmeasured, "SfRoom01", "Static", "SfStatic", null, null, "", true)
            { Standing = RowScope.NotTested };
        Assert.Contains("animation", ScanScope.NotTestedWhy(row));
        Assert.DoesNotContain("animation sets", ScanScope.NotTestedWhy(row));
        Assert.Contains("a switch", ScanScope.NotTestedWhy(row));
        Assert.DoesNotContain("animation", StrandedWords.Reason(NotJudged(
            "the shape of another object nearby is uncertain (its shape is posed at run time)")));
        Assert.Contains("SfStatic", StrandedWords.Sentence(row.CheckId, row.Summary));
        var reported = row with { Identity = "clash", Physical = HarnessShared.PhysicalState.Holds,
            Standing = RowScope.Conflict, Summary = Reported("decoration (light)") };
        var ran = new CheckStatus(row.CheckId, "ran", 0, null);
        BundleConflicts View(ReportMode mode, CheckStatus status, params ConflictRow[] rows) =>
            new BundleConflicts { Dir = "test", PlanId = "fixture", Arm = "both", Targets = [], VerifyPath = "",
                VerifySummary = "test", Checks = [status], Rows = rows, Notes = [], EmitsRead = [] }.In(mode);
        foreach (var mode in new[] { ReportMode.LoadOrder, ReportMode.Everything })
        {
            var both = View(mode, ran, row, reported);
            Assert.Same(reported, Assert.Single(both.Rows));
            var count = Assert.Single(both.Checks);
            Assert.Equal(1, count.NotTested);
            Assert.Equal(1, count.Rows);
            Assert.Contains("animation", CheckStatusWords.Short(count));
            Assert.Contains("000809:SfA.esp", count.NotTestedDetails);
            var clear = Assert.Single(View(mode, ran).Checks);
            Assert.Equal(0, clear.NotTested);
            Assert.Equal("nothing found", CheckStatusWords.Short(clear));
            var skipped = Assert.Single(View(mode, ran with { State = "unsupported", Why = "missing floor data", Rows = null }).Checks);
            Assert.Contains("missing floor data", Shell.CheckStateWords(skipped).Words);
            var gap = Assert.Single(View(mode, ran, row).Checks);
            Assert.DoesNotContain("nothing found", CheckStatusWords.Short(gap));
            var second = row with { Identity = "trapdoor", RefKey = "000802:SfA.esp", RefBaseEditorId = "SfTrapdoor" };
            var saved = Assert.Single(View(mode, ran, row, second).Checks);
            Assert.Equal("Skipped 2 objects. The position or visible parts depend on animation or a switch in game. "
                + "SkyWright could not measure the distance from NPC walking ground.", CheckStatusWords.Short(saved));
            var animated = NotJudged("its shape could not be read: the model has an animation controller and its position in game is uncertain");
            var fresh = Assert.Single(View(mode, ran, row with { Summary = animated }, second with { Summary = animated }).Checks);
            Assert.StartsWith("Skipped 2 objects. The model has an animation controller", CheckStatusWords.Short(fresh));
            Assert.Contains("000802:SfA.esp", fresh.NotTestedDetails);
            Assert.Contains("000809:SfA.esp", fresh.NotTestedDetails);
            var mixed = Assert.Single(View(mode, ran, row, second with
                { Summary = NotJudged("its shape could not be read: its model file could not be found") }).Checks);
            string words = CheckStatusWords.Short(mixed);
            Assert.Contains("animation", words);
            Assert.Contains("model file", words);
            Assert.DoesNotContain("because its shape could not be read because", words);
            Assert.DoesNotContain("because 1:", words);
        }
    }

    [Fact]
    public void A_reported_row_names_the_object_the_two_mods_the_room_and_the_distances_in_units()
    {
        var s = StrandedWords.Sentence(StrandedWords.CheckId, Reported("decoration (light)"))!;
        Assert.Equal("A light from Lux.esp in MorthalAlvasHouse is 613 units from NPC walking ground with COTN - Morthal.esp's navmesh. "
                     + "The distance was 100 units with the navmesh Lux.esp was made for. The player may still be able to reach it. It is a light.", s);
        Plain(s);
    }

    [Theory]
    [InlineData("scripted or quest object (demands remediation)", "the player may need to reach it")]
    [InlineData("AI marker", "Characters use it")]
    [InlineData("decoration", "It is decoration.")]
    [InlineData("decoration (light)", "It is a light.")]
    public void Each_class_has_its_sentence(string cls, string says)
    {
        var s = StrandedWords.Sentence(StrandedWords.CheckId, Reported(cls))!;
        Assert.Contains(says, s);
        Plain(s);
    }

    static NavDistance M(double d) => new("measured", null, d, 0, d, "000800:SfMaster.esm", 0);
    static readonly NavDistance Refused = new("refused", "no navmesh triangle in the cells searched", null, null, null, null, null);
    static readonly StrandedClearance Far = new(true, 400, "SfWall (000801:SfC.esp)", null, null);

    /// <summary>Every not-judged path of StrandedRule.Decide, with its sentence in the app.</summary>
    public static IEnumerable<object[]> Reasons() => new[]
    {
        new object[] { new StrandedFacts(false, M(300), M(100), Far, "its model file could not be found", "Static", "X", false), "Its shape could not be read" },
        new object[] { new StrandedFacts(false, Refused, M(100), Far, null, "Static", "X", false), "Its distance from walkable ground could not be measured" },
        new object[] { new StrandedFacts(false, M(300), M(100), new(false, null, null, null, null), null, "Static", "X", false), "No other mod's solid object" },
        new object[] { new StrandedFacts(false, M(300), M(100), new(true, 0, "SfWall (000801:SfC.esp)", null, null), null, "Static", "X", false), "It touches SfWall" },
        new object[] { new StrandedFacts(false, M(300), M(100), new(true, 400, "SfWall", 50, "SfBox (000802:SfC.esp)"), null, "Static", "X", false), "could not be settled" },
        new object[] { new StrandedFacts(false, M(160), M(100), Far, null, "Static", "X", false), "within 12 u of the 150 u reach" },
    };

    [Theory]
    [MemberData(nameof(Reasons))]
    public void Each_not_judged_reason_reads_as_a_sentence(StrandedFacts f, string says)
    {
        var v = StrandedRule.Decide(f);
        Assert.Equal(StrandedState.NotJudged, v.State);
        var s = StrandedWords.Sentence(StrandedWords.CheckId, NotJudged(v.Reason))!;
        Assert.StartsWith("A static from SfA.esp in SfRoom01: not judged. ", s);
        Assert.Contains(says, s, StringComparison.OrdinalIgnoreCase);
        Plain(s);
    }

    [Fact]
    public void Another_checks_row_or_an_unknown_shape_gets_no_sentence()
    {
        Assert.Null(StrandedWords.Sentence("geometry.object-overlap", Reported("decoration")));
        Assert.Null(StrandedWords.Sentence(StrandedWords.CheckId, "something else"));
    }

    [Fact]
    public void A_check_the_registry_holds_is_greyed_with_one_plain_sentence_read_from_the_field()
    {
        var held = Launcher.Registry().Where(c => c.Held && !c.RequiresExplicitSelection).ToList();
        Assert.Contains(held, c => c.Id == StrandedWords.CheckId);
        var l = new Launcher();
        // each held check gives its own reason when the registry names one (heldWhy), else the general one
        foreach (var c in held) { Assert.Equal(c.HeldReason ?? Launcher.HeldWhy, l.WhyNotHere(c)); Plain(l.WhyNotHere(c)!); Assert.Single(System.Text.RegularExpressions.Regex.Matches(l.WhyNotHere(c) + ".", @"[.!?](\s|$)")); }
        Assert.Contains(held, c => c.Id == "loadability.dangling-references" && c.HeldReason == "it is held back until it has found a real clash between two mods");
        // the same check not held is not greyed: the field decides, not the id
        Assert.Null(l.WhyNotHere(held[0] with { Held = false }));
        Plain(Launcher.HeldWhy);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(Launcher.HeldWhy + ".", @"[.!?](\s|$)"));
    }

    [Fact]
    public void Individual_selection_permission_comes_from_the_registry_not_the_check_id()
    {
        var c = Assert.Single(Launcher.Registry(), c => c.Id == OcclusionRows.CheckId);
        var l = new Launcher();
        Assert.True(c.Held);
        Assert.True(c.RequiresExplicitSelection);
        Assert.Null(l.WhyNotHere(c));
        Assert.Null(l.WhyNotHere(c with { Id = "fixture.other-held-check" }));
        Assert.Equal(c.HeldReason, l.WhyNotHere(c with { AllowExplicitSelection = false }));
        Assert.False((c with { Held = false }).RequiresExplicitSelection);
    }
}
