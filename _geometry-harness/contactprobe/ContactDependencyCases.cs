using HarnessShared;
using HousecarlCore;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;

static class ContactDependencyCases
{
    public static void Run(Action<string, bool, string> check)
    {
        var mod = new ModKey("ContactDomain", ModType.Plugin);
        FormKey K(uint id) => new(mod, id);
        var box = new Aabb(new(-10, -10, -10), new(10, 10, 10), false);
        RefGeometry Body(float radius)
        {
            var core = ContactIndex.BoxSoup(box);
            var soup = core with { TriangleRadii = Enumerable.Repeat(radius, core.TriangleCount).ToArray() };
            return new(box, soup, soup, 'c', 'c', true, Array.Empty<(string, string)>(), false);
        }
        var geometry = new Dictionary<FormKey, RefGeometry> { [K(1)] = Body(50), [K(2)] = Body(100) };
        var idx = new ContactIndex(k => geometry.GetValueOrDefault(k)) { ReadRadius = true, Reach = 1, BoxBand = 10 };
        foreach (var k in new[] { K(1), K(2), K(3) }) idx.Index.BaseInfo[k] = ("Static", "body");
        var cell = K(10); var dependent = K(20);
        idx.Index.Record(0, cell, FormKey.Null, new PlacedRef(dependent, "PlacedObject", null,
            new(250, 0, 0), default, 2, K(2), false, false, false));
        var hash = idx.DependentSnaps(new());
        var pose = new Snap(0, default, cell, false, false, FormKey.Null);
        var padded = idx.AffectedDependents(new[] { (K(1), pose) }, hash);
        check("CD-1 collision radii and dependent scale keep a relation beyond the core reach",
            padded.Dependents.SetEquals(new[] { dependent }) && padded.WholeSpaces.Count == 0 && !padded.WholeOrder, "");
        var distant = idx.AffectedDependents(new[] { (K(1), pose with { Pos = new(-1000, 0, 0) }) }, hash);
        check("CD-2 known distant geometry keeps an empty local domain", distant.Dependents.Count == 0 && distant.WholeSpaces.Count == 0, "");
        foreach (var body in new[] { K(3), K(4) })
        {
            var missing = idx.AffectedDependents(new[] { (body, pose) }, hash);
            check("CD-3 missing geometry or base metadata retains the whole affected space",
                missing.WholeSpaces.SetEquals(new[] { cell }) && !missing.WholeOrder, body.ToString());
        }
        var unknownSpace = idx.AffectedDependents(new[] { (K(3), pose with { Cell = FormKey.Null }) }, hash);
        check("CD-4 unbounded placement space retains the whole order", unknownSpace.WholeOrder, "");
        var asset = idx.AffectedDependents(new[] { (K(1), pose) }, hash, assetCounterfactualUnknown: _ => true);
        check("CD-5 the winning mesh cannot certify the removed mesh's extent", asset.WholeSpaces.Contains(cell) && asset.Queries == 0, "");
        var unrelatedAsset = idx.AffectedDependents(new[] { (K(1), pose) }, hash, assetCounterfactualUnknown: k => k == K(2));
        check("CD-6 unrelated provided meshes do not widen a known body's domain", unrelatedAsset.WholeSpaces.Count == 0 && unrelatedAsset.Queries == 1, "");
        idx.RetainHostReach(500); idx.RetainHostReach(5);
        var host = new MovedHost(K(30), pose, 0, pose, HostChange.Moved, 0, K(1), K(1), false);
        check("CD-7 skipped historical radius survives into later passes and never shrinks",
            idx.HostReachFloors(new[] { host }, hash, Array.Empty<HashSet<int>>()).Single() == 500, "");
        var longBox = new Aabb(new(-300, -10, -10), new(300, 10, 10), false);
        var longSoup = ContactIndex.BoxSoup(longBox);
        geometry[K(5)] = new(longBox, longSoup, longSoup, 'c', 'c', true, Array.Empty<(string, string)>(), false);
        var changed = new ContactIndex(k => geometry.GetValueOrDefault(k)) { Reach = 1, BoxBand = 10 };
        foreach (var k in new[] { K(1), K(2), K(5) }) changed.Index.BaseInfo[k] = ("Static", "body");
        PlacedRef Dep(FormKey b) => new(dependent, "PlacedObject", null, new(250, 0, 0), default, 1, b, false, false, false);
        changed.Index.Record(0, cell, FormKey.Null, Dep(K(2)));
        changed.Index.Record(1, cell, FormKey.Null, Dep(K(5)));
        var originalHash = changed.DependentSnaps(new());
        var changedDomain = changed.AffectedDependents(new[] { (K(1), pose) }, originalHash);
        check("CD-8 a base-only dependent change extends beyond its authoring hash",
            changed.Index.History.Of(dependent)!.Count == 1 && originalHash.Near(cell, box, 10).Count() == 0
            && changedDomain.Dependents.Contains(dependent) && changedDomain.WholeSpaces.Count == 0, "");
        var enormous = new Aabb(new(-100000, -100000, -10), new(100000, 100000, 10), false);
        var enormousSoup = ContactIndex.BoxSoup(enormous);
        geometry[K(6)] = new(enormous, enormousSoup, enormousSoup, 'c', 'c', true, Array.Empty<(string, string)>(), false);
        changed.Index.BaseInfo[K(6)] = ("Static", "enormous");
        var bounded = changed.AffectedDependents(new[] { (K(6), pose) }, originalHash);
        check("CD-9 excessive discovery area retains the space without scanning empty tiles",
            bounded.Queries == 0 && bounded.WholeSpaces.Contains(cell), "");
        changed.Index.Record(2, cell, FormKey.Null, Dep(K(6)));
        var giantDependent = changed.AffectedDependents(new[] { (K(1), pose) }, originalHash);
        check("CD-10 oversized changed dependent stays affected without an enormous secondary hash",
            giantDependent.Dependents.Contains(dependent) && giantDependent.WholeSpaces.Count == 0, "");
        check("CD-11 tile allowance is inclusive and rejects coordinate overflow",
            hash.WithinWorkBudget(box, 0, 4) && !hash.WithinWorkBudget(box, 0, 3)
            && !hash.WithinWorkBudget(new Aabb(new(float.MaxValue, 0, 0), new(float.MaxValue, 1, 1), false), 0, 4), "");
    }
}
