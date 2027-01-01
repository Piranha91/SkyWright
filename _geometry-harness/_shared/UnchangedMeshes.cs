using Mutagen.Bethesda.Plugins;
using SkyWright.Core;
using SkyWright.Engine;

namespace HarnessShared;

// THE UNCHANGED MESHES: of the meshes the delta's mod folders provide for placed objects, the ones proven the same as the copy
// the game uses without the whole delta (SkyWright.Engine.MeshEquivalence). Measured once, on the order with the delta, by
// overlapprobe --mesh-reach; the plan freezes the list into the population file, so every arm skips the same meshes under S2.
// A mesh is listed only when EVERY copy a delta folder holds is proven the same, so it does not matter which of them wins in an
// arm. No copy below it, a copy that cannot be read, or any doubt about which copy is below it: it is not listed.
public static class UnchangedMeshes
{
    /// <summary><paramref name="Kept"/>: how many meshes stay in the population, by reason.</summary>
    public sealed record Result(IReadOnlyList<string> Proven, int Compared, IReadOnlyDictionary<string, int> Kept, string? Note);

    public static Result Measure(OverlapIndex idx, PopulationScope population, AssetResolver assets)
    {
        var delta = new HashSet<string>(population.Mods, StringComparer.OrdinalIgnoreCase);
        bool Mine(PlacementSource s) => delta.Contains(MeshResponsibility.FolderOf(s));
        var used = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var b in idx.RefBase.Values.Distinct())
        {
            if (idx.BaseMesh.TryGetValue(b, out var m)) used.Add(PopulationScope.NormalMesh(m));
            if (idx.BaseMeshFemale.TryGetValue(b, out var f)) used.Add(PopulationScope.NormalMesh(f));
        }
        used.RemoveWhere(m => !population.ModFiles.Contains(m));
        var proven = new List<string>();
        var kept = new SortedDictionary<string, int>(StringComparer.Ordinal);
        void Keep(string why, int n = 1) => kept[why] = kept.GetValueOrDefault(why) + n;

        // Which copy is below a mesh depends on which archives load without the delta. A delta archive of another mod's archive
        // name hides that one here and not there, so nothing is proven.
        var root = population.ModFiles.Where(f => !f.Contains('\\')).ToList();
        var hidden = root.Where(f => f.EndsWith(".bsa", StringComparison.Ordinal))
            .Where(f => assets.ResolveForPlacement(f).Sources.Any(s => !Mine(s))).Order(StringComparer.Ordinal).ToList();
        string? note = assets.ReadIncomplete ? "a mod folder or an archive could not be read, so no mesh is proven unchanged"
            : hidden.Count > 0 ? $"{string.Join(", ", hidden)} replaces another mod's archive of that name, so no mesh is proven unchanged" : null;
        if (note is not null) { if (used.Count > 0) Keep("which copy is below it is not certain", used.Count); return new(proven, used.Count, kept, note); }
        var plugins = root.Where(f => f.EndsWith(".esp", StringComparison.Ordinal) || f.EndsWith(".esm", StringComparison.Ordinal) || f.EndsWith(".esl", StringComparison.Ordinal))
            .Select(f => Path.GetFileNameWithoutExtension(f)!).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var mesh in used)
        {
            var sources = assets.ResolveForPlacement(mesh).Sources;
            var below = sources.FirstOrDefault(s => !Mine(s));
            var mine = sources.Where(Mine).ToList();
            string? why = below is null ? "no copy below it"
                : LoadsWithTheDelta(below, plugins) ? "the copy below it is in an archive only a selected plugin loads"
                : population.ModFilesByFolder.Any(kv => kv.Value.Contains(mesh) && !mine.Any(s => string.Equals(MeshResponsibility.FolderOf(s), kv.Key, StringComparison.OrdinalIgnoreCase)))
                    ? "a selected folder's copy is in an archive the game does not load" : null;
            if (why is null)
            {
                var (bytes, _) = AssetResolver.ReadPlacementSource(below!);
                foreach (var s in mine)
                {
                    var (own, _) = AssetResolver.ReadPlacementSource(s);
                    why = bytes is null || own is null ? "a copy could not be read" : MeshEquivalence.Difference(own, bytes);
                    if (why is not null) break;
                }
            }
            if (why is null) proven.Add(mesh); else Keep(why);
        }
        return new(proven, used.Count, kept, null);
    }

    // An archive loads with the plugin it is named after ("Mod.bsa", "Mod - Textures.bsa").
    static bool LoadsWithTheDelta(PlacementSource s, IReadOnlySet<string> plugins)
    {
        if (s.Kind != AssetKind.Bsa) return false;
        string name = Path.GetFileNameWithoutExtension(s.ProviderName);
        return plugins.Any(p => name.Equals(p, StringComparison.OrdinalIgnoreCase) || name.StartsWith(p + " - ", StringComparison.OrdinalIgnoreCase));
    }
}
