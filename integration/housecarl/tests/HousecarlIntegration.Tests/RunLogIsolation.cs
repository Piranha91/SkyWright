using System.Runtime.CompilerServices;

namespace SkyWright.Engine.Tests;

/// <summary>Every program these tests start inherits a scratch run-log data folder, so a program started without a run-log
/// folder records into it, never into the user's own store (%LOCALAPPDATA%\SkyWright\runs). A test that wants another
/// store sets its own; the caller's SKYWRIGHT_DATA_DIR, when set, is kept.</summary>
static class RunLogIsolation
{
    internal static readonly string Folder = Path.Combine(Path.GetTempPath(), $"skywright-tests-runlog-data-{Environment.ProcessId}");

    [ModuleInitializer]
    internal static void Isolate()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SKYWRIGHT_DATA_DIR")))
            Environment.SetEnvironmentVariable("SKYWRIGHT_DATA_DIR", Folder);
    }
}
