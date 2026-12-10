using Workbench;
using Xunit;
using Xunit.Abstractions;
using static WorkbenchTests.W1fListAndCountTests;
using static WorkbenchTests.W1gProofTests;

namespace WorkbenchTests;

/// <summary>W1g (RW1f-1; Codex Q24): the finished-scan box on a stand-in holding the other-issue cases no fixture of the sweep
/// held (<see cref="W1gStandIns"/>, "merged", read through the app's real reader), with every expected identity, count and
/// line written out by hand from what the stand-in holds, never computed by the code under test.</summary>
[Collection("Shell"), Trait("tier", "unit")]
public sealed class W1gHandOracleTests
{
    readonly ITestOutputHelper _out;
    public W1gHandOracleTests(ITestOutputHelper output) => _out = output;

    static string Said(Seen s) => $"[{s.Switches}] N {s.N}; lines:\n    " + string.Join("\n    ", s.Lines);

    /// <summary>RW1f-1 on the stand-in <c>merged</c> (W1gStandIns.Merged), by hand. N is the same 28 in both choices and every
    /// switch state: the 3 clash rows of w1d-scan (C.esp x D.esp, S.esp x Dup.esp, S.esp x Third.esp) and 25 switch-on rows
    /// (22 in the Sleeping Giant Inn, 2 in Dragonsreach, 1 tied to no place); the two switch-on rows on the pairs of C.esp x
    /// D.esp and S.esp x Third.esp are held in those rows (their lines end " · also after a switch") and never drawn on their
    /// own; S's own switch-on row in Breezehome is drawn only under "Everything" and never counted. Drawn: the rows, 20 of the
    /// 22 (the fold closed) or all 22 (opened), the 2 in Dragonsreach only with "show places with only other issues"; the
    /// one tied to no place never on this list. C.esp x D.esp marked intended hides that clash and what it holds; with
    /// "show clashes marked as intended" both are back. The line above the list and its "?" are written out for each.</summary>
    [Theory]
    [InlineData("load-order")]
    [InlineData("everything")]
    public void W1g_the_held_folded_placed_and_unplaced_other_issues_account_by_hand(string report)
    {
        var mode = ReportChoice.Parse(report)!.Value;
        string[] rows = { "row overlap|000800:c.esp|000800:d.esp", "row overlap|000800:dup.esp|000801:s.esp", "row overlap|000800:third.esp|000801:s.esp" };
        const string heldSThird = F + "000800:third.esp|000801:s.esp", heldCD = F + "000800:c.esp|000800:d.esp", own = F + "000850:s.esp|000851:s.esp";
        var giant = Enumerable.Range(0x10, 22).Select(i => F + $"000800:third.esp|0008{i:x2}:s.esp").ToList();
        string[] dragonsreach = { F + "000830:s.esp|000832:third.esp", F + "000831:s.esp|000832:third.esp" };
        const string nowhere = F + "000840:s.esp|000841:third.esp";
        var counted = rows.Concat(giant).Concat(dragonsreach).Append(nowhere).ToHashSet();
        Assert.Equal(28, counted.Count);
        OnScan("standin:merged", mode, (work, whole) =>
        {
            // what the stand-in builds, as the reader stamped it: every switch-on row new with S, S's own row its own
            Assert.Equal(28, whole.Findings.Count);   // 2 held, 22, 2, 1 tied to no place, 1 of S's own
            Assert.All(whole.Findings, f => Assert.True(f.NewOnArm == true, FindingId(f)));
            Assert.Equal(RowScope.Own, Assert.Single(whole.Findings, f => FindingId(f) == own).Standing);
            Assert.All(whole.Findings.Where(f => FindingId(f) != own), f => Assert.True(f.Standing == RowScope.Conflict, $"{FindingId(f)} stands {f.Standing}"));

            var (line, why, n) = Start(Shell.Bundle!.Dir, "S", Overlap, Switch);
            _out.WriteLine($"{report}: Start N {n}; line \"{line}\"; ? \"{why}\"");
            Assert.Equal(28, n);
            string wantLine = mode == ReportMode.Everything ? "2 checks found 28 clashes between S and your load order, and 1 issue in S itself. Listing the mod's own issues too, beside its clashes with your load order."
                                                            : "2 checks found 28 clashes between S and your load order. Listing only the mod's clashes with your load order.";
            const string wantWhy = "1 of the 28 is a clash between other plugins that appears only with S in your load order.";
            Assert.Equal(wantLine, line);
            Assert.Equal(wantWhy, why);

            OnRun(Shell.Bundle!.Dir, "S", new[] { Overlap, Switch }, _ => {
            var cd = Shell.Ranked.Single(r => RowId(r.Row) == rows[0]);
            foreach (var (marked, decided) in new[] { (false, false), (true, false), (true, true) })
            {
                File.Delete(Path.Combine(work, DecisionStore.FileName));
                if (marked) MarkIntended(work, new[] { cd });
                bool cdHidden = marked && !decided;
                foreach (bool box in new[] { false, true })
                foreach (bool places in new[] { false, true })
                foreach (bool open in new[] { false, true })
                {
                    var s = Draw(box, decided, places, open);
                    string where = $"{report}, C.esp x D.esp {(marked ? "marked intended" : "unmarked")}, " + Said(s);
                    _out.WriteLine(where);
                    Assert.True(s.N == 28, "N moved: " + where);
                    // every line once
                    Assert.True(s.Mine.Count == s.Mine.Distinct().Count(), "a line drawn twice: " + where);
                    // the rows: all three, C.esp x D.esp hidden when marked and the mark hides it; never a held row on its own line
                    var wantRows = rows.Where(r => !(cdHidden && r == rows[0])).ToHashSet();
                    Assert.True(wantRows.SetEquals(s.Mine.Where(id => id.StartsWith("row ", StringComparison.Ordinal))), "rows drawn: " + where);
                    Assert.DoesNotContain(heldSThird, s.Mine);
                    Assert.DoesNotContain(heldCD, s.Mine);
                    Assert.DoesNotContain(nowhere, s.Mine);
                    Assert.Equal(mode == ReportMode.Everything, s.Mine.Contains(own));
                    // the 22 in the Sleeping Giant Inn: 20 with the fold closed, 22 opened; under a section saying 22
                    int g = s.Mine.Count(giant.Contains);
                    Assert.True(g == (open ? 22 : 20), $"{g} of the 22 drawn: " + where);
                    Assert.Contains(s.Lines, l => l == "Clashes after a switch (22)" || l.StartsWith("Clashes after a switch (22)", StringComparison.Ordinal));
                    Assert.Equal(!open, s.Lines.Contains("   2 more other issues in this place (click to show them)"));
                    Assert.True(s.Mine.Count(dragonsreach.Contains) == (places ? 2 : 0), "Dragonsreach: " + where);
                    // the held rows' hosts say so on their lines
                    Assert.Contains(s.Lines, l => l.Contains("Third.esp", StringComparison.Ordinal) && l.EndsWith("(S.esp) · also after a switch", StringComparison.Ordinal));
                    // (C.esp x D.esp only appears with S, so its line ends with that after the tag)
                    if (!cdHidden) Assert.Contains(s.Lines, l => l.Contains("C.esp", StringComparison.Ordinal) && l.Contains("D.esp", StringComparison.Ordinal)
                                                                 && l.Contains(" · also after a switch · appears with S in your load order", StringComparison.Ordinal));
                    // V, the line above the list and its "?", by hand
                    int v = (cdHidden ? 2 : 3) + (open ? 22 : 20) + (places ? 2 : 0);
                    Assert.Equal(v, s.Mine.Count(counted.Contains));
                    Assert.Equal(new Shell.ListAccount(28, v, cdHidden ? 1 : 0, open ? 0 : 2, places ? 0 : 2, 1), Shell.AccountNow());
                    Assert.Equal($"{v} of the 28 clashes found are listed here", s.Lines.FirstOrDefault(l => l.EndsWith("clashes found are listed here", StringComparison.Ordinal)));
                    var parts = new List<string>();
                    if (cdHidden) parts.Add("1 marked as intended (tick \"show clashes marked as intended\" to list it)");
                    if (!open) parts.Add("2 other issues folded in their place (click its \"more other issues\" line)");
                    if (!places) parts.Add("2 in places with only other issues (tick \"show places with only other issues\")");
                    parts.Add("1 other issue not tied to one place (the Other issues tab lists it)");
                    Assert.Equal("The Start tab counts every clash this scan found; switches here do not change that number. Not listed now: " + string.Join("; ", parts) + ".", s.ListedWhy);
                    // both state surfaces
                    foreach (var (surface, st) in new[] { ("the script's state", s.State), ("workbench_state", s.Mcp) })
                    {
                        Assert.True(st.GetProperty("found").GetInt32() == 28 && st.GetProperty("listedHere").GetInt32() == v, $"{surface}: found {st.GetProperty("found")}, listed {st.GetProperty("listedHere")}: {where}");
                        Assert.True(wantRows.SetEquals(st.GetProperty("drawn").EnumerateArray().Select(x => "row " + x.GetString())), $"{surface} drawn rows: {where}");
                        // W1g (RW1f-2, Codex Q23): the Start tab's line, its "?", N per check; the other issues drawn, by check and identity
                        var start = st.GetProperty("start");
                        Assert.True(start.ValueKind == System.Text.Json.JsonValueKind.Object, $"{surface} says no Start line: {where}");
                        Assert.Equal(wantLine, start.GetProperty("line").GetString());
                        Assert.Equal(wantWhy, start.GetProperty("why").GetString());
                        Assert.Equal(28, start.GetProperty("found").GetInt32());
                        var per = start.GetProperty("perCheck").EnumerateObject().ToDictionary(x => x.Name, x => x.Value.GetInt32());
                        // every check that ran: object overlap 3, switch-on 25, the scan's two others (load order, patch) none
                        Assert.True(per.Count == 4 && per[Overlap] == 3 && per[Switch] == 25 && per["loadability.masters-and-order"] == 0 && per["patch.order-evaluation"] == 0, $"{surface} per check: {string.Join(", ", per)}: {where}");
                        var stFindings = st.GetProperty("drawnFindings").EnumerateArray()
                            .Select(x => "finding " + x.GetProperty("check").GetString() + " " + x.GetProperty("identity").GetString()).ToList();
                        var mineFindings = s.Mine.Where(id => id.StartsWith("finding ", StringComparison.Ordinal)).ToList();
                        Assert.True(stFindings.Count == mineFindings.Count && stFindings.ToHashSet().SetEquals(mineFindings),
                            $"{surface} says the other issues drawn are {string.Join("; ", stFindings)}, the screen {string.Join("; ", mineFindings)}: {where}");
                        Assert.Equal(g + (places ? 2 : 0) + (mode == ReportMode.Everything ? 1 : 0), stFindings.Count);
                    }
                }
            }
            });
        });
    }
}
