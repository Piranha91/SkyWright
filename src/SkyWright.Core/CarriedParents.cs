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
                // Exclude the destination itself from both provenance and winner selection: otherwise an
                // active patch always matches itself, and a prior deliberate edit would appear to be a copy.
                var existing = destination.EnumerateMajorRecords().Single(r => r.FormKey == key);
                bool wasPresent = existingParents.Contains(key);
                bool pureCopy = false;
                ConflictNode? winner = null;
                if (!wasPresent && view.ResolveWinner(key) is { } direct && ModKey.FromFileName(direct.WinnerPlugin) != destination.ModKey)
                    winner = new ConflictNode(direct.WinnerPlugin, view.FetchRecord(session, direct.WinnerPlugin, key));
                else
                {
                    var bodyOnly = wasPresent ? BodyOnly(existing) : null;
                    // Stream providers, retaining only the selected winner, not every provider's child tree.
                    foreach (var node in view.StreamTree(session, key) ?? Enumerable.Empty<ConflictNode>())
                    {
                        if (ModKey.FromFileName(node.Plugin) == destination.ModKey) continue;
                        if (winner is null || !node.IsPartial || winner.IsPartial) winner = node;
                        if (!pureCopy && bodyOnly is not null) pureCopy = SameBody(bodyOnly, BodyOnly(node.Record));
                    }
                }
                if (winner is null)
                {
                    if (key.ModKey == destination.ModKey) continue; // newly created destination-local parent
                    return $"cannot carry parent {FormIdToken.Of(key)} because its current winner is unavailable; nothing was written.";
                }
                var winnerKey = ModKey.FromFileName(winner.Plugin);
                if (wasPresent)
                {
                    if (!pureCopy)
                    {
                        string kept = $"kept parent {FormIdToken.Of(key)} with '{destination.ModKey.FileName}' own changes; the current winner outside that plugin is '{winner.Plugin}'.";
                        warnings.Add(kept);
                        hosts[key] = kept;
                        continue;
                    }
                }
                hosts[key] = $"parent {FormIdToken.Of(key)} carries its current winner '{winner.Plugin}'";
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
                ((IMajorRecordEnumerable)destination).Remove(key, WriteEngine.RemovalTypeFor(existing), throwIfUnknown: true);
                if (destination.EnumerateMajorRecords().Any(r => r.FormKey == key))
                    return $"cannot replace carried parent {FormIdToken.Of(key)}; nothing was written.";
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
            return $"could not carry the parents' current winners ({WriteEngine.Describe(ex)}); nothing was written.";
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
