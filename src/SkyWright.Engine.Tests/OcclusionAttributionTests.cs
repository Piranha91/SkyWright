using System.Numerics;
using Mutagen.Bethesda.Plugins;
using Xunit;

namespace SkyWright.Engine.Tests;

/// <summary>The occlusion check's attribution rule (<see cref="OcclusionAttribution"/>): a candidate needs both mods.
/// Known answers KA-C1..C9 and KA4..KA6 of GATE-A-ADDENDUM.md ("Finding 3, revised"), on one PortalBox 1,000 u ahead of
/// the eye and rocks drawn as one 20 u sphere each.</summary>
[Trait("tier", "unit")]
public sealed class OcclusionAttributionTests
{
    const string Base = "base game", S = "Selected", U = "Unselected";
    const string A10 = """
    {"identity": "attribution-test-a10", "minimumEyeDistance": 42, "maximumAbsNormalZ": 0.001, "frozen": false,
     "boxSilhouette": true, "evidence": ["test"], "horizontalPortalBoxNormalDownEyeAbove": true}
    """;
    static readonly OcclusionRule Rule = OcclusionRule.Load(System.Text.Encoding.UTF8.GetBytes(A10)).Rule;
    static readonly Vector3 Eye = Vector3.Zero;
    static readonly FormKey P = FormKey.Factory("000800:Skyrim.esm"), R = FormKey.Factory("000801:Skyrim.esm"),
                            E = FormKey.Factory("000802:Skyrim.esm"), Unread = FormKey.Factory("000900:Skyrim.esm"),
                            Rock = FormKey.Factory("000901:Skyrim.esm");
    static readonly Vec3 Inside = new(0, 2000, 0), Inside2 = new(2, 2000, 0), Outside = new(3000, 2000, 0);

    /// <summary>A plane version: a 2,000 x 1,000 u PortalBox facing the eye at y = 1,000, or tilted 30 degrees.</summary>
    static OcclusionVersion Plane(int plugin, string mod, bool tilted = false, bool disabled = false)
    {
        var rot = new Vec3(tilted ? MathF.PI / 6f : 0f, 0, 0);
        var prim = new OcclusionPrimitive(OcclusionPrimitiveKind.PortalBox, new Vector3(2000, 2, 1000), new Vector3(0, 1000, 0), rot, 1f);
        return new(plugin, mod, false, disabled, null, false, new Vec3(0, 1000, 0), rot, 1f, null, prim);
    }

    static OcclusionVersion Content(int plugin, string mod, Vec3 at, FormKey? parent = null, bool disabled = false, FormKey? baseKey = null)
        => new(plugin, mod, false, disabled, parent, false, at, default, 1f, baseKey ?? Rock, null);

    static IReadOnlyList<SphereBound>? Shapes(OcclusionVersion v) =>
        v.Base == Unread ? null : new[] { new SphereBound(new Vector3(v.Position.X, v.Position.Y, v.Position.Z), 20f) };

    static Attribution Run(OcclusionChains c)
    {
        var plain = OcclusionAttribution.Attribute(P, R, Eye, Rule, c, Shapes, Base);
        var trace = new List<OcclusionAttributionStep>();
        Assert.Equal(plain, OcclusionAttribution.Attribute(P, R, Eye, Rule, c, Shapes, Base, trace.Add));
        Assert.NotEmpty(trace);
        return plain;
    }

    [Fact]
    public void Trace_names_the_actual_earlier_version_and_supported_negative()
    {
        var c = new OcclusionChains();
        c.Add(P, Plane(2, S)); c.Add(R, Content(0, Base, Outside)); c.Add(R, Content(1, U, Inside));
        var trace = new List<OcclusionAttributionStep>();
        var answer = OcclusionAttribution.Attribute(P, R, Eye, Rule, c, Shapes, Base, trace.Add);
        Assert.Equal(AttributionKind.Candidate, answer.Kind);
        var previous = Assert.Single(trace.Where(t => t.Stage == "without content mod"));
        Assert.Equal(new[] { U }, previous.RemovedMods);
        Assert.Equal(Content(0, Base, Outside), previous.Version);
        Assert.Equal("outside", previous.Outcome);
        Assert.False(previous.ViaDependent);
        Assert.Equal("hidden", Assert.Single(trace.Where(t => t.Stage == "full")).Outcome);
        Assert.Equal("plane absent", Assert.Single(trace.Where(t => t.Stage == "without plane mod")).Outcome);
    }

