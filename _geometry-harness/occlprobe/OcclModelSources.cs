using System.Security.Cryptography;
using HousecarlCore;

/// <summary>Shared bounds/floor input identity, including absent and unread assets. Geometry eviction does not
/// discard these small receipts. The resolver owns precedence and refresh; this owner never walks providers.</summary>
sealed class OcclModelSources(AssetResolver assets)
{
    internal sealed record Identity(string Mesh, PlacementSource? Source, string? Sha256, bool ReadIncomplete, bool Ambiguous);
    readonly Dictionary<string, Identity> _identities = new(StringComparer.OrdinalIgnoreCase);
    internal IReadOnlyCollection<Identity> Identities => _identities.Values;
    internal long ByteReads { get; private set; }
    internal Action<Identity>? FirstRead { get; init; }

    internal static string PathOf(string mesh)
    {
        string path = AssetResolver.ValidateRelPath(mesh);
        return (path.StartsWith("meshes\\", StringComparison.OrdinalIgnoreCase) ? path : "meshes\\" + path).ToLowerInvariant();
    }

    (Identity Identity, byte[]? Bytes) Current(string mesh)
    {
        var resolution = assets.ResolveForPlacement(mesh);
        var source = resolution.Sources.FirstOrDefault();
        var bytes = source is null ? null : AssetResolver.ReadPlacementSource(source).Bytes;
        if (source is not null) ByteReads++;
        return (new(mesh, source, bytes is null ? null : Convert.ToHexString(SHA256.HashData(bytes)),
            resolution.ReadIncomplete, resolution.Ambiguous), bytes);
    }

    internal (Identity Identity, byte[]? Bytes) Read(string mesh)
    {
        mesh = PathOf(mesh);
        var current = Current(mesh);
        if (_identities.TryGetValue(mesh, out var earlier) && earlier != current.Identity)
            throw new IOException($"The model {mesh} changed during the read; retry with stable assets.");
        if (!_identities.ContainsKey(mesh)) FirstRead?.Invoke(current.Identity);
        _identities[mesh] = current.Identity;
        return current;
    }

    internal void Restore(IEnumerable<Identity> saved, CancellationToken cancel = default)
    {
        assets.RefreshIfStale();
        foreach (var expected in saved)
        {
            cancel.ThrowIfCancellationRequested();
            if (PathOf(expected.Mesh) != expected.Mesh || Current(expected.Mesh).Identity != expected)
                throw new IOException($"The saved model {expected.Mesh} or its provider changed; start a new search.");
            if (_identities.TryGetValue(expected.Mesh, out var old) && old != expected)
                throw new IOException("The saved model identities conflict; start a new search.");
            if (!_identities.ContainsKey(expected.Mesh)) FirstRead?.Invoke(expected);
            _identities[expected.Mesh] = expected;
        }
    }

    internal void ConfirmUnchanged(CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        assets.RefreshIfStale();
        foreach (var expected in _identities.Values)
        {
            cancel.ThrowIfCancellationRequested();
            if (Current(expected.Mesh).Identity != expected)
                throw new IOException($"The model {expected.Mesh} or its winning provider changed; retry with stable assets.");
        }
    }
}
