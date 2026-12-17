namespace ViewProbe;

/// <summary>
/// The depth-measurement mode (--depth-measurement): a --planes-report run that keeps the measurement and drops the
/// appearance work around it.
///
/// What the measurement reads is two depth buffers (the whole scene, and each assessed shape drawn alone). The only
/// texture input to either is the diffuse alpha of a shape drawn with the alpha test: basic.frag discards a fragment
/// whose diffuse alpha is under the threshold, and that changes the depth written behind foliage and cut-outs. Every
/// other texture (normal maps, the terrain base and paint layers, the water noise, the snow coverings) only colours
/// the frame. So the mode loads a static shape's diffuse exactly when that shape has the alpha test, and nothing else;
/// and it writes a shape's evidence mask only when the shape has visible pixels, because the scorer opens no other.
/// </summary>
public sealed class DepthMeasurement
{
    public const string Flag = "--depth-measurement";
    public const string KeepAllMasksFlag = "--keep-all-masks";
    public const string VisibleBandFlag = "--occlusion-band-counts";
    public const string MeasureSelectionFlag = "--planes-measure-selection";
    public const string ReportOnlyFlag = "--occlusion-report-only";
    public const string Name = "depth-measurement";

    public bool KeepAllMasks { get; init; }
    public bool ReportOnly { get; init; }
    string MaskPolicy => ReportOnly ? "none" : KeepAllMasks ? "all" : "visible-only";
    public bool VisibleBand { get; init; }
    internal PlanesReportSelection? MeasurementSelection { get; init; }
    internal DepthInputs? Inputs { get; set; }
    object? measurementScope;

    internal static object PublishInputs(string report, object? scene, DepthMeasurement? measurement)
    {
        if (scene is null || measurement?.Inputs is not { } inputs)
            throw new CaptureRefusal("The occlusion view is missing its scene or depth inputs. No report was written.");
        return SkyWright.Engine.OcclusionInputs.Publish(report, scene, inputs.Report());
    }

    /// <summary>Select isolated measurements only. The state's references, planes, meshes and full-scene depth
    /// are not narrowed. Missing requested identities fail through the report-selection owner.</summary>
    internal IReadOnlySet<ShapeOcclusion>? SelectMeasurements(OcclusionState scene)
    {
        if (MeasurementSelection is null) return null;
        var projection = MeasurementSelection.Apply(scene.Refs, scene.Planes, measurementLimited: true);
        if (projection.Refusal is { } refusal) Inputs?.Unmodelled(refusal);
        var planes = projection.Planes.ToHashSet();
        var selected = projection.Refs.SelectMany(r => r.Parts)
            .Where(s => s.Issue is null && s.CulledBy.Any(planes.Contains)).ToHashSet();
        int eligible = scene.Refs.Sum(r => r.Parts.Count(s => s.Culled && s.Issue is null));
        measurementScope = new
        {
            refusal = projection.Refusal, schema = "occlusion-measurement-selection/1", selectionSha256 = MeasurementSelection.Sha256,
            planes = projection.Planes.Select(p => p.Key.ToString()).ToArray(),
            subjects = projection.Refs.Select(r => r.Ref.RefKey.ToString()).ToArray(),
            sceneEligibleShapes = eligible, selectedShapes = selected.Count, omittedShapes = eligible - selected.Count,
            scope = "only named subjects culled by named planes receive isolated draws; the complete renderer scene remains the blocker population; omitted measurements are unassessed and visible counters cover measured shapes only"
        };
        return selected;
    }

    /// <summary>--occlusion-query: shapes are counted on the GPU (OcclusionQuery.cs); only shapes with visible pixels,
    /// or every shape under --keep-all-masks, are read back, hashed and compared on the CPU as well.</summary>
    public bool OcclusionQuery { get; init; }

    /// <summary>The per-view conversion check (sampled scene depth against ReadPixels, bit for bit).</summary>
    public int ConversionPixels { get; set; }
    public int ConversionMismatches { get; set; }
    /// <summary>Shapes counted by the query, and of those the ones read back and checked on the CPU.</summary>
    public int QueriedShapes { get; set; }
    public int CpuCheckedShapes { get; set; }

