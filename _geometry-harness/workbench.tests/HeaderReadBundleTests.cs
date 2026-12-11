using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>RP2-1: a scan whose checks write no conflict file (here the masters-and-order check alone, as P2's run C) carries
/// no configuration, so the results' scope knew nothing of which headers the scan read, and a master whose header really
/// could not be read read as "this scan did not record all of the mod's masters …; scan again to settle it", in the results'
/// note and in the 3D view key's tip. The scan now records, beside each target's masters in its footprint, every master on
/// the way down with its own masters or that its header could not be read (scopeprobe's <c>masterHeaders</c>). Through the
/// real reader of a results folder (<see cref="BundleConflicts.Read"/>) on a made-up bundle shaped as run C's
/// (<c>round5\p2\apprun\C\…\20261211T011035Z</c>: BoxMod.esp masters Skyrim.esm and Mid.esp; Mid.esp masters Skyrim.esm and
/// Base.esp), then the scene's start and the window's key (<see cref="PlaneScopeTests.KeyTip"/>).</summary>
[Collection("Shell"), Trait("tier", "unit")]
public sealed class HeaderReadBundleTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "t1-rp21-bundle-" + Guid.NewGuid().ToString("N")[..8]);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    const string Check = "loadability.masters-and-order";

    /// <summary>The bundle a masters-and-order-only scan of BoxMod.esp writes: a manual run's two arms, one accepted json
    /// receipt each (scopeprobe's output, adapter output "json"), and a plan whose target footprint holds
    /// <paramref name="masterHeaders"/> (null: not written, as a scan before RP2-1). Returns the results as the window opens them.</summary>
    BundleConflicts Open(string name, JsonArray? masterHeaders)
    {
        var dir = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.Combine(dir, "receipts"));
        var footprint = new JsonObject { ["records"] = 7, ["masters"] = new JsonArray("Skyrim.esm", "Mid.esp") };
        if (masterHeaders is not null) footprint["masterHeaders"] = masterHeaders;
        File.WriteAllText(Path.Combine(dir, "plan.json"), new JsonObject
        {
            ["planId"] = "t1-" + name, ["reviewArm"] = "candidate-01",
            ["arms"] = new JsonArray(new JsonObject { ["armId"] = "baseline", ["kind"] = "baseline" }, new JsonObject { ["armId"] = "candidate-01", ["kind"] = "candidate" }),
            ["targets"] = new JsonArray(new JsonObject { ["name"] = "BoxMod.esp", ["provider"] = "BoxMod", ["footprint"] = footprint }),
            ["checks"] = new JsonArray(new JsonObject { ["checkId"] = Check, ["evidence"] = new JsonObject { ["strength"] = "record-fact" } }),
        }.ToJsonString());
        var outputs = new JsonArray();
        foreach (var arm in new[] { "baseline", "candidate-01" })
        {
            var rel = $"evidence/outputs/{Check}/{arm}.json";
            var full = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            // scopeprobe's output as run C has it: complete, nothing unread, its configuration with no master lists
            File.WriteAllText(full, new JsonObject
            {
                ["schemaVersion"] = 1, ["probe"] = "scopeprobe", ["complete"] = true, ["walkFailures"] = new JsonArray(), ["unreadableRecords"] = new JsonArray(),
                ["targets"] = new JsonArray(), ["unmeasured"] = new JsonArray(), ["limits"] = new JsonArray(),
                ["configuration"] = new JsonObject { ["fingerprint"] = "fp", ["source"] = $"candidate:{arm}.json", ["plugins"] = new JsonArray() },
            }.ToJsonString());
            File.WriteAllText(Path.Combine(dir, "receipts", $"{Check}__{arm}.json"), new JsonObject
            {
                ["checkId"] = Check, ["armId"] = arm, ["result"] = new JsonObject { ["execution"] = "completed" }, ["validation"] = new JsonObject { ["accepted"] = true },
                ["outputs"] = new JsonArray(new JsonObject { ["path"] = $"outputs/{Check}/{arm}.json" }),
                ["adapter"] = new JsonObject { ["kind"] = "scopeprobe", ["output"] = "json" },
            }.ToJsonString());
            outputs.Add(new JsonObject { ["receipt"] = $"{Check}__{arm}", ["recordedPath"] = $"outputs/{Check}/{arm}.json", ["path"] = rel, ["present"] = true, ["matches"] = true,
                                         ["sha256"] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(full))).ToLowerInvariant() });
        }
        var verify = Path.Combine(_root, name + "-verify.json");
        File.WriteAllText(verify, new JsonObject
        {
            ["bundle"] = new JsonObject { ["structurallyValid"] = true, ["complete"] = true, ["defects"] = new JsonArray(), ["mismatched"] = new JsonArray(), ["missing"] = new JsonArray() },
            ["toolIdentity"] = new JsonObject { ["guarantee"] = "verified" }, ["receiptOutputs"] = outputs,
        }.ToJsonString());
        var b = BundleConflicts.Read(dir, "candidate-01", verify, "verify: fixture verdict");
        Assert.Null(b.Scope!.Checked.FirstOrDefault(p => !p.Equals("BoxMod.esp", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains(b.EmitsRead, e => e.Item1 == $"{Check}__candidate-01");   // the check's own output was read
        return b;
    }

    static JsonObject Read(string name, params string[] masters) => new() { ["name"] = name, ["read"] = true, ["masters"] = new JsonArray(masters.Select(m => (JsonNode)m).ToArray()) };
    static JsonObject Unread(string name) => new() { ["name"] = name, ["read"] = false, ["masters"] = null };

    const string Lead = "2 occlusion planes the checked mod has nothing to do with. ";
    const string So = "1 of these planes, standing in a cell the checked mod edits, may be from a master of it";
    static string? BlindNote(BundleConflicts b) => b.Notes.SingleOrDefault(n => n.Contains("master", StringComparison.Ordinal) && n.Contains("rows of the mod's own", StringComparison.Ordinal));
    static string? Tip(BundleConflicts b) => ShellCollection.Ui.Value.Invoke(() => PlaneScopeTests.KeyTip(b));

    /// <summary>P2's run C: Mid.esp's header could not be read, and the scan recorded it. The note and the tip say so; neither
    /// sends the modder to scan again.</summary>
    [Fact]
    public void RP2_1_a_header_the_scan_recorded_as_unread_says_so_in_the_note_and_the_tip()
    {
        var b = Open("unread", new JsonArray(Read("Skyrim.esm"), Unread("Mid.esp")));
        Assert.True(b.Scope!.Blind);
        var tip = Tip(b);
        Assert.Equal((ScanScope.HeaderFailedNote, Lead + "A master's header could not be read, so " + So), (BlindNote(b), tip));
        Assert.DoesNotContain("scan again", tip!);
        Assert.True(b.Scope.HeaderFailed);
    }

    /// <summary>Results of a scan made before the footprint recorded its masters' headers: the older-scan sentence, as before.</summary>
    [Fact]
    public void RP2_1_an_older_scan_that_does_not_say_keeps_the_older_scan_sentence()
    {
        var b = Open("older", null);
        Assert.True(b.Scope!.Blind);
        Assert.False(b.Scope.HeaderFailed);
        Assert.Equal(ScanScope.NotRecordedNote, BlindNote(b));
        Assert.Equal(Lead + "This scan did not record all of the mod's masters, so " + So + "; scan again to settle it", Tip(b));
    }

    /// <summary>Every header on the way down recorded as read: the trusted set is the mod and all its masters, no note, and the
    /// scene is not told any master is unknown.</summary>
    [Fact]
    public void RP2_1_every_header_read_gives_no_note_and_the_whole_trusted_set()
    {
        var b = Open("read", new JsonArray(Read("Skyrim.esm"), Read("Mid.esp", "Skyrim.esm", "Base.esp"), Read("Base.esp", "Skyrim.esm")));
        Assert.False(b.Scope!.Blind);
        Assert.Null(BlindNote(b));
        foreach (var p in new[] { "BoxMod.esp", "Skyrim.esm", "Mid.esp", "Base.esp" }) Assert.Contains(p, b.Scope.Trusted);
        Assert.Null(Tip(b));
    }

    /// <summary>A scan that recorded its masters' headers but says nothing of one on the way down (not in its record): the
    /// reason is not known, which is neither "could not be read" nor "scan again"; HeaderFailed says not known (null), not no.</summary>
    [Fact]
    public void RP2_1_a_master_the_record_does_not_name_is_not_known_not_an_older_scan()
    {
        var b = Open("unnamed", new JsonArray(Read("Skyrim.esm")));
        Assert.True(b.Scope!.Blind);
        Assert.Null(b.Scope.HeaderFailed);
        Assert.Equal("not all of the mod's masters are known, so some rows of the mod's own may be listed as conflicts with the load order", BlindNote(b));
        Assert.Equal(Lead + "Not all of the mod's masters are known, so " + So, Tip(b));
    }
}
