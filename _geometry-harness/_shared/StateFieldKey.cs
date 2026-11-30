using HousecarlCore;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;
using System.Security.Cryptography;
using System.Text;

namespace HarnessShared;

/// <summary>Which state a cell's route field (actor band and floor) is built for. The floor and the band belong to the
/// STATE being judged (Q27), but a state differs from the baseline only on the references its flip changes, so the
/// baseline field is reused when none of the references the field is built from changes.</summary>
public static class StateFieldKey
{
    /// <summary>A field-only population signature within one cell's immutable geometry/actor/terrain context.
    /// Resolve independently: inspecting additional references must not change the caller's unknown-chain fallback,
    /// query order or coverage. A missing/cyclic dependency, including a flipped switch's baseline, forbids reuse.
    /// The supplied raw facts must be read-only; do not pass a state-wrapped resolver with a shared baseline memo.</summary>
    public static string? Equivalent(StateArm arm, IEnumerable<PlacedRef> ownRefs, IEnumerable<PlacedRef>? floorRefs,
                                      Func<FormKey, EnableFacts?> rawFacts)
    {
        var baseline = EnablePopulation.Of(rawFacts, EnablePopulation.BaselineStateName);
        // Wrap makes a flipped root parentless, which would otherwise hide its unresolved baseline.
        if (arm.Flips.Any(k => !baseline.Resolution(k).Resolved)) return null;
        var pop = EnablePopulation.Of(arm.Wrap(rawFacts, baseline.Resolution), arm.Name);
        var text = new StringBuilder();
        foreach (var key in ownRefs.Concat(floorRefs ?? Array.Empty<PlacedRef>()).Select(r => r.FormKey)
                     .Distinct().OrderBy(k => k.ToString(), StringComparer.Ordinal))
        {
            var answer = pop.Resolution(key);
            if (!answer.Resolved) return null;
            text.Append(key).Append('=').Append(answer.Enabled ? '1' : '0').Append('\n');
        }
        return "population:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>The key for <paramref name="arm"/>'s field: the arm's name, or the baseline's when no reference in
    /// <paramref name="ownRefs"/> (the band's) or <paramref name="floorRefs"/> (the floor's: the 3x3 and its reach for an
    /// exterior cell) is enabled differently under the arm than at baseline.</summary>
    public static string For(StateArm arm, IEnumerable<PlacedRef> ownRefs, IEnumerable<PlacedRef>? floorRefs,
                             EnablePopulation pop, EnablePopulation baseline)
    {
        if (arm.IsBaseline) return EnablePopulation.BaselineStateName;
        bool Differs(PlacedRef r) => pop.Enabled(r.FormKey) != baseline.Enabled(r.FormKey);
        return ownRefs.Any(Differs) || (floorRefs?.Any(Differs) ?? false) ? arm.Name : EnablePopulation.BaselineStateName;
    }
}
