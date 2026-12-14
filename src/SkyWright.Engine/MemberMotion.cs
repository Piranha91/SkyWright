using System.Numerics;
using System.Runtime.CompilerServices;


namespace SkyWright.Engine;

// MEMBERS UNDER MOTION (one shared reader for every motion consumer). A member that moves under the engine's own animation
// or physics occupies a region, read here once under one rule set (MemberRules, derived from the reach rules) and used two
// ways: samples (posed soups, each with a certified displacement bound and an origin) and a decision loop that refines those
// samples against a predicate the consumer supplies (crosses / clear(margin) / open) until witness, never or cannot_tell.
// Mechanisms: NIF and behaviour-graph clips; transition blends between graph states on a multi-node chain (one weight for
// every node, sign-aligned quaternions); hkbBlenderGenerator with 2 or 3 children; hkbReferencePoseGenerator (stored pose,
// reference pose and every state's poses); pinned limited-hinge chains (hinge angles within the file's limits, either sense,
// from the stored angle); a book on a BOOK base at its closed, stored pose. What the files cannot bound refuses by name.
//
// The decision loop works on cells: a clip's time interval, a blend's box over (each clip's time, the blend weights), a
// hinge island's box over its angles, and single poses (the stored pose, the reference pose, a clip's end, a hinge limit
// corner). Each cell carries a certified bound on how far any point moves from its representative pose over the cell
// (SweptGeometry.DeltaBound's chain composition fed by a per-node bound; for a hinge the Lipschitz bound PhysicsReach's
// envelope uses). A cell the partner keeps open is split, largest bound first, until the budget is spent. A witness is
// taken from the most direct origin: a pose that is not a blend or a swing outranks one that is (P1, P2).
//
// Blend bound per node (MemberMotion.Blend.cs): the outputs of the children (their clips' bounds over the cell's times) are
// combined with the weights over the cell. nlerp: the normalised weighted sum moves by at most 1/m times the change of the sum,
// m the shortest the sum can be over the cell (radial projection onto the ball of radius m is 1-Lipschitz; two children with
// product at least c: m^2 = 1 - 2 w (1 - w) (1 - c) at the cell's w nearest 0.5; three: 1/3). slerp (two children): each
// child's angle times the geodesic interpolant's endpoint sensitivity, sin(x W) / sin W (x: 1 - w or w; W the widest arc
// over the cell, at most 90 degrees), plus the arc times the weight change. A cell in which a product can change sign is split
// into the engine's two sign branches; translation and scale are linear in the weights.
//
// STATUS: implemented at Gate C (lane M).

/// <summary>The one rule set every consumer reads motion under, derived from the reach rules (there are no per-consumer
/// options). <c>Blend</c>: transition blends and hkbBlenderGenerator children are sampled. <c>ReferencePose</c>: the
/// reference-pose generator is read (with the graph's binding policy and a missing sequence's stored pose, as the reach
/// rule `graph`). <c>ClipNames</c>: a clip resolves through the character's animation list. <c>Hinge</c>: a pinned
/// limited-hinge island is sampled over its hinge angles. <c>Book</c>: a BOOK base is read closed, at its stored pose.
/// <c>Skin</c>: the reach rule `skin` (two weight sources posed when they disagree on drawn vertices).</summary>
public sealed record MemberRules(bool Blend = true, bool ReferencePose = true, bool ClipNames = true, bool Hinge = true,
                                 bool Book = true, bool Skin = true)
{
    /// <summary>The shared rule set every consumer uses under <c>--motion</c>.</summary>
    public static readonly MemberRules Shared = new();

    /// <summary>The rule set the reach rules name (physics = Hinge, graph = ReferencePose, the Part 3b blend and clip-name rules,
    /// book, skin).</summary>
    public static MemberRules Of(ReachRules rules) =>
        new(rules.Blend, rules.Graph, rules.ClipNames, rules.Physics, rules.BookArt, rules.Skin);

    /// <summary>The reach rules this rule set corresponds to for a base of the given record type (BOOK takes the book rule).</summary>
    public ReachRules Reach(string? baseRecordType) =>
        new(Physics: Hinge, Graph: ReferencePose, BookArt: Book && MemberMotion.IsBook(baseRecordType), BaseRecordType: baseRecordType,
            Skin: Skin, ClipNames: ClipNames, Blend: Blend);
}

/// <summary>A mechanism that moves the member. Kind: <c>clip</c>, <c>blend</c>, <c>blender</c>, <c>hinge</c>,
/// <c>reference-pose</c>, <c>book-closed</c>. Certification: <c>certified</c> (an exact union with a stated per-cell bound,
/// relative to the model the label names) or <c>modelling rule</c> / <c>read by class name</c>.</summary>
public sealed record MemberMechanism(string Kind, string Label, string Certification);

/// <summary>Status <c>static</c>, <c>moving</c> or <c>refused</c> (Reason names the cause). TransitionSeconds: the longest
/// transition effect duration the graph's files state (null when none applies or a duration is bound to a variable;
/// TransitionNote then says which).</summary>
public sealed record MemberModel(string Status, string? Reason, IReadOnlyList<MemberMechanism> Mechanisms, IReadOnlyList<string> Labels,
                                 MotionModel Motion, MemberRules Rules, MotionPlacement? Placement,
                                 double? TransitionSeconds = null, string? TransitionNote = null);

/// <summary>A predicate's answer for one posed sample: <c>crosses</c> (Note may say how, e.g. alpha-only), <c>clear</c>
/// with a certified margin (the posed soup lies at least Margin from the partner), or <c>open</c>.</summary>
public sealed record MemberTest(string Kind, double Margin = 0, string? Note = null, bool Reached = false)
{
    internal bool PiecesChecked { get; init; }
    public static MemberTest Crosses(string? note = null) => new("crosses", 0, note);
    /// <summary>Clear by the pose's surfaces. <paramref name="reached"/>: the partner's box meets the box of the poses the
    /// predicate has been given so far, so a solid the member's parts may close into, in a pose no sample holds, could hold
    /// the partner (MemberMotion.Decide then answers cannot_tell where the member's solidity cannot be told).</summary>
    public static MemberTest Clear(double margin, bool reached = false) => new("clear", margin, null, reached);
    public static readonly MemberTest Open = new("open");
}

/// <summary>The consumer's predicate: a posed, placed (world) soup with its per-triangle material tags and the certified
/// bound on how far any of its points moves within the sample's cell. <paramref name="neverSolid"/>: the member's geometry
/// is never read as a solid (SweptGeometry.NeverSolid, asked of the mesh by MemberMotion.Decide; a pose that holds one
/// source's own part need not show the shape that makes it so).</summary>
public delegate MemberTest MemberPredicate(TriangleSoup posedWorldSoup, string[]? tags, double delta, bool neverSolid);

