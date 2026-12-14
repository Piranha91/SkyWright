using Mutagen.Bethesda.Plugins;
using SkyWright.Core;

namespace SkyWright.Engine;

public enum WingRoofState { Crossing, NoCrossing, Absent, NotMeasured }

public sealed record WingRoofSample(string Placement, Vec3 Origin, Vec3 Rotation, float Scale, WingRoofState State,
    long? CrossingPairs, long? AlternateCrossingPairs, double[]? EnvelopeMin, double[]? EnvelopeMax);

public sealed record WingRoofReading(string Site, string Actor, string Roof, WingRoofState State, string Reason,
    string? RoofPlugin = null, int WingTriangles = 0, int RoofTriangles = 0, MeshContactEvidenceValue? Contact = null, long? AlternateCrossingPairs = null,
    IReadOnlyList<WingRoofSample>? Samples = null)
{
    public string Summary => State switch
    {
        WingRoofState.Crossing => $"Wing crosses roof in the ground combat idle preview ({Roof}, {RoofPlugin}).",
        WingRoofState.Absent => "The selected roof is absent from this scene.",
        _ => "Wing and roof not measured."
    };

    // A zero belongs to a sampled pose. Even the centered Whiterun pose missed the recorded clip.
    internal WingRoofReading ForReport() => State != WingRoofState.NoCrossing ? this : this with
    {
        State = WingRoofState.NotMeasured,
        Reason = "The centered pose missed recorded clipping at Whiterun, so zero crossings cannot establish wing clearance.",
        Contact = null,
        AlternateCrossingPairs = null
    };
}

