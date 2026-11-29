using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

static class OcclDirectedSelfTest
{
    internal static void Run(Action<string, bool, string> check)
    {
        var plane = FormKey.Factory("000800:Plane.esp");
        var content = FormKey.Factory("000801:Content.esp");
        var rule = OcclusionRule.Load(System.Text.Encoding.UTF8.GetBytes("""
            {"identity":"directed-test","minimumEyeDistance":42,"maximumAbsNormalZ":0.001,
             "frozen":false,"boxSilhouette":true,"evidence":["synthetic"]}
            """)).Rule;
        var primitive = new OcclusionPrimitive(OcclusionPrimitiveKind.PortalBox, new(2000, 2, 1000), new(0, 1000, 0), default, 1);
        OcclusionVersion P(OcclusionPrimitive p, int plugin = 2, string owner = "Plane") => new(plugin, owner, false, false,
            null, false, new(p.Position.X, p.Position.Y, p.Position.Z), p.Rotation, p.Scale, null, p);
        var c = new OcclusionVersion(1, "Content", false, false, null, false, new(200, 2000, 0), default, 1, content, null);
        var chains = new OcclusionChains(); chains.Add(plane, P(primitive)); chains.Add(content, c);
        IReadOnlyList<SphereBound>? Spheres(OcclusionVersion _) => new[] { new SphereBound(new(200, 2000, 0), 20) };
        var dry = StationRule.Classify(new DetectorModel.WaterTuple(false, false, null, null, null, null, null, null),
            null, exterior: true, fromWorldspace: "world");
        var env = new StationEnvironment(true, true, true, 0, new FloorReading(0, 0, FloorSource.Mesh, NoFloorReason.Found, false, 1),
            "cell", "world", dry);
        OcclStationValidation Good(StationPose pose) => new(true, StationRejection.None, pose.Eye, "synthetic complete station facts");
        OcclDirectedPair Run(Func<StationPose, OcclStationValidation>? validate = null, StationEnvironment? ground = null,
            OcclusionChains? input = null, Func<OcclusionVersion, IReadOnlyList<SphereBound>?>? shapes = null)
            => OcclDirectedViews.Compose(plane, content, "world", "cell", rule, input ?? chains, shapes ?? Spheres,
                (_, _) => ground ?? env, validate ?? Good, "base game");
        var normal = Run();
        check("DV1 PortalBox search has twelve accounted proposals and both sides", normal.Proposed == 12 && normal.FactsRefusal is null
            && normal.Views.Select(v => v.Pose.Side).Distinct().Count() == 2 && normal.Views.Select(v => v.Id).Distinct().Count() == 12,
            $"proposed {normal.Proposed}");
        check("DV2 directed gaze targets content XY and stays level at the floor eye", normal.Views.All(v =>
            v.Pose.LookAt == new Vector3(200, 2000, StationRule.EyeHeight) && v.Pose.Eye.Z == StationRule.EyeHeight), "target, not plane centre");
        check("DV3 supported synthetic witness reaches the attribution owner", normal.Candidates > 0 && normal.Views.Where(v => v.Attribution is not null)
            .All(v => v.Attribution == OcclusionAttribution.Attribute(plane, content, v.Pose.Eye, rule, chains, Spheres, "base game")),
            $"candidates {normal.Candidates}");
        var repeat = Run();
        check("DV4 fixed input preserves proposal ids poses and outcomes",
            System.Text.Json.JsonSerializer.Serialize(normal) == System.Text.Json.JsonSerializer.Serialize(repeat), "complete document equality including refused proposals");
        var unknown = Run(p => OcclDirectedViews.ValidateStation(p, null, null, false));
        check("DV5 incomplete station dependencies never become a witness", unknown.Candidates == 0
            && unknown.Views.Any(v => v.Disposition == OcclDirectedDisposition.StationUnassessed), "unknown is not unreachable or healthy");
        var otherEye = Run(p => new(true, StationRejection.None, p.Eye + Vector3.UnitZ, "another storey"));
        check("DV6 a station proof for another eye refuses reuse", otherEye.Candidates == 0
            && otherEye.Views.Any(v => v.Disposition == OcclDirectedDisposition.StationUnassessed), "proof and attribution use the same eye");
        foreach (var rejection in new[] { StationRejection.Unreachable, StationRejection.TightClearance, StationRejection.InChildWorldspaceFootprint })
        {
            var refused = Run(p => new(true, rejection, p.Eye, rejection.ToString()));
            check("DV7 " + rejection + " is retained as a station refusal", refused.Candidates == 0 && refused.Views.Any(v =>
                v.Disposition == OcclDirectedDisposition.StationRejected && v.Reason == rejection.ToString()), "no attribution before station proof");
        }
        var noFloor = Run(ground: env with { Floor = new(0, 0, FloorSource.None, NoFloorReason.NoSurface, false, 0) });
        check("DV8 missing floor rejects every proposal", noFloor.Proposed == 12 && noFloor.Views.All(v =>
            v.Disposition == OcclDirectedDisposition.CompositionRejected && v.Reason == StationRejection.FloorUnknown.ToString()), "no navmesh-as-floor fallback");
        var water = StationRule.Classify(new DetectorModel.WaterTuple(true, false, null, 1000f, null, null, null, null),
            null, exterior: true, fromWorldspace: "world");
        var submerged = Run(ground: env with { Water = water });
        check("DV9 water rejects every underwater proposal", submerged.Proposed == 12 && submerged.Views.All(v =>
            v.Disposition == OcclDirectedDisposition.CompositionRejected && v.Reason == StationRejection.StationUnderwater.ToString()), "water owner unchanged");
        int environmentReads = 0;
        var unread = OcclDirectedViews.Compose(plane, content, "world", "cell", rule, chains, _ => null,
            (_, _) => { environmentReads++; return env; }, Good, "base game");
        check("DV10 unread target is unassessed before any floor work", unread.FactsRefusal == OcclusionAttribution.ModelUnread
            && unread.Proposed == 0 && environmentReads == 0, "empty proposals are not a clean result");
        var earlier = new OcclusionChains();
        earlier.Add(plane, P(primitive with { Rotation = new(MathF.PI / 6, 0, 0) }, 0, "base game"));
        earlier.Add(plane, P(primitive)); earlier.Add(content, c);
        var unsupported = Run(input: earlier);
        check("DV11 unsupported counterfactual cannot become a directed witness", unsupported.Candidates == 0
            && unsupported.Views.Any(v => v.Disposition == OcclDirectedDisposition.AttributionUnassessed
                && v.Reason == OcclusionAttribution.RuleRefuses), "calls the admitted owner");
        var boxChains = new OcclusionChains();
        boxChains.Add(plane, P(primitive with { Kind = OcclusionPrimitiveKind.Box, Bounds = new(2000, 2000, 1000) })); boxChains.Add(content, c);
        check("DV12 Box search is bounded at twenty-four proposals", Run(input: boxChains).Proposed == 24, "two axes, not a world fill");
    }
}