/// <summary>DeltaTarget: the initial sampling's target bound; the decision loop refines below it wherever the partner keeps a
/// cell open, until Budget posed evaluations are spent.</summary>
public sealed record MemberSweep(double DeltaTarget = 0.5, int Budget = 4096)
{
    /// <summary>Decide only. Try the two-endpoint path-length test on eligible NIF clips.</summary>
    public bool EndpointBisection { get; init; }
}

/// <summary>Optional per-decision counters. Supply a fresh instance for each measured query.</summary>
public sealed class MotionSearchStats
{
    public int EligibleIntervals { get; internal set; }
    public int EndpointTests { get; internal set; }
    public int EndpointClears { get; internal set; }
    public int FallbackClips { get; internal set; }
}

/// <summary>A discovery proxy (<see cref="MemberMotion.DiscoveryProxy"/>): status <c>built</c> with the closed per-sample boxes as one
/// soup and their union, or the region's refusal.</summary>
public sealed record DiscoveryProxyBoxes(string Status, string? Reason, TriangleSoup? Soup, Aabb Box, int SampleCount, double MaxDelta,
                                         bool Converged, IReadOnlyList<MotionAnimation> Animations);

/// <summary>Decision <c>witness</c>, <c>never</c>, <c>cannot_tell</c> or <c>refused</c>. A witness names its sample's Origin
/// (<c>clip</c>, <c>rest</c>, <c>blend</c>, <c>swing</c>, <c>reference</c>), the animation(s) and time(s), the blend weights or the
/// hinge angles (radians, from the stored pose), the label (what it means for a player) and the predicate's note. Width is the
/// bound a cannot_tell leaves; Evaluations counts posed samples tested.</summary>
public sealed record MemberDecision(string Decision, string? Reason, string? Origin, string? AnimationId, float? Time,
                                    string? AnimationB, float? TimeB, IReadOnlyList<double>? Weights, IReadOnlyList<double>? Angles,
                                    string? Label, string? Note, double Width, int Evaluations, bool Converged);

public static partial class MemberMotion
{
    // member_motion_v2 (2026-12-11): NIF quaternion key bounds read the angle in double precision and cover every key a
    // cell spans.
    // member_motion_v3 (2026-12-11): a cell spanning several NIF quaternion keys is bounded by its departure from the cell's first
    // pose, not by the path length (nif_motion_v3).
    // member_motion_v4 (2026-12-11): the contact predicate's containment step probes one vertex per connected piece of each member
    // (swept_sampled_certified_v4).
    // member_motion_v5 (2026-12-11): a clip whose Havok scale differs by axis is refused (nif_motion_v4).
    // member_motion_v6 (2026-12-11): Havok splines are evaluated inside their knot domain only (nif_motion_v5).
    // member_motion_v7 to v9 (2026-12-11): a reference-pose cell and a blend with a reference-pose leaf, then drawn by the X number
    // of the bone's scale, carried a margin for a scale that differs by axis (v7, v9) and were a bound only, never a witness (v8).
    // Replaced by v10; the code is gone.
    // member_motion_v10 (2026-12-11): a bone a behaviour graph drives keeps the NIF node's own scale; the scale a clip or a
    // skeleton's reference pose stores on it is not applied (nif_motion_v9, measured in game). A clip scaled by axis is read, not
    // refused (v5), and a reference-pose cell or a blend with a reference-pose leaf is exact again: no bound for a scale by axis,
    // a witness where its pose crosses.
    // member_motion_v11 (2026-12-11): a clip whose scale on a bone changes while it plays, and a graph-driven bone whose NIF node
    // has its own scale other than 1, are refused (nif_motion_v10).
    // member_motion_v12 (2026-12-11): a node scale within float rounding of 1 is not refused (nif_motion_v11).
    // member_motion_v13 (2026-12-11): Havok scales within 1e-5 of each other are one scale, and a graph that can blend sources
    // holding one bone at different scales is refused (nif_motion_v12).
    // member_motion_v14 (2026-12-12): direct controllers that overlap and share one clock are one source, posed together
    // (nif_motion_v13).
    // member_motion_v15 (2026-12-12): direct controllers that overlap and run on different clocks are refused (nif_motion_v14).
    // member_motion_v16 (2026-12-12): one clock also means one time base and one "compute scaled time" flag (nif_motion_v15).
    // member_motion_v17 (2026-12-12): a member with a direct controller also holds the pose the file stores, as a rest pose
    // tried after every key-time pose (swept_sampled_certified_v17).
    // member_motion_v18 (2026-12-12): a node named like a merged direct source no longer takes its place, and two direct
    // controllers on one node name are refused (nif_motion_v16).
    // member_motion_v19 (2026-12-12): reads nif_motion_v17 and swept_sampled_certified_v19: controllers on one clock are posed
    // together mesh-wide, and a member whose parts are swept apart on different clocks, one of them open on its own, is not
    // solid with the sentence (Region) and answers cannot_tell where Decide answered never with the partner inside the box of
    // the poses tested (Codex batch 5, C45; chunk B5-2).
    // member_motion_v20 (2026-12-12): reads swept_sampled_certified_v20 (the stored pose of a direct controller's region
    // certifies no volume), and the region's stored-pose sample carries its label for every member without a rest pose of its
    // own, not only a clip-only one (Codex batch 5, C42; chunk B5-3).
    // member_motion_v21 (2026-12-12): reads swept_sampled_certified_v26: the contact predicate answers open, not clear, for
    // a pose that is not a valid solid with the partner in its box, so Decide answers cannot_tell where it answered never
    // (review RB5b5-1; chunk B5d-1). The step also covers B5b-5 (swept_sampled_certified_v24), which changed Decide's cells
    // (a direct controller's pose holds its own part; a source that moves nothing gives no pose) without a step of this
    // string, the only one overlapprobe's swept-proxy cache is keyed by (review RB5b5-6).
    // member_motion_v22 (2026-12-12): reads swept_sampled_certified_v28: a mesh with a drawn shape that is not opaque is
    // "never solid" by a mesh-wide reading (Region, and the contact predicate through Decide), and its direct controllers'
    // poses hold their own part as an opaque mesh's do, so a contact with another controller's part where the file stores it
    // is the labelled rest witness, not a key time of this animation (review RB5b5-3; chunk B5d-3).
    // member_motion_v23 (2026-12-12): reads swept_sampled_certified_v29: a sequence's poses leave out the shapes a direct
    // controller moves, so a contact with such a part where the file stores it is the labelled rest witness, not a pose of
    // the sequence (review RB5b5-2; chunk B5d-4).
    // member_motion_v24 (2026-12-12): reads nif_motion_v20: a mesh with two sequences on one node, one keying a channel the
    // other neither keys nor sets, is refused where it was answered (review RB5c-1; chunk B5e-2).
    // member_motion_v25 (2026-12-12): reads swept_sampled_certified_v31: a member whose first pose is closed all round yet not
    // a valid solid answers cannot_tell, with the sentence, where the partner's box meets the box of the poses tested and
    // every pose is cleared by its surfaces; Decide answered never (review RB5d-5; chunk B5f-1).
    // member_motion_v26 (2026-12-12): reads swept_sampled_certified_v32: a pose that is not a valid solid is asked piece by
    // piece, so a partner in its box and outside every part is cleared: Decide answers never where it answered cannot_tell
    // with its budget spent (reviews RB5d-3 and RB5d-4; chunk B5f-2).
    // v27: retain the contact predicate's containment reason in an unresolved decision.
    // v28: expose clock clearance through render regions even if the pose sampler refuses.
    // v29: plain-language containment reasons.
    // v30: independent clock boxes include raw and normalized skin weights.
    // v31: decide containment per drawn piece on both sides of a contact.
    // v32: reject invalid skin weights in independent clock bounds.
    // v33: explain per-piece contact uncertainty by cause.
    // v34: test opacity on each piece on both sides of contact.
    // v35: apply unkeyed interpolator values outside behaviour graphs.
    // v36: use measured load poses on doors and label other possible rest poses.
    // v37: exclude the one-frame file pose of running loops.
    // v38: keep containment in closed pieces with cut-out faces.
    // v39: keep door parts that either load state leaves unwritten.
    // v40: limit the door load rule to a clamped Open and Close pair.
    // v41: refuse duplicate animation names in meshes without a graph.
    // v42: cover raw skin sums about points throughout the mesh.
    public const string PolicyVersion = "member_motion_v42";

