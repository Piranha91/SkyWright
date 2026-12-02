using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Review of round 7: two endings still said something false. Each sentence here says only what the scan's own
/// record establishes (the ledger row's status, its detail and which load order the row is on), shows the check's own
/// refusal line where the row carries it, and gives advice only where it can help.</summary>
[Trait("tier", "unit")]
public sealed class Round8EndsTests
{
    const string T = "Overlapping objects";
    const string Lead = "the child refused the CONFIGURATION itself (exit 2, a refusal marker, no output): the game would not load it as written - the child's refusal: ";

    // the refusal lines the order readers print (OrderMasters.Sentence, HarnessOrderCli.EnableRefusal and ProfileMismatch,
    // through scopeprobe's "REFUSED: " lead), as runcontrol's Validator quotes them in the row's detail (Python's repr: double
    // quotes around a line with a ' and no ", single quotes and \' otherwise)
    internal const string MissingMaster = "REFUSED: MISSING MASTER - 'Patch.esp' masters 'Base.esm', which this order does not load, and the game refuses to start on a missing master; switch 'Base.esm' on, then run again.";
    internal const string CannotEnable = "REFUSED: CANNOT ENABLE - 'New.esp' has no load-order position: loadorder.txt does not list it, so this run would measure the order without it; install the mod that provides 'New.esp', then run again.";
    internal const string ProfileMismatch = "REFUSED: PROFILE MISMATCH - candidate 'c.json' names no BaseProfile, so nothing says which profile its plugin and mod names belong to; add \"BaseProfile\": \"Lab\" if it was built on profile 'Lab', or rebuild it there, then run again.";
    internal static string Detail(string line) => Lead + (line.Contains('\'') && !line.Contains('"') ? "\"" + line + "\"" : "'" + line.Replace("\\", "\\\\").Replace("'", "\\'") + "'");

    /// <summary>Must-fix 1. rejected(illegal-configuration) (Validator.cs: exit 2, a refusal marker, no output, a kind that
    /// reads a load order) covers every refusal marker (Validator.cs RefusedRe: REFUSED, MISSING MASTER, CANNOT ENABLE,
    /// PROFILE MISMATCH). The sentence never sends the modder to "Missing masters and load order" (which may be the check
    /// that ended this way, or has passed); it shows the check's own refusal line from the row's detail, says which load
    /// order it refused, and says the game would not load it only for a missing master.</summary>
    [Fact]
    public void ALoadOrderTheGameWouldNotLoadShowsTheChecksOwnRefusal()
    {
        var mm = CheckEnds.For("rejected(illegal-configuration)", T, detail: Detail(MissingMaster), side: CheckEnds.With);
        Assert.Equal("load-order", mm.Kind);
        Assert.Equal("refused the load order", mm.Word);
        Assert.Equal("\"Overlapping objects\" found that the game would not load your load order with the ticked mods as written, because a plugin in it needs a master that is not loaded, so it has no result. "
            + $"Its own words: \"{MissingMaster}\" Fix that in your load order, then check again; its log (Details says where) holds the rest.", mm.Sentence);
        Assert.Equal("\"Overlapping objects\" found that the game would not load your load order without the ticked mods as written, because a plugin in it needs a master that is not loaded, so it has no result. "
            + $"Its own words: \"{MissingMaster}\" If the master it names comes with a ticked mod, a plugin you did not tick needs that mod: tick that plugin's mod too, or fix what it names in your load order, then check again; its log (Details says where) holds the rest.",
            CheckEnds.For("rejected(illegal-configuration)", T, detail: Detail(MissingMaster), side: CheckEnds.Without).Sentence);

        var ce = CheckEnds.For("rejected(illegal-configuration)", T, detail: Detail(CannotEnable), side: CheckEnds.With);
        Assert.Equal("\"Overlapping objects\" could not set up your load order with the ticked mods, because a plugin it was to switch on is not installed or has no place in your load order, so it has no result. "
            + $"Its own words: \"{CannotEnable}\" Install the mod that provides that plugin, or switch it on once in Mod Organizer 2 so your load order lists it, then check again; its log (Details says where) holds the rest.", ce.Sentence);

        var pm = CheckEnds.For("rejected(illegal-configuration)", T, detail: Detail(ProfileMismatch), side: CheckEnds.With);
        Assert.Equal("\"Overlapping objects\" was given a load order built on another Mod Organizer 2 profile than the one this scan reads, so it has no result. "
            + $"Its own words: \"{ProfileMismatch}\" This comes from how the scan was set up, not from your mods: check again, and if it happens again, send its log (Details says where).", pm.Sentence);

        // no refusal line in the row (the log had none Validator could quote): what the row establishes, and where to read why
        Assert.Equal("\"Overlapping objects\" refused this load order, so it has no result. Its log (Details says where) says why: fix what it names, then check again.",
            CheckEnds.For("rejected(illegal-configuration)", T).Sentence);
        Assert.Equal("\"Overlapping objects\" refused your load order with the ticked mods, so it has no result. Its own words: \"REFUSED: c.json describes an order this run will not evaluate:\". Its log (Details says where) says why: fix what it names, then check again.",
            CheckEnds.For("rejected(illegal-configuration)", T, detail: Detail("REFUSED: c.json describes an order this run will not evaluate:"), side: CheckEnds.With).Sentence);

        foreach (var s in new[] { mm.Sentence, ce.Sentence, pm.Sentence, CheckEnds.For("rejected(illegal-configuration)", T).Sentence })
        {
            Assert.DoesNotContain("Missing masters and load order", s);
            Assert.DoesNotContain("error", s);
        }
        // only a missing master is said to be a load order the game would not load
        Assert.DoesNotContain("would not load", ce.Sentence + pm.Sentence + CheckEnds.For("rejected(illegal-configuration)", T).Sentence);
    }

