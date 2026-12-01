using System.Security.Cryptography;
using HarnessShared;
using SkyWright.Core;

namespace PageText;

/// <summary>The old probe's factual MO2 resolution, retained without its mention recognizers.
/// Composition, folder redirection and metadata are still read by their existing owners.</summary>
public static class ProfileFacts
{
    public sealed record Mod(int? nexusId, string folder, string? version, IReadOnlyList<int> installedFileIds,
        IReadOnlyList<string> activePlugins, bool metadataKnown);
    public sealed record Plugin(string name, string? path, string? sha256);
    public sealed record Input(string path, string? sha256);
    public sealed record DirectoryInput(string path, IReadOnlyList<string> files);
    public sealed record DirectoryFilter(IReadOnlyList<string> names, IReadOnlyList<string> extensions);
    static readonly DirectoryFilter Filter = new(["meta.ini"], [".esp", ".esm", ".esl"]);
    public sealed record Facts(int schemaVersion, string instance, string profile, bool complete,
        IReadOnlyList<Mod> mods, IReadOnlyList<Plugin> activePlugins, IReadOnlyList<Input> inputs,
        IReadOnlyList<DirectoryInput> directories, DirectoryFilter directoryFilter, IReadOnlyList<string> warnings);

    public static Facts Read(string instance, string profile, string game)
    {
        instance = Path.GetFullPath(instance);
        var inputs = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        void Remember(string path) { path = Path.GetFullPath(path); inputs.TryAdd(path, Hash(path)); }
        Remember(Path.Combine(instance, "ModOrganizer.ini"));
        var folders = HarnessTarget.Folders(instance);
        string profileDir = Path.GetFullPath(Path.Combine(folders.ProfilesDir, profile));
        if (!profileDir.StartsWith(Path.GetFullPath(folders.ProfilesDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("the named profile leaves the instance's profiles folder");
        foreach (string name in new[] { "modlist.txt", "plugins.txt", "loadorder.txt" })
        {
            string file = Path.Combine(profileDir, name);
            if (!File.Exists(file)) throw new InvalidDataException($"the profile has no {name}");
            Remember(file);
        }
        var warnings = new List<string>();
        var comp = Mo2LoadOrder.ReadComposition(profileDir, warnings);
        var directories = comp.EnabledMods.Select(folder => Path.Combine(folders.ModsDir, folder))
            .Concat(new[] { Path.Combine(game, "Data"), folders.OverwriteDir })
            .Select(path => new DirectoryInput(Path.GetFullPath(path), Names(path))).ToArray();
        var filenameMap = SyntheticOrder.BuildFilenameMap(comp, folders.ModsDir, Path.Combine(game, "Data"), folders.OverwriteDir);
        var inactive = comp.InactivePluginNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var loaded = comp.OrderedPluginNames.Where(n => !inactive.Contains(n)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var plugins = new List<Plugin>();
        foreach (string name in comp.OrderedPluginNames.Where(loaded.Contains))
        {
            filenameMap.TryGetValue(name, out var path);
            if (path is null) warnings.Add($"active plugin {name} has no readable file in this profile");
            else Remember(path);
            plugins.Add(new Plugin(name, path, path is null ? null : inputs[Path.GetFullPath(path)]));
        }
        var mods = new List<Mod>();
        foreach (string folder in comp.EnabledMods)
        {
            string root = Path.Combine(folders.ModsDir, folder), metaFile = Path.Combine(root, "meta.ini");
            Remember(metaFile);
            var meta = Mo2ModMeta.Read(metaFile);
            if (meta is null) warnings.Add($"metadata for enabled mod {folder} is unavailable");
            var active = directories.First(d => d.path.Equals(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase))
                .files.Where(loaded.Contains).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
            mods.Add(new Mod(meta?.ModId is > 0 ? meta.ModId : null, folder, meta?.Version,
                meta?.InstalledFileIds ?? [], active, meta is not null));
        }
        // A changed source cannot be labelled a resolved profile snapshot.
        foreach (var (path, hash) in inputs)
            if (Hash(path) != hash) throw new IOException($"profile input {Path.GetFileName(path)} changed while it was being read");
        foreach (var directory in directories)
            if (!Names(directory.path).SequenceEqual(directory.files, StringComparer.Ordinal))
                throw new IOException("the profile's plugin files changed while they were being listed");
        return new Facts(1, instance, profile, warnings.Count == 0, mods, plugins,
            inputs.Select(kv => new Input(kv.Key, kv.Value)).ToArray(), directories, Filter, warnings);
    }

    static string? Hash(string path) => File.Exists(path)
        ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant() : null;

    static string[] Names(string path) => !Directory.Exists(path) ? [] : Directory.EnumerateFiles(path)
        .Where(p => Filter.names.Contains(Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
            || Filter.extensions.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase))
        .Select(p => Path.GetFileName(p)).OrderBy(n => n, StringComparer.Ordinal).ToArray();
}