    // ---- origins and mechanism kinds ----
    public const string OriginClip = "clip", OriginRest = "rest", OriginBlend = "blend", OriginSwing = "swing", OriginReference = "reference";
    public const string KindClip = "clip", KindBlend = "blend", KindBlender = "blender", KindHinge = "hinge",
                        KindReferencePose = "reference-pose", KindBookClosed = "book-closed";

    // ---- labels (decisions P1, P2 of 2026-10-07; GATE-A §2) ----
    /// <summary>P2: a swing witness against a partner whose collision the body's layer collides with: the body stops on it.</summary>
    public const string SwingRestsAgainst = "can rest against when disturbed";
    /// <summary>P2: a swing witness against a partner with render geometry only: a visible clip while it swings.</summary>
    public const string SwingVisibleClip = "visible clip while swinging when disturbed";
    /// <summary>The stored pose of a pinned hinge island (origin rest).</summary>
    public const string HingeRestLabel = "rest: stored pose; the gravity equilibrium is not established";
    /// <summary>A sample of a crossbow-like graph's reference-pose generator (origin reference).</summary>
    public const string ReferenceLabel = "reference pose read by class name; visible only if the placed item runs its graph";
    /// <summary>Kept refusal: a free chain of movable bodies on a base other than BOOK.</summary>
    public const string FreeChainRefusal = "physics: free-chain hinges (no immovable body) on a non-BOOK base: no envelope; the drop and rest rules are a different mechanism";
    /// <summary>Decision 1 of the Gate B review: a pinned body whose node an animation also drives is refused by name (whether the
    /// animation moves a simulated body is not established; the in-game reading G-1 would settle it).</summary>
    public const string AnimatedPinnedRefusal = "physics: a pinned body's node is also animated";
    /// <summary>Lane K (decision 6, after the in-game reading of 2026-10-09): a NiTransformController on movable bodies' own nodes is
    /// bounded by the hinge swing alone; the label states the reading's limit.</summary>
    public const string AnimatedPinnedLabel = "swing alone: a NiTransformController also drives a pinned body's node; in one in-game reading it moved nothing when the 3D was created in view; whether it ever runs is not established";
    /// <summary>The stored pose of a model whose graph holds a reference-pose generator (origin rest).</summary>
    public const string GraphRestLabel = "rest: stored pose (visible as placed; whether the placed item runs its graph is not established)";
    /// <summary>A swing witness before the partner's collision is read (the consumer adds the P2 meaning).</summary>
    public const string SwingLabel = "swing: within the file's hinge limits, in either sense, from the stored pose; reached when disturbed";
    /// <summary>The blend mechanism's model (decision 2 of the Gate B review: the union of nlerp and slerp).</summary>
    public const string BlendModelLabel = "blend: one weight for every node, sign-aligned quaternions, the engine's pose blend taken as nlerp or slerp (both sampled), clocks independent; three or more poses as the normalised weighted mean";

    /// <summary>P1: what a crossing seen only inside a blend means: a named minor transient, never a fix by itself.</summary>
    public static string TransientLabel(double? seconds, string? note) =>
        "transient: crossing seen only inside a blend; minor, never a fix by itself ("
        + (seconds is { } s ? $"a transition of at most {s.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} s" : note ?? "blend duration not stated by the files")
        + ")";

    /// <summary>P2: the meaning of a swing witness from the partner's solid status.</summary>
    public static string SwingMeaning(bool partnerCollides) => partnerCollides ? SwingRestsAgainst : SwingVisibleClip;

    internal static bool IsBook(string? baseRecordType) => baseRecordType is "BOOK" or "Book";

    static readonly ConditionalWeakTable<MemberModel, MemberReading> Readings = new();

    static MemberModel Refused(string why, MotionModel? motion, MemberRules rules, MotionPlacement? placement) =>
        new("refused", why, Array.Empty<MemberMechanism>(), Array.Empty<string>(),
            motion ?? new MotionModel("refused", why, "none", [], [], [], [], null), rules, placement);

    /// <summary>Read what moves a member, under the shared rules.</summary>
    public static MemberModel Read(byte[] nif, Func<string, byte[]?>? read, MotionPlacement? placement, MemberRules? rules = null)
    {
        rules ??= MemberRules.Shared;
        try { return ReadCore(nif, read, placement, rules); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Refused("member reading failed: " + ex.Message, null, rules, placement);
        }
    }

