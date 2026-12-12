using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using HarnessShared;
using SkyWright.Core;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;

/// <summary>Replay explicit pair/eye requests against the attribution owner, without a station or world survey.</summary>
static class OcclViewAudit
{
    internal sealed record View(string Id, FormKey Plane, FormKey Content, Vector3 Eye);
    internal static IReadOnlyList<View> ReadRequest(byte[] bytes)
    {
        using var json = JsonDocument.Parse(bytes);
        var root = json.RootElement;
        CheckFields(root, "schema", "views");
        if (root.GetProperty("schema").GetString() != "occlprobe/view-audit-request/1")
            throw new InvalidDataException("The view audit schema is not supported; use occlprobe/view-audit-request/1.");
        var views = root.GetProperty("views");
        if (views.ValueKind != JsonValueKind.Array || views.GetArrayLength() is < 1 or > 128)
            throw new InvalidDataException("The view audit needs one to 128 explicit views; split the request.");
        var result = new List<View>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in views.EnumerateArray())
        {
            CheckFields(item, "id", "plane", "content", "eye");
            var id = item.GetProperty("id").GetString();
            if (string.IsNullOrWhiteSpace(id) || !ids.Add(id))
                throw new InvalidDataException("A view audit id is empty or repeated; give each view a distinct id.");
            FormKey Key(string field) => FormKey.TryFactory(item.GetProperty(field).GetString(), out var key) && !key.IsNull ? key
                : throw new InvalidDataException($"The view audit {field} is invalid; use a plugin-qualified FormKey.");
            var eye = item.GetProperty("eye");
            if (eye.ValueKind != JsonValueKind.Array || eye.GetArrayLength() != 3)
                throw new InvalidDataException("A view audit eye needs three finite coordinates; correct the request.");
            var xyz = eye.EnumerateArray().Select(e => e.TryGetSingle(out float f) && float.IsFinite(f) ? f
                : throw new InvalidDataException("A view audit eye is not finite; correct its coordinates.")).ToArray();
            result.Add(new(id, Key("plane"), Key("content"), new(xyz[0], xyz[1], xyz[2])));
        }
        return result.AsReadOnly();
    }

    internal static void CheckFields(JsonElement item, params string[] names)
    {
        if (item.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("An occlusion request entry is not an object; correct the request.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in item.EnumerateObject())
            if (!names.Contains(property.Name, StringComparer.Ordinal) || !seen.Add(property.Name))
                throw new InvalidDataException("An occlusion request has an unknown or repeated field; correct the request.");
        if (seen.Count != names.Length)
            throw new InvalidDataException("An occlusion request is missing a required field; correct the request.");
    }

    internal static int Write(ResolvedConfiguration configuration, string modsDir, AssetResolver assets,
        string requestPath, byte[] ruleBytes, string outputPath)
    {
        if (File.Exists(outputPath)) throw new IOException("The view audit output already exists; choose a new path.");
        var requestBytes = File.ReadAllBytes(requestPath);
        var views = ReadRequest(requestBytes);
        var rule = OcclusionRule.Load(ruleBytes).Rule;
        var seeds = views.SelectMany(v => new[] { v.Plane, v.Content }).ToHashSet();
        var facts = OcclAudit.Read(configuration, modsDir, seeds);
        var chains = new OcclusionChains();
        var names = configuration.OrderedPaths.Select(Path.GetFileName).ToArray();
        var modOf = names.Select((n, p) => (Name: n!, Mod: OcclMods.Of(n!, configuration.OrderedPaths[p], modsDir, false, "base game")))
            .ToDictionary(x => x.Name, x => x.Mod, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, versions) in facts.Versions)
            foreach (var version in versions)
            {
                chains.Add(key, version.AsOcclusion());
                chains.SetMasterMods(version.Plugin, version.Masters.Where(modOf.ContainsKey).Select(m => modOf[m]).Where(m => m != version.Mod));
            }
        chains.Freeze();
        // Only the requested versions' base models are retained; the shared top-level reader avoids another placed-record walk.
        var bases = facts.Versions.Values.SelectMany(v => v).Select(v => v.Placement?.Base).OfType<FormKey>().ToHashSet();
        var models = new Dictionary<FormKey, string?>();
        for (int plugin = 0; plugin < configuration.OrderedPaths.Count; plugin++)
        {
            using var mod = SkyrimMod.CreateFromBinaryOverlay(configuration.OrderedPaths[plugin], SkyrimRelease.SkyrimSE);
            foreach (var record in WorldRead.TopLevelRecords(mod))
                if (bases.Contains(record.FormKey)) models[record.FormKey] = record.IsDeleted ? null : OverlapIndex.ModelOf(record);
        }
        var shapes = new OcclShapes(assets);
        IReadOnlyList<SphereBound>? Spheres(OcclusionVersion version)
        {
            if (version.Base is not { } b || models.GetValueOrDefault(b) is not { } mesh) return null;
            var stored = shapes.Stored(mesh);
            return shapes.ReadIncomplete(mesh) ? null : OcclCandidates.PlaceAll(stored, version);
        }
        var rows = new List<object>();
        foreach (var view in views)
        {
            var trace = new List<OcclusionAttributionStep>();
            var relevant = Closure(view.Plane, view.Content, facts);
            var missing = relevant.Where(k => !facts.Versions.ContainsKey(k)).Select(k => k.ToString()).OrderBy(k => k, StringComparer.Ordinal).ToArray();
            var unplaced = relevant.Where(k => facts.Versions.TryGetValue(k, out var versions) && versions.Any(v => !v.Deleted && v.Placement is null))
                .Select(k => k.ToString()).OrderBy(k => k, StringComparer.Ordinal).ToArray();
            // The rule's old version type has no unknown-placement state. Do not manufacture a zero-origin negative.
            Attribution? answer = missing.Length > 0 || unplaced.Length > 0 ? null
                : shapes.Explain(s => OcclusionAttribution.Attribute(view.Plane, view.Content, view.Eye, rule, chains, s, "base game", trace.Add),
                    Spheres, v => v.Base is { } b ? models.GetValueOrDefault(b) : null);
            rows.Add(new
            {
                id = view.Id, plane = view.Plane.ToString(), content = view.Content.ToString(), eye = Xyz(view.Eye),
                status = answer is null ? "unassessed record facts" : "geometry evaluated",
                missing, unplaced,
                answer = answer is null ? null : new { kind = answer.Kind.ToString(), answer.PlaneMod, answer.ContentMod, answer.Reason, answer.ViaDependent },
                trace = trace.Select(t => new
                {
                    t.Stage, t.RemovedMods, t.Outcome, t.ViaDependent,
                    version = t.Version is null ? null : VersionDocument(t.Version)
                }).ToArray(),
                contentVersions = facts.Versions.GetValueOrDefault(view.Content)?.Select(v => new
                {
                    record = v.Document,
                    spheres = v.Placement is null ? null : Spheres(v.AsOcclusion())?.Select(s => new { center = Xyz(s.Center), s.Radius }).ToArray()
                }).ToArray()
            });
        }
        shapes.ConfirmReadBytesUnchanged();
        OcclAudit.ConfirmUnchanged(configuration);
        OcclAudit.WriteDocument(outputPath, new
        {
            schema = "occlprobe/view-audit/1", configuration = configuration.Identity("explicit pair/eye replay with enable-parent closure", "load-time"),
            requestSha256 = Convert.ToHexString(SHA256.HashData(requestBytes)),
            rule = new { rule.Identity, sha256 = Convert.ToHexString(SHA256.HashData(ruleBytes)) },
            records = facts.Requested.Count, passes = facts.Passes, views = rows,
            models = shapes.Models.OrderBy(m => m.Mesh, StringComparer.OrdinalIgnoreCase).Select(m => new
                { m.Mesh, m.Source, m.Sha256, m.ReadIncomplete, shapes = m.Bounds?.Length, status = m.Bounds is null ? "unread" : "complete bounds" }).ToArray(),
            scope = "exact-eye geometry replay only; no legal-station, visibility, render or in-game claim; record-chain removal retains winning base and asset facts, and is not a loadable-order counterfactual"
        });
        Console.WriteLine($"occlprobe: replayed {views.Count} explicit views with {facts.Requested.Count} record keys and {shapes.Models.Count} models; wrote {outputPath}");
        return 0;
    }

    static HashSet<FormKey> Closure(FormKey plane, FormKey content, OcclAudit.Facts facts)
    {
        var all = new HashSet<FormKey> { plane, content };
        var queue = new Queue<FormKey>(all);
        while (queue.TryDequeue(out var key))
            if (facts.Versions.TryGetValue(key, out var versions))
                foreach (var v in versions)
                    if (v.EnableParent is { } parent && all.Add(parent)) queue.Enqueue(parent);
        return all;
    }

    static float[] Xyz(Vector3 value) => new[] { value.X, value.Y, value.Z };
    static object VersionDocument(OcclusionVersion v) => new
    {
        v.Plugin, v.Mod, v.Deleted, v.InitiallyDisabled, enableParent = v.EnableParent?.ToString(), v.Opposite,
        v.Position, v.Rotation, v.Scale, baseForm = v.Base?.ToString(),
        primitive = v.Primitive is { } p ? new { kind = p.Kind.ToString(), bounds = Xyz(p.Bounds), position = Xyz(p.Position), p.Rotation, p.Scale } : null
    };
}
