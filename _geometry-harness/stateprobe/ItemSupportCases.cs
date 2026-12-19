using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

// State evaluator through both contact paths. Coordinates in world units. A's long axis becomes X.
static class ItemSupportCases
{
    public static void Run(ProbeSelfTest t)
    {
        var mod = new ModKey("Support", ModType.Plugin);
        FormKey K(uint id) => new(mod, id);
        var cell = K(1); var root = K(2); var a = K(3); var b = K(4); var item = K(5);
        var marker = K(101); var body = K(102); var shelf = K(103); var spare = K(105);
        static RefGeometry Mesh(float x, float y, float z)
        {
            var box = new Aabb(new(-x, -y, -z), new(x, y, z), false);
            var soup = ContactIndex.BoxSoup(box);
            return new(box, soup, soup, 'c', 'c', true, [], false);
        }

        void Case(string name, Vec3 pos, bool departing = false, bool expected = false, string evidence = "items",
                  bool replace = false, bool fixedObject = false, bool mesh = false, float scale = 1,
                  float pitch = 0, char itemSource = 'c', string? candidate = null, bool uncertain = false)
        {
            var index = new ContactIndex(k => k == body ? Mesh(2, 2, 2) with { DepSrc = itemSource }
                : k == shelf ? Mesh(60, 20, 10) : null, 32L << 20);
            var idx = index.Index;
            idx.BaseInfo[marker] = ("Static", "CollisionMarker");
            idx.BaseIsMarker.Add(marker);
            idx.BaseInfo[spare] = ("Static", "SecondMarker");
            idx.BaseIsMarker.Add(spare);
            idx.BaseInfo[body] = (fixedObject ? "Static" : "Ingredient", "Subject");
            idx.BaseInfo[shelf] = ("Static", "Shelf");
            void Place(FormKey key, FormKey basis, Vec3 at, Vec3 bounds = default, float angle = 0, bool linked = false, bool opposite = false) =>
                idx.Record(0, cell, FormKey.Null, new(key, "PlacedObject", null, at, new(key == a ? pitch : 0, 0, angle),
                    basis == marker ? scale : 1f, basis, false, false, false, linked ? root : null, opposite,
                    Primitive: basis == marker ? new("Box", bounds) : null));
            Place(root, K(104), new(0, 0, 500));
            if (mesh) Place(a, shelf, new(100, 200, 30), linked: departing);
            else Place(a, marker, new(100, 200, 30), new(40, 120, 20), MathF.PI / 2, departing);
            Place(b, marker, replace ? new(150, 200, 35) : new(100, 400, 20), new(20, 20, 10));
            if (candidate is not null)
            {
                // The spare is already present and stays enabled unless it shares the departing switch.
                float x = candidate == "far" ? 173 : candidate == "edge" ? 172 : 150;
                idx.Record(0, candidate == "other cell" ? K(17) : cell, FormKey.Null,
                    new(K(6), "PlacedObject", null, new(x, 200, 35), new(candidate == "tilt" ? 0.04f : 0, 0, 0),
                        candidate == "scale" ? 1.1f : 1, spare, false, false, false, candidate == "disabled" ? root : null, false,
                        Primitive: candidate == "no primitive" ? null : new(candidate == "sphere" ? "Sphere" : "Box", new(20, 20, 10))));
            }
            Place(item, body, pos, linked: !departing, opposite: !departing);
            List<PrimitiveMeasurement> table = [new("base", marker.ToString(), "none", evidence == "pass" ? "not_solid" : "solid", [evidence], "fixture")];
            if (candidate is "pass" or "player" or "scale" or "tilt" or "sphere")
                table.Add(new("base", spare.ToString(), "none", candidate == "pass" ? "not_solid" : "solid",
                    candidate == "player" ? ["player"] : ["items"], "spare"));
            var ev = new StateEvaluator(index, SwitchIndex.Build(idx))
            {
                PrimitiveTable = evidence == "absent" ? null : table
            };
            var counts = new StateTally();
            var rows = ev.Evaluate(new StateArm(name, [root]), _ => false, _ => false, counts);
            bool ok = departing
                ? uncertain ? counts.ContactUnmeasured == 1 && rows.Count == 0 && counts.ReSupported == 0
                    : replace ? counts.ReSupported == 1 && rows.Count == 0 && counts.ContactUnmeasured == 0
                    : expected ? rows.Count == 1 && rows[0] is { Relation: ContactRelation.Supported, ContactVerdict: ContactVerdict.Stranded }
                        && rows[0].Member == a && rows[0].Other == item && counts.ContactUnmeasured == 0
                    : rows.Count == 0
                : counts.TouchingOnArrival == (expected ? 1 : 0) && counts.FloatingOnArrival == (expected ? 0 : 1) && rows.Count == 0;
            t.Check("item support " + name, ok && index.Summary(marker) is null && index.GeomOf(marker) is null,
                $"touching {counts.TouchingOnArrival}, floating {counts.FloatingOnArrival}, supported again {counts.ReSupported}, unmeasured {counts.ContactUnmeasured}, rows {rows.Count}");
            if (departing && expected && mesh)
                t.Check("movable shelf wording " + name, rows.Count == 1 && !rows[0].PrimitiveBox
                    && rows[0].Why.Contains("Item movement was not tested") && !rows[0].Why.Contains("cell load")
                    && !rows[0].Why.Contains("invisible") && float.IsNaN(rows[0].Distance),
                    rows.FirstOrDefault()?.Why ?? "no row");
        }

        Vec3 onA = new(150, 200, 42);
        Case("turned and offset A", onA, expected: true);
        Case("A misses on the short axis", new(100, 250, 42));
        Case("B shares the base", new(100, 400, 27), expected: true);
        Case("B does not inherit A's size", new(150, 400, 27));
        Case("5 unit gap exceeds epsilon", new(150, 200, 47));
        Case("no table", onA, evidence: "absent");
        Case("pass-through", onA, evidence: "pass");
        Case("player only", onA, evidence: "player");
        Case("unmeasured scale", onA, scale: 1.1f);
        Case("tilted top not tested", new(100, 200, 42), pitch: 0.01f);
        Case("render fallback", onA, itemSource: 'r');
        Case("fixed attachment remains out", onA, fixedObject: true);
        Case("side is not support", new(162, 200, 30));
        Case("ordinary mesh", onA, mesh: true, expected: true);
        Case("support leaves", onA, departing: true, expected: true);
        Case("side leaves", new(162, 200, 30), departing: true);
        Case("B remains under the item", onA, departing: true, replace: true);
        Case("B supports after mesh leaves", onA, departing: true, replace: true, mesh: true);
        foreach (string kind in new[] { "unknown", "edge", "scale", "tilt", "sphere", "player" })
            Case("possible replacement " + kind, onA, departing: true, candidate: kind, uncertain: true);
        foreach (string kind in new[] { "pass", "far", "disabled", "other cell", "no primitive" })
            Case("irrelevant replacement " + kind, onA, departing: true, candidate: kind, expected: true);
        Case("measured replacement wins over unknown", onA, departing: true, replace: true, candidate: "unknown");
        Case("shelf with unknown replacement", onA, departing: true, mesh: true, candidate: "unknown", uncertain: true);
        Case("shelf with no table", onA, departing: true, mesh: true, evidence: "absent", candidate: "unknown", uncertain: true);
        Case("shelf without replacement", onA, departing: true, mesh: true, expected: true);
        Case("shelf with pass-through", onA, departing: true, mesh: true, candidate: "pass", expected: true);
    }
}
