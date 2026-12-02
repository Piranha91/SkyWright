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
    /// every process in it. Closing the handle here is that same event; the guard child-runner ends a real holder process.</summary>
    [Fact]
    public void AScanInTheAppsJobEndsWhenTheJobCloses()
    {
        var job = ChildRunner.KillOnCloseJob.Create();
        using var s = job.Start(new ChildJob("t", new[] { "cmd.exe", "/c", "ping -n 120 127.0.0.1" }));
        var ping = PingIn(job);
        Assert.NotNull(ping);
        job.Dispose();
        Assert.True(GoneWithin(s.Process, Launcher.CloseWait), "the process outlived its job");
        Assert.True(GoneWithin(ping!, Launcher.CloseWait), "the process it started outlived the job");
    }

    /// <summary>The ping that cmd.exe starts at once, when it is in <paramref name="job"/> (within 10 s), else null.</summary>
    static Process? PingIn(ChildRunner.KillOnCloseJob job)
    {
        for (int i = 0; i < 200; i++)
        {
            foreach (var p in Process.GetProcessesByName("PING"))
            {
                bool mine; try { mine = job.Holds(p); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { mine = false; }
                if (mine) return p;
                p.Dispose();
            }
            Thread.Sleep(50);
        }
        return null;
    }

    static ProcessStartInfo Cmd(string command)
    {
        var psi = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add("/c"); psi.ArgumentList.Add(command);
        return psi;
    }

    /// <summary>Review of round 7, should-fix 7: the scan's program is started inside the app's job (created suspended, put
    /// in the job, then let run, through the Engine's KillOnCloseJob.Start), so a check it starts at once is in the job too;
    /// its output reaches the launcher line by line.</summary>
    [Fact]
    public void TheLaunchersScanStartsInsideTheAppsJob()
    {
        using var run = Launcher.Launch(Cmd("echo started& ping -n 120 127.0.0.1"));
        try
        {
            Assert.Null(run.Untied);
            var job = (ChildRunner.KillOnCloseJob)typeof(Launcher).GetField("_appJob", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
            Assert.True(job.Holds(run.Process));
            Assert.Equal("started", run.Out.ReadLine());
            var ping = PingIn(job);
            Assert.NotNull(ping);
            ping!.Dispose();
        }
        finally { try { run.Process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } }
        Assert.NotNull(run.Wait());
    }

    /// <summary>Review of round 7, should-fix 7: when Windows will not put the scan in the app's job, it runs untied, Details
    /// says why, and the close question does not promise that closing stops what it cannot keep stopped.</summary>
    [Fact]
    public void AScanWindowsWillNotPutInTheJobRunsUntiedAndTheQuestionSaysSo()
    {
        var fault = typeof(ChildRunner).GetField("FailContainmentForGuard", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        fault.SetValue(null, "assign");
        try
        {
            using var run = Launcher.Launch(Cmd("echo hello"));
            Assert.NotNull(run.Untied);
            Assert.StartsWith("Windows would not put the scan in SkyWright's job object (AssignProcessToJobObject refused the launched process", run.Untied);
            Assert.EndsWith("so this scan would keep running if SkyWright ended without its window being closed; closing the window asks, and a check still running 10 seconds after the scan is stopped may go on after SkyWright closes.", run.Untied);
            Assert.Equal("hello", run.Out.ReadLine());
            Assert.Equal(0, run.Wait());
        }
        finally { fault.SetValue(null, null); }
        var q = Shell.ScanCloseQuestion("C:\\w\\20261201T000000Z", untied: true);
        Assert.Equal("A scan is running. Closing SkyWright now tells it and every check it started to stop, and the scan gives no result; SkyWright could not tie this scan to itself (Details says why), so a check still running 10 seconds later may go on after SkyWright closes. The files it has written so far stay in C:\\w\\20261201T000000Z. Keep scanning, or stop the scan and close?", q);
        Assert.DoesNotContain("now stops it", q);
    }
}
