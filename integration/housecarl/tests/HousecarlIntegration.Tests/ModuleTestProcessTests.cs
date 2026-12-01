using System.Diagnostics;
using Xunit;

namespace SkyWright.Engine.Tests;

public sealed class ModuleTestProcessTests
{
    static ProcessStartInfo Python(string code, params string[] args)
    {
        var start = new ProcessStartInfo("python")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(code);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return start;
    }

    [Fact]
    public void Completed_program_keeps_both_streams_and_its_exit_code()
    {
        var result = ModuleTestProcess.Run(Python("import sys; print('answer'); print('diagnostic', file=sys.stderr); sys.exit(7)"), "fixture reader");
        Assert.Equal(7, result.Exit);
        Assert.Equal("answer", result.Out.Trim());
        Assert.Equal("diagnostic", result.Err.Trim());
    }

    [Theory]
    [InlineData("stdout", "standard output")]
    [InlineData("stderr", "standard error")]
    public async Task Exited_program_with_a_descendant_holding_a_pipe_fails_by_name(string stream, string description)
    {
        string pidFile = Path.Combine(Path.GetTempPath(), "module-held-pipe-" + Guid.NewGuid().ToString("N") + ".pid");
        const string code = """
            import pathlib, subprocess, sys
            held = subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(30)'],
                stdin=subprocess.DEVNULL,
                stdout=sys.stdout if sys.argv[1] == 'stdout' else subprocess.DEVNULL,
                stderr=sys.stderr if sys.argv[1] == 'stderr' else subprocess.DEVNULL)
            pathlib.Path(sys.argv[2]).write_text(str(held.pid))
            print('parent finished')
            print('parent diagnostic', file=sys.stderr)
            """;
        var run = Task.Run(() => ModuleTestProcess.Run(Python(code, stream, pidFile), "fixture reader", outputMilliseconds: 250));
        Exception? failure;
        try
        {
            // A watchdog for the regression itself: the old helper gets here only when this outer wait expires.
            failure = await Record.ExceptionAsync(() => run.WaitAsync(TimeSpan.FromSeconds(8)));
        }
        finally
        {
            if (File.Exists(pidFile))
            {
                int pid = int.Parse(File.ReadAllText(pidFile));
                try
                {
                    using var held = Process.GetProcessById(pid);
                    if (!held.HasExited) held.Kill(entireProcessTree: true);
                    held.WaitForExit(5_000);
                }
                catch (ArgumentException) { /* already exited */ }
                File.Delete(pidFile);
            }
            // Reap the old unbounded helper after releasing its held pipe; never leave a test task behind.
            try { await run.WaitAsync(TimeSpan.FromSeconds(5)); } catch (TimeoutException) { }
        }
        var timeout = Assert.IsType<TimeoutException>(failure);
        Assert.Contains("fixture reader", timeout.Message);
        Assert.Contains(description, timeout.Message);
        Assert.Contains("retry", timeout.Message);
        Assert.DoesNotContain('\n', timeout.Message);
    }

    [Fact]
    public void Program_that_does_not_exit_has_a_separate_deadline()
    {
        var failure = Assert.Throws<TimeoutException>(() => ModuleTestProcess.Run(
            Python("import time; time.sleep(30)"), "fixture reader", runMilliseconds: 500));
        Assert.Contains("fixture reader did not finish", failure.Message);
        Assert.Contains("retry", failure.Message);
    }
}
