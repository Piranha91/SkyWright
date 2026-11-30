using System.Numerics;
using System.Text.Json;
using HarnessShared;
using SkyWright.Core;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Engine;

static partial class DoorSelfTest
{
    static TriangleSoup ArrivalBox(Vector3 lo, Vector3 hi) => new(new[] {
        new Vector3(lo.X,lo.Y,lo.Z), new Vector3(hi.X,lo.Y,lo.Z), new Vector3(hi.X,hi.Y,lo.Z), new Vector3(lo.X,hi.Y,lo.Z),
        new Vector3(lo.X,lo.Y,hi.Z), new Vector3(hi.X,lo.Y,hi.Z), new Vector3(hi.X,hi.Y,hi.Z), new Vector3(lo.X,hi.Y,hi.Z) },
        new[] { 0,2,1, 0,3,2, 4,5,6, 4,6,7, 0,1,5, 0,5,4, 1,2,6, 1,6,5, 2,3,7, 2,7,6, 3,0,4, 3,4,7 });

    static void ArrivalReads(string dir, Action<string, string, string?> line)
    {
        Directory.CreateDirectory(dir);
        var master = new Build(M); var patch = new Build(B);
        var home = K(M, 0xB00); var room = K(M, 0xB01); var remote = K(M, 0xB02);
        var d1 = K(M, 0xB10); var d2 = K(M, 0xB11); var far1 = K(M, 0xB12); var far2 = K(M, 0xB13);
        var floorBase = K(M, 0xB20); var wallBase = K(M, 0xB21); var unreadBase = K(M, 0xB22);
        var lower = K(M, 0xB30); var upper = K(M, 0xB31); var wall = K(M, 0xB32); var highNav = K(M, 0xB41);
        master.Mod.Doors.Add(new Door(DoorBase, Rel));
        foreach (var (key, path) in new[] { (floorBase, "arrival-floor.nif"), (wallBase, "arrival-wall.nif"), (unreadBase, "never-read.nif") })
            master.Mod.Statics.Add(new Static(key, Rel) { Model = new Model { File = path } });
        PlacedObject Object(FormKey key, FormKey model, float z)
        {
            var placed = new PlacedObject(key, Rel) { Placement = new Placement { Position = new P3Float(0, 0, z) } };
            placed.Base.SetTo(model); return placed;
        }
        master.Interior(home, "ArrivalHome").Temporary.Add(Door(d1, 800, 900, 0, far1, (0, 0, 5)));
        master.Interior(home, "ArrivalHome").Temporary.Add(Door(d2, 800, 950, 0, far2, (15, 0, 5)));
        master.Interior(room, "ArrivalRoom").Temporary.Add(Door(far1, 700, 800, 900, d1, (0, 0, 0)));
        master.Interior(room, "ArrivalRoom").Temporary.Add(Door(far2, 700, 850, 900, d2, (0, 0, 0)));
        master.Interior(room, "ArrivalRoom").Temporary.Add(Object(lower, floorBase, 0));
        master.Interior(room, "ArrivalRoom").Temporary.Add(Object(upper, floorBase, 200));
        master.Interior(room, "ArrivalRoom").Temporary.Add(Object(wall, wallBase, 0));
        master.Interior(room, "ArrivalRoom").NavigationMeshes.Add(Floor(K(M, 0xB40), room, 0, 0, 180, 10));
        master.Interior(room, "ArrivalRoom").NavigationMeshes.Add(Floor(highNav, room, 0, 0, 180, 210));
        master.Interior(remote, "ArrivalUnrelated").Temporary.Add(Object(K(M, 0xB50), unreadBase, 0));
        patch.Interior(room, "ArrivalRoom").Temporary.Add(Object(upper, floorBase, 400));
        patch.Interior(room, "ArrivalRoom").NavigationMeshes.Add(Floor(highNav, room, 0, 0, 180, 410));
        master.File(); patch.File();
        string masterPath = Path.Combine(dir, M.FileName.String), patchPath = Path.Combine(dir, B.FileName.String);
        master.Mod.BeginWrite.ToPath(masterPath).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();
        using (var overlay = SkyrimMod.CreateFromBinaryOverlay(masterPath, Rel))
            patch.Mod.BeginWrite.ToPath(patchPath).WithLoadOrder(new ISkyrimModGetter[] { overlay }).Write();
        var input = new DoorInput(new[] { masterPath, patchPath }, new HashSet<string> { "ArrivalHome" }, Path.Combine(dir, "cache"));
        var doors = DoorScan.Run(input);
        string data = Path.Combine(dir, "data"), mods = Path.Combine(dir, "mods"), overwrite = Path.Combine(dir, "overwrite");
        foreach (string folder in new[] { Path.Combine(data, "meshes"), mods, overwrite }) Directory.CreateDirectory(folder);
        string floorPath = Path.Combine(data, "meshes", "arrival-floor.nif");
        File.WriteAllBytes(floorPath, new byte[] { 1 }); File.WriteAllBytes(Path.Combine(data, "meshes", "arrival-wall.nif"), new byte[] { 2 });
        StationFloorModel Decode(byte[] bytes)
        {
            var soup = bytes[0] == 1 ? ArrivalBox(new(-100, -100, -10), new(100, 100, 0)) : ArrivalBox(new(20, -100, 0), new(40, 100, 100));
            return new((SpatialOverlap.SoupBounds(soup), soup), true, "fixture collision", null);
        }
        using var resolver = AssetResolver.Build(overwrite, mods, data, Array.Empty<string>(), Array.Empty<ActiveArchive>());
        var options = new DoorArrivalOptions(new(0, 100, 10));
        var report = DoorArrivalRead.Run(input, doors, new(resolver), options, decoder: Decode);
        DoorArrivalFact Fact(FormKey key, string view) => report.Facts.Single(f => f.Door == key.ToString() && f.View == view);
        float[] Up(DoorArrivalFact fact) => fact.Surfaces.Where(s => s.Up).Select(s => s.Height).Distinct().Order().ToArray();
        line("DA1", "arrivals share destination scenes and model decoding across own and combined views",
            report.SearchCompleted && report.Facts.Count == 4 && report.Cost.ScenesBuilt == 2 && report.Cost.ViewsRead == 2
            && report.Cost.ModelDecodes == 2 && report.Cost.PartnerPreparations == 2 ? null : JsonSerializer.Serialize(report.Cost));
        line("DA2", "declared arrival and each view retain every physical storey and its owner",
            Up(Fact(d1, "own")).SequenceEqual(new[] { 0f, 200f }) && Up(Fact(d1, "combined")).SequenceEqual(new[] { 0f, 400f })
            && Fact(d1, "combined").Surfaces.Any(s => s.Reference == upper.ToString() && s.Height == 400)
            && report.Facts.All(f => f.Domain?.DestinationCell == room.ToString() && f.Domain.Interior && f.Domain.RecordCells.Count == 1)
                ? null : JsonSerializer.Serialize(report.Facts.Select(f => new { f.Door, f.View, f.Surfaces, f.Domain })));
        line("DA3", "all navigation storeys survive independently of the physical floor",
            Fact(d1, "combined").NavmeshCandidates.Select(n => n.Height).Distinct().Order().SequenceEqual(new[] { 10f, 410f })
            && Fact(d1, "own").NavmeshCandidates.Select(n => n.Height).Distinct().Order().SequenceEqual(new[] { 10f, 210f })
            && report.Facts.All(f => f.LocalNavComplete && f.NavmeshCandidates.All(n => n.ComponentSize > 0)) ? null : "a navmesh storey disappeared or became a floor");
        line("DA4", "capsule queries preserve clear and intersecting arrivals in the same scene",
            Fact(d1, "combined").BodyStatus.StartsWith("clear", StringComparison.Ordinal)
            && Fact(d2, "combined").BodyStatus == "meets authored geometry"
            && Fact(d2, "combined").Collision.Any(c => c.Reference == wall.ToString() && c.Reading?.Decision == "meets")
            && report.Facts.All(f => f.GeometryComplete) ? null : JsonSerializer.Serialize(report.Facts.Select(f => new { f.Door, f.View, f.BodyStatus, f.Unassessed })));
        line("DA5", "unrelated missing models never enter destination geometry or input receipts",
            report.Assets.Count == 2 && report.Assets.All(a => !a.RelativePath.Contains("never-read", StringComparison.Ordinal)) ? null : "unrelated asset read");
        var savedRow = doors.Rows[0];
        doors.Rows[0] = savedRow with { Win = savedRow.Win with { ArrivalInterior = false, World = null, AreaCells = Array.Empty<FormKey>() } };
        try
        {
            var refused = DoorArrivalRead.Run(input, doors, new(resolver), options, decoder: Decode);
            var fact = refused.Facts.Single(f => f.Door == savedRow.Door.ToString() && f.View == "combined");
            line("DA16", "arrival geometry honors the scan's unread destination instead of rediscovering it",
                !fact.GeometryComplete && fact.Domain is null && fact.Unassessed.Any(s => s.Contains("destination cell"))
                && refused.Facts.Single(f => f.Door == savedRow.Door.ToString() && f.View == "own").GeometryComplete
                    ? null : "arrival geometry replaced the scan's destination decision");
        }
        finally { doors.Rows[0] = savedRow; }
        var noBody = DoorArrivalRead.Run(input, doors, new(resolver), new(), decoder: Decode);
        line("DA6", "omitting a body hypothesis preserves support and nav facts without inventing a clearance verdict",
            noBody.Facts.All(f => f.BodyHypothesis is null && f.BodyStatus.StartsWith("unmeasured", StringComparison.Ordinal)
                && f.Collision.All(c => c.Reading is null) && f.Surfaces.Count > 0 && f.NavmeshCandidates.Count > 0)
            && noBody.Cost.PartnerPreparations == 0 ? null : "an implicit actor body was used");
        var unread = DoorArrivalRead.Run(input, doors, new(resolver), options, decoder: _ => new(null, false, "unread", "fixture unread collision"));
        line("DA7", "unread collision cannot become clear while readable navigation remains independent",
            unread.Facts.All(f => !f.GeometryComplete && f.LocalNavComplete && f.NavmeshCandidates.Count > 0
                && f.BodyStatus.StartsWith("unmeasured", StringComparison.Ordinal) && f.Unassessed.Count > 0) ? null : "unknown collision became absence or erased nav facts");
        var stopped = DoorArrivalRead.Run(input, doors, new(resolver), options, new CancellationToken(true), Decode);
        line("DA8", "cancelled work preserves every unvisited arrival explicitly", !stopped.SearchCompleted && stopped.Facts.Count == 4
            && stopped.Facts.All(f => !f.GeometryComplete && f.Surfaces.Count == 0 && f.Unassessed.Any(s => s.Contains("not visited", StringComparison.Ordinal)))
            && stopped.Cost.ModelDecodes == 0 ? null : "cancelled work disappeared or supplied a negative");
        doors.ArrivalFacts = report;
        string emit = Path.Combine(dir, "arrivals.json"); DoorEmit.Write(emit, doors, null, null, "fixture", null);
        using (var json = JsonDocument.Parse(File.ReadAllBytes(emit + ".doors.json")))
        {
            var saved = json.RootElement.GetProperty("arrivalFacts");
            line("DA9", "sidecar retains the body hypothesis, every view and readable graph locations",
                saved.GetProperty("Schema").GetString() == DoorArrivalRead.Schema && saved.GetProperty("Facts").GetArrayLength() == 4
                && saved.GetProperty("Facts")[0].GetProperty("Graph").GetProperty("ComponentSizes")[0].GetProperty("Centroid").GetArrayLength() == 3
                && saved.GetProperty("Facts")[0].GetProperty("BodyHypothesis").GetProperty("Radius").GetSingle() == 10 ? null : "facts lost at serialization");
        }
        line("DA10", "physical facts do not admit the held character or player clauses", doors.Rows.All(r => r.Characters.State == DoorState.NotJudged)
            && DoorEmit.File(doors, null, null, "fixture", null).Coverage!.Where(c => c.Population.Contains("the player", StringComparison.Ordinal)
                || c.Population.Contains("characters walking", StringComparison.Ordinal)).All(c => c.Judged == 0) ? null : "static facts changed behavioral admission");
        var mainCoverage = DoorEmit.File(doors, null, null, "fixture", null).Coverage!;
        line("DA14", "the primary bundle output retains separate static measurement coverage",
            mainCoverage.Any(c => c.Population == "load doors: physical supporting surfaces" && c.Judged == 4
                && c.Note!.Contains("no actual landing or behavior verdict", StringComparison.Ordinal))
            && mainCoverage.Any(c => c.Population == "load doors: local navigation facts" && c.Judged == 4) ? null : "primary output lost the static coverage");
        doors.ArrivalFacts = stopped;
        var partialCoverage = DoorEmit.File(doors, null, null, "fixture", null).Coverage!;
        line("DA15", "an interrupted arrival phase cannot become a complete negative in bundle coverage",
            partialCoverage.Where(c => c.Population is "load doors: physical supporting surfaces" or "load doors: local navigation facts")
                .All(c => c.Judged == 0 && c.Unjudgeable!.Values.Sum() == 4) ? null : "unvisited arrivals became judged");
        doors.ArrivalFacts = report;
        bool changed = false;
        try
        {
            DoorArrivalRead.Run(input, doors, new(resolver), options, decoder: bytes =>
            { if (bytes[0] == 1) File.WriteAllBytes(floorPath, new byte[] { 3 }); return Decode(bytes); });
        }
        catch (IOException) { changed = true; }
        finally { File.WriteAllBytes(floorPath, new byte[] { 1 }); }
        line("DA11", "publication verifies consumed asset bytes after all queries", changed ? null : "changed physical input was published");
        bool badBody = false;
        try { new DoorArrivalOptions(new(0, 10, 20)).Validate(); } catch (ArgumentException) { badBody = true; }
        line("DA12", "a capsule hypothesis cannot silently exceed its declared height", badBody ? null : "invalid body dimensions accepted");
        var planar = DoorArrivalRead.Run(input, doors, new(resolver), new(), decoder: bytes =>
        {
            if (bytes[0] != 1) return Decode(bytes);
            var soup = new TriangleSoup(new[] { new Vector3(-100,-100,0), new Vector3(100,-100,0),
                new Vector3(100,100,0), new Vector3(-100,100,0) }, new[] { 0,1,2, 0,2,3 });
            return new((SpatialOverlap.SoupBounds(soup), soup), true, "fixture planar collision", null);
        });
        line("DA13", "finite flat collision retains support surfaces without claiming a closed volume",
            planar.Facts.All(f => f.GeometryComplete && Up(f).SequenceEqual(f.View == "own" ? new float[] { 0,200 } : new float[] { 0,400 })
                && f.BodyStatus.StartsWith("unmeasured", StringComparison.Ordinal)) ? null : "zero-thickness floor was discarded");
    }
}
