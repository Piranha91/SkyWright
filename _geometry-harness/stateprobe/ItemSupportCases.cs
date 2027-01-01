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
        var marker = K(101); var body = K(102); var shelf = K(103); var spare = K(105); var unread = K(106);
        static RefGeometry Mesh(float x, float y, float z)
        {
            var box = new Aabb(new(-x, -y, -z), new(x, y, z), false);
            var soup = ContactIndex.BoxSoup(box);
            return new(box, soup, soup, 'c', 'c', true, [], false);
        }

        void Case(string name, Vec3 pos, bool departing = false, bool expected = false, string evidence = "items",
                  bool replace = false, bool fixedObject = false, bool mesh = false, float scale = 1,
                  float pitch = 0, char itemSource = 'c', string? candidate = null, bool uncertain = false, bool moved = false, bool sunk = false, bool dynamicBody = false,
                  bool portal = false, bool measured = false, float radius = 0, bool failedShell = false, float itemScale = 1, Vec3? stood = null, float stoodPitch = 0)
        {
            var bodyModel = Mesh(2, 2, 2);
            if (radius > 0)
            {
                var shell = Mesh(2 + radius, 2 + radius, 2 + radius);
                var core = bodyModel.DepSoup with { TriangleRadii = Enumerable.Repeat(radius, bodyModel.DepSoup.TriangleCount).ToArray() };
                bodyModel = new(bodyModel.Box, core, core, 'c', 'c', true, [], false, DepShell: failedShell ? null : shell.DepSoup);
            }
            var index = new ContactIndex(k => k == body ? bodyModel with { DepSrc = itemSource, SolidBodies = dynamicBody ? [("SKYL_CLUTTER", "MO_SYS_SPHERE_STABILIZED")] : [] }
                : k == shelf ? Mesh(60, 20, 10)
                : k == unread && candidate == "phantom" ? Mesh(10, 10, 5) with { HostUsable = false, PhantomOnly = true, HostSrc = 'r', DepSrc = 'r' }
                : null, 32L << 20);
            var idx = index.Index;
            idx.BaseInfo[marker] = ("Static", "CollisionMarker");
            idx.BaseIsMarker.Add(marker);
            idx.BaseInfo[spare] = ("Static", "SecondMarker");
            idx.BaseIsMarker.Add(spare);
            idx.BaseInfo[body] = (fixedObject ? "Static" : dynamicBody ? "MoveableStatic" : "Ingredient", "Subject");
            idx.BaseInfo[shelf] = ("Static", "Shelf");
            void Place(FormKey key, FormKey basis, Vec3 at, Vec3 bounds = default, float angle = 0, bool linked = false, bool opposite = false) =>
                idx.Record(0, cell, FormKey.Null, new(key, "PlacedObject", null, at, new(key == a ? pitch : 0, 0, angle),
                    basis == marker ? scale : basis == body ? itemScale : 1f, basis, false, false, false, linked ? root : null, opposite,
                    Primitive: basis == marker ? new(portal && key == a ? "PortalBox" : "Box", bounds) : null));
            Place(root, K(104), new(0, 0, 500));
            if (mesh) Place(a, shelf, new(100, 200, 30), linked: departing);
            else Place(a, marker, new(100, 200, 30), new(40, 120, 20), MathF.PI / 2, departing);
            Place(b, marker, replace ? new(150, 200, 35) : new(100, 400, 20), new(20, 20, 10));
            if (candidate is "orphan shelf" or "spare shelf" or "departing shelf")
                // a second real shelf right under the item: its switch is not in any plugin, it has none, or it leaves too
                idx.Record(0, cell, FormKey.Null, new(K(6), "PlacedObject", null, new(150, 200, 30), default, 1, shelf, false, false, false,
                    candidate == "orphan shelf" ? K(999) : candidate == "departing shelf" ? root : null, false));
            else if (candidate is "missing" or "phantom" or "empty" or "partial" or "missing disabled" or "missing other")
            {
                idx.BaseInfo[unread] = ("Static", "SpareShelf");
                idx.BaseMesh[unread] = "spare.nif";
                // A decoded mesh with vertices but no triangles shares the same geometry fallback
                // as a missing file. Only a failed or incomplete collision read should count.
                NifGeometryModel? model = candidate is "empty" or "partial" or "phantom"
                    ? new([], new(new(-5,-5,-5), new(5,5,5), false), 2, 0, candidate == "partial",
                          Aabb.Empty, [], [], CollisionBodies: candidate == "partial" ? null : []) : null;
                if (StateGeometry.Decode(model).Error is { } reason) index.SupportReadErrors[unread] = reason;
                index.SupportBounds[unread] = new(new(-10, -10, -5), new(10, 10, 5), false);
                idx.Record(0, candidate == "missing other" ? K(17) : cell, FormKey.Null,
                    new(K(6), "PlacedObject", null, new(150, 200, 35), default, 1, unread, false, false, false,
                        candidate == "missing disabled" ? root : null, false));
            }
            else if (candidate is not null)
            {
                // The spare is already present and stays enabled unless it shares the departing switch.
                float x = candidate == "far" ? 173 : candidate == "edge" ? 172 : 150;
                idx.Record(0, candidate == "other cell" ? K(17) : cell, FormKey.Null,
                    new(K(6), "PlacedObject", null, new(x, 200, 35), new(candidate == "tilt" ? 0.04f : 0, 0, 0),
                        candidate == "scale" ? 1.1f : 1, spare, false, false, false, candidate == "disabled" ? root : null, false,
                        Primitive: candidate == "no primitive" ? null : new(candidate == "sphere" ? "Sphere" : "Box", new(20, 20, 10))));
            }
            if (moved || sunk)
            {
                idx.Record(0, cell, FormKey.Null, new(K(7), "PlacedObject", null, stood ?? new(150, 200, 30), new(0, stoodPitch, 0), 1f, shelf,
                    false, false, false, null, false));
                idx.Record(1, cell, FormKey.Null, new(K(7), "PlacedObject", null, new(150, 200, sunk ? 42 : 10),
                    default, 1f, shelf, false, false, false, null, false));
            }
            if (candidate == "layer") idx.RefCollisionLayer[K(6)] = 99;   // a layer of its own that no plugin defines
            Place(item, body, pos, linked: !departing, opposite: !departing);
            List<PrimitiveMeasurement> table = [new("base", marker.ToString(), "none", evidence == "pass" ? "not_solid" : "solid", [evidence], "fixture")];
            if (measured)
                table.Add(new("base", marker.ToString(), "none", "solid", ["items"], "test top")
                    { ItemSurface = new("PortalBox", [40,120,20], [0,0,MathF.PI/2], "level-top") });
            if (candidate is "pass" or "player" or "scale" or "tilt" or "sphere")
                table.Add(new("base", spare.ToString(), "none", candidate == "pass" ? "not_solid" : "solid",
                    candidate == "player" ? ["player"] : ["items"], "spare"));
            var ev = new StateEvaluator(index, SwitchIndex.Build(idx))
            {
                PrimitiveTable = evidence == "absent" ? null : table
            };
            var counts = new StateTally();
            var rows = ev.Evaluate(new StateArm(name, [root]), _ => false, _ => false, counts);
            // the two shelves touch each other as well, which is a row of its own; these cases ask about the item and the first shelf
            if (candidate is "orphan shelf" or "spare shelf" or "departing shelf") rows = rows.Where(r => r.Member == a && r.Other == item).ToList();
            bool ok = sunk ? counts.ContactUnmeasured == 0 && rows.Count == 1 && rows[0].ContactVerdict == ContactVerdict.Sunk
                : departing
                ? uncertain ? counts.ContactUnmeasured == 1 && rows.Count == 0 && counts.ReSupported == 0
                    : replace ? counts.ReSupported == 1 && rows.Count == 0 && counts.ContactUnmeasured == 0
                    : expected ? rows.Count == 1 && rows[0] is { Relation: ContactRelation.Supported, ContactVerdict: ContactVerdict.Stranded }
                        && rows[0].Member == a && rows[0].Other == item && counts.ContactUnmeasured == 0
                    : rows.Count == 0
                : counts.TouchingOnArrival == (expected ? 1 : 0) && counts.FloatingOnArrival == (expected || uncertain ? 0 : 1)
                    && counts.ContactUnmeasured == (uncertain ? 1 : 0)
                    && (moved && stood is null && !uncertain && !expected ? rows.Count == 1 && rows[0].ContactVerdict == ContactVerdict.Stranded : rows.Count == 0);
            t.Check("item support " + name, ok && index.Summary(marker) is null && index.GeomOf(marker) is null,
                $"touching {counts.TouchingOnArrival}, floating {counts.FloatingOnArrival}, supported again {counts.ReSupported}, unmeasured {counts.ContactUnmeasured}, rows {rows.Count}");
            if (departing)
            {
                // A later scan is asked about the same object, item and condition, in the probe's own two sentences.
                var arm = new StateArm(name, [root]);
                string sentence = fixedObject
                    ? $"Contact StateConditional under Switch (Support.esp): {a} [Static Shelf]{StateRecheck.Leaves}Stranded: the host leaves with the flip"
                    : $"If Switch (Support.esp) flips in Cell (int), the supporting object {a} [Static Shelf]{StateRecheck.Disappears}{item} [Ingredient Subject] has no other measured contact within 4u.";
                ConflictFile Earlier(string state) => new("stateprobe", "test", "", [new Conflict($"STATE-CONTACT@{state}@Unknown", "Support.esp", "Support.esp", sentence,
                    [new(a.ToString(), "placed-ref", null, PhysicalState.Holds, "no other measured contact within 4u")], [new(item.ToString(), "placed-ref", null)])]);
                var plugins = new HashSet<string> { "Support.esp" };
                var again = StateRecheck.Read(Earlier(name), ev, [arm], plugins).Single();
                var want = expected || sunk ? PhysicalState.Holds : uncertain ? PhysicalState.Unmeasured : PhysicalState.Gone;
                t.Check("lost support asked again " + name, again.Physical == want && !string.IsNullOrEmpty(again.Detail)
                    && (again.Physical != PhysicalState.Holds || again.Detail == rows[0].PhysicalDetail), $"{again.Physical} {again.Detail}");
                if (name == "support leaves")
                {
                    // A condition this scan did not evaluate is no clearance, and neither is a pair it never met.
                    var unseen = new StateArm("not evaluated", [root]);
                    var other = StateRecheck.Read(Earlier(unseen.Name), ev, [unseen], plugins).Single();
                    var stays = ev.MeasureLostSupport(new StateArm("nothing flips", []), a, item);
                    var removed = ev.MeasureLostSupport(arm, a, K(999));
                    t.Check("lost support needs this scan's own evaluation", other.Physical == PhysicalState.Unmeasured
                        && other.Detail!.Contains("could not be measured in this scan") && removed.Physical == PhysicalState.Unmeasured
                        && removed.Detail == "the item was not read in this scan" && stays is (PhysicalState.Gone, "the object stays under this condition"),
                        $"{other.Physical} {other.Detail}; {removed}; {stays}");
                }
            }
            if (name is "possible replacement layer" or "possible replacement unknown")
                t.Check("an unread collision layer is its own reason " + candidate, counts.UnmeasuredSupports.Count > 0 && counts.UnmeasuredSupports.All(s =>
                    s.Reason == (candidate == "layer" ? "collision layer 99 could not be read" : "this kind of invisible box has no recorded measurement")),
                    string.Join(", ", counts.UnmeasuredSupports.Select(s => s.Reason)));
            if (evidence == "absent" && uncertain)
                t.Check("missing box measurements explained", counts.UnmeasuredSupports.Any(s =>
                    s.Reason.Contains("this scan received no measurements")), string.Join(", ", counts.UnmeasuredSupports.Select(s => s.Reason)));
            if (departing && expected && mesh && !fixedObject)
                t.Check("movable shelf wording " + name, rows.Count == 1 && !rows[0].PrimitiveBox
                    && rows[0].Why.Contains("in-game physics") && !rows[0].Why.Contains("cell load")
                    && !rows[0].Why.Contains("invisible") && float.IsNaN(rows[0].Distance),
                    rows.FirstOrDefault()?.Why ?? "no row");
        }

        Vec3 onA = new(150, 200, 42);
        // Starting the search a tile earlier reverses these two overlapping hosts.
        // Preserve their order even for a loose item near a third, supporting marker.
        var spatial = new BoxHash<FormKey>();
        var first = new Aabb(new(1, 30, 30), new(40, 60, 40), false);
        var second = first with { Min = new(-20, 30, 30) };
        var remote = new Aabb(new(10, 30, 16), new(40, 60, 19), false);
        var subject = new Aabb(new(11, 40, 30), new(24, 50, 42), false);
        spatial.Add(cell, first, a);
        spatial.Add(cell, second, b);
        spatial.Add(cell, remote, spare);
        spatial.Add(cell, remote, marker);
        var contacts = new ContactIndex(_ => null, 32L << 20);
        var boxes = new Dictionary<FormKey, ContactIndex.ItemSupportBox> { [marker] = new(marker, marker, default, remote) };
        var order = contacts.SupportNeighbours(spatial, cell, subject, 10, 12, boxes).Select(n => n.Item).ToArray();
        t.Check("item support keeps the mesh tie order and extends only the marker search",
            spatial.Near(cell, subject, 12).First().Item == b && order.SequenceEqual(new[] { a, b, marker }), string.Join(", ", order));

        // Like the Riften fruit, the core sits more than four units above the top.
        // Its actual collision shell is nearer. This changes neither the limit nor wall contact.
        Vec3 raised = new(150, 200, 47.25f);
        Case("radius closes the top gap", raised, radius:2, expected:true);
        Case("radius preserves replacement", raised, radius:2, departing:true, replace:true);
        Case("radius on lost top", raised, radius:2, departing:true, expected:true);
        Case("no growth leaves gap", raised);
        Case("above the shell", new(150,200,48.25f), radius:2);
        Case("body scale also scales radius", raised, radius:2, itemScale:.5f);
        Case("beyond the core box query", new(150,200,53), radius:8, expected:true);
        Case("beyond the core box on removal", new(150,200,53), radius:8, departing:true, expected:true);
        Case("shell beside the wall", new(150,226,30), radius:2);
        Case("shell below the top", new(150,200,15), radius:2);
        Case("shell missing on arrival", raised, portal:true, measured:true, radius:2, failedShell:true, uncertain:true);
        Case("shell missing on departure", raised, portal:true, measured:true, radius:2, failedShell:true, departing:true, uncertain:true);
        Case("portal at the measured top", onA, portal:true, measured:true, expected:true);
        Case("portal beside the item", new(100,226,42), portal:true, measured:true);
        Case("portal loses support", onA, departing:true, portal:true, measured:true, expected:true);
        Case("portal outside the measurement", onA, portal:true, measured:true, uncertain:true, pitch:.02f);
        Case("portal of unknown role", onA, portal:true, uncertain:true);
        Case("portal too large", onA, portal:true, measured:true, scale:1.1f, uncertain:true);
        Case("turned and offset A", onA, expected: true);
        Case("A misses on the short axis", new(100, 250, 42));
        Case("B shares the base", new(100, 400, 27), expected: true);
        Case("B does not inherit A's size", new(150, 400, 27));
        Case("5 unit gap exceeds epsilon", new(150, 200, 47));
        Case("no table", onA, evidence: "absent", uncertain: true);
        Case("pass-through", onA, evidence: "pass");
        Case("player only", onA, evidence: "player", uncertain: true);
        Case("unmeasured scale", onA, scale: 1.1f, uncertain: true);
        Case("tilted top not tested", new(100, 200, 42), pitch: 0.01f, uncertain: true);
        Case("render fallback", onA, itemSource: 'r');
        Case("fixed attachment remains out", onA, fixedObject: true);
        Case("side is not support", new(162, 200, 30));
        foreach (var kind in new[] { "empty", "partial" })
        {
            bool withheld = kind == "partial";
            Case("mesh arrival " + kind, onA, candidate: kind, uncertain: withheld, moved: true, evidence: "pass");
            Case("mesh departure " + kind, onA, candidate: kind, mesh: true, departing: true, uncertain: withheld, expected: !withheld);
        }
        Case("fixed decoration keeps its warning", onA, candidate: "missing", mesh: true, departing: true, expected: true, fixedObject: true);
        Case("dynamic marker departure", onA, departing: true, dynamicBody: true, expected: true);
        Case("dynamic marker arrival", onA, dynamicBody: true, expected: true);
        Case("dynamic unmeasured marker", onA, evidence: "absent", dynamicBody: true, uncertain: true);
        Case("dynamic marker replacement", onA, departing: true, dynamicBody: true, replace: true);
        Case("fixed marker arrival keeps warning", onA, evidence: "absent", fixedObject: true, moved: true);
        Case("dynamic mesh departure", onA, candidate: "missing", mesh: true, departing: true, dynamicBody: true, uncertain: true);
        Case("dynamic mesh arrival", onA, candidate: "missing", moved: true, evidence: "pass", dynamicBody: true, uncertain: true);
        Case("spare shelf on a switch no plugin places", onA, mesh: true, departing: true, candidate: "orphan shelf", uncertain: true);
        Case("spare shelf that stays", onA, mesh: true, departing: true, candidate: "spare shelf", replace: true);
        Case("spare shelf that leaves too", onA, mesh: true, departing: true, candidate: "departing shelf", expected: true);
        Case("support it touched was moved away", onA, evidence: "pass", moved: true);
        Case("moved object that hung 6 units over it", onA, evidence: "pass", moved: true, stood: new(150, 200, 60));
        // the mountain's shape: the item is well inside the object's bounding box and clear of its surface
        Case("moved object whose box held it and whose surface did not", onA, evidence: "pass", moved: true, stood: new(185, 200, 42), stoodPitch: MathF.PI / 4);
        Case("ordinary mesh", onA, mesh: true, expected: true);
        foreach (string kind in new[] { "unknown", "edge", "pass", "far", "disabled", "other cell" })
            Case("arrival with later move " + kind, onA, evidence: "pass", candidate: kind, moved: true,
                uncertain: kind is "unknown" or "edge");
        Case("arrival measured replacement", onA, expected: true, candidate: "unknown");
        Case("arrival penetration", onA, evidence: "pass", candidate: "unknown", sunk: true);
        Case("departure penetration", onA, departing: true, candidate: "unknown", sunk: true);
        foreach (string kind in new[] { "missing", "phantom", "missing disabled", "missing other" })
        {
            Case("shelf arrival " + kind, onA, evidence: "pass", candidate: kind, moved: true, uncertain: kind == "missing");
            Case("shelf departure " + kind, onA, departing: true, candidate: kind, uncertain: kind == "missing", expected: kind != "missing");
        }
        Case("arrival shelf measured replacement", onA, expected: true, candidate: "missing");
        Case("departure shelf measured replacement", onA, departing: true, replace: true, candidate: "missing");
        Case("arrival shelf penetration", onA, evidence: "pass", candidate: "missing", sunk: true);
        Case("departure shelf penetration", onA, departing: true, candidate: "missing", sunk: true);
        Case("support leaves", onA, departing: true, expected: true);
        Case("side leaves", new(162, 200, 30), departing: true);
        Case("B remains under the item", onA, departing: true, replace: true);
        Case("B supports after mesh leaves", onA, departing: true, replace: true, mesh: true);
        foreach (string kind in new[] { "unknown", "layer", "edge", "scale", "tilt", "sphere", "player" })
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