    /// <summary>Should-fix 2. Every piece of runcontrol's text the page matches to choose a sentence is found in runcontrol's
    /// own source (its self-tests left out), and each refusal marker also in the order readers that print it, so a reworded
    /// detail turns this test red instead of quietly choosing a wrong sentence.</summary>
    [Fact]
    public void EveryDetailThePageMatchesIsInRuncontrolsSource()
    {
        string Source(string dir) => string.Concat(Directory.EnumerateFiles(Path.Combine(ReviewSpeedPart2Tests.RepoRoot(), "_geometry-harness", dir), "*.cs")
            .Where(f => !Path.GetFileName(f).StartsWith("SelfTest", StringComparison.Ordinal)).Select(File.ReadAllText));
        var runcontrol = Source("runcontrol");
        Assert.True(runcontrol.Length > 100_000, "runcontrol's source was not read");
        Assert.True(CheckEnds.Anchors.Length >= 15);
        var missing = CheckEnds.Anchors.Where(a => !runcontrol.Contains(a, StringComparison.Ordinal)).ToList();
        Assert.True(missing.Count == 0, $"runcontrol's source no longer writes: {string.Join(" | ", missing)}");
        var shared = Source("_shared");
        foreach (var mark in new[] { CheckEnds.MissingMasterMark, CheckEnds.CannotEnableMark, CheckEnds.ProfileMismatchMark })
            Assert.Contains($"\"{mark} - ", shared);
    }

