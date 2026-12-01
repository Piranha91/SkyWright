using System.Diagnostics;

namespace SkyWright.Engine.Tests;

/// <summary>Separate stdout and stderr for the module's CLI assertions.</summary>
internal static class ModuleTestProcess
{
    internal static (int Exit, string Out, string Err) Run(ProcessStartInfo start, string program,
        int runMilliseconds = 120_000, int outputMilliseconds = 5_000)
    {
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{program} did not start; check its path and retry.");
        using var reads = new CancellationTokenSource();
        var output = process.StandardOutput.ReadToEndAsync(reads.Token);
        var error = process.StandardError.ReadToEndAsync(reads.Token);
        try
        {
            if (!process.WaitForExit(runMilliseconds))
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { /* exited between the deadline and Kill */ }
                process.WaitForExit(5_000);
                throw new TimeoutException($"{program} did not finish within {runMilliseconds} ms; check its inputs and retry.");
            }
            // A descendant can keep a redirected pipe open after the program itself has exited.
            // Bound both reads together, then cancel them before disposing the streams on a timeout.
            try { Task.WhenAll(output, error).WaitAsync(TimeSpan.FromMilliseconds(outputMilliseconds)).GetAwaiter().GetResult(); }
            catch (TimeoutException)
            {
                string pending = !output.IsCompleted && !error.IsCompleted ? "standard output and standard error"
                    : !output.IsCompleted ? "standard output" : "standard error";
                throw new TimeoutException($"{program} exited but reading its {pending} did not finish within {outputMilliseconds} ms; close its child programs and retry.");
            }
            return (process.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult());
        }
        finally { reads.Cancel(); }
    }
}
