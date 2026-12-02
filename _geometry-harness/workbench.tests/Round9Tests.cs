using System.Text.Json;
using SkyWright.RunLog;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Review of round 8: three sentences the page showed were false in a case a modder can reach. Each test here
/// builds that case and asserts the words are true for it.</summary>
[Trait("tier", "unit")]
public sealed class Round9Tests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-r9-" + Guid.NewGuid().ToString("N"));
    public Round9Tests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    string Store(params RunRecord[] runs)
    {
        var store = Path.Combine(_root, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(store);
        File.WriteAllLines(Path.Combine(store, "history.jsonl"), runs.Select(r => JsonSerializer.Serialize(r, RunContract.Json)));
        return store;
    }

    static int _n;
    static RunRecord Run(RunOutcome outcome, string? error, int? exit = null, RunStatus status = RunStatus.Completed) => new()
    {
        RunId = $"aprobe-{Interlocked.Increment(ref _n)}", Op = "aprobe", Status = status, Outcome = outcome, Error = error, ExitCode = exit,
        StartedUtc = DateTimeOffset.UtcNow.AddSeconds(-60 + _n), WallSeconds = 5,
    };

    static string Line(string store) => ProbeRuns.Of(store, "aprobe", aborted: false, runEnded: true, DateTimeOffset.UtcNow, first: null).Line;

    /// <summary>Must-fix 2. ChildRunner.Finish records every non-zero exit as RunOutcome.Refused with "exit code K"
    /// (ChildRunner.cs:386), so the record cannot tell a refusal from an error: the line says the exit code and nothing
    /// more. A run that failed with its own sentence (RunLog.Fail: ChildRunner.cs:243, scopeprobe's ScopeOutcome.cs:29)
    /// still ended with an error in its own words; a run its deadline or containment stopped (RunLog.StopAtDeadline,
    /// StopUncontained: Cancelled) was stopped.</summary>
    [Fact]
    public void AnExitCodeIsSaidAsAnExitCodeNeverAsARefusal()
    {
        var one = Line(Store(Run(RunOutcome.Refused, "exit code 1", 1), Run(RunOutcome.Ok, null, 0), Run(RunOutcome.Ok, null, 0)));
        Assert.StartsWith("1 of 3 runs ended with exit code 1;", one);
        Assert.DoesNotContain("refused", one);
        Assert.DoesNotContain("own words", one);   // "exit code 1" is not a sentence of its own

        // two runs with different codes: neither code is said of both
        var two = Line(Store(Run(RunOutcome.Refused, "exit code 1", 1), Run(RunOutcome.Refused, "exit code 3", 3)));
        Assert.StartsWith("2 of 2 runs ended with exit codes 1 and 3;", two);

        // a Windows status exit, which ChildRunner writes unsigned in its text and signed in the record
        var crash = Line(Store(Run(RunOutcome.Refused, "exit code 3221225477", -1073741819)));
        Assert.StartsWith("1 of 1 run ended with exit code 3221225477;", crash);

        var err = Line(Store(Run(RunOutcome.Error, "the plugin list could not be read", 2), Run(RunOutcome.Ok, null, 0)));
        Assert.StartsWith("1 of 2 runs ended with an error (its own words: the plugin list could not be read);", err);

        var mixed = Line(Store(Run(RunOutcome.Refused, "exit code 1", 1), Run(RunOutcome.Unknown, "deadline-exceeded: 600 s", status: RunStatus.Cancelled), Run(RunOutcome.Ok, null, 0)));
        Assert.StartsWith("1 of 3 runs ended with exit code 1 and 1 was stopped (its own words: deadline-exceeded: 600 s);", mixed);
        Assert.DoesNotContain("error", mixed);
    }
}
