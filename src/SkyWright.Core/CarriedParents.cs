using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace SkyWright.Core;

/// <summary>The parent records needed to contain a write carry their own current full winners.
/// A record explicitly edited by this call is not a carried record, even when it contains another edit.
/// Existing parent records are kept; child groups survive when a newly carried parent is replaced.</summary>
internal static class CarriedParents
{
    internal sealed record Result(IReadOnlyList<ModKey> Masters, string? Warning, IReadOnlyDictionary<FormKey, string> Hosts);

    internal static HashSet<FormKey> ExistingIn(SkyrimMod mod) => mod.EnumerateMajorRecords()
        .Where(r => r is ICellGetter or IWorldspaceGetter or IDialogTopicGetter).Select(r => r.FormKey).ToHashSet();

    internal static string? Refresh(SkyrimMod destination, LoadOrderResolver.IndexView view,
        LoadOrderResolver.OverlaySession session, IEnumerable<FormKey> edited, IReadOnlySet<FormKey> existingParents,
        out Result result)
    {
        var hosts = new Dictionary<FormKey, string>();
        result = new Result(Array.Empty<ModKey>(), null, hosts);
        try
        {
            var warnings = new List<string>();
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
                var existing = destination.EnumerateMajorRecords().Single(r => r.FormKey == key);
                bool wasPresent = existingParents.Contains(key);
                string destinationName = destination.ModKey.FileName.String;
                var selected = view.ResolveWinnerBefore(key, destinationName);
                if (wasPresent)
                {
                    // A byte-for-byte forward of an older version may be deliberate. Never replace an existing
                    // parent. Compare with only the selected lower winner, solely to decide whether to explain it.
                    string kept = $"kept existing parent {FormIdToken.Of(key)} in '{destinationName}'";
                    hosts[key] = kept;
                    if (selected is { } lower && !SameBody(BodyOnly(existing), BodyOnly(view.FetchRecord(session, lower.WinnerPlugin, key))))
                    {
                        string where = view.OrderIndexOf(destinationName) < 0 ? "the current load order's winner" : "the winner below it";
                        warnings.Add($"{kept}; {where} is '{lower.WinnerPlugin}'. Forward that parent explicitly from '{lower.WinnerPlugin}' if the patch should carry that version.");
                    }
                    continue;
                }
                if (view.ExcludedTouchRefusalBefore(key, destinationName) is { } blocked) return blocked;
                if (selected is not { } chosen)
                {
                    if (key.ModKey == destination.ModKey) continue; // newly created destination-local parent
                    return $"cannot carry parent {FormIdToken.Of(key)} because no readable winner loads below '{destinationName}'; enable its defining plugin before the destination and retry, nothing was written.";
                }
                var winner = new ConflictNode(chosen.WinnerPlugin, view.FetchRecord(session, chosen.WinnerPlugin, key));
                var winnerKey = ModKey.FromFileName(winner.Plugin);
                hosts[key] = $"parent {FormIdToken.Of(key)} carries '{winner.Plugin}' from below the destination";
                var pending = new Stack<ModKey>(); pending.Push(winnerKey);
                var checkedMasters = new HashSet<ModKey>();
                while (pending.TryPop(out var dependency))
                {
                    if (dependency == destination.ModKey)
                        return $"cannot carry parent {FormIdToken.Of(key)} from '{winner.Plugin}' into '{destination.ModKey.FileName}' because that would create a circular master dependency; write a new patch instead, nothing was written.";
                    if (!checkedMasters.Add(dependency)) continue;
                    foreach (var plugin in session.MastersNamed(new[] { dependency.FileName.String }))
                        foreach (var master in plugin.ModHeader.MasterReferences) pending.Push(master.Master);
                }
                var body = winner.Record;
                var carry = WriteEngine.CaptureChildGroup(existing);
                // Mutagen's enumerable removal visits cell lists but does not clear Worldspace.TopCell,
                // a single child slot. Detach that slot explicitly; the source context reconstructs it below.
                var topWorld = existing is ICellGetter
                    ? destination.Worldspaces.SingleOrDefault(w => w.TopCell?.FormKey == key) : null;
                if (topWorld is not null) topWorld.TopCell = null;
                else ((IMajorRecordEnumerable)destination).Remove(key, WriteEngine.RemovalTypeFor(existing), throwIfUnknown: true);
                if (destination.EnumerateMajorRecords().Any(r => r.FormKey == key))
                    return $"cannot replace carried parent {FormIdToken.Of(key)}; check the plugin for duplicate records and retry, nothing was written.";
                var fresh = WriteEngine.GenericGetOrAddAsOverride(destination, body,
                    WriteEngine.RecordNeedsSourceCache(body) ? session.LinkCacheFor(winner.Plugin) : null);
                if (WriteEngine.RestoreChildGroup(fresh, carry, "Nothing was written.") is { } refusal) return refusal;
                // The patch must load after the version it preserves, even if the parent's fields link only to its definer.
                masters.Add(winnerKey);
            }
            result = new Result(masters.ToArray(), warnings.Count == 0 ? null : string.Join(" ", warnings), hosts);
            return null;
        }
        catch (Exception ex)
        {
            MemoryFailure.ThrowIfOutOfMemory(ex);
            return $"could not carry the parents' current winners ({WriteEngine.Describe(ex)}); check that the source plugins are readable and retry, nothing was written.";
        }
    }

    // Generated deep copies and structural equality compare the complete parent record, including its
    // header and every modeled field. Owned child records and their GRUP metadata are separate records;
    // masking them also avoids traversing a worldspace's entire cell tree merely to compare its WRLD.
    internal static IMajorRecordGetter? BodyOnly(IMajorRecordGetter record) => record switch
    {
        ICellGetter cell => cell.DeepCopy(new Cell.TranslationMask(true)
        {
            Landscape = new(false, false), NavigationMeshes = new(false, false),
            Persistent = false, Temporary = false, Timestamp = false, UnknownGroupData = false,
            PersistentTimestamp = false, PersistentUnknownGroupData = false,
            TemporaryTimestamp = false, TemporaryUnknownGroupData = false,
        }),
        IWorldspaceGetter world => world.DeepCopy(new Worldspace.TranslationMask(true)
        {
            TopCell = new(false, false), SubCells = new(false, false), SubCellsTimestamp = false, SubCellsUnknown = false,
        }),
        IDialogTopicGetter topic => topic.DeepCopy(new DialogTopic.TranslationMask(true)
        {
            Responses = new(false, false), Timestamp = false, Unknown = false,
        }),
        _ => null,
    };

    internal static bool SameBody(IMajorRecordGetter? a, IMajorRecordGetter? b) => (a, b) switch
    {
        (Cell x, ICellGetter y) => x.Equals(y),
        (Worldspace x, IWorldspaceGetter y) => x.Equals(y),
        (DialogTopic x, IDialogTopicGetter y) => x.Equals(y),
        _ => false,
    };
}
