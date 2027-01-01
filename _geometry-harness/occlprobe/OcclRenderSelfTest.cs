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
        var combined = Report();
        combined["depthScene"]!["unreadBase"] = 17;
        combined["depthScene"]!["issues"]!.AsArray().Add("trees/aspen.nif: moving shape");
        var reasons = Read(combined).Score;
        check("RV36 a refused view explains missing bases and incomplete blocker shapes", !reasons.Assessed
            && reasons.Issues.Any(x => x.Contains("17 placements")) && reasons.Issues.Any(x => x.Contains("trees/aspen.nif"))
            && Read(baseMissing).Score.Issues.Any(x => x.Contains("1 placement.") && !x.Contains("1 placements"))
            && Read(issue).Score.Issues.Any(x => x.Contains("missing far wall")),
            "where a wall might hide the object the modder needs the reason for withholding the score");
        OcclusionPixelResult Judged(ShapeVisibility seen, int unknownBases = 0)
        {
            var report = Report(); report["depthScene"]!["complete"] = false; report["depthScene"]!["unreadBase"] = unknownBases;
            report["depthScene"]!["issues"]!.AsArray().Add("mill.nif: live pose");
            foreach (var c in report["planes"]![0]!["candidates"]!.AsArray())
                if (c!["visibility"] is not null) c["visibility"] = JsonSerializer.SerializeToNode(seen);
            return Read(report).Score;
        }
        var shown = new ShapeVisibility(12, 10, 2, null) { Band = new(OcclusionPixelScore.Policy, 3, null), Blockers = new(3, null, null) };
        var covered = new ShapeVisibility(12, 0, 12, null) { Band = new(OcclusionPixelScore.Policy, 0, null), Blockers = new(0, null, "Bridge") };
        check("RV37 an object that can move elsewhere in the scene does not undo a visible loss", Judged(shown) is { Assessed: true, VisibleHiding: true }, "nothing undrawn stands in the way");
        check("RV38 an undrawn bridge that may already hide the object keeps the loss open, and is named",
            Judged(shown with { Blockers = new(3, null, "Bridge") }) is { Assessed: false } b && b.Issues.Any(x => x.Contains("Bridge")), "the missing-bridge control");
        check("RV39 fixed objects that hide the shape settle the view", Judged(covered) is { Assessed: true, VisibleHiding: false }
            && Judged(covered, 2) is { Assessed: true, VisibleHiding: false }, "more objects can only hide more");
        check("RV40 a gate that hides the shape keeps the view open, and is named",
            Judged(covered with { Blockers = new(4, "Gate", null) }) is { Assessed: false } g && g.Issues.Any(x => x.Contains("Gate")), "opening it would show the object");
        check("RV41 an unknown base may hide a visible loss", !Judged(shown, 2).Assessed, "its size is unknown");
        bool changed = false;
        try { OcclRenderEvidence.Read(Report(), plan, expected, _ => throw new IOException("asset changed")); } catch (IOException) { changed = true; }
        check("RV28 changed consumed assets cannot publish a score", changed, "fresh resolver verification is required");
        var reordered = Report(); var arr = reordered["assemblies"]!.AsArray(); var first = arr[0]; arr.RemoveAt(0); arr.Add(first);
        check("RV29 assembly enumeration order is immaterial", Read(reordered).Score.VisibleHiding, "file identity owns build matching");
        Reject("RV30 a changed plugin order refuses", d => { var a = d["plugins"]!.AsArray(); var f = a[0]; a.RemoveAt(0); a.Add(f); });
        Reject("RV31 the subject must occur in the consumed asset receipt", d => d["appearance"]!["measurementMode"]!["depthInputs"]!["assets"]!.AsArray().Clear());
        Reject("RV32 old scene coverage contracts refuse", d => d["depthScene"]!["schema"] = "occlusion-depth-scene/1");
        Reject("RV33 old population policies refuse", d => d["depthScene"]!["policy"] = "authored-static-loaded-grid/1");
        RecordedView(check);
        RecordedBridge(check);
    }

    // Whiterun Back from the 2026-12-14 report-only comparison. Kept the measured
    // shape, camera, signatures, subject asset and one of the original coverage issues.
    // No real asset lookup or claim of complete coverage in this fixture.
    static void RecordedView(Action<string, bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("occl-recorded-");
        try
        {
            using var stream = typeof(OcclRenderSelfTest).Assembly.GetManifestResourceStream("occlprobe.whiterun.json")!;
            var doc = JsonNode.Parse(stream)!.AsObject();
            var eye = new float[] { 23529.014f, -5433.263f, -2862.9255f };
            var look = new float[] { 24020.336f, -5577.3027f, -2862.9255f };
            const string cell = "01A27A:Skyrim.esm", label = "G5-WhiterunWorld_F00021-Back";
            var plan = new OcclRenderPlan(label, "0061EB:Occ_Skyrim_Tamriel.esp", "0827AA:Skyrim.esm", cell,
                cell, "01A26F:Skyrim.esm", new WorklistShot(label, eye, Fov: 80, Look: look), new Vector3(eye), new Vector3(look));
            OcclRenderFile[] Files(string field) => doc[field]!.AsArray().Select(n =>
                new OcclRenderFile(n!["file"]!.GetValue<string>(), n["sha256"]!.GetValue<string>())).ToArray();
            var expected = new OcclRenderExpected("e51312b921d26d16594bbc28c12025b64c3117f5b7baa9a97b2a9d2d828c6be4",
                "CE839FAF8CEAD2C32594C1FE7C96FE486AF5786322702EEF13C327D34D69BA38", "D4393BF9B9A1E2F0E00B6DE6847FF20A3704397BD0C5A5BB69E6D02971AD569C",
                Files("plugins"), Files("assemblies"), new(OcclusionPrimitiveKind.Box,
                    new(525.5664f, 231.6094f, 1499.3198f), new(25723.785f, -4989.1587f, -3348.406f),
                    new(0, 0, float.DegreesToRadians(140.99998f)), 1),
                new("08278D:Skyrim.esm", @"Architecture\WhiteRun\WRClutter\WRBrazier01.nif",
                    "760923AD6DDBA5B54985230526C7272B06DBB571992BEF7F67CBDEBEF7470288",
                    new(26914.898f, -4553.0527f, -2508.746f), new(0, 0, 6.021386f), 1));
            int calls = 0;
            void Validate(IReadOnlyList<AssetInputSnapshot.Identity> inputs)
            { if (inputs.Single().Sha256 == expected.Subject.Sha256) calls++; }
            var old = OcclRenderEvidence.Read(doc, plan, expected, Validate);
            string path = Path.Combine(root.FullName, "back-planes.json");
            var mode = doc["appearance"]!["measurementMode"]!.AsObject();
            var shared = OcclusionInputs.Publish(path, doc["depthScene"]!, mode["depthInputs"]!);
            OcclusionInputs.Publish(path, doc["depthScene"]!, mode["depthInputs"]!);
            mode.Remove("depthInputs");
            doc["depthScene"] = JsonSerializer.SerializeToNode(shared);
            File.WriteAllText(path, doc.ToJsonString());
            var loaded = OcclRenderEvidence.ReadFile(path, null);
            var after = OcclRenderEvidence.Read(loaded.Document, plan, expected, Validate);
            check("RV34 a recorded report-only view scores identically with shared inputs", calls == 2
                && after.SceneDepthSha256 == old.SceneDepthSha256 && !after.Score.Assessed
                && JsonSerializer.Serialize(after.Score) == JsonSerializer.Serialize(old.Score), "retain the limited scene coverage");
            string sidecar = Directory.GetFiles(root.FullName, "*.gz").Single();
            File.AppendAllText(sidecar, "changed");
            bool refused = false;
            try { OcclRenderEvidence.ReadFile(path, loaded.Sha256); } catch (InvalidDataException) { refused = true; }
            check("RV35 a changed shared input fails before scoring", refused, "report hash alone is insufficient");
        }
        finally { root.Delete(true); }
    }

    // The Windhelm bridge behind an eFPS plane, recorded 2027-01-01: the intact six-part receipt, with one part's material
    // unsupported and the scene round it not fully drawn. Kept one coverage issue and the bridge's own asset receipt.
    static void RecordedBridge(Action<string, bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("occl-bridge-");
        try
        {
            using var stream = typeof(OcclRenderSelfTest).Assembly.GetManifestResourceStream("occlprobe.windhelm-bridge.json")!;
            var doc = JsonNode.Parse(stream)!.AsObject();
            string S(string field) => doc[field]!.GetValue<string>();
            float[] Floats(JsonNode n) => n.AsArray().Select(v => v!.GetValue<float>()).ToArray();
            Vector3 V(JsonNode n) => new(Floats(n));
            OcclRenderFile[] Files(string field) => doc[field]!.AsArray().Select(n =>
                new OcclRenderFile(n!["file"]!.GetValue<string>(), n["sha256"]!.GetValue<string>())).ToArray();
            var plane = doc["planes"]![0]!; var body = doc["candidateBodies"]![0]!;
            string planeKey = plane["formKey"]!.GetValue<string>(), content = body["subject"]!.GetValue<string>();
            float[] eye = Floats(doc["eye"]!), look = Floats(doc["look"]!);
            Vec3 At(string field) { var v = Floats(body[field]!); return new(v[0], v[1], v[2]); }
            var turn = Floats(plane["rotationDeg"]!);
            var plan = new OcclRenderPlan(S("viewLabel"), planeKey, content, S("cellFormKey"), S("cellFormKey"), S("worldspace"),
                new WorklistShot(S("viewLabel"), eye, Fov: 80, Look: look), new Vector3(eye), new Vector3(look));
            var expected = new OcclRenderExpected(S("configurationFingerprint"), S("ruleSha256"),
                doc["reportSelection"]!["sha256"]!.GetValue<string>(), Files("plugins"), Files("assemblies"),
                new(OcclusionPrimitiveKind.PortalBox, V(plane["bounds"]!), V(plane["position"]!), new(float.DegreesToRadians(turn[0]),
                    float.DegreesToRadians(turn[1]), float.DegreesToRadians(turn[2])), plane["scale"]!.GetValue<float>()),
                new(body["baseForm"]!.GetValue<string>(), body["mesh"]!.GetValue<string>(), body["assetSha256"]!.GetValue<string>(),
                    At("refPosition"), At("refRotation"), body["refScale"]!.GetValue<float>()));
            HarnessShared.OcclusionCheckReport Recorded(string name, JsonObject report, out OcclusionPixelResult score)
            {
                string path = Path.Combine(root.FullName, name + "-planes.json"); File.WriteAllText(path, report.ToJsonString());
                var file = OcclRenderEvidence.ReadFile(path, null);
                score = OcclRenderEvidence.Read(file.Document, plan, expected, _ => { }).Score;
                return OcclPortableSelfTest.Project(Path.Combine(root.FullName, name), plan, path, file.Sha256, score);
            }
            var found = Recorded("intact", doc, out var loss);
            check("RV42 the recorded Windhelm bridge is a visible loss, with its unread part still noted", loss is { Assessed: true,
                VisibleHiding: true, InBandPixels: 38_660, UnassessedShapes: 1 } && loss.Issues.Any(i => i.Contains("material unsupported")),
                $"assessed {loss.Assessed}, {loss.InBandPixels} pixels, {loss.UnassessedShapes} part(s) unread: {string.Join("; ", loss.Issues)}");
            check("RV43 the check records that loss as a witness", found.Witnesses.SingleOrDefault() is { InBandPixels: 38_660 } w
                && w.Plane == planeKey && w.Content == content && found.UnassessedViews.Count == 0, $"{found.Witnesses.Count} witness(es)");
            var covered = doc.DeepClone().AsObject();
            foreach (var c in covered["planes"]![0]!["candidates"]!.AsArray())
                if (c!["visibility"] is { } seen) seen["Blockers"]!["Missing"] = "Missing bridge";
            var open = Recorded("covered", covered, out var doubt);
            check("RV44 the same view with a missing bridge across the sightline stays uncertain", doubt is { Assessed: false, VisibleHiding: false }
                && open.Witnesses.Count == 0 && open.UnassessedViews.Single().Reason.Contains("Missing bridge"), string.Join("; ", doubt.Issues));
        }
        finally { root.Delete(true); }
    }
}
