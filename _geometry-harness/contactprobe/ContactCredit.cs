using HarnessShared;
using Mutagen.Bethesda.Plugins;

// CONTACT, the decisions between the judged rows and the emit: which rows are the class the emit carries, and the class's
// physical predicate, as an emitted record states it and as a --base arm re-measures it. Moved out of Program.cs's
// top-level statements unchanged so a self-test can hold them to known answers (task
// 2026-10-14-probe-toplevel-decisions-testable). proofprobe compiles this file in for the predicate's case on its
// ct-synth ContactIndex.
static class ContactCredit
{
    /// <summary>The rule the default pass's emit was measured under (task 2026-10-20-contactprobe-sweep-emit-policy): the rule's
    /// version and every option that changes the emit's rows or coverage. conflictdiff refuses two emits whose policies differ, and
    /// --reverse-of refuses a baseline measured under another. Bump the version when the sweep's contact rule changes.</summary>
    /// v2 (2026-10-24): a light whose base record has no model is no dependent (ContactIndex.IsBodiless).
    /// v3 (2026-10-25): nor is an activator or a door whose base record has no model, and such a door is no host (station AD).
    /// v4: exclude hidden, effect and refractive shapes from the labelled render fallback.
    /// v5: report decoded exclusions separately from unjudgeable geometry in coverage.
    /// v6 (2026-12-31): the outdoor ground holds things up; loose clutter holds up no fixture; a bounds box is no contact; a base is
    /// judged by its flag and collision, never its editor id; an object switched off through its parent is set aside; loose items with
    /// nothing measured beneath them, or that a quest names, are emitted.
    public const string SweepPolicyVersion = "placement_contact_v6";