    [Fact]
    public void Trace_preserves_removal_sets_and_dependent_reattribution()
    {
        var c = new OcclusionChains();
        c.Add(P, Plane(2, S)); c.Add(R, Content(0, Base, Inside)); c.Add(R, Content(1, U, Inside));
        c.SetMasterMods(0, new[] { U }); // deliberately inconsistent order: the trace must disclose the approximation
        var trace = new List<OcclusionAttributionStep>();
        var answer = OcclusionAttribution.Attribute(P, R, Eye, Rule, c, Shapes, Base, trace.Add);
        Assert.True(answer.ViaDependent);
        var steps = trace.Where(t => t.Stage == "without content mod").ToArray();
        Assert.Equal(2, steps.Length);
        Assert.Equal(new[] { U }, steps[0].RemovedMods);
        Assert.Equal("hidden", steps[0].Outcome);
        Assert.True(steps[0].ViaDependent);
        Assert.Equal(new[] { U, Base }.OrderBy(x => x, StringComparer.Ordinal), steps[1].RemovedMods);
        Assert.Equal("content absent", steps[1].Outcome);
    }

    static void Expect(Attribution a, AttributionKind kind, string reason, string? planeMod, string? contentMod, string message)
        => Assert.True(a.Kind == kind && a.Reason == reason && a.PlaneMod == planeMod && a.ContentMod == contentMod,
                       $"{message} (got {a.Kind}, '{a.Reason}', plane {a.PlaneMod}, content {a.ContentMod})");

    [Fact]
    public void KA_C1_a_nudge_inside_an_existing_base_shadow_is_base_over_base()
    {
        var c = new OcclusionChains();
        c.Add(P, Plane(0, Base)); c.Add(R, Content(0, Base, Inside)); c.Add(R, Content(1, U, Inside2));
        Expect(Run(c), AttributionKind.Counted, OcclusionAttribution.BaseOverBase, Base, Base,
               "an in-place fix inside an existing shadow made a row");
    }

    [Fact]
    public void Snapshot_incomplete_winning_content_is_not_a_geometric_answer()
    {
        var c = new OcclusionChains(); c.Add(P, Plane(2, S));
        c.Add(R, Content(1, U, Inside) with { FactsComplete = false });
        Assert.Equal(OcclusionAttribution.RecordUnread, Run(c).Reason);
        Assert.Equal(AttributionKind.CannotTell, Run(c).Kind);
    }

    [Fact]
    public void Snapshot_incomplete_winning_plane_is_not_absence()
    {
        var c = new OcclusionChains(); c.Add(P, Plane(2, S) with { Primitive = null, FactsComplete = false });
        c.Add(R, Content(1, U, Inside));
        Assert.Equal(OcclusionAttribution.RecordUnread, Run(c).Reason);
        Assert.Equal(AttributionKind.CannotTell, Run(c).Kind);
    }

    [Fact]
    public void Snapshot_incomplete_earlier_plane_cannot_prove_necessity()
    {
        var c = new OcclusionChains(); c.Add(P, Plane(0, Base) with { Primitive = null, FactsComplete = false });
        c.Add(P, Plane(2, S)); c.Add(R, Content(1, U, Inside));
        Assert.Equal(OcclusionAttribution.RecordUnread, Run(c).Reason);
        Assert.Equal(AttributionKind.CannotTell, Run(c).Kind);
    }

    [Fact]
    public void Snapshot_incomplete_earlier_content_cannot_prove_necessity()
    {
        var c = new OcclusionChains(); c.Add(P, Plane(2, S));
        c.Add(R, Content(0, Base, Outside) with { FactsComplete = false }); c.Add(R, Content(1, U, Inside));
        Assert.Equal(OcclusionAttribution.RecordUnread, Run(c).Reason);
        Assert.Equal(AttributionKind.CannotTell, Run(c).Kind);
    }

    [Fact]
    public void Snapshot_incomplete_parent_does_not_default_to_enabled()
    {
        var c = new OcclusionChains(); c.Add(P, Plane(2, S)); c.Add(R, Content(1, U, Inside, parent: E));
        c.Add(E, Content(1, U, Outside) with { FactsComplete = false });
        Assert.Equal(OcclusionAttribution.EnableUnresolved, Run(c).Reason);
        Assert.Equal(AttributionKind.CannotTell, Run(c).Kind);
    }

