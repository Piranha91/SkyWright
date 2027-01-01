using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 33, review of round 6 point 12: Earlier results says which held-back checks ran. Two runs that differ only
/// by a held-back check that ran show differently: one names it, in the held-back colour's line with its "Not validated"
/// note as the tooltip, and the other names none.</summary>
[Trait("tier", "unit")]
public sealed class EarlierResultsHeldTests : IDisposable
{
    const string Held = "loadability.missing-assets";
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-earlier-held-" + Guid.NewGuid().ToString("N"));

    public EarlierResultsHeldTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    string Ledger(string name, params (string Check, string Status)[] entries)
    {
        string path = Path.Combine(_root, name + ".json");
        var rows = entries.Select(e => $"\"{e.Check}__baseline\": {{\"checkId\": \"{e.Check}\", \"armId\": \"baseline\", \"status\": \"{e.Status}\"}}");
        File.WriteAllText(path, "{\"schemaVersion\": 2, \"entries\": {" + string.Join(", ", rows) + "}}");
        return path;
    }

    [Fact]
    public void Two_runs_differing_only_by_a_held_back_check_that_ran_show_differently()
    {
        var with = ResultPair.RanIn(Ledger("with", ("geometry.object-overlap", "completed"), (Held, "completed")));
        var without = ResultPair.RanIn(Ledger("without", ("geometry.object-overlap", "completed")));
        Assert.Equal(new[] { "geometry.object-overlap", Held }, with);
        var line = ResultRules.HeldRan(with);
        Assert.NotNull(line);
        Assert.Equal($"Ran a check not validated: {ProbeNames.Of(Held)}", line!.Value.Text);
        Assert.Equal($"{ProbeNames.Of(Held)}: {PipelineView.HeldNote(Held)}", line.Value.Tip);
        Assert.Null(ResultRules.HeldRan(without));
        // a held-back check that did not run (failed, or held back and not switched on) is not named
        Assert.Null(ResultRules.HeldRan(ResultPair.RanIn(Ledger("failed", (Held, "failed"), ("geometry.object-overlap", "reused")))));
        // a ledger that cannot be read names nothing
        Assert.Empty(ResultPair.RanIn(Path.Combine(_root, "absent.json")));
    }
}
