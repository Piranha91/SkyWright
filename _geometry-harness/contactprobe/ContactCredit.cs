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
    /// v7 (2026-12-31): a deeply sunk item of a type the overlap check does not compare is emitted.
    public const string SweepPolicyVersion = "placement_contact_v7";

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

    /// <summary>A sunk item the emit carries: one a mod's change left more than <paramref name="eps"/> deeper inside something than it
    /// was authored, of a record type the overlap check does not compare (<see cref="OverlapIndex.ComparedTypes"/>), and only
    /// where the two come from different plugins. The overlap check lists the other types, so nothing is listed twice.</summary>
    public static bool EmittedSunk(DependentMotion motion, ContactVerdict verdict, DependencyPopulation population, string type,
                                   float depth, float authored, float eps, bool crossPlugin)
        => verdict == ContactVerdict.Sunk && motion != DependentMotion.Unknown && population != DependencyPopulation.BethesdaFloor && crossPlugin
           && !OverlapIndex.ComparedTypes.Contains(type) && depth - MathF.Max(authored, 0f) > eps;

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

    /// <summary>A sunk row's own predicate: the item still sits more than ε inside something, past what was authored. Never a statement
    /// about where the game's physics puts it. <paramref name="against"/>, the object it was listed in, has to be readable or
    /// measurably not there, or "clear" would only mean that nothing was measured.</summary>
    public static (PhysicalState State, string Detail) SunkPredicate(ContactIndex cidx, BoxHash<FormKey> winHash, FormKey dep, FormKey? against,
                                                                   float eps, Func<FormKey, string> baseLabel)
    {
        var (c, refusal) = WinnerContact(cidx, winHash, dep, eps, "sunk");
        if (refusal is { } r) return r;
        if (c is not null && c.Contact.EffectivePenetration - MathF.Max(c.PreexistingDepth, 0f) > eps)
            return (PhysicalState.Holds, $"sunk {c.Contact.EffectivePenetration:0.#}u into {baseLabel(cidx.WinnerBase(c.Against))}");
        if (against is { } host && !cidx.Index.IsDeletedNow(host))
        {
            var en = cidx.WinnerEnable(host);
            if (!en.Resolved) return (PhysicalState.Unmeasured, "the enable chain of the object it was sunk in cannot be followed in this order");
            if (en.Enabled && cidx.Summary(cidx.WinnerBase(host)) is not { CanHost: true, StandIn: false })
                return (PhysicalState.Unmeasured, "the object it was sunk in could not be read under this order");
        }
        return (PhysicalState.Gone, $"no longer sunk more than {eps:0.#}u into anything measured");
    }

    /// <summary>What the dependent touches under the order the index holds, or the answer that needs no contact.</summary>
    static (ArmContact? Contact, (PhysicalState, string)? Refusal) WinnerContact(ContactIndex cidx, BoxHash<FormKey> winHash, FormKey dep, float eps, string what)
    {
        var idx = cidx.Index;
        var snaps = idx.History.Of(dep);
        if (snaps is null || snaps.Count == 0) return (null, (PhysicalState.Unmeasured, "the dependent is not placed in this order"));
        var win = snaps[^1];
        if (win.Deleted || idx.IsDeletedNow(dep)) return (null, (PhysicalState.Gone, $"the dependent is deleted under this order — nothing is {what}"));
        var en = cidx.WinnerEnable(dep);
        if (!en.Resolved) return (null, (PhysicalState.Unmeasured, "the dependent's enable chain cannot be followed in this order"));
        if (!en.Enabled) return (null, (PhysicalState.Gone, $"the dependent is disabled at runtime under this order — nothing is {what}"));
        var b = cidx.WinnerBase(dep);
        if (cidx.Summary(b) is not { CanDepend: true } g) return (null, (PhysicalState.Unmeasured, "the dependent has no solid to test under this order"));
        if (g.StandIn) return (null, (PhysicalState.Unmeasured, "the dependent's mesh could not be read under this order"));
        var box = cidx.WorldBox(b, win);
        if (box.IsEmpty) return (null, (PhysicalState.Unmeasured, "the dependent has no geometry under this order"));
        return (cidx.BestContact(dep, snaps.Count - 1, b, win, box, winHash, cidx.WinnerPlacement, (k, _) => cidx.WinnerBase(k), out _), null);
    }

    /// <summary>The predicate re-measured for one dependent under the order <paramref name="cidx"/> holds.</summary>
    public static (PhysicalState State, string Detail) Predicate(ContactIndex cidx, BoxHash<FormKey> winHash, FormKey dep, float eps,
                                                               Func<FormKey, string> baseLabel, Func<FormKey, bool>? questObject = null)
    {
        var (c, refusal) = WinnerContact(cidx, winHash, dep, eps, "floating");
        if (refusal is { } r) return r;
        var snaps = cidx.Index.History.Of(dep)!;
        var win = snaps[^1];
        var b = cidx.WinnerBase(dep);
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
