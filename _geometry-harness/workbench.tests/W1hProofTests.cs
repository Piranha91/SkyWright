using Workbench;
using Xunit;
using Xunit.Abstractions;
using static WorkbenchTests.W1fListAndCountTests;
using static WorkbenchTests.W1gProofTests;

namespace WorkbenchTests;

/// <summary>W1h (Codex Q23 and Q26): the boundaries of "a clash is held only by a clash", each on a made-up bundle read through
/// the app's real reader (<see cref="W1gStandIns"/>, each said to be a stand-in), with the expected rows, hosts, counts and
/// lines written out by hand from what the stand-in holds, never computed by the code under test.</summary>
[Collection("Shell"), Trait("tier", "unit")]
public sealed class W1hProofTests
{
    readonly ITestOutputHelper _out;
    public W1hProofTests(ITestOutputHelper output) => _out = output;

    const string Pair = "000801:s.esp|012345:skyrim.esm";
    const string Sw = F + Pair;

    /// <summary>Each host the list builds now and what it holds, by identity.</summary>
    static Dictionary<string, List<string>> Hosts() =>
        (Shell.ViewNow()?.Holding.Values ?? Enumerable.Empty<RankedRow>()).ToDictionary(h => RowId(h.Row), h => h.Also.Select(a => FindingId(a.Row)).ToList());

    static string Said(Seen s) => $"[{s.Switches}] N {s.N}; lines:\n    " + string.Join("\n    ", s.Lines);

    /// <summary>Codex Q26, the reverse direction, on the stand-in <c>q26-reversed</c>: a clash row (Third.esp against S.esp) holds
    /// S's own switch-on row on the same two objects, as before. Expected, by hand: under "Everything" the clash row holds the
    /// own row (one line, ending " · also after a switch"), N = 1, V = 1, and no own issue is left to count (the held own row
    /// is shown within the clash: "1 check found 1 clash …", no "issue in S itself"); under "Only conflicts with my load
    /// order" the own row is not listed, so nothing is held, N = 1, V = 1.</summary>
    [Fact]
    public void W1h_Q26_a_clash_row_still_holds_the_mods_own_switch_on_row()
    {
        const string host = "row overlap|" + Pair;
        foreach (var mode in new[] { ReportMode.LoadOrder, ReportMode.Everything })
            OnScan("standin:q26-reversed", mode, (_, whole) =>
            {
                bool everything = mode == ReportMode.Everything;
                var row = Assert.Single(whole.Rows);
                Assert.True(row.Standing == RowScope.Conflict && RowId(row) == host, $"the fixture: the overlap row {RowId(row)} stands {row.Standing}");
                var f = Assert.Single(whole.Findings);
                Assert.True(f.Standing == RowScope.Own && FindingId(f) == Sw, $"the fixture: the switch-on row {FindingId(f)} stands {f.Standing}");
                var (line, why, n) = Start(Shell.Bundle!.Dir, "S", Overlap, Switch);
                _out.WriteLine($"{mode}: Start N {n}; line \"{line}\"; ? \"{why}\"");
                Assert.Equal(1, n);
                Assert.Equal(everything ? "1 check found 1 clash between S and your load order. Listing the mod's own issues too, beside its clashes with your load order."
                                        : "1 check found 1 clash between S and your load order. Listing only the mod's clashes with your load order.", line);
                var hosts = Hosts();
                if (everything) Assert.True(hosts.Count == 1 && hosts.TryGetValue(host, out var held) && held.SequenceEqual(new[] { Sw }), $"{mode}: hosts {string.Join("; ", hosts.Select(h => h.Key + " holds " + string.Join(",", h.Value)))}");
                else Assert.Empty(hosts);
                foreach (bool places in new[] { false, true })
                {
                    var s = Draw(false, false, places);
                    _out.WriteLine($"{mode} " + Said(s));
                    Assert.Equal(1, s.N);
                    Assert.Equal(new[] { host }, s.Tagged.Select(t => t.Id).ToArray());
                    Assert.Equal(everything, s.Tagged.Single().Line.EndsWith(" · also after a switch", StringComparison.Ordinal));
                    Assert.Equal(new Shell.ListAccount(1, 1, 0, 0, 0, 0), Shell.AccountNow());
                    if (everything) Assert.Equal(0, Launcher.OwnIssues(Shell.Bundle!.Checks, Shell.HeldOwnNow()));
                }
            });
    }

