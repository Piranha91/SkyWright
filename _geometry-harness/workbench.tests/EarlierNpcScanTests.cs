using System.IO;
using System.Text.Json;
using SkyWright.Engine;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The Start page's box "Compare NPC warnings with this scan": which scan it is offered for, what it says where it cannot be chosen, and what the scan is asked. The run engine is a stand-in that exits at once.</summary>
[Collection("Shell"), Trait("tier", "unit")]
public sealed class EarlierNpcScanTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "hc-wb-cmp-" + Guid.NewGuid().ToString("N"));
    string Inst => Path.Combine(_root, "inst");

    public EarlierNpcScanTests()
    {
        foreach (var d in new[] { "inst/profiles/P", "inst/mods/One", "inst/overwrite", "inst/Data", "earlier" }) Directory.CreateDirectory(Path.Combine(_root, d));
        File.WriteAllText(Path.Combine(Inst, "mods", "One", "One.esp"), "");
        File.WriteAllText(Path.Combine(Inst, "ModOrganizer.ini"), "[General]\nselected_profile=@ByteArray(P)\n");
        File.WriteAllLines(Path.Combine(Inst, "profiles", "P", "modlist.txt"), ["+One"]);
        File.WriteAllText(Path.Combine(_root, "fake_runcontrol.cmd"), "@echo off\r\nexit /b 0\r\n");
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    // seven hours behind, whatever this computer's zone is
    static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(-7), "test", "test");
    static void Manifest(FindingsBundle f, string text) => File.WriteAllText(Path.Combine(f.Dir, "manifest.json"), text);
    static string Digest(FindingsBundle f) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(f.Dir, "manifest.json"))));

    [Fact]
    public void It_is_offered_for_an_open_scan_with_npc_results_and_names_its_time_and_mods()
    {
        using var f = AccessSaved.Bundle(AccessJoinFile.Write(AccessSaved.Both()));
        Manifest(f, """{ "createdUtc": "2026-12-28T14:12:25Z" }""");
        var open = AccessSaved.Open(f);
        string mods = string.Join(", ", open.Targets); Assert.NotEmpty(mods);
        Assert.Equal(new EarlierNpcScan(new(open.Dir, Digest(f)), $"Scan of 2026-12-28 07:12: {mods}. The next scan finds the plugins added or changed since then."), EarlierNpcScan.Of(open, npcOn: true, Zone));
        // the choice of what a scan reports lists the same scan
        Assert.Equal((open.CreatedUtc, open.Manifest), (open.In(ReportMode.LoadOrder).CreatedUtc, open.In(ReportMode.LoadOrder).Manifest));
    }

    [Fact]
    public void Other_results_put_in_the_open_scans_folder_are_neither_named_nor_asked_for_until_they_are_opened()
    {
        using var f = AccessSaved.Bundle(AccessJoinFile.Write(AccessSaved.Both()));
        Manifest(f, """{ "createdUtc": "2026-12-28T14:12:25Z" }""");
        var open = AccessSaved.Open(f); string opened = Digest(f);
        Manifest(f, """{ "createdUtc": "2026-12-29T09:00:00Z" }""");
        Assert.StartsWith("Scan of 2026-12-28 07:12: ", EarlierNpcScan.Of(open, npcOn: true, Zone).Line);
        Assert.Equal(new EarlierScan(open.Dir, opened), EarlierNpcScan.Of(open, npcOn: true, Zone).Scan);
        var again = EarlierNpcScan.Of(AccessSaved.Open(f), npcOn: true, Zone);
        Assert.StartsWith("Scan of 2026-12-29 02:00: ", again.Line);
        Assert.Equal(new EarlierScan(open.Dir, Digest(f)), again.Scan);
    }

    /// <summary>Another build of SkyWright wrote the results, in the format this one reads: the scan compares with them, so the box is offered, as it is after every update.</summary>
    [Fact]
    public void Results_another_build_wrote_in_the_same_format_can_be_compared()
    {
        using var f = AccessSaved.Bundle(AccessJoinFile.Write(AccessSaved.Both()));
        Manifest(f, """{ "createdUtc": "2026-12-28T14:12:25Z" }""");
        var said = AccessSaved.SameWriter(f); said["writer"] = "another";
        said["results"] = new System.Text.Json.Nodes.JsonObject { ["notice"] = AccessJoinCheck.ByAnother, ["display"] = System.Text.Json.Nodes.JsonNode.Parse(AccessJoinFile.Write(AccessSaved.Both())) };
        AccessSaved.Verdict(f, said);
        var open = AccessSaved.OpenAsJudged(f);
        Assert.Equal(AccessJoinCheck.ByAnother, open.Access!.Notice);
        var offered = EarlierNpcScan.Of(open, npcOn: true, Zone);
        Assert.StartsWith("Scan of 2026-12-28 07:12: ", offered.Line);
        Assert.Equal(new EarlierScan(open.Dir, Digest(f)), offered.Scan);
    }

    [Theory]
    [InlineData("{}")] [InlineData("""{ "createdUtc": "yesterday" }""")]
    public void A_scan_without_a_recorded_date_is_offered_and_says_so(string manifest)
    {
        using var f = AccessSaved.Bundle(AccessJoinFile.Write(AccessSaved.Both()));
        Manifest(f, manifest);
        var open = AccessSaved.Open(f);
        Assert.Equal(new EarlierNpcScan(new(open.Dir, Digest(f)), $"Scan (its date was not recorded): {string.Join(", ", open.Targets)}. The next scan finds the plugins added or changed since then."), EarlierNpcScan.Of(open, npcOn: true, Zone));
    }

    [Fact]
    public void Where_it_cannot_be_chosen_one_sentence_says_why_and_what_to_do()
    {
        Assert.Equal((false, EarlierNpcScan.NoneOpen), Of(null, true));
        using var both = AccessSaved.Bundle(AccessJoinFile.Write(AccessSaved.Both()));
        Assert.Equal((false, EarlierNpcScan.CheckOff), Of(AccessSaved.Open(both), false));
        Assert.Equal((false, EarlierNpcScan.OpenAgain), Of(AccessSaved.Open(both), true));          // its verdict names no manifest
        using var none = new FindingsBundle();
        Assert.Equal((false, EarlierNpcScan.NoNpcResults), Of(AccessSaved.OpenAsJudged(none), true));
        var n = System.Text.Json.Nodes.JsonNode.Parse(AccessJoinFile.Write(AccessSaved.Both()))!; n["schemaVersion"] = AccessJoinFile.SchemaVersion - 1;
        using var old = AccessSaved.Bundle(n.ToJsonString());
        Assert.Equal((false, EarlierNpcScan.OtherVersion), Of(AccessSaved.Open(old), true));
        static (bool, string) Of(BundleConflicts? b, bool on) { var e = EarlierNpcScan.Of(b, on); return (e.Can, e.Line); }
    }

    [Fact]
    public void A_scan_is_asked_to_compare_only_where_the_box_was_ticked_and_for_that_scan_alone()
    {
        var l = new Launcher { SettingsPath = Path.Combine(_root, "settings.json") };
        l.OpenProfileAsync("free", Inst, "P", Inst).GetAwaiter().GetResult();
        l.SetOutput(Path.Combine(_root, "out")); l.SelectMods(["One"], "set");
        string earlier = Path.Combine(_root, "earlier");
        Environment.SetEnvironmentVariable("WB_RUNCONTROL", Path.Combine(_root, "fake_runcontrol.cmd"));
        try
        {
            Assert.Null(l.CompareWith);                                                             // off by default
            l.SetSwitch(AccessKinds.NpcCheckId, true);
            Assert.False(Evaluation(l).TryGetProperty("accessEarlier", out _));
            l.CompareWith = new(earlier, "ab12");
            Assert.Equal($$"""{"results":{{JsonSerializer.Serialize(earlier)}},"manifestSha256":"ab12"}""", Evaluation(l).TryGetProperty("accessEarlier", out var asked) ? asked.GetRawText().Replace("\r", "").Replace("\n", "").Replace(" ", "") : "not asked");
            Assert.Null(l.CompareWith);                                                             // for that scan alone
            Assert.False(Evaluation(l).TryGetProperty("accessEarlier", out _));
            Assert.DoesNotContain("earlier", File.Exists(l.SettingsPath) ? File.ReadAllText(l.SettingsPath) : "");
            l.CompareWith = new(earlier, "ab12"); l.SetSwitch(AccessKinds.NpcCheckId, false);
            Assert.Equal(EarlierNpcScan.CheckOff, Assert.Throws<InvalidOperationException>(() => l.RunChecked()).Message);
        }
        finally { Environment.SetEnvironmentVariable("WB_RUNCONTROL", null); }
    }

    static JsonElement Evaluation(Launcher l)
    {
        l.RunChecked();
        l.RunTask!.Wait(TimeSpan.FromSeconds(60));
        using var e = JsonDocument.Parse(File.ReadAllText(Path.Combine(l.RunFolder!, "entry.json")));
        Thread.Sleep(1100);                                                                         // one run folder per second
        return e.RootElement.GetProperty("evaluation").Clone();
    }
}