public static class DragonWingRoof
{
    public const string DefaultSite = "10D8C4:Skyrim.esm", DefaultRoof = "00FCDC:SurWR.esp", Actor = "01CA03:Skyrim.esm";
    const string Body = @"meshes\actors\dragon\character assets\dragon.nif",
        Skeleton = @"meshes\actors\dragon\character assets\skeleton.nif",
        Shack = @"meshes\architecture\whiterun\wrbuildings\wrhouseshack02.nif";
    internal const string AnimationRig = @"meshes\actors\dragon\character assets\skeleton.hkx",
        Idle = @"meshes\actors\dragon\animations\ground_combatidle.hkx";
    internal const string Pose = "The preview uses the first frame of the ground combat idle, upright at the marker heading and the dragon's nominal scale.";
    // Anatomical labels and roof facets were reviewed on these exact meshes. Unreviewed
    // replacements can change the meaning of shape names and bone weights.
    internal static readonly IReadOnlyDictionary<string, string> Reviewed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [Body] = "380F0FB239480C0BB834F104F4D6DEE0FC5F4824B49F8390852FADB34341BE09",
        [Skeleton] = "F987930B4F768A6FB3F4E81D60363D7AC7B6D945800C4D0A6F0761C4A7634DE1",
        [AnimationRig] = "633A7E782AAE07B1FF1C63E3892BD94C037929329422C2628D3FC86421557460",
        [Idle] = "64D273C56BC67DD9BBF762873ECBE02AF5F9F966D533BF59C2530B9CA0A96542",
        [Shack] = "4346BEE97B5014759618BA464DF950588233C77218082BA04292AB20D34AEEC4"
    };

    internal static WingRoofReading Read(string siteKey, string roofKey, WorldRead world, IReadOnlyList<DragonSite> sites,
        IReadOnlyList<DragonType> dragons, bool roofIsStatic, Func<FormKey, EnableResolution> enabled, Func<string, (byte[]? Bytes, DragonAsset Asset)> asset,
        CancellationToken cancellationToken)
    {
        var siteId = FormKey.Factory(siteKey); var roofId = FormKey.Factory(roofKey);
        var result = new WingRoofReading(siteId.ToString(), Actor, roofId.ToString(), WingRoofState.NotMeasured, "");
        var roof = world.Lookup(roofId);
        if (roof is null || roof.Deleted) return result with { State = WingRoofState.Absent, Reason = "This load order has no undeleted placement for the selected roof." };
        result = result with { RoofPlugin = roof.PluginName };
        var site = sites.FirstOrDefault(s => s.Reference.Equals(result.Site, StringComparison.OrdinalIgnoreCase));
        if (site is not { Kind: "Ground landing", Availability: "Enabled at load", Position: { } pos, Rotation: { } rot, Worldspace: not null })
            return result with { Reason = "An enabled exterior ground landing marker is required." };
        if (roof.Ref is not { Base: { } baseId } r || world.Base(baseId) is not { Model: { } model })
            return result with { Reason = "The selected reference has no readable model or placement." };
        if (!roofIsStatic) return result with { Reason = "The roof needs an undeleted static base in this load order." };
        if (world.ReferenceHolders(roofId).Any(h => h.Duplicate) || world.ReferenceHolders(siteId).Any(h => h.Duplicate))
            return result with { Reason = "A plugin contains duplicate placements for this check." };
        var cell = world.AllCells.FirstOrDefault(c => c.Cell == roof.Cell);
        if (cell is null || !cell.Interior && cell.Worldspace is null) return result with { Reason = "The roof's worldspace is unknown." };
        if (cell.Interior || cell.Worldspace?.ToString() != site.Worldspace)
            return result with { State = WingRoofState.Absent, Reason = "The roof and ground marker are in different spaces." };
        var availability = enabled(roofId);
        if (!availability.Resolved) return result with { Reason = "The roof's enable parent could not be resolved." };
        if (!availability.Enabled) return result with { State = WingRoofState.Absent, Reason = "The roof is disabled at load." };
        var ordinary = dragons.Where(d => d.Actor.ToString() == Actor).ToArray();
        if (ordinary is not [{ Female: false, BodyModels.Count: 1, Skeleton: { } skeleton, NominalScale: > 0 } dragon]
            || dragon.Race?.ToString() != "012E82:Skyrim.esm" || dragon.TemplatePath.Count != 1) return result with { Reason = "The fire dragon's skin, race or scale is outside the reviewed setup." };
        if (!float.IsFinite(r.Scale) || r.Scale <= 0) return result with { Reason = "The selected roof has an invalid scale." };
        byte[] Checked(string path, string expected)
        {
            path = DragonLandingScan.MeshPath(path);
            if (!path.Equals(expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"The asset {path} has no reviewed wing or roof mapping.");
            var source = asset(path);
            if (source.Bytes is null || source.Asset.Sha256 != Reviewed[expected])
                throw new InvalidDataException($"The asset {path} is missing or differs from the reviewed version.");
            return source.Bytes;
        }
        try
        {
            var wings = DragonWingRoofGeometry.Wings(Checked(dragon.BodyModels[0], Body), Checked(skeleton, Skeleton), Checked(AnimationRig, AnimationRig), Checked(Idle, Idle));
            var cover = DragonWingRoofGeometry.Roof(Checked(model, Shack));
            var obstacle = new PairFrame.Member(cover, r.Position, r.Rotation, r.Scale);
            var at = new PairFrame.Member(wings.Primary, pos, new(0, 0, rot.Z), dragon.NominalScale!.Value);
            WingRoofReading Both(PairFrame.Member placement)
            {
                var first = Measure(result, placement, obstacle, cancellationToken);
                var second = Measure(result, placement with { Model = wings.Alternate }, obstacle, cancellationToken);
                if (first.State != second.State) return result with { Reason = "The two skin weight sources give different crossing results." };
                return first with { AlternateCrossingPairs = second.Contact?.CrossingPairs };
            }
            var trials = new List<(string Label, PairFrame.Member At)> { ("Centered on the marker", at) };
            if (RecordedPlacementsApply(site, dragon.NominalScale.Value))
                trials.AddRange(WhiterunSamples.Select(sample => (sample.Label, at with { Pos = sample.Origin })));
            var readings = trials.Select(t => (t.Label, t.At, Reading: Both(t.At))).ToArray();
            return SelectReading(readings);
        }
        catch (InvalidDataException ex) { return result with { Reason = ex.Message }; }
    }

    internal static WingRoofReading SelectReading(IReadOnlyList<(string Label, PairFrame.Member At, WingRoofReading Reading)> readings)
    {
        var selected = readings.FirstOrDefault(t => t.Reading.State == WingRoofState.Crossing);
        if (selected.Reading is null)
            selected = readings.FirstOrDefault(t => t.Reading.State == WingRoofState.NotMeasured);
        if (selected.Reading is null) selected = readings[0];
        var result = selected.Reading with
        {
            Reason = selected.Label + ". " + selected.Reading.Reason,
            Samples = readings.Select(t => new WingRoofSample(t.Label, t.At.Pos, t.At.Rot, t.At.Scale, t.Reading.State,
                t.Reading.Contact?.CrossingPairs, t.Reading.AlternateCrossingPairs, t.Reading.Contact?.EnvelopeMin, t.Reading.Contact?.EnvelopeMax)).ToArray()
        };
        return result.ForReport();
    }

    // Grounded XYZ samples from the Whiterun recording (city4), in capture order.
    // This fixture supplies positions only. The crossing is recomputed against each
    // load order's winning reference and both skin surfaces. Never replay on a moved site.
    static readonly (string Label, Vec3 Origin)[] WhiterunSamples =
    [
        ("Recorded Whiterun landing, frame 3269", new(23670.2109375f, -9633.82421875f, -3374.18212890625f)),
        ("Recorded Whiterun landing, frame 3306", new(23670.490234375f, -9633.20703125f, -3368.51025390625f)),
        ("Recorded Whiterun landing, frame 3346", new(23647.740234375f, -9675.0341796875f, -3349.92724609375f))
    ];

    internal static bool RecordedPlacementsApply(DragonSite site, float scale) =>
        site.Reference == DefaultSite && site.Base == "0138C0:Skyrim.esm" && site.Worldspace == "01A26F:Skyrim.esm"
        && site.Position == new Vec3(23699.916015625f, -9630.177734375f, -3425.526123046875f)
        && site.Rotation == new Vec3(0, 0, 1.9831902980804443f) && site.MarkerScale == 1 && scale == 1;

    internal static WingRoofReading Measure(WingRoofReading result, PairFrame.Member wing, PairFrame.Member roof, CancellationToken ct)
    {
        var a = SpatialOverlap.TransformSoup(wing.Model, wing.Pos, wing.Rot, wing.Scale);
        var b = SpatialOverlap.TransformSoup(roof.Model, roof.Pos, roof.Rot, roof.Scale);
        var contact = MeshIntersection.MeasureContactEvidencePlaced(a, wing, b, roof, cancellationToken: ct);
        ct.ThrowIfCancellationRequested();
        if (contact.Value is not { } value) return result with { State = WingRoofState.NotMeasured, Reason = contact.Reason ?? "The surface comparison did not finish." };
        return result with { State = value.CrossingPairs > 0 ? WingRoofState.Crossing : WingRoofState.NoCrossing,
            Reason = Pose, WingTriangles = a.TriangleCount, RoofTriangles = b.TriangleCount, Contact = value };
    }
}
