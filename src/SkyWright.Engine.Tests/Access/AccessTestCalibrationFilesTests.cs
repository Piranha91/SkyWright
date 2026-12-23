using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>Every test calibration file a test may read (each file in fixtures/access-calibration) carries every row the
/// reader requires, so a calibration merge that adds a row cannot leave a fixture behind: such a file is refused when it is
/// read, and every case reading it fails for that reason instead of for what it tests (plan 13.61 (3)).</summary>
public class AccessTestCalibrationFilesTests
{
    [Fact]
    public void Every_test_calibration_file_carries_every_required_row()
    {
        var dir = AccessCalibrationTests.Fixture("access-calibration");
        var files = Directory.GetFiles(dir, "*.json").Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        Assert.Contains("test-measured-wall-open.json", files);
        var refused = new List<string>();
        foreach (var f in files)
        {
            try { AccessCalibration.ReadFile(Path.Combine(dir, f!), allowTest: true); }
            catch (AccessCalibrationException e) { refused.Add($"{f}: {e.Message}"); }
        }
        Assert.True(refused.Count == 0, "test calibration files the reader refuses:\n" + string.Join("\n", refused));
    }
}