    [Fact]
    public void Snapshot_explicit_deletion_still_proves_absence_without_placement()
    {
        var c = new OcclusionChains(); c.Add(P, Plane(0, Base) with { Deleted = true, Primitive = null, FactsComplete = false });
        c.Add(P, Plane(2, S)); c.Add(R, Content(1, U, Inside));
        Assert.Equal(AttributionKind.Candidate, Run(c).Kind);
    }

    [Fact]
    public void Snapshot_deleted_parent_cannot_inherit_an_enabled_state()
    {
        var c = new OcclusionChains(); c.Add(P, Plane(2, S)); c.Add(R, Content(1, U, Inside, parent: E));
        c.Add(E, Content(1, U, Outside, parent: P) with { Deleted = true, FactsComplete = false });
        Assert.Equal(AttributionKind.NotHidden, Run(c).Kind);
    }

    [Fact]
    public void Snapshot_a_deleted_winner_does_not_need_the_other_incomplete_record()
    {
        foreach (bool deletePlane in new[] { false, true })
        {
            var c = new OcclusionChains();
            c.Add(P, Plane(2, S) with { Deleted = deletePlane, FactsComplete = false, Primitive = null });
            c.Add(R, Content(1, U, Inside) with { Deleted = !deletePlane, FactsComplete = false });
            Assert.Equal(AttributionKind.NotHidden, Run(c).Kind);
        }
    }

    [Fact]
    public void Snapshot_freeze_refuses_record_and_dependency_mutations()
    {
        var c = new OcclusionChains(); c.Add(P, Plane(2, S)); c.Add(R, Content(1, U, Inside)); c.Freeze();
        Assert.Throws<InvalidOperationException>(() => c.Add(P, Plane(3, U)));
        Assert.Throws<InvalidOperationException>(() => c.SetMasterMods(2, new[] { U }));
        Assert.Throws<NotSupportedException>(() => ((IList<OcclusionVersion>)c.Of(P)!).Add(Plane(3, U)));
        Assert.Same(c, c.Freeze());
        Assert.Equal(AttributionKind.Candidate, Run(c).Kind);
    }

    [Fact]
    public void Snapshot_freeze_detaches_previously_exposed_builder_lists()
    {
        var c = new OcclusionChains(); c.Add(P, Plane(2, S)); c.Add(R, Content(1, U, Inside));
        var before = (IList<OcclusionVersion>)c.Of(P)!;
        c.Freeze(); before.Add(Plane(3, U));
        Assert.Equal(S, c.Version(P, null)!.Mod);
        Assert.Single(c.Of(P)!);
        Assert.Equal(AttributionKind.Candidate, Run(c).Kind);
    }

    [Fact]
    public void KA_C2_a_mod_moving_a_rock_into_a_base_plane_shadow_is_counted_base_plane_over_mod()
    {
        var c = new OcclusionChains();
        c.Add(P, Plane(0, Base)); c.Add(R, Content(0, Base, Outside)); c.Add(R, Content(1, U, Inside));
        Expect(Run(c), AttributionKind.Counted, OcclusionAttribution.BasePlaneOverMod, Base, U,
               "a rock a mod moved into a base plane's shadow was not attributed to that mod");
    }

    [Fact]
    public void KA_C3_a_new_rock_in_a_base_plane_shadow_is_counted_base_plane_over_mod()
    {
        var c = new OcclusionChains();
        c.Add(P, Plane(0, Base)); c.Add(R, Content(1, U, Inside));
        Expect(Run(c), AttributionKind.Counted, OcclusionAttribution.BasePlaneOverMod, Base, U,
               "a mod's new rock under a base plane was not counted as base plane over mod content");
    }

    [Fact]
    public void KA_C5_a_selected_mods_plane_over_a_base_rock_another_mod_nudged_is_no_candidate()
    {
        var c = new OcclusionChains();
        c.Add(P, Plane(2, S)); c.Add(R, Content(0, Base, Inside)); c.Add(R, Content(1, U, Inside2));
        Expect(Run(c), AttributionKind.Counted, OcclusionAttribution.ModPlaneOverBase, S, Base,
               "a mod's new plane over a base rock another mod only nudged made a candidate");
    }

