using System.Security.Cryptography;
using System.Text.Json;
using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Engine;
using F = HarnessShared.PopulationFixture;

static class PopulationReadFeedSelfTest
{
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true };
    static string Facts(OverlapIndex idx, FormKey key) => JsonSerializer.Serialize(new
    {
        History = idx.History.Of(key), Pose = idx.WinningGeometryPose(key),
        Base = idx.RefBase.GetValueOrDefault(key), Bases = idx.BaseChanges.GetValueOrDefault(key),
        Enable = idx.EnableChanges.GetValueOrDefault(key), Deleted = idx.Deletions.Of(key),
        Touchers = idx.Touchers.GetValueOrDefault(key), Arm = idx.RefArm.GetValueOrDefault(key)
    }, Json);

    static (OverlapIndex Full, OverlapIndex Read, PopulationReadFeed Feed) Index(IReadOnlyList<string> paths,
        PopulationScope population, string cache, IEnumerable<FormKey>? predicateKeys = null)
    {
        var full = new OverlapIndex(); var scoped = new OverlapIndex();
        for (int p = 0; p < paths.Count; p++)
        {
            using var mod = SkyrimMod.CreateFromBinaryOverlay(paths[p], SkyrimRelease.SkyrimSE);
            full.Ingest(p, mod); scoped.IngestRecords(p, WorldRead.TopLevelRecords(mod));
        }
        var feed = PopulationReadFeed.Open(paths, population, cache);
        feed.Populate(scoped, population, predicateKeys ?? []);
        return (full, scoped, feed);
    }

    public static void Check(ProbeSelfTest t, F.Written fixture, string populationFile)
    {
        foreach (bool patched in new[] { false, true })
        {
            var paths = fixture.Order.Where(p => patched || Path.GetFileName(p) is not ("PpDelta.esp" or "PpSkyMod.esp")).ToList();
            var population = PopulationScope.Load(populationFile);
            var (full, local, feed) = Index(paths, population, Path.Combine(t.Root, "population-read"));
            string arm = patched ? "patched" : "unpatched";
            t.Check("PR0 " + arm + ": selected references preserve entire history, base and enable/deletion facts",
                local.History.Refs.All(k => Facts(full, k.Key) == Facts(local, k.Key)), feed.Describe());
            var complete = PopulationScope.Load(populationFile); complete.Bind(full); population.Bind(local);
            t.Check("PR1 " + arm + ": S1-S4 population is identical after acquisition",
                complete.Seeds.SetEquals(population.Seeds), string.Join(", ", complete.Seeds.Except(population.Seeds)));
            t.Check("PR2 " + arm + ": unrelated room omitted; giant and persistent partners retained",
                local.History.Of(F.A2) is null && local.History.Of(F.HA) is not null && local.History.Of(F.PA2) is not null, feed.Describe());
            t.Check("PR3 " + arm + ": missing delta is planning input only",
                (local.History.Of(F.D3) is not null) == patched, "delta placement must never enter unpatched index");
            t.Check("PR4 " + arm + ": all top-level model and texture facts retained",
                full.BaseMesh.Count == local.BaseMesh.Count && full.BaseMesh.All(kv => local.BaseMesh.GetValueOrDefault(kv.Key) == kv.Value)
                && full.TextureSetDiffuse.Count == local.TextureSetDiffuse.Count
                && full.TextureSetDiffuse.All(kv => local.TextureSetDiffuse.GetValueOrDefault(kv.Key) == kv.Value), arm);
            var (_, withPredicate, _) = Index(paths, population, Path.Combine(t.Root, "population-read"), new[] { F.A2 });
            t.Check("PR5 " + arm + ": an out-of-population base predicate retains its complete history",
                Facts(full, F.A2) == Facts(withPredicate, F.A2), "--base rows are independently remeasured");
            bool bounded = false;
            try { PopulationReadFeed.Open(paths, population, Path.Combine(t.Root, "population-read"), 0).Populate(new(), population, []); }
            catch (WorldReadException ex) { bounded = ex.Message.Contains("planning budget", StringComparison.Ordinal); }
            t.Check("PR6 " + arm + ": planning exhaustion requests full walk", bounded, "zero budget");
        }
        Restoration(t);
        CrossSpaceContact(t);
    }

    static void CrossSpaceContact(ProbeSelfTest t)
    {
        const SkyrimRelease rel = SkyrimRelease.SkyrimSE;
        string dir = Path.Combine(t.Root, "population-cross-space"); Directory.CreateDirectory(dir);
        var master = new SkyrimMod(ModKey.FromFileName("PopulationRooms.esm"), rel);
        FormKey K(uint n) => new(master.ModKey, n);
        var body = K(0x800); var origin = K(0x810); var destination = K(0x811);
        var seed = K(0x900); var dependent = K(0x901); var host = K(0x902);
        var outside = K(0x812); var predicate = K(0x903); var replacement = K(0x904);
        master.Statics.Add(new Static(body, rel) { EditorID = "SolidBox", Model = new Model { File = "fixture-box.nif" } });
        void Place(SkyrimMod mod, FormKey cell, params FormKey[] refs)
        {
            var c = new Cell(cell, rel) { Flags = Cell.Flag.IsInteriorCell };
            foreach (var key in refs)
            {
                var r = new PlacedObject(key, rel) { Placement = new Placement { Position = new P3Float(0, 0, 0) } };
                r.Base.SetTo(body); c.Temporary.Add(r);
            }
            MovedRefFixture.FileInterior(mod, c);
        }
        Place(master, origin, seed, dependent); Place(master, destination, host);
        Place(master, outside, predicate, replacement);
        var mover = new SkyrimMod(ModKey.FromFileName("PopulationRoomMover.esp"), rel); Place(mover, destination, dependent);
        var delta = new SkyrimMod(ModKey.FromFileName("PopulationRoomPatch.esp"), rel); Place(delta, origin, seed);
        var paths = new List<string>(); var mods = new List<ISkyrimModGetter>();
        foreach (var mod in new[] { master, mover, delta })
        {
            string path = Path.Combine(dir, mod.ModKey.FileName.String);
            mod.BeginWrite.ToPath(path).WithLoadOrder(mods).Write(); paths.Add(path); mods.Add(mod);
        }
        string manifest = Path.Combine(dir, "population.json");
        File.WriteAllText(manifest, JsonSerializer.Serialize(new { schema = 1, plugins = new[] { new
        { name = delta.ModKey.FileName.String, path = paths[^1], sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(paths[^1]))).ToLowerInvariant() } } }));
        var population = PopulationScope.Load(manifest);
        var box = new Aabb(new(-5, -5, -5), new(5, 5, 5), false);
        var soup = ContactIndex.BoxSoup(box);
        RefGeometry geometry = new(box, soup, soup, 'c', 'c', true, Array.Empty<(string, string)>(), false);
        ContactIndex Index() => new(_ => geometry, 64L << 20) { LocalQueryOrder = true };
        var full = Index(); var scoped = Index();
        var arm = paths.Take(2).ToList();
        for (int p = 0; p < arm.Count; p++)
        {
            using var mod = SkyrimMod.CreateFromBinaryOverlay(arm[p], rel);
            full.Index.Ingest(p, mod); scoped.Index.IngestRecords(p, WorldRead.TopLevelRecords(mod));
        }
        PopulationReadFeed.Open(arm, population, Path.Combine(dir, "world-read"))
            .Populate(scoped.Index, population, [], completePredicateSpaces: true, completeReferenceSpaces: true);
        ArmContact? Contact(ContactIndex index, FormKey key)
        {
            var pose = index.Index.WinningGeometryPose(key)!.Value;
            return index.BestContact(key, 1, body, pose, box, index.PhysicalWinners(), index.WinnerPlacement,
                (k, _) => index.WinnerBase(k), out _);
        }
        var expected = Contact(full, dependent); var got = Contact(scoped, dependent);
        t.Check("PR12 a dependent moved to another room retains all possible replacement hosts there",
            expected is not null && expected.Against == host && got == expected, $"full {expected?.Against}; scoped {got?.Against}");
        var predicateIndex = Index();
        for (int p = 0; p < arm.Count; p++)
        {
            using var mod = SkyrimMod.CreateFromBinaryOverlay(arm[p], rel);
            predicateIndex.Index.IngestRecords(p, WorldRead.TopLevelRecords(mod));
        }
        PopulationReadFeed.Open(arm, population, Path.Combine(dir, "world-read"))
            .Populate(predicateIndex.Index, population, [predicate], completePredicateSpaces: true);
        expected = Contact(full, predicate); got = Contact(predicateIndex, predicate);
        t.Check("PR13 an out-of-population predicate retains every possible replacement host",
            expected is not null && expected.Against == replacement && got == expected,
            $"full {expected?.Against}; scoped {got?.Against}");
    }

    static void Restoration(ProbeSelfTest t)
    {
        const SkyrimRelease rel = SkyrimRelease.SkyrimSE;
        string dir = Path.Combine(t.Root, "population-restoration"); Directory.CreateDirectory(dir);
        var master = new SkyrimMod(ModKey.FromFileName("PopulationParent.esm"), rel);
        FormKey Key(uint n) => new(master.ModKey, n);
        var ancestor = Key(0x900); var parent = Key(0x901); var child = Key(0x902);
        PlacedObject Ref(FormKey k, FormKey? p = null)
        {
            var r = new PlacedObject(k, rel) { Placement = new Placement { Position = new P3Float(1, 2, 3) } };
            if (p is { } pk) { r.EnableParent = new EnableParent(); r.EnableParent.Reference.SetTo(pk); }
            return r;
        }
        Cell Room(SkyrimMod mod, uint n, PlacedObject r)
        {
            var c = new Cell(Key(n), rel) { Flags = Cell.Flag.IsInteriorCell, EditorID = "Room" + n };
            c.Temporary.Add(r); MovedRefFixture.FileInterior(mod, c); return c;
        }
        var irrelevant = Key(0x903);
        Room(master, 0x800, Ref(ancestor));
        Room(master, 0x801, Ref(parent, ancestor)).Temporary.Add(Ref(irrelevant));
        Room(master, 0x802, Ref(child, parent));
        var deletion = new SkyrimMod(ModKey.FromFileName("PopulationDelete.esp"), rel);
        Room(deletion, 0x803, new PlacedObject(ancestor, rel) { IsDeleted = true });
        var restore = new SkyrimMod(ModKey.FromFileName("PopulationRestore.esp"), rel);
        Room(restore, 0x804, new PlacedObject(ancestor, rel));
        var paths = new List<string>(); var mods = new List<ISkyrimModGetter>();
        foreach (var mod in new[] { master, deletion, restore })
        {
            string path = Path.Combine(dir, mod.ModKey.FileName.String);
            mod.BeginWrite.ToPath(path).WithLoadOrder(mods).Write(); paths.Add(path); mods.Add(mod);
        }
        string populationFile = Path.Combine(dir, "population.json");
        File.WriteAllText(populationFile, JsonSerializer.Serialize(new { schema = 1, plugins = new[] { new
        { name = restore.ModKey.FileName.String, path = paths[^1], sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(paths[^1]))).ToLowerInvariant() } } }));
        var pop = PopulationScope.Load(populationFile);
        t.Check("PR7 S1 includes restoration records without placement data", pop.FileRefs.Contains(ancestor), "nondeleted no-placement record");
        foreach (bool restored in new[] { false, true })
        {
            var arm = restored ? paths : paths.Take(2).ToList();
            var (full, local, _) = Index(arm, pop, Path.Combine(dir, "world-read"));
            pop.Bind(local);
            t.Check("PR8 recursive enable children in other rooms are acquired", pop.Seeds.SetEquals(new[] { ancestor, parent, child }), string.Join(", ", pop.Seeds));
            t.Check("PR9 remote deletion and restoration without placement preserve the full history",
                new[] { ancestor, parent, child }.All(k => Facts(full, k) == Facts(local, k))
                && local.Deletions.AtWinner(ancestor) == !restored, restored.ToString());
        }
        var childPatch = new SkyrimMod(ModKey.FromFileName("PopulationChild.esp"), rel);
        Room(childPatch, 0x802, Ref(child, parent));
        string childPath = Path.Combine(dir, childPatch.ModKey.FileName.String);
        childPatch.BeginWrite.ToPath(childPath).WithLoadOrder(mods).Write();
        string childPopulation = Path.Combine(dir, "child-population.json");
        File.WriteAllText(childPopulation, JsonSerializer.Serialize(new { schema = 1, plugins = new[] { new
        { name = childPatch.ModKey.FileName.String, path = childPath, sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(childPath))).ToLowerInvariant() } } }));
        var (whole, selected, _) = Index(paths, PopulationScope.Load(childPopulation), Path.Combine(dir, "world-read"));
        t.Check("PR10 every historical enable ancestor and its remote deletion/restoration is retained",
            new[] { ancestor, parent, child }.All(k => Facts(whole, k) == Facts(selected, k)), "child-only delta, parent and ancestor in separate rooms");
        t.Check("PR11 remote holder cells contribute only requested references",
            selected.History.Of(irrelevant) is null && whole.History.Of(irrelevant) is not null, "unrelated neighbour of parent");
    }
}
