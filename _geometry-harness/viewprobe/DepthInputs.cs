using System.Security.Cryptography;
using SkyWright.Core;
using SkyWright.Engine;

namespace ViewProbe;

/// <summary>Retained with the cell's decoded pixels. A later shot cannot silently bless cached pixels with a
/// new file's hash. Model bounds already carry their consumed hash and renderer agreement is checked separately.</summary>
sealed class DepthInputs(AssetResolver assets)
{
    readonly AssetInputSnapshot snapshot = new(assets);
    readonly Dictionary<string, (string? Path, string? Sha256)> decodedTextures = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string?> decodedModels = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> shotTextures = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> issues = new(StringComparer.Ordinal);
    readonly HashSet<string> modelIssues = new(StringComparer.Ordinal);
    bool verified;
    internal bool Complete => verified && issues.Count == 0 && modelIssues.Count == 0 && snapshot.Identities.All(i => i.Complete);
    internal void BeginShot() { verified = false; shotTextures.Clear(); issues.Clear(); }
    static string? Hash(string? path)
    {
        if (path is null) return null;
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    internal void Model(string path, string? decodedHash)
    {
        verified = false;
        path = AssetInputSnapshot.PathOf(path);
        if (decodedModels.TryGetValue(path, out var old))
        {
            if (!string.Equals(old, decodedHash, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"The decoded model {path} changed between references or shots; rebuild the scene with stable assets.");
            return;
        }
        if (string.IsNullOrEmpty(decodedHash))
        { snapshot.Read(path); modelIssues.Add("a scene model has no consumed-byte identity"); }
        // Validate consumed hashes together before publishing the shot. Per-model validation would parse a
        // whole BSA table for each decoded model, even though all of them belong to one scene read.
        decodedModels[path] = decodedHash;
    }

    internal void Texture(string path, string? decodedPath)
    {
        verified = false;
        path = AssetInputSnapshot.PathOf(path);
        if (!path.StartsWith("textures\\", StringComparison.Ordinal)) path = "textures\\" + path;
        if (shotTextures.Contains(path))
        {
            if (!string.Equals(decodedTextures[path].Path, decodedPath, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"The alpha texture {path} resolved to different paths in one shot; rebuild the scene with stable assets.");
            return;
        }
        string? hash = Hash(decodedPath);
        if (decodedTextures.TryGetValue(path, out var old) && (old.Sha256 != hash
            || !string.Equals(old.Path, decodedPath, StringComparison.OrdinalIgnoreCase)))
            throw new IOException($"The cached alpha texture {path} changed; rebuild the scene with stable assets.");
        snapshot.MatchDecoded(path, hash);
        decodedTextures[path] = (decodedPath, hash);
        shotTextures.Add(path);
    }

    internal void Unmodelled(string reason) { verified = false; issues.Add(reason); }

    internal void ConfirmUnchanged()
    {
        snapshot.MatchDecodedBatch(decodedModels.Where(m => !string.IsNullOrEmpty(m.Value)));
        snapshot.ConfirmUnchanged();
        foreach (var texture in decodedTextures)
            if (Hash(texture.Value.Path) != texture.Value.Sha256)
                throw new IOException($"The decoded alpha texture {texture.Key} changed during rendering; rerun with stable assets.");
        verified = true;
    }

    internal object Report() => new
    {
        schema = "occlusion-depth-inputs/1", verified, complete = Complete,
        assets = snapshot.Identities.OrderBy(i => i.RelativePath, StringComparer.Ordinal).ToArray(),
        issues = issues.Concat(modelIssues).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
        scope = "rendered source model bytes and static alpha-tested diffuse bytes/providers; plugin and renderer identities are in the parent report"
    };
}
