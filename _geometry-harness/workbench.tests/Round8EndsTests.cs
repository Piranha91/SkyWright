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
}
