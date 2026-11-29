using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

/// <summary>Where a retained version is filed; a remote parent is a dependency, not scene population.</summary>
public sealed record OcclusionRecordLocation(int Plugin, FormKey Cell, FormKey Worldspace, bool Interior,
    bool Persistent, bool Duplicate);

public sealed record OcclusionReadCost(int CellSections, long RecordsDecoded, int SeedRecords,
    int DependencyRecords, int Versions, int MissingRecords);

/// <summary>A detached record snapshot for occlusion. No NIF, floor raster or station survey is built here.
/// Its scope is the requested cells plus their worldspaces' persistent cells, and explicit reference seeds.
/// Every version and enable parent of those records is followed globally. The scope is not a visibility proof.</summary>
public sealed class OcclusionSnapshot
{
    public string Identity { get; }
    public string WorldReadIdentity { get; }
    public OcclusionChains Chains { get; }
    public IReadOnlyList<FormKey> Cells { get; }
    public IReadOnlyList<FormKey> Inventory { get; }
    public IReadOnlyList<FormKey> Missing { get; }
    public IReadOnlyDictionary<FormKey, IReadOnlyList<OcclusionRecordLocation>> Locations { get; }
    public IReadOnlyDictionary<FormKey, BaseFacts?> Bases { get; }
    public OcclusionReadCost Cost { get; }

    OcclusionSnapshot(string identity, string worldReadIdentity, OcclusionChains chains, FormKey[] cells, FormKey[] inventory,
        FormKey[] missing, Dictionary<FormKey, IReadOnlyList<OcclusionRecordLocation>> locations,
        Dictionary<FormKey, BaseFacts?> bases, OcclusionReadCost cost)
    {
        Identity = identity; WorldReadIdentity = worldReadIdentity; Chains = chains.Freeze(); Cells = Array.AsReadOnly(cells);
        Inventory = Array.AsReadOnly(inventory); Missing = Array.AsReadOnly(missing);
        Locations = new ReadOnlyDictionary<FormKey, IReadOnlyList<OcclusionRecordLocation>>(locations);
        Bases = new ReadOnlyDictionary<FormKey, BaseFacts?>(bases); Cost = cost;
    }

    /// <summary>True also when a dependency is missing: an unknown parent cannot prove a base-only object.</summary>
    public bool MayInvolveMod(FormKey reference, string baseGame)
        => MayInvolve(reference, mod => mod != baseGame);

    /// <summary>Conservative target filter over all versions and enable-parent branches. Missing or
    /// unread facts cannot prove a target uninvolved; attribution still decides the actual owners.</summary>
    public bool MayInvolveAnyMod(FormKey reference, IReadOnlySet<string> mods)
        => MayInvolve(reference, mods.Contains);

    bool MayInvolve(FormKey reference, Func<string, bool> includes)
    {
        var pending = new Stack<FormKey>(); pending.Push(reference);
        var visited = new HashSet<FormKey>();
        while (pending.TryPop(out var key))
        {
            if (!visited.Add(key)) continue;
            var chain = Chains.Of(key);
            if (chain is null || chain.Any(v => !v.FactsComplete || includes(v.Mod))) return true;
            foreach (var version in chain)
                if (version.EnableParent is { } parent && !EnableState.Resolve(parent, _ => null).Resolved) pending.Push(parent);
        }
        return false;
    }

