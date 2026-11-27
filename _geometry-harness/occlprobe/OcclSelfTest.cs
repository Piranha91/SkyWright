using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

/// <summary>occlprobe's own known answers (its reading of the records and the station files; the attribution rule's
/// cases are the Engine's OcclusionAttributionTests). No game data.</summary>
static class OcclSelfTest
{
    public static int Run()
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
        Console.WriteLine($"occlprobe self-test: {ran - failed} of {ran} passed");
        return failed == 0 ? 0 : 1;
    }
}
