using System.Diagnostics;
using Xunit;

namespace SkyWright.Engine.Tests;

/// <summary>A program a test starts without a run-log folder records into a scratch folder, never the user's own store.</summary>
public sealed class RunLogIsolationTests
{
    [Fact]
    public void A_program_these_tests_start_inherits_a_scratch_run_log_data_folder()
    {
        var psi = new ProcessStartInfo("cmd.exe", "/c echo %SKYWRIGHT_DATA_DIR%") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        using var p = Process.Start(psi)!;
        var seen = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        Assert.False(seen.Length == 0 || seen == "%SKYWRIGHT_DATA_DIR%", "a child of the tests sees no SKYWRIGHT_DATA_DIR");
        Assert.NotEqual(Path.GetFullPath(SkyWright.RunLog.RunPaths.UserStoreDir), Path.GetFullPath(Path.Combine(seen, "runs")));
    }
}