    [Fact]
    public void KA_C6_a_selected_mods_plane_over_a_rock_another_mod_moved_into_its_shadow_is_a_candidate()
    {
        var c = new OcclusionChains();
        c.Add(P, Plane(2, S)); c.Add(R, Content(0, Base, Outside)); c.Add(R, Content(1, U, Inside));
        Expect(Run(c), AttributionKind.Candidate, OcclusionAttribution.CandidateText, S, U,
               "a plane of one mod over a rock another mod moved into its shadow was not a candidate of the two");
    }

    [Fact]
    public void KA_C7_a_rock_another_mod_switches_on_through_its_enable_parent_is_that_mods_content()
    {
        var c = new OcclusionChains();
        c.Add(P, Plane(2, S));
        c.Add(E, Content(0, Base, Outside, disabled: true)); c.Add(E, Content(1, U, Outside));
        c.Add(R, Content(0, Base, Inside, parent: E));
        Expect(Run(c), AttributionKind.Candidate, OcclusionAttribution.CandidateText, S, U,
               "a rock enabled only by another mod's enable parent was not attributed to that mod");
    }

    /// <summary>A switch that starts off in the base game, is turned on by <paramref name="by"/>, then only copied.</summary>
    static void Switch(OcclusionChains c, string by, params string[] copiers)
    {
        c.Add(E, Content(0, Base, Outside, disabled: true)); c.Add(E, Content(1, by, Outside));
        for (int i = 0; i < copiers.Length; i++) c.Add(E, Content(5 + i, copiers[i], Outside));
    }

    [Fact]
    public void A_copied_enable_parent_keeps_the_mod_that_switched_the_object_on()
    {
        foreach (var copiers in new[] { new[] { "Copy" }, new[] { "Copy", "Copy2" }, new[] { S } })
        {
            var c = new OcclusionChains();
            c.Add(P, Plane(2, S)); Switch(c, U, copiers); c.Add(R, Content(0, Base, Inside, parent: E));
            Expect(Run(c), AttributionKind.Candidate, OcclusionAttribution.CandidateText, S, U,
                   $"copying the switch ({string.Join(", ", copiers)}) hid the mod that turned it on");
        }
    }

    [Fact]
    public void A_base_plane_a_mod_switches_on_is_that_mods_plane_also_through_a_copy()
    {
        foreach (var copiers in new[] { Array.Empty<string>(), new[] { "Copy" }, new[] { U } })
        {
            var c = new OcclusionChains();
            c.Add(P, Plane(0, Base) with { EnableParent = E }); Switch(c, S, copiers); c.Add(R, Content(1, U, Inside));
            Expect(Run(c), AttributionKind.Candidate, OcclusionAttribution.CandidateText, S, U,
                   $"a base plane switched on by a mod (copied by {copiers.Length}) was called a base plane");
        }
    }

    [Fact]
    public void A_switch_a_mod_only_copied_blames_nobody()
    {
        var c = new OcclusionChains();
        c.Add(P, Plane(2, S)); c.Add(E, Content(0, Base, Outside)); c.Add(E, Content(1, U, Outside));
        c.Add(R, Content(0, Base, Inside, parent: E));
        Expect(Run(c), AttributionKind.Counted, OcclusionAttribution.ModPlaneOverBase, S, Base,
               "a mod that only copied a switch was blamed for it");
    }

    [Fact]
    public void A_far_switch_up_the_chain_is_found_past_a_copied_near_one()
    {
        var far = FormKey.Factory("000803:Skyrim.esm"); var c = new OcclusionChains();
        c.Add(P, Plane(2, S)); c.Add(far, Content(0, Base, Outside, disabled: true)); c.Add(far, Content(1, U, Outside));
        c.Add(E, Content(0, Base, Outside, parent: far)); c.Add(E, Content(3, "Copy", Outside, parent: far));
        c.Add(R, Content(0, Base, Inside, parent: E));
        Expect(Run(c), AttributionKind.Candidate, OcclusionAttribution.CandidateText, S, U, "the far switch was missed");
    }

    [Fact]
    public void A_mods_plane_over_another_mods_object_stays_a_candidate_when_the_plane_mod_also_switches_it_on()
    {
        var c = new OcclusionChains();
        c.Add(P, Plane(2, S)); Switch(c, S); c.Add(R, Content(3, U, Inside, parent: E));
        Expect(Run(c), AttributionKind.Candidate, OcclusionAttribution.CandidateText, S, U, "the object's own mod was dropped");
    }

