using System.Security.Cryptography;
using System.Text.Json;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>The guard for plan section 5: a test calibration file never ships. It fails when any file in a build's Data\
/// folder is a test calibration file: one whose bytes equal a test fixture's, or any access calibration whose purpose is
/// "test", whatever its name.</summary>
public class AccessTestCalibrationGuardTests
{
    /// <summary>Every file under <paramref name="dataDir"/> that is a test calibration file, with why.</summary>
    internal static List<string> Offenders(string dataDir, IEnumerable<string> testFiles)
    {
        var testHashes = testFiles.Select(f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))).ToHashSet();
        var found = new List<string>();
        foreach (var f in Directory.EnumerateFiles(dataDir, "*", SearchOption.AllDirectories))
        {
            var bytes = File.ReadAllBytes(f);
            if (testHashes.Contains(Convert.ToHexString(SHA256.HashData(bytes)))) { found.Add($"{f}: a test fixture's bytes"); continue; }
            if (!f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var doc = JsonDocument.Parse(bytes.AsMemory(bytes.Length >= 3 && bytes[0] == 0xEF ? 3 : 0));
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("schema", out var s) && s.ValueKind == JsonValueKind.String && s.GetString() == AccessCalibration.Schema
                    && doc.RootElement.TryGetProperty("purpose", out var p) && (p.ValueKind != JsonValueKind.String || p.GetString() != "shipped"))
                    found.Add($"{f}: an access calibration whose purpose is not shipped");
            }
            catch (JsonException) { }
        }
        return found;
    }

    static string[] TestFiles() => Directory.GetFiles(AccessCalibrationTests.Fixture("access-calibration"), "*.json");

    /// <summary>The build this test runs from: the folder above it holding skywright-layout.json.</summary>
    internal static string BuildData()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "skywright-layout.json"))) return Path.Combine(d.FullName, "Data");
        throw new Xunit.Sdk.XunitException($"No SkyWright build holds this test ({AppContext.BaseDirectory}); build with scripts\\build.ps1 and run the test from bin\\<Configuration>.");
    }

    [Fact]
    public void No_test_calibration_file_is_in_the_builds_Data_folder()
    {
        Assert.True(TestFiles().Length >= 2, "the test calibration fixtures were not copied beside the tests");
        var data = BuildData();
        Assert.Empty(Offenders(data, TestFiles()));
        var shipped = AccessCalibration.ReadFile(Path.Combine(data, AccessCalibration.FileName));
        Assert.Equal("shipped", shipped.Purpose);
        Assert.Equal(AccessCalibration.ReadFile(AccessCalibrationTests.ShippedPath).Sha256, shipped.Sha256);
    }

    [Fact]
    public void The_guard_finds_a_test_file_under_any_name()
    {
        string dir = Path.Combine(Path.GetTempPath(), "access-guard-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        try
        {
            File.Copy(AccessCalibrationTests.ShippedPath, Path.Combine(dir, AccessCalibration.FileName));
            Assert.Empty(Offenders(dir, TestFiles()));
            File.Copy(AccessCalibrationTests.TestPath(), Path.Combine(dir, "sub", "renamed.bin"));
            var text = File.ReadAllText(AccessCalibrationTests.TestPath("test-measured-step60.json")).Replace("\"about\"", "\"note\": \"edited\", \"about\"");
            File.WriteAllText(Path.Combine(dir, "calibration-copy.json"), text);
            var found = Offenders(dir, TestFiles());
            Assert.Equal(2, found.Count);
            Assert.Contains(found, f => f.EndsWith("renamed.bin: a test fixture's bytes", StringComparison.Ordinal));
            Assert.Contains(found, f => f.EndsWith("calibration-copy.json: an access calibration whose purpose is not shipped", StringComparison.Ordinal));
        }
        finally { Directory.Delete(dir, true); }
    }
}

/// <summary>The test calibration files themselves: refused by a scan, read by a test, one band apart.</summary>
public class AccessTestCalibrationFileTests
{
    static string TestPath(string name = "test-measured.json") => AccessCalibrationTests.TestPath(name);

