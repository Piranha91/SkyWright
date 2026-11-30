using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using HarnessShared;
using SkyWright.Core;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;

/// <summary>contactprobe --anchor OUTPUT (with --overlap-json INPUT; G1 build list, Stage A, row 2): for each supplied pair,
/// member A is an ANCHOR — an editor marker, idle marker, placed actor or furniture whose model is not the obstacle — and
/// member B is a partner whose render surface the actor's body could meet. The anchor is A's placement position, or, for
/// furniture, each entry position the NIF's BSFurnitureMarker declares, placed by A's transform. Each anchor is tested with
/// <see cref="MeshAnchor"/>: point, line and body readings, the body deciding; only opaque surfaces decide. For Lean
/// furniture the half-space behind the marker mesh's own front face (its model-space max Y) is excluded from the body
/// test (red-gate review ruling) and the detail names it. The body is the humanoid one from the route constants
/// (ActorBand.PhysicalStep, ActorBand.PhysicalControllerTop(ScaleOneHeight), RouteConnectivity.DefaultCapsuleRadius); a
/// race's own height is not applied (stated in the file). B's render surface follows the live-pose default. A separate
/// file; the pair review's --json is unchanged.</summary>
static class AnchorReview
{
    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    static (byte[]? Bytes, string? Mesh, string? Why) ReadBase(AssetResolver assets, OverlapIndex index, FormKey basis)
    {
        if (!index.BaseMesh.TryGetValue(basis, out var mesh)) return (null, null, "winning base has no model path");
        var rel = mesh.StartsWith("meshes", StringComparison.OrdinalIgnoreCase) ? mesh : Path.Combine("meshes", mesh);
        var res = assets.ResolveForPlacement(rel);
        if (res.Sources.Count == 0) return (null, rel, "missing_asset: " + rel);
        var (bytes, error) = AssetResolver.ReadPlacementSource(res.Sources[0]);
        return bytes is null ? (null, rel, "asset read failed: " + error) : (bytes, rel, null);
    }

