using System.Text.Json;
using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;

/// <summary>Small, explicit record-chain evidence for attribution review; no geometry or scene survey.</summary>
static class OcclAudit
{
    internal const int Limit = 256;
    internal sealed record Version(int Plugin, string Name, string Mod, bool Deleted, bool InitiallyDisabled,
        FormKey? EnableParent, bool Opposite, PlacedRef? Placement, string[] Masters)
    {
        internal object Document => new
        {
            plugin = Plugin, name = Name, mod = Mod, deleted = Deleted, initiallyDisabled = InitiallyDisabled,
            enableParent = EnableParent?.ToString(), opposite = Opposite, hasPlacement = Placement is not null,
            position = Placement?.Position, rotation = Placement?.Rotation, scale = Placement?.Scale,
            baseForm = Placement?.Base?.ToString(), primitive = Placement?.Primitive, masters = Masters
        };
        internal OcclusionVersion AsOcclusion() => Placement is { } placed ? OcclMods.Version(Plugin, Mod, placed)
            : new(Plugin, Mod, Deleted, InitiallyDisabled, EnableParent, Opposite, default, default, 1f, null, null, FactsComplete: Deleted);
    }
    internal sealed record Facts(HashSet<FormKey> Requested, Dictionary<FormKey, List<Version>> Versions, int Passes);

    public static int Write(ResolvedConfiguration configuration, string modsDir, string requestPath, string outputPath)
    {
        if (File.Exists(outputPath))
            throw new IOException("The record audit output already exists; choose a new output path.");
        var seeds = File.ReadAllLines(requestPath).Select(s => s.Trim()).Where(s => s.Length != 0)
            .Select(s => FormKey.TryFactory(s, out var key) && key != FormKey.Null ? key
                : throw new InvalidDataException($"The audit key {s} is invalid; supply plugin-qualified FormKeys, one per line."))
            .ToHashSet();
        var facts = Read(configuration, modsDir, seeds);
        ConfirmUnchanged(configuration);
        var document = new
        {
            schema = "occlprobe/record-audit/1", configuration = configuration.Identity("explicit record and enable-parent chains", "load-time"),
            seeds = seeds.Select(k => k.ToString()).OrderBy(k => k, StringComparer.Ordinal).ToArray(), passes = facts.Passes,
            records = facts.Requested.OrderBy(k => k.ToString(), StringComparer.Ordinal).Select(key => new
            {
                key = key.ToString(), requested = seeds.Contains(key),
                status = facts.Versions.ContainsKey(key) ? "read" : "unresolved",
                versions = facts.Versions.GetValueOrDefault(key)?.Select(v => v.Document).ToArray() ?? Array.Empty<object>()
            }).ToArray(),
            scope = "record facts only; no geometry, hiding, reachability or loadable counterfactual is established"
        };
        WriteDocument(outputPath, document);
        Console.WriteLine($"occlprobe: audited {seeds.Count} keys and {facts.Requested.Count - seeds.Count} enable-parent keys in {facts.Passes} pass(es); wrote {outputPath}");
        return 0;
    }

    // One bounded reader for record evidence and exact-view replay. All versions' parents are followed, including
    // parents in other worldspaces and interiors; missing keys remain explicit. No placement origin is fabricated.
    internal static Facts Read(ResolvedConfiguration configuration, string modsDir, HashSet<FormKey> seeds)
    {
        if (seeds.Count == 0 || seeds.Count > Limit)
            throw new InvalidDataException($"The record audit needs between one and {Limit} keys; narrow the request.");
        var requested = new HashSet<FormKey>(seeds);
        var completed = new HashSet<FormKey>();
        var versions = new Dictionary<FormKey, List<Version>>();
        var paths = configuration.OrderedPaths;
        int passes = 0;
        while (requested.Except(completed).ToHashSet() is { Count: > 0 } pending)
        {
            passes++;
            for (int plugin = 0; plugin < paths.Count; plugin++)
            {
                var name = Path.GetFileName(paths[plugin]);
                var owner = OcclMods.Of(name, paths[plugin], modsDir, false, "base game");
                using var mod = SkyrimMod.CreateFromBinaryOverlay(paths[plugin], SkyrimRelease.SkyrimSE);
                foreach (var record in mod.EnumerateMajorRecords<IPlacedGetter>())
                {
                    if (!pending.Contains(record.FormKey)) continue;
                    // PlacementExtract owns field interpretation; no audit-specific placement or enable rule.
                    var placement = PlacementExtract.RefOf(record);
                    FormKey? parent = record.EnableParent?.Reference.FormKey;
                    if (parent is { IsNull: false } key) requested.Add(key);
                    if (requested.Count > Limit)
                        throw new InvalidDataException($"The audit enable-parent closure exceeds {Limit} records; split the request before continuing.");
                    if (!versions.TryGetValue(record.FormKey, out var chain)) versions[record.FormKey] = chain = new();
                    chain.Add(new(plugin, name, owner, record.IsDeleted,
                        (record.MajorRecordFlagsRaw & (int)SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled) != 0,
                        parent is { IsNull: false } p ? p : null,
                        record.EnableParent?.Flags.HasFlag(EnableParent.Flag.SetEnableStateToOppositeOfParent) ?? false,
                        placement, mod.ModHeader.MasterReferences.Select(m => m.Master.FileName.String).ToArray()));
                }
            }
            completed.UnionWith(pending);
        }
        return new(requested, versions, passes);
    }

    internal static void ConfirmUnchanged(ResolvedConfiguration configuration)
    {
        // Existing identity owner supplies plugin content hashes and provider facts for the exact order read.
        foreach (var plugin in configuration.Plugins)
            if (!string.Equals(ConfigurationIdentity.Sha256File(plugin.Path), plugin.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"The plugin {plugin.Name} changed during the audit; rerun against a stable load order.");
    }

    internal static void WriteDocument(string outputPath, object document, JsonSerializerOptions? options = null)
    {
        string partial = outputPath + ".writing-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, document, options ?? new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(true);
            }
            File.Move(partial, outputPath);
        }
        finally { if (File.Exists(partial)) File.Delete(partial); }
    }
}
