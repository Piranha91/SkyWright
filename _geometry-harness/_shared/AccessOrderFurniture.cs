using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

namespace HarnessShared;

// What the order says of a placed object's base, for the NPC access check's list of interactions (NpcInteractions).
public sealed partial class AccessOrderRead
{
    AccessBaseRecord? BaseOf(FormKey placed) => LastOf(placed) is { Interior: true } l && _interior.GetValueOrDefault(l.Cell) is { } seen
        && seen.SelectMany(x => x.Cp.Refs).LastOrDefault(r => r.FormKey == placed)?.Base is { } b && _bases.TryGetValue(b, out var v) ? v[^1].B : null;

    /// <summary>Whether the placed object is a marker of a place and nothing else, so that a quest naming it may send somebody there.</summary>
    public bool IsPlaceMarker(FormKey placed) => BaseOf(placed) is { MarkerFlag: true, RecordType: "Static" };
}
