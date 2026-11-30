using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using HarnessShared;
using SkyWright.Core;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

static class OcclRenderSelfTest
{
    internal static void Run(Action<string, bool, string> check)
    {
        FormKey K(uint n) => new(ModKey.FromNameAndExtension("Render.esp"), n);
        var world = K(0x800); var anchor = K(0x801); var eyeCell = K(0x802);
        var cells = new WorldCell[] { new(anchor, null, false, world, (0, 0), false),
            new(eyeCell, null, false, world, (-1, 1), false), new(K(0x803), null, false, K(0x804), (-1, 1), false),
            new(K(0x805), null, false, world, (-1, 1), true), new(K(0x806), null, true, world, (-1, 1), false) };
        var view = new OcclDirectedViewResult("directed/0", "Candidate", "exact eye proof", anchor.ToString(), world.ToString(),
            new[] { -5f, 4200, 128 }, new[] { 200f, 5300, 128 }, 65, "plane mod", "content mod", false);
        var pair = new OcclDirectedPairResult(0, "pair/0", K(0x810).ToString(), K(0x811).ToString(), "render-candidate", null, new[] { view });
        var plan = OcclRenderPlan.Create(pair, view, new(cells));
        check("RV1 the camera uses its own winning grid cell, preserving the plane anchor", plan.Cell == eyeCell.ToString()
            && plan.AnchorCell == anchor.ToString(), "negative X, another world, interior and persistent decoys");
        var aim = WorklistIo.Aim(plan.Shot);
        check("RV2 a worklist look point binds the exact reconstructed renderer direction", plan.Look == WorklistIo.LookFromAngles(plan.Eye, aim.Yaw, aim.Pitch)
            && plan.Look != new Vector3(view.LookAt![0], view.LookAt[1], view.LookAt[2]), "no fuzzy raw-target comparison");
        bool Refuses(Action action)
        { try { action(); return false; } catch (InvalidDataException) { return true; } }
        check("RV3 missing or duplicate eye-grid cells refuse", Refuses(() => OcclRenderPlan.Create(pair, view, new(cells.Where(c => c.Cell != eyeCell))))
            && Refuses(() => OcclRenderPlan.Create(pair, view, new(cells.Append(new(K(0x807), null, false, world, (-1, 1), false))))), "never default to plane cell");
        check("RV4 a refused or invalid station cannot start rendering", Refuses(() => OcclRenderPlan.Create(pair, view with { Disposition = "StationUnassessed" }, new(cells)))
            && Refuses(() => OcclRenderPlan.Create(pair, view with { LookAt = view.Eye }, new(cells)))
            && Refuses(() => OcclRenderPlan.Create(pair, view with { Eye = new[] { float.NaN, 0, 0 } }, new(cells))), "exact proven candidate only");
        bool same = true;
        foreach (float yaw in new[] { -720f, -3, 0, 90, 359.99f, 720 }) foreach (float pitch in new[] { -90f, -3.2f, 0, 17, 90 })
        {
            float yr = float.DegreesToRadians(yaw), pr = float.DegreesToRadians(pitch);
            var legacy = plan.Eye + new Vector3(MathF.Sin(yr) * MathF.Cos(pr), MathF.Cos(yr) * MathF.Cos(pr), -MathF.Sin(pr)) * 512f;
            same &= WorklistIo.LookFromAngles(plan.Eye, yaw, pitch) == legacy;
        }
        check("RV5 camera extraction preserves all legacy float operations", same, "30 angular combinations, no normalization added");
        const string mesh = "meshes\\test\\wall.nif";
        string H(char c) => new(c, 64);
        var primitive = new OcclusionPrimitive(OcclusionPrimitiveKind.PortalBox, new(100, 2, 300), new(1, 2, 3), default, 1);
        var expected = new OcclRenderExpected(H('A'), H('B'), H('C'), new[] { new OcclRenderFile("Skyrim.esm", H('9')), new OcclRenderFile("Render.esp", H('D')) },
            new[] { new OcclRenderFile("viewprobe.dll", H('E')), new OcclRenderFile("SkyWright.Engine.dll", H('F')) }, primitive,
            new(K(0x900).ToString(), "test/wall.nif", H('1'), new(1, 2, 3), new(0, 0, 0), 1));
        var asset = new AssetInputSnapshot.Identity(mesh, new("fixture", AssetKind.Loose, "fixture.nif", null, mesh), H('1'), false, false);
        JsonObject Report()
        {
            object Files(IReadOnlyList<OcclRenderFile> files) => files.Select(f => new { file = f.File, sha256 = f.Sha256 }).ToArray();
            float[] Xyz(Vector3 v) => new[] { v.X, v.Y, v.Z };
            return JsonSerializer.SerializeToNode(new
            {
                schema = OcclusionReport.Schema, cellFormKey = plan.Cell, worldspace = plan.Worldspace, viewLabel = plan.ViewId,
                eye = Xyz(plan.Eye), look = Xyz(plan.Look), fov = 65, aspect = 1, rasterSize = 1200, rasterHeight = 1200, nearClip = 15, farClip = 131072,
                configurationFingerprint = expected.Configuration, ruleSha256 = expected.Rule, state = "load-time", stateView = "on", bosMode = "on", control = false,
                plugins = Files(expected.Plugins), assemblies = Files(expected.Assemblies),
                reportSelection = new { schema = "occlusion-report-selection/1", sha256 = expected.Selection, requestedPlanes = new[] { plan.Plane }, requestedSubjects = new[] { plan.Subject } },
                appearance = new { measurementMode = new { name = "depth-measurement",
                    visibleBand = new { policy = OcclusionPixelScore.Policy, width = 1200, height = 1200, firstRow = 262, endRow = 938 },
                    measurementSelection = new { schema = "occlusion-measurement-selection/1", selectionSha256 = expected.Selection, planes = new[] { plan.Plane }, subjects = new[] { plan.Subject } },
                    depthInputs = new { schema = "occlusion-depth-inputs/1", verified = true, complete = true, assets = new[] { asset }, issues = Array.Empty<string>() } } },
                sceneScope = new { edgeRadius = 2, largeRadius = 5 },
                depthScene = new { schema = "occlusion-depth-scene/2", policy = "authored-static-loaded-grid/2", complete = true, issues = Array.Empty<string>(), unreadBase = 0 },
                unreadableAssets = (object?)null, terrainLayersUnreadable = (object?)null, sceneDepthSha256 = H('2'), inputSha256 = H('3'),
                candidateBodies = new[] { new { id = 0, subject = plan.Subject, baseForm = expected.Subject.BaseForm, mesh,
                    constructed = false, shape = "wall", block = 7, assetSha256 = expected.Subject.Sha256,
                    refPosition = new[] { 1f, 2, 3 }, refRotation = new[] { 0f, 0, 0 }, refScale = 1, reason = (string?)null } },
                planes = new[] { new { formKey = plan.Plane, kind = "PortalBox", bounds = Xyz(primitive.Bounds), position = Xyz(primitive.Position),
                    rotationDeg = new[] { 0f, 0, 0 }, scale = 1, candidates = new[] { new { candidate = 0, relation = "Inside", predictedCulled = true,
                        visibility = new ShapeVisibility(12, 10, 2, null) { Band = new(OcclusionPixelScore.Policy, 3, null) } } } } }
            })!.AsObject();
        }
        JsonObject Reparse(JsonObject doc) => JsonNode.Parse(doc.ToJsonString())!.AsObject();
        int validations = 0;
        OcclRenderEvidence Read(JsonObject doc) => OcclRenderEvidence.Read(Reparse(doc), plan, expected, inputs =>
        { validations++; if (inputs.Count != 1 || inputs[0] != asset) throw new InvalidDataException("fixture input mismatch"); });
        var evidence = Read(Report());
        check("RV6 a fully matched report scores the frozen band and revalidates its assets", evidence.Score.VisibleHiding
            && evidence.Score.InBandPixels == 3 && evidence.Score.NativePixels == 31 && validations == 1, "production join and scorer, serialized input");
        void Reject(string name, Action<JsonObject> mutate)
        { var doc = Report(); mutate(doc); check(name, Refuses(() => Read(doc)), "mismatched evidence is never a zero or positive finding"); }
        Reject("RV7 another camera cell refuses", d => d["cellFormKey"] = plan.AnchorCell);
        Reject("RV8 raw target coordinates refuse as a consumed look point", d => d["look"] = JsonSerializer.SerializeToNode(view.LookAt));
        Reject("RV9 subpixel camera changes refuse", d => d["eye"]![0] = MathF.BitIncrement(plan.Eye.X));
        Reject("RV10 another field of view refuses", d => d["fov"] = 64);
        Reject("RV11 another canvas refuses", d => d["rasterHeight"] = 1199);
        Reject("RV12 another configuration refuses", d => d["configurationFingerprint"] = H('0'));
        Reject("RV13 another rule refuses", d => d["ruleSha256"] = H('0'));
        Reject("RV14 different plugin bytes refuse", d => d["plugins"]![0]!["sha256"] = H('0'));
        Reject("RV15 different renderer bytes refuse", d => d["assemblies"]![0]!["sha256"] = H('0'));
        Reject("RV16 a report for another requested subject refuses", d => d["reportSelection"]!["requestedSubjects"]![0] = K(0x999).ToString());
        Reject("RV17 a report projection without selected measurement refuses", d => d["appearance"]!["measurementMode"]!.AsObject().Remove("measurementSelection"));
        Reject("RV18 a smaller blocker population refuses", d => d["sceneScope"]!["edgeRadius"] = 1);
        Reject("RV19 an unverified consumed-asset receipt refuses", d => d["appearance"]!["measurementMode"]!["depthInputs"]!["verified"] = false);
        Reject("RV20 another plane refuses", d => d["planes"]![0]!["formKey"] = K(0x999).ToString());
        Reject("RV21 a modified plane refuses", d => d["planes"]![0]!["scale"] = 2);
        Reject("RV22 a swapped subject base refuses raw-record attribution", d => d["candidateBodies"]![0]!["baseForm"] = K(0x999).ToString());
        Reject("RV23 a transformed subject refuses raw-record attribution", d => d["candidateBodies"]![0]!["refPosition"]![0] = 2);
        Reject("RV24 another subject model refuses", d => d["candidateBodies"]![0]!["assetSha256"] = H('0'));
        Reject("RV25 a missing asset-read check refuses", d => d.Remove("unreadableAssets"));
        var incomplete = Report(); incomplete["depthScene"]!["complete"] = false;
        var issue = Report(); issue["depthScene"]!["issues"]!.AsArray().Add("missing far wall");
        var baseMissing = Report(); baseMissing["depthScene"]!["unreadBase"] = 1;
        check("RV26 an incomplete blocker scene never admits visible loss", !Read(incomplete).Score.Assessed && !Read(issue).Score.Assessed
            && !Read(baseMissing).Score.Assessed, "retain unknowns even with positive samples");
        var inputsMissing = Report(); inputsMissing["appearance"]!["measurementMode"]!["depthInputs"]!["complete"] = false;
        check("RV27 incomplete alpha/geometry inputs stay unassessed", !Read(inputsMissing).Score.Assessed, "verified does not mean complete");
        bool changed = false;
        try { OcclRenderEvidence.Read(Report(), plan, expected, _ => throw new IOException("asset changed")); } catch (IOException) { changed = true; }
        check("RV28 changed consumed assets cannot publish a score", changed, "fresh resolver verification is required");
        var reordered = Report(); var arr = reordered["assemblies"]!.AsArray(); var first = arr[0]; arr.RemoveAt(0); arr.Add(first);
        check("RV29 assembly enumeration order is immaterial", Read(reordered).Score.VisibleHiding, "file identity owns build matching");
        Reject("RV30 a changed plugin order refuses", d => { var a = d["plugins"]!.AsArray(); var f = a[0]; a.RemoveAt(0); a.Add(f); });
        Reject("RV31 the subject must occur in the consumed asset receipt", d => d["appearance"]!["measurementMode"]!["depthInputs"]!["assets"]!.AsArray().Clear());
        Reject("RV32 old scene coverage contracts refuse", d => d["depthScene"]!["schema"] = "occlusion-depth-scene/1");
        Reject("RV33 old population policies refuse", d => d["depthScene"]!["policy"] = "authored-static-loaded-grid/1");
    }
}
