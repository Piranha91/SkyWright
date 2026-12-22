using System.Diagnostics;
using System.Text;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;

// npcaccessprobe --open-cost (stage S3 part a, item 4): where opening a load order whole goes, pass by pass, and what a reading
// of the judged rooms alone would still have to do. It opens the candidate arm's plugins as AccessArmOpen does and times, each
// over every plugin on its own: the record pass AccessOrderRead.Walk makes for base records, NPCs, packages and quests; the
// interior cells' placements (PlacementExtract.FromCell), all of them and the judged rooms' only; the exterior cells'
// placements; finding the exterior load doors alone (a placed object's teleport, nothing else built); the landscape pass; and
// the lock pass over every placed object. The memory each kept result takes is the managed heap's growth while it is held. It
// measures; it changes no reading.
public static class AccessOpenCostRun
{
    public static string Run(string armOrders, string instance, string profile, string game, IReadOnlySet<string>? rooms, Action<string> log)
    {
        var orders = AccessArmOrders.Read(Path.GetFullPath(armOrders));
        var lay = AccessArmOpen.Layout.Of(instance, game);
        var cand = Path.GetFullPath(orders.Candidate.Candidate);
        var cfg = HarnessOrderCli.Resolve(profile, Path.Combine(lay.ProfilesDir, profile), lay.ModsDir, lay.DataDir, lay.OverwriteDir, game, cand, null, null);
        if (cfg.Refused) throw new InvalidDataException($"The candidate arm's order could not be resolved: {cfg.RefusedReason}");
        var mods = cfg.OrderedPaths.Select(p => PluginOpen.Open(p, "npcaccessprobe --open-cost")).ToList();
        var rows = new List<(string Pass, double Seconds, long Count, long HeapMb)>();
        long Heap() => GC.GetTotalMemory(true) >> 20;
        void Time(string pass, Func<(long Count, object? Kept)> body)
        {
            long before = Heap();
            var sw = Stopwatch.StartNew();
            var (n, kept) = body();
            double s = sw.Elapsed.TotalSeconds;
            long grew = Heap() - before;
            GC.KeepAlive(kept);
            rows.Add((pass, s, n, Math.Max(0, grew)));
            log($"   {pass}: {s:0.0} s, {n:N0}, heap +{Math.Max(0, grew):N0} MB");
        }
        Time("record pass (base records, NPCs, packages, quests): records", () =>
        {
            long n = 0; var keep = new List<AccessBaseRecord>();
            foreach (var (m, i) in mods.Select((m, i) => (m, i)))
                foreach (var rec in m.EnumerateMajorRecords())
                {
                    n++;
                    if (AccessOrderRead.Base(rec, cfg.OrderedPaths[i]) is { } b) keep.Add(b);
                }
            return (n, keep);
        });
        // interior and exterior cell records of each plugin, as PlacementExtract walks them
        IEnumerable<ICellGetter> Interior(ISkyrimModGetter m) => m.Cells.Records.SelectMany(b => b.SubBlocks).SelectMany(s => s.Cells);
        IEnumerable<(ICellGetter Cell, FormKey World)> Exterior(ISkyrimModGetter m)
        {
            foreach (var w in m.Worldspaces.Records)
            {
                if (w.TopCell is { } top) yield return (top, w.FormKey);
                foreach (var b in w.SubCells) foreach (var s in b.Items) foreach (var c in s.Items) yield return (c, w.FormKey);
            }
        }
        Time("interior cells, every one: placed references", () =>
        {
            var keep = new List<CellPlacements>();
            foreach (var m in mods) foreach (var c in Interior(m)) keep.Add(PlacementExtract.FromCell(c, FormKey.Null));
            return (keep.Sum(k => (long)k.Refs.Count), keep);
        });
        if (rooms is { Count: > 0 })
            Time($"interior cells, the {rooms.Count} judged rooms only: placed references", () =>
            {
                var keep = new List<CellPlacements>();
                foreach (var m in mods)
                    foreach (var c in Interior(m))
                        if (rooms.Contains(c.FormKey.ToString()) || c.EditorID is { } e && rooms.Contains(e)) keep.Add(PlacementExtract.FromCell(c, FormKey.Null));
                return (keep.Sum(k => (long)k.Refs.Count), keep);
            });
        Time("exterior cells: placed references", () =>
        {
            var keep = new List<CellPlacements>();
            foreach (var m in mods) foreach (var (c, w) in Exterior(m)) keep.Add(PlacementExtract.FromCell(c, w));
            return (keep.Sum(k => (long)k.Refs.Count), keep);
        });
        Time("exterior cells: load doors only (a placed object's teleport)", () =>
        {
            var keep = new List<FormKey>();
            foreach (var m in mods)
                foreach (var (c, _) in Exterior(m))
                    foreach (var r in c.Persistent.Concat(c.Temporary))
                        if (r is IPlacedObjectGetter o && o.TeleportDestination is not null) keep.Add(o.FormKey);
            return (keep.Count, keep);
        });
        Time("landscape pass: exterior cells with a landscape", () =>
        {
            long n = 0;
            foreach (var m in mods) foreach (var w in m.Worldspaces.Records) foreach (var b in w.SubCells) foreach (var s in b.Items) foreach (var c in s.Items)
                if (c.Grid is not null && c.Landscape is not null) n++;
            return (n, null);
        });
        Time("lock pass: placed objects (every one enumerated again)", () =>
        {
            long n = 0;
            foreach (var m in mods) foreach (var r in m.EnumerateMajorRecords<IPlacedObjectGetter>()) { n++; _ = r.Lock; }
            return (n, null);
        });
        foreach (var m in mods) (m as IDisposable)?.Dispose();

        var md = new StringBuilder();
        md.AppendLine("# npcaccessprobe --open-cost\n");
        md.AppendLine($"The candidate arm of `{armOrders}` ({mods.Count} plugins), each pass over every plugin on its own, in Debug or Release as built; times are provisional (shared machine, idle priority).\n");
        md.AppendLine("| pass | s | count | managed heap held (MB) |\n|---|---|---|---|");
        foreach (var (p, s, n, h) in rows) md.AppendLine($"| {p} | {s:0.0} | {n:N0} | {h:N0} |");
        return md.ToString();
    }
}