    static MemberModel ReadCore(byte[] nif, Func<string, byte[]?>? read, MotionPlacement? placement, MemberRules rules)
    {
        var phys = rules.Hinge || rules.Book ? PhysicsReach.Classify(nif) : null;
        bool constrained = phys is { Constraints.Count: > 0 };
        bool book = rules.Book && IsBook(placement?.BaseRecordType);
        GraphOptions? go = rules.ReferencePose
            ? new GraphOptions(true, true, true, ClipNames: rules.ClipNames, Blend: rules.Blend, Members: true)
            : new GraphOptions(ClipNames: rules.ClipNames, Blend: rules.Blend, Members: true);
        var mech = new List<MemberMechanism>();
        var labels = new List<string>();
        var reading = new MemberReading();

        // ---- the book rule: a BOOK base is read closed, at its stored pose (no animation, no hinge sampling) ----
        if (book)
        {
            var plain = NifMotion.Read(nif, read, placement);
            bool moves = constrained || plain.Animations.Count > 0 || plain.Status == "refused";
            var closed = NifMotion.Read(nif, read, placement, new MotionReadOptions(IgnorePhysics: true, IgnoreAnimation: true, SkinUnion: rules.Skin));
            if (closed.Status == "refused") return Refused(closed.Reason ?? "refused", closed, rules, placement);
            if (!moves) return Done(closed, "static");
            mech.Add(new MemberMechanism(KindBookClosed, MeshReach.BookClosedLabel, "modelling rule"));
            reading.Rest = true; reading.RestLabel = MeshReach.BookClosedLabel;
            labels.Add(MeshReach.BookClosedLabel);
            return Done(closed, "moving");
        }

        // ---- physics: which rule a constrained file takes ----
        bool hinge = false;
        if (constrained && rules.Hinge)
        {
            switch (phys!.Kind)
            {
                case "pinned": hinge = true; break;
                case "fixed": break;   // nothing simulated: read as if unconstrained
                case "free-chain":
                    return Refused(FreeChainRefusal, null, rules, placement);
                case "mixed":
                    return Refused("physics: pinned and free bodies in one file are not supported", null, rules, placement);
                default: break;   // free, none, refused: the constraint refusal stands (the motion reader names it)
            }
        }
        bool ignorePhysics = constrained && rules.Hinge && phys!.Kind is "pinned" or "fixed";
        var motion = NifMotion.Read(nif, read, placement, new MotionReadOptions(IgnorePhysics: ignorePhysics, Graph: go, SkinUnion: rules.Skin));
        if (motion.Status == "refused") return Refused(motion.Reason ?? "refused", motion, rules, placement);
        if (motion.Labels is { } ml) labels.AddRange(ml);
        var rig = NifMotion.RigOf(nif, motion, read);
        reading.Rig = rig;
        var g = motion.Graph;

        // ---- graph: kept refusals, transition durations, blend families ----
        double? seconds = null; string? note = null;
        if (g is not null)
        {
            bool blends = g.States.Count(s => s.GeneratorKind != "state_machine") > 1 || (g.Blenders?.Count ?? 0) > 0;
            if (blends && rules.Blend)
            {
                if (g.Classes.Contains("hkbBoneWeightArray"))
                    return Refused("behaviour graph holds an hkbBoneWeightArray: per-bone blend weights break the single blend weight", motion, rules, placement);
                if (g.Classes.FirstOrDefault(c => c.EndsWith("TransitionEffect", StringComparison.Ordinal) && c != "hkbBlendingTransitionEffect") is { } other)
                    return Refused($"behaviour graph transition effect class {other} is not read", motion, rules, placement);
                var fx = g.Transitions ?? Array.Empty<HavokTransitionEffect>();
                bool bound = g.Bindings?.Any(b => b.OwnerClass == "hkbBlendingTransitionEffect" && b.MemberPath == "duration") == true;
                if (bound) note = "a transition's duration is bound to a graph variable";
                else if (fx.Count == 0) note = "no transition effect in the files";
                else seconds = fx.Max(x => (double)(x.Duration ?? 0));
                var why = BuildFamilies(reading, rig, g, seconds, note);
                if (why is not null) return Refused(why, motion, rules, placement);
            }
        }
        foreach (var s in rig.Sources.Values)
            (s.Animation.Source == "behaviour-reference-pose" ? reading.ReferenceIds : reading.ClipIds).Add(s.Animation.Id);
        if (reading.ReferenceIds.Count > 0) { reading.Rest = true; reading.RestLabel = GraphRestLabel; }

        // ---- the hinge part ----
        if (hinge)
        {
            var (tree, why) = PhysicsReach.HingeTreeOf(nif, motion, read);
            if (tree is null) return Refused(why ?? "physics: hinge tree refused", motion, rules, placement);
            // lane K (decision 6): a NIF transform controller driving only movable bodies' own nodes is left out; the swing bounds it
            var swingOnly = rig.Sources.Values.Where(s => s.Animation.Source == "nif-controller" && s.Nodes.Count > 0
                && s.Nodes.All(n => rig.NodeByName.TryGetValue(n, out var nd) && tree.BodyOfNode.ContainsKey(nd))).ToList();
            // decision 1 of the Gate B review: any other animation driving a pinned body's node (or a node above or below it) refuses
            foreach (var src in rig.Sources.Values.Except(swingOnly))
                foreach (var dn in src.Nodes)
                {
                    if (!rig.NodeByName.TryGetValue(dn, out var dNode)) continue;
                    var dChain = rig.Chain(dNode);
                    foreach (var bNode in tree.BodyOfNode.Keys)
                        if (ReferenceEquals(bNode, dNode) || dChain.Any(c => ReferenceEquals(c, bNode)) || rig.Chain(bNode).Any(c => ReferenceEquals(c, dNode)))
                            return Refused($"{AnimatedPinnedRefusal} (body node '{bNode.Name?.String}'{(dn == bNode.Name?.String ? "" : $", node '{dn}'")} driven by {src.Animation.Id}): whether the animation moves a simulated body is not established",
                                           motion, rules, placement);
                }
            foreach (var s in swingOnly) reading.ClipIds.Remove(s.Animation.Id);
            reading.Tree = tree;
            reading.Rest = true; reading.RestLabel ??= HingeRestLabel;
            mech.Add(new MemberMechanism(KindHinge, PhysicsReach.HingeLabel + "; every angle within the limits in either sense, from the stored angle"
                                                    + (swingOnly.Count > 0 ? "; " + AnimatedPinnedLabel : ""), "certified relative to the file's limits"));
            if (!labels.Contains(PhysicsReach.HingeLabel)) labels.Add(PhysicsReach.HingeLabel);
            if (swingOnly.Count > 0) labels.Add(AnimatedPinnedLabel);
        }

        if (reading.ClipIds.Count > 0) mech.Insert(0, new MemberMechanism(KindClip, "clip samples", "certified"));
        if (reading.ReferenceIds.Count > 0)
        {
            mech.Add(new MemberMechanism(KindReferencePose, ReferenceLabel, "read by class name"));
            if (!labels.Contains(MeshReach.ReferencePoseLabel)) labels.Add(MeshReach.ReferencePoseLabel);
        }
        if (reading.Blends.Any(f => f.Kind == KindBlend))
        {
            mech.Add(new MemberMechanism(KindBlend, BlendModelLabel + "; " + TransientLabel(seconds, note), "certified relative to the stated model"));
            labels.Add(BlendModelLabel);
        }
        foreach (var bl in reading.Blends.Where(f => f.Kind == KindBlender).Select(f => f.Blender).Distinct())
            mech.Add(new MemberMechanism(KindBlender, $"hkbBlenderGenerator '{bl}': its children's poses over the weight simplex (weights not read)", "certified relative to the stated model"));
        foreach (var fixedLabel in reading.FixedBlenders)
            mech.Add(new MemberMechanism(KindBlender, fixedLabel, "read from the file"));
        bool moving = mech.Count > 0 && (motion.Status == "moving" || reading.Tree is not null || reading.ReferenceIds.Count > 0);
        return Done(motion, moving ? "moving" : motion.Status, seconds, note);

        MemberModel Done(MotionModel m, string status, double? sec = null, string? nt = null)
        {
            reading.Rig ??= NifMotion.RigOf(nif, m, read);
            var mm = new MemberModel(status, null, mech, labels, m, rules, placement, sec, nt);
            Readings.AddOrUpdate(mm, reading);
            return mm;
        }
    }

