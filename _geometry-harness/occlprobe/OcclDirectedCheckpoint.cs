using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

sealed record OcclDirectedBinding(string Schema, string Configuration, string Request, string Rule, string Build,
    string CameraPolicy, string State, string Renderer);
sealed record OcclDirectedViewResult(string Id, string Disposition, string Reason, string Cell, string Worldspace,
    float[]? Eye, float[]? LookAt, float Fov, string? PlaneMod, string? ContentMod, bool ViaDependent);
sealed record OcclDirectedPairResult(long Ordinal, string Id, string Plane, string Content, string Status,
    string? Refusal, IReadOnlyList<OcclDirectedViewResult> Views);
sealed record OcclDirectedMeasurement(string ViewId, string ReportPath, string ReportSha256);

/// <summary>Completed geometry work, not a child-process ledger. Each newline commits a whole input receipt or
/// pair; an interrupted last write is ignored. Reuse always requires fresh plugin/configuration/asset validation.
/// Every invocation writes a new file; it never mutates or truncates the checkpoint supplied for continuation.</summary>
sealed class OcclDirectedCheckpoint : IDisposable
{
    internal const string OtherInputs = "The directed checkpoint belongs to different inputs or code; start a new search.";
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    readonly FileStream _stream;
    sealed record Event(string Kind, JsonElement Value);
    internal sealed record Saved(OcclDirectedInventory? Inventory, IReadOnlyList<OcclModelSources.Identity> Assets, long PairCount,
        IReadOnlyDictionary<string, OcclDirectedMeasurement> Measurements, string Path, string Sha256, string? Stopped = null)
    {
        internal void RequireRestoredMeasurements(Func<string, bool>? restored)
        {
            if (Measurements.Count > 0 && (restored is null || !Measurements.Keys.All(restored)))
                throw new OcclContinuationStopped("The continuation could not restore every saved measurement; keep the previous checkpoint.",
                    OcclContinuationStopped.NotAllReadBack);
        }

        internal IEnumerable<OcclDirectedPairResult> Pairs => EnumeratePairs();
        internal IEnumerable<OcclDirectedPairResult> EnumeratePairs(CancellationToken cancel = default)
            => ReadPairs(Path, Sha256, cancel);
    }

    internal OcclDirectedCheckpoint(string path, OcclDirectedBinding binding)
    {
        _stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        Append("binding", binding);
    }