    public static string SweepPolicy(float eps, float reach, bool radius, bool bos, bool allRows, IEnumerable<string> forceEnable)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var forced = forceEnable.Select(f => f.ToLowerInvariant()).OrderBy(f => f, StringComparer.Ordinal).ToList();
        return string.Join("|", SweepPolicyVersion, "eps " + eps.ToString("R", inv), "reach " + reach.ToString("R", inv),
                           "radius " + (radius ? "on" : "off"), "bos " + (bos ? "on" : "off"), "all-rows " + (allRows ? "on" : "off"),
                           "force-enable " + (forced.Count == 0 ? "none" : string.Join(",", forced)));
    }

    /// <summary>The rule the --terrain emit was measured under (task 2026-10-21-contactprobe-terrain-empty-space-policy). Its own
    /// version, so conflictdiff never compares a terrain emit with a sweep or empty-space one.</summary>
    /// v2: terrain uses the shape-filtered dependent body and its bottom.
    public const string TerrainPolicyVersion = "terrain_support_v2";

    public static string TerrainPolicy(float eps, float floatThreshold, float burialThreshold, float burialShare, int sample, bool absolute,
                                       float supportReach, bool radius, bool bos, IEnumerable<string> forceEnable)
        => string.Join("|", TerrainPolicyVersion, "eps " + R(eps), "float " + R(floatThreshold), "burial " + R(burialThreshold),
                       "burial-share " + R(burialShare), "sample " + sample.ToString(System.Globalization.CultureInfo.InvariantCulture),
                       "absolute " + OnOff(absolute), "support-reach " + R(supportReach), "radius " + OnOff(radius), "bos " + OnOff(bos), Forced(forceEnable));

    /// <summary>The rule the --empty-space emit was measured under: its version, the contact and search options, and the anchor
    /// gate's stated parameters.</summary>
    /// v2 (2026-10-24): a light whose base record has no model is no fixture and no member of an assembly (ContactIndex.IsBodiless).
    /// v3 (2026-10-25): nor is an activator or a door whose base record has no model (station AD).
    /// v4: assembly membership and geometry include only eligible render fallback shapes.
    /// v5 (2026-12-31): a placement, switch or mesh that cannot be read is not judged, where it read as absent or grounded; loose
    /// clutter joins nothing to a floor or wall.
    public const string EmptySpacePolicyVersion = "empty_space_v5";

    public static string EmptySpacePolicy(float eps, float reach, float minAnchorDim, int maxMembers, float anchorReport, bool radius, bool bos,
                                          IEnumerable<string> forceEnable)
        => string.Join("|", EmptySpacePolicyVersion, "eps " + R(eps), "reach " + R(reach), "min-anchor " + R(minAnchorDim),
                       "max-members " + maxMembers.ToString(System.Globalization.CultureInfo.InvariantCulture), "anchor-report " + R(anchorReport),
                       "radius " + OnOff(radius), "bos " + OnOff(bos), Forced(forceEnable));

    static string R(float v) => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
    static string OnOff(bool v) => v ? "on" : "off";
    static string Forced(IEnumerable<string> forceEnable)
    {
        var forced = forceEnable.Select(f => f.ToLowerInvariant()).OrderBy(f => f, StringComparer.Ordinal).ToList();
        return "force-enable " + (forced.Count == 0 ? "none" : string.Join(",", forced));
    }

    /// <summary>The emit's class: a dependent left Stranded or Orphaned, the Bethesda floor withheld. A Fixed one always; a loose one
    /// only when it matters to a player's game: nothing measured lies beneath it within reach, or a quest names it.</summary>
    public static bool Emitted(DependentMotion motion, ContactVerdict verdict, DependencyPopulation population, bool nothingBeneath = false, bool questObject = false)
        => verdict is ContactVerdict.Stranded or ContactVerdict.Orphaned && population != DependencyPopulation.BethesdaFloor
           && (motion == DependentMotion.Fixed || motion == DependentMotion.Movable && (nothingBeneath || questObject));

    /// <summary>How far the nearest measured thing is, in the emit's words. Null: nothing was measured within reach.</summary>
    public static string Nearest(float? nearest, float reach)
        => nearest is { } d ? $"nearest thing now {d:0.#}u" : $"nothing measured within {reach:0.#} u";

    // THE PHYSICAL PREDICATE of a CONTACT row (2026-09-03; handoff 2026-09-12): the dependent still touches nothing within ε
    // under the arm being read — the class's own winner-arm test with the provenance half ("the mover's side did not re-place
    // it") taken off. A sham on the mover's side that nudges the dependent 1 u reads MovedTogether and leaves the class; the
    // dependent still floats. A dependent deleted or disabled at runtime under the arm is Gone (nothing floats); one whose
    // geometry or enable chain cannot be read is Unmeasured.
    public static (PhysicalState State, string Detail) Physical(bool measured, float? distance, float pen, float eps, string against)
    {
        if (!measured) return (PhysicalState.Unmeasured, "the winner arm was not measured");
        if (pen > eps) return (PhysicalState.Gone, $"sunk {pen:0.#}u into {against}");
        if (distance is not { } dist) return (PhysicalState.Holds, $"touches nothing within {eps:0.#}u (nothing was measured near it)");
        if (dist <= eps) return (PhysicalState.Gone, $"touches {against} at {dist:0.#}u");
        return (PhysicalState.Holds, $"touches nothing within {eps:0.#}u (nearest {dist:0.#}u)");
    }

    /// <summary>The predicate re-measured for one dependent under the order <paramref name="cidx"/> holds.</summary>
    public static (PhysicalState State, string Detail) Predicate(ContactIndex cidx, BoxHash<FormKey> winHash, FormKey dep, float eps,
                                                               Func<FormKey, string> baseLabel, Func<FormKey, bool>? questObject = null)
    {
        var idx = cidx.Index;
        var snaps = idx.History.Of(dep);
        if (snaps is null || snaps.Count == 0) return (PhysicalState.Unmeasured, "the dependent is not placed in this order");
        var win = snaps[^1];
        if (win.Deleted || idx.IsDeletedNow(dep)) return (PhysicalState.Gone, "the dependent is deleted under this order — nothing floats");
        var en = cidx.WinnerEnable(dep);
        if (!en.Resolved) return (PhysicalState.Unmeasured, "the dependent's enable chain cannot be followed in this order");
        if (!en.Enabled) return (PhysicalState.Gone, "the dependent is disabled at runtime under this order — nothing floats");
        var b = cidx.WinnerBase(dep);
        if (cidx.Summary(b) is not { CanDepend: true } g) return (PhysicalState.Unmeasured, "the dependent has no solid to test under this order");
        if (g.StandIn) return (PhysicalState.Unmeasured, "the dependent's mesh could not be read under this order");
        var box = cidx.WorldBox(b, win);
        if (box.IsEmpty) return (PhysicalState.Unmeasured, "the dependent has no geometry under this order");
        var c = cidx.BestContact(dep, snaps.Count - 1, b, win, box, winHash, cidx.WinnerPlacement, (k, _) => cidx.WinnerBase(k), out _);
        if (c is not null && ContactIndex.Touches(c.Contact.EffectivePenetration, c.Contact.FacingDistance, eps))
            return Physical(true, c.Contact.FacingDistance, c.Contact.EffectivePenetration, eps, baseLabel(cidx.WinnerBase(c.Against)));
        if (cidx.GroundUnder(dep, snaps.Count - 1, b, win) is { } ground)
        {
            if (ground.Unread is { } why) return (PhysicalState.Unmeasured, why);
            if (ground.Clearance <= eps) return (PhysicalState.Gone, "stands on or in the outdoor ground");
        }
        var (near, _, beneath) = cidx.LookRound(dep, winHash);
        // a loose item is listed only when nothing lies beneath it or a quest names it, so it is asked the same here
        if (cidx.MotionOf(b) == DependentMotion.Movable && beneath && questObject?.Invoke(dep) != true)
            return (PhysicalState.Gone, $"a loose item with something measured beneath it within {cidx.Reach:0.#}u");
        return (PhysicalState.Holds, $"touches nothing within {eps:0.#}u ({Nearest(near, cidx.Reach)})");
    }
}
