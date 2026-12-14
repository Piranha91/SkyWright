using System.Numerics;
using System.Text.Json;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using NiflySharp;
using NiflySharp.Blocks;
using NiflySharp.Structs;
using SkyWright.Core;
using SkyWright.Engine;

/// <summary>Finding 3: a mesh read only in part cannot prove that a plane hides nothing (O3). Each case writes a real NIF
/// with the shared fixture writer into a loose Data folder, reads it back through the search's model reader (OcclShapes
/// over OcclModelSources and the AssetResolver, decoded by NifGeometry), places its spheres, composes the directed views
/// and files the pair with the search's own status. Stand-ins: synthetic station facts (as in the DV cases), and the
/// version names its mesh directly instead of through the snapshot's base record.</summary>
static class OcclShapesSelfTest
{
    const string Reason = "the mesh could not be read completely, so SkyWright cannot tell whether a plane hides part of it; look at the object in the game to check";
    // The DV cases' plane: a PortalBox 2000 wide, 1000 high, centred (0, 1000, 0), facing +Y. A sphere at (200, 2000, 0)
    // is behind it from the -Y eyes (DV3); a sphere centred in the plane's own plane (y = 1000) is never strictly inside
    // a shadow, which lies wholly behind the plane.
    static readonly Vector3 InShadow = new(200, 2000, 0), Aside = new(0, 1000, 5000), AsideToo = new(300, 1000, 5000);

    readonly record struct Part(string Name, Vector3 At, bool Hidden = false, bool Controlled = false, bool Effect = false);

    static Matrix33 Identity() => new() { M11 = 1, M22 = 1, M33 = 1 };

    /// <summary>One node per part under the root, one rigid (unskinned) shape per node; each shape's stored sphere has
    /// radius 20 at its node's origin. Controlled: a transform controller on the node (the reader's smallest pose
    /// problem). Hidden: bit zero on the node. Effect: a BSEffectShaderProperty on the shape.</summary>
    static byte[] Nif(params Part[] parts)
    {
        var f = NifBoxFixture.NewFile();
        var root = f.GetRootNodes().First(); root.Flags_ui = 0xE;
        foreach (var part in parts)
        {
            var node = new NiNode { Name = new NiStringRef(part.Name + "Node"), Flags_ui = part.Hidden ? 0xFu : 0xEu, Scale = 1f,
                Rotation = Identity(), Translation = part.At };
            if (part.Controlled) node.Controller = new(f.AddBlock(new NiTransformController()));
            root.Children.AddBlockRef(f.AddBlock(node));
            var shape = new BSTriShape { Name = new NiStringRef(part.Name), Flags_ui = 0xE, Scale = 1f, Rotation = Identity() };
            shape.IsSkinned = false;
            var bound = shape.Bounds; bound.Center = new(0, 0, 0); bound.Radius = 20; shape.Bounds = bound;
            if (part.Effect) shape.ShaderPropertyRef = new NiBlockRef<BSShaderProperty>(f.AddBlock(new BSEffectShaderProperty()));
            node.Children.AddBlockRef(f.AddBlock(shape));
        }
        return NifBoxFixture.Save(f);
    }