    internal static MemberReading ReadingOf(byte[] nif, MemberModel model, Func<string, byte[]?>? read)
    {
        if (Readings.TryGetValue(model, out var r)) return r;
        var again = Read(nif, read, model.Placement, model.Rules);
        return Readings.TryGetValue(again, out r) ? r : throw new InvalidOperationException("member reading unavailable: " + again.Reason);
    }

    /// <summary>True when the reading has nothing but clip animations: the region is exactly SweptGeometry.Build's.</summary>
    internal static bool ClipOnly(MemberReading r) => !r.Rest && r.ReferenceIds.Count == 0 && r.Blends.Count == 0 && r.Tree is null;

    /// <summary>True when the member's region is exactly today's clip-only swept region (a consumer keeps its existing output).</summary>
    public static bool IsClipOnly(byte[] nif, MemberModel model, Func<string, byte[]?>? read = null) =>
        model.Status != "refused" && ClipOnly(ReadingOf(nif, model, read));

    /// <summary>The mesh-wide rule for consumers testing an individual known pose with a MemberPredicate.</summary>
    public static bool NeverSolid(byte[] nif, MemberModel model, VolumeGeometry geometry, Func<string, byte[]?>? read = null) =>
        SweptGeometry.NeverSolid(ReadingOf(nif, model, read).Rig, geometry);

    /// <summary>The member's samples in model space (origin set on every sample that is not a clip sample).</summary>
    public static SweptRegion Region(byte[] nif, MemberModel model, VolumeGeometry geometry, MemberSweep? sweep = null,
                                     Func<string, byte[]?>? read = null, CancellationToken cancellationToken = default)
    {
        sweep ??= new MemberSweep();
        SweptRegion Refuse(string? why) => new("refused", why, geometry, model.Motion.Animations, Array.Empty<SweptSample>(), 0, false, false);
        if (model.Status == "refused")
            return Refuse(model.Reason) with { ClockBox = geometry == VolumeGeometry.Render ? model.Motion.ClockBox : null };
        var samples = new List<SweptSample>();
        var topology = new SweptGeometry.SampleTopology();
        // Keep a mechanism's own rest distinct from a conditional file pose.
        bool ownRest = ReadingOf(nif, model, read).Rest;
        var why = SampleRegion(nif, model, geometry, sweep, read, cancellationToken, (id, t, soup, tags, d, origin, own) =>
        {
            var shared = topology.Share(soup, tags, own is not null);
            samples.Add(new SweptSample(id, t, shared.Soup, shared.Tags, d, origin,
                                        !ownRest && origin == OriginRest && id == SweptGeometry.StoredId ? SweptGeometry.RestLabel(model.Motion.Animations) : null) { Triangles = own });
        }, out var anims, out bool converged);
        if (why is not null) return Refuse(why);
        // the region's solidity, and the sentence when it cannot be told, from their one owner (SweptGeometry.Solidity)
        var rig = NifMotion.RigOf(nif, model.Motion, read);
        var (solid, apart) = SweptGeometry.Solidity(rig, anims, geometry, samples[0].Soup, cancellationToken);
        return new SweptRegion("built", null, geometry, anims, samples, samples.Max(s => s.Delta), converged, solid)
            { SolidUnknown = apart };
    }

