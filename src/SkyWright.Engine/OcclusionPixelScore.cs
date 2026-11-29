namespace SkyWright.Engine;

/// <summary>The sealed scorer's central rows of a 1200-square measurement, not a resolution-independent threshold.</summary>
public sealed record OcclusionBandCount(string Policy, int? InBandPixels, string? Issue)
{
    public bool Assessed => Issue is null && InBandPixels is not null;
}
public sealed record OcclusionPixelRow(string Id, bool PredictedCulled, ShapeVisibility? Visibility);
public sealed record OcclusionPixelResult(bool Assessed, long InBandPixels, long WholeRasterPixels,
    long NativePixels, int LargestShapeInBandPixels, int VisibleShapes, int UnassessedShapes, IReadOnlyList<string> Issues)
{
    public bool VisibleHiding => Assessed && InBandPixels > 0;
}

/// <summary>The production owner of the established planeassess/occlscore.py pixel score. That script remains
/// a development oracle. Shape visibility still belongs to ShapeVisibility.Compare; this owner selects the same
/// central rows as the frozen green-mask scorer. Counts are summed per shape, not a union of screen pixels.</summary>
public static class OcclusionPixelScore
{
    public const string Policy = "occlusion-visible-band/1";
    public const int Width = 1200, Height = 1200, FirstRow = 262, EndRow = 938;
    public const double NativePerRaster = 10.24;

    public static OcclusionBandCount FromDepth(ReadOnlySpan<float> isolated, ReadOnlySpan<float> scene,
        int width, int height, ShapeVisibility whole)
    {
        if (width != Width || height != Height || isolated.Length != Width * Height || scene.Length != isolated.Length)
            return new(Policy, null, "the frozen visibility band requires two 1200 by 1200 depth buffers");
        if (!whole.Assessed) return new(Policy, null, whole.Issue);
        // PNG masks flip the renderer's row order. Keep that transform explicit even though this band's
        // symmetric endpoints happen to select the same rows in both coordinate conventions.
        int start = (height - EndRow) * width, length = (EndRow - FirstRow) * width;
        var band = ShapeVisibility.Compare(isolated.Slice(start, length), scene.Slice(start, length));
        if (!band.Assessed || band.VisiblePixels > whole.VisiblePixels)
            return new(Policy, null, band.Issue ?? "the band's visible count exceeds its whole-frame count");
        return new(Policy, band.VisiblePixels, null);
    }

    /// <summary>A validated zero-visible GPU result proves zero in every subregion without a readback.</summary>
    public static OcclusionBandCount Zero(ShapeVisibility whole, int width, int height)
        => width == Width && height == Height && whole.Assessed && whole.VisiblePixels == 0
            && whole.RasterPixels >= 0 && whole.HiddenPixels == whole.RasterPixels
                ? new(Policy, 0, null) : new(Policy, null, "a zero-band shortcut needs a validated zero-visible 1200-square frame");

    public static OcclusionPixelResult Score(IEnumerable<OcclusionPixelRow> rows, bool sceneComplete)
    {
        long band = 0, raster = 0; int largest = 0, visible = 0, unknown = 0;
        var issues = new List<string>(); var ids = new HashSet<string>(StringComparer.Ordinal);
        if (!sceneComplete) issues.Add("the rendered blocker population or its inputs are incomplete");
        foreach (var row in rows)
        {
            if (!ids.Add(row.Id)) { unknown++; issues.Add("a shape occurs more than once in this plane's score"); continue; }
            if (!row.PredictedCulled) continue;
            var v = row.Visibility;
            if (v is not { Assessed: true } || v.RasterPixels < 0 || v.VisiblePixels < 0
                || v.HiddenPixels < 0 || (long)v.VisiblePixels + v.HiddenPixels != v.RasterPixels)
            { unknown++; issues.Add(v?.Issue ?? "a predicted-culled shape has no valid visibility measurement"); continue; }
            if (v.VisiblePixels == 0) continue;
            if (v.Band is not { Assessed: true, Policy: Policy, InBandPixels: { } count } || count < 0 || count > v.VisiblePixels)
            { unknown++; issues.Add(v.Band?.Issue ?? "a visible predicted-culled shape has no valid in-band count"); continue; }
            band += count; raster += v.VisiblePixels; largest = Math.Max(largest, count); visible++;
        }
        return new(issues.Count == 0, band, raster, checked((long)Math.Round(band * NativePerRaster)), largest,
            visible, unknown, issues.Distinct(StringComparer.Ordinal).ToArray());
    }
}
