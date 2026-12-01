using System.Diagnostics;

namespace Workbench;

/// <summary>Where every program the app starts keeps its run records (SkyWright's run log, <c>SKYWRIGHT_RUNLOG_DIR</c>): a
/// folder beside what that start writes, never the user's shared store (%LOCALAPPDATA%\SkyWright\runs), which a program
/// started without it appends to. The one owner: a ProcessStartInfo the app uses is made here (RunLogFolderTests holds the app to
/// that).</summary>
internal static class RunLogFolder
{
    internal const string Variable = "SKYWRIGHT_RUNLOG_DIR";

    /// <summary>The run log kept in <paramref name="folder"/>: its <c>runlog</c> subfolder.</summary>
    internal static string In(string folder) => Path.Combine(Path.GetFullPath(folder), "runlog");

    /// <summary>The run log beside <paramref name="file"/>, in that file's folder.</summary>
    internal static string Beside(string file) => In(Path.GetDirectoryName(Path.GetFullPath(file))!);

    /// <summary>A program started with its run records in <paramref name="runlogDir"/> and no console window of its own (the
    /// app has no console, so a console program it starts would otherwise open one; its children inherit the windowless
    /// console, so they open none either); the caller redirects its output and sets the rest.</summary>
    internal static ProcessStartInfo Start(string program, string runlogDir)
    {
        var psi = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true };
        psi.Environment[Variable] = runlogDir;   // set, not left to a default
        return psi;
    }
}
