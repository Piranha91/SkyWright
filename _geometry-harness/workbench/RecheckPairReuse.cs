using System.Security.Cryptography;

namespace Workbench;

/// <summary>Session-local receipts for the probe's immutable pair answers, never for finding rows or query domains.
/// Each arm still discovers and classifies its current inputs. SurfaceQuery owns the exact geometry/pose/policy key.
/// Only successful outputs of the installed local probe are offered, under the complete chosen package identity.</summary>
internal sealed class RecheckPairReuse
{
    internal const int MaxFiles = 6;
    internal const long MaxBytes = 128L * 1024 * 1024;
    internal sealed record Job(string Package, string Output, IReadOnlyList<string> Inputs, IReadOnlyDictionary<string, string> InputHashes);
    internal sealed record Receipt(string Package, string Path, string Sha256, long Bytes);
    readonly List<Receipt> receipts = new();
    readonly object sync = new();

    /// <summary>A verified bundle's optional answers use the same bounded session owner as completed proof arms.
    /// The frozen receipt hash, not the file's current bytes alone, is the authority.</summary>
    internal bool Offer(Receipt receipt)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(receipt.Package) || receipt.Bytes <= 0 || receipt.Bytes > MaxBytes
                || new FileInfo(receipt.Path).Length != receipt.Bytes || !string.Equals(Sha(receipt.Path), receipt.Sha256, StringComparison.OrdinalIgnoreCase)) return false;
            lock (sync)
            {
                if (receipts.Any(r => r.Package == receipt.Package && string.Equals(r.Path, receipt.Path, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(r.Sha256, receipt.Sha256, StringComparison.OrdinalIgnoreCase))) return true;
                receipts.RemoveAll(r => string.Equals(r.Path, receipt.Path, StringComparison.OrdinalIgnoreCase));
                receipts.Add(receipt with { Sha256 = receipt.Sha256.ToUpperInvariant() });
                while (receipts.Count > MaxFiles || receipts.Sum(r => r.Bytes) > MaxBytes) receipts.RemoveAt(0);
            }
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal Job? Prepare(string probe, string folder, string? local, string package, string workDir, List<string> args)
    {
        // A bundle can select an older installed build. Its command contract is preserved without assuming these flags.
        if (probe != "overlapprobe" || local is null || string.IsNullOrWhiteSpace(package)
            || !string.Equals(Path.GetFullPath(folder), Path.GetFullPath(local), StringComparison.OrdinalIgnoreCase)
            || args.Any(a => a.StartsWith("--pair-cache-", StringComparison.Ordinal))) return null;
        var inputs = new List<string>();
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        lock (sync)
        {
            foreach (var r in receipts.ToArray())
            {
                if (r.Package != package) continue;
                try
                {
                    if (new FileInfo(r.Path).Length != r.Bytes || Sha(r.Path) != r.Sha256) { receipts.Remove(r); continue; }
                    inputs.Add(r.Path);
                    hashes.Add(r.Path, r.Sha256);
                }
                catch (IOException) { receipts.Remove(r); }
                catch (UnauthorizedAccessException) { receipts.Remove(r); }
            }
        }
        var output = Path.Combine(workDir, "pairs-" + Guid.NewGuid().ToString("N") + ".jsonl.gz");
        foreach (var input in inputs) args.AddRange(new[] { "--pair-cache-read", input });
        args.AddRange(new[] { "--pair-cache-write", output });
        return new(package, output, inputs, hashes);
    }

    internal static void VerifyInputs(Job? job)
    {
        if (job is null) return;
        foreach (var input in job.InputHashes)
        {
            bool same;
            try { same = Sha(input.Key) == input.Value; }
            catch (IOException) { same = false; }
            catch (UnauthorizedAccessException) { same = false; }
            if (!same) throw new InvalidOperationException("Stored geometry answers changed during the proof; retry with stable proof files.");
        }
    }

    /// <summary>Call after the emit exists and the complete probe package has been checked again. Aborts, failures and
    /// replaced bytes never become reuse inputs. Reclamation forgets receipts; it never deletes the user's proof files.</summary>
    internal bool Complete(Job? job, int exit, string packageAfter)
    {
        if (job is null || exit != 0 || job.Package != packageAfter) return false;
        try
        {
            var size = new FileInfo(job.Output).Length;
            if (size <= 0 || size > MaxBytes) return false;
            return Offer(new Receipt(job.Package, job.Output, Sha(job.Output), size));
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    static string Sha(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