    /// <summary>Should-fix 2. A detail that matches no variant gets the reason's base sentence, which claims only what the
    /// reason establishes, and the scan's own words; never a variant's claim (a time limit, "this version", a count).
    /// Should-fix 3: a registry check with a reason of its own (unsupportedReason) is said by that reason, not "update
    /// SkyWright".</summary>
    [Fact]
    public void ADetailThatMatchesNoVariantGetsTheBaseSentenceAndTheScansOwnWords()
    {
        const string Log = "the scan's log (named under Details)";
        var skipped = CheckEnds.For("skipped-budget", T, detail: "a reason worded some new way");
        Assert.Equal("not-started", skipped.Kind);
        Assert.Equal($"The scan did not start \"Overlapping objects\", so it has no result. The scan's own words: \"a reason worded some new way\". Check again; if it happens again, send {Log}.", skipped.Sentence);
        Assert.Equal("time-before", CheckEnds.For("skipped-budget", T, detail: "this run's budget of 25 minute(s) was reached 25.1 minutes into this run, before this check launched: it was planned and not evaluated").Kind);

        var registry = CheckEnds.For("unsupported", T, detail: "crashes, performance and how things look can only be seen by playing the game, which SkyWright does not start.");
        Assert.Equal("not-in-scan", registry.Kind);
        Assert.Equal("cannot run in a scan", registry.Word);
        Assert.Equal("\"Overlapping objects\" cannot run in a scan, so it has no result. The scan's own words: \"crashes, performance and how things look can only be seen by playing the game, which SkyWright does not start.\" Switch it off to leave it out of the scan.", registry.Sentence);
        Assert.DoesNotContain("update SkyWright", registry.Sentence);
        Assert.Equal("\"Overlapping objects\" cannot run in this version of SkyWright yet, so it has no result. Switch it off, or update SkyWright.",
            CheckEnds.For("unsupported", T, detail: "the registry records no CLI adapter for this check").Sentence);
        Assert.Equal("not-built", CheckEnds.For("unsupported", T, detail: "derived kind 'odd' is not one this controller computes (it computes order-evaluation and candidate-qualification)").Kind);

        Assert.Equal("On your load order with the ticked mods, \"Overlapping objects\" judged nothing of what it read, so it has no result. The scan's own words: \"nothing judged, worded some new way\". Tick a mod with more for this check to judge, or switch this check off.",
            CheckEnds.For("rejected(extraction-failed)", T, detail: "nothing judged, worded some new way", side: CheckEnds.With).Sentence);

        var form = CheckEnds.For("rejected(schema-unsupported)", T, detail: "no verdict, worded some new way");
        Assert.Equal("version", form.Kind);
        Assert.Equal($"\"Overlapping objects\" wrote its result in a form this SkyWright cannot read, so it has no result; its program may come from a different SkyWright build. The scan's own words: \"no verdict, worded some new way\". Reinstall SkyWright (or rebuild all of it), then check again; if it happens again, send {Log}.", form.Sentence);

        // a refusal detail with no quoted line, worded some new way: the base sentence, no "would not load"
        Assert.Equal("\"Overlapping objects\" refused your load order with the ticked mods, so it has no result. Its log (Details says where) says why: fix what it names, then check again.",
            CheckEnds.For("rejected(illegal-configuration)", T, detail: "the configuration was refused, worded some new way: 'MISSING MASTER - x'", side: CheckEnds.With).Sentence);
    }

    /// <summary>Should-fix 5. Every stop text occlprobe writes for a search it did not end (each literal it assigns to its
    /// stop, OcclDirectedSearch.cs and OcclCheck.cs) has the page's words, so none shows as "its own words"; a search with
    /// nowhere to look is not told that Continue prepares it again.</summary>
    [Fact]
    public void EveryStopTheSearchWritesHasItsOwnWords()
    {
        var src = string.Concat(Directory.EnumerateFiles(Path.Combine(ReviewSpeedPart2Tests.RepoRoot(), "_geometry-harness", "occlprobe"), "*.cs")
            .Where(f => !Path.GetFileName(f).Contains("SelfTest", StringComparison.Ordinal)).Select(File.ReadAllText));
        var stops = System.Text.RegularExpressions.Regex.Matches(src, @"\bstop = ([^;,]+)[;,]")
            .SelectMany(m => System.Text.RegularExpressions.Regex.Matches(m.Groups[1].Value, @"""([a-z][a-z ]+)""").Select(l => l.Groups[1].Value))
            .Where(s => s != "finite search completed").ToHashSet();
        Assert.True(stops.Count >= 5, $"read only {stops.Count} stop texts from occlprobe: {string.Join(", ", stops)}");
        foreach (var s in stops)
        {
            Assert.True(s == OcclusionRows.NoFootprint || OcclusionRows.Stops.ContainsKey(s), $"occlprobe writes the stop \"{s}\", which has no words of the page's own");
            Assert.DoesNotContain("its own words", OcclusionRows.SearchLeft(s, true));
        }
        foreach (var key in OcclusionRows.Stops.Keys) Assert.Contains($"\"{key}\"", src);
        Assert.Equal("The search stopped before it had searched everywhere: it used up its time allowance; Continue searches with one more allowance", OcclusionRows.SearchLeft("time allowance reached", true));
        Assert.Equal("The search stopped before it had searched everywhere: it reached its memory allowance; Continue searches with one more allowance", OcclusionRows.SearchLeft("memory allowance reached", true));
        Assert.Equal("The search stopped before it had searched everywhere: it was stopped; Continue prepares the search again", OcclusionRows.SearchLeft("cancelled", false));
        Assert.Equal("The search had nowhere to look: the ticked mods place nothing outdoors for it to search", OcclusionRows.SearchLeft("no exterior footprint", false));
    }

