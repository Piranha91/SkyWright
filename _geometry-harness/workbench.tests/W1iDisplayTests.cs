using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Workbench;
using Xunit;
using Xunit.Abstractions;
using static WorkbenchTests.W1fListAndCountTests;
using static WorkbenchTests.W1gProofTests;

namespace WorkbenchTests;

/// <summary>W1i: how the In the world list's lines look (never what it lists or counts), on the W1g and W1h made-up bundles
/// (<see cref="W1gStandIns"/>) and on a copy of the owner's scan, read through the app's real reader and drawn by the
/// window's own fill. Expected lines are written out by hand from what each stand-in holds.</summary>
[Collection("Shell"), Trait("tier", "unit")]
public sealed class W1iDisplayTests
{
    readonly ITestOutputHelper _out;
    public W1iDisplayTests(ITestOutputHelper output) => _out = output;

    static ListBox ListOf(string field) => (ListBox)typeof(Shell).GetField(field, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;

    /// <summary>How each drawn row or other issue of a list looks, by identity: its weight and whether it is greyed.</summary>
    internal static Dictionary<string, (FontWeight Weight, bool Grey)> Looks(string list, Action fill)
    {
        var got = new Dictionary<string, (FontWeight, bool)>();
        ShellCollection.Ui.Value.Invoke(() =>
        {
            fill();
            foreach (var i in ListOf(list).Items.OfType<ListBoxItem>())
            {
                bool grey = ReferenceEquals(i.ReadLocalValue(Control.ForegroundProperty), Brushes.DarkGray);
                switch (i.Tag)
                {
                    case RankedRow r: got[RowId(r.Row)] = (i.FontWeight, grey); break;
                    case RankedFinding f: got[FindingId(f.Row)] = (i.FontWeight, grey); break;
                }
            }
        });
        return got;
    }

    static Dictionary<string, (FontWeight Weight, bool Grey)> World(bool decided, bool places) =>
        Looks("ConflictList", () => { Shell.ShowAll = false; Shell.ShowDecided = decided; Shell.ShowFindingsOnly = places; Shell.FillConflicts(); });

    static Dictionary<string, (FontWeight Weight, bool Grey)> OtherIssues() => Looks("FindingList", Shell.FillFindings);

    /// <summary>Rule 1 on a stand-in: each other issue <paramref name="want"/> names (by identity) is drawn In the world once,
    /// semi-bold and not grey, as the Other issues tab draws it; every other issue drawn In the world is in the weight the
    /// Other issues tab gives it; and the rows in <paramref name="rowsBold"/> keep their semi-bold.</summary>
    void Weight(string scan, ReportMode mode, string[] want, string[] rowsBold)
    {
        var wrong = new List<string>();
        OnScan(scan, mode, (_, _) =>
        {
            var world = World(false, true);
            var other = OtherIssues();
            _out.WriteLine($"{scan} {mode}: In the world " + string.Join("; ", world.Select(kv => $"{kv.Key} {kv.Value.Weight}{(kv.Value.Grey ? " grey" : "")}")));
            foreach (var id in want)
            {
                if (!world.TryGetValue(id, out var w)) { wrong.Add($"{id} is not drawn In the world"); continue; }
                if (w.Weight != FontWeights.SemiBold || w.Grey) wrong.Add($"{id} is drawn In the world {w.Weight}{(w.Grey ? ", grey" : "")}, expected SemiBold, not grey");
                if (!other.TryGetValue(id, out var o)) wrong.Add($"{id} is not drawn on Other issues");
                else if (o.Weight != FontWeights.SemiBold) wrong.Add($"{id} is drawn on Other issues {o.Weight}, expected SemiBold");
            }
            foreach (var (id, w) in world.Where(kv => kv.Key.StartsWith("finding ", StringComparison.Ordinal)))
                if (other.TryGetValue(id, out var o) && o.Weight != w.Weight) wrong.Add($"{id}: In the world {w.Weight}, Other issues {o.Weight}");
            foreach (var id in rowsBold)
                if (!world.TryGetValue(id, out var w) || w.Weight != FontWeights.SemiBold) wrong.Add($"the row {id} is not drawn SemiBold In the world");
        });
        Assert.True(wrong.Count == 0, $"W1i rule 1, {scan}, {mode}:\n  " + string.Join("\n  ", wrong));
    }

    /// <summary>Rule 1, the owner's example (W1g, <c>q23-mixed</c>) under "Everything": the mod's own overlap row stays
    /// semi-bold (it is the mod's), and the clash after a switch, crediting the vanilla object to Third.esp, which was plain
    /// grey, is semi-bold as on the Other issues tab. Under "Only conflicts with my load order" (places shown) too.</summary>
    [Fact]
    public void W1i_rule_1_the_clash_after_a_switch_is_bold_beside_the_mods_own_row()
    {
        Weight("standin:q23-mixed", ReportMode.Everything, new[] { F + "000801:s.esp|012345:skyrim.esm" }, new[] { "row overlap|000801:s.esp|012345:skyrim.esm" });
        Weight("standin:q23-mixed", ReportMode.LoadOrder, new[] { F + "000801:s.esp|012345:skyrim.esm" }, Array.Empty<string>());
    }

    /// <summary>Rule 1, Codex Q23 case 1 (W1g, <c>q23-standalone</c>): the only clash, a switch-on row between C.esp and D.esp
    /// that appears only with S, is semi-bold on both tabs.</summary>
    [Fact]
    public void W1i_rule_1_a_clash_that_only_appears_with_the_mod_is_bold_on_both_tabs()
        => Weight("standin:q23-standalone", ReportMode.LoadOrder, new[] { F + "000800:c.esp|000800:d.esp" }, Array.Empty<string>());

    /// <summary>Rule 1, W1h's folded case (<c>q26-folded</c>): the 20 switch-on rows drawn before the fold, each a clash, are
    /// semi-bold.</summary>
    [Fact]
    public void W1i_rule_1_folded_other_issues_drawn_are_bold()
        => Weight("standin:q26-folded", ReportMode.LoadOrder,
                  Enumerable.Range(0x80, 20).Select(i => F + $"000800:d.esp|0008{i:x2}:c.esp").ToArray(), Array.Empty<string>());

    /// <summary>Rule 1 on a copy of the owner's run copy (WB_RUNCOPY_BUNDLE): every other issue drawn In the world, places shown,
    /// is in the weight the Other issues tab draws it, and each one that is a clash with the load order (the "Clashes after a
    /// switch" line among them) is semi-bold and not grey. Gated: the run copy is not committed.</summary>
    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void W1i_rule_1_on_the_owners_run_copy()
    {
        var wrong = new List<string>();
        OnScan("runcopy", ReportMode.LoadOrder, (_, _) =>
        {
            var world = World(false, true);
            var other = OtherIssues();
            var clashes = Shell.Findings.Where(f => f.Row.Standing == RowScope.Conflict).Select(f => FindingId(f.Row)).ToHashSet();
            var drawn = world.Where(kv => kv.Key.StartsWith("finding ", StringComparison.Ordinal)).ToList();
            _out.WriteLine("run copy, other issues In the world: " + string.Join("; ", drawn.Select(kv => $"{kv.Key} {kv.Value.Weight}{(kv.Value.Grey ? " grey" : "")}")));
            if (!drawn.Any(kv => clashes.Contains(kv.Key))) wrong.Add("no other issue that is a clash is drawn In the world");
            foreach (var (id, w) in drawn)
            {
                if (other.TryGetValue(id, out var o) && o.Weight != w.Weight) wrong.Add($"{id}: In the world {w.Weight}, Other issues {o.Weight}");
                if (clashes.Contains(id) && (w.Weight != FontWeights.SemiBold || w.Grey)) wrong.Add($"{id}, a clash, is drawn {w.Weight}{(w.Grey ? ", grey" : "")}");
            }
        });
        Assert.True(wrong.Count == 0, "W1i rule 1, the owner's run copy:\n  " + string.Join("\n  ", wrong));
    }
}
