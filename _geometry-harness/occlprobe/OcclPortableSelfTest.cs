using System.Text;
using Mutagen.Bethesda.Plugins;

static class OcclPortableSelfTest
{
    internal static void Run(string dir, string source, OcclDirectedBinding binding, OcclDirectedPairResult pair,
        OcclDirectedMeasurement measurement, Action<string, bool, string> check)
    {
        bool Refuses(Action act) { try { act(); return false; } catch (Exception ex) when (ex is IOException or InvalidDataException) { return true; } }
        string folder = Path.Combine(dir, "portable"), destination = Path.Combine(folder, "resume.work.jsonl");
        var files = OcclDirectedCheckpoint.Export(source, destination, binding);
        var saved = OcclDirectedCheckpoint.Read(destination, binding);
        var copied = saved.Measurements[measurement.ViewId];
        check("PC1 portable export keeps committed pairs and exact report identity", saved.Pairs.Single().Id == pair.Id
            && copied.ReportSha256 == measurement.ReportSha256 && copied.ReportPath.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && files.Count == 2 && OcclRenderEvidence.ReadFile(copied.ReportPath, copied.ReportSha256).Sha256 == measurement.ReportSha256,
            "checkpoint and report bytes, not a re-scored approximation");
        string relocated = Path.Combine(dir, "relocated");
        foreach (string file in files)
        {
            string to = Path.Combine(relocated, Path.GetRelativePath(folder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Copy(file, to);
        }
        var moved = OcclDirectedCheckpoint.Read(Path.Combine(relocated, Path.GetFileName(destination)), binding);
        var movedReport = moved.Measurements[measurement.ViewId];
        byte[] sourceBytes = File.ReadAllBytes(measurement.ReportPath);
        try
        {
            File.WriteAllText(measurement.ReportPath, "changed source report");
            check("PC2 relocated package reads its own copied report after the original changes",
                movedReport.ReportPath.StartsWith(relocated + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && OcclRenderEvidence.ReadFile(movedReport.ReportPath, movedReport.ReportSha256).Sha256 == measurement.ReportSha256,
                "no dependency on original run folder");
            string invalid = Path.Combine(dir, "bad-export.work.jsonl");
            check("PC3 changed source bytes invalidate an attempted export", Refuses(() => OcclDirectedCheckpoint.Export(source, invalid, binding))
                && Refuses(() => OcclDirectedCheckpoint.Read(invalid, binding)), "the failed copy cannot be resumed");
        }
        finally { File.WriteAllBytes(measurement.ReportPath, sourceBytes); }
        Projection(dir, source, binding, pair, measurement, check);
        string escape = Path.Combine(dir, "escaping.work.jsonl");
        using (var writer = new OcclDirectedCheckpoint(escape, binding))
        { writer.Inventory(saved.Inventory!); writer.Pair(pair); writer.Measurement(measurement with { ReportPath = "../outside-planes.json" }); }
        check("PC4 portable report paths cannot escape the package", Refuses(() => OcclDirectedCheckpoint.Read(escape, binding)), "relative path containment");
        check("PC5 export refuses existing destinations and changed builds", Refuses(() => OcclDirectedCheckpoint.Export(source, destination, binding))
            && Refuses(() => OcclDirectedCheckpoint.Read(destination, binding with { Build = "changed" })), "no overwrite or identity relaxation");
        string cancelledPath = Path.Combine(dir, "cancelled-export.work.jsonl"); bool cancelled = false;
        try { OcclDirectedCheckpoint.Export(source, cancelledPath, binding, new CancellationToken(true)); }
        catch (OperationCanceledException) { cancelled = true; }
        check("PC6 cancelled export publishes no checkpoint", cancelled && !File.Exists(cancelledPath), "cancel before copying");
        File.WriteAllBytes(movedReport.ReportPath, Encoding.UTF8.GetBytes("{\"changed\":true}"));
        check("PC7 a changed bundled report still fails its measurement hash", Refuses(() => OcclRenderEvidence.ReadFile(movedReport.ReportPath, movedReport.ReportSha256)),
            "portable does not mean trusted without revalidation");

        string sharedReport = Path.Combine(dir, "shared-planes.json");
        var shared = SkyWright.Engine.OcclusionInputs.Publish(sharedReport, new { complete = false }, new { verified = true });
        File.WriteAllText(sharedReport, System.Text.Json.JsonSerializer.Serialize(new
            { depthScene = shared, appearance = new { measurementMode = new { } } }));
        string digest = OcclRenderEvidence.ReadFile(sharedReport, null).Sha256;
        string newSource = Path.Combine(dir, "shared-source.work.jsonl");
        using (var writer = new OcclDirectedCheckpoint(newSource, binding))
        {
            writer.Inventory(saved.Inventory!);
            writer.Pair(pair);
            writer.Measurement(measurement with { ReportPath = sharedReport, ReportSha256 = digest });
        }
        string target = Path.Combine(folder, "shared.work.jsonl");
        var exported = OcclDirectedCheckpoint.Export(newSource, target, binding);
        var result = OcclDirectedCheckpoint.Read(target, binding).Measurements[measurement.ViewId];
        string sibling = exported.Single(f => f.EndsWith(SkyWright.Engine.OcclusionInputs.Suffix, StringComparison.Ordinal));
        File.Delete(Path.Combine(dir, Path.GetFileName(sibling)));
        var loaded = OcclRenderEvidence.ReadFile(result.ReportPath, digest);
        check("PC12 the portable checkpoint owns its shared inputs", exported.Count == 3
            && loaded.Document["appearance"]!["measurementMode"]!["depthInputs"]!["verified"]!.GetValue<bool>(),
            "read without access to the source inputs");
        File.Delete(sibling);
        check("PC13 a missing shared input refuses", Refuses(() => OcclRenderEvidence.ReadFile(result.ReportPath, digest)),
            "every referenced file travels with its report");
    }

    /// <summary>One measured view taken through the check's own projection: a worklist of that one pair, its checkpoint and
    /// its report, as a finished search leaves them.</summary>
    internal static HarnessShared.OcclusionCheckReport Project(string stem, OcclRenderPlan plan, string reportPath,
        string reportSha256, SkyWright.Engine.OcclusionPixelResult score)
    {
        FormKey Key(string key) => FormKey.Factory(key);
        var binding = new OcclDirectedBinding("schema", "configuration", "request", "rule", "build", "camera", "state", "renderer");
        var inventory = new OcclDirectedInventory(new[] { new OcclDirectedPlane(Key(plan.Plane), Key(plan.Worldspace), plan.AnchorCell,
            new[] { Key(plan.Subject) }, null) });
        var work = OcclDirectedOrder.Enumerate(inventory.Planes).Single();
        var view = new OcclDirectedViewResult(binding.CameraPolicy + "/" + work.Id + "/0", "Candidate", "recorded eye", plan.AnchorCell, plan.Worldspace,
            new[] { plan.Eye.X, plan.Eye.Y, plan.Eye.Z }, new[] { plan.Look.X, plan.Look.Y, plan.Look.Z }, plan.Shot.Fov, "plane mod", "content mod", false);
        var pair = new OcclDirectedPairResult(0, work.Id, plan.Plane, plan.Subject, "render-candidate", null, new[] { view });
        string checkpoint = stem + ".work.jsonl", search = stem + ".search.json", output = stem + ".json";
        using (var writer = new OcclDirectedCheckpoint(checkpoint, binding))
        { writer.Inventory(inventory); writer.Pair(pair); writer.Measurement(new(view.Id, reportPath, reportSha256)); }
        WriteSearch(search, checkpoint, binding, pair, new(view.Id, pair.Id, view.Cell, reportPath, reportSha256, score, "fixture-depth", null, false, plan.Cell));
        var report = OcclCheck.FromSearch(output, search, new[] { "Selected.esp" }, Array.Empty<string>(), new(), true,
            System.Diagnostics.Stopwatch.StartNew());
        report.Validate(output);
        return report;
    }

    static void WriteSearch(string search, string checkpoint, OcclDirectedBinding binding, OcclDirectedPairResult pair, OcclMeasuredView measured)
        => OcclAudit.WriteDocument(search, new { schema = "occlprobe/directed-measured/2", binding,
            configuration = HarnessShared.ConfigurationIdentity.Compute("fixture", Array.Empty<HarnessShared.ConfigPlugin>(),
                Array.Empty<HarnessShared.ConfigProvider>(), Array.Empty<HarnessShared.ConfigOverlay>(), "load-time", "baseline"),
            checkpoint, stop = "finite search completed", phase = "views", measurement = new { views = new[] { measured } },
            coverage = new { recordInventoryKnown = true, potentialPairs = 1, completedPairs = 1, notAttempted = 0,
                geometrySearchFinished = true, candidateViews = 1, pendingViews = 0, counts = new Dictionary<string, int> { [pair.Status] = 1 },
                unknownRecords = Array.Empty<string>(), missingDependencies = Array.Empty<string>() } });

    static void Projection(string dir, string checkpoint, OcclDirectedBinding binding, OcclDirectedPairResult pair,
        OcclDirectedMeasurement measured, Action<string, bool, string> check)
    {
        var view = pair.Views.Single();
        string search = Path.Combine(dir, "projection.search.json"), output = Path.Combine(dir, "projection.json");
        var score = new SkyWright.Engine.OcclusionPixelResult(true, 1, 1, 10, 1, 1, 0, Array.Empty<string>());
        WriteSearch(search, checkpoint, binding, pair, new(view.Id, pair.Id, view.Cell, measured.ReportPath,
            measured.ReportSha256, score, "fixture-depth", null, false, "000FFF:Camera.esp"));
        var report = OcclCheck.FromSearch(output, search, new[] { "Selected.esp" }, Array.Empty<string>(), new(), true,
            System.Diagnostics.Stopwatch.StartNew());
        report.Validate(output);
        var refusedSearch = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(search))!;
        refusedSearch["measurement"]!["views"] = System.Text.Json.JsonSerializer.SerializeToNode(new[] {
            OcclDirectedRenderer.PlanRefusal(pair, view, "no unique camera cell") });
        string refusedPath = Path.Combine(dir, "projection-refused.search.json");
        File.WriteAllText(refusedPath, refusedSearch.ToJsonString());
        bool refusalKept = false;
        try
        {
            var refusal = OcclCheck.FromSearch(Path.Combine(dir, "projection-refused.json"), refusedPath,
                new[] { "Selected.esp" }, Array.Empty<string>(), new(), true, System.Diagnostics.Stopwatch.StartNew());
            refusalKept = refusal.Witnesses.Count == 0 && refusal.UnassessedViews.Any(v => v.ViewId == view.Id);
        }
        catch (InvalidDataException) { }
        check("PC9 a refused camera preserves the full check and its unassessed view", refusalKept, "same completed pair identity");
        var mixedViews = new[] { view, view with { Id = view.Id + "/station", Disposition = "StationUnassessed", Reason = "unread floor" },
            view with { Id = view.Id + "/owner", Disposition = "AttributionUnassessed", Reason = "unread owner" } };
        var mixedPair = pair with { Views = mixedViews, Status = OcclDirectedProgress.Status(null, mixedViews) };
        string mixedCheckpoint = Path.Combine(dir, "mixed.work.jsonl");
        using (var writer = new OcclDirectedCheckpoint(mixedCheckpoint, binding))
        { writer.Inventory(OcclDirectedCheckpoint.Read(checkpoint, binding).Inventory!); writer.Pair(mixedPair); writer.Measurement(measured); }
        var mixedSearch = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(search))!;
        mixedSearch["checkpoint"] = mixedCheckpoint;
        mixedSearch["coverage"]!["counts"] = System.Text.Json.JsonSerializer.SerializeToNode(new Dictionary<string, int> { [mixedPair.Status] = 1 });
        mixedSearch["coverage"]!["excludedBoundsPairs"] = 5;
        string mixedPath = Path.Combine(dir, "projection-mixed.search.json"), mixedOutput = Path.Combine(dir, "projection-mixed.json");
        File.WriteAllText(mixedPath, mixedSearch.ToJsonString());
        var mixedReport = OcclCheck.FromSearch(mixedOutput, mixedPath, new[] { "Selected.esp" }, Array.Empty<string>(), new(), true,
            System.Diagnostics.Stopwatch.StartNew());
        mixedReport.Validate(mixedOutput);
        check("PC10 a candidate cannot hide unassessed station and attribution views", mixedReport.Coverage.UnassessedPairs == 1
            && mixedReport.Witnesses.Count == 1 && mixedReport.UnassessedViews.Count == 2
            && mixedReport.UnassessedViews.Select(v => v.ViewId).ToHashSet().SetEquals(mixedViews.Skip(1).Select(v => v.Id)),
            "one mixed pair, one measured witness, two explicit unknown views");
        check("PC11 the report carries the pairs the content reach left out", mixedReport.PairsBeyondReach == 5,
            $"carried {mixedReport.PairsBeyondReach?.ToString() ?? "nothing"}, the search listed 5 and visited none beyond it");
        string changedSearch = Path.Combine(dir, "projection-changed.search.json");
        File.WriteAllText(changedSearch, File.ReadAllText(search).Replace("\"completedPairs\": 1", "\"completedPairs\": 2"));
        bool badSummary = false;
        try { OcclCheck.FromSearch(Path.Combine(dir, "projection-changed.json"), changedSearch, new[] { "Selected.esp" },
            Array.Empty<string>(), new(), true, System.Diagnostics.Stopwatch.StartNew()); }
        catch (InvalidDataException ex) { badSummary = ex.Message.Contains("summary differs", StringComparison.Ordinal); }
        check("PC8 compact summaries are checked against all committed pair counts", badSummary,
            "a summary cannot omit unknown work or invent completed coverage");
        var witness = report.Witnesses.SingleOrDefault();
        check("OC14 one positive pixel and the exact observer camera survive result projection", witness is not null && witness.InBandPixels == 1
            && witness.NativePixels == 10 && witness.PixelPolicy == SkyWright.Engine.OcclusionPixelScore.Policy
            && witness.Plane == pair.Plane && witness.Content == pair.Content && witness.ViewId == view.Id
            && witness.Cell == "000FFF:Camera.esp" && witness.Worldspace == view.Worldspace && witness.Eye.SequenceEqual(view.Eye!)
            && witness.LookAt.SequenceEqual(view.LookAt!) && witness.Fov == view.Fov && witness.PlaneMod == view.PlaneMod
            && witness.ContentMod == view.ContentMod && report.Artifacts.Any(a => a.Kind == "report" && a.Path == witness.Report),
            "projection does not threshold, move or re-score a measurement");
        if (witness is null) return;
        bool Refuses(HarnessShared.OcclusionCheckReport bad)
        { try { bad.Validate(output); return false; } catch (InvalidDataException) { return true; } }
        check("OC15 a malformed witness camera cannot become a click-through pose", Refuses(report with
            { Witnesses = new[] { witness with { Eye = new[] { float.NaN, 0, 0 } } } }), "finite exact camera");
        check("OC16 a witness cannot outnumber the completed measurements", Refuses(report with
            { Coverage = report.Coverage with { CandidateViews = 0, MeasuredViews = 0 } }), "consistent coverage accounting");
    }
}