    /// <summary>The sampling loop of <see cref="Region"/> and <see cref="DiscoveryProxy"/>: a clip-only member through SweptGeometry's
    /// loop (Build's samples), any other member's cells refined largest bound first and posed in precedence order. Each posed sample
    /// goes to <paramref name="sink"/> (id, time, soup, tags, delta, origin, and the triangles it holds when it is a source's own
    /// part: SweptGeometry.OwnParts) and is not kept here. Returns the refusal, or null.</summary>
    static string? SampleRegion(byte[] nif, MemberModel model, VolumeGeometry geometry, MemberSweep sweep, Func<string, byte[]?>? read,
                                CancellationToken cancellationToken, Action<string, float, TriangleSoup, string[]?, double, string?, HeldTriangles?> sink,
                                out IReadOnlyList<MotionAnimation> anims, out bool converged)
    {
        anims = model.Motion.Animations;
        converged = false;
        int count = 0;
        var r = ReadingOf(nif, model, read);
        if (ClipOnly(r))
        {
            var clipWhy = SweptGeometry.Sample(nif, model.Motion, null, geometry, new MotionOptions(sweep.DeltaTarget, sweep.Budget), read,
                                               cancellationToken, (id, t, soup, tg, d, own) => { count++; sink(id, t, soup, tg, d, id == SweptGeometry.StoredId ? OriginRest : null, own); },
                                               out var clipAnims, out converged);
            if (clipWhy is not null) return clipWhy;
            anims = clipAnims;
            return count == 0 ? "no animation to sweep" : null;
        }
        var ctx = MemberCtx.Of(model, r, geometry);
        if (ctx.Refusal is not null) return ctx.Refusal;
        var cells = InitialCells(ctx);
        // refine the largest bound first until every bound meets the target or the sample budget is spent
        var pq = new PriorityQueue<MemberCell, double>();
        var done = new List<MemberCell>();
        foreach (var c in cells) { if (c.Splittable && c.Delta > sweep.DeltaTarget) pq.Enqueue(c, -c.Delta); else done.Add(c); }
        converged = true;
        while (pq.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (done.Count + pq.Count + 1 > sweep.Budget) { converged = false; break; }
            var c = pq.Dequeue();
            foreach (var k in c.Split(ctx))
            {
                if (k.Splittable && k.Delta > sweep.DeltaTarget) pq.Enqueue(k, -k.Delta); else done.Add(k);
            }
        }
        while (pq.Count > 0) done.Add(pq.Dequeue());
        if (done.Any(c => c.Delta > sweep.DeltaTarget)) converged = false;
        foreach (var c in done.OrderBy(c => c.Precedence))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var p = c.Pose(ctx);
            if (p.Status == "nothing") continue;   // a source's own part that is no triangle (SweptGeometry.OwnParts): no sample
            if (p.Status != "posed") return $"{c.Describe()}: {p.Reason}";
            count++;
            sink(c.SampleId, c.SampleTime, p.Soup!, p.Tags, c.Delta, c.Origin == OriginClip ? null : c.Origin, p.Triangles);
        }
        return count == 0 ? "no pose to sample" : null;
    }

    /// <summary>The samples a discovery consumer (overlapprobe's swept proxy) may use: a clip-only member's region as today; any other
    /// member's only when it converged in its budget, otherwise refused, naming the width left (a box wider than the budget could
    /// narrow carries no information).</summary>
    public static SweptRegion DiscoveryRegion(byte[] nif, MemberModel model, VolumeGeometry geometry, MemberSweep? sweep = null,
                                              Func<string, byte[]?>? read = null, CancellationToken cancellationToken = default)
    {
        var r = Region(nif, model, geometry, sweep, read, cancellationToken);
        // a clip-only member keeps today's proxy, converged or not (the base manifests carry such proxies; unchanged by construction)
        if (r.Status != "built" || r.Converged || ClipOnly(ReadingOf(nif, model, read))) return r;
        return r with { Status = "refused", Reason = NotConverged(r.MaxDelta), Samples = Array.Empty<SweptSample>() };
    }

    static string NotConverged(double width) =>
        $"motion region did not converge in budget (width {width.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} u)";

    /// <summary>overlapprobe's <c>--motion swept</c> proxy: <see cref="DiscoveryRegion"/>'s samples, each reduced as it is posed to one
    /// closed box (its vertex bounds grown by its delta), in sample order, and their union. No posed sample is kept, so memory does
    /// not grow with the sample count. Refused with DiscoveryRegion's reason.</summary>
    public static DiscoveryProxyBoxes DiscoveryProxy(byte[] nif, MemberModel model, VolumeGeometry geometry, MemberSweep? sweep = null,
                                                     Func<string, byte[]?>? read = null, CancellationToken cancellationToken = default)
    {
        sweep ??= new MemberSweep();
        DiscoveryProxyBoxes Refuse(string? why) => new("refused", why, null, Aabb.Empty, 0, 0, false, model.Motion.Animations);
        if (model.Status == "refused") return Refuse(model.Reason);
        var v = new List<Vector3>(); var idx = new List<int>(); var deltas = new List<double>();
        var total = Aabb.Empty;
        var why = SampleRegion(nif, model, geometry, sweep, read, cancellationToken, (_, _, soup, _, d, _, _) =>
        {
            var lo = soup.Vertices.Aggregate(new Vector3(float.MaxValue), Vector3.Min) - new Vector3((float)d);
            var hi = soup.Vertices.Aggregate(new Vector3(float.MinValue), Vector3.Max) + new Vector3((float)d);
            int b0 = v.Count;
            for (int k = 0; k < 8; k++) v.Add(new((k & 1) == 0 ? lo.X : hi.X, (k & 2) == 0 ? lo.Y : hi.Y, (k & 4) == 0 ? lo.Z : hi.Z));
            foreach (var t in BoxTriangles) idx.Add(b0 + t);
            total = total.Add(lo).Add(hi);
            deltas.Add(d);
        }, out var anims, out bool converged);
        if (why is not null) return Refuse(why);
        double maxDelta = deltas.Max();
        // DiscoveryRegion's rule: a clip-only member keeps its proxy, converged or not; any other member only when converged
        if (!converged && !ClipOnly(ReadingOf(nif, model, read)))
            return new("refused", NotConverged(maxDelta), null, Aabb.Empty, 0, maxDelta, converged, anims);
        return new("built", null, new TriangleSoup(v.ToArray(), idx.ToArray()), total, deltas.Count, maxDelta, converged, anims);
    }

    static readonly int[] BoxTriangles = { 0,2,1, 1,2,3, 4,5,6, 5,7,6, 0,1,4, 1,5,4, 2,6,3, 3,6,7, 0,4,2, 2,4,6, 1,3,5, 3,7,5 };

    /// <summary>Witness / never / cannot_tell of the member, placed, against the consumer's predicate.</summary>
    public static MemberDecision Decide(byte[] nif, MemberModel model, VolumeGeometry geometry, Vec3 position, Vec3 rotation, float scale,
                                        MemberSweep? sweep, MemberPredicate predicate, Func<string, byte[]?>? read = null,
                                        CancellationToken cancellationToken = default, MotionSearchStats? stats = null)
    {
        sweep ??= new MemberSweep();
        static MemberDecision Refuse(string? why, int evals = 0) => new("refused", why, null, null, null, null, null, null, null, null, null, 0, evals, false);
        if (model.Status == "refused") return Refuse(model.Reason);
        var r = ReadingOf(nif, model, read);
        var ctx = MemberCtx.Of(model, r, geometry);
        if (ctx.Refusal is not null) return Refuse(ctx.Refusal);
        double s = Math.Abs(scale);
        int evals = 0, budget = Math.Max(1, sweep.Budget);
        MemberCell? best = null; MemberTest? bestT = null;
        var open = new PriorityQueue<MemberCell, double>();
        var unresolved = new List<MemberCell>();
        bool budgetOut = false;
        string? poseRefusal = null;
        bool reached = false;   // a pose was cleared by its surfaces with the partner inside the box of the poses tested
        bool piecesChecked = true;
        bool neverSolid = SweptGeometry.NeverSolid(r.Rig, geometry);   // mesh-wide, as Region reads it
        Dictionary<MemberCell, string>? notes = null;
        TriangleSoup? first = null;   // the first pose tested: the one the predicate reads the member's solidity from

        MemberTest? Evaluate(MemberCell c, double d)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var p = c.Pose(ctx);
            if (p.Status == "nothing") return null;   // OwnParts found no triangle on this clock.
            if (p.Status != "posed") { poseRefusal = $"{c.Describe()}: {p.Reason}"; return null; }
            evals++;
            var placed = SpatialOverlap.TransformSoup(p.Soup!, position, rotation, scale);
            first ??= placed;
            var t = predicate(placed, p.Tags, d, neverSolid);
            if (t.Kind == "crosses" && c.RepRealized) { best = c; bestT = t; return null; }
            return t;
        }

        // Both endpoints contribute to the same interval. Keep its reason even
        // when the second pose, rather than the first, leaves the interval open.
        bool Cleared(MemberCell interval, MemberTest t, double d)
        {
            if (t.Kind == "open" && t.Note is { } note) (notes ??= new())[interval] = note;
            if (t.Kind != "clear" || !(t.Margin > d)) return false;
            reached |= t.Reached;
            if (t.Reached) piecesChecked &= t.PiecesChecked;
            return true;
        }

        void Test(MemberCell c)
        {
            if (poseRefusal is not null || (best is not null && c.Precedence >= best.Precedence)) return;
            if (evals >= budget) { budgetOut = true; unresolved.Add(c); return; }
            // Schwarzer, Saha & Latombe (2005), Lemma 1, equal clearance allocation.
            // Any point at any intermediate time is within half its total travel of
            // at least one endpoint. BOTH clearances must strictly exceed that half.
            var two = c as ClipCell;
            bool endpoints = two?.UseTravel == true && double.IsFinite(c.Delta);
            if (endpoints && stats != null) stats.EligibleIntervals++;
            double d = c.Delta * s * (endpoints ? 0.5 : 1);
            var t = Evaluate(c, d);
            if (t is null) return;
            if (Cleared(c, t, d))
            {
                if (!endpoints) return;
                if (evals >= budget) { budgetOut = true; unresolved.Add(c); return; }
                if (stats != null) stats.EndpointTests++;
                var end = Evaluate(two!.Endpoint(ctx), d);
                if (end is null) return;
                if (Cleared(c, end, d))
                {
                    if (stats != null) stats.EndpointClears++;
                    return;
                }
            }
            if (c.Splittable) open.Enqueue(c, -c.Delta); else unresolved.Add(c);
        }

        foreach (var c in InitialCells(ctx, sweep.EndpointBisection, stats).OrderBy(c => c.Precedence)) Test(c);
        while (open.Count > 0 && poseRefusal is null)
        {
            var c = open.Dequeue();
            if (best is not null && c.Precedence >= best.Precedence) continue;
            if (evals >= budget) { budgetOut = true; unresolved.Add(c); continue; }
            foreach (var k in c.Split(ctx)) Test(k);
        }
        if (poseRefusal is not null) return Refuse(poseRefusal, evals);
        var left = unresolved.Where(c => best is null || c.Precedence < best.Precedence).ToList();
        if (best is not null)
        {
            string? n = bestT!.Note;
            if (left.Count > 0)
                n = (n is null ? "" : n + "; ") + $"not resolved in budget: a {string.Join("/", left.Select(c => c.Origin).Distinct())} pose may also cross";
            return best.Witness(ctx, n, evals);
        }
        // Per-piece clearance settles a cut first pose for contact. Independently
        // swept parts can still close around the partner between samples.
        if (left.Count == 0 && reached && first is not null
            && SweptGeometry.Solidity(NifMotion.RigOf(nif, model.Motion, read), model.Motion.Animations, geometry, first, cancellationToken).Unknown is { } apart
            && (!piecesChecked || apart != SweptGeometry.CutSentence))
            return new("cannot_tell", apart, null, null, null, null, null, null, null, null, null, 0, evals, false);
        if (left.Count == 0) return new("never", null, null, null, null, null, null, null, null, null, null, 0, evals, true);
        double width = left.Max(c => c.Delta) * s;
        string reason = budgetOut
            ? $"budget exhausted: {budget} posed evaluations spent with {left.Count} cells open (largest bound {width.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} u)"
            : "a pose lies within the rounding bound of the partner and no pose crosses it";
        string? openNote = notes is null ? null : left.Select(c => notes.GetValueOrDefault(c)).FirstOrDefault(n => n is not null);
        if (openNote == SweptGeometry.ContainmentSentence && first is not null)
            openNote = SweptGeometry.Solidity(r.Rig, model.Motion.Animations, geometry, first, cancellationToken).Unknown ?? openNote;
        return new("cannot_tell", openNote ?? reason, null, null, null, null, null, null, null, null, null, width, evals, false);
    }

    /// <summary>The reach box from the same reading (the reach reader's analytic boxes: the blend envelope, the hinge envelope),
    /// unchanged; every sampled pose lies inside it.</summary>
    public static (Aabb Box, string? Label, string? Refusal) Box(byte[] nif, MemberModel model, Vec3 position, Vec3 rotation, float scale,
                                                                 MemberSweep? sweep = null, Func<string, byte[]?>? read = null)
    {
        sweep ??= new MemberSweep();
        var r = MeshReach.OfModel(nif, position, rotation, scale, read,
                                  new ReachOptions(sweep.DeltaTarget, sweep.Budget, model.Rules.Reach(model.Placement?.BaseRecordType)));
        if (r.Status is "refused" or "no_geometry") return (Aabb.Empty, null, r.Reason ?? r.Status);
        return (r.Box, r.Labels.Count == 0 ? null : string.Join("; ", r.Labels), null);
    }

    // ---------------- cells ----------------
    static List<MemberCell> InitialCells(MemberCtx ctx, bool endpoints = false, MotionSearchStats? stats = null)
    {
        var r = ctx.Reading;
        var cells = new List<MemberCell>();
        if (r.Rest) cells.Add(new RestCell(r.RestLabel ?? HingeRestLabel));
        foreach (var id in r.ReferenceIds) cells.Add(new ClipCell(ctx, id, 0, 0, OriginReference));
        foreach (var id in r.ClipIds)
        {
            var a = r.Rig.Sources[id].Animation;
            if (endpoints && a.End > a.Start && r.Rig.Sources[id] is NifKeySource keys && keys.CanBoundTravel())
            {
                float start = a.Start;
                foreach (var stop in keys.KeyTimes().Where(t => t > a.Start && t < a.End).Distinct().Order().Append(a.End))
                {
                    cells.Add(new ClipCell(ctx, id, start, stop, OriginClip, true));
                    start = stop;
                }
            }
            else
            {
                if (endpoints && stats != null) stats.FallbackClips++;
                if (a.End > a.Start) cells.Add(new ClipCell(ctx, id, a.Start, a.End, OriginClip));
                cells.Add(new ClipCell(ctx, id, a.End, a.End, OriginClip));
            }
        }
        if (!r.Rest && SweptGeometry.RestLabel(r.ClipIds.Select(id => r.Rig.Sources[id].Animation)) is { } label)
            cells.Add(new RestCell(label, afterClips: true));
        foreach (var f in r.Blends) cells.AddRange(MixCell.Initial(ctx, f));
        if (r.Tree is not null && ctx.Hinge is { } hl) cells.AddRange(HingeCell.Initial(ctx, hl));
        return cells;
    }
}

