using HousecarlCore;
using SkyWright.Engine;

/// <summary>Shared bounds/floor input identity, including absent and unread assets. Geometry eviction does not
/// discard these small receipts. The resolver owns precedence and refresh; this owner never walks providers.</summary>
sealed class OcclModelSources
{
    internal sealed record Identity(string Mesh, PlacementSource? Source, string? Sha256, bool ReadIncomplete, bool Ambiguous);
    readonly AssetInputSnapshot snapshot;
    internal OcclModelSources(AssetResolver assets)
        => snapshot = new(assets) { FirstRead = i => FirstRead?.Invoke(From(i)) };
    internal IReadOnlyCollection<Identity> Identities => snapshot.Identities.Select(From).ToArray();
    internal long ByteReads => snapshot.ByteReads;
    internal Action<Identity>? FirstRead { get; init; }
    static Identity From(AssetInputSnapshot.Identity i) => new(i.RelativePath, i.Source, i.Sha256, i.ReadIncomplete, i.Ambiguous);

    internal static string PathOf(string mesh)
    {
        string path = AssetResolver.ValidateRelPath(mesh);
        return (path.StartsWith("meshes\\", StringComparison.OrdinalIgnoreCase) ? path : "meshes\\" + path).ToLowerInvariant();
    }

    internal (Identity Identity, byte[]? Bytes) Read(string mesh)
    {
        var current = snapshot.Read(PathOf(mesh));
        return (From(current.Identity), current.Bytes);
    }

    internal void Restore(IEnumerable<Identity> saved, CancellationToken cancel = default)
    {
        snapshot.Restore(saved.Select(expected =>
        {
            if (PathOf(expected.Mesh) != expected.Mesh)
                throw new IOException("The saved model path is not canonical; start a new search.");
            return new AssetInputSnapshot.Identity(expected.Mesh, expected.Source, expected.Sha256, expected.ReadIncomplete, expected.Ambiguous);
        }), cancel);
    }

    internal void ConfirmUnchanged(CancellationToken cancel = default)
        => snapshot.ConfirmUnchanged(cancel);
}
