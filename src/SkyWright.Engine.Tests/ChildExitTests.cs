using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests;

public sealed class ChildExitTests
{
    [Fact]
    public void A_process_whose_handle_did_not_signal_is_never_a_confirmed_stop()
    {
        using var child = ChildRunner.Launched.Start(new ChildJob("exit-test", new[] { "cmd.exe", "/c", "ping -n 120 127.0.0.1" }),
            pipes: true, suspended: true, null, null);
        Assert.Null(child.Refused);
        // Windows may report an empty job before signaling the process. Hold that observation at timeout.
        bool waited = false;
        child.StopWaitForTest = (_, _) => { waited = true; return 258; };
        var result = child.Stop(2);
        Assert.True(waited);
        Assert.False(result.Gone);
        Assert.Contains("exit was NOT confirmed", result.How);
        Assert.NotNull(child.WaitForExit(5));
    }

    /// <summary>Real processes, no seam: a launch and its two descendants, each held by its own handle while it runs (bound
    /// by membership in this test's own job, never by a bare process id), must all be signaled at the instant a stop that
    /// says "gone" returns. Windows empties a job's count a few milliseconds before it signals a dying process, so a stop
    /// that judged by the count alone would fail here; several rounds make that near certain.</summary>
    [Fact]
    public void A_confirmed_stop_returns_only_after_every_process_of_the_tree_has_exited()
    {
        for (int round = 1; round <= 5; round++)
        {
            using var app = ChildRunner.KillOnCloseJob.Create();
            using var started = app.Start(new ChildJob("exit-real-" + round,
                new[] { "cmd.exe", "/c", "start /b ping -n 120 127.0.0.1 >nul & ping -n 120 127.0.0.1 >nul" }));
            var held = new List<System.Diagnostics.Process>();
            try
            {
                var until = DateTime.UtcNow.AddSeconds(15);
                while (held.Count < 2 && DateTime.UtcNow < until)
                {
                    foreach (var p in System.Diagnostics.Process.GetProcessesByName("PING"))
                    {
                        bool mine = false;
                        try { mine = !held.Any(h => h.Id == p.Id) && app.Holds(p); }
                        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                        if (mine) held.Add(p); else p.Dispose();
                    }
                    if (held.Count < 2) Thread.Sleep(20);
                }
                Assert.True(held.Count == 2, $"round {round}: both descendants were held while they ran, got {held.Count}");
                held.Add(started.Process);

                var result = started.Stop(15);

                var running = held.Where(p => !Signaled(p)).Select(p => $"{p.ProcessName} {p.Id}").ToList();
                Assert.True(result.Gone, $"round {round}: the stop says the tree is gone ({result.How})");
                Assert.True(running.Count == 0, $"round {round}: every process of the tree had exited when the stop returned, still running: {string.Join(", ", running)}");
            }
            finally
            {
                foreach (var p in held.Where(p => p != started.Process)) p.Dispose();
            }
        }
    }

    // A wait of zero on the process's own handle: signaled only once the process has exited.
    static bool Signaled(System.Diagnostics.Process p) => WaitForSingleObject(p.Handle, 0) == 0;

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
}
