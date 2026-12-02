using System.Diagnostics;
using SkyWright.Engine;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Closing SkyWright's window while a scan runs stops the scan (the owner's "Yes, both", decisions row 197): the
/// close asks first, "Keep scanning" being the default; "Stop the scan and close" stops it through the Stop button's owner;
/// and SkyWright's process ending any other way ends the scan, through the Engine's kill-on-close job (the one runcontrol
/// puts each check in).</summary>
[Collection("Shell"), Trait("tier", "unit")]
public sealed class ScanCloseTests
{
    static Process Sleeper() => Process.Start(new ProcessStartInfo("ping", "-n 120 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;

    static bool GoneWithin(Process p, TimeSpan limit) => p.WaitForExit((int)limit.TotalMilliseconds);

    [Fact]
    public void AClosingWindowAsksOnlyWhileAScanRunsAndKeepsScanningByDefault()
    {
        bool asked = false;
        Assert.Equal(Shell.ScanCloseChoice.Close, Shell.ScanClose(false, () => { asked = true; return true; }));
        Assert.False(asked);                                                      // idle: unchanged, nothing asked
        Assert.Equal(Shell.ScanCloseChoice.Keep, Shell.ScanClose(true, () => false));
        Assert.Equal(Shell.ScanCloseChoice.Stop, Shell.ScanClose(true, () => true));
        Assert.Equal("A scan is running. Closing SkyWright now stops it and every check it started, and the scan gives no result; the files it has written so far stay in C:\\w\\20261201T000000Z. Keep scanning, or stop the scan and close?",
            Shell.ScanCloseQuestion("C:\\w\\20261201T000000Z"));
    }

    /// <summary>Stop: the scan's process (here a stand-in) is ended through AbortRun, and StopForClose returns once its
    /// task has ended, within the stated limit.</summary>
    [Fact]
    public async Task StopTheScanAndCloseEndsTheScanWithinTheLimit()
    {
        var l = new Launcher();
        using var p = Sleeper();
        typeof(Launcher).GetField("_pipeline", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(l, p);
        typeof(Launcher).GetProperty(nameof(Launcher.RunTask), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.SetValue(l, p.WaitForExitAsync());
        var clock = Stopwatch.StartNew();
        Assert.Equal("the scan and every check it started were stopped", await l.StopForClose());
        Assert.True(p.HasExited);
        Assert.True(clock.Elapsed < Launcher.CloseWait, $"took {clock.Elapsed}");
        Assert.Equal("aborted", l.RunState);
        Assert.Equal("no scan was running", await l.StopForClose());
    }

    /// <summary>SkyWright's process ending (a crash, the task manager): Windows closes the job's last handle, which ends
    /// every process in it. Closing the handle here is that same event.</summary>
    [Fact]
    public void AScanInTheAppsJobEndsWhenTheJobCloses()
    {
        using var p = Sleeper();
        var job = ChildRunner.KillOnCloseJob.Create();
        job.Add(p);
        Assert.False(p.HasExited);
        job.Dispose();
        Assert.True(GoneWithin(p, Launcher.CloseWait), "the process outlived its job");
        // the launcher's own tie: the scan it starts goes into the app's job
        using var q = Sleeper();
        Assert.Null(Launcher.Tie(q));
        try { q.Kill(); } catch (InvalidOperationException) { }
    }
}
