using System.Text;
using System.Text.RegularExpressions;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 46: a blocked-path row in a modder's words. It is named by its object, as an Overlap row is, and its
/// sentence says what blocks, the room beside it and how sure, with the row's figures and none of the rule's internal names.</summary>
[Trait("tier", "unit")]
public sealed class RouteWordsTests
{
    static readonly string[] Internal = { "LikelyBlocked", "Unjudgeable", "NoLine", "capsule", "Q2", "step band", "step-band", "controller", "storeys", "path line" };

    static void Plain(string s)
    {
        foreach (var w in Internal) Assert.DoesNotContain(w, s, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ACutRowSaysWhatBlocksTheRoomBesideItAndHowSureInPlainWords()
    {
        var blocked = RouteWords.Sentence("Blocked", 0, 160, 74, 80, true)!;
        Assert.Contains("leaves 0 u of room beside it;", blocked);
        Assert.Contains("; NPCs usually cannot get past gaps below SkyWright's 48 u cutoff.", blocked);
        Assert.DoesNotContain("needs", blocked);
        Assert.Contains("underside is 74 u above the floor", blocked);
        Assert.Contains("stairs", blocked);
        Plain(blocked);

        var likely = RouteWords.Sentence("LikelyBlocked", 101, 160, null, 70, false)!;
        Assert.Contains("leaves 101 u of room beside it;", likely);
        Assert.Contains("may still hold NPCs up", likely);
        // no pass rate and no guarantee in either
        foreach (var said in new[] { blocked, likely }) { Assert.DoesNotContain("half", said); Assert.DoesNotContain("cannot pass", said); }
        Assert.Contains("rises 70 u above the floor", likely);
        Plain(likely);

        // the rule caps the room it measures: a passage at the cap reads "at least"
        Assert.Contains("at least 160 u of room", RouteWords.Sentence("LikelyBlocked", 160, 160, null, null, null)!);
        // a rise under the sure step is no clause; a verdict that is not a cut has no sentence
        Assert.DoesNotContain("rises", RouteWords.Sentence("Blocked", 10, 160, 0, 40, false)!);
        Assert.Null(RouteWords.Sentence("NoLine", null, null, null, null, null));
    }

    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void TheRunCopysBlockedPathRowsAreNamedByTheirObjectAndSaidPlainly()
    {
        var dir = Environment.GetEnvironmentVariable("WB_RUNCOPY_BUNDLE")!;
        var whole = BundleConflicts.Read(dir, "candidate-01", Path.Combine(dir, "verify.json"), "verify: the run copy's own verdict").In(ReportMode.Everything);
        var cut = whole.Findings.Where(f => f.CheckId == "geometry.route-cut" && f.Kind is "Blocked" or "LikelyBlocked").ToList();
        Assert.Equal(80 + 146, cut.Count);   // the run copy's own issues of this check (items 61 (a) and 49)
        var rows = RowsFile(dir);
        var log = new StringBuilder();
        int named = 0;
        foreach (var f in cut)
        {
            Plain(f.Summary);
            var e = rows[f.RefKey!];
            // the room figure the row records is in its sentence; a height the rule stated is too
            if (e.Passage is { } p) Assert.Contains(e.Cap is { } c && p >= c ? $"at least {c} u of room" : $"{p} u of room", f.Summary);
            if (Regex.Match(e.Why, @"floats (\d+) u above the floor") is { Success: true } fl) Assert.Contains($"underside is {fl.Groups[1].Value} u above the floor", f.Summary);
            Assert.Contains(f.Kind == "Blocked" ? "usually cannot get past" : "may still hold NPCs up", f.Summary);
            // rows written before 2026-12-08 carry no base EditorID: named by their model, never by an ID alone
            var shown = FindingWords.Participants(f);
            if (e.Mesh is { Length: > 0 } mesh) { Assert.StartsWith($"{Path.GetFileNameWithoutExtension(mesh)} (", shown); named++; }
            if (log.Length < 4000) log.AppendLine($"{shown}\n    {f.Summary}");
        }
        Assert.Equal(cut.Count, named);
        if (Environment.GetEnvironmentVariable("WB_RUNCOPY_OUT") is { Length: > 0 } outDir)
            File.WriteAllText(Path.Combine(outDir, "route-words-runcopy.txt"), $"{cut.Count} rows, {named} named by their model\n\n{log}");
    }

    /// <summary>A rows file blockprobe wrote since item 46 (WB_ROUTE_ROWS), read by the app's own route-cut reader: each cut
    /// row is named by its base's EditorID and its plugin, as an Overlap row is, and its sentence states its figures.</summary>
    [WhenSetFact("WB_ROUTE_ROWS")]
    public void ANewRowsFileNamesEachBlockedPathByItsBasesEditorId()
    {
        var path = Environment.GetEnvironmentVariable("WB_ROUTE_ROWS")!;
        var rows = FindingReaders.Read("geometry.route-cut", path, _ => null).Where(f => f.Kind is "Blocked" or "LikelyBlocked").ToList();
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        var edids = doc.RootElement.GetProperty("Rows").EnumerateArray()
            .Where(e => e.TryGetProperty("BaseEditorId", out var b) && b.ValueKind == System.Text.Json.JsonValueKind.String)
            .ToDictionary(e => e.GetProperty("FormKey").GetString()!, e => e.GetProperty("BaseEditorId").GetString()!);
        Assert.Equal(80 + 146, rows.Count);
        var log = new StringBuilder();
        int named = 0;
        foreach (var f in rows)
        {
            Plain(f.Summary);
            var shown = FindingWords.Participants(f);
            if (edids.TryGetValue(f.RefKey!, out var ed)) { Assert.Equal($"{ed} ({f.RefKey![(f.RefKey.IndexOf(':') + 1)..]})", shown); named++; }
            else Assert.DoesNotMatch(@"^[0-9A-F]{6}:\S+$", shown);
            if (log.Length < 4000) log.AppendLine($"{shown}\n    {f.Summary}");
        }
        Assert.True(named > rows.Count * 9 / 10, $"{named} of {rows.Count} rows carry a base EditorID");
        if (Environment.GetEnvironmentVariable("WB_RUNCOPY_OUT") is { Length: > 0 } outDir)
            File.WriteAllText(Path.Combine(outDir, "route-words-new.txt"), $"{rows.Count} rows, {named} named by their base's EditorID\n\n{log}");
    }

    sealed record RowFacts(int? Passage, int? Cap, string Why, string? Mesh);

    static Dictionary<string, RowFacts> RowsFile(string dir)
    {
        var path = Directory.EnumerateFiles(Path.Combine(dir, "evidence", "outputs", "geometry.route-cut"), "*.route-cut-rows.json*")
            .Single(SkyWright.Core.ScanJson.IsJson);
        using var doc = System.Text.Json.JsonDocument.Parse(SkyWright.Core.ScanJson.Read(path));
        var res = new Dictionary<string, RowFacts>(StringComparer.Ordinal);
        foreach (var e in doc.RootElement.GetProperty("Rows").EnumerateArray())
        {
            int? I(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Number ? v.GetInt32() : null;
            res[e.GetProperty("FormKey").GetString()!] = new RowFacts(I("Passage"), I("PassageCap"), e.GetProperty("Why").GetString() ?? "",
                                                                e.TryGetProperty("Mesh", out var m) && m.ValueKind == System.Text.Json.JsonValueKind.String ? m.GetString() : null);
        }
        return res;
    }
}