    [Fact]
    public void A_test_file_is_refused_unless_a_test_asks_for_it()
    {
        var e = Assert.Throws<AccessCalibrationException>(() => AccessCalibration.ReadFile(TestPath()));
        Assert.Equal("The access calibration file test-measured.json is a test file, which a scan never uses; restore access-calibration.json from a fresh build of SkyWright.", e.Message);
        var cal = AccessCalibration.ReadFile(TestPath(), allowTest: true);
        Assert.Equal("test", cal.Purpose);
        Assert.Equal(["C1"], cal.CalibratedSetups);
        Assert.Equal(120, cal.ForSetup(AccessBehaviours.PlayerJumpStandingHeight, "C1")!.Band.Strict);
        Assert.Equal(48, cal.ForSetup(AccessBehaviours.PlayerJumpStandingHeight, MovementSetup.OrdinaryName)!.Band.Strict);
    }

    /// <summary>The frozen file of plan 13.13: the calibration as it was before the player lab games, for the cases whose
    /// expectation is "this row is not measured, so no verdict".</summary>
    internal const string BeforePlayerLab = "test-before-player-lab.json";

    [Fact]
    public void The_file_before_the_player_lab_keeps_the_rows_the_lab_measured_unmeasured()
    {
        Assert.Throws<AccessCalibrationException>(() => AccessCalibration.ReadFile(TestPath(BeforePlayerLab)));
        var cal = AccessCalibration.ReadFile(TestPath(BeforePlayerLab), allowTest: true);
        Assert.Equal("test", cal.Purpose);
        Assert.Empty(cal.CalibratedSetups);
        foreach (var id in new[] { AccessBehaviours.PlayerStepUp, AccessBehaviours.PlayerSlopeMesh, AccessBehaviours.PlayerJumpStandingHeight,
                                   AccessBehaviours.PlayerJumpRunningHeight, AccessBehaviours.PlayerJumpGap, AccessBehaviours.LayerStaticBlocksPlayerBody,
                                   AccessBehaviours.LayerStaticSupportsPlayer, AccessBehaviours.LayerStaticStopsAim,
                                   AccessBehaviours.PlayerBodyRadius, AccessBehaviours.PlayerBodyHeight, AccessBehaviours.PlayerDropNoDamage,
                                   AccessBehaviours.PlayerSlopeMeshStand, AccessBehaviours.PlayerGapWithoutJump, AccessBehaviours.PlayerJumpCeiling,
                                   AccessBehaviours.PlayerAimLineSlit, AccessBehaviours.PlayerPromptNeedsCollision, AccessBehaviours.PlayerLockKeyOnly,
                                   AccessBehaviours.PlayerLockPickable })
        {
            Assert.Equal("open", cal.Entry(id).Status);
            Assert.Equal(new AccessBand(null, false, null, false), cal.Band(id));
        }
        Assert.Equal("observed", cal.Entry(AccessBehaviours.PlayerPickLength).Status);
        Assert.Equal(LayerAnswer.Open, cal.LayerEffect("SKYL_STATIC", AccessActorField.Player, AccessLayerEffect.StopsAim));
        Assert.Equal(LayerAnswer.Yes, cal.LayerEffect("SKYL_STATIC", AccessActorField.Npc, AccessLayerEffect.Supports));
    }

    [Fact]
    public void The_hash_is_the_files_bytes_and_one_band_changes_it()
    {
        var a = AccessCalibration.ReadFile(TestPath(), allowTest: true);
        var b = AccessCalibration.ReadFile(TestPath("test-measured-step60.json"), allowTest: true);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(TestPath()))), a.Sha256);
        Assert.NotEqual(a.Sha256, b.Sha256);
        Assert.Equal(60, b.StrictEnd(AccessBehaviours.NpcStepUp));
        var differing = a.Entries.Keys.Where(k => a.Entries[k].Band != b.Entries[k].Band).ToList();
        Assert.Equal([AccessBehaviours.NpcStepUp], differing);
    }
}
