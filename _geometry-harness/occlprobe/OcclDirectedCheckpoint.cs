using System.Text;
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
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    readonly FileStream _stream;
    sealed record Event(string Kind, JsonElement Value);
    internal sealed record Saved(IReadOnlyList<OcclModelSources.Identity> Assets, IReadOnlyList<OcclDirectedPairResult> Pairs,
        IReadOnlyDictionary<string, OcclDirectedMeasurement> Measurements);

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
    internal void Pair(OcclDirectedPairResult pair) => Append("pair", pair);
    internal void Measurement(OcclDirectedMeasurement view) => Append("view", view);
    internal void Invalidate(string reason) => Append("invalidated", reason);
    public void Dispose() => _stream.Dispose();

    internal static Saved Read(string path, OcclDirectedBinding expected)
    {
        // Read complete newline-terminated events only. A syntactically complete but unflushed final JSON
        // value has not committed and cannot turn an interrupted pair into completed work.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var line = new MemoryStream(); bool bound = false;
        var utf8 = new UTF8Encoding(false, true);
        var assets = new Dictionary<string, OcclModelSources.Identity>(StringComparer.OrdinalIgnoreCase);
        var pairs = new List<OcclDirectedPairResult>(); var ids = new HashSet<string>(StringComparer.Ordinal);
        var candidates = new HashSet<string>(StringComparer.Ordinal);
        var measurements = new Dictionary<string, OcclDirectedMeasurement>(StringComparer.Ordinal);
        void EventLine()
        {
            var entry = JsonSerializer.Deserialize<Event>(utf8.GetString(line.GetBuffer(), 0, checked((int)line.Length)), Json)
                ?? throw new InvalidDataException("The directed checkpoint is empty; use a valid checkpoint.");
            line.SetLength(0);
            if (!bound)
            {
                if (entry.Kind != "binding" || entry.Value.Deserialize<OcclDirectedBinding>(Json) != expected)
                    throw new InvalidDataException("The directed checkpoint belongs to different inputs or code; start a new search.");
                bound = true; return;
            }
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
                    if (pair.Ordinal != pairs.Count || !ids.Add(pair.Id))
                        throw new InvalidDataException("The checkpoint pair order is incomplete or repeated; start a new search.");
                    foreach (var view in pair.Views)
                        if (view.Disposition == "Candidate" && !candidates.Add(view.Id))
                            throw new InvalidDataException("The checkpoint repeats a directed view; start a new search.");
                    pairs.Add(pair); break;
                case "view":
                    var measured = entry.Value.Deserialize<OcclDirectedMeasurement>(Json)
                        ?? throw new InvalidDataException("The checkpoint measurement is incomplete; start a new search.");
                    if (!candidates.Contains(measured.ViewId) || !Path.IsPathRooted(measured.ReportPath)
                        || measured.ReportSha256 is not { Length: 64 } || !measured.ReportSha256.All(Uri.IsHexDigit)
                        || !measurements.TryAdd(measured.ViewId, measured))
                        throw new InvalidDataException("The checkpoint measurement has no unique completed candidate or report identity; start a new search.");
                    break;
                case "invalidated": throw new InvalidDataException("The checkpoint was invalidated by changed inputs; start a new search.");
                default: throw new InvalidDataException("The checkpoint has an unknown event; use a compatible checkpoint.");
            }
        }
        int next;
        while ((next = stream.ReadByte()) >= 0)
        {
            if (next == '\n') EventLine();
            else
            {
                if (line.Length >= 4 * 1024 * 1024) throw new InvalidDataException("A checkpoint event is too large; start a new search.");
                line.WriteByte((byte)next);
            }
        }
        if (!bound) throw new InvalidDataException("The checkpoint has no complete identity; start a new search.");
        return new(assets.Values.ToArray(), pairs.AsReadOnly(), measurements);
    }
}
