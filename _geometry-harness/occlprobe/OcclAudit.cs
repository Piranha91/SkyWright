using System.Text.Json;
using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;

/// <summary>Small, explicit record-chain evidence for attribution review; no geometry or scene survey.</summary>
static class OcclAudit
{
    public static int Write(ResolvedConfiguration configuration, string modsDir, string requestPath, string outputPath)
    {
        const int limit = 256;
        if (File.Exists(outputPath))
            throw new IOException("The record audit output already exists; choose a new output path.");
        var seeds = File.ReadAllLines(requestPath).Select(s => s.Trim()).Where(s => s.Length != 0)
            .Select(s => FormKey.TryFactory(s, out var key) && key != FormKey.Null ? key
                : throw new InvalidDataException($"The audit key {s} is invalid; supply plugin-qualified FormKeys, one per line."))
            .ToHashSet();
        if (seeds.Count == 0 || seeds.Count > limit)
            throw new InvalidDataException($"The record audit needs between one and {limit} keys; narrow the request.");
        var requested = new HashSet<FormKey>(seeds);
        var completed = new HashSet<FormKey>();
        var versions = new Dictionary<FormKey, List<object>>();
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
                    if (requested.Count > limit)
                        throw new InvalidDataException($"The audit enable-parent closure exceeds {limit} records; split the request before continuing.");
                    if (!versions.TryGetValue(record.FormKey, out var chain)) versions[record.FormKey] = chain = new();
                    chain.Add(new
                    {
                        plugin, name, mod = owner, deleted = record.IsDeleted,
                        initiallyDisabled = (record.MajorRecordFlagsRaw & (int)SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled) != 0,
                        enableParent = parent is { IsNull: false } p ? p.ToString() : null,
                        opposite = record.EnableParent?.Flags.HasFlag(EnableParent.Flag.SetEnableStateToOppositeOfParent) ?? false,
                        hasPlacement = placement is not null,
                        position = placement?.Position, rotation = placement?.Rotation, scale = placement?.Scale,
                        baseForm = placement?.Base?.ToString(), primitive = placement?.Primitive,
                        masters = mod.ModHeader.MasterReferences.Select(m => m.Master.FileName.String).ToArray()
                    });
                }
            }
            completed.UnionWith(pending);
        }
        // Existing identity owner supplies plugin content hashes and provider facts for the exact order read.
        foreach (var plugin in configuration.Plugins)
            if (!string.Equals(ConfigurationIdentity.Sha256File(plugin.Path), plugin.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"The plugin {plugin.Name} changed during the audit; rerun against a stable load order.");
        var document = new
        {
            schema = "occlprobe/record-audit/1", configuration = configuration.Identity("explicit record and enable-parent chains", "load-time"),
            seeds = seeds.Select(k => k.ToString()).OrderBy(k => k, StringComparer.Ordinal).ToArray(), passes,
            records = requested.OrderBy(k => k.ToString(), StringComparer.Ordinal).Select(key => new
            {
                key = key.ToString(), requested = seeds.Contains(key),
                status = versions.ContainsKey(key) ? "read" : "unresolved",
                versions = versions.GetValueOrDefault(key) ?? new List<object>()
            }).ToArray(),
            scope = "record facts only; no geometry, hiding, reachability or loadable counterfactual is established"
        };
        string partial = outputPath + ".writing-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, document, new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(true);
            }
            File.Move(partial, outputPath);
        }
        finally { if (File.Exists(partial)) File.Delete(partial); }
        Console.WriteLine($"occlprobe: audited {seeds.Count} keys and {requested.Count - seeds.Count} enable-parent keys in {passes} pass(es); wrote {outputPath}");
        return 0;
    }
}