    void Append(string kind, object value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { kind, value }, Json);
        _stream.Write(bytes); _stream.WriteByte((byte)'\n'); _stream.Flush(true);
    }
    internal void Asset(OcclModelSources.Identity asset) => Append("asset", asset);
    internal void Inventory(OcclDirectedInventory inventory, CancellationToken cancel = default)
    {
        foreach (var (kind, value) in inventory.Events()) { cancel.ThrowIfCancellationRequested(); Append(kind, value); }
    }
    internal void Pair(OcclDirectedPairResult pair) => Append("pair", pair);
    internal void Measurement(OcclDirectedMeasurement view) => Append("view", view);
    internal void Invalidate(string reason) => Append("invalidated", reason);
    /// <summary>The stop a test aid asked for (OcclDirectedSearch.StopAfterPairs), recorded after the work it kept: the
    /// checkpoint stays one to continue from, and says why it ended there.</summary>
    internal void Stopped(string reason) => Append("stopped", reason);
    public void Dispose() => _stream.Dispose();

    /// <summary>A portable committed checkpoint plus the exact completed reports it consumes.
    /// The destination and adjacent report folder must be new; source artifacts are never changed.</summary>
    internal static IReadOnlyList<string> Export(string source, string destination, OcclDirectedBinding binding,
        CancellationToken cancel = default, Action<OcclDirectedPairResult>? visit = null)
    {
        cancel.ThrowIfCancellationRequested();
        var saved = Read(source, binding, cancel);
        string target = Path.GetFullPath(destination), folder = target + ".reports";
        if (File.Exists(target) || Directory.Exists(folder))
            throw new IOException("The portable checkpoint destination already exists; choose a new path.");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var files = new List<string> { target };
        using var writer = new OcclDirectedCheckpoint(target, binding);
        try
        {
            if (saved.Inventory is not null) writer.Inventory(saved.Inventory, cancel);
            foreach (var asset in saved.Assets) { cancel.ThrowIfCancellationRequested(); writer.Asset(asset); }
            foreach (var pair in saved.EnumeratePairs(cancel)) { writer.Pair(pair); visit?.Invoke(pair); }
            var copied = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var inputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var measured in saved.Measurements.Values.OrderBy(v => v.ViewId, StringComparer.Ordinal))
            {
                cancel.ThrowIfCancellationRequested();
                if (!copied.TryGetValue(measured.ReportSha256, out var path))
                {
                    // The established report reader enforces completion, size and exact bytes.
                    Directory.CreateDirectory(folder);
                    OcclRenderEvidence.ReadFile(measured.ReportPath, measured.ReportSha256, input =>
                    {
                        string copy = Path.Combine(folder, Path.GetFileName(input));
                        if (!inputs.Add(copy)) return;
                        File.Copy(input, copy);
                        files.Add(copy);
                    });
                    path = Path.Combine(folder, measured.ReportSha256.ToLowerInvariant() + "-planes.json");
                    File.Copy(measured.ReportPath, path, overwrite: false);
                    OcclRenderEvidence.ReadFile(path, measured.ReportSha256);
                    copied.Add(measured.ReportSha256, path); files.Add(path);
                }
                writer.Measurement(measured with { ReportPath = Path.GetRelativePath(Path.GetDirectoryName(target)!, path) });
            }
            if (saved.Stopped is { } stopped) writer.Stopped(stopped);
            cancel.ThrowIfCancellationRequested();
            return files.AsReadOnly();
        }
        catch (Exception ex) { writer.Invalidate(ex.Message); throw; }
    }

    static string ReportPath(string checkpoint, string stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) throw new InvalidDataException("The checkpoint report path is empty; start a new search.");
        if (Path.IsPathRooted(stored)) return Path.GetFullPath(stored); // existing run-local checkpoints
        string folder = Path.GetDirectoryName(Path.GetFullPath(checkpoint))!;
        string full = Path.GetFullPath(stored, folder), relative = Path.GetRelativePath(folder, full);
        if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || Path.IsPathRooted(relative))
            throw new InvalidDataException("The portable checkpoint report leaves its folder; restore the complete package.");
        return full;
    }

    static IEnumerable<Event> Events(Stream stream, CancellationToken cancel)
    {
        // Read chunks, retaining at most one bounded event. An unterminated tail, even torn UTF-8,
        // has not committed and is never parsed. Every complete event remains in the journal.
        using var line = new MemoryStream(); var buffer = new byte[64 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancel.ThrowIfCancellationRequested();
            for (int at = 0; at < read;)
            {
                int newline = Array.IndexOf(buffer, (byte)'\n', at, read - at);
                int end = newline < 0 ? read : newline, length = end - at;
                if (line.Length + length > 4 * 1024 * 1024) throw new InvalidDataException("A checkpoint event is too large; start a new search.");
                line.Write(buffer, at, length); at = end + (newline < 0 ? 0 : 1);
                if (newline < 0) continue;
                var entry = JsonSerializer.Deserialize<Event>(line.GetBuffer().AsSpan(0, checked((int)line.Length)), Json)
                    ?? throw new InvalidDataException("The directed checkpoint is empty; use a valid checkpoint.");
                line.SetLength(0); yield return entry;
            }
        }
    }

    static string Hash(Stream stream, CancellationToken cancel)
    {
        stream.Position = 0; using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024]; int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0) { cancel.ThrowIfCancellationRequested(); hash.AppendData(buffer, 0, read); }
        stream.Position = 0; return Convert.ToHexString(hash.GetHashAndReset());
    }

    static IEnumerable<OcclDirectedPairResult> ReadPairs(string path, string sha256, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (Hash(stream, cancel) != sha256)
            throw new InvalidDataException("The checkpoint changed after validation; restore the verified checkpoint.");
        // The same read-only handle excludes writers throughout replay; the validated bytes stay fixed.
        foreach (var entry in Events(stream, cancel))
            if (entry.Kind == "pair") yield return entry.Value.Deserialize<OcclDirectedPairResult>(Json)!;
    }

    internal static Saved Read(string path, OcclDirectedBinding expected, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        bool bound = false; long pairCount = 0; string? stoppedBy = null;
        var inventory = new OcclDirectedInventory.Builder();
        IEnumerator<OcclDirectedWork>? work = null;
        var assets = new Dictionary<string, OcclModelSources.Identity>(StringComparer.OrdinalIgnoreCase);
        var candidates = new HashSet<string>(StringComparer.Ordinal);
        var measurements = new Dictionary<string, OcclDirectedMeasurement>(StringComparer.Ordinal);
        try
        {
          foreach (var entry in Events(stream, cancel))
          {
            if (!bound)
            {
                // a first line that is not the identity is damage; only an identity that differs is other inputs
                if (entry.Kind != "binding")
                    throw new InvalidDataException("The checkpoint does not begin with its identity; start a new search.");
                if (entry.Value.Deserialize<OcclDirectedBinding>(Json) != expected) throw OcclContinuationRefused.Refusal();
                bound = true; continue;
            }
            if (inventory.Take(entry.Kind, entry.Value, Json)) continue;
            switch (entry.Kind)
            {
                case "asset":
                    var asset = entry.Value.Deserialize<OcclModelSources.Identity>(Json)
                        ?? throw new InvalidDataException("The checkpoint asset is incomplete; start a new search.");
                    if (assets.TryGetValue(asset.Mesh, out var old) && old != asset)
                        throw new InvalidDataException("The checkpoint mixes different model bytes; start a new search.");
                    assets[asset.Mesh] = asset; break;
                case "pair":
                    var pair = entry.Value.Deserialize<OcclDirectedPairResult>(Json)
                        ?? throw new InvalidDataException("The checkpoint pair is incomplete; start a new search.");
                    if (inventory.Complete is null)
                        throw new InvalidDataException("The checkpoint pair has no complete worklist; start a new search.");
                    work ??= OcclDirectedOrder.Enumerate(inventory.Complete.Planes).GetEnumerator();
                    if (pair.Ordinal != pairCount || !work.MoveNext() || pair.Id != work.Current.Id
                        || pair.Plane != work.Current.Plane.Key.ToString() || pair.Content != work.Current.Content.ToString())
                        throw new InvalidDataException("The checkpoint pair order is incomplete or repeated; start a new search.");
                    if (!OcclDirectedProgress.KnownStatus(pair.Status) || pair.Views is null || pair.Views.Count > OcclDirectedViews.MaximumProposals)
                        throw new InvalidDataException("The checkpoint has an invalid directed view list; start a new search.");
                    var viewIds = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var view in pair.Views)
                    {
                        string prefix = expected.CameraPolicy + "/" + pair.Id + "/";
                        if (view.Id is null || !view.Id.StartsWith(prefix, StringComparison.Ordinal) || !viewIds.Add(view.Id))
                            throw new InvalidDataException("The checkpoint repeats a directed view; start a new search.");
                        if (view.Disposition == "Candidate") candidates.Add(view.Id);
                    }
                    pairCount++; break;
                case "view":
                    var measured = entry.Value.Deserialize<OcclDirectedMeasurement>(Json)
                        ?? throw new InvalidDataException("The checkpoint measurement is incomplete; start a new search.");
                    if (!candidates.Contains(measured.ViewId)
                        || measured.ReportSha256 is not { Length: 64 } || !measured.ReportSha256.All(Uri.IsHexDigit)
                        || !measurements.TryAdd(measured.ViewId, measured with { ReportPath = ReportPath(path, measured.ReportPath) }))
                        throw new InvalidDataException("The checkpoint measurement has no unique completed candidate or report identity; start a new search.");
                    break;
                case "stopped":
                    if (stoppedBy is not null || entry.Value.ValueKind != JsonValueKind.String)
                        throw new InvalidDataException("The checkpoint records its stop twice or without words; start a new search.");
                    stoppedBy = entry.Value.GetString(); break;
                case "invalidated": throw new InvalidDataException("The checkpoint was invalidated by changed inputs; start a new search.");
                default: throw new InvalidDataException("The checkpoint has an unknown event; use a compatible checkpoint.");
            }
          }
        }
        finally { work?.Dispose(); }
        if (!bound) throw new InvalidDataException("The checkpoint has no complete identity; start a new search.");
        return new(inventory.Complete, assets.Values.ToArray(), pairCount, measurements, System.IO.Path.GetFullPath(path), Hash(stream, cancel), stoppedBy);
    }
}
