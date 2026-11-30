using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace SkyWright.Core;

/// <summary>The parent records needed to contain a write carry their own current full winners.
/// A record explicitly edited by this call is not a carried record, even when it contains another edit.
/// Child groups already in the destination survive every parent replacement.</summary>
internal static class CarriedParents
{
    internal static string? Refresh(SkyrimMod destination, LoadOrderResolver.IndexView view,
        LoadOrderResolver.OverlaySession session, IEnumerable<FormKey> edited,
        out IReadOnlyList<ModKey> requiredMasters)
    {
        requiredMasters = Array.Empty<ModKey>();
        try
        {
            var explicitKeys = edited.ToHashSet();
            // Read actual destination containment: a named/off-order source can place a child differently
            // from the index, and newly created children have no index entry yet.
            var edges = new List<(FormKey Child, FormKey Parent)>();
            foreach (var ctx in destination.EnumerateMajorRecordContexts()) ContainmentIndex.Stage(ctx, edges);
            var parents = new ContainmentIndex(); parents.Merge(edges);
            var ordered = new List<FormKey>();
            var done = new HashSet<FormKey>();
            void Visit(FormKey child, HashSet<FormKey> visiting)
            {
                if (parents.ParentOf(child) is not { } parent) return;
                if (!visiting.Add(parent)) throw new InvalidDataException("the destination's parent chain contains a cycle");
                Visit(parent, visiting);
                if (!explicitKeys.Contains(parent) && done.Add(parent)) ordered.Add(parent);
                visiting.Remove(parent);
            }
            foreach (var key in explicitKeys) Visit(key, new HashSet<FormKey> { key });

            // Existing header dependencies can include a winner carried by a previous call. An unrelated
            // extension must not silently remove that ordering guarantee while retaining the parent body.
            var masters = destination.ModHeader.MasterReferences.Select(m => m.Master).ToHashSet();
            foreach (var key in ordered)
            {
                if (view.ExcludedWriteRefusal(key) is { } excluded) return excluded;
                if (view.ResolveWinner(key) is not { } winner)
                {
                    if (key.ModKey == destination.ModKey) continue; // newly created destination-local parent
                    return $"cannot carry parent {FormIdToken.Of(key)} because its current winner is unavailable; nothing was written.";
                }
                var winnerKey = ModKey.FromFileName(winner.WinnerPlugin);
                if (winnerKey == destination.ModKey) continue; // already this file's own winning body
                var pending = new Stack<ModKey>(); pending.Push(winnerKey);
                var checkedMasters = new HashSet<ModKey>();
                while (pending.TryPop(out var dependency))
                {
                    if (dependency == destination.ModKey)
                        return $"cannot carry parent {FormIdToken.Of(key)} from '{winner.WinnerPlugin}' into '{destination.ModKey.FileName}' because that would create a circular master dependency; write a new patch instead, nothing was written.";
                    if (!checkedMasters.Add(dependency)) continue;
                    foreach (var plugin in session.MastersNamed(new[] { dependency.FileName.String }))
                        foreach (var master in plugin.ModHeader.MasterReferences) pending.Push(master.Master);
                }
                var body = view.FetchRecord(session, winner.WinnerPlugin, key);
                var existing = destination.EnumerateMajorRecords().Single(r => r.FormKey == key);
                var carry = WriteEngine.CaptureChildGroup(existing);
                ((IMajorRecordEnumerable)destination).Remove(key, WriteEngine.RemovalTypeFor(existing), throwIfUnknown: true);
                if (destination.EnumerateMajorRecords().Any(r => r.FormKey == key))
                    return $"cannot replace carried parent {FormIdToken.Of(key)}; nothing was written.";
                var fresh = WriteEngine.GenericGetOrAddAsOverride(destination, body,
                    WriteEngine.RecordNeedsSourceCache(body) ? session.LinkCacheFor(winner.WinnerPlugin) : null);
                if (WriteEngine.RestoreChildGroup(fresh, carry, "Nothing was written.") is { } refusal) return refusal;
                // The patch must load after the version it preserves, even if the parent's fields link only to its definer.
                masters.Add(winnerKey);
            }
            requiredMasters = masters.ToArray();
            return null;
        }
        catch (Exception ex)
        {
            MemoryFailure.ThrowIfOutOfMemory(ex);
            return $"could not carry the parents' current winners ({WriteEngine.Describe(ex)}); nothing was written.";
        }
    }
}
