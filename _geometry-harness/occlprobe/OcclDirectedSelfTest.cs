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
            OcclusionChains? input = null, Func<OcclusionVersion, IReadOnlyList<SphereBound>?>? shapes = null,
            Func<float, float, StationEnvironment>? environment = null)
            => OcclDirectedViews.Compose(plane, content, "world", "cell", rule, input ?? chains, shapes ?? Spheres,
                environment ?? ((_, _) => ground ?? env), validate ?? Good, "base game");
        var normal = Run();
        int environmentCalls = 0, proofCalls = 0;
        var memo = new OcclDirectedStationMemo(plane.ToString(), "world",
            (_, _) => { environmentCalls++; return env; }, pose => { proofCalls++; return Good(pose); });
        var firstMemo = Run(validate: memo.Validate, environment: memo.Environment);
        int firstEnvironmentCalls = environmentCalls, firstProofCalls = proofCalls;
        var secondMemo = Run(validate: memo.Validate, environment: memo.Environment);
        string Json(object value) => System.Text.Json.JsonSerializer.Serialize(value);
        check("SM1 repeated pairs reuse station answers with exact result equality", Json(normal) == Json(firstMemo)
            && Json(normal) == Json(secondMemo) && firstEnvironmentCalls > 0 && firstProofCalls > 0
            && environmentCalls == firstEnvironmentCalls && proofCalls == firstProofCalls
            && memo.EnvironmentHits > 0 && memo.ProofHits > 0, "retained scalar answers, no retained scene requirement");
        IReadOnlyList<SphereBound>? Shifted(OcclusionVersion _) => new[] { new SphereBound(new(-300, 2500, 30), 20) };
        var shifted = Run(shapes: Shifted);
        var shiftedMemo = Run(shapes: Shifted, validate: memo.Validate, environment: memo.Environment);
        check("SM2 changing content gaze preserves exact cached composition and attribution", Json(shifted) == Json(shiftedMemo)
            && environmentCalls == firstEnvironmentCalls, "content can change acceptance, not the finite XY inventory");
        var poseForMemo = normal.Views.First(v => v.Pose.Accepted).Pose;
        int separateProofs = 0;
        var storeys = new OcclDirectedStationMemo(plane.ToString(), "world", (_, _) => env,
            pose => { separateProofs++; return Good(pose); });
        _ = storeys.Validate(poseForMemo);
        var higher = poseForMemo with { Eye = poseForMemo.Eye + new Vector3(0, 0, 100) };
        var changedStorey = poseForMemo with { NavZ = poseForMemo.NavZ + 100 };
        var higherProof = storeys.Validate(higher); _ = storeys.Validate(changedStorey);
        check("SM3 station keys preserve exact eye and navigation storey", separateProofs == 3 && higherProof.Eye == higher.Eye,
            "same XY is insufficient for a route proof");
        bool Foreign(StationPose pose)
        {
            try { _ = storeys.Validate(pose); return false; } catch (StationSceneUnreadable) { return true; }
        }
        check("SM4 foreign plane or world cannot reuse a station proof", Foreign(poseForMemo with { Primitive = "another" })
            && Foreign(poseForMemo with { Worldspace = "another" }), "one memo per plane and snapshot");
        int interruptedReads = 0;
        var interruptedMemo = new OcclDirectedStationMemo(plane.ToString(), "world",
            (_, _) => { interruptedReads++; throw new OperationCanceledException(); }, Good);
        for (int n = 0; n < 2; n++) try { _ = interruptedMemo.Environment(1, 2); } catch (OperationCanceledException) { }
        check("SM5 interrupted reads are never reusable facts", interruptedReads == 2 && interruptedMemo.EnvironmentReads == 0,
            "cancellation propagates and does not publish a placeholder");
        var finiteMemo = new OcclDirectedStationMemo(plane.ToString(), "world", (_, _) => env, Good);
        for (int n = 0; n < 24; n++) _ = finiteMemo.Environment(n, 0);
        bool bounded = false; try { _ = finiteMemo.Environment(24, 0); } catch (StationSceneUnreadable) { bounded = true; }
        check("SM6 finite proposals bound retained answers", bounded && finiteMemo.EnvironmentReads == 24,
            "a changed composer cannot silently grow a full-world cache");
        var unknownMemo = new OcclDirectedStationMemo(plane.ToString(), "world", (_, _) => env,
            pose => new(false, StationRejection.Unreachable, pose.Eye, "graph prefix incomplete"));
        var unknownFirst = Run(validate: unknownMemo.Validate, environment: unknownMemo.Environment);
        var unknownSecond = Run(validate: unknownMemo.Validate, environment: unknownMemo.Environment);
        check("SM7 incomplete cached proof stays unassessed", unknownFirst.Candidates == 0 && Json(unknownFirst) == Json(unknownSecond)
            && unknownSecond.Views.Any(v => v.Disposition == OcclDirectedDisposition.StationUnassessed), "no healthy negative");
        var changedEnv = env with { Covered = false };
        var nextSnapshot = new OcclDirectedStationMemo(plane.ToString(), "world", (_, _) => changedEnv, Good);
        check("SM8 separate snapshots share no station state", nextSnapshot.Environment(1, 2) == changedEnv
            && memo.Environment(1, 2) == env, "search lifetime is the snapshot boundary");
        foreach (var (kind, rotation, extent) in new[] {
            (OcclusionPrimitiveKind.PortalBox, new Vec3(0, 0, 0), new Vector3(2000, 2, 1000)),
            (OcclusionPrimitiveKind.Box, new Vec3(0, 0, 0.7f), new Vector3(20000, 15000, 10000)) })
        {
            var p = primitive with { Kind = kind, Rotation = rotation, Bounds = extent, Position = new(-4095, 4095, 0) };
            var altered = new OcclusionChains(); altered.Add(plane, P(p)); altered.Add(content, c);
            var actual = Run(input: altered).Views.Select(v => StationLookup.GridOf(v.Pose.Eye.X, v.Pose.Eye.Y)).ToHashSet();
            var planned = OcclDirectedViews.RequiredSquares(OcclDirectedViews.Geometry(plane, p, "world", "cell"));
            check("SP1 " + kind + " plans every exact composer square", actual.SetEquals(planned),
                "includes rotated, giant and negative-grid positions; no model or floor callback");
        }
        bool badPlan = false;
        try { OcclDirectedViews.RequiredSquares(OcclDirectedViews.Geometry(plane,
            primitive with { Position = new(float.PositiveInfinity, 0, 0) }, "world", "cell")); }
        catch (StationSceneUnreadable) { badPlan = true; }
        check("SP2 invalid station grid refuses before reading cells", badPlan, "nonfinite input is not mapped to an arbitrary integer grid");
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
        int reads = 0;
        var partialFloor = Run(environment: (_, _) => reads++ == 3 ? throw new StationSceneUnreadable("unread floor model") : env);
        check("SI1 unread floor stays on its exact proposed view", reads == 12 && partialFloor.Proposed == 12
            && partialFloor.Views.Count(v => v.Disposition == OcclDirectedDisposition.StationUnassessed) == 1
            && partialFloor.Views[3] is { Disposition: OcclDirectedDisposition.StationUnassessed, Reason: "unread floor model", Attribution: null },
            "unread input is not a no-surface rejection or a healthy result");
        OcclDirectedPair? unreadProof = null;
        try { unreadProof = Run(validate: _ => throw new StationSceneUnreadable("unread station clearance")); }
        catch (StationSceneUnreadable) { }
        check("SI2 unread proof dependencies stay unassessed", unreadProof is { Candidates: 0 } && unreadProof.Views.Any(v =>
            v.Disposition == OcclDirectedDisposition.StationUnassessed && v.Reason == "unread station clearance"), "preserve the provider's reason");
        var unreadLand = Run(environment: (_, _) => throw new StationFloorUnreadable(0, 0, "fixture missing heights"));
        check("SI3 shared LAND refusals remain unassessed for every proposal", unreadLand.Proposed == 12
            && unreadLand.Views.All(v => v.Disposition == OcclDirectedDisposition.StationUnassessed), "the shared reader's typed refusal");
        bool cancelledRead = false, cancelledProof = false, unexpected = false;
        try { Run(environment: (_, _) => throw new OperationCanceledException()); }
        catch (OperationCanceledException) { cancelledRead = true; }
        try { Run(validate: _ => throw new OperationCanceledException()); }
        catch (OperationCanceledException) { cancelledProof = true; }
        try { Run(environment: (_, _) => throw new InvalidOperationException("broken provider")); }
        catch (InvalidOperationException) { unexpected = true; }
        check("SI4 cancelled input work propagates to the search budget owner", cancelledRead, "not a completed unknown view");
        check("SI5 cancelled proof work propagates to the search budget owner", cancelledProof, "not a completed unknown proof");
        check("SI6 unexpected provider faults remain fatal", unexpected, "only named input refusals become unassessed");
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
        check("DV8 missing floor leaves every proposal unassessed", noFloor.Proposed == 12 && noFloor.Views.All(v =>
            v.Disposition == OcclDirectedDisposition.StationUnassessed
            && v.Reason == "no floor was found under the navmesh at this viewing place, so SkyWright cannot tell where a player would stand there"), "no navmesh-as-floor fallback");
        var water = StationRule.Classify(new DetectorModel.WaterTuple(true, false, null, 1000f, null, null, null, null),
            null, exterior: true, fromWorldspace: "world");
        var submerged = Run(ground: env with { Water = water });
        check("DV9 water rejects every underwater proposal", submerged.Proposed == 12 && submerged.Views.All(v =>
            v.Disposition == OcclDirectedDisposition.CompositionRejected && v.Reason == StationRejection.StationUnderwater.ToString()), "water owner unchanged");
        var smallChains = new OcclusionChains();
        smallChains.Add(plane, P(primitive with { Bounds = new(200, 2, 250) })); smallChains.Add(content, c);
        int proofs = 0;
        var twice = Run(input: smallChains, shapes: _ => new[] { new SphereBound(new(0, 1300, 0), 5) }, validate: pose => { proofs++; return Good(pose); });
        var repeated = twice.Views.Where(v => v.Reason?.StartsWith("the same camera as view") == true).ToArray();
        check("DV20 a camera proposed twice is judged once and keeps its row", repeated.Length > 0 && twice.Views.Count == twice.Proposed
            && repeated.All(v => v.Disposition == OcclDirectedDisposition.NotCandidate)
            && proofs == twice.Views.Where(v => v.Pose.Accepted).Select(v => (v.Pose.Eye, v.Pose.LookAt, v.Pose.FovDeg)).Distinct().Count(),
            $"{repeated.Length} repeats, {proofs} proofs; " + string.Join(", ", twice.Views.Select(v => v.Reason).Distinct()));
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
        // Gaze order (O2-1). Plane: 2000 wide PortalBox at (0, 1000), face normal +Y; eyes on the -Y side
        // (bearings 135, 180, 225) see through it to y = 2000. Expected gaze, worked by hand: the sphere nearest the
        // eye in plan among those inside the shadow; with none inside (the +Y eyes), the plane centre.
        var left = new SphereBound(new(-300, 2000, 0), 20); var right = new SphereBound(new(500, 2000, 0), 20);
        var leftFirst = Run(shapes: _ => new[] { left, right });
        var rightFirst = Run(shapes: _ => new[] { right, left });
        Vector3 Expected(float? bearing) => bearing switch
        {
            135f => new(500, 2000, StationRule.EyeHeight),
            180f or 225f => new(-300, 2000, StationRule.EyeHeight),
            _ => new(0, 1000, StationRule.EyeHeight),
        };
        string Gazes(OcclDirectedPair pair) => string.Join(" ", pair.Views.Select(v => $"{v.Pose.RingBearingDeg}:{v.Pose.LookAt.X},{v.Pose.LookAt.Y}"));
        check("DV13 gaze does not depend on the order the shapes are listed", leftFirst.Proposed == 12
            && leftFirst.Views.All(v => v.Pose.LookAt == Expected(v.Pose.RingBearingDeg))
            && rightFirst.Views.All(v => v.Pose.LookAt == Expected(v.Pose.RingBearingDeg))
            && leftFirst.Views.Select(v => (v.Id, v.Pose.Eye, v.Pose.LookAt)).SequenceEqual(rightFirst.Views.Select(v => (v.Id, v.Pose.Eye, v.Pose.LookAt))),
            $"listed left first: {Gazes(leftFirst)} | right first: {Gazes(rightFirst)}");
        // A tie: plane moved to x = 4096, where the face-on (bearing 180) eye's x is exactly 4096 in float, so the
        // spheres at x = 3796 and 4396 are exactly 300 away in plan; the tie goes to the smaller x, then the smaller y.
        var tieChains = new OcclusionChains();
        tieChains.Add(plane, P(primitive with { Position = new(4096, 1000, 0) })); tieChains.Add(content, c);
        var tieLow = new SphereBound(new(3796, 2000, 0), 20); var tieHigh = new SphereBound(new(4396, 2000, 0), 20);
        var lowFirst = Run(input: tieChains, shapes: _ => new[] { tieLow, tieHigh }).Views.Where(v => v.Pose.RingBearingDeg == 180f).ToArray();
        var highFirst = Run(input: tieChains, shapes: _ => new[] { tieHigh, tieLow }).Views.Where(v => v.Pose.RingBearingDeg == 180f).ToArray();
        var tieGaze = new Vector3(3796, 2000, StationRule.EyeHeight);
        check("DV14 a tie in plan distance goes to (3796, 2000) in either order", lowFirst.Length == 2 && highFirst.Length == 2
            && lowFirst.Concat(highFirst).All(v => v.Pose.Eye.X == 4096f && v.Pose.LookAt == tieGaze),
            $"low first: {string.Join(" ", lowFirst.Select(v => v.Pose.LookAt))} | high first: {string.Join(" ", highFirst.Select(v => v.Pose.LookAt))}");
        // Control: a caller that asks for no directed target keeps its gaze (the plane centre, or the gaze it gives).
        var legacyGeometry = OcclDirectedViews.Geometry(plane, primitive, "world", "cell");
        var legacyBounds = new[] { new ContentBound(content.ToString(), left), new ContentBound(content.ToString(), right) };
        float[] legacyK = { 0.5f, 1f }, legacyLaterals = { 0f }, legacyBearings = { 0f, 45f, 135f, 180f, 225f, 315f };
        var centred = StationRule.ComposeObserving(legacyGeometry, "legacy", (_, _) => env, legacyBounds,
            kValues: legacyK, laterals: legacyLaterals, bearingsDeg: legacyBearings);
        var given = StationRule.ComposeObserving(legacyGeometry, "legacy", (_, _) => env, legacyBounds,
            kValues: legacyK, laterals: legacyLaterals, bearingsDeg: legacyBearings, gazeAt: new Vector2(123.25f, 4567.5f));
        check("DV15 control: a caller without a directed target keeps its gaze", centred.Poses.Count == 12 && given.Poses.Count == 12
            && centred.Poses.All(p => p.LookAt == new Vector3(0, 1000, StationRule.EyeHeight))
            && given.Poses.All(p => p.LookAt == new Vector3(123.25f, 4567.5f, StationRule.EyeHeight)),
            $"centred {string.Join(" ", centred.Poses.Select(p => p.LookAt).Distinct())}; given {string.Join(" ", given.Poses.Select(p => p.LookAt).Distinct())}");

        // An instrument that could not answer is not a judged pair (O2-2). One eye, the face-on bearing 180 at k 0.5,
        // is a candidate on dry ground (checked below); every other eye stands under water, an ordinary rejection.
        string PairStatus(OcclDirectedPair pair) => OcclDirectedProgress.Status(pair.FactsRefusal,
            pair.Views.Select(v => OcclDirectedSearch.View(v, new HashSet<string>())).ToArray());
        var onlyEye = normal.Views.Single(v => v.Pose.RingBearingDeg == 180f && v.Pose.K == 0.5f);
        var drowned = env with { Water = water };
        foreach (var (name, unknownGround, sentence) in new[] {
            ("DV16 unknown water", env with { Water = WaterResolution.NotTested },
                "the water level at this viewing place could not be read, so SkyWright cannot tell whether a player would stand in water there"),
            ("DV17 unknown floor", env with { Floor = new(0, 0, FloorSource.None, NoFloorReason.NoSurface, false, 0) },
                "no floor was found under the navmesh at this viewing place, so SkyWright cannot tell where a player would stand there"),
            ("DV18 no navmesh answer", env with { Answered = false },
                "the navmesh gave no answer about a walkable spot at this viewing place, so SkyWright cannot tell whether a player can stand there") })
        {
            var pair = Run(environment: (x, y) => x == onlyEye.Pose.Eye.X && y == onlyEye.Pose.Eye.Y ? unknownGround : drowned);
            var atEye = pair.Views.Single(v => v.Id == onlyEye.Id);
            string status = PairStatus(pair);
            check(name + " at the only admissible eye leaves the station and the pair unassessed",
                onlyEye.Disposition == OcclDirectedDisposition.Candidate && pair.Proposed == 12
                && atEye.Disposition == OcclDirectedDisposition.StationUnassessed && atEye.Reason == sentence
                && pair.Views.Where(v => v.Id != onlyEye.Id).All(v => v.Disposition == OcclDirectedDisposition.CompositionRejected
                    && v.Reason == StationRejection.StationUnderwater.ToString())
                && status == "unassessed",
                $"eye {atEye.Disposition} {atEye.Reason}; pair {status}");
        }
        // Control: no content in the shadow at an eye where the rule also refuses (a slightly tilted plane, which the
        // rule refuses everywhere: a tilt of 0.01 rad gives a normal z of about 0.01, over the rule's 0.001) stays an
        // ordinary rejection and the pair stays sampled.
        var tilted = primitive with { Rotation = new(0.01f, 0, 0) };
        var tiltedChains = new OcclusionChains(); tiltedChains.Add(plane, P(tilted)); tiltedChains.Add(content, c);
        // The object is far behind the plane and 20000 units up: the -Y eyes look at it face-on through the plane,
        // but it lies above the shadow (whose top at y = 5000 is below z = 7000 from these eyes).
        var aside = Run(input: tiltedChains, shapes: _ => new[] { new SphereBound(new(0, 5000, 20000), 20) });
        int refusedEmpty = aside.Views.Count(v => v.Reason == StationRejection.NoContentInShadow.ToString()
            && rule.Shadow(tilted, v.Pose.Eye).Issue is not null);
        string asideStatus = PairStatus(aside);
        check("DV19 control: no content in the shadow where the rule refuses stays a sampled rejection",
            refusedEmpty > 0 && aside.Views.All(v => v.Disposition == OcclDirectedDisposition.CompositionRejected)
            && asideStatus == "sampled-without-witness",
            $"{refusedEmpty} empty views the rule refuses; dispositions {string.Join(",", aside.Views.Select(v => v.Disposition).Distinct())}; reasons {string.Join(",", aside.Views.Select(v => v.Reason).Distinct())}; pair {asideStatus}");

        var worldKey = FormKey.Factory("000900:Graph.esm");
        var nearKey = FormKey.Factory("000901:Graph.esm");
        var farKey = FormKey.Factory("000902:Graph.esm");
        var doorKey = FormKey.Factory("000903:Graph.esm");
        var near = new NavmeshGeometry(nearKey, new[] { new Vec3(0, 0, 0), new Vec3(4000, 0, 0), new Vec3(0, 4000, 0) },
            new[] { new NavTri(0, 1, 2, 1, 0) }, new(0, 0, 0), new(4000, 4000, 0), new[] { new NavEdgeLink(farKey, 0) });
        var far = new NavmeshGeometry(farKey, new[] { new Vec3(80000, 0, 0), new Vec3(84000, 0, 0), new Vec3(80000, 4000, 0) },
            new[] { new NavTri(0, 1, 2, 0) }, new(80000, 0, 0), new(84000, 4000, 0),
            Array.Empty<NavEdgeLink>(), new[] { new NavDoorTriangle(doorKey, 0) });
        var world = new RouteWorld
        {
            Worldspace = worldKey, WorldspaceEditorId = "graph", ArmPlugins = new[] { "Graph.esm" }, CityPlugin = "Graph.esm",
            Navmeshes = new[] { new RouteNavmesh(near, new[] { "Graph.esm" }, (0, 0)) },
            CityPlaced = Array.Empty<RoutePlaced>(), CityNavmeshes = new[] { nearKey }
        };
        var triangle = new NavGraph.TriRef(nearKey, 0);
        var legacy = RouteStations.Classify(world);
        var missingGraph = RouteStations.Classify(world, requireDoorConnection: true);
        check("DG1 missing edge target cannot establish a door connection", legacy.Triangles[triangle].Reachable
            && !missingGraph.Triangles[triangle].Reachable && missingGraph.DoorConnectionRequired, "survey default retained; directed proof absent");
        var extended = world with { Navmeshes = world.Navmeshes.Append(new RouteNavmesh(far, new[] { "Graph.esm" }, (20, 0))).ToArray() };
        var connected = RouteStations.Classify(extended, requireDoorConnection: true);
        check("DG2 a proved graph connection may leave the local loaded area", connected.Triangles[triangle].Reachable
            && !connected.Loaded.ContainsKey(farKey) && connected.Nodes.ContainsKey(new(farKey, 0)), "the far node and door are actually supplied");
        var noDoor = extended with { Navmeshes = new[] { extended.Navmeshes[0], extended.Navmeshes[1] with { Mesh = far with { DoorTriangles = Array.Empty<NavDoorTriangle>() } } } };
        check("DG3 a supplied far node alone is not a door proof", !RouteStations.Classify(noDoor, true).Triangles[triangle].Reachable, "no synthetic exit");
        var badTarget = extended with { Navmeshes = new[] { extended.Navmeshes[0] with { Mesh = near with { EdgeLinks = new[] { new NavEdgeLink(farKey, 99) } } }, extended.Navmeshes[1] } };
        check("DG4 invalid far triangle cannot connect to its mesh's door", !RouteStations.Classify(badTarget, true).Triangles[triangle].Reachable, "graph owner rejects the dangling triangle");
        var held = extended with { Navmeshes = new[] { extended.Navmeshes[0] with { Mesh = near with { EdgeLinks = new[] { new NavEdgeLink(farKey, 0, 1) } } }, extended.Navmeshes[1] } };
        check("DG5 held ledge type cannot establish a connection", !RouteStations.Classify(held, true).Triangles[triangle].Reachable, "NavGraph link policy retained");
        var deleted = extended with { Navmeshes = new[] { extended.Navmeshes[0], extended.Navmeshes[1] with { Mesh = far with { Deleted = true } } } };
        check("DG6 deleted far mesh cannot supply a door", !RouteStations.Classify(deleted, true).Triangles[triangle].Reachable, "deleted geometry is not walked");
        bool duplicateRefused = false;
        try { RouteStations.Classify(extended with { Navmeshes = extended.Navmeshes.Append(extended.Navmeshes[0]).ToArray() }, true); }
        catch (InvalidDataException) { duplicateRefused = true; }
        bool deletedDuplicateRefused = false;
        try { RouteStations.Classify(extended with { Navmeshes = extended.Navmeshes.Append(extended.Navmeshes[0] with { Mesh = near with { Deleted = true } }).ToArray() }, true); }
        catch (InvalidDataException) { deletedDuplicateRefused = true; }
        check("DG7 duplicate winning graph facts refuse", duplicateRefused && deletedDuplicateRefused, "no arbitrary first copy, including a deleted duplicate");

        StationEnvironmentReader Reader(RouteArea area) => new(
            xy => area.MeshesNear(xy.X, xy.Y, 1), new() { [(0, 0)] = new() }, new() { [(0, 0)] = new float[33, 33] },
            _ => null, _ => true, _ => new GridCellFacts("cell", worldKey.ToString(), new(false, false, null, null, null, null, null, null)),
            _ => new WorldFacts(null, null), worldKey.ToString(), maxFields: 1);
        var atGround = normal.Views[0].Pose with { Eye = new(1000, 1000, StationRule.EyeHeight), NavZ = 0, Worldspace = worldKey.ToString() };
        check("DG8 caller cannot use survey-exit classification as directed proof",
            !OcclDirectedViews.ValidateStation(atGround, legacy, Reader(legacy), true).Complete, "the mode travels with the proof");
        var noConnection = OcclDirectedViews.ValidateStation(atGround, missingGraph, Reader(missingGraph), true);
        check("DG9 missing door connection stays unassessed", !noConnection.Complete && noConnection.Reason == StationRejection.Unreachable,
            "no claim that all possible access is absent");
        var hasConnection = OcclDirectedViews.ValidateStation(atGround, connected, Reader(connected), true);
        check("DG10 supplied door path and physical ground validate the exact eye", hasConnection.Complete
            && hasConnection.Reason == StationRejection.None && hasConnection.Eye == atGround.Eye, hasConnection.Detail);
        // The station proof reads the ground again, so it can be unknown where the composer's read was not (O2b-3).
        // DG10's fixture, but the load order defines no cell at the eye's grid square, so its water cannot be read.
        StationEnvironmentReader NoCellReader(RouteArea area) => new(
            xy => area.MeshesNear(xy.X, xy.Y, 1), new() { [(0, 0)] = new() }, new() { [(0, 0)] = new float[33, 33] },
            _ => null, _ => true, _ => null, _ => new WorldFacts(null, null), worldKey.ToString(), maxFields: 1);
        var waterUnread = OcclDirectedViews.ValidateStation(atGround, connected, NoCellReader(connected), true);
        check("DG15 water the station proof cannot read leaves the station unassessed", !waterUnread.Complete
            && waterUnread.Reason == StationRejection.WaterUnknown
            && waterUnread.Detail == "the water level at this viewing place could not be read, so SkyWright cannot tell whether a player would stand in water there",
            $"complete {waterUnread.Complete}; {waterUnread.Reason}; {waterUnread.Detail}");
        bool surveyRefused = false;
        try { RouteStations.Sample(connected, (_, _, _) => throw new InvalidDataException("the survey started")); }
        catch (InvalidOperationException) { surveyRefused = true; }
        catch (InvalidDataException) { }
        check("DG11 directed proof cannot accidentally start a route survey", surveyRefused, "bounded composer required");
        var misfiled = extended with { Navmeshes = new[] {
            extended.Navmeshes[0] with { Square = (50, 50) }, extended.Navmeshes[1] } };
        var local = new HashSet<FormKey> { nearKey };
        var localArea = RouteStations.Classify(misfiled, true, local);
        local.Clear();
        var localProof = OcclDirectedViews.ValidateStation(atGround, localArea, Reader(localArea), true);
        check("DG12 directed local geometry survives a distant filed cell", localProof.Complete
            && localProof.Reason == StationRejection.None && localProof.Eye == atGround.Eye
            && localArea.Loaded.ContainsKey(nearKey), "explicit local coverage, same remote door path and physical eye");
        check("DG13 absent local override preserves the survey's filed-grid contract",
            !RouteStations.Classify(misfiled).Loaded.ContainsKey(nearKey), "no implicit change to the sealed survey");
        bool surveyLocal = false, missingLocal = false, deletedLocal = false;
        try { RouteStations.Classify(misfiled, localNavmeshes: new HashSet<FormKey> { nearKey }); }
        catch (ArgumentException) { surveyLocal = true; }
        try { RouteStations.Classify(misfiled, true, new HashSet<FormKey> { doorKey }); }
        catch (InvalidDataException) { missingLocal = true; }
        try { RouteStations.Classify(deleted, true, new HashSet<FormKey> { farKey }); }
        catch (InvalidDataException) { deletedLocal = true; }
        check("DG14 explicit local population refuses invalid proof modes and missing or deleted geometry",
            surveyLocal && missingLocal && deletedLocal, "the input list cannot invent a graph node");
    }
}
