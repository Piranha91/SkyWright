// Explicit rather than relying on ImplicitUsings: this file is LINKED into the geometry probes
// that do not reference housecarl-core (the run store's snapshot swap uses it), and not all of
// those projects enable implicit usings. A no-op where they are enabled.
using System.IO;

namespace SkyWright.RunLog;

/// <summary>Atomic file commit — the <c>File.Replace</c> swap every houseCARL write's FINAL step funnels through; contract in docs/architecture/output-and-artifacts.md.</summary>
public static class AtomicFile
{
    // Guard-only observation point. Production leaves this null; the run-log regression probe
    // uses it to hold a real staged snapshot at the exact boundary before Commit.
    internal static System.Action<string, string>? AfterStageForGuard;

    /// <summary>Atomically write <paramref name="bytes"/> to <paramref name="finalPath"/> via a sibling temp; throws on any failure, leaving the prior file byte-intact.</summary>
    public static void WriteAllBytes(string finalPath, byte[] bytes)
    {
        var staged = finalPath + ".houseCARL-tmp";                 // sibling of the target ⇒ same volume ⇒ Commit's invariant holds
        try { if (File.Exists(staged)) File.Delete(staged); } catch { /* a stuck temp surfaces on the write below */ }
        try
        {
            File.WriteAllBytes(staged, bytes);
            AfterStageForGuard?.Invoke(staged, finalPath);
            Commit(staged, finalPath);
        }
        catch
        {
            try { if (File.Exists(staged)) File.Delete(staged); } catch { /* best-effort: never mask the real failure */ }
            throw;
        }
    }

    /// <summary>Commit a fully-written <paramref name="stagedPath"/> onto <paramref name="finalPath"/>, which must be on the same volume; throws rather than degrading.</summary>
    public static void Commit(string stagedPath, string finalPath)
    {
        try
        {
            File.Replace(stagedPath, finalPath, destinationBackupFileName: null);
        }
        // FileNotFoundException ONLY: every other failure must stay loud — see the note.
        catch (FileNotFoundException)
        {
            // File.Replace cannot create, so the fresh-file case is served by a rename; a missing source still throws.
            File.Move(stagedPath, finalPath, overwrite: true);
        }
    }
}
