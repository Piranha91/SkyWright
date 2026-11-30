using System.Numerics;
using HarnessShared;
using SkyWright.Core;
using SkyWright.Engine;

static class OcclAssetsSelfTest
{
    internal static void Run(Action<string, bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(), "occl-assets-" + Guid.NewGuid().ToString("N"));
        string data = Path.Combine(dir, "data"), overwrite = Path.Combine(dir, "overwrite"), mods = Path.Combine(dir, "mods");
        foreach (string folder in new[] { data, overwrite, mods }) Directory.CreateDirectory(folder);
        string Put(string root, string name, byte value)
        {
            string path = Path.Combine(root, "meshes", name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, new[] { value }); return path;
        }
        AssetResolver Resolver() => AssetResolver.Build(overwrite, mods, data, Array.Empty<string>(), Array.Empty<ActiveArchive>());
        bool Changed(Action action) { try { action(); return false; } catch (IOException) { return true; } }
        StationFloorModel Decode(byte[] bytes)
        {
            var soup = new TriangleSoup(new[] { new Vector3(0, 0, bytes[0]), new(1, 0, bytes[0]), new(0, 1, bytes[0]) }, new[] { 0, 1, 2 });
            return new((new Aabb(new(0, 0, bytes[0]), new(1, 1, bytes[0]), false), soup), true, "fixture", null);
        }
        try
        {
            string a = Put(data, "a.nif", 3); Put(data, "b.nif", 5);
            using (var resolver = Resolver())
            {
                var sources = new OcclModelSources(resolver);
                var cache = new StationFloorModels(sources.Inputs, 900, 2, Decode);
                var first = cache.Read("a.nif"); var again = cache.Read("meshes/a.nif");
                check("AS1 floor reuse normalizes the model path without another byte read", ReferenceEquals(first, again)
                    && cache.Decodes == 1 && sources.ByteReads == 1, "one physical projection");
                var alias = sources.Read("MESHES\\A.NIF");
                check("AS13 asset identity follows the resolver's case-insensitive path semantics", alias.Bytes is { Length: 1 }
                    && sources.Identities.Count == 1 && alias.Identity.Mesh == "meshes\\a.nif", "spelling is not a provider change");
                cache.Read("b.nif");
                check("AS2 bounded model storage evicts geometry but retains all source receipts", cache.RetainedModels == 1
                    && cache.RetainedBytes <= 900 && cache.Evictions == 1 && sources.Identities.Count == 2, "no loss of freshness obligations");
                var reread = cache.Read("a.nif");
                check("AS3 evicted physical geometry re-decodes with the same result", reread.Geometry!.Value.Soup.Vertices.SequenceEqual(first.Geometry!.Value.Soup.Vertices)
                    && cache.Decodes == 3 && cache.Evictions == 2, "bounded residency, unchanged physics");
                cache.Read("b.nif"); var stamp = File.GetLastWriteTimeUtc(a); File.WriteAllBytes(a, new byte[] { 7 }); File.SetLastWriteTimeUtc(a, stamp);
                check("AS4 a changed evicted model cannot silently enter the same snapshot", Changed(() => cache.Read("a.nif")), "same length and timestamp, different bytes");
            }
            using (var resolver = Resolver())
            {
                var sources = new OcclModelSources(resolver); sources.Read("a.nif");
                Put(overwrite, "a.nif", 7);
                check("AS5 a newly winning provider invalidates even identical model bytes", Changed(() => sources.ConfirmUnchanged()), "refresh precedes re-resolution");
            }
            using (var resolver = Resolver())
            {
                var sources = new OcclModelSources(resolver); sources.Read("missing.nif"); Put(data, "missing.nif", 1);
                check("AS6 an absent model becoming available invalidates an old refusal", Changed(() => sources.ConfirmUnchanged()), "missing is an identity fact");
            }
            using (var resolver = Resolver())
            {
                var sources = new OcclModelSources(resolver); sources.Read("b.nif");
                var stamp = File.GetLastWriteTimeUtc(Path.Combine(data, "meshes", "b.nif"));
                Put(data, "b.nif", 9); File.SetLastWriteTimeUtc(Path.Combine(data, "meshes", "b.nif"), stamp);
                check("AS7 end verification hashes current bytes even when provider metadata is unchanged", Changed(() => sources.ConfirmUnchanged()), "content hash, not time or size");
            }
            using (var resolver = Resolver())
            {
                var sources = new OcclModelSources(resolver);
                var cache = new StationFloorModels(sources.Inputs, 1, 1, Decode);
                var model = cache.Read("a.nif");
                check("AS8 an oversized memo entry is usable but not retained or truncated", model.Complete && model.Geometry!.Value.Soup.TriangleCount == 1
                    && cache.RetainedModels == 0 && cache.RetainedBytes == 0, "temporary decode is distinct from cache capacity");
                var real = new StationFloorModels(sources.Inputs);
                check("AS9 a corrupt physical model remains unread under the production decoder", !real.Read("a.nif").Complete, "not an empty floor");
                check("AS10 an absent physical model remains unread without a decoder call", !real.Read("absent.nif").Complete
                    && real.Decodes == 1, "no invented geometry");
                int before = real.Decodes; bool stopped = false;
                try { real.Read("b.nif", new CancellationToken(true)); } catch (OperationCanceledException) { stopped = true; }
                check("AS11 cancellation prevents a new physical decode", stopped && real.Decodes == before, "no partial memo publication");
                sources.ConfirmUnchanged();
                check("AS12 unchanged present and missing model identities verify together", sources.Identities.Count == 2, "current source set remains valid");
            }
            // The real scan cycles through more than 512 small projections. A byte budget must
            // retain that working set rather than evict nearly everything on each repeated pass.
            for (int i = 0; i < 520; i++) Put(data, $"cycle/{i}.nif", 3);
            Put(data, "cycle/large.nif", 5);
            using (var resolver = Resolver())
            {
                var sources = new OcclModelSources(resolver);
                var cache = new StationFloorModels(sources.Inputs, 1024 * 1024, StationFloorModels.DefaultMaximumEntries, Decode);
                for (int pass = 0; pass < 2; pass++)
                    for (int i = 0; i < 520; i++) cache.Read($"cycle/{i}.nif");
                bool reference = Environment.GetEnvironmentVariable("WB_STATION_MODELS") == "count";
                check("AS14 a byte-bounded cache retains a repeated working set above 512 small models",
                    cache.Decodes == (reference ? 1040 : 520) && cache.Hits == (reference ? 0 : 520)
                    && cache.RetainedBytes <= 1024 * 1024 && (reference || cache.Evictions == 0),
                    $"{cache.Decodes} decodes, {cache.Hits} hits, {cache.RetainedBytes} charged bytes");
                var mixed = new StationFloorModels(sources.Inputs, 900, int.MaxValue,
                    bytes => bytes[0] == 5 ? new(null, true, new string('x', 1000), null) : Decode(bytes));
                var small = mixed.Read("cycle/0.nif"); var large = mixed.Read("cycle/large.nif");
                var retained = mixed.Read("cycle/0.nif");
                check("AS15 oversized metadata is charged without flushing useful models", large.Complete
                    && ReferenceEquals(small, retained) && mixed.Decodes == 2 && mixed.Oversized == 1
                    && mixed.Evictions == 0 && mixed.RetainedModels == 1 && mixed.RetainedBytes <= 900,
                    "a temporary uncached value does not evict the working set");
                var misses = new StationFloorModels(sources.Inputs, 900, int.MaxValue, Decode);
                for (int i = 0; i < 100; i++) misses.Read($"unread/{i}.nif");
                check("AS16 unread entries also obey the byte budget", misses.Decodes == 0 && misses.RetainedModels == 1
                    && misses.RetainedBytes <= 900 && misses.Evictions == 99, "metadata is never a zero-cost cache entry");
            }

        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
