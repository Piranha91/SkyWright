using System.Security.Cryptography;
using SkyWright.Core;

namespace SkyWright.Engine;

/// <summary>Content and winning-provider receipts for only the assets actually consumed. Includes missing/unread
/// inputs. The resolver remains the precedence owner; geometry/texture eviction never discards these receipts.</summary>
public sealed class AssetInputSnapshot(AssetResolver assets)
{
    public sealed record Identity(string RelativePath, PlacementSource? Source, string? Sha256, bool ReadIncomplete, bool Ambiguous)
    {
        // The resolver returns providers in winning order. Ambiguous means multiple providers,
        // not unknown precedence; ordinary overrides still have one exact consumed winner.
        public bool Complete => Source is not null && Sha256 is not null && !ReadIncomplete;
    }
    readonly Dictionary<string, Identity> identities = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyCollection<Identity> Identities => identities.Values;
    public long ByteReads { get; private set; }
    public long BatchArchiveTablesRead { get; private set; }
    public Action<Identity>? FirstRead { get; init; }
    public static string PathOf(string path) => AssetResolver.ValidateRelPath(path).ToLowerInvariant();

    (Identity Identity, byte[]? Bytes) Current(string path, ArchiveReadScope? pass = null)
    {
        var resolution = assets.ResolveForPlacement(path);
        var source = resolution.Sources.FirstOrDefault();
        var bytes = source is null ? null : (pass is null ? AssetResolver.ReadPlacementSource(source) : pass.ReadPlacementSource(source)).Bytes;
        if (source is not null) ByteReads++;
        return (new(path, source, bytes is null ? null : Convert.ToHexString(SHA256.HashData(bytes)),
            resolution.ReadIncomplete, resolution.Ambiguous), bytes);
    }

    public (Identity Identity, byte[]? Bytes) Read(string relativePath) => Read(relativePath, null);

    (Identity Identity, byte[]? Bytes) Read(string relativePath, ArchiveReadScope? pass)
    {
        string path = PathOf(relativePath); var current = Current(path, pass);
        if (identities.TryGetValue(path, out var earlier) && earlier != current.Identity)
            throw new IOException($"The asset {path} changed during the read; retry with stable assets.");
        if (!identities.ContainsKey(path)) FirstRead?.Invoke(current.Identity);
        identities[path] = current.Identity;
        return current;
    }

    /// <summary>Bind bytes a separate decoder actually consumed to this resolver's winning source.</summary>
    public Identity MatchDecoded(string relativePath, string? decodedSha256)
        => MatchDecoded(relativePath, decodedSha256, null);

    Identity MatchDecoded(string relativePath, string? decodedSha256, ArchiveReadScope? pass)
    {
        var input = Read(relativePath, pass).Identity;
        if (!string.Equals(input.Sha256, decodedSha256, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"The decoded asset {input.RelativePath} differs from its current winning bytes; rebuild the scene with stable assets.");
        return input;
    }

    /// <summary>Validate a decoder's consumed hashes together, without reparsing an archive table for every model.
    /// The scope is fresh on every call; no offsets or byte receipts substitute for a later verification pass.</summary>
    public void MatchDecodedBatch(IEnumerable<KeyValuePair<string, string?>> decoded, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested(); assets.RefreshIfStale();
        using var pass = new ArchiveReadScope();
        try
        {
            foreach (var item in decoded)
            {
                cancel.ThrowIfCancellationRequested();
                MatchDecoded(item.Key, item.Value, pass);
            }
        }
        finally { BatchArchiveTablesRead += pass.TablesRead; }
    }

    const string ChangedMark = "SkyWright.Engine.saved-asset-changed";
    static IOException Differs(Identity expected)
        => new($"The saved asset {expected.RelativePath} or its provider changed; start a new measurement.");
    // every provider was read, and the winning one (when there is one) gave its bytes
    static bool Whole(Identity identity) => !identity.ReadIncomplete && (identity.Source is null || identity.Sha256 is not null);

    /// <summary>Whether <paramref name="error"/> is <see cref="Restore"/> refusing a saved asset that provably differs
    /// today: the asset was read whole when it was saved and is read whole now, and the two readings are not the same
    /// (other bytes, another winning provider, there now and not then, or gone). False for a saved or current reading
    /// that could not be made whole, which proves nothing about a change. The message is not read.</summary>
    public static bool SavedAssetChanged(Exception error) => error is IOException && error.Data.Contains(ChangedMark);

    /// <summary>Takes saved identities as this snapshot's own once each is what the resolver gives today; an
    /// <see cref="IOException"/> otherwise (see <see cref="SavedAssetChanged"/> for the one that is a proven change).</summary>
    public void Restore(IEnumerable<Identity> saved, CancellationToken cancel = default)
    {
        assets.RefreshIfStale();
        using var pass = new ArchiveReadScope();
        try
        {
            foreach (var expected in saved)
            {
                cancel.ThrowIfCancellationRequested();
                if (PathOf(expected.RelativePath) != expected.RelativePath) throw Differs(expected);
                var now = Current(expected.RelativePath, pass).Identity;
                if (now != expected)
                {
                    var differs = Differs(expected);
                    // proven only when both readings are whole: one that could not be read says nothing of a change
                    if (Whole(expected) && Whole(now)) differs.Data[ChangedMark] = true;
                    throw differs;
                }
                if (identities.TryGetValue(expected.RelativePath, out var old) && old != expected)
                    throw new IOException("The saved asset identities conflict; start a new measurement.");
                if (!identities.ContainsKey(expected.RelativePath)) FirstRead?.Invoke(expected);
                identities[expected.RelativePath] = expected;
            }
        }
        finally { BatchArchiveTablesRead += pass.TablesRead; }
    }

    public void ConfirmUnchanged(CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested(); assets.RefreshIfStale();
        using var pass = new ArchiveReadScope();
        try
        {
            foreach (var expected in identities.Values)
            {
                cancel.ThrowIfCancellationRequested();
                if (Current(expected.RelativePath, pass).Identity != expected)
                    throw new IOException($"The asset {expected.RelativePath} or its winning provider changed; retry with stable assets.");
            }
        }
        finally { BatchArchiveTablesRead += pass.TablesRead; }
    }
}