    /// <summary>Whether a shape the query counted is also read back, hashed and compared on the CPU.</summary>
    public static bool ReadsBack(DepthMeasurement? mode, int queriedVisiblePixels) =>
        mode is null || !mode.OcclusionQuery || mode.KeepAllMasks || queriedVisiblePixels > 0;

    /// <summary>Alpha-tested diffuses this shot kept: game path to the resolved file's size in bytes (0 when unresolved).</summary>
    public SortedDictionary<string, long> KeptDiffuse { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a static shape's diffuse is loaded: only when the renderer will alpha-test it.</summary>
    public static bool KeepsDiffuse(bool hasAlphaTest) => hasAlphaTest;

    /// <summary>Whether an assessed shape's evidence mask is built and written.</summary>
    public static bool WritesMask(DepthMeasurement? mode, int visiblePixels) =>
        mode is null || (!mode.ReportOnly && (mode.KeepAllMasks || visiblePixels > 0));

    public void NoteKept(string gamePath, string? diskPath)
    {
        if (KeptDiffuse.ContainsKey(gamePath)) return;
        long bytes = 0;
        try { if (diskPath is not null && File.Exists(diskPath)) bytes = new FileInfo(diskPath).Length; }
        catch (IOException) { }
        KeptDiffuse[gamePath] = bytes;
    }

    public object ReportEntry()
    {
        object entry = OcclusionQuery ? new
        {
            name = Name,
            masks = MaskPolicy,
            keptDiffuse = "alpha-tested shapes only",
            alphaTestedDiffuse = new { textures = KeptDiffuse.Count, fileBytes = KeptDiffuse.Values.Sum() },
            occlusionQuery = new
            {
                isolatedDepthHashed = KeepAllMasks ? "all shapes" : "shapes with visible pixels only; isolatedDepthSha256 is null for the others",
                counts = "RasterPixels and VisiblePixels counted on the GPU for every shape; checked against the CPU compare wherever the depth is read back",
                conversionCheck = new { pixels = ConversionPixels, mismatches = ConversionMismatches },
                shapes = new { queried = QueriedShapes, cpuChecked = CpuCheckedShapes },
            },
        }
        : new
        {
            name = Name,
            masks = MaskPolicy,
            keptDiffuse = "alpha-tested shapes only",
            alphaTestedDiffuse = new { textures = KeptDiffuse.Count, fileBytes = KeptDiffuse.Values.Sum() },
        };
        if (!VisibleBand && measurementScope is null) return entry;
        var fields = entry.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(entry), StringComparer.Ordinal);
        if (VisibleBand) fields["visibleBand"] = new { policy = SkyWright.Engine.OcclusionPixelScore.Policy,
            width = SkyWright.Engine.OcclusionPixelScore.Width, height = SkyWright.Engine.OcclusionPixelScore.Height,
            firstRow = SkyWright.Engine.OcclusionPixelScore.FirstRow, endRow = SkyWright.Engine.OcclusionPixelScore.EndRow,
            nativePerRaster = SkyWright.Engine.OcclusionPixelScore.NativePerRaster,
            coordinates = "top-origin rows, first inclusive and end exclusive; identical to the frozen green-mask scorer" };
        if (measurementScope is not null) fields["measurementSelection"] = measurementScope;
        if (VisibleBand && !ReportOnly) fields["depthInputs"] = Inputs?.Report();
        return fields;
    }

    /// <summary>The report's `appearance` block under the mode; it carries the mode's identity (`measurementMode`).</summary>
    public object Appearance() => new
    {
        status = "unassessed",
        reasonCode = "depth_measurement_mode",
        mode = Name,
        measurementMode = ReportEntry(),
        reason = ReportOnly ? "Only depth and visibility were measured. No frame, masks or raw depth file were saved."
               : "Depth-measurement mode: the frame is lit without textures except the diffuse of alpha-tested shapes; "
               + "normal maps, terrain textures, terrain paint layers (roads), water noise and snow coverings are not drawn. "
               + "Placed NPCs keep their own textures. The depth buffers the visibility measurement reads are unaffected.",
    };