/// <summary>What the member reader keeps beside a model: the rig, the clip and reference-pose sources, the blend families, the
/// hinge tree, and whether the stored pose is a rest sample.</summary>
internal sealed class MemberReading
{
    public MotionRig Rig = null!;
    public readonly List<string> ClipIds = new();
    public readonly List<string> ReferenceIds = new();
    public bool Rest;
    public string? RestLabel;
    public readonly List<MixFamily> Blends = new();
    /// <summary>Lane N: blenders read with fixed one-hot weights, each as the one child it outputs (its mechanism label).</summary>
    public readonly List<string> FixedBlenders = new();
    public PhysicsReach.HingeTree? Tree;
}

/// <summary>One decision's or region's working state: the reading, the geometry, the chain pieces DeltaBound walks and the hinge
/// layout.</summary>
internal sealed class MemberCtx
{
    public required MemberModel Model { get; init; }
    public required MemberReading Reading { get; init; }
    public required VolumeGeometry Geometry { get; init; }
    public required List<SweptGeometry.ChainPiece> Pieces { get; init; }
    public bool Collision => Geometry == VolumeGeometry.Collision;
    public HingeLayout? Hinge { get; init; }
    public string? Refusal { get; init; }
    /// <summary>The clip sources whose poses hold their own part only (SweptGeometry.OwnParts, of the sources the cells pose);
    /// the stored pose is a cell whenever one of them is a direct controller (InitialCells).</summary>
    public required IReadOnlyList<MotionSource> Own { get; init; }