    public static int Run(string inputPath, string outputPath, AssetResolver assets, OverlapIndex index, EnableArms arms,
                          ConfigurationIdentity configuration, Func<FormKey, Snap?> winningPose, MotionReview.Cache? motion = null)
    {
        var inputBytes = File.ReadAllBytes(inputPath);
        using var input = JsonDocument.Parse(inputBytes);
        var pairs = OverlapPairReview.ReadPairs(input.RootElement);
        if (pairs.Any(p => p.ADz is not null || p.BDz is not null)) throw new InvalidDataException("--anchor does not read aPose/bPose (only --surface and --volume do)");
        var body = new BodyExtent(ActorBand.PhysicalStep, ActorBand.PhysicalControllerTop(ActorBand.ScaleOneHeight), RouteConnectivity.DefaultCapsuleRadius);
        var records = new List<object>();
        int decided = 0, undecided = 0, refused = 0;

        (Snap? Pose, FormKey Base, string? Why) Member(string formKey)
        {
            if (!FormKey.TryFactory(formKey, out var key)) return (null, FormKey.Null, "not a FormKey");
            var p = winningPose(key);
            var en = arms.Winner(key);
            if (p is null) return (null, FormKey.Null, "absent: reference has no winning placement in this order");
            if (index.IsDeletedNow(key) || p.Value.Deleted) return (p, FormKey.Null, "absent: winning reference is deleted");
            if (!en.Resolved) return (p, FormKey.Null, "unmeasurable: enable chain is unresolved");
            if (!en.Enabled) return (p, FormKey.Null, "absent: reference is disabled in the declared state");
            if (!index.RefBase.TryGetValue(key, out var basis)) return (p, FormKey.Null, "unmeasurable: winning reference has no base");
            return (p, basis, null);
        }

        foreach (var pr in pairs)
        {
            var (pa, baseA, whyA) = Member(pr.A);
            var (pb, baseB, whyB) = Member(pr.B);
            string? typeA = !baseA.IsNull && index.BaseInfo.TryGetValue(baseA, out var ia) ? ia.Type : null;
            object Rec(object? partner, IEnumerable<object> anchors, string? reason) =>
                new { pairKey = pr.PairKey, a = pr.A, b = pr.B, baseA = baseA.IsNull ? null : baseA.ToString(), typeA, baseB = baseB.IsNull ? null : baseB.ToString(),
                      partner, anchors = anchors.ToList(), reason };
            if (whyA is not null || whyB is not null)
            {
                refused++;
                records.Add(Rec(null, Array.Empty<object>(), whyA is not null ? "A: " + whyA : "B: " + whyB));
                continue;
            }
            var (bBytes, bMesh, bWhy) = ReadBase(assets, index, baseB);
            if (bBytes is null) { refused++; records.Add(Rec(new { mesh = bMesh }, Array.Empty<object>(), "B: " + bWhy)); continue; }
            var surf = MeshSurface.ModelSurface(bBytes, VolumeGeometry.Render, LivePoseDefault.Policy);
            // lane 3b, gap b: with --motion swept, a partner refused for its live pose is tested over every sample of its swept region
            SweptRegion? sweptB = null; string? motionLabel = null; MemberModel? memberB = null;
            if (surf.Status != "measured" && motion is { Options.Mode: "swept" } && (surf.Reason ?? "").StartsWith("live pose:", StringComparison.Ordinal))
            {
                var mb = motion.Model(pr.B, bBytes);
                if (mb.Status != "moving")
                {
                    // lane M: a member reading that refuses for its own reason (not the stored-pose reading's) is named alone
                    refused++;
                    records.Add(Rec(new { mesh = bMesh }, Array.Empty<object>(), motion.OwnRefusal(pr.B, bBytes)
                        ? $"B: live pose: {mb.Reason}" : $"B: {surf.Reason}; motion: {mb.Status} {mb.Reason}"));
                    continue;
                }
                // lane M: a member with a mechanism beyond clips is decided per anchor by the shared loop (below)
                if (!MemberMotion.IsClipOnly(bBytes, mb, motion.Read)) memberB = mb;
                else
                {
                    var region = motion.Region(pr.B, bBytes, VolumeGeometry.Render);
                    if (region.Status != "built") { refused++; records.Add(Rec(new { mesh = bMesh }, Array.Empty<object>(), $"B: live pose: {region.Reason}")); continue; }
                    var bp = pb!.Value;
                    sweptB = SweptGeometry.Place(region, bp.Pos, bp.Rot, bp.Scale);
                    motionLabel = string.Join("; ", region.Animations.Select(an => $"{an.Id} {an.Cycle} {an.Trigger}"));
                }
            }
            else if (surf.Status != "measured") { refused++; records.Add(Rec(new { mesh = bMesh }, Array.Empty<object>(), "B: " + surf.Reason)); continue; }

            // the anchors: furniture entry positions, else the placement position
            var a = pa!.Value; var b = pb!.Value;
            var anchors = new List<(Vector3 At, string Kind, FurnitureEntry? Entry, HalfSpace? Exclude)>();
            string? anchorRefusal = null;
            if (typeA == "Furniture")
            {
                var (aBytes, _, aWhy) = ReadBase(assets, index, baseA);
                if (aBytes is null) anchorRefusal = "A (furniture): " + aWhy + "; its entry positions cannot be read";
                else
                {
                    IReadOnlyList<FurnitureEntry> entries;
                    try { entries = MeshAnchor.FurnitureEntries(aBytes); }
                    catch (Exception ex) { entries = Array.Empty<FurnitureEntry>(); anchorRefusal = "A (furniture): " + ex.Message; }
                    if (anchorRefusal is null && entries.Count == 0) anchorRefusal = "A (furniture): the NIF declares no furniture marker position";
                    HalfSpace? lean = null;
                    if (anchorRefusal is null && entries.Any(e => e.AnimationType == "Lean"))
                    {
                        var g = NifGeometry.MeasureVisibleRender(aBytes);
                        if (g.Model is { Bounds: { IsEmpty: false } mb })
                        {
                            var pts = SpatialOverlap.TransformSoup(new TriangleSoup(new[] { new Vector3(0, mb.Max.Y, 0), new Vector3(0, mb.Max.Y + 1, 0) }, Array.Empty<int>()), a.Pos, a.Rot, a.Scale).Vertices;
                            var n = Vector3.Normalize(pts[1] - pts[0]);
                            lean = new HalfSpace(n, Vector3.Dot(n, pts[0]));
                        }
                        else anchorRefusal = "A (Lean furniture): the marker mesh's front face cannot be read";
                    }
                    if (anchorRefusal is null)
                        foreach (var e in entries)
                            anchors.Add((MeshAnchor.EntryWorld(e, a.Pos, a.Rot, a.Scale), "furniture entry", e, e.AnimationType == "Lean" ? lean : null));
                }
            }
            else anchors.Add((new Vector3(a.Pos.X, a.Pos.Y, a.Pos.Z), "placement", null, null));
            if (anchorRefusal is not null) { refused++; records.Add(Rec(new { mesh = bMesh }, Array.Empty<object>(), anchorRefusal)); continue; }

            var results = new List<object>();
            foreach (var (at, kind, entry, ex) in anchors)
            {
                if (memberB is not null)
                {
                    var bp = pb!.Value; var cap = new MemberCapture();
                    var md = MemberMotion.Decide(bBytes, memberB, VolumeGeometry.Render, bp.Pos, bp.Rot, bp.Scale, motion!.Sweep, MemberPredicates.Anchor(at, body, ex, cap), motion.Read);
                    if (md.Decision is "cannot_tell" or "refused") undecided++; else decided++;
                    results.Add(new
                    {
                        kind, at = new[] { (double)at.X, at.Y, at.Z },
                        entry = entry is null ? null : new { entry.AnimationType, entry.EntryPoints, heading = entry.Heading },
                        exclusion = ex is { } h3 ? new { normal = new[] { (double)h3.Normal.X, h3.Normal.Y, h3.Normal.Z }, offset = (double)h3.Offset } : null,
                        motion = new { mode = "swept", policy = AnchorMotion.PolicyVersion + "|" + MotionReview.Policy + "|" + MemberMotion.PolicyVersion, solidPolicy = MotionReview.SolidPolicy(true), member = "B",
                                       label = string.Join("; ", memberB.Labels), mechanisms = memberB.Mechanisms.Select(x => x.Kind).ToArray(),
                                       decision = md.Decision, reason = md.Decision == "witness" ? cap.WitnessReason : md.Reason, origin = md.Origin, witnessLabel = md.Label,
                                       note = md.Note, witnessAnimation = md.AnimationId, time = md.Time, animationB = md.AnimationB, timeB = md.TimeB, weights = md.Weights,
                                       angles = md.Angles, margin = md.Decision == "never" ? cap.MinMargin : md.Decision == "cannot_tell" ? md.Width : (double?)null,
                                       converged = md.Converged, evaluations = md.Evaluations, budget = motion.Sweep.Budget },
                    });
                    continue;
                }
                if (sweptB is not null)
                {
                    var mr = AnchorMotion.TestSwept(sweptB, at, body, ex);
                    if (mr.Decision is "cannot_tell" or "refused") undecided++; else decided++;
                    results.Add(new
                    {
                        kind, at = new[] { (double)at.X, at.Y, at.Z },
                        entry = entry is null ? null : new { entry.AnimationType, entry.EntryPoints, heading = entry.Heading },
                        exclusion = ex is { } h2 ? new { normal = new[] { (double)h2.Normal.X, h2.Normal.Y, h2.Normal.Z }, offset = (double)h2.Offset } : null,
                        motion = new { mode = "swept", policy = AnchorMotion.PolicyVersion + "|" + MotionReview.Policy, solidPolicy = MotionReview.SolidPolicy(true), member = "B", label = motionLabel,
                                       mr.Decision, mr.Reason, witnessAnimation = mr.AnimationId, time = mr.Time, mr.Margin, mr.Converged, mr.Samples },
                    });
                    continue;
                }
                var r = MeshAnchor.TestPlaced(surf.Soup!, surf.Tags, b.Pos, b.Rot, b.Scale, at, body, ex);
                if (r.Decision == "undecided") undecided++; else decided++;
                results.Add(new
                {
                    kind, at = new[] { (double)at.X, at.Y, at.Z },
                    entry = entry is null ? null : new { entry.AnimationType, entry.EntryPoints, heading = entry.Heading },
                    exclusion = ex is { } h ? new { normal = new[] { (double)h.Normal.X, h.Normal.Y, h.Normal.Z }, offset = (double)h.Offset } : null,
                    result = r,
                });
            }
            records.Add(Rec(new { mesh = bMesh }, results, null));
        }
        var doc = new
        {
            schema = "housecarl.anchor/1", policy = MeshAnchor.PolicyVersion,
            // the solid rule the body test validates every component with: named when at least one anchor was tested, else "none"
            solidPolicy = MotionReview.SolidPolicy(decided + undecided > 0), livePose = LivePoseDefault.Policy.ToString().ToLowerInvariant(),
            body = new { bottom = body.Bottom, top = body.Top, radius = body.Radius,
                         note = "humanoid body from the route constants (PhysicalStep, PhysicalControllerTop(ScaleOneHeight), DefaultCapsuleRadius); a race's own height is not applied" },
            inputPath = Path.GetFullPath(inputPath), inputSha256 = Convert.ToHexString(SHA256.HashData(inputBytes)).ToLowerInvariant(),
            configuration = new { configuration.Fingerprint, configuration.Source, configuration.Population, configuration.State },
            pairs = pairs.Count, decided, undecided, refused, records,
        };
        File.WriteAllText(outputPath, arms.StampForced(JsonSerializer.Serialize(doc, Json)));
        Console.WriteLine($"wrote anchor review: {pairs.Count} pair(s), {decided} decided, {undecided} undecided, {refused} refused -> {outputPath}");
        return 0;
    }
}
