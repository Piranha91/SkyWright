using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

/// <summary>occlprobe's own known answers (its reading of the records and the station files; the attribution rule's
/// cases are the Engine's OcclusionAttributionTests). No game data.</summary>
static class OcclSelfTest
{
    public static int Run(bool renderDriver = false)
    {
        int ran = 0, failed = 0;
        void C(string name, bool ok, string detail = "")
        {
            ran++;
            if (!ok) failed++;
            Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {name}{(ok || detail.Length == 0 ? "" : "  -- " + detail)}");
        }
        PlacedRef Ref(string key, string baseKey, string? prim, Vec3 bounds) => new(FormKey.Factory(key), "PlacedObject", null,
            new Vec3(10, 20, 30), new Vec3(0, 0, 1.5f), 2f, FormKey.Factory(baseKey), false, false, false,
            Primitive: prim is null ? null : new PlacedPrimitiveInfo(prim, bounds));

        var portal = OcclMods.Version(3, "M", Ref("000800:M.esp", "000017:Skyrim.esm", "PortalBox", new Vec3(400, 2, 300)));
        C("PL1 a PlaneMarker with a PortalBox is a plane, placed by its version, full bounds kept",
          portal.Primitive is { Kind: OcclusionPrimitiveKind.PortalBox } p && p.Bounds == new Vector3(400, 2, 300)
          && p.Position == new Vector3(10, 20, 30) && p.Scale == 2f && p.Rotation == new Vec3(0, 0, 1.5f) && portal.Plugin == 3 && portal.Mod == "M",
          portal.Primitive?.ToString() ?? "no primitive");
        var box = OcclMods.Version(3, "M", Ref("000801:M.esp", "000017:Skyrim.esm", "Box", new Vec3(300, 300, 300)));
        C("PL2 a PlaneMarker with a Box is a plane of kind Box", box.Primitive is { Kind: OcclusionPrimitiveKind.Box }, box.Primitive?.ToString() ?? "no primitive");
        var trigger = OcclMods.Version(3, "M", Ref("000802:M.esp", "000123:Skyrim.esm", "Box", new Vec3(300, 300, 300)));
        C("PL3 a Box primitive on another base (a trigger) is not a plane", trigger.Primitive is null);
        var sphere = OcclMods.Version(3, "M", Ref("000803:M.esp", "000017:Skyrim.esm", "Sphere", new Vec3(300, 300, 300)));
        C("PL4 a PlaneMarker with a Sphere primitive is not a plane", sphere.Primitive is null);

        string mods = Path.Combine(Path.GetTempPath(), "occlprobe-selftest", "mods");
        C("MD1 a base game file is the base game", OcclMods.Of("Dawnguard.esm", @"C:\Game\Data\Dawnguard.esm", mods, false, "base game") == "base game");
        C("MD2 with --official-files-as-mods a base game file is its own mod", OcclMods.Of("Dawnguard.esm", @"C:\Game\Data\Dawnguard.esm", mods, true, "base game") == "Dawnguard.esm");
        C("MD3 a plugin in an MO2 mod folder is that folder", OcclMods.Of("A.esp", Path.Combine(mods, "Mod A", "A.esp"), mods, false, "base game") == "Mod A",
          OcclMods.Of("A.esp", Path.Combine(mods, "Mod A", "A.esp"), mods, false, "base game"));
        C("MD4 the unofficial patch and Creation Club files are mods, not the base game",
          OcclMods.Of("Unofficial Skyrim Special Edition Patch.esp", @"C:\Game\Data\Unofficial Skyrim Special Edition Patch.esp", mods, false, "base game") != "base game"
          && OcclMods.Of("ccbgssse001-fish.esm", @"C:\Game\Data\ccbgssse001-fish.esm", mods, false, "base game") != "base game");

        string dir = Path.Combine(Path.GetTempPath(), "occlprobe-selftest-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            string good = Path.Combine(dir, "stations-W.json"), bad = Path.Combine(dir, "stations-noworld.json");
            File.WriteAllText(good, """
            {"schema": "s/1", "worldspace": "01A26F:Skyrim.esm", "stations": [
              {"id": "W:R1", "x": 1, "y": 2, "z": 3, "eyeZ": 123.5, "accepted": true},
              {"id": "W:R2", "x": 5, "y": 6, "z": 7, "eyeZ": 99, "accepted": false}]}
            """);
            File.WriteAllText(bad, """{"stations": []}""");
            var sf = StationFile.Read(good);
            C("ST1 a stations file gives its worldspace and its accepted stations' eyes (eyeZ, not z)",
              sf.Worldspace == FormKey.Factory("01A26F:Skyrim.esm") && sf.Eyes.Count == 1 && sf.Eyes[0].Id == "W:R1" && sf.Eyes[0].Pos == new Vector3(1, 2, 123.5f),
              $"{sf.Worldspace} {sf.Eyes.Count} {string.Join(";", sf.Eyes.Select(e => e.Id + e.Pos))}");
            string? why = null;
            try { StationFile.Read(bad); } catch (InvalidDataException ex) { why = ex.Message; }
            C("ST2 a stations file that names no worldspace is refused", why == "it names no worldspace", why ?? "read");
        }
        finally { Directory.Delete(dir, true); }
        var rule = OcclusionRule.Load(System.Text.Encoding.UTF8.GetBytes("""
            {"identity":"candidate-prefilter-test","minimumEyeDistance":42,"maximumAbsNormalZ":0.001,
             "frozen":false,"boxSilhouette":true,"evidence":["synthetic fixture"]}
            """)).Rule;
        var planeKey = FormKey.Factory("000800:Plane.esp");
        var contentKey = FormKey.Factory("000801:Content.esp");
        var primitive = new OcclusionPrimitive(OcclusionPrimitiveKind.PortalBox, new Vector3(2000, 2, 1000),
            new Vector3(0, 1000, 0), default, 1f);
        var chains = new OcclusionChains();
        chains.Add(planeKey, new(0, "Plane", false, false, null, false, new Vec3(0, 1000, 0), default, 1f, null, primitive));
        chains.Add(contentKey, new(1, "Content", false, false, null, false, new Vec3(5000, 2000, 0), default, 1f,
            FormKey.Factory("000900:Content.esp"), null));
        var shadow = rule.Shadow(primitive, Vector3.Zero).Shadow;
        C("PF1 unreadable off-origin geometry remains unassessed instead of being pruned as a point",
            OcclCandidates.Evaluate(planeKey, contentKey, Vector3.Zero, shadow, rule, chains, _ => null, "base game")
                is { Kind: AttributionKind.CannotTell, Reason: OcclusionAttribution.ModelUnread });
        C("PF2 known shape bounds outside the shadow are excluded",
            OcclCandidates.Evaluate(planeKey, contentKey, Vector3.Zero, shadow, rule, chains,
                _ => new[] { new SphereBound(new Vector3(5000, 2000, 0), 20) }, "base game") is null);
        C("PF3 an off-origin shape inside the shadow reaches the attribution owner",
            OcclCandidates.Evaluate(planeKey, contentKey, Vector3.Zero, shadow, rule, chains,
                _ => new[] { new SphereBound(new Vector3(0, 2000, 0), 20) }, "base game")
                is { Kind: AttributionKind.Candidate, PlaneMod: "Plane", ContentMod: "Content" });
        var tilted = primitive with { Rotation = new Vec3(MathF.PI / 6, 0, 0) };
        chains.Add(planeKey, new(2, "Plane", false, false, null, false, new Vec3(0, 1000, 0), tilted.Rotation, 1f, null, tilted));
        C("PF4 a refused shadow stays unassessed even when no geometric shortlist is available",
            OcclCandidates.Evaluate(planeKey, contentKey, Vector3.Zero, rule.Shadow(tilted, Vector3.Zero).Shadow, rule, chains,
                _ => new[] { new SphereBound(new Vector3(0, 2000, 0), 20) }, "base game")
                is { Kind: AttributionKind.CannotTell, Reason: OcclusionAttribution.RuleRefuses });

        var storedBound = new NifShapeBound(default, 20, default, 20, Array.Empty<int>(), -1);
        var contentVersion = chains.Version(contentKey, null)!;
        C("PF5 complete source spheres remain available", OcclCandidates.PlaceAll(new[] { storedBound, storedBound }, contentVersion)?.Count == 2);
        C("PF6 one invalid source sphere makes the bounds incomplete", OcclCandidates.PlaceAll(
            new[] { storedBound, storedBound with { ModelRadius = float.NaN } }, contentVersion) is null);
        C("PF7 absent source bounds remain unknown", OcclCandidates.PlaceAll(Array.Empty<NifShapeBound>(), contentVersion) is null);
        chains.Add(contentKey, contentVersion with { FactsComplete = false });
        C("PF8 incomplete record facts cannot be pruned using a fabricated placement",
            OcclCandidates.Evaluate(planeKey, contentKey, Vector3.Zero, shadow, rule, chains,
                _ => new[] { new SphereBound(new(5000, 2000, 0), 20) }, "base game") is { Kind: AttributionKind.CannotTell, Reason: OcclusionAttribution.RecordUnread });

        string auditDir = Path.Combine(Path.GetTempPath(), "occl-audit-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(auditDir);
        string auditRequest = Path.Combine(auditDir, "keys.txt"), auditOutput = Path.Combine(auditDir, "audit.json");
        void AuditRefuses(string name, string input)
        {
            File.WriteAllText(auditRequest, input);
            try { OcclAudit.Write(null!, "", auditRequest, auditOutput); C(name, false); }
            catch (InvalidDataException) { C(name, !File.Exists(auditOutput)); }
        }
        try
        {
            AuditRefuses("AU1 empty audit refuses before reading an order or creating a report", "\n");
            AuditRefuses("AU2 malformed audit key refuses before reading an order or creating a report", "not-a-key");
            AuditRefuses("AU3 audit request over the bound refuses without truncation", string.Join('\n', Enumerable.Range(1, 257).Select(i => $"{i:X6}:Skyrim.esm")));
            File.WriteAllText(auditOutput, "preserve existing evidence");
            try { OcclAudit.Write(null!, "", auditRequest, auditOutput); C("AU4 audit refuses to replace evidence", false); }
            catch (IOException) { C("AU4 audit refuses to replace evidence", File.ReadAllText(auditOutput) == "preserve existing evidence"); }
        }
        finally
        {
            File.Delete(auditRequest); File.Delete(auditOutput); Directory.Delete(auditDir);
        }

        const string viewRequest = """
            {"schema":"occlprobe/view-audit-request/1","views":[
              {"id":"sample","plane":"000800:Plane.esp","content":"000801:Content.esp","eye":[1,2,3]}]}
            """;
        var request = OcclViewAudit.ReadRequest(System.Text.Encoding.UTF8.GetBytes(viewRequest));
        C("VA1 exact requested pair and eye survive parsing", request.Count == 1 && request[0].Id == "sample"
            && request[0].Plane == planeKey && request[0].Content == contentKey && request[0].Eye == new Vector3(1, 2, 3));
        void ViewRefuses(string name, string input)
        {
            try { OcclViewAudit.ReadRequest(System.Text.Encoding.UTF8.GetBytes(input)); C(name, false); }
            catch (InvalidDataException) { C(name, true); }
        }
        ViewRefuses("VA2 empty view inventory refuses", """{"schema":"occlprobe/view-audit-request/1","views":[]}""");
        ViewRefuses("VA3 unknown request fields refuse", viewRequest.Replace("\"id\":", "\"unexpected\":0,\"id\":"));
        ViewRefuses("VA4 duplicate request fields refuse", viewRequest.Replace("\"id\":", "\"id\":\"duplicate\",\"id\":"));
        ViewRefuses("VA5 nonfinite eye refuses", viewRequest.Replace("[1,2,3]", "[1e99,2,3]"));
        ViewRefuses("VA6 malformed pair key refuses", viewRequest.Replace("000800:Plane.esp", "invalid"));
        ViewRefuses("VA7 incomplete eye refuses", viewRequest.Replace("[1,2,3]", "[1,2]"));
        ViewRefuses("VA8 over-limit request refuses without truncation", System.Text.Json.JsonSerializer.Serialize(new
        {
            schema = "occlprobe/view-audit-request/1",
            views = Enumerable.Range(0, 129).Select(i => new { id = i.ToString(), plane = planeKey.ToString(), content = contentKey.ToString(), eye = new[] { 1, 2, 3 } })
        }));

        var supplied = OcclusionRule.Load(OcclCheck.HeldRule());
        C("The optional search widens upright panels only", supplied.Sha256 == "95A17E5C21A5BEF2812BBF83E5BAD9C4F8A564F6013E5091067FB769E5BE1E76"
            && supplied.Rule.UprightTolerance == .021f && supplied.Rule.MaximumAbsNormalZ == .001f,
            $"packaged {supplied.Sha256}, upright {supplied.Rule.UprightTolerance}, horizontal {supplied.Rule.MaximumAbsNormalZ}");
        OcclDirectedSelfTest.Run(C);
        OcclShapesSelfTest.Run(C);
        OcclFloorSelfTest.Run(C);
        OcclStationFactsSelfTest.Run(C);
        OcclNavScopeSelfTest.Run(C);
        OcclDirectedContextSelfTest.Run(C);
        OcclAssetsSelfTest.Run(C);
        OcclDirectedSearchSelfTest.Run(C, renderDriver);
        OcclRenderSelfTest.Run(C);
        Console.WriteLine($"occlprobe self-test: {ran - failed} of {ran} passed");
        return failed == 0 ? 0 : 1;
    }
}