    /// <summary>Codex Q26 / rule 3, on the stand-in <c>q26-hosts</c>: three object overlap rows on the switch-on row's two
    /// objects, ranked S's own first ("OVERLAP"), then two clashes ("OVERLAP~1", "OVERLAP~2"). Expected, by hand: the first
    /// clash by rank holds the switch-on row in both choices (the own row, ineligible, drops out; the order among the rest is
    /// kept); N = 2 (the two clash rows; the held row counted within its host), V = 2; under "Everything" the own row is a
    /// third line, holding nothing, and one own issue. With the host marked as intended it still holds the row: N stays 2, V
    /// drops once to 1, and the switch-on row is drawn nowhere; "show clashes marked as intended" draws both back.</summary>
    [Fact]
    public void W1h_Q26_the_first_clash_by_rank_holds_a_clash_and_keeps_it_when_hidden_as_intended()
    {
        const string own = "row overlap|" + Pair, e1 = "row overlap~1|" + Pair, e2 = "row overlap~2|" + Pair;
        foreach (var mode in new[] { ReportMode.LoadOrder, ReportMode.Everything })
            OnScan("standin:q26-hosts", mode, (work, whole) =>
            {
                bool everything = mode == ReportMode.Everything;
                // what the stand-in builds, as the reader stamped and the app ranked it
                Assert.Equal(new[] { own, e1, e2 }, whole.Rows.Select(RowId).Order(StringComparer.Ordinal).ToArray());
                Assert.True(whole.Rows.Single(r => RowId(r) == own).Standing == RowScope.Own && whole.Rows.Where(r => RowId(r) != own).All(r => r.Standing == RowScope.Conflict), "the fixture's standings");
                var all = ConflictRanking.Rank(whole.Rows, Shell.Severity).OrderBy(r => r.Rank).Select(r => RowId(r.Row)).ToArray();
                Assert.True(all.SequenceEqual(new[] { own, e1, e2 }), $"the fixture's rank order: {string.Join(", ", all)}");
                var f = Assert.Single(whole.Findings);
                Assert.True(f.Standing == RowScope.Conflict && FindingId(f) == Sw, $"the fixture: the switch-on row {FindingId(f)} stands {f.Standing}");

                var (line, why, n) = Start(Shell.Bundle!.Dir, "S", Overlap, Switch);
                _out.WriteLine($"{mode}: Start N {n}; line \"{line}\"; ? \"{why}\"");
                Assert.Equal(2, n);
                Assert.Equal(everything ? "1 check found 2 clashes between S and your load order, and 1 issue in S itself. Listing the mod's own issues too, beside its clashes with your load order."
                                        : "1 check found 2 clashes between S and your load order. Listing only the mod's clashes with your load order.", line);
                var hosts = Hosts();
                Assert.True(hosts.Count == 1 && hosts.TryGetValue(e1, out var held) && held.SequenceEqual(new[] { Sw }),
                    $"{mode}: hosts {string.Join("; ", hosts.Select(h => h.Key + " holds " + string.Join(",", h.Value)))}, expected {e1} holds {Sw}");

                var e1Row = Shell.Ranked.Single(r => RowId(r.Row) == e1);
                foreach (var (marked, decided) in new[] { (false, false), (true, false), (true, true) })
                {
                    File.Delete(Path.Combine(work, DecisionStore.FileName));
                    if (marked) MarkIntended(work, new[] { e1Row });
                    bool hidden = marked && !decided;
                    foreach (bool places in new[] { false, true })
                    {
                        var s = Draw(false, decided, places);
                        string where = $"{mode}, {(marked ? "OVERLAP~1 marked intended" : "unmarked")}, " + Said(s);
                        _out.WriteLine(where);
                        Assert.True(s.N == 2, "N moved: " + where);
                        var want = (everything ? new[] { own } : Array.Empty<string>()).Concat(hidden ? new[] { e2 } : new[] { e1, e2 }).ToArray();
                        // by identity and multiplicity (a row shown as intended is listed after the others)
                        Assert.True(want.Order(StringComparer.Ordinal).SequenceEqual(s.Tagged.Select(t => t.Id).Order(StringComparer.Ordinal)),$"drawn {string.Join("; ", s.Tagged.Select(t => t.Id))}, expected {string.Join("; ", want)}: {where}");
                        foreach (var (id, text) in s.Tagged)
                            Assert.True(text.Split('\n')[0].EndsWith(" · also after a switch", StringComparison.Ordinal) == (id == e1),$"the line of {id}: \"{text.Trim()}\": {where}");
                        Assert.Equal(new Shell.ListAccount(2, hidden ? 1 : 2, hidden ? 1 : 0, 0, 0, 0), Shell.AccountNow());
                        if (everything) Assert.Equal(1, Launcher.OwnIssues(Shell.Bundle!.Checks, Shell.HeldOwnNow()));
                        Assert.Equal(hosts.Keys, Hosts().Keys);
                    }
                }
            });
    }
}
