using System;
using System.IO;
using System.Linq;

namespace SkyWright.Engine;

/// <summary>
/// The modder's Stop on one check of a running scan, as the app leaves it for runcontrol. The app kills the check's probe
/// from outside, which runcontrol sees only as a nonzero exit, the same as a crash; so before killing it the app writes a
/// mark under the scan's run-log folder (the folder runcontrol and the probes record their runs in,
/// <c>SKYWRIGHT_RUNLOG_DIR</c>), and runcontrol reads it when the check's child ends: a check with a mark is recorded as
/// stopped by the modder and is never run again. The one owner of the mark's place and name.
/// </summary>
public static class StopMarks
{
    /// <summary>The folder under the run-log folder that holds one mark per check stopped.</summary>
    public const string Folder = "stopped-by-you";

    static string PathOf(string store, string checkId) =>
        Path.Combine(store, Folder, new string(checkId.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()) + ".txt");

    /// <summary>Marks <paramref name="checkId"/> as stopped by the modder in the scan whose run-log folder is <paramref name="store"/>.</summary>
    public static void Write(string store, string checkId)
    {
        var path = PathOf(store, checkId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, DateTime.UtcNow.ToString("o"));
    }

    /// <summary>Whether the modder stopped <paramref name="checkId"/> in this scan; the run-log folder is this process's
    /// <c>SKYWRIGHT_RUNLOG_DIR</c> unless <paramref name="store"/> names one.</summary>
    public static bool Has(string checkId, string? store = null)
    {
        store ??= Environment.GetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR");
        return !string.IsNullOrWhiteSpace(store) && File.Exists(PathOf(store, checkId));
    }

    /// <summary>Whether the modder stopped <paramref name="checkId"/>, with the mark used up: runcontrol takes it when it
    /// labels a result with it, so it never labels a later run (a resume's own crash). <c>SKYWRIGHT_RUNLOG_DIR</c> unless
    /// <paramref name="store"/> names the run-log folder.</summary>
    public static bool Take(string checkId, string? store = null)
    {
        store ??= Environment.GetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR");
        if (string.IsNullOrWhiteSpace(store)) return false;
        var path = PathOf(store, checkId);
        if (!File.Exists(path)) return false;
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return true;
    }
}