    /// <summary>Should-fix 6. A check the scan ended without running says the page's "never started", not "did not run this
    /// time"; the failed-runs line is in the page's words (LauncherUiTests holds that case).</summary>
    [Fact]
    public void ACheckTheScanNeverStartedSaysSoInThePagesWords()
    {
        var store = Path.Combine(Path.GetTempPath(), "hc-wb-r8-" + Guid.NewGuid().ToString("N"));
        var p = ProbeRuns.Of(store, "aprobe", aborted: false, runEnded: true, DateTimeOffset.UtcNow, first: null);
        Assert.Equal("never started", p.Line);
        Assert.Equal("never started", CheckEnds.For(CheckEnds.NotReached, T).Word);
    }

    internal const string Unjudged = "population 'candidate refs' judged 0 with 5896 unjudgeable: zero findings here is zero assessed subjects";

    /// <summary>Must-fix 2. rejected(extraction-failed) (Validator.cs NothingAssessed and NoneJudgedSomeNot) is on one of the
    /// two load orders, which the row says: the sentence names that one, never "in the ticked mods". What it could not judge
    /// can be an object model it could not read or an object placed with invalid numbers, so it never says "Nothing needs
    /// repairing"; the advice to tick a mod with more to judge, or switch the check off, is given only on the load order with
    /// the ticked mods, where ticking another mod changes what it reads.</summary>
    [Fact]
    public void ACheckThatJudgedNothingSaysOnWhichLoadOrder()
    {
        const string Advice = " Tick a mod with more for this check to judge, or switch this check off.";
        var with = CheckEnds.For("rejected(extraction-failed)", T, detail: Unjudged, side: CheckEnds.With);
        Assert.Equal("judged-nothing", with.Kind);
        Assert.Equal("could judge nothing", with.Word);
        Assert.Equal("On your load order with the ticked mods, \"Overlapping objects\" found 5,896 placed objects whose shape or placement it could not measure, and judged none of them, so it has no result. Details lists what it could not judge." + Advice, with.Sentence);
        Assert.Equal("On your load order without the ticked mods, \"Overlapping objects\" found 5,896 placed objects whose shape or placement it could not measure, and judged none of them, so it has no result. Details lists what it could not judge.",
            CheckEnds.For("rejected(extraction-failed)", T, detail: Unjudged, side: CheckEnds.Without).Sentence);
        // object models it could not read whole: no claim that nothing needs repairing
        var models = CheckEnds.For("rejected(extraction-failed)", T, detail: "population 'base records (strict render geometry)' judged 0 with 3 unjudgeable: zero findings here is zero assessed subjects", side: CheckEnds.With);
        Assert.Equal("On your load order with the ticked mods, \"Overlapping objects\" found 3 object models it could not read whole (a mesh missing or partly unreadable), and judged none of them, so it has no result. Details lists what it could not judge." + Advice, models.Sentence);
        // the adapter's own form, a count with no plain name
        Assert.Equal("On your load order with the ticked mods, \"Overlapping objects\" found 12 things it could not judge, and judged none of them, so it has no result. Details lists what it could not judge." + Advice,
            CheckEnds.For("rejected(extraction-failed)", T, detail: "adapter.result judged 0 with 12 unjudgeable: zero rows here is zero assessed subjects", side: CheckEnds.With).Sentence);
        // every population judged none, the first with none unjudgeable; and no detail at all
        foreach (var d in new[] { "population 'rows' judged 0 with 0 unjudgeable: zero findings here is zero assessed subjects", null })
        {
            Assert.Equal("On your load order without the ticked mods, \"Overlapping objects\" judged nothing of what it read, so it has no result.", CheckEnds.For("rejected(extraction-failed)", T, detail: d, side: CheckEnds.Without).Sentence);
            Assert.Equal("On your load order with the ticked mods, \"Overlapping objects\" judged nothing of what it read, so it has no result." + Advice, CheckEnds.For("rejected(extraction-failed)", T, detail: d, side: CheckEnds.With).Sentence);
            Assert.Equal("On this load order, \"Overlapping objects\" judged nothing of what it read, so it has no result.", CheckEnds.For("rejected(extraction-failed)", T, detail: d).Sentence);
        }
        foreach (var side in new[] { CheckEnds.With, CheckEnds.Without, null })
        {
            var s = CheckEnds.For("rejected(extraction-failed)", T, detail: Unjudged, side: side).Sentence;
            Assert.DoesNotContain("in the ticked mods", s); Assert.DoesNotContain("Nothing needs repairing", s); Assert.DoesNotContain("damaged", s);
        }
    }
}