    public static OcclusionSnapshot Read(WorldRead read, IEnumerable<FormKey> seedCells,
        IEnumerable<FormKey> seedReferences, IReadOnlyList<string> mods,
        IReadOnlyList<IReadOnlyCollection<string>> masterMods, CancellationToken cancel = default)
    {
        if (mods.Count != read.PluginNames.Count || masterMods.Count != mods.Count || mods.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("The occlusion plugin owners do not match the world read; supply one owner and master set per plugin.");
        mods = mods.ToArray();
        masterMods = masterMods.Select(m => (IReadOnlyCollection<string>)m.ToArray()).ToArray();
        var requestedCells = seedCells.Distinct().OrderBy(k => k.ToString(), StringComparer.Ordinal).ToArray();
        var requestedRefs = seedReferences.Distinct().OrderBy(k => k.ToString(), StringComparer.Ordinal).ToArray();
        var cells = requestedCells.ToHashSet();
        var tables = Enumerable.Range(0, mods.Count).Select(read.PluginCells).ToArray();
        var rowsByCell = tables.Select(t => t.Select((c, row) => (c.Cell, row)).GroupBy(c => c.Cell)
            .ToDictionary(g => g.Key, g => g.Select(c => c.row).ToArray())).ToArray();
        var absentCell = requestedCells.FirstOrDefault(k => !rowsByCell.Any(rows => rows.ContainsKey(k)));
        if (absentCell != FormKey.Null)
            throw new InvalidDataException($"The requested cell {absentCell} is absent from the world read; check the scope and load order.");
        var worlds = tables.SelectMany(t => t).Where(c => cells.Contains(c.Cell) && !c.Interior)
            .Select(c => c.Worldspace).ToHashSet();
        foreach (var cell in tables.SelectMany(t => t).Where(c => c.IsPersistentCell && worlds.Contains(c.Worldspace)))
            cells.Add(cell.Cell);
        var sections = new Dictionary<(int Plugin, int Row), Dictionary<FormKey, WorldPlacedRecord[]>>();
        long decoded = 0;
        Dictionary<FormKey, WorldPlacedRecord[]> Section(int plugin, int row)
        {
            cancel.ThrowIfCancellationRequested();
            if (sections.TryGetValue((plugin, row), out var result)) return result;
            var records = read.PlacedAt(plugin, row); decoded += records.Count;
            return sections[(plugin, row)] = records.GroupBy(r => r.Reference).ToDictionary(g => g.Key, g => g.ToArray());
        }

        var inventory = requestedRefs.ToHashSet();
        for (int plugin = 0; plugin < mods.Count; plugin++)
            foreach (var cell in cells)
                if (rowsByCell[plugin].TryGetValue(cell, out var rows))
                    foreach (int row in rows) inventory.UnionWith(Section(plugin, row).Keys);

        var chains = new OcclusionChains();
        for (int plugin = 0; plugin < mods.Count; plugin++) chains.SetMasterMods(plugin, masterMods[plugin]);
        var locations = new Dictionary<FormKey, IReadOnlyList<OcclusionRecordLocation>>();
        var missing = new List<FormKey>();
        var pending = new Queue<FormKey>(inventory.OrderBy(k => k.ToString(), StringComparer.Ordinal));
        var queued = inventory.ToHashSet();
        int versions = 0;
        while (pending.TryDequeue(out var key))
        {
            cancel.ThrowIfCancellationRequested();
            var holders = read.ReferenceHolders(key);
            if (holders.Count == 0) { missing.Add(key); continue; }
            var at = new List<OcclusionRecordLocation>();
            foreach (var holder in holders)
            {
                // Duplicate records have no admitted winner rule here. Retain their parents for closure,
                // but mark this plugin's version unread instead of silently choosing a convenient copy.
                var candidates = rowsByCell[holder.Plugin][holder.Cell].SelectMany(row =>
                    Section(holder.Plugin, row).GetValueOrDefault(key, Array.Empty<WorldPlacedRecord>())
                        .Select(record => (row, record))).ToArray();
                if (candidates.Length == 0)
                    throw new InvalidDataException($"The prepared record {key} is missing from its cell; rebuild the world-read cache and retry.");
                var chosen = candidates[^1];
                bool duplicate = holder.Duplicate || candidates.Length != 1;
                var cell = tables[holder.Plugin][chosen.row];
                var record = chosen.record;
                var version = !duplicate && record.Ref is { } placed
                    ? OcclusionVersion.FromPlacement(holder.Plugin, mods[holder.Plugin], placed)
                    : new(holder.Plugin, mods[holder.Plugin], !duplicate && record.Deleted, false, null, false,
                        default, default, 1f, null, null, FactsComplete: !duplicate && record.Deleted);
                chains.Add(key, version); versions++;
                at.Add(new(holder.Plugin, holder.Cell, cell.Worldspace, cell.Interior, record.Persistent, duplicate));
                foreach (var parent in candidates.Select(c => c.record.Ref?.EnableParent).OfType<FormKey>())
                    // EnableState can establish an intrinsic parent (the player) without a placed
                    // record. A missing holder for that dependency is not an unread scene input.
                    if (!EnableState.Resolve(parent, _ => null).Resolved && queued.Add(parent)) pending.Enqueue(parent);
            }
            locations[key] = Array.AsReadOnly(at.ToArray());
        }
        var bases = chains.Keys.SelectMany(k => chains.Of(k)!).Select(v => v.Base).OfType<FormKey>()
            .Distinct().ToDictionary(k => k, read.Base);
        cancel.ThrowIfCancellationRequested();
        read.ConfirmUnchanged();
        string identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            schema = "occlusion-record-snapshot/2", read.Identity, mods,
            masters = masterMods.Select(m => m.OrderBy(x => x, StringComparer.Ordinal).ToArray()).ToArray(),
            cells = requestedCells.Select(k => k.ToString()).ToArray(), references = requestedRefs.Select(k => k.ToString()).ToArray()
        }))));
        return new(identity, read.Identity, chains, cells.OrderBy(k => k.ToString(), StringComparer.Ordinal).ToArray(),
            inventory.OrderBy(k => k.ToString(), StringComparer.Ordinal).ToArray(),
            missing.OrderBy(k => k.ToString(), StringComparer.Ordinal).ToArray(), locations, bases,
            new(sections.Count, decoded, inventory.Count, queued.Count - inventory.Count, versions, missing.Count));
    }
}
