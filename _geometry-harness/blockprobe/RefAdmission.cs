using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;

// THE PER-REFERENCE DECISIONS of step 4 (Program.cs): whether a target cell's reference is judged in that cell at all, and
// whether it is judged; the route gate (_shared/RouteGate.cs) decides the rest. Held in their own class so --self-test runs exactly the decisions a
// real run makes; the geometry around them stays in Program.cs.
static class RefAdmission
{
    /// <summary>The winning placement of a reference the target holds in <paramref name="cellKey"/>, or null when it is not
    /// judged there: absent from the winning state, its winning cell another (a later plugin moved it), or deleted.</summary>
    public static PlacedRef? Winning(FormKey key, FormKey cellKey, Dictionary<FormKey, PlacedRef> winRef, Dictionary<FormKey, FormKey> winRefCell)
    {
        if (!winRef.TryGetValue(key, out var r)) return null;
        if (winRefCell.TryGetValue(key, out var wc) && wc != cellKey) return null;
        if (r.Deleted) return null;
        return r;
    }

    // The route rule's set-aside by base type is the route gate's (_shared/RouteGate.cs, R42), shared with stateprobe.
}
