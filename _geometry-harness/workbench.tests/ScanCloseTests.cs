using System.Diagnostics;
using SkyWright.Engine;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Closing SkyWright's window while a scan runs stops the scan (the owner's "Yes, both", decisions row 197): the
/// close asks first, "Keep scanning" being the default; "Stop the scan and close" stops it through the Stop button's owner;
/// and SkyWright's process ending any other way ends the scan, through the Engine's kill-on-close job (the one runcontrol
/// puts each check in). Tests here set process-wide switches (ChildRunner.FailContainmentForGuard, Launcher.MakeAppJob,
/// the app's job): the "Shell" collection disables parallelization (ShellCollection), so xunit runs it after every parallel
/// collection has finished, one test at a time, and no other test runs while a switch is set.</summary>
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

    /// <summary>Review of round 8, must-fix 3: the question says a scan is running, so when the scan ends while it is open
    /// it closes as "Keep scanning" (the window stays open, showing the finished scan), the answer both of its askers
    /// (Shell.ScanClosing and WriteCloser) already give a scan that ended while it was asked. A fail-safe closes it after
    /// 8 s, which only the old dialog needs.</summary>
    [Fact]
    public void TheQuestionClosesAsKeepWhenTheScanEndsWhileItIsOpen()
    {
        var runTask = typeof(Launcher).GetProperty(nameof(Launcher.RunTask), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!;
        var scan = new TaskCompletionSource();
        bool failSafe = false, stopped = true;
        var clock = Stopwatch.StartNew();
        ShellCollection.Ui.Value.Invoke(() =>
        {
            runTask.SetValue(Shell.Launcher, scan.Task);
            try
            {
                var end = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                end.Tick += (_, _) => { end.Stop(); scan.TrySetResult(); };
                var guard = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
                guard.Tick += (_, _) =>
                {
                    guard.Stop(); failSafe = true;
                    foreach (var s in System.Windows.PresentationSource.CurrentSources.OfType<System.Windows.PresentationSource>().ToList())
                        if (s.RootVisual is System.Windows.Window w) w.Close();
                };
                end.Start(); guard.Start();
                stopped = Shell.AskStopScan();
                end.Stop(); guard.Stop();
            }
            finally { runTask.SetValue(Shell.Launcher, null); }
        });
        Assert.False(failSafe, $"the question stayed open after the scan ended ({clock.Elapsed})");
        Assert.False(stopped);   // as "Keep scanning": the window is not closed and nothing is stopped
    }

    /// <summary>Stop: the scan's process (here a stand-in) is ended through AbortRun, and StopForClose returns once its
    /// task has ended, within the stated limit.</summary>
    [Fact]
    public async Task StopTheScanAndCloseEndsTheScanWithinTheLimit()
    {
        var l = new Launcher();
        using var run = Launcher.Launch(new ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", "ping -n 120 127.0.0.1" }, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true });
        var p = run.Process;
        typeof(Launcher).GetField("_activeRun", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(l, run);
        var work = Task.Run(() => run.Wait());
        typeof(Launcher).GetProperty(nameof(Launcher.RunTask), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.SetValue(l, work);
        var clock = Stopwatch.StartNew();
        Assert.Equal("the scan and every check it started were stopped", await l.StopForClose());
        Assert.True(p.HasExited);
        Assert.True(clock.Elapsed < Launcher.CloseWait, $"took {clock.Elapsed}");
        Assert.Equal("aborted", l.RunState);
        Assert.Equal("no scan was running", await l.StopForClose());
    }

    [Fact]
    public void Stopping_one_launch_confirms_its_child_has_exited_and_leaves_a_sibling_running()
    {
        using var job = ChildRunner.KillOnCloseJob.Create();
        using var first = job.Start(new ChildJob("first", new[] { "cmd.exe", "/c", "ping -n 120 127.0.0.1" }));
        using var descendant = PingIn(job);
        Assert.NotNull(descendant);
        using var other = job.Start(new ChildJob("other", new[] { "cmd.exe", "/c", "ping -n 120 127.0.0.1" }));
        var stopped = first.Stop(5);
        Assert.True(stopped.Gone, stopped.How);
        Assert.True(first.Process.HasExited);
        Assert.True(descendant!.HasExited);  // no allowance AFTER Stop returns
        Assert.False(other.Process.HasExited);
    }

    [Fact]
    public async Task An_unconfirmed_stop_never_says_every_check_ended_or_allows_another_scan()
    {
        var l = new Launcher();
        using var p = Sleeper();
        // the runner's own note, in its own terms: it belongs in the scan's log, never in what the modder reads
        const string how = "job object terminated; a process's exit was NOT confirmed within the cleanup allowance";
        using var run = new Launcher.Launched
        {
            Process = p, Out = TextReader.Null, Err = TextReader.Null, Wait = () => 0,
            StopTree = _ => (false, how),
        };
        var logged = new List<string>();
        typeof(Launcher.Launched).GetProperty("Log", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)
            ?.SetValue(run, new Action<string>(line => { lock (logged) logged.Add(line); }));
        typeof(Launcher).GetField("_activeRun", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(l, run);
        var pending = new TaskCompletionSource();
        typeof(Launcher).GetProperty(nameof(Launcher.RunTask), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.SetValue(l, pending.Task);
        try
        {
            Assert.Equal("Stopping the scan and every check it started.", l.AbortRun());
            await (Task)typeof(Launcher).GetField("_stopTask", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(l)!;
            pending.SetResult();
            const string said = "SkyWright told the scan and every check it started to stop, but could not make sure that all of them have ended; "
                + "the scan's log (named under Details) says why. Close SkyWright, check in Task Manager that none of its programs is still running, "
                + "then open it again to scan; earlier results are kept.";
            Assert.Equal(said, l.RunRefusal);
            Assert.False(l.CanContinue);
            Assert.Equal(said, Assert.Throws<InvalidOperationException>(() => l.Run()).Message);
            Assert.Equal(said, Assert.Throws<InvalidOperationException>(() => l.Continue()).Message);
            foreach (var word in new[] { "job object", "allowance", "process handle", "did not finish", "did not complete" })
                Assert.DoesNotContain(word, l.RunRefusal!, StringComparison.OrdinalIgnoreCase);
            lock (logged) Assert.Contains(logged, line => line.Contains(how));
        }
        finally
        {
            pending.TrySetResult();
            if (!p.HasExited) p.Kill(entireProcessTree: true);
            await p.WaitForExitAsync();
        }
    }

    // A scan step settles within this, whatever its programs do: the stated bound is 3 x CloseWait (tree, stop, output).
    static readonly TimeSpan SettleBound = Launcher.CloseWait * 3 + TimeSpan.FromSeconds(5);

    static Launcher.Launched LaunchCmd(string command) => Launcher.Launch(new ProcessStartInfo("cmd.exe")
        { ArgumentList = { "/c", command }, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true });

    static ChildRunner.KillOnCloseJob AppJob() => (ChildRunner.KillOnCloseJob)typeof(Launcher)
        .GetField("_appJob", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;

    [Fact]
    public void A_scan_that_ends_leaving_a_program_running_settles_and_stops_it()
    {
        var l = new Launcher();
        var logged = new List<string>();
        using var run = LaunchCmd("start /b ping -n 120 127.0.0.1 >nul 2>nul & exit /b 0");
        run.Log = line => { lock (logged) logged.Add(line); };
        using var ping = PingIn(AppJob());
        try
        {
            Assert.NotNull(ping);
            var reading = new[] { Task.Run(() => run.Out.ReadToEnd()), Task.Run(() => run.Err.ReadToEnd()) };
            var settle = Task.Run(() => l.WaitAndSettle(run, reading));
            Assert.True(settle.Wait(SettleBound), $"the step settled within {SettleBound.TotalSeconds:0} s of a scan that left a program running");
            Assert.Equal((true, (int?)0), settle.Result);
            Assert.Equal("When the scan ended, a program it had started was still running 10 seconds later; SkyWright stopped it and made sure it has ended.", l.AfterScanNote);
            Assert.True(ping!.WaitForExit(0), "the program left running was ended, by its own handle");
            Assert.DoesNotContain("could not make sure", Assert.Throws<InvalidOperationException>(() => l.Run()).Message);   // a later scan is not blocked
        }
        finally { if (ping is { HasExited: false }) ping.Kill(); }
    }

    [Fact]
    public void A_scan_that_ends_leaving_a_program_whose_stop_is_not_confirmed_settles_and_blocks_a_later_scan()
    {
        var l = new Launcher();
        using var ended = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { CreateNoWindow = true, UseShellExecute = false })!;
        ended.WaitForExit();
        const string how = "job object terminated; a process's exit was NOT confirmed within the cleanup allowance";
        var logged = new List<string>();
        using var run = new Launcher.Launched
        {
            Process = ended, Out = TextReader.Null, Err = TextReader.Null, Wait = () => 0,
            TreeEmpty = _ => false, StopTree = _ => (false, how), Log = line => { lock (logged) logged.Add(line); },
        };
        var settle = Task.Run(() => l.WaitAndSettle(run, Array.Empty<Task>()));
        Assert.True(settle.Wait(SettleBound), $"the step settled within {SettleBound.TotalSeconds:0} s");
        const string said = "When the scan ended, a program it had started was still running 10 seconds later; SkyWright told it to stop but could not "
            + "make sure it has ended; the scan's log (named under Details) says why. Close SkyWright, check in Task Manager that none of its programs "
            + "is still running, then open it again to scan; any results this scan made are kept.";
        Assert.Equal(said, l.AfterScanNote);
        Assert.Equal(said, Assert.Throws<InvalidOperationException>(() => l.Run()).Message);
        lock (logged) Assert.Contains(logged, line => line.Contains(how));
    }

    [Fact]
    public async Task A_stop_that_cannot_confirm_the_scan_ended_settles_without_waiting_for_it()
    {
        var l = new Launcher();
        using var p = Sleeper();
        using var run = new Launcher.Launched
        {
            Process = p, Out = TextReader.Null, Err = TextReader.Null, Wait = () => { p.WaitForExit(); return 0; },
            StopTree = _ => (false, "test: Windows could not confirm exit"),
        };
        typeof(Launcher).GetField("_activeRun", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(l, run);
        var pending = new TaskCompletionSource();
        typeof(Launcher).GetProperty(nameof(Launcher.RunTask), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.SetValue(l, pending.Task);
        try
        {
            l.AbortRun();
            var settle = Task.Run(() => l.WaitAndSettle(run, Array.Empty<Task>()));
            Assert.True(settle.Wait(SettleBound), $"the step settled within {SettleBound.TotalSeconds:0} s although the scan's program had not ended");
            Assert.Equal((false, (int?)null), settle.Result);
            Assert.False(p.HasExited);   // nothing claims it ended
            await (Task)typeof(Launcher).GetField("_stopTask", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(l)!;
            Assert.Equal(Launcher.StopUnconfirmedLine, l.RunRefusal);
        }
        finally
        {
            pending.TrySetResult();
            if (!p.HasExited) p.Kill(entireProcessTree: true);
            await p.WaitForExitAsync();
        }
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

    /// <summary>Review of round 8, should-fix 8: when Windows will not make the app's job at all, for any reason (here access
    /// denied, error 5, which a program that cannot be started also gives), the scan runs untied and Details says why, as
    /// when Windows will not put it in the job; the scan is not refused.</summary>
    [Fact]
    public void AJobWindowsWillNotMakeLetsTheScanRunUntied()
    {
        var appJob = typeof(Launcher).GetField("_appJob", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var held = appJob.GetValue(null);
        var make = Launcher.MakeAppJob;
        appJob.SetValue(null, null);
        Launcher.MakeAppJob = () => throw new System.ComponentModel.Win32Exception(5, "Windows would not create a job object for the scan");
        try
        {
            Launcher.Launched? run = null;
            var ex = Record.Exception(() => run = Launcher.Launch(Cmd("echo hello")));
            Assert.Null(ex);
            using (run)
            {
                Assert.StartsWith("Windows would not create a job object for the scan (Windows error 5), so this scan would keep running", run!.Untied);
                Assert.Equal("hello", run.Out.ReadLine());
                Assert.Equal(0, run.Wait());
            }
            Assert.Null(appJob.GetValue(null));   // the next scan tries again
        }
        finally { Launcher.MakeAppJob = make; appJob.SetValue(null, held); }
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
