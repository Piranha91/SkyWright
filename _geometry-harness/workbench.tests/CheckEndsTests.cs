using System.Text.RegularExpressions;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The owner's rule (2026-12-01): a check never reads "did not finish", "did not complete" or "not complete";
/// for each way it can end without a result the page says what happened and what to try. The sentences have one home
/// (<see cref="CheckEnds"/>, keyed by the scan's own reason), and every reason runcontrol's source can write has one, so a
/// new reason cannot fall back to a vague line.</summary>
[Trait("tier", "unit")]
public sealed class CheckEndsTests
{
    internal static readonly string[] Vague = { "did not finish", "did not complete", "not complete", "didn't finish" };

    /// <summary>The ledger statuses runcontrol's source writes (its self-tests left out): every blocked(...) reason, the
    /// statuses Executor.Account and Ledger.Transition are given as literals, Finish's fallback, and rejected(cause) for
    /// every cause its validators and Finish name.</summary>
    internal static SortedSet<string> ReasonsRuncontrolWrites() => ReasonsIn(Path.Combine(ReviewSpeedPart2Tests.RepoRoot(), "_geometry-harness", "runcontrol"));

    internal static SortedSet<string> ReasonsIn(string dir)
    {
        var got = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var f in Directory.EnumerateFiles(dir, "*.cs").Where(f => !Path.GetFileName(f).StartsWith("SelfTest", StringComparison.Ordinal)))
        {
            var s = File.ReadAllText(f);
            foreach (Match m in Regex.Matches(s, @"""blocked\(([a-z-]+)\)""")) got.Add($"blocked({m.Groups[1].Value})");
            if (s.Contains("\"blocked(prerequisite:{", StringComparison.Ordinal)) got.Add("blocked(prerequisite:loadability.masters-and-order)");
            foreach (Match m in Regex.Matches(s, @"\bAccount\([^,;]+,[^,;]+, *""([a-z-]+(?:\([a-z-]+\))?)""")) got.Add(m.Groups[1].Value);
            foreach (Match m in Regex.Matches(s, @"\bTransition\([^\n;]*?part(?:""\))?(?: as string)?, *\$?""([a-z-]+)(\(\{\w+\}\))?""")) got.Add(m.Groups[1].Value + (m.Groups[2].Success ? "(x)" : ""));
            foreach (Match m in Regex.Matches(s, @"execution \?\? ""([a-z-]+)""")) got.Add(m.Groups[1].Value);
            foreach (Match m in Regex.Matches(s, @"\bReject(?:ion)?\(""([a-z-]+)""|\[""cause""\] = ""([a-z-]+)""")) got.Add($"rejected({(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)})");
            // Validator passes RecordExclusions.Cause, shared by the writer and receipt verifier.
            if (Path.GetFileName(f) == "RecordExclusions.cs")
                foreach (Match m in Regex.Matches(s, @"\bconst string Cause = ""([a-z-]+)""")) got.Add($"rejected({m.Groups[1].Value})");
            // any rejected(…) or stopped(…) literal, wherever it is written
            foreach (Match m in Regex.Matches(s, @"""((?:rejected|stopped)\([a-z-]+\))""")) got.Add(m.Groups[1].Value);
            // a status passed through a variable: for each local this file hands Account, every literal assigned to it (a value
            // right after =, ? or :, not one it is compared with) and the first of a (name, cause) tuple (its second is a cause)
            foreach (var name in Regex.Matches(s, AccountVariable).Select(m => m.Groups[1].Value).Where(n => !n.Contains('.')).Distinct())
            {
                foreach (Match m in Regex.Matches(s, $@"(?<![\w.""]){name} *=(?!=) *([^;]+);"))
                    foreach (Match lit in Regex.Matches(m.Groups[1].Value, @"(?:^|[?:] *)""([a-z-]+(?:\([a-z-]+\))?)""")) got.Add(lit.Groups[1].Value);
                foreach (Match m in Regex.Matches(s, $@"\({name}, *cause\) *= *\(""([a-z-]+(?:\([a-z-]+\))?)""")) got.Add(m.Groups[1].Value);
            }
        }
        return got;
    }

    /// <summary>The places runcontrol's source hands Account a status through a variable or a helper's result (file:name),
    /// and Reject / Rejection a cause through a variable. Each value those names take is a literal elsewhere in the same
    /// source, which <see cref="ReasonsIn"/> reads; a new such place is not read, so it is listed here only after someone
    /// has read where its values come from.</summary>
    const string AccountVariable = @"\bAccount\([^,;]+,[^,;]+, *(?:\([A-Za-z]+\))?([A-Za-z_][A-Za-z_0-9.]*) *,";

    internal static SortedSet<string> PassedThroughVariables(string dir)
    {
        var got = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var f in Directory.EnumerateFiles(dir, "*.cs").Where(f => !Path.GetFileName(f).StartsWith("SelfTest", StringComparison.Ordinal)))
        {
            var s = File.ReadAllText(f);
            foreach (Match m in Regex.Matches(s, AccountVariable)) got.Add($"{Path.GetFileName(f)}:{m.Groups[1].Value}");
            foreach (Match m in Regex.Matches(s, @"\bReject(?:ion)?\(([A-Za-z_][A-Za-z_0-9.]*) *,")) got.Add($"{Path.GetFileName(f)}:{m.Groups[1].Value}");
        }
        return got;
    }

    // the places today, each read by hand: EvaluateRun hands (string)st only where st is "unsupported"; GenericRows' placeholder and argv rules return ("blocked(…)", why) tuples;
    // SweepRows' status is $"blocked(prerequisite:{pre})", a literal (status, cause) tuple or a ternary of literals, st a
    // ternary of blocked(…) literals, and gate a ("blocked(…)", why) tuple
    static readonly string[] ReadByHand = { "EvaluateRun.cs:st", "GenericRows.cs:refused.status", "GenericRows.cs:unfilled.status", "SweepRows.cs:gate.Value.status", "SweepRows.cs:st", "SweepRows.cs:status", "Validator.cs:RecordExclusions.Cause" };

    /// <summary>Lane 7, item 10: the completeness test also reads a status passed through a variable (every literal assigned
    /// to a local named status or st, and the first of a (status, cause) tuple) and any rejected(…) or stopped(…) literal, and
    /// it goes red on a new place that hands Account or Reject a variable it does not read.</summary>
    [Fact]
    public void TheCompletenessTestReadsReasonsPassedThroughAVariable()
    {
        var dir = Path.Combine(Path.GetTempPath(), "hc-wb-reasons-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Made.cs"), """
                string status = gone ? "blocked(made-up-a)" : "rejected(made-up-b)";
                (status, cause) = ("skipped-made-up", "budget-exhausted");
                status = Ev.Eq(st, "not-this") ? "made-up-d" : "made-up-e";
                string st = "stopped(made-up-c)";
                ex.Account(check, arm, status, null, "why");
                ex.Account(check, arm, mystery, null, "why");
                rej.Add(Rejection(causeVar, "why"));
                """);
            var got = ReasonsIn(dir);
            foreach (var r in new[] { "blocked(made-up-a)", "rejected(made-up-b)", "skipped-made-up", "made-up-d", "made-up-e", "stopped(made-up-c)" }) Assert.Contains(r, got);
            Assert.DoesNotContain("budget-exhausted", got); Assert.DoesNotContain("not-this", got);
            Assert.Equal(new[] { "Made.cs:causeVar", "Made.cs:mystery", "Made.cs:status" }, PassedThroughVariables(dir));
        }
        finally { Directory.Delete(dir, true); }
        // runcontrol itself: every place it passes a status through a variable has been read
        var real = PassedThroughVariables(Path.Combine(ReviewSpeedPart2Tests.RepoRoot(), "_geometry-harness", "runcontrol"));
        Assert.True(real.SetEquals(ReadByHand), $"places that hand Account or Reject a variable, not yet read by hand: {string.Join(", ", real.Except(ReadByHand))}; listed but gone: {string.Join(", ", ReadByHand.Except(real))}");
    }

    // a row that is a result or a setup with nothing to do, not an ending without a result
    static readonly string[] NotAnEnding = { "completed", "reused", "not-applicable", "skipped-user", "not-opted-in", "held-back", "excluded" };

    [Fact]
    public void EveryReasonTheScanCanWriteHasItsOwnPlainSentence()
    {
        var reasons = ReasonsRuncontrolWrites();
        // the source was read: its prerequisite block, a missing program, a crash's exit, the deadline and the lighting refusal
        foreach (var known in new[] { "blocked(prerequisite:loadability.masters-and-order)", "blocked(tool-missing)", "rejected(exit-nonzero)", "rejected(all-versions-excluded)", "stopped(deadline)", "blocked(lighting-arrangements)", "failed", "interrupted" })
            Assert.Contains(known, reasons);
        Assert.True(reasons.Count >= 45, $"read only {reasons.Count} reasons from runcontrol's source: {string.Join(", ", reasons)}");
        var missing = reasons.Where(r => !NotAnEnding.Contains(r) && !ScanPipeline.RefusedByDesign(r) && !CheckEnds.Knows(r)).ToList();
        Assert.True(missing.Count == 0, $"{missing.Count} reason(s) runcontrol can write have no sentence of the page's own: {string.Join(", ", missing)}");
        // each sentence is its own (never the raw-reason lead-in), names the check, says what to try, and is never vague
        foreach (var r in reasons.Where(r => !NotAnEnding.Contains(r) && !ScanPipeline.RefusedByDesign(r)).Append(CheckEnds.Crashed).Append(CheckEnds.NotReached))
        {
            var e = CheckEnds.For(r, "Lost navmesh edits");
            Assert.True(e.Kind != "unknown", r);
            Assert.Contains("\"Lost navmesh edits\"", e.Sentence);
            if (r.Contains('(')) Assert.DoesNotContain(r, e.Sentence);   // never the raw reason
            Assert.True(Vague.All(v => !e.Sentence.Contains(v, StringComparison.OrdinalIgnoreCase) && !e.Word.Contains(v, StringComparison.OrdinalIgnoreCase)), $"{r}: {e.Word} / {e.Sentence}");
            Assert.True(StartPageWordsTests.Banned.All(b => !Regex.IsMatch(e.Sentence + " " + e.Word, $@"\b{b}", RegexOptions.IgnoreCase)), $"{r}: {e.Sentence}");
        }
        // a prerequisite is named by its title, and what to fix is that check's report
        Assert.Equal("\"Reverted cell settings\" needs \"Missing masters and load order\" to have a passing result on this load order first, and it has none, so \"Reverted cell settings\" did not run. Check again; if it happens again, send the scan's log (named under Details).",
            CheckEnds.For("blocked(prerequisite:loadability.masters-and-order)", "Reverted cell settings").Sentence);
        // a reason nobody wrote a sentence for still says what the scan said, after a plain lead-in
        Assert.Equal("\"Lost navmesh edits\" ended without a result; the scan's own reason: blocked(something-new).", CheckEnds.For("blocked(something-new)", "Lost navmesh edits").Sentence);
    }

    /// <summary>The lighting refusal that a plugin's header could not be read is a failure with its own sentence; the
    /// other refusal sentences runcontrol writes for lighting (read from LightingArrangements.cs) are not that one.</summary>
    [Fact]
    public void AnUnreadablePluginHeaderIsToldApartFromLightingsRefusals()
    {
        var src = File.ReadAllText(Path.Combine(ReviewSpeedPart2Tests.RepoRoot(), "_geometry-harness", "runcontrol", "LightingArrangements.cs"));
        var notes = Regex.Matches(src, @"(?:refusal = |return )\$?""([^""]+\.)""").Select(m => m.Groups[1].Value).ToList();
        var header = notes.Where(n => n.StartsWith("The header of ", StringComparison.Ordinal)).ToList();
        Assert.Single(header);
        Assert.Equal("{p}", CheckEnds.UnreadableHeader(header[0]));
        Assert.All(notes.Except(header), n => Assert.Null(CheckEnds.UnreadableHeader(n)));
        var e = CheckEnds.For("blocked(lighting-arrangements)", "Orphaned or blocked lights", CheckEnds.UnreadableHeader("The header of Odd.esp could not be read, so its masters are unknown; check that the file is a plugin and readable."));
        Assert.Equal("unreadable-plugin", e.Kind);
        Assert.Equal("\"Orphaned or blocked lights\" could not read the header of Odd.esp, so it does not know which plugins Odd.esp needs. Check that Odd.esp is a working plugin (it opens in xEdit), then check again.", e.Sentence);
    }
}