    [Fact]
    public void KA_C8_attribution_follows_the_plugins_mods()
    {
        var c = new OcclusionChains();
        c.Add(P, Plane(2, S)); c.Add(R, Content(1, U, Inside)); c.Add(R, Content(2, S, Inside));
        Expect(Run(c), AttributionKind.Candidate, OcclusionAttribution.CandidateText, S, U,
               "a selected mod's patch re-stating another mod's rock took the rock from that mod");
    }

    [Fact]
    public void KA_C9_an_override_that_does_not_change_the_plane_gives_it_back_to_its_earlier_owner()
    {
        var c = new OcclusionChains();
        c.Add(P, Plane(0, Base)); c.Add(P, Plane(2, S)); c.Add(R, Content(0, Base, Inside));
        Expect(Run(c), AttributionKind.Counted, OcclusionAttribution.BaseOverBase, Base, Base,
               "a mod re-stating a base plane unchanged was blamed for what the base plane hides");
    }

    [Fact]
    public void KA4_a_refused_plane_is_cannot_tell()
    {
        var c = new OcclusionChains();
        c.Add(P, Plane(2, S, tilted: true)); c.Add(R, Content(1, U, Inside));
        Expect(Run(c), AttributionKind.CannotTell, OcclusionAttribution.RuleRefuses, S, U,
               "a plane the rule refuses was not cannot tell");
    }

    [Fact]
    public void An_unsupported_earlier_plane_cannot_establish_both_mods_are_needed()
    {
        var c = new OcclusionChains();
        c.Add(P, Plane(0, Base, tilted: true));
        c.Add(P, Plane(2, S));
        c.Add(R, Content(1, U, Inside));
        Expect(Run(c), AttributionKind.CannotTell, OcclusionAttribution.RuleRefuses, S, U,
               "refusing the earlier plane was treated as proof that its shadow does not hide the object");
    }

    [Fact]
    public void KA5_one_mods_plane_over_its_own_rock_is_its_own()
    {
        var c = new OcclusionChains();
        c.Add(P, Plane(2, S)); c.Add(R, Content(2, S, Inside));
        Expect(Run(c), AttributionKind.Counted, OcclusionAttribution.OwnPlane, S, S,
               "a mod's plane over its own rock made a candidate");
    }

    [Fact]
    public void KA6_base_over_base_is_counted()
    {
        var c = new OcclusionChains();
        c.Add(P, Plane(0, Base)); c.Add(R, Content(0, Base, Inside));
        Expect(Run(c), AttributionKind.Counted, OcclusionAttribution.BaseOverBase, Base, Base,
               "the base game's plane over its own rock made a candidate");
    }

    [Fact]
    public void A_rock_outside_the_shadow_is_not_hidden_and_an_unreadable_model_is_cannot_tell()
    {
        var c = new OcclusionChains();
        c.Add(P, Plane(2, S)); c.Add(R, Content(1, U, Outside));
        Expect(Run(c), AttributionKind.NotHidden, OcclusionAttribution.NotHiddenText, S, U, "a rock outside the shadow was hidden");
        var d = new OcclusionChains();
        d.Add(P, Plane(2, S)); d.Add(R, Content(1, U, Inside, baseKey: Unread));
        Expect(Run(d), AttributionKind.CannotTell, OcclusionAttribution.ModelUnread, S, U, "an unreadable model was not cannot tell");
    }

    [Fact]
    public void A_disabled_plane_hides_nothing_and_an_earlier_version_from_a_dependent_plugin_is_flagged()
    {
        var c = new OcclusionChains();
        c.Add(P, Plane(2, S, disabled: true)); c.Add(R, Content(1, U, Inside));
        Expect(Run(c), AttributionKind.NotHidden, OcclusionAttribution.NotHiddenText, S, U, "a disabled plane hid a rock");
        var d = new OcclusionChains();
        d.SetMasterMods(3, new[] { S });                     // plugin 3 (mod Patch) masters S
        d.Add(P, Plane(0, Base)); d.Add(P, Plane(3, "Patch")); d.Add(P, Plane(4, S));
        d.Add(R, Content(0, Base, Inside));
        var a = Run(d);
        Assert.True(a.ViaDependent && a.Kind == AttributionKind.Counted,
                    $"an earlier version from a plugin that masters the removed mod was not flagged (got {a.Kind}, dependent {a.ViaDependent})");
    }
}
