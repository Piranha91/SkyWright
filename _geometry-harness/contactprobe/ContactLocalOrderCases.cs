using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

static class ContactLocalOrderCases
{
    public static void Run(Action<string, bool, string> check)
    {
        var mod = new ModKey("LocalContact", ModType.Plugin);
        FormKey K(uint id) => new(mod, id);
        var room = K(1); var farRoom = K(2); var a = K(11); var b = K(12); var dep = K(13);
        var big = new Aabb(new(-1000, -10, -10), new(10, 10, 10), false);
        var small = new Aabb(new(-50, -10, -10), new(10, 10, 10), false);
        var query = new Aabb(new(-1, -1, -1), new(1, 1, 1), false);
        RefGeometry Body(Aabb box, float radius = 0)
        {
            var core = ContactIndex.BoxSoup(box);
            core = core with { TriangleRadii = Enumerable.Repeat(radius, core.TriangleCount).ToArray() };
            return new(box, core, core, 'c', 'c', true, Array.Empty<(string, string)>(), false);
        }
        var geometry = new Dictionary<FormKey, RefGeometry> { [a] = Body(big), [b] = Body(small), [dep] = Body(query) };
        var hash = new BoxHash<FormKey>(); hash.Add(room, small, b); hash.Add(room, big, a);
        check("LQ0 legacy traversal changes with an unrelated broad radius",
            hash.Near(room, query, 10).Select(n => n.Item).SequenceEqual(new[] { b, a })
            && hash.Near(room, query, 1010).Select(n => n.Item).SequenceEqual(new[] { a, b }), "same two eligible bodies");
        foreach (bool local in new[] { false, true })
        {
            var index = new ContactIndex(k => geometry.GetValueOrDefault(k), 64L << 20) { LocalQueryOrder = local, ReadRadius = true };
            var pose = new Snap(0, default, room, false, false, FormKey.Null);
            var first = index.BestContact(dep, 0, dep, pose, query, hash, _ => (pose, 0), (k, _) => k, out int one);
            index.RetainHostReach(1000);
            var second = index.BestContact(dep, 0, dep, pose, query, hash, _ => (pose, 0), (k, _) => k, out int two);
            check("LQ1 " + local + ": actual equal-ranked contacts expose or remove the global-radius dependency",
                one == 2 && two == 2 && first is not null && second is not null
                && (local ? first == second && first.Against == a : first.Against == b && second.Against == a),
                $"{first?.Against} -> {second?.Against}; tested {one}/{two}");
        }
        var nearBase = K(21); var radiusBase = K(22); var unknownBase = K(23); var nearDep = K(31); var farDep = K(32);
        geometry[nearBase] = Body(query); geometry[radiusBase] = Body(query, 2000);
        foreach (bool local in new[] { false, true })
        {
            var index = new ContactIndex(k => geometry.GetValueOrDefault(k), 64L << 20) { LocalQueryOrder = local, ReadRadius = true, Reach = 1, BoxBand = 10 };
            foreach (var key in new[] { nearBase, radiusBase, unknownBase }) index.Index.BaseInfo[key] = ("Static", "body");
            index.Index.Record(0, room, FormKey.Null, new(nearDep, "PlacedObject", null, new(100, 0, 0), default, 1, nearBase, false, false, false));
            index.Index.Record(0, farRoom, FormKey.Null, new(farDep, "PlacedObject", null, default, default, 1, radiusBase, false, false, false));
            var deps = index.DependentSnaps(new());
            var seeds = new[] { (nearBase, new Snap(0, default, room, false, false, FormKey.Null)) };
            var domain = index.AffectedDependents(seeds, deps);
            check("LQ2 " + local + ": a foreign-space radius cannot enlarge a local dependency question",
                domain.Dependents.Contains(nearDep) == !local && !domain.WholeOrder && domain.WholeSpaces.Count == 0, "100-unit gap, zero local radius");
            index.Index.Record(1, farRoom, FormKey.Null, new(farDep, "PlacedObject", null, default, default, 1, unknownBase, false, false, false));
            var changed = index.AffectedDependents(seeds, deps);
            check("LQ3 " + local + ": unknown changed bodies in another space cannot be affected by this seed",
                changed.Dependents.Contains(farDep) == !local, "base-only foreign change");
        }
    }
}
