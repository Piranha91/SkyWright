using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 46's duplicate rows: no two rows of a section show the same line. Rows of one navmesh whose edge links
/// lead to the same other navmesh differ only in the triangle they name, so the line says it.</summary>
[Trait("tier", "unit")]
public sealed class RowTextTests
{
    [Fact]
    public void RowsThatWouldReadTheSameNameTheirObjectsWithIdsAndNoOthersDo()
    {
        var rows = new[] { ("000801:A.esp", "Rock"), ("000802:A.esp", "Rock"), ("000803:A.esp", "Tree") };
        var lines = FindingWords.Lines(rows, (r, ids) => FindingWords.Object(r.Item1, r.Item2, ids));
        Assert.Equal(new[] { "Rock (000801:A.esp)", "Rock (000802:A.esp)", "Tree (A.esp)" }, lines);
    }

    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void NoTwoRowsOfASectionShowTheSameLine()
    {
        var dir = Environment.GetEnvironmentVariable("WB_RUNCOPY_BUNDLE")!;
        var whole = BundleConflicts.Read(dir, "candidate-01", Path.Combine(dir, "verify.json"), "verify: the run copy's own verdict").In(ReportMode.Everything);
        // each section's lines as the Other issues tab builds them (Shell.AddIssueSections: by kind title, FindingWords.Lines)
        var dups = new List<string>();
        int withIds = 0;
        foreach (var g in whole.Findings.GroupBy(f => FindingWords.KindTitle(f.Kind)))
        {
            var lines = FindingWords.Lines(g.ToList(), (f, ids) => FindingWords.Participants(f, ids));
            dups.AddRange(lines.GroupBy(s => s).Where(x => x.Count() > 1).Select(x => $"{g.Key}: {x.Key} x{x.Count()}"));
            withIds += lines.Zip(g).Count(z => z.First != FindingWords.Participants(z.Second));
        }
        Assert.True(dups.Count == 0, string.Join("\n", dups));
        Assert.Equal(13, withIds);   // the 13 stone blocks one switch moves, all of base ImpStoneBlock01: told apart by their IDs
        // the case the modder found: navmesh 04C167 in KatariahExterior01, three links to navmesh 10C67D
        var katariah = whole.Findings.Where(f => f.Kind == "EDGE-IDX" && f.RefKey == "04C167:Skyrim.esm").Select(FindingWords.Participants).ToList();
        Assert.Equal(3, katariah.Count);
        Assert.All(new[] { 471, 530, 519 }, t => Assert.Contains(katariah, s => s.Contains($"its link to triangle {t} of navmesh 10C67D:Skyrim.esm")));
        if (Environment.GetEnvironmentVariable("WB_RUNCOPY_OUT") is { Length: > 0 } outDir)
            File.WriteAllLines(Path.Combine(outDir, "edge-rows.txt"),
                whole.Findings.Where(f => f.Kind.StartsWith("EDGE-", StringComparison.Ordinal)).Select(f => $"{FindingWords.KindTitle(f.Kind)} | {FindingWords.Participants(f)}"));
    }
}
