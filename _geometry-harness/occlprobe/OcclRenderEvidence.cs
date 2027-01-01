using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using SkyWright.Engine;

sealed record OcclRenderFile(string File, string Sha256);
sealed record OcclRenderSubject(string BaseForm, string Mesh, string Sha256, Vec3 Position, Vec3 Rotation, float Scale);
sealed record OcclRenderExpected(string Configuration, string Rule, string Selection,
    IReadOnlyList<OcclRenderFile> Plugins, IReadOnlyList<OcclRenderFile> Assemblies,
    OcclusionPrimitive Primitive, OcclRenderSubject Subject);
sealed record OcclRenderEvidence(OcclusionPixelResult Score, string SceneDepthSha256, string InputSha256,
    IReadOnlyList<AssetInputSnapshot.Identity> Assets)
{
    internal static (JsonObject Document, string Sha256) ReadFile(string path, string? expectedSha256,
        Action<string>? sharedInput = null)
    {
        if (!path.EndsWith("-planes.json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The render report is not a completed planes file; keep this view unassessed.");
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length > 32L * 1024 * 1024)
            throw new InvalidDataException("The compact render report is too large; keep this view unassessed.");
        var bytes = new byte[checked((int)file.Length)]; file.ReadExactly(bytes);
        string hash = Convert.ToHexString(SHA256.HashData(bytes));
        if (expectedSha256 is not null && !string.Equals(expectedSha256, hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A completed render report changed; start a new search.");
        var doc = JsonNode.Parse(bytes)?.AsObject() ?? throw new InvalidDataException("The render report is empty; keep this view unassessed.");
        if (OcclusionInputs.Expand(path, doc) is { } shared) sharedInput?.Invoke(shared);
        return (doc, hash);
    }

    /// <summary>Validate an atomically published report against the request, then revalidate its consumed assets.
    /// The parent still owns current configuration/plugin/code validation and the final station/model receipts.
    /// An assessed result describes only the declared renderer population; admission is a later held gate.</summary>
    internal static OcclRenderEvidence Read(JsonObject doc, OcclRenderPlan plan, OcclRenderExpected expected,
        Action<IReadOnlyList<AssetInputSnapshot.Identity>> revalidate)
    {
        void Need(bool ok, string field)
        { if (!ok) throw new InvalidDataException($"The rendered {field} does not match the request; keep this view unassessed."); }
        static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        static bool Bool(JsonNode? n, bool expected) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b == expected;
        static bool Number(JsonNode? n, float expected) => n is JsonValue v && v.TryGetValue<float>(out var f) && f == expected;
        static bool Key(JsonNode? n, string expected) => string.Equals(Text(n), expected, StringComparison.OrdinalIgnoreCase);
        static bool Vector(JsonNode? n, Vector3 v) => n is JsonArray { Count: 3 } a && Number(a[0], v.X) && Number(a[1], v.Y) && Number(a[2], v.Z);
        static Vector3 V(Vec3 v) => new(v.X, v.Y, v.Z);
        static bool Hash(string? s) => s is { Length: 64 } && s.All(Uri.IsHexDigit);
        bool Keys(JsonNode? n, string key) => n is JsonArray { Count: 1 } a && Key(a[0], key);
        void Files(string name, IReadOnlyList<OcclRenderFile> wanted, bool ordered)
        {
            Need(doc[name] is JsonArray a && a.Count == wanted.Count, name);
            var got = doc[name]!.AsArray().Select(n => new OcclRenderFile(Text(n?["file"]) ?? "", Text(n?["sha256"]) ?? "")).ToArray();
            Need(got.All(g => Hash(g.Sha256)) && got.Select(g => g.File.ToLowerInvariant()).Distinct().Count() == got.Length, name);
            if (!ordered) { got = got.OrderBy(g => g.File, StringComparer.OrdinalIgnoreCase).ToArray(); wanted = wanted.OrderBy(g => g.File, StringComparer.OrdinalIgnoreCase).ToArray(); }
            Need(got.Zip(wanted).All(x => string.Equals(x.First.File, x.Second.File, StringComparison.OrdinalIgnoreCase)
                && string.Equals(x.First.Sha256, x.Second.Sha256, StringComparison.OrdinalIgnoreCase)), name);
        }
        Need(Key(doc["cellFormKey"], plan.Cell) && Key(doc["worldspace"], plan.Worldspace), "cell or world");
        Need(Text(doc["viewLabel"]) == plan.ViewId && Vector(doc["eye"], plan.Eye) && Vector(doc["look"], plan.Look)
            && Number(doc["fov"], plan.Shot.Fov) && Number(doc["aspect"], 1)
            && Number(doc["rasterSize"], 1200) && Number(doc["rasterHeight"], 1200)
            && Number(doc["nearClip"], 15) && Number(doc["farClip"], 131072), "camera");
        Need(Key(doc["ruleSha256"], expected.Rule) && Key(doc["configurationFingerprint"], expected.Configuration), "configuration or rule");
        Need(Text(doc["state"]) == "load-time" && Text(doc["stateView"]) == "on" && Text(doc["bosMode"]) == "on"
            && Bool(doc["control"], false), "population mode");
        Files("plugins", expected.Plugins, ordered: true); Files("assemblies", expected.Assemblies, ordered: false);
        var selection = doc["reportSelection"];
        Need(Text(selection?["schema"]) == "occlusion-report-selection/1" && Key(selection?["sha256"], expected.Selection)
            && Keys(selection?["requestedPlanes"], plan.Plane) && Keys(selection?["requestedSubjects"], plan.Subject), "report selection");
        if (Text(selection?["refusal"]) is { Length: > 0 } refusal)
            throw new InvalidDataException(refusal);
        var mode = doc["appearance"]?["measurementMode"];
        Need(Text(mode?["name"]) == "depth-measurement" && Text(mode?["visibleBand"]?["policy"]) == OcclusionPixelScore.Policy
            && Number(mode?["visibleBand"]?["width"], 1200) && Number(mode?["visibleBand"]?["height"], 1200)
            && Number(mode?["visibleBand"]?["firstRow"], OcclusionPixelScore.FirstRow)
            && Number(mode?["visibleBand"]?["endRow"], OcclusionPixelScore.EndRow), "measurement mode");
        var measured = mode?["measurementSelection"];
        Need(Text(measured?["schema"]) == "occlusion-measurement-selection/1" && Key(measured?["selectionSha256"], expected.Selection)
            && Keys(measured?["planes"], plan.Plane) && Keys(measured?["subjects"], plan.Subject), "measurement selection");
        var scope = doc["sceneScope"];
        Need(Number(scope?["edgeRadius"], 2) && Number(scope?["largeRadius"], 5), "blocker scope");
        var scene = doc["depthScene"];
        Need(Text(scene?["schema"]) == "occlusion-depth-scene/2" && Text(scene?["policy"]) == "authored-static-loaded-grid/2"
            && scene?["issues"] is JsonArray, "scene receipt");
        var inputs = mode?["depthInputs"];
        Need(Text(inputs?["schema"]) == "occlusion-depth-inputs/1" && Bool(inputs?["verified"], true)
            && inputs?["assets"] is JsonArray && inputs?["issues"] is JsonArray, "consumed asset receipt");
        var assets = new List<AssetInputSnapshot.Identity>();
        foreach (var raw in inputs!["assets"]!.AsArray())
        {
            Need(raw is JsonObject obj && new[] { "RelativePath", "Source", "Sha256", "ReadIncomplete", "Ambiguous", "Complete" }.All(obj.ContainsKey), "asset fields");
            var asset = raw!.Deserialize<AssetInputSnapshot.Identity>()
                ?? throw new InvalidDataException("The rendered asset identity is empty; keep this view unassessed.");
            Need(!string.IsNullOrWhiteSpace(asset.RelativePath)
                && AssetInputSnapshot.PathOf(asset.RelativePath) == asset.RelativePath && Bool(raw!["Complete"], asset.Complete), "asset identity");
            assets.Add(asset);
        }
        Need(assets.Select(a => a.RelativePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() == assets.Count, "asset uniqueness");
        Need(doc.ContainsKey("unreadableAssets") && doc.ContainsKey("terrainLayersUnreadable"), "asset read coverage");
        Need(Hash(Text(doc["sceneDepthSha256"])) && Hash(Text(doc["inputSha256"])), "depth hash");
        var planes = OcclusionReport.ReadPlanes(doc).ToArray();
        Need(planes.Length == 1 && Key(planes[0].Plane["formKey"], plan.Plane), "plane selection");
        var primitive = expected.Primitive; var p = planes[0].Plane;
        Need(Text(p["kind"]) == primitive.Kind.ToString() && Vector(p["bounds"], primitive.Bounds)
            && Vector(p["position"], primitive.Position) && Vector(p["rotationDeg"], new(float.RadiansToDegrees(primitive.Rotation.X),
                float.RadiansToDegrees(primitive.Rotation.Y), float.RadiansToDegrees(primitive.Rotation.Z))) && Number(p["scale"], primitive.Scale), "plane geometry");
        var subject = expected.Subject;
        Need(assets.Any(a => a.RelativePath == OcclModelSources.PathOf(subject.Mesh)
            && string.Equals(a.Sha256, subject.Sha256, StringComparison.OrdinalIgnoreCase)), "subject consumed bytes");
        foreach (var row in planes[0].Rows)
        {
            Need(Key(row["subject"], plan.Subject), "subject selection");
            // Sparse/unread rows remain unassessed through the shared scorer. A decoded row must describe the
            // same effective geometry that supplied attribution; a BOS replacement is not raw-record proof.
            if (Text(row["shape"]) is null) continue;
            Need(Key(row["baseForm"], subject.BaseForm) && Text(row["mesh"]) is { } mesh
                && OcclModelSources.PathOf(mesh) == OcclModelSources.PathOf(subject.Mesh)
                && Key(row["assetSha256"], subject.Sha256) && Bool(row["constructed"], false)
                && Vector(row["refPosition"], V(subject.Position)) && Vector(row["refRotation"], V(subject.Rotation))
                && Number(row["refScale"], subject.Scale), "subject geometry");
        }
        // A file that could not be read leaves the whole view open. An object that can move or was not fully drawn is
        // judged shape by shape (BlockerCheck); one whose record is unknown has no known size, so it may hide anything.
        bool read = Bool(inputs["complete"], true) && inputs["issues"]!.AsArray().Count == 0 && assets.All(a => a.Complete)
            && doc["unreadableAssets"] is null && doc["terrainLayersUnreadable"] is null;
        bool drawn = Bool(scene!["complete"], true) && scene["issues"]!.AsArray().Count == 0;
        int unread = scene["unreadBase"] is JsonValue count && count.TryGetValue<int>(out int n) ? n : int.MaxValue;
        revalidate(assets);
        var score = OcclusionReport.ScoreSubject(planes[0], plan.Subject, drawn && read && unread == 0);
        bool open = !read || unread > 0 && score.VisibleHiding;
        if (open || score.Issues.Contains(OcclusionPixelScore.IncompleteScene))
        {
            // Carry the cause into the portable result. Keep the full list in the renderer receipt.
            var reasons = score.Issues.ToList();
            if (unread > 0)
                reasons.Add($"SkyWright could not identify the base record for {unread} placement{(unread == 1 ? "" : "s")}.");
            if (scene["issues"]!.AsArray().FirstOrDefault() is { } obstacle && Text(obstacle) is { Length: > 0 } why)
                reasons.Add($"An object that could block the view has incomplete geometry. {why}");
            if (inputs["issues"]!.AsArray().FirstOrDefault() is { } input && Text(input) is { Length: > 0 } detail)
                reasons.Add($"A required rendering input was unavailable. {detail}");
            if (doc["terrainLayersUnreadable"] is not null)
                reasons.Add("SkyWright could not read all terrain layers in this view.");
            if (doc["unreadableAssets"] is not null)
                reasons.Add("SkyWright could not read all the files needed to draw this view.");
            score = score with { Assessed = false, Issues = reasons };
        }
        return new(score, Text(doc["sceneDepthSha256"])!, Text(doc["inputSha256"])!, assets);
    }
}
