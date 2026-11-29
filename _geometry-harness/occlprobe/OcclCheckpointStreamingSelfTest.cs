using System.Runtime.CompilerServices;
using System.Text.Json;
using Mutagen.Bethesda.Plugins;

static class OcclCheckpointStreamingSelfTest
{
    internal static void Run(string dir, OcclDirectedBinding binding, OcclDirectedInventory inventory,
        OcclDirectedPairResult candidate, Action<string, bool, string> check)
    {
        bool Refuses(Action act)
        { try { act(); return false; } catch (InvalidDataException) { return true; } }
        string Write(string name, Action<OcclDirectedCheckpoint> write)
        {
            string path = Path.Combine(dir, name + ".jsonl");
            using var writer = new OcclDirectedCheckpoint(path, binding); write(writer); return path;
        }
        string Valid(string name, OcclDirectedPairResult pair) => Write(name, w => { w.Inventory(inventory); w.Pair(pair); });
        string valid = Valid("stream-valid", candidate);
        var saved = OcclDirectedCheckpoint.Read(valid, binding);
        check("CS1 shared inventory round-trips without a plane-content product", saved.Inventory!.Planes.Count == inventory.Planes.Count
            && ReferenceEquals(saved.Inventory.Planes[0].Content, saved.Inventory.Planes[1].Content)
            && OcclDirectedOrder.Enumerate(saved.Inventory.Planes).Select(w => w.Id)
                .SequenceEqual(OcclDirectedOrder.Enumerate(inventory.Planes).Select(w => w.Id)), "the scheduler owns the exact interleaved prefix");
        var pair = candidate with { Status = "unassessed", Refusal = "fixture", Views = Array.Empty<OcclDirectedViewResult>() };
        string missing = Write("stream-missing", w => w.Pair(pair));
        check("CS2 pair work without its complete inventory refuses", Refuses(() => OcclDirectedCheckpoint.Read(missing, binding)), "no guessed prefix");
        foreach (var bad in new[] { pair with { Id = "invented" }, pair with { Plane = pair.Content }, pair with { Content = pair.Plane },
            pair with { Ordinal = 1 }, pair with { Status = "healthy" } })
        {
            string path = Valid("stream-bad-" + Guid.NewGuid().ToString("N"), bad);
            check("CS3 altered order, keys and status refuse", Refuses(() => OcclDirectedCheckpoint.Read(path, binding)), bad.ToString());
        }
        string repeated = Write("stream-repeated", w => { w.Inventory(inventory); w.Pair(pair); w.Pair(pair with { Ordinal = 1 }); });
        check("CS4 repeated work with a new ordinal still refuses", Refuses(() => OcclDirectedCheckpoint.Read(repeated, binding)), "ordinal alone is not identity");
        foreach (var bad in new[] { candidate with { Views = new[] { candidate.Views[0] with { Id = "other-pair/0" } } },
            candidate with { Views = new[] { candidate.Views[0], candidate.Views[0] } } })
        {
            string path = Valid("stream-view-" + Guid.NewGuid().ToString("N"), bad);
            check("CS5 repeated and cross-pair views refuse", Refuses(() => OcclDirectedCheckpoint.Read(path, binding)), "uniqueness without retaining all rejected view IDs");
        }
        File.AppendAllText(valid, " ");
        check("CS6 replay rechecks the exact validated journal bytes", Refuses(() => saved.Pairs.ToArray()), "even a changed uncommitted tail needs a fresh validation");
        bool cancelled = false;
        try { OcclDirectedCheckpoint.Read(valid, binding, new CancellationToken(true)); }
        catch (OperationCanceledException) { cancelled = true; }
        check("CS7 checkpoint validation honors cancellation", cancelled, "continuation reading is within the allowance");

        var lines = File.ReadAllLines(Valid("stream-mutations", pair));
        string Mutation(string name, Func<string, string> change)
        { string path = Path.Combine(dir, name + ".jsonl"); File.WriteAllLines(path, lines.Select(change)); return path; }
        foreach (var item in new[] {
            ("chunk-start", "\"start\":0", "\"start\":1"),
            ("quantum", "\"quantum\":8", "\"quantum\":7"),
            ("end-count", "\"planes\":2", "\"planes\":3") })
        {
            string path = Mutation(item.Item1, line => line.Replace(item.Item2, item.Item3, StringComparison.Ordinal));
            check("CS8 malformed factorized inventory refuses", Refuses(() => OcclDirectedCheckpoint.Read(path, binding)), item.Item1);
        }
        string DuplicateEvent(string name, string kind)
        {
            string path = Path.Combine(dir, name + ".jsonl");
            File.WriteAllLines(path, lines.SelectMany(l => l.Contains("\"kind\":\"" + kind + "\"", StringComparison.Ordinal) ? new[] { l, l } : new[] { l }));
            return path;
        }
        check("CS9 repeated content and planes cannot change the worklist", Refuses(() => OcclDirectedCheckpoint.Read(DuplicateEvent("duplicate-content", "inventory-content"), binding))
            && Refuses(() => OcclDirectedCheckpoint.Read(DuplicateEvent("duplicate-plane", "inventory-plane"), binding)), "factor identities are unique");
        string incomplete = Path.Combine(dir, "stream-incomplete.jsonl");
        File.WriteAllLines(incomplete, lines.Take(2));
        var partial = OcclDirectedCheckpoint.Read(incomplete, binding);
        check("CS10 interrupted inventory is explicit and contains no accepted pair", partial.Inventory is null && partial.PairCount == 0
            && !partial.Pairs.Any(), "next run rebuilds the inventory");

        // A modest journal is enough to detect product retention; avoid a timing or process-RSS assertion.
        var first = inventory.Planes[0];
        var keys = Enumerable.Range(0, 320).Select(i => new FormKey(first.Key.ModKey, (uint)(0x10000 + i))).ToArray();
        var many = new OcclDirectedInventory(Enumerable.Range(0, 8).Select(i => first with
            { Key = new FormKey(first.Key.ModKey, (uint)(0x20000 + i)), Content = keys }).ToArray());
        string big = Write("stream-memory", w =>
        {
            w.Inventory(many);
            foreach (var work in OcclDirectedOrder.Enumerate(many.Planes))
                w.Pair(pair with { Ordinal = work.Ordinal, Id = work.Id, Plane = work.Plane.Key.ToString(), Content = work.Content.ToString() });
        });
        var streamed = OcclDirectedCheckpoint.Read(big, binding);
        var progress = new OcclDirectedProgress();
        var weak = ReadAndRelease(streamed, progress);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        check("CS11 completed pair payloads can be collected while the checkpoint and counters stay alive", streamed.PairCount == 2560
            && progress.Count == 2560 && weak.All(w => !w.IsAlive), "neither reader nor summary retains the completed pair product");
        GC.KeepAlive(streamed); GC.KeepAlive(progress);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference[] ReadAndRelease(OcclDirectedCheckpoint.Saved saved, OcclDirectedProgress progress)
    {
        var refs = new List<WeakReference>();
        foreach (var pair in saved.Pairs) { progress.Add(pair); if (pair.Ordinal % 32 == 0) refs.Add(new(pair)); }
        return refs.ToArray();
    }
}