    public static MemberCtx Of(MemberModel model, MemberReading r, VolumeGeometry g)
    {
        var pieces = SweptGeometry.Pieces(r.Rig, g);
        HingeLayout? hl = null; string? why = null;
        if (r.Tree is not null) (hl, why) = HingeLayout.Of(r.Tree, r.Rig, g);
        var own = SweptGeometry.OwnParts(r.Rig, g);
        return new MemberCtx { Model = model, Reading = r, Geometry = g, Pieces = pieces, Hinge = hl, Refusal = why, Own = own };
    }
}

/// <summary>A cell of the decision loop: a representative pose and a certified bound (model space) on how far any point moves from
/// it over the cell. Precedence orders origins (rest 0; clip and reference 1; blend 2; swing 3): a witness of a lower number
/// outranks one of a higher.</summary>
internal abstract class MemberCell
{
    public double Delta;
    public abstract string Origin { get; }
    public virtual int Precedence => Origin switch { MemberMotion.OriginRest => 0, MemberMotion.OriginClip or MemberMotion.OriginReference => 1, MemberMotion.OriginBlend => 2, _ => 3 };
    public abstract bool Splittable { get; }
    /// <summary>False when the representative pose is not one the engine takes (a sign branch whose choice differs there): it bounds
    /// the cell but is never a witness.</summary>
    public virtual bool RepRealized => true;
    public abstract MotionPoseSoup Pose(MemberCtx ctx);
    public abstract IEnumerable<MemberCell> Split(MemberCtx ctx);
    public abstract MemberDecision Witness(MemberCtx ctx, string? note, int evals);
    public abstract string Describe();
    public virtual string SampleId => Describe();
    public virtual float SampleTime => 0;
}

/// <summary>The stored pose (origin rest): a hinge island's, a book's (closed), or a reference-pose graph's; and, with
/// <paramref name="afterClips"/>, the stored pose of a direct controller's region, which ranks after every clip pose (chunk S8-4:
/// whether the game shows it is not established, so a key-time witness outranks it).</summary>
internal sealed class RestCell(string label, bool afterClips = false) : MemberCell
{
    public override string Origin => MemberMotion.OriginRest;
    public override int Precedence => afterClips ? 2 : base.Precedence;
    public override bool Splittable => false;
    // Controllers replaced by a hinge's swing do not own its rest pose.
    public override MotionPoseSoup Pose(MemberCtx ctx) =>
        SweptGeometry.RestPose(ctx.Reading.Rig, ctx.Geometry, ctx.Reading.ClipIds);
    public override IEnumerable<MemberCell> Split(MemberCtx ctx) => Array.Empty<MemberCell>();
    public override MemberDecision Witness(MemberCtx ctx, string? note, int evals) =>
        new("witness", null, MemberMotion.OriginRest, "stored", 0, null, null, null, null, label, note, 0, evals, true);
    public override string Describe() => "stored";
}

/// <summary>A clip's time interval [A, B] (A = B: one pose), posed at A; the bound is SweptGeometry's per-interval bound.</summary>
internal sealed class ClipCell : MemberCell
{
    readonly string id; readonly float a, b; readonly string origin;
    public bool UseTravel { get; }
    public ClipCell Endpoint(MemberCtx ctx) => new(ctx, id, b, b, origin);
    public ClipCell(MemberCtx ctx, string id, float a, float b, string origin, bool useTravel = false)
    {
        this.id = id; this.a = a; this.b = b; this.origin = origin;
        UseTravel = useTravel;
        Delta = b > a ? SweptGeometry.DeltaBound(ctx.Reading.Rig, ctx.Reading.Rig.Sources[id], ctx.Pieces, a, b, ctx.Collision, useTravel) : 0;
    }
    public override string Origin => origin;
    public override bool Splittable => b - a > 1e-6f && Delta > 0 && (a + b) / 2 > a && (a + b) / 2 < b;
    public override MotionPoseSoup Pose(MemberCtx ctx) => NifMotion.PoseWith(ctx.Reading.Rig, ctx.Reading.Rig.Sources[id], id, a, ctx.Geometry, null, ctx.Own);
    public override IEnumerable<MemberCell> Split(MemberCtx ctx)
    {
        float m = (a + b) / 2;
        return new[] { new ClipCell(ctx, id, a, m, origin, UseTravel), new ClipCell(ctx, id, m, b, origin, UseTravel) };
    }
    public override MemberDecision Witness(MemberCtx ctx, string? note, int evals)
    {
        var an = ctx.Reading.Rig.Sources[id].Animation;
        string label = origin == MemberMotion.OriginReference ? MemberMotion.ReferenceLabel : $"{an.Id} {an.Cycle} {an.Trigger}";
        return new("witness", null, origin, id, a, null, null, null, null, label, note, 0, evals, true);
    }
    public override string Describe() => $"{id}@{a.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
    public override string SampleId => id;
    public override float SampleTime => a;
}