    internal static void Run(Action<string, bool, string> check)
    {
        var plane = FormKey.Factory("000800:Plane.esp");
        var content = FormKey.Factory("000801:Content.esp");
        var rule = OcclusionRule.Load(System.Text.Encoding.UTF8.GetBytes("""
            {"identity":"directed-test","minimumEyeDistance":42,"maximumAbsNormalZ":0.001,
             "frozen":false,"boxSilhouette":true,"evidence":["synthetic"]}
            """)).Rule;
        var primitive = new OcclusionPrimitive(OcclusionPrimitiveKind.PortalBox, new(2000, 2, 1000), new(0, 1000, 0), default, 1);
        var planeVersion = new OcclusionVersion(2, "Plane", false, false, null, false, new(0, 1000, 0), default, 1, null, primitive);
        var placed = new OcclusionVersion(1, "Content", false, false, null, false, new(0, 0, 0), default, 1, content, null);
        var chains = new OcclusionChains();
        chains.Add(plane, planeVersion); chains.Add(content, placed);
        // The same content with an earlier version, in another mod, standing 10000 units higher: without the content's
        // mod the object is above every shadow, so the content's mod is necessary for a hiding.
        var raised = new OcclusionChains();
        raised.Add(plane, planeVersion);
        raised.Add(content, placed with { Plugin = 0, Mod = "Earlier", Position = new(0, 0, 10000) });
        raised.Add(content, placed);
        var dry = StationRule.Classify(new DetectorModel.WaterTuple(false, false, null, null, null, null, null, null),
            null, exterior: true, fromWorldspace: "world");
        var env = new StationEnvironment(true, true, true, 0, new FloorReading(0, 0, FloorSource.Mesh, NoFloorReason.Found, false, 1),
            "cell", "world", dry);
        OcclStationValidation Good(StationPose pose) => new(true, StationRejection.None, pose.Eye, "synthetic complete station facts");

        // Every file is on disk before the resolver lists the Data folder.
        var files = new Dictionary<string, byte[]>
        {
            ["rigid"] = Nif(new Part("Rock", InShadow)),
            ["posed"] = Nif(new Part("Rock", Aside), new Part("Door", AsideToo, Controlled: true)),
            ["hidden"] = Nif(new Part("Ghost", InShadow, Hidden: true), new Part("Rock", Aside)),
            ["glow"] = Nif(new Part("Glow", InShadow, Effect: true)),
            ["marker"] = Nif(new Part(ShapeDrawing.EditorMarkerName, InShadow), new Part("Rock", Aside)),
            ["nominee"] = Nif(new Part("Rock", InShadow), new Part("Door", AsideToo, Controlled: true)),
            ["nothing"] = Nif(new Part("Ghost", InShadow, Hidden: true), new Part(ShapeDrawing.EditorMarkerName, InShadow)),
        };
        string dir = Path.Combine(Path.GetTempPath(), "occl-shapes-" + Guid.NewGuid().ToString("N"));
        string data = Path.Combine(dir, "data");
        foreach (string folder in new[] { Path.Combine(data, "meshes", "o3"), Path.Combine(dir, "overwrite"), Path.Combine(dir, "mods") })
            Directory.CreateDirectory(folder);
        foreach (var (name, bytes) in files) File.WriteAllBytes(Path.Combine(data, "meshes", "o3", name + ".nif"), bytes);
        static string Mesh(string name) => "o3\\" + name + ".nif";
        try
        {
            using var resolver = AssetResolver.Build(Path.Combine(dir, "overwrite"), Path.Combine(dir, "mods"), data,
                Array.Empty<string>(), Array.Empty<ActiveArchive>());
            var shapes = new OcclShapes(resolver);
            string Status(OcclDirectedPair pair) => OcclDirectedProgress.Status(pair.FactsRefusal,
                pair.Views.Select(v => OcclDirectedSearch.View(v, new HashSet<string>())).ToArray());
            OcclDirectedPair Compose(Func<OcclusionVersion, IReadOnlyList<SphereBound>?> spheres, Func<OcclusionVersion, bool> partial,
                OcclusionChains? input = null)
                => OcclDirectedViews.Compose(plane, content, "world", "cell", rule, input ?? chains, spheres,
                    (_, _) => env, Good, "base game", partial);
            OcclDirectedPair Pair(string name, OcclusionChains? input = null)
                => Compose(v => shapes.Nominate(Mesh(name), v), _ => shapes.Partial(Mesh(name)), input);
            string Candidates(OcclDirectedPair pair) => JsonSerializer.Serialize(pair.Views
                .Where(v => v.Disposition == OcclDirectedDisposition.Candidate).Select(v => new { v.Id, v.Pose.Eye, v.Pose.LookAt, v.Attribution }));
            string Say(OcclDirectedPair pair) => $"pair {Status(pair)}, refusal {pair.FactsRefusal ?? "none"}, {pair.Proposed} views, "
                + $"{pair.Candidates} candidates, dispositions {string.Join(",", pair.Views.Select(v => v.Disposition).Distinct())}";

            // 5 (control): a complete rigid model. The decoder's sphere is the fixture's, placed at the origin with no turn:
            // (200, 2000, 0) radius 20 exactly; the pair equals the DV cases' hand-built pair for that sphere, to the digit.
            var rigidPair = Pair("rigid");
            var handBuilt = Compose(_ => new[] { new SphereBound(new(200, 2000, 0), 20) }, _ => false);
            var rigidSpheres = shapes.Place(Mesh("rigid"), placed);
            check("O3-5 control: a complete rigid model is placed and filed exactly as before",
                rigidSpheres is { Count: 1 } && rigidSpheres[0] == new SphereBound(new(200, 2000, 0), 20) && Status(rigidPair) == "render-candidate"
                && JsonSerializer.Serialize(rigidPair) == JsonSerializer.Serialize(handBuilt) && rigidPair.Candidates > 0,
                $"spheres {string.Join(" ", rigidSpheres ?? Array.Empty<SphereBound>())}; {Say(rigidPair)}");

            // 1: one rigid shape and one shape under a controller, both stored spheres beside the plane. Main: sampled.
            var posedPair = Pair("posed");
            check("O3-1 a mesh with a shape the reader cannot pose cannot prove that nothing is hidden",
                Status(posedPair) == "unassessed" && posedPair.FactsRefusal == Reason, Say(posedPair));

            // 2: a read that is not complete. STAND-IN: no file this test can write leaves a parsed shape block out of
            // NiflySharp's shape enumeration, so the decoded complete model gets one unread block by hand.
            var decoded = NifGeometry.MeasureVisibleRender(files["rigid"]).Model!;
            var (_, unreadPartial, unreadNominees) = OcclShapes.Subjects(decoded with { RenderUnread = new[] { "stand-in: one shape block not enumerated" } });
            var unreadPair = Compose(v => OcclCandidates.PlaceAll(unreadNominees, v), _ => unreadPartial);
            check("O3-2 a mesh whose shapes were not all read cannot prove that nothing is hidden (stand-in model)",
                Status(unreadPair) == "unassessed" && unreadPair.FactsRefusal == Reason, Say(unreadPair));

            // 3: a hidden shape inside the shadow and a visible one beside the plane: the hidden shape is not drawn.
            var hiddenPair = Pair("hidden");
            check("O3-3 a hidden shape inside the shadow supplies no candidate",
                Status(hiddenPair) == "sampled-without-witness" && hiddenPair.Candidates == 0 && hiddenPair.FactsRefusal is null, Say(hiddenPair));

            // 4 (control): a mesh whose only shape uses an effect shader stays a subject. Codex's rule would leave it no
            // eligible shape ("no-eligible-shapes", counted as judged); here it is filed as before.
            var glowPair = Pair("glow");
            check("O3-4 control: an effect-shader shape is still a subject",
                Status(glowPair) == "render-candidate" && glowPair.Candidates > 0 && glowPair.FactsRefusal is null, Say(glowPair));

            // 8 (O3-2): a shape named exactly EditorMarker is not drawn (ShapeDrawing.IsEditorMarker), so it is not a subject.
            var markerPair = Pair("marker");
            check("O3-8 an EditorMarker shape inside the shadow supplies no candidate",
                Status(markerPair) == "sampled-without-witness" && markerPair.Candidates == 0, Say(markerPair));

            // 6 (O3-3): the rigid shape inside the shadow, the posed one beside the plane: the same candidate views as the
            // complete rigid model (control 5), and the pair stays unassessed.
            var nomineePair = Pair("nominee");
            check("O3-6 a partial model's rigid shape inside the shadow still makes the candidate views",
                Status(nomineePair) == "unassessed" && nomineePair.FactsRefusal == Reason && nomineePair.Candidates > 0
                && Candidates(nomineePair) == Candidates(rigidPair), Say(nomineePair));

            // 9 (O3-3): necessity rests on an arm. The control (the complete rigid model) names the content's mod at the
            // face-on eye, because without that mod the object stands above the shadow; for the partial model that arm's
            // "outside" is unproven, so the eye cannot tell.
            static OcclDirectedView? FaceOn(OcclDirectedPair p) => p.Views.SingleOrDefault(v => v.Pose.RingBearingDeg == 180f && v.Pose.K == 0.5f);
            var complete = FaceOn(Pair("rigid", raised));
            var partial = FaceOn(Pair("nominee", raised));
            check("O3-9 a partial model cannot prove a mod necessary through an arm where its known shapes are outside",
                complete is { Disposition: OcclDirectedDisposition.Candidate, Attribution: { PlaneMod: "Plane", ContentMod: "Content" } }
                && partial is { Disposition: OcclDirectedDisposition.AttributionUnassessed, Reason: Reason },
                $"complete {complete?.Disposition.ToString() ?? "no face-on view"} {complete?.Attribution?.PlaneMod}/{complete?.Attribution?.ContentMod}; "
                + $"partial {partial?.Disposition.ToString() ?? "no face-on view"} {partial?.Reason}");

            // O8-5 (RO3-5): each refusal says what happened. The survey and view-audit routes attribute with proof bounds
            // (OcclShapes.Place, null for these meshes) through OcclShapes.Explain, as Program.cs and OcclViewAudit do; the
            // eye is the complete rigid model's face-on eye (control 5), whose shadow holds (200, 2000, 0).
            const string nothingDrawn = "cannot tell: the object's model was read, but every shape in it is hidden or an editor marker, so no view can show it; check the mesh in NifSkope";
            const string unreadable = "cannot tell: the object's model could not be read";
            var eye = FaceOn(Pair("rigid"))!.Pose.Eye;
            var (shadow, _) = rule.Shadow(primitive, eye);
            Attribution? Survey(string name) => shapes.Explain(s => OcclCandidates.Evaluate(plane, content, eye, shadow, rule, chains, s, "base game"),
                v => shapes.Place(Mesh(name), v), _ => Mesh(name));
            // 10: read whole, but its only shapes are hidden or an editor marker. Before: "the object's model could not be read".
            check("O8-5a a mesh that draws nothing is refused as drawing nothing, not as unread",
                shapes.Nominate(Mesh("nothing"), placed) is null && shapes.UnreadReason(Mesh("nothing")) == nothingDrawn
                && Survey("nothing")?.Reason == nothingDrawn,
                $"directed refusal: {shapes.UnreadReason(Mesh("nothing"))} | survey: {Survey("nothing")?.Reason ?? "no answer"}");
            // 11: read only in part (a posed shape), on the survey and audit routes. Before: "the object's model could not be read".
            check("O8-5b a partial mesh on the survey and audit routes is refused as read only in part, not as unread",
                Survey("posed")?.Reason == Reason && shapes.UnreadReason(Mesh("posed")) == Reason,
                $"survey: {Survey("posed")?.Reason ?? "no answer"} | owner: {shapes.UnreadReason(Mesh("posed"))}");
            // 12 (control): a mesh that is not there is still "could not be read", on both routes.
            check("O8-5c control: a missing mesh is still refused as unread",
                Survey("absent")?.Reason == unreadable && shapes.UnreadReason(Mesh("absent")) == unreadable,
                $"survey: {Survey("absent")?.Reason ?? "no answer"} | owner: {shapes.UnreadReason(Mesh("absent"))}");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