    /// <summary>Known answers for the two rules. Needs no MO2 instance, no game and no GL context.</summary>
    public static int SelfTest()
    {
        int failed = 0, n = 0;
        void Check(string name, bool got, bool want)
        {
            n++;
            if (got != want) failed++;
            Console.WriteLine($"{(got == want ? "ok  " : "FAIL")} {name} (got {got})");
        }
        Check("an alpha-tested shape keeps its diffuse", KeepsDiffuse(true), true);
        Check("a shape without the alpha test drops its diffuse", KeepsDiffuse(false), false);
        var mode = new DepthMeasurement();
        var all = new DepthMeasurement { KeepAllMasks = true };
        Check("default path: a mask for an invisible shape", WritesMask(null, 0), true);
        Check("default path: a mask for a visible shape", WritesMask(null, 5), true);
        Check("mode: no mask for an invisible shape", WritesMask(mode, 0), false);
        Check("mode: a mask for a visible shape", WritesMask(mode, 1), true);
        Check("mode with --keep-all-masks: a mask for an invisible shape", WritesMask(all, 0), true);
        var scan = new DepthMeasurement { ReportOnly = true, VisibleBand = true };
        bool refused = false;
        try { PublishInputs("", new object(), scan); }
        catch (CaptureRefusal ex) { refused = ex.Message.Contains("depth inputs"); }
        Check("report only: missing inputs refuse the view before publication", refused, true);
        Check("report only: no mask even for a visible shape", WritesMask(scan, 5), false);
        Check("report only: visible pixels still measured", ReadsBack(scan, 5), true);
        Check("report only: the report declares no masks", scan.MaskPolicy == "none", true);
        var query = new DepthMeasurement { OcclusionQuery = true };
        var queryAll = new DepthMeasurement { OcclusionQuery = true, KeepAllMasks = true };
        Check("default path: every shape read back", ReadsBack(null, 0), true);
        Check("mode without the query: every shape read back", ReadsBack(mode, 0), true);
        Check("query: a shape the query finds invisible is not read back", ReadsBack(query, 0), false);
        Check("query: a shape the query finds visible is read back", ReadsBack(query, 1), true);
        Check("query with --keep-all-masks: every shape read back", ReadsBack(queryAll, 0), true);
        // Exercise the actual PNG evidence owner, including its vertical flip, against the scalar band.
        // This is a synthetic instrument control, not evidence that a game scene is complete.
        var own = Enumerable.Repeat(1f, 1200 * 1200).ToArray();
        var scene = Enumerable.Repeat(.5f, own.Length).ToArray();
        foreach (int row in new[] { 0, 261, 262, 400, 937, 938, 1199 }) own[row * 1200 + 8] = .4f;
        own[500 * 1200 + 8] = .6f; // A real foreground blocker keeps this pixel red.
        own[600 * 1200 + 8] = .5f; // Equal depth is green.
        var whole = SkyWright.Engine.ShapeVisibility.Compare(own, scene);
        var band = SkyWright.Engine.OcclusionPixelScore.FromDepth(own, scene, 1200, 1200, whole);
        var png = MaskEvidence.EncodePng(MaskEvidence.BuildMask(own, scene), 1200, 1200);
        using var decoded = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(png);
        int green = 0;
        for (int y = 262; y < 938; y++) for (int x = 0; x < 1200; x++)
            if (decoded[x, y].G > 0) green++;
        Check("frozen PNG green band has four visible samples", green == 4, true);
        Check("scalar band equals the encoded PNG green count", band.Assessed && band.InBandPixels == green, true);
        Check("foreground blocker remains red", decoded[8, 1199 - 500].G == 0 && decoded[8, 1199 - 500].R > 0, true);
        Check("legacy mode report has no band declaration", !System.Text.Json.JsonSerializer.Serialize(mode.ReportEntry()).Contains("visibleBand"), true);
        Check("requested band identifies its frozen policy", System.Text.Json.JsonSerializer.Serialize(new DepthMeasurement { VisibleBand = true }.ReportEntry()).Contains(SkyWright.Engine.OcclusionPixelScore.Policy), true);
        DepthInputsSelfTest.Run(Check);
        RenderBaseFacts.SelfTest(Check);
        DownRayCutoutTests.Run(Check);
        DepthCoverageSelfTest.Run(Check);
        Console.WriteLine($"depth-measurement selftest: {n} cases, {failed} failed");
        return failed == 0 ? 0 : 1;
    }
}
