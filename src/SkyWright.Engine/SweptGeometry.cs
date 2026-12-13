using System.Buffers;
using System.Numerics;


namespace SkyWright.Engine;

// SWEPT REGION OF A MOVING PART (animated-object swept volume, decision record D8). For a set of animations, the posed
// geometry is sampled at every key/knot time plus uniform subdivision until each interval's certified displacement bound
// delta_i (derived from the key interpolation itself, never from samples) is <= the target, or the sample budget runs out.
//   inner R- = union of the sampled poses (real moments of the animation)
//   outer R+ = union of (sampled pose grown by delta_i)
// Decisions against a partner: witness (a sampled pose crosses / overlaps it — exact predicates, labelled with animation
// and time), never (the partner lies outside R+ — certified), cannot_tell (else, with the width that remains). Volumes
// are certified octree intervals; a 2D moving part's inner volume is 0 by statement. A witness is never a resting clash.
//
// Displacement bound per interval [a, b], per point p of a shape, composed leaf to root along the node chain (root left
// out): D_j = (s_j + dS_j) D_{j+1} + dT_j + theta_j (s_j + dS_j) r_{j+1} + dS_j r_{j+1}, where (dT, theta, dS) bound the
// node's translation, rotation angle and scale change over the interval (NifMotionKeys ranges, HavokClip.Bound) and r is
// the largest radius of the shape's points in the node's child frame at a. Chord <= arc makes the rotation term sound.
// Skinned vertices take the largest bound of their bones' chains; every point of a triangle (and a rigid solid's interior)
// moves by at most its largest vertex bound.
//
// STATUS: API frozen at the Gate B red gate; implemented.

public sealed record MotionOptions(double DeltaTarget = 0.5, int SampleBudget = 4096, double RoundingAbsolute = 1e-4,
                                   double RoundingRelative = 1e-6);

/// <summary>One sample: the posed soup at Time and the certified bound Delta on how far any point of it moves before the
/// next sample of the same animation. Index and tag arrays may be shared across samples; clone them before mutation.
/// Origin (MemberMotion): <c>rest</c>, <c>blend</c>, <c>swing</c> or <c>reference</c>; null for a clip sample, so a clip-only
/// region writes exactly what it wrote before. Label, when set, is the witness label of this sample in place of its animation's
/// (the stored pose of a direct controller's region: <see cref="SweptGeometry.ControllerRestLabel"/>). Triangles, when set,
/// says the sample holds only its own source's part and the parts nothing moves (<see cref="SweptGeometry.OwnParts"/>),
/// and which of the whole mesh's triangles those are (MotionPoseSoup.Triangles). Its vertices are the whole pose's all the
/// same, so a box of the vertices is as wide as it ever was.</summary>
public sealed record SweptSample(string AnimationId, float Time, TriangleSoup Soup, string[]? Tags, double Delta,
                                 [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Origin = null,
                                 [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Label = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public HeldTriangles? Triangles { get; init; }
}

/// <summary>Per-sample placed bounds and scaled deltas of a sweep, in Build's sample order (<see cref="SweptGeometry.PlacedSampleBounds"/>).</summary>
public sealed record SweptBounds(string Status, string? Reason, IReadOnlyList<(Aabb Bounds, double Delta)> Samples);

/// <summary>Status <c>built</c>, <c>refused</c> or <c>unknown</c>. Converged is false when the sample budget ran out
/// before every Delta met the target; MaxDelta is then the width a decision inherits. SolidUnknown, when set, is the sentence
/// saying why the region's solidity cannot be told from its samples (<see cref="SweptGeometry.SolidUnknown"/>); Solid is then
/// false, and no never and no volume may rest on it.</summary>
public sealed record SweptRegion(string Status, string? Reason, VolumeGeometry Geometry, IReadOnlyList<MotionAnimation> Animations,
                                 IReadOnlyList<SweptSample> Samples, double MaxDelta, bool Converged, bool Solid)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SolidUnknown { get; init; }
}

/// <summary>Decision <c>witness</c>, <c>never</c>, <c>cannot_tell</c> or <c>refused</c>. A witness names the animation, the
/// time and the label (animation, cycle, base record type, trigger); Width is the delta a cannot_tell leaves.</summary>
public sealed record SweptDecision(string Decision, string? Reason, string? AnimationId, float? Time, string? Label,
                                   double Width, bool Converged, double? WitnessCrossingLower, double? WitnessVolumeLower,
                                   IReadOnlyDictionary<string, double>? WitnessCrossingByTags = null);

/// <summary>Optional instrumentation and threading for <see cref="SweptGeometry.Volume"/> (animated motion follow-ups,
/// item 2, E2). Threads: the classification threads (0 or less = the processor count; 1 = serial). After the call: Cells
/// placed, NearTests made (one per cell), TriangleTests made by the near tests. The answer does not depend on Threads.</summary>
public sealed class SweptVolumeRun
{
    public int Threads { get; init; }
    public long Cells { get; internal set; }
    public long NearTests { get; internal set; }
    public long TriangleTests { get; internal set; }
    public int ThreadsUsed { get; internal set; }
}

/// <summary>[inner, outer] volume of the swept region and, with a partner solid, of its intersection with the partner. Status
/// <c>measured</c>, <c>refused</c>, or <c>cannot_tell</c> with the sentence when the region's solidity cannot be told
/// (<see cref="SweptRegion.SolidUnknown"/>): no interval is given.</summary>
public sealed record SweptVolume(string Status, string? Reason, VolumeInterval? Swept, VolumeInterval? WithPartner, bool Converged);

public static partial class SweptGeometry
{
    // swept_sampled_certified_v2 (2026-12-11): NIF quaternion key deltas read the angle in double precision.
    // swept_sampled_certified_v3 (2026-12-11): a sampled interval ending at two NIF quaternion keys at one time is bounded by its
    // departure from its first pose, not by the summed path through the jump (nif_motion_v3).
    // swept_sampled_certified_v4 (2026-12-11): the containment step probes one vertex per connected piece of each member, not one
    // vertex per soup (a buried piece listed after an outside one read as outside); index components that share a vertex position
    // at the probed pose count as one piece.
    // swept_sampled_certified_v5 (2026-12-11): a clip whose Havok scale differs by axis is refused (nif_motion_v4).
    // swept_sampled_certified_v6 (2026-12-11): Havok splines are evaluated inside their knot domain only (nif_motion_v5).
    // swept_sampled_certified_v7 to v9 (2026-12-11): a sample of a skeleton's reference pose, then drawn by the X number of the
    // bone's scale, carried a margin for a scale that differs by axis (v7, v9) and was a bound only, never a witness (v8).
    // Replaced by v10; the code is gone.
    // swept_sampled_certified_v10 (2026-12-11): a bone a behaviour graph drives keeps the NIF node's own scale; the scale a clip or
    // a skeleton's reference pose stores on it is not applied (nif_motion_v9, measured in game). A clip scaled by axis is sampled,
    // not refused (v5), and a reference-pose sample is an exact pose again: no bound for a scale by axis, a witness where it
    // crosses, inner volume where it is solid.
    // swept_sampled_certified_v11 (2026-12-11): a clip whose scale on a bone changes while it plays, and a graph-driven bone whose
    // NIF node has its own scale other than 1, are refused (nif_motion_v10).
    // swept_sampled_certified_v12 (2026-12-11): a node scale within float rounding of 1 is not refused (nif_motion_v11).
    // swept_sampled_certified_v13 (2026-12-11): Havok scales within 1e-5 of each other are one scale, and a graph that can blend
    // sources holding one bone at different scales is refused (nif_motion_v12).
    // swept_sampled_certified_v14 (2026-12-12): direct controllers that overlap and share one clock are one source, sampled
    // together (nif_motion_v13).
    // swept_sampled_certified_v15 (2026-12-12): direct controllers that overlap and run on different clocks are refused
    // (nif_motion_v14).
    // swept_sampled_certified_v16 (2026-12-12): one clock also means one time base and one "compute scaled time" flag
    // (nif_motion_v15).
    // swept_sampled_certified_v17 (2026-12-12): a region with a direct controller also holds the pose the file stores, as one
    // isolated rest sample (id "stored", origin rest, delta 0) after the key-time samples: whether such a controller shows the
    // stored pose before its first key is not established in game (review RS8-1-3; chunk S8-4).
    // swept_sampled_certified_v18 (2026-12-12): a node named like a merged direct source no longer takes its place, and two
    // direct controllers on one node name are refused (nif_motion_v16).
    // swept_sampled_certified_v19 (2026-12-12): reads nif_motion_v17 (controllers on one clock are posed together mesh-wide);
    // and a region whose parts are swept apart on different clocks, with a part that is open on its own, reads "solidity
    // cannot be told": Contact, ContactVisible and ContactBoth answer cannot_tell where they answered never, and Volume gives
    // no interval where it gave one (Codex batch 5, C45; chunk B5-2).
    // swept_sampled_certified_v20 (2026-12-12): the stored pose of a direct controller's region is left out of the volume's
    // inner bound (it stays in the outer one), so a lower bound no longer counts a pose that may never occur; and a visible
    // witness at that pose carries its label (Codex batch 5, C42; chunk B5-3).
    // swept_sampled_certified_v21 (2026-12-12): a witness the anchor check, the box check or the two-member check finds at the
    // stored pose of a direct controller's region says in its reason that the pose is not established (review RB5-5; chunk
    // B5b-1). contactprobe's anchor, box and two-member policy strings all hold this one.
    // swept_sampled_certified_v22 (2026-12-12): the "solidity cannot be told" rule counts every source swept apart whose
    // parts differ, NIF sequences as well as direct controllers (SweptApart), so a shape split between a sequence and a
    // direct controller, or between two sequences, answers cannot_tell where it answered never (review RB5-2; chunk B5b-3).
    // swept_sampled_certified_v23 (2026-12-12): sources swept apart whose parts are each closed, but whose mixed pose (one
    // source at its start, the others' parts where the file stores them) is not a valid solid, also read "solidity cannot be
    // told" (MixedSentence), so they answer cannot_tell where they answered never (review RB5-3; chunk B5b-4, the interim).
    // swept_sampled_certified_v24 (2026-12-12): where the sources swept apart are all direct controllers, a source's samples
    // hold its own part and the parts nothing moves; the other sources' parts are in their own samples and in the stored
    // pose (OwnParts). So a contact with another controller's part where the file stores it is the labelled rest witness,
    // not a pose of this animation; the volume's inner bound no longer counts it; and the mixed-pose rule of v23 reads the
    // samples as they now are, so two closed parts, one stored inside the other, are solid again (reviews RB5-3 and RB5-4;
    // chunk B5b-5).
    // swept_sampled_certified_v25 (2026-12-12): no answer of the engine changes; contactprobe's record of a moving member
    // against a still one (MotionReview, whose policy holds this string) now carries the witness's label, so a contact found
    // only at a direct controller's stored pose no longer reads as a plain certain contact; a stored record without the
    // field is not to be reused (review RB5b-2; chunk B5c-1).
    // swept_sampled_certified_v26 (2026-12-12): in Contact's containment step a pose that is not a valid solid, with the
    // partner in its box, is unclear instead of "outside" (ParityUnreadable): two closed parts that overlap where the file
    // stores them, with the partner inside both, answer cannot_tell where they answered never (review RB5b5-1; chunk B5d-1).
    // swept_sampled_certified_v27 (2026-12-12): a held pose the two-member check is given (HeldSoups) holds its source's own
    // part where the region's samples do (OwnParts), so ContactBoth no longer names a witness "rests at its held pose" from
    // another controller's part where the file stores it; that contact is found at the region's stored sample and answers
    // cannot_tell (review RB5b5-4; chunk B5d-2). contactprobe's two-member policy string holds this one.
    // swept_sampled_certified_v28 (2026-12-12): "never read as a solid" (the render geometry of a mesh with a drawn shape
    // that is not opaque) is asked of the mesh (NeverSolid), not of the first sample's tags, so such a mesh's direct
    // controllers swept apart also hold their own part only (OwnParts no longer leaves it out): a contact with another
    // controller's part where the file stores it is the labelled rest witness there too (review RB5b5-3; chunk B5d-3).
    // swept_sampled_certified_v29 (2026-12-12): with a sequence beside a direct controller among the sources swept apart,
    // a sequence's samples leave out the shapes a direct controller moves (they are in that controller's samples and in the
    // stored pose), so a contact with a direct controller's part where the file stores it is the labelled rest witness, not a
    // pose of the sequence, and the volume's inner bound no longer counts it. A sequence's own part stays in the other
    // sources' samples: what its stored pose means in game is not established (review RB5b5-2; chunk B5d-4).
    // swept_sampled_certified_v30 (2026-12-12): ContactVisible asks the containment step of its one owner (PoseHolds), as
    // Contact and the member predicate do, so a pose that is not a valid solid with the partner in its box is unclear there
    // too and is measured: it answered never for a partner inside two closed parts that overlap where the file stores
    // them, and now answers by the visible crossing at that pose (review RB5d-1; chunk B5e-4).
    // swept_sampled_certified_v31 (2026-12-12): a region whose first sample is closed all round yet not a valid solid (closed
    // parts that cut each other) is no longer read as a plain surface: its solidity cannot be told (Solidity, CutSentence),
    // so Contact, ContactVisible, ContactBoth and Volume answer cannot_tell where the partner's box meets the box of its
    // poses; they answered never (Volume: a measured [0, upper]) for a partner buried in the closed parts (review RB5d-5;
    // chunk B5f-1).
    // swept_sampled_certified_v32 (2026-12-12): in the containment step a pose that is not a valid solid is asked piece by
    // piece (ParityUnreadable): unclear only when a probe of the partner lies inside a piece that is a valid solid alone, or
    // in the box of a piece that is not one. v26 to v31 answered cannot_tell (ContactVisible: no visible crossing at the
    // samples) for every partner in such a pose's box; a partner outside every part answers never again (reviews RB5d-3 and
    // RB5d-4; chunk B5f-2).
    public const string PolicyVersion = "swept_sampled_certified_v32";

    // One first-sample template per Build, and one more per source whose samples hold its own part only (OwnParts: the
    // first sample of each such triangle list, MaxOwn at most). Array consumers must clone before mutation.
    internal sealed class SampleTopology
    {
        const int MaxOwn = 16;
        bool initialized;
        int[]? indices;
        string[]? tags;
        readonly List<(int[] Indices, string[]? Tags)> own = new();

        internal (TriangleSoup Soup, string[]? Tags) Share(TriangleSoup soup, string[]? sampleTags, bool ownPart = false)
        {
            if (!initialized)
            {
                indices = soup.Indices;
                tags = sampleTags;
                initialized = true;
                return (soup, sampleTags);
            }
            if (indices is not null && soup.Indices is { } current
                && !ReferenceEquals(current, indices) && current.AsSpan().SequenceEqual(indices))
                soup = soup with { Indices = indices };
            if (tags is not null && sampleTags is not null
                && !ReferenceEquals(sampleTags, tags) && sampleTags.AsSpan().SequenceEqual(tags))
                sampleTags = tags;
            if (!ownPart || soup.Indices is not { } mine || ReferenceEquals(mine, indices)) return (soup, sampleTags);
            // a source's own part: its samples share the arrays of the first one that held that triangle list
            foreach (var (i, t) in own)
                if (i.AsSpan().SequenceEqual(mine))
                    return (soup with { Indices = i },
                            t is not null && sampleTags is not null && sampleTags.AsSpan().SequenceEqual(t) ? t : sampleTags);
            if (own.Count < MaxOwn) own.Add((mine, sampleTags));
            return (soup, sampleTags);
        }
    }

    // ---------------- displacement bound ----------------
    internal sealed record ChainPiece(List<RigNodeRef> Nodes, List<Vector3> Points)
    {
        public double Radius { get; } = Points.Count == 0 ? 0 : Points.Max(p => (double)p.Length());
    }
    internal readonly record struct RigNodeRef(NiflySharp.Blocks.NiAVObject Node, string? Name);

    static List<RigNodeRef> ChainBelowRoot(MotionRig rig, NiflySharp.Blocks.NiAVObject n)
    {
        var c = rig.Chain(n);
        return c.Take(c.Count - 1).Select(x => new RigNodeRef(x, x.Name?.String)).ToList();
    }

    /// <summary>The chains whose motion moves the geometry, each with the points it carries (in the chain's leaf frame).</summary>
    internal static List<ChainPiece> Pieces(MotionRig rig, VolumeGeometry g)
    {
        var pieces = new List<ChainPiece>();
        if (g == VolumeGeometry.Collision)
        {
            rig.Collision ??= HavokCollision.Decode(rig.Nif, includeTriangles: true);
            float unit = HavokCollision.UnitScaleFor(rig.Collision.StreamVersion);
            foreach (var b in rig.Collision.Bodies.Where(b => b.Solid && b.Node is not null))
                pieces.Add(new ChainPiece(ChainBelowRoot(rig, b.Node!), b.Vertices.Select(v => v * unit).ToList()));
            return pieces;
        }
        foreach (var rs in rig.Shapes)
        {
            if (rs.Hidden || rs.Particle) continue;
            if (rs.Weights is not null)
            {
                // Visit each influence once instead of searching every vertex for each bone.
                // Preserve bone order and include each vertex once across both sources.
                var byBone = new List<Vector3>?[rs.Bones!.Count];
                var last = new int[byBone.Length];
                void Add(int v, List<(int Bone, float W)> weights)
                {
                    foreach (var (bi, _) in weights)
                    {
                        if ((uint)bi >= (uint)byBone.Length || last[bi] == v + 1) continue;
                        last[bi] = v + 1;
                        (byBone[bi] ??= new()).Add(rs.Skin![bi].Apply(rs.Vertices[v]));
                    }
                }
                for (int v = 0; v < rs.Vertices.Count; v++)
                {
                    Add(v, rs.Weights[v]);
                    if (rs.WeightsAlt is not null) Add(v, rs.WeightsAlt[v]);
                }
                for (int bi = 0; bi < byBone.Length; bi++)
                    if (byBone[bi] is { } pts) pieces.Add(new ChainPiece(ChainBelowRoot(rig, rs.Bones[bi]), pts));
            }
            else pieces.Add(new ChainPiece(ChainBelowRoot(rig, (NiflySharp.Blocks.NiAVObject)rs.Shape), rs.Vertices));
        }
        return pieces;
    }

    // The links below the first driven node are constant for every interval of
    // this clip. Apply them once, in precisely the same float order. Entirely
    // static pieces still contribute their final radius to the rounding bound.
    static List<ChainPiece> PrepareClip(MotionRig rig, MotionSource src, List<ChainPiece> pieces, bool collision)
    {
        var result = new List<ChainPiece>(pieces.Count);
        foreach (var piece in pieces)
        {
            int first = 0;
            List<Vector3>? local = null;
            foreach (var node in piece.Nodes)
            {
                if (node.Name != null && src.Nodes.Contains(node.Name)) break;
                local ??= new(piece.Points);
                var xf = rig.Stored(node.Node, collision);
                for (int i = 0; i < local.Count; i++) local[i] = xf.Apply(local[i]);
                ++first;
            }
            result.Add(local is null ? piece : new ChainPiece(piece.Nodes.GetRange(first, piece.Nodes.Count - first), local));
        }
        return result;
    }

    internal static double DeltaBound(MotionRig rig, MotionSource src, List<ChainPiece> pieces, float a, float b, bool collision,
                                      bool pathLength = false)
    {
        double worst = 0, mag = 0;
        // A single query owns its scratch. Never write through to the model's shared vertices.
        int capacity = 0;
        foreach (var piece in pieces) if (piece.Nodes.Count > 0) capacity = Math.Max(capacity, piece.Points.Count);
        var scratch = ArrayPool<Vector3>.Shared.Rent(capacity);
        try
        {
            foreach (var piece in pieces)
            {
                var pts = piece.Points;
                double r = piece.Radius, D = 0;
                bool first = true;
                foreach (var nr in piece.Nodes)
                {
                    var stored = rig.Stored(nr.Node, collision);
                    bool driven = nr.Name is not null && src.Nodes.Contains(nr.Name);
                    var local = driven ? src.Local(nr.Name!, stored, a) : stored;
                    double s = Math.Abs(local.S);
                    if (driven)
                    {
                        var (dT, th, dS) = pathLength
                            ? ((NifKeySource)src).Travel(nr.Name!, stored, a, b)
                            : src.Bound(nr.Name!, stored, a, b);
                        if (!float.IsFinite(dT) || !float.IsFinite(dS) || !float.IsFinite(th)) return double.PositiveInfinity;
                        double sMax = s + dS;
                        // For arc length the radius must hold throughout the interval. A child's
                        // entire path lies within its travel D of its starting position.
                        double radius = pathLength ? r + D : r;
                        D = sMax * D + dT + th * sMax * radius + dS * radius;
                    }
                    else D = s * D;
                    float maxSquared = 0;
                    for (int i = 0; i < pts.Count; ++i)
                    {
                        var v = local.Apply(first ? pts[i] : scratch[i]);
                        scratch[i] = v;
                        maxSquared = MathF.Max(maxSquared, v.LengthSquared());
                    }
                    first = false;
                    r = MathF.Sqrt(maxSquared);
                }
                worst = Math.Max(worst, D);
                mag = Math.Max(mag, r);
            }
            // Two endpoint tests each get the full ordinary rounding allowance.
            return pathLength ? worst + 2 * (1e-4 + 1e-6 * mag) : worst + 1e-4 + 1e-6 * mag;
        }
        finally { ArrayPool<Vector3>.Shared.Return(scratch); }
    }

    /// <summary>Build the swept region of a mesh over the given animations (all of the model's when null).</summary>
    public static SweptRegion Build(byte[] nif, MotionModel model, IEnumerable<string>? animationIds, VolumeGeometry geometry,
                                    MotionOptions? options = null, Func<string, byte[]?>? read = null,
                                    CancellationToken cancellationToken = default)
    {
        options ??= new MotionOptions();
        SweptRegion Refuse(string why) => new("refused", why, geometry, model.Animations, Array.Empty<SweptSample>(), 0, false, false);
        var samples = new List<SweptSample>();
        var topology = new SampleTopology();
        var why = Sample(nif, model, animationIds, geometry, options, read, cancellationToken, (id, t, soup, tg, d, own) =>
        {
            var canonical = topology.Share(soup, tg, own is not null);
            samples.Add(id == StoredId ? new SweptSample(id, t, canonical.Soup, canonical.Tags, d, MemberMotion.OriginRest, ControllerRestLabel)
                                       : new SweptSample(id, t, canonical.Soup, canonical.Tags, d) { Triangles = own });
        }, out var anims, out bool converged);
        if (why is not null) return Refuse(why);
        if (samples.Count == 0) return Refuse("no animation to sweep");
        var (solid, apart) = Solidity(NifMotion.RigOf(nif, model, read), anims, geometry, samples[0].Soup, cancellationToken);
        return new SweptRegion("built", null, geometry, anims, samples, samples.Max(s => s.Delta), converged, solid) { SolidUnknown = apart };
    }

    /// <summary>THE REGION'S SOLIDITY, its one reading (Build, MemberMotion.Region; MemberMotion.Decide asks it for the
    /// sentence): whether the region is read as a solid, and the sentence when that cannot be told. In order: parts swept
    /// apart whose solidity cannot be told (<see cref="SolidUnknown"/>) give its sentence; a mesh with a drawn shape that
    /// is not opaque is never read as a solid (<see cref="NeverSolid"/>, asked of the mesh, not of one sample's tags,
    /// since a sample that is one source's own part need not hold that shape); else the first sample decides. A valid
    /// solid: solid. A surface with a free border: not solid, a plain surface with no inside. CLOSED ALL ROUND YET NOT A
    /// VALID SOLID (review RB5d-5; chunk B5f-1): closed parts that cut each other, as a moving part that cuts a still one
    /// in its first pose. That used to read "not solid" like a plain surface, so containment was never asked and a
    /// partner buried in the closed parts answered never. It has an inside, and ray parity cannot read it: not solid,
    /// with <see cref="CutSentence"/>, and a consumer answers cannot_tell wherever the partner's box meets the box of
    /// the poses, as for the other sentences (<see cref="ApartAt"/>). NOT COVERED: a mesh with a free border somewhere
    /// is still a plain surface throughout, also where one of its pieces is closed.</summary>
    internal static (bool Solid, string? Unknown) Solidity(MotionRig rig, IEnumerable<MotionAnimation> swept, VolumeGeometry geometry, TriangleSoup first,
                                                           CancellationToken cancellationToken)
    {
        if (SolidUnknown(rig, swept, geometry, cancellationToken) is { } apart) return (false, apart);
        if (NeverSolid(rig, geometry)) return (false, null);
        var prep = MeshIntersection.PrepareVolumeSolid(first, 50_000_000, cancellationToken);
        return (prep.Solid is not null, prep.ClosedNotSolid ? CutSentence : null);
    }

    /// <summary>The sentence of <see cref="Solidity"/> for a first sample that is closed all round yet not a valid solid.</summary>
    public const string CutSentence = "This mesh has no open edge, yet its faces do not make a clean solid (parts of it cut through, touch or sit inside each other), "
                                    + "so SkyWright cannot tell whether another object lies inside it; check the object in game";

    /// <summary>The sentence of <see cref="SolidUnknown"/>.</summary>
    public const string ApartSentence = "This mesh's parts are moved by animations that do not keep step with each other, and a part one of them moves is not a "
                                      + "closed shape on its own, so SkyWright cannot tell whether the parts close into a solid as they move; check the object in game";

    /// <summary>WHAT SEPARATE SWEEPS CAN SAY ABOUT A CLOSED SOLID (Codex batch 5, C45; chunk B5-2). Direct controllers on
    /// different clocks whose motions do not overlap are separate sources, each swept with the other's part at its stored pose:
    /// no sample shows the parts where they are together. That is sound for where surfaces go (every position a part takes is
    /// in some sample). For a conclusion that needs a closed solid (the region's solidity, a partner held inside it, a volume)
    /// it is sound only when each separately swept part is closed on its own: a point inside the mesh is then inside one part,
    /// and that part is whole in its own sweep. A part that is open alone may close with another only in poses no sample
    /// holds, so nothing can be said: this returns <see cref="ApartSentence"/>, the region reads not solid with the sentence
    /// (<see cref="SweptRegion.SolidUnknown"/>), and a consumer answers cannot_tell wherever a never or a volume would rest on
    /// it (<see cref="Contact"/>, <see cref="ContactVisible"/>, <see cref="ContactBoth"/>, <see cref="Volume"/>,
    /// MemberMotion.Decide). Null when solidity can be told: no sources swept apart (<see cref="SweptApart"/>); each one's part
    /// (NifMotion.PoseWith's partOf, posed at the source's start) a closed solid or empty, and each one's first sample
    /// (<see cref="OwnParts"/>) a valid solid when two or more move something (else <see cref="MixedSentence"/>); or, in the
    /// render geometry, a shape that is not opaque, which is never read as a solid (Build's rule on the first sample's tags).</summary>
    internal static string? SolidUnknown(MotionRig rig, IEnumerable<MotionAnimation> swept, VolumeGeometry geometry, CancellationToken cancellationToken)
    {
        var apart = SweptApart(rig, swept, geometry);
        if (apart.Count == 0) return null;
        if (NeverSolid(rig, geometry)) return null;
        int moving = 0;
        foreach (var src in apart)
        {
            var part = NifMotion.PoseWith(rig, src, src.Animation.Id, src.Animation.Start, geometry, src);
            if (part.Status != "posed") continue;   // it moves nothing that is posed
            moving++;
            if (MeshIntersection.PrepareVolumeSolid(part.Soup!, 50_000_000, cancellationToken).Solid is null) return ApartSentence;
        }
        // EACH PART CLOSED, YET A SOURCE'S FIRST SAMPLE IS NOT A VALID SOLID (review RB5-3; chunk B5b-4, narrowed by B5b-5).
        // The region's solidity is read once, from the first sample (Build, MemberMotion.Region, MemberPredicates.Contact's
        // first pose), and that is one source's. Where one source's first sample is not a valid solid, the region would
        // read "not solid" by the order of its sources and containment would never be asked, though each part is a solid
        // where it really is. So when two or more of the sources move something and any one's first sample is not a valid
        // solid, solidity cannot be told either. The sample is the one the region holds (OwnParts): it has a sequence's part
        // where the file stores it (a sequence's part stored inside another spoils it), and of the direct controllers'
        // parts only its own, with the parts nothing moves (a part that cuts a still part spoils it; a direct controller's
        // part stored inside another no longer does). With a direct controller among the sources the first sample may be
        // that of a source that moves nothing (the still parts alone), so the rule is then asked even when only one source
        // moves something.
        var own = OwnParts(rig, apart, geometry);
        if (moving >= 2 || own.Count > 0)
        {
            foreach (var src in apart)
            {
                var first = NifMotion.PoseWith(rig, src, src.Animation.Id, src.Animation.Start, geometry, null, own);
                if (first.Status == "posed" && MeshIntersection.PrepareVolumeSolid(first.Soup!, 50_000_000, cancellationToken).Solid is null) return MixedSentence;
            }
        }
        return null;
    }

    /// <summary>Whether the geometry is never read as a solid: the render geometry of a mesh with a drawn shape that is not
    /// opaque. THE ONE OWNER of that rule (review RB5b5-3; chunk B5d-3): Build and MemberMotion.Region set Solid false by
    /// it, and MemberMotion.Decide gives it to the predicate (MemberPredicate's neverSolid). It is asked of the mesh, not
    /// of a sample's tags, because a sample that is one source's own part (<see cref="OwnParts"/>) need not hold the
    /// shape that is not opaque.</summary>
    internal static bool NeverSolid(MotionRig rig, VolumeGeometry geometry) =>
        geometry == VolumeGeometry.Render && rig.Shapes.Any(rs => !rs.Hidden && !rs.Particle && rs.Triangles.Count > 0 && rs.Tag != SurfaceMaterial.Opaque);

    /// <summary>THE SOURCES WHOSE SAMPLES HOLD THEIR OWN PART ONLY (reviews RB5-3 and RB5-4; chunk B5b-5): the sources swept
    /// apart (<paramref name="apart"/>, from <see cref="SweptApart"/>) when one of them is a direct controller; empty
    /// otherwise. A sample of one of them used to hold the whole mesh, the other
    /// controllers' parts where the file stores them: a pose the game need not show beside it, read as a pose of this
    /// animation (a definite witness, a certified volume, the region's solidity). Now it holds the triangles of the shapes
    /// this source moves and of the shapes none of them moves (NifMotion.PoseWith's own; every vertex is still posed, so
    /// boxes of vertices are unchanged). Nothing leaves the outer set: a shape another controller moves stands still under
    /// this one, exactly where the file stores it, and the stored pose is a sample of every region with a direct controller
    /// (<see cref="Sample"/>, MemberMotion's rest cells); at its own poses it is in its own controller's samples. That
    /// stored sample is possible, not established (<see cref="Conditional"/>), which is what the left-out pose is.
    /// A mesh never read as a solid (<see cref="NeverSolid"/>) is covered since chunk B5d-3: its solidity is read
    /// mesh-wide, no longer from a sample's tags, so a sample without another source's shape hides nothing.
    /// A SEQUENCE AMONG THE SOURCES (review RB5b5-2; chunk B5d-4): the list is every source swept apart whenever one of
    /// them is a direct controller, and what a sample leaves out is only a shape a DIRECT CONTROLLER moves
    /// (NifMotion.LeftOut). So a sequence's samples no longer hold a direct controller's part where the file stores it:
    /// the stored sample is there (one of the sources is a direct controller) and its label is true of that part. NOT
    /// COVERED, so it stays in every other source's samples as it was: a SEQUENCE's part. The stored sample's label
    /// speaks of direct controllers only, two sequences have no stored sample at all, and what a sequence's stored pose
    /// means in game is not established (pinned by proofprobe's case B5d-4b).</summary>
    internal static IReadOnlyList<MotionSource> OwnParts(MotionRig rig, IReadOnlyList<MotionSource> apart, VolumeGeometry geometry) =>
        apart.Any(s => s.Animation.Source == "nif-controller") ? apart : Array.Empty<MotionSource>();

    /// <summary>The second sentence of <see cref="SolidUnknown"/>: every part is closed, but a pose that mixes one source's
    /// keys with the others' stored parts is not a valid solid.</summary>
    public const string MixedSentence = "This mesh's parts are moved by animations that do not keep step with each other, and with one of them posed and the others' "
                                      + "parts where the file stores them the mesh is not a valid closed shape, so SkyWright cannot tell whether it is solid as it "
                                      + "moves; check the object in game";

    /// <summary>THE SOURCES SWEPT APART (review RB5-2; chunk B5b-3): the NIF's own sources among those swept, sequences and
    /// direct controllers alike, when there are two or more and they do not all move the same part (NifMotion.SamePart).
    /// Every source is sampled alone, with each node it does not drive at its stored transform (<see cref="Sample"/>), and
    /// nothing in the files says a sequence's part is back at the stored pose while another source plays, or that two
    /// sequences never play together. So where parts differ, one source's samples hold another's part at a pose the game
    /// need not show beside it, and no sample holds the parts where they are together. Sources that all move the same part
    /// are not listed: this guard is about a part another source leaves where the file stores it, and there is none. That
    /// does not make them alternatives. They are alternatives only where each of them alone poses the part at every moment
    /// (two sequences that drive the same nodes). A sequence beside a direct controller on overlapping nodes is not: both
    /// act at once, their joint pose is in no sample, and the reader refuses the mesh before any region is built
    /// (NifMotion.SequenceClash, rule 2; review RB5b-1, chunk B5c-2). So does it two sequences where a node only one of
    /// them drives overlaps a node the other drives (chunk B5c-3). A behaviour graph's sources are one graph's
    /// states, posed by MemberMotion's cells, and are not listed. Empty when nothing is swept apart.</summary>
    internal static IReadOnlyList<MotionSource> SweptApart(MotionRig rig, IEnumerable<MotionAnimation> swept, VolumeGeometry geometry)
    {
        var own = new List<MotionSource>();
        foreach (var a in swept)
            if (a.Source is "nif-controller" or "nif-sequence" && rig.Sources.TryGetValue(a.Id, out var src)) own.Add(src);
        return own.Count < 2 || own.All(s => NifMotion.SamePart(rig, own[0], s, geometry)) ? Array.Empty<MotionSource>() : own;
    }

    /// <summary>THE BOX OF ALL POSES (review RB5-9; chunk B5b-2): the one owner of "the partner's box meets the box of all the
    /// poses, each grown by its bound". Parts swept apart, wherever they are together, lie inside that box, so a partner
    /// outside it is outside any solid they close into. <see cref="ApartAt"/> asks it of a region's samples;
    /// MemberPredicates.Contact and MemberPredicates.Anchor of the poses MemberMotion.Decide has given so far.</summary>
    internal sealed class PosesBox
    {
        double lx = double.MaxValue, ly = double.MaxValue, lz = double.MaxValue, hx = double.MinValue, hy = double.MinValue, hz = double.MinValue;

        /// <summary>Take in a pose's box, grown by the pose's bound.</summary>
        public PosesBox Add(MeshIntersection.SweptBox pose, double delta)
        {
            lx = Math.Min(lx, pose.MinX - delta); ly = Math.Min(ly, pose.MinY - delta); lz = Math.Min(lz, pose.MinZ - delta);
            hx = Math.Max(hx, pose.MaxX + delta); hy = Math.Max(hy, pose.MaxY + delta); hz = Math.Max(hz, pose.MaxZ + delta);
            return this;
        }

        /// <summary>Whether the partner's box, grown by <paramref name="grow"/>, meets the box of the poses taken in.</summary>
        public bool Meets(MeshIntersection.SweptBox partner, double grow = 0) => Overlap(new MeshIntersection.SweptBox(lx, ly, lz, hx, hy, hz), partner, grow);
    }

    /// <summary>The sentence when the region's solidity cannot be told (<see cref="SolidUnknown"/>) and the partner's box meets
    /// the box of all the region's samples, each grown by its bound (<see cref="PosesBox"/>). Null otherwise.</summary>
    internal static string? ApartAt(SweptRegion moving, MeshIntersection.SweptBox partner, double grow = 0)
    {
        if (moving.SolidUnknown is null || moving.Samples.Count == 0) return null;
        var all = new PosesBox();
        foreach (var s in moving.Samples) all.Add(Box(s.Soup), s.Delta);
        return all.Meets(partner, grow) ? moving.SolidUnknown : null;
    }

    /// <summary>Each sample of <see cref="Build"/>, placed as <see cref="Place"/> places it, reduced to its bounds and its scaled
    /// delta as it is posed; no posed soup is kept, so memory does not grow with the sample count. Status <c>built</c> or
    /// <c>refused</c> with Build's reason.</summary>
    public static SweptBounds PlacedSampleBounds(byte[] nif, MotionModel model, IEnumerable<string>? animationIds, VolumeGeometry geometry,
                                                 Vec3 position, Vec3 rotation, float scale, MotionOptions? options = null,
                                                 Func<string, byte[]?>? read = null, CancellationToken cancellationToken = default)
    {
        options ??= new MotionOptions();
        var bounds = new List<(Aabb Bounds, double Delta)>();
        var why = Sample(nif, model, animationIds, geometry, options, read, cancellationToken, (_, _, soup, _, d, _) =>
            bounds.Add((SpatialOverlap.SoupBounds(SpatialOverlap.TransformSoup(soup, position, rotation, scale)), d * Math.Abs(scale))),
            out _, out _);
        if (why is not null) return new("refused", why, Array.Empty<(Aabb, double)>());
        if (bounds.Count == 0) return new("refused", "no animation to sweep", Array.Empty<(Aabb, double)>());
        return new("built", null, bounds);
    }

    /// <summary>The sampling loop of <see cref="Build"/>, <see cref="PlacedSampleBounds"/> and MemberMotion's clip-only regions: per animation, intervals refined by
    /// largest bound first until every bound meets the target or the budget is spent, then each sample posed and handed to
    /// <paramref name="sink"/> (animation id, time, posed soup, tags, delta, and the triangles it holds when it is a
    /// source's own part: <see cref="OwnParts"/>, MotionPoseSoup.Triangles). A source whose own part is no triangle at all
    /// gives no sample. Returns the refusal, or null.</summary>
    internal static string? Sample(byte[] nif, MotionModel model, IEnumerable<string>? animationIds, VolumeGeometry geometry, MotionOptions options,
                          Func<string, byte[]?>? read, CancellationToken cancellationToken,
                          Action<string, float, TriangleSoup, string[]?, double, HeldTriangles?> sink,
                          out List<MotionAnimation> anims, out bool converged)
    {
        anims = new List<MotionAnimation>();
        converged = true;
        if (model.Status == "refused") return model.Reason ?? "refused";
        var rig = NifMotion.RigOf(nif, model, read);
        var ids = animationIds?.ToList() ?? rig.Sources.Keys.ToList();
        bool collision = geometry == VolumeGeometry.Collision;
        var pieces = Pieces(rig, geometry);
        // the sources whose samples hold their own part only (an id that names no animation is refused in the loop below)
        var own = OwnParts(rig, SweptApart(rig, ids.Where(rig.Sources.ContainsKey).Select(id => rig.Sources[id].Animation), geometry), geometry);
        bool rest = false;   // a sampled source is a direct controller
        foreach (var id in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!rig.Sources.TryGetValue(id, out var src)) return $"no animation '{id}'";
            anims.Add(src.Animation);
            rest |= src.Animation.Source == "nif-controller";
            float t0 = src.Animation.Start, t1 = src.Animation.End;
            var times = src.KeyTimes().Where(t => t > t0 && t < t1).Append(t0).Append(t1).Distinct().OrderBy(t => t).ToList();
            var clipPieces = times.Count > 1 ? PrepareClip(rig, src, pieces, collision) : pieces;
            // Break ties by earliest start, as in a chronological scan. Keep terminal intervals
            // out of the heap and restore time order once, before emitting any poses.
            var intervals = new List<(float A, float B, double D)>();
            var pending = new PriorityQueue<(float A, float B, double D), (double, float)>();
            void Add(float a, float b)
            {
                cancellationToken.ThrowIfCancellationRequested();
                double d = DeltaBound(rig, src, clipPieces, a, b, collision);
                float m = (a + b) / 2;
                if (d > options.DeltaTarget && b - a > 1e-6f && m > a && m < b)
                    pending.Enqueue((a, b, d), (-d, a));
                else intervals.Add((a, b, d));
            }
            for (int i = 1; i < times.Count; ++i) Add(times[i - 1], times[i]);
            while (pending.Count > 0 && intervals.Count + pending.Count + 1 < options.SampleBudget)
            {
                var (a, b, _) = pending.Dequeue();
                float m = (a + b) / 2;
                Add(a, m);
                Add(m, b);
            }
            foreach (var item in pending.UnorderedItems) intervals.Add(item.Element);
            intervals.Sort((x, y) => x.A.CompareTo(y.A));
            if (intervals.Any(x => x.D > options.DeltaTarget)) converged = false;
            var sampleTimes = intervals.Select(x => (x.A, x.D)).Append((t1, 0.0)).ToList();
            if (intervals.Count == 0) sampleTimes = new() { (t0, 0.0) };
            foreach (var (t, d) in sampleTimes)
            {
                var p = NifMotion.PoseWith(rig, src, id, t, geometry, null, own);
                if (p.Status == "nothing") break;   // its own part is no triangle: the stored pose and the others' samples hold the mesh
                if (p.Status != "posed") return $"{id}@{t}: {p.Reason}";
                sink(id, t, p.Soup!, p.Tags, d, p.Triangles);
            }
        }
        // THE STORED POSE OF A DIRECT CONTROLLER (review RS8-1-3, chunk S8-4). An active direct controller is taken to pose its node
        // from the first frame, so its samples hold key-time poses only. That is not established in game (the one reading on
        // record saw such a controller move nothing), so the region also holds the pose the file stores: every node at its
        // stored transform, once for the region (every direct source leaves the other nodes stored, so it is one pose). It is an
        // isolated pose, delta 0: nothing joins it to the keyed track. It comes last, so a key-time pose that crosses is still the
        // witness. Sequences and graph-driven sources add none.
        if (rest)
        {
            var p = NifMotion.PoseWith(rig, null, StoredId, 0, geometry);
            if (p.Status != "posed") return $"{StoredId}: {p.Reason}";
            sink(StoredId, 0, p.Soup!, p.Tags, 0.0, null);
        }
        return null;
    }

    /// <summary>The sample id of the stored pose (NifMotion.Pose poses it by this id).</summary>
    public const string StoredId = "stored";

    /// <summary>The witness label of the stored pose a direct controller's region holds (chunk S8-4).</summary>
    public const string ControllerRestLabel = "rest: stored pose (whether a direct controller shows the file's stored pose before its first key is not established in game)";

    /// <summary>WHETHER A SAMPLE IS POSSIBLE, NOT ESTABLISHED (Codex batch 5, C42; chunk B5-3): the stored pose a direct
    /// controller's region holds, known by its label. Such a pose may occur, so it is on the OUTER side of every answer: it is in
    /// the sampled region and the reach box, it must be clear for any never (Contact, ContactVisible, ContactBoth, AnchorMotion,
    /// BoxContactMotion, MemberMotion.Decide), and it is in the volume's outer bound. It may not occur, so it is never on the
    /// INNER side: it is left out of the volume's inner bound (<see cref="Volume"/>), the region's solidity is read from the
    /// first key-time sample, and a contact it alone supports is the witness that carries this label (Contact, Decide,
    /// ContactVisible's labels), not a contact at a pose of the animation.</summary>
    internal static bool Conditional(SweptSample s) => s.Label == ControllerRestLabel;

    /// <summary>THE NOTE OF A WITNESS FOUND AT A SAMPLE (review RB5-5; chunk B5b-1): the check's own note and, where the sample
    /// is possible but not established (<see cref="Conditional"/>), the sample's label after it, so the contact is not read as
    /// a certain one. One owner for the checks whose result has a free-text reason and no label field
    /// (AnchorMotion.TestSwept, MeshSurfaceBox.BoxContactSwept, <see cref="ContactBoth"/>); Contact, ContactVisible and
    /// MemberMotion.Decide carry the label in their own label fields.</summary>
    internal static string? WitnessNote(SweptSample s, string? note) =>
        !Conditional(s) ? note : note is null ? s.Label : note + "; " + s.Label;

    /// <summary>The region placed by its reference's transform (the production placement, SpatialOverlap.TransformSoup);
    /// deltas scale with the reference scale.</summary>
    public static SweptRegion Place(SweptRegion region, Vec3 position, Vec3 rotation, float scale) =>
        region with
        {
            Samples = region.Samples.Select(s => s with { Soup = SpatialOverlap.TransformSoup(s.Soup, position, rotation, scale), Delta = s.Delta * Math.Abs(scale) }).ToList(),
            MaxDelta = region.MaxDelta * Math.Abs(scale),
        };

    static string Label(SweptRegion r, string id) =>
        r.Animations.FirstOrDefault(a => a.Id == id) is { } a ? $"{a.Id} {a.Cycle} {a.Trigger}" : id;

    internal static MeshIntersection.SweptBox Box(TriangleSoup s)
    {
        var lo = s.Vertices.Aggregate(new Vector3(float.MaxValue), Vector3.Min);
        var hi = s.Vertices.Aggregate(new Vector3(float.MinValue), Vector3.Max);
        return new(lo.X, lo.Y, lo.Z, hi.X, hi.Y, hi.Z);
    }
    internal static MeshIntersection.SweptBox Box(Aabb b) => new(b.Min.X, b.Min.Y, b.Min.Z, b.Max.X, b.Max.Y, b.Max.Z);
    static bool Overlap(MeshIntersection.SweptBox a, MeshIntersection.SweptBox b, double grow) =>
        a.MinX - grow <= b.MaxX && b.MinX <= a.MaxX + grow && a.MinY - grow <= b.MaxY && b.MinY <= a.MaxY + grow && a.MinZ - grow <= b.MaxZ && b.MinZ <= a.MaxZ + grow;

    /// <summary>A partner's drawn view (ShapeDrawing) and its solidity: the caller's flag, re-judged on the drawn view when
    /// undrawn triangles were left out.</summary>
    internal static (TriangleSoup Drawn, bool Solid) DrawnPartner(TriangleSoup partner, string[]? partnerTags, bool partnerIsSolid)
    {
        var (pd, _) = MeshSurface.Drawn(partner, partnerTags);
        if (ReferenceEquals(pd, partner) || !partnerIsSolid) return (pd, partnerIsSolid);
        return (pd, pd.TriangleCount > 0 && MeshVolume.Solid(pd).Status == "solid");
    }

    // CONTAINMENT PROBES (swept finding 3, chunk S3). Once no surface of a pose comes within the bound of the other member's, each
    // connected piece of it lies wholly inside or wholly outside the other's solid, so one vertex per piece decides; one vertex
    // for the whole soup read a buried piece listed after an outside one as outside. The pieces are the index-connected
    // components of the drawn view's triangles (union-find over the index array, no coarser than the geometric pieces), and only
    // a vertex a triangle uses is a probe. A pose is inside when any probe reads inside or ambiguous (PointInSolid != 0).

    // Split vertices (UV seams, hard edges) make many index components of one geometric piece: a 32 x 32 grid with its own three
    // vertices per triangle is 2,048 components, so 2,048 probes per sample (proofprobe S3-6). So the index components are then
    // merged where two of their used vertices have the same position, exactly (the three floats' bits; a hash of them finds the
    // pairs). Two pieces that share a point are one connected piece, so this is still no coarser than the geometric pieces, but
    // only at a pose where the shared points still coincide: the merges are found on the first sample seen and kept as vertex
    // pairs, and a sample where any pair no longer coincides falls back to the index components.

    /// <summary>Union-find passes made on this thread (<see cref="PiecesOf"/>); proofprobe S3-6b counts them per region.</summary>
    [ThreadStatic] internal static int ComponentRuns;

    /// <summary>A view's probes: one vertex per index component, one per piece after merging components that share a vertex
    /// position, and the vertex pairs those merges rest on (each a pair that coincided when the pieces were found).</summary>
    internal sealed record ProbeSet(int[] IndexProbes, int[] WeldedProbes, int[] WeldA, int[] WeldB)
    {
        /// <summary>The welded probes when every merging pair still coincides in these vertices, else the index probes.</summary>
        internal int[] For(Vector3[] vertices)
        {
            for (int k = 0; k < WeldA.Length; k++) if (vertices[WeldA[k]] != vertices[WeldB[k]]) return IndexProbes;
            return WeldedProbes;
        }
    }

    /// <summary>One union-find pass over the view's triangles (index components; only vertices a triangle uses), then the merge of
    /// components whose used vertices share a position in this view.</summary>
    internal static ProbeSet PiecesOf(TriangleSoup view)
    {
        ComponentRuns++;
        var idx = view.Indices; var v = view.Vertices;
        var parent = new int[v.Length];
        Array.Fill(parent, -1);   // -1: no triangle uses the vertex
        foreach (int i in idx) parent[i] = i;
        int Root(int i)
        {
            while (parent[i] != i) { parent[i] = parent[parent[i]]; i = parent[i]; }
            return i;
        }
        for (int t = 0; t + 2 < idx.Length; t += 3)
        {
            int a = Root(idx[t]);
            int b = Root(idx[t + 1]); if (b != a) parent[b] = a;
            int c = Root(idx[t + 2]); if (c != a) parent[c] = a;
        }
        int[] Roots()
        {
            var r = new List<int>();
            for (int i = 0; i < parent.Length; i++) if (parent[i] == i) r.Add(i);
            return r.ToArray();
        }
        var indexProbes = Roots();
        if (indexProbes.Length <= 1) return new(indexProbes, indexProbes, [], []);
        var first = new Dictionary<(int, int, int), int>();
        var weldA = new List<int>(); var weldB = new List<int>();
        for (int i = 0; i < v.Length; i++)
        {
            if (parent[i] < 0) continue;
            var key = (BitConverter.SingleToInt32Bits(v[i].X), BitConverter.SingleToInt32Bits(v[i].Y), BitConverter.SingleToInt32Bits(v[i].Z));
            if (!first.TryGetValue(key, out int j)) { first[key] = i; continue; }
            int ri = Root(i), rj = Root(j);
            if (ri == rj) continue;
            parent[ri] = rj; weldA.Add(i); weldB.Add(j);
        }
        return new(indexProbes, weldA.Count == 0 ? indexProbes : Roots(), weldA.ToArray(), weldB.ToArray());
    }

    /// <summary>The index-component probes of a view (one union-find pass).</summary>
    internal static int[] Components(TriangleSoup view) => PiecesOf(view).IndexProbes;

    /// <summary>The probes of a member's samples. The components depend only on the index array and the tags (the drawn view), so
    /// they are computed once per member and reused by every sample whose arrays are the same ones or hold the same values (the
    /// samples of a region share one index array; MemberMotion.Decide poses each sample afresh); each sample then checks the
    /// position merges against its own vertices.</summary>
    internal sealed class ComponentProbes
    {
        readonly List<(int[] Indices, string[]? Tags, ProbeSet Pieces)> known = new();

        /// <summary>The probe vertex numbers (into <paramref name="soup"/>'s vertices) of the drawn view of the soup.</summary>
        internal int[] Of(TriangleSoup soup, string[]? tags)
        {
            foreach (var k in known)
                if (Same(k.Indices, soup.Indices) && Same(k.Tags, tags)) return k.Pieces.For(soup.Vertices);
            var pieces = PiecesOf(MeshSurface.Drawn(soup, tags).Soup);
            known.Add((soup.Indices, tags, pieces));
            return pieces.For(soup.Vertices);
        }

        static bool Same(int[] a, int[] b) => ReferenceEquals(a, b) || a.AsSpan().SequenceEqual(b);
        static bool Same(string[]? a, string[]? b) => ReferenceEquals(a, b) || (a is not null && b is not null && a.AsSpan().SequenceEqual(b));
    }

    /// <summary>True when any probe of the vertices reads inside the solid or ambiguous.</summary>
    internal static bool MayContain(object solid, Vector3[] vertices, int[] probes)
    {
        foreach (int i in probes)
        {
            var p = vertices[i];
            if (MeshIntersection.PointInSolid(solid, p.X, p.Y, p.Z) != 0) return true;
        }
        return false;
    }

    /// <summary>WHETHER A POSE CANNOT BE READ BY RAY PARITY (review RB5b5-1; chunk B5d-1): the containment step's last
    /// question, asked when no probe of the partner read inside the pose's surface. <see cref="MayContain"/> counts the
    /// faces a ray crosses, which says "inside" only of a valid closed solid. Where two closed parts overlap (a part
    /// stored inside another; the stored pose of parts their controllers hold apart, the only sample that holds them
    /// together), a point inside both crosses an even number of faces and reads outside. So when a probe of the partner
    /// lies in the pose's box (a piece outside the box is outside any solid in it) and the drawn pose is not a valid
    /// solid, the pose is unclear, as <see cref="ContactBoth"/> already counts it. Asked of every pose, not of the stored
    /// one alone: MemberPredicates.Contact is not told which pose it is given, a key-time pose that is not a valid solid
    /// (a moving part that cuts a still one) reads wrongly in the same way, and the two callers must agree. It costs one
    /// solid build per pose that reaches the step with the partner in its box, and turns a never into "cannot tell"
    /// only.
    /// PIECE BY PIECE (reviews RB5d-3 and RB5d-4; chunk B5f-2). Such a pose used to be unclear whenever a probe lay in its
    /// box, which cost every true never of a partner in the box and outside every part (a moving part that cuts a still
    /// one, with the partner beside both). Parity is exact for each closed piece taken alone, and what a pose of closed
    /// parts fills is the union of what each part fills. So a pose that is not a valid solid is split into its connected
    /// pieces (triangles joined through a shared vertex position: MeshAnchor.Components, as the anchor reading splits
    /// them) and each is asked alone: a piece that is a valid solid holds the partner when a probe reads inside it or
    /// ambiguous; a piece that is not one (closed parts joined at a point or an edge, an inward shell, a piece left open)
    /// cannot be read, and is unclear when a probe lies in its own box. The pose is clear only when no piece holds a
    /// probe: every piece's inside lies in that piece's solid or box, so nothing is left that could hold the partner.
    /// A part inside another part's cavity changes nothing: the outer part alone already holds whatever lies in
    /// it.</summary>
    internal static bool ParityUnreadable(TriangleSoup drawn, MeshIntersection.SweptBox box, Vector3[] partner, int[] probes, CancellationToken cancellationToken = default)
    {
        static bool Reaches(MeshIntersection.SweptBox b, Vector3[] partner, int[] probes)
        {
            foreach (int i in probes)
            {
                var p = partner[i];
                if (p.X >= b.MinX && p.X <= b.MaxX && p.Y >= b.MinY && p.Y <= b.MaxY && p.Z >= b.MinZ && p.Z <= b.MaxZ) return true;
            }
            return false;
        }
        if (!Reaches(box, partner, probes) || MeshIntersection.PrepareVolumeSolid(drawn, 50_000_000, cancellationToken).Solid is not null) return false;
        foreach (var piece in MeshAnchor.Components(drawn))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Reaches(Box(piece), partner, probes)) continue;   // a piece's inside lies in its box
            if (MeshIntersection.PrepareVolumeSolid(piece, 50_000_000, cancellationToken).Solid is not { } solid || MayContain(solid, partner, probes)) return true;
        }
        return false;
    }

    /// <summary>THE CONTAINMENT STEP, its one owner (review RB5d-1; chunk B5e-4): whether a pose whose surface is nowhere
    /// within its bound of the partner's may still hold the partner, or be held by it. Each connected piece is then wholly
    /// inside or outside the other member, so one probe per piece is asked, both ways: the pose's pieces
    /// (<paramref name="soup"/>, <paramref name="tags"/>; its drawn view <paramref name="sd"/>, prepared as
    /// <paramref name="sMesh"/>, with the box <paramref name="sBox"/>) inside a solid partner (<paramref name="pd"/>,
    /// prepared as <paramref name="pMesh"/>), then the partner's pieces inside a solid moving member, and last whether that
    /// pose can be read by ray parity at all (<see cref="ParityUnreadable"/>). True makes the pose unclear, never a
    /// witness by itself. <see cref="Contact"/>, <see cref="ContactVisible"/> and MemberPredicates.Contact all ask here;
    /// ContactVisible had a copy without the last question and answered never inside two overlapping closed parts.</summary>
    internal static bool PoseHolds(object pMesh, TriangleSoup pd, bool partnerIsSolid, TriangleSoup soup, string[]? tags, TriangleSoup sd, object sMesh,
                                   MeshIntersection.SweptBox sBox, bool movingSolid, ComponentProbes probes, ref int[]? partnerProbes,
                                   CancellationToken cancellationToken = default)
    {
        bool contained = partnerIsSolid && sd.Vertices.Length > 0 && MayContain(pMesh, soup.Vertices, probes.Of(soup, tags));
        if (!contained && movingSolid && pd.Vertices.Length > 0)
        {
            partnerProbes ??= PiecesOf(pd).For(pd.Vertices);
            // a pose that is not a valid solid cannot be read by parity as a whole: it is asked piece by piece (ParityUnreadable)
            contained = MayContain(sMesh, pd.Vertices, partnerProbes) || ParityUnreadable(sd, sBox, pd.Vertices, partnerProbes, cancellationToken);
        }
        return contained;
    }

    /// <summary>Witness / never / cannot_tell of a placed region against a placed partner (solid or open surface).</summary>
    public static SweptDecision Contact(SweptRegion moving, TriangleSoup partner, string[]? partnerTags, bool partnerIsSolid,
                                        MotionOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (moving.Status != "built") return new("refused", moving.Reason, null, null, null, 0, false, null, null);
        if (partner is null || partner.TriangleCount == 0) return new("refused", "partner: empty_mesh", null, null, null, 0, false, null, null);
        // the geometry-only steps read the drawn view of both members (ShapeDrawing); the crossing measure keeps the whole soups
        var (pd, partnerIsSolidDrawn) = DrawnPartner(partner, partnerTags, partnerIsSolid);
        if (pd.TriangleCount == 0) return new("never", null, null, null, null, 0, moving.Converged, null, null);
        partnerIsSolid = partnerIsSolidDrawn;
        var pBox = Box(pd);
        var pMesh = MeshIntersection.PrepareSurfaceMesh(pd, out var why);
        if (pMesh is null) return new("refused", "partner: " + why, null, null, null, 0, false, null, null);
        // 1. never-test per sample; samples that are not clear are the witness candidates
        var unclear = new List<SweptSample>();
        var probes = new ComponentProbes();
        int[]? partnerProbes = null;
        foreach (var s in moving.Samples)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (sd, _) = MeshSurface.Drawn(s.Soup, s.Tags);
            if (sd.TriangleCount == 0) continue;
            var sBox = Box(sd);
            if (!Overlap(sBox, pBox, s.Delta)) continue;
            var sMesh = MeshIntersection.PrepareSurfaceMesh(sd, out _);
            if (sMesh is null || MeshIntersection.MeshesWithin(sMesh, pMesh, s.Delta)) { unclear.Add(s); continue; }
            // no surface within delta: each component is wholly inside or outside the other; containment both ways (PoseHolds)
            if (PoseHolds(pMesh, pd, partnerIsSolid, s.Soup, s.Tags, sd, sMesh, sBox, moving.Solid, probes, ref partnerProbes, cancellationToken)) unclear.Add(s);
        }
        if (unclear.Count == 0)
            return ApartAt(moving, pBox) is { } apart ? new("cannot_tell", apart, null, null, null, moving.MaxDelta, moving.Converged, null, null)
                                                      : new("never", null, null, null, null, 0, moving.Converged, null, null);
        // 2. witness search among the unclear samples, nearest first (overlapping boxes before grown-box overlaps)
        foreach (var s in unclear.OrderBy(s => Overlap(Box(MeshSurface.Drawn(s.Soup, s.Tags).Soup), pBox, 0) ? 0 : 1))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Overlap(Box(MeshSurface.Drawn(s.Soup, s.Tags).Soup), pBox, 0)) continue;
            if (moving.Solid && partnerIsSolid)
            {
                var v = MeshVolume.Measure(s.Soup, pd, moving.Geometry, cancellationToken: cancellationToken);
                if (v.Status == "measured" && v.Intersection is { Lower: > 0 } iv)
                    return new("witness", null, s.AnimationId, s.Time, s.Label ?? Label(moving, s.AnimationId), 0, moving.Converged, null, iv.Lower);
            }
            var c = MeshSurface.Measure(s.Soup, s.Tags, partner, partnerTags, moving.Geometry, cancellationToken: cancellationToken);
            if (c.Status == "measured")
            {
                double cross = c.CrossingLength?.Lower ?? 0;
                double buried = Math.Max(c.AInB?.Inside?.Lower ?? 0, c.BInA?.Inside?.Lower ?? 0);
                if (cross > c.RoundingBound || buried > 0)
                    return new("witness", null, s.AnimationId, s.Time, s.Label ?? Label(moving, s.AnimationId), 0, moving.Converged, cross, null, c.CrossingLengthByTags);
            }
        }
        return new("cannot_tell", "the partner lies within the swept region's outer bound and no sampled pose crosses it",
                   null, null, null, unclear.Max(s => s.Delta), moving.Converged, null, null);
    }

    /// <summary>The 1-DOF blend rule: null when every pose of a node lies on one family — translation along one line with a
    /// fixed rotation, or rotation about one fixed axis with a fixed translation — so a blend between any two of them stays
    /// inside the family; otherwise the reason a blend between them is not bounded.</summary>
    public static string? OneDofRefusal(IReadOnlyList<(Quaternion Rotation, Vector3 Translation)> nodePoses)
    {
        if (nodePoses.Count <= 1) return null;
        var q0 = Quaternion.Normalize(nodePoses[0].Rotation); var t0 = nodePoses[0].Translation;
        bool sameRot = nodePoses.All(p => HavokClip.AngleBetween(Quaternion.Normalize(p.Rotation), q0) < 1e-4f);
        bool sameT = nodePoses.All(p => Vector3.Distance(p.Translation, t0) < 1e-3f);
        if (sameRot && sameT) return null;
        if (sameRot)
        {
            var far = nodePoses.OrderByDescending(p => Vector3.Distance(p.Translation, t0)).First().Translation;
            var dir = Vector3.Normalize(far - t0);
            foreach (var p in nodePoses)
            {
                var d = p.Translation - t0;
                if ((d - Vector3.Dot(d, dir) * dir).Length() > 1e-3f) return "translations do not lie on one line";
            }
            return null;
        }
        if (sameT)
        {
            Vector3? axis = null;
            foreach (var p in nodePoses)
            {
                var rel = Quaternion.Normalize(p.Rotation) * Quaternion.Conjugate(q0);
                var v = new Vector3(rel.X, rel.Y, rel.Z);
                if (v.Length() < 1e-5f) continue;
                v = Vector3.Normalize(v);
                if (axis is null) { axis = v; continue; }
                if (Vector3.Cross(axis.Value, v).Length() > 1e-3f) return "rotations about more than one axis";
            }
            return null;
        }
        return "both rotation and translation change between poses";
    }

    /// <summary>The near-test index of a region's samples (Volume's), or null when the samples cannot be prepared.</summary>
    internal static MeshIntersection.SweptNear? NearIndex(SweptRegion region) =>
        MeshIntersection.PrepareSweptNear(region.Samples.Select(s => s.Soup).ToList(), out _);

    // ---------------- volume ----------------
    sealed class SampleMesh
    {
        public required SweptSample Sample;
        public object? Mesh;                       // surface mesh, kept when the region is solid
        public object? Solid;                      // prepared solid, when the region is solid
        public required MeshIntersection.SweptBox Box;
    }

    /// <summary>Certified [inner, outer] swept volume, and its intersection with a partner solid when given.</summary>
    public static SweptVolume Volume(SweptRegion moving, TriangleSoup? partnerSolid, VolumeOptions? options = null,
                                     CancellationToken cancellationToken = default, SweptVolumeRun? run = null)
    {
        int threads = run is { Threads: > 0 } ? run.Threads : Environment.ProcessorCount;
        if (run is not null) run.ThreadsUsed = threads;
        options ??= new VolumeOptions();
        if (moving.Status != "built") return new("refused", moving.Reason, null, null, false);
        var ms = new List<SampleMesh>();
        foreach (var s in moving.Samples)
        {
            var mesh = MeshIntersection.PrepareSurfaceMesh(s.Soup, out var why);
            if (mesh is null) return new("refused", "sample: " + why, null, null, false);
            object? solid = moving.Solid ? MeshIntersection.PrepareVolumeSolid(s.Soup, options.MaxTrianglePairs, cancellationToken).Solid : null;
            if (moving.Solid && solid is null) return new("refused", "a sampled pose is not a closed solid", null, null, false);
            ms.Add(new SampleMesh { Sample = s, Mesh = moving.Solid ? mesh : null, Solid = solid, Box = MeshIntersection.MeshBounds(mesh) });
        }
        object? partner = null; MeshIntersection.SweptBox? pBox = null;
        if (partnerSolid is not null)
        {
            var prep = MeshIntersection.PrepareVolumeSolid(partnerSolid, options.MaxTrianglePairs, cancellationToken);
            if (prep.Solid is null) return new("refused", "partner: " + prep.Reason, null, null, false);
            partner = prep.Solid; pBox = MeshIntersection.MeshBounds(partner);
        }
        // root: the outer region's box (grown samples), clipped to the partner's
        double lx = double.MaxValue, ly = double.MaxValue, lz = double.MaxValue, hx = double.MinValue, hy = double.MinValue, hz = double.MinValue;
        foreach (var m in ms)
        {
            double d = m.Sample.Delta;
            lx = Math.Min(lx, m.Box.MinX - d); ly = Math.Min(ly, m.Box.MinY - d); lz = Math.Min(lz, m.Box.MinZ - d);
            hx = Math.Max(hx, m.Box.MaxX + d); hy = Math.Max(hy, m.Box.MaxY + d); hz = Math.Max(hz, m.Box.MaxZ + d);
        }
        if (pBox is { } pb) { lx = Math.Max(lx, pb.MinX); ly = Math.Max(ly, pb.MinY); lz = Math.Max(lz, pb.MinZ); hx = Math.Min(hx, pb.MaxX); hy = Math.Min(hy, pb.MaxY); hz = Math.Min(hz, pb.MaxZ); }
        if (!(hx > lx && hy > ly && hz > lz))
            return new("measured", null, partner is null ? new VolumeInterval(0, 0) : null, partner is null ? null : new VolumeInterval(0, 0), true);
        // parts swept apart that may close into a solid no sample holds (SolidUnknown): no volume is certified. A partner whose
        // box lies outside every grown sample's was answered above: it shares nothing with them wherever they are.
        if (moving.SolidUnknown is { } apart) return new("cannot_tell", apart, null, null, false);
        double lower = 0, upper = 0, pending = 0;
        long cells = 0;
        var queue = new Queue<(MeshIntersection.SweptBox B, int Depth, long Hint)>();
        double target = options.AbsoluteTarget;
        // state of a cell: inner (inside some sample solid), outerOut (outside every grown sample), partner in/out
        // all samples' triangles in one near test, queried with the largest delta (a larger grow only enlarges the outer
        // region, so it stays sound); per-sample tests only where a sample's box contains the cell, nearest first. The near
        // index stores a triangle that is the same in every sample once (MeshIntersection.SweptNear): the combined mesh's
        // answer without its copies
        double maxDelta = ms.Max(m => m.Sample.Delta);
        var near = MeshIntersection.PrepareSweptNear(ms.Select(m => m.Sample.Soup).ToList(), out var cwhy);
        if (near is null) return new("refused", "swept samples: " + cwhy, null, null, false);
        static bool Contains(MeshIntersection.SweptBox o, MeshIntersection.SweptBox c) =>
            o.MinX <= c.MinX && c.MaxX <= o.MaxX && o.MinY <= c.MinY && c.MaxY <= o.MaxY && o.MinZ <= c.MinZ && c.MaxZ <= o.MaxZ;
        double minCell = Math.Max(1e-3, ms.Max(m => m.Sample.Delta));
        // E2: the near test stops at the first triangle that may meet, trying the parent cell's meeting triangle first
        // (MeshMeetsBoxFirst: MeshMeetsBox's answer, found sooner). Cells are classified in parallel (the eight children of
        // one parent at a time) and placed in their fixed order, so every count, sum and budget decision is the serial one.
        (bool InInner, bool OutOuter, bool InPartner, bool OutPartner, long Witness, long Tested, bool Possible) Classify(MeshIntersection.SweptBox c, long hint)
        {
            double cx = (c.MinX + c.MaxX) / 2, cy = (c.MinY + c.MaxY) / 2, cz = (c.MinZ + c.MaxZ) / 2;
            bool finest = Math.Max(c.MaxX - c.MinX, Math.Max(c.MaxY - c.MinY, c.MaxZ - c.MinZ)) <= minCell;
            long tested = 0;
            long witness = MeshIntersection.NearFirst(near, c, maxDelta, hint, ref tested);
            bool nearAny = witness >= 0;
            bool inInner = false, possible = false, outOuter = !nearAny;
            if (moving.Solid)
            {
                // candidates whose box contains the cell, nearest box centre first
                var cand = ms.Where(m => Contains(m.Box, c))
                             .OrderBy(m => Math.Abs((m.Box.MinX + m.Box.MaxX) / 2 - cx) + Math.Abs((m.Box.MinY + m.Box.MaxY) / 2 - cy) + Math.Abs((m.Box.MinZ + m.Box.MaxZ) / 2 - cz));
                int tried = 0;
                foreach (var m in cand)
                {
                    // a finest-level cell near a surface is not subdivided further, and only its inner (lower) membership is
                    // at stake: try the 6 nearest samples (fewer tries can only lower the lower bound). Elsewhere the search is
                    // exhaustive, because "out" and the subdivision depend on it.
                    if (nearAny && finest && ++tried > 6) break;
                    if (nearAny && MeshIntersection.MeshMeetsBox(m.Mesh!, c, 0)) continue;   // this sample's surface crosses the cell
                    int inside = MeshIntersection.PointInSolid(m.Solid!, cx, cy, cz);
                    if (inside == 1)
                    {
                        outOuter = false;
                        // THE STORED POSE CERTIFIES NO VOLUME (Codex batch 5, C42; chunk B5-3). It is possible, not established
                        // (Conditional): a cell inside it is in the outer bound and never, by it, in the inner one
                        if (Conditional(m.Sample)) { possible = true; continue; }
                        inInner = true; break;
                    }
                    if (inside == -1) outOuter = false;
                }
                // with no surface within delta, a cell inside no candidate sample is outside every sample: out stays true
            }
            bool inP = true, outP = false;
            if (partner is not null)
            {
                bool meets = MeshIntersection.MeshMeetsBox(partner, c, 0);
                int inside = meets ? -1 : MeshIntersection.PointInSolid(partner, cx, cy, cz);
                inP = inside == 1; outP = inside == 0;
            }
            // possible: with no surface near, the cell lies wholly inside the stored pose and wholly outside every established
            // sample (the search above is then exhaustive), so it is settled: outer, not inner
            return (inInner, outOuter, inP, outP, witness, tested, possible && !inInner && !nearAny);
        }
        static double Vol(MeshIntersection.SweptBox b) => (b.MaxX - b.MinX) * (b.MaxY - b.MinY) * (b.MaxZ - b.MinZ);
        long nearTests = 0, triangleTests = 0;
        void Place(MeshIntersection.SweptBox b, int depth, (bool InInner, bool OutOuter, bool InPartner, bool OutPartner, long Witness, long Tested, bool Possible) k)
        {
            cells++; nearTests++; triangleTests += k.Tested;
            var (inI, outO, inP, outP, w, _, possible) = k;
            if (outO || outP) return;
            if (inI && inP) { lower += Vol(b); upper += Vol(b); return; }
            if (possible && inP) { upper += Vol(b); return; }   // inside the stored pose only: counted in the outer bound alone
            pending += Vol(b);
            queue.Enqueue((b, depth, w));
        }
        var rootBox = new MeshIntersection.SweptBox(lx, ly, lz, hx, hy, hz);
        Place(rootBox, 0, Classify(rootBox, -1));
        var children = new MeshIntersection.SweptBox[8];
        var classes = new (bool, bool, bool, bool, long, long, bool)[8];
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = threads, CancellationToken = cancellationToken };
        bool budgetHit = false;
        // the outer bound is grown by the samples' deltas, so refining cells below that scale cannot narrow it: stop there
        // (minCell, defined with the classifier)
        while (queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double width = upper + pending - lower;
            target = Math.Max(options.AbsoluteTarget, options.RelativeTarget * Math.Max(lower, 1));
            if (width <= target) break;
            var (c, depth, hint) = queue.Dequeue();
            pending -= Vol(c);
            if (Math.Max(c.MaxX - c.MinX, Math.Max(c.MaxY - c.MinY, c.MaxZ - c.MinZ)) <= minCell) { upper += Vol(c); continue; }
            if (depth >= options.MaxDepth || cells + 8 > options.MaxCells) { upper += Vol(c); budgetHit = true; continue; }
            double mx = (c.MinX + c.MaxX) / 2, my = (c.MinY + c.MaxY) / 2, mz = (c.MinZ + c.MaxZ) / 2;
            for (int k = 0; k < 8; k++)
                children[k] = new((k & 1) == 0 ? c.MinX : mx, (k & 2) == 0 ? c.MinY : my, (k & 4) == 0 ? c.MinZ : mz,
                                  (k & 1) == 0 ? mx : c.MaxX, (k & 2) == 0 ? my : c.MaxY, (k & 4) == 0 ? mz : c.MaxZ);
            if (threads <= 1) for (int k = 0; k < 8; k++) classes[k] = Classify(children[k], hint);
            else Parallel.For(0, 8, parallel, k => classes[k] = Classify(children[k], hint));
            for (int k = 0; k < 8; k++) Place(children[k], depth + 1, classes[k]);
        }
        upper += pending;
        if (run is not null) { run.Cells = cells; run.NearTests = nearTests; run.TriangleTests = triangleTests; }
        bool conv = !budgetHit && moving.Converged;   // resolved to the swept delta's scale (the width then reflects the delta)
        var interval = new VolumeInterval(lower, upper);
        string? reason = conv ? null : budgetHit ? "bounded, not converged: cell or depth budget reached" : "bounded, not converged: sample budget reached";
        return partner is null ? new("measured", reason, interval, null, conv) : new("measured", reason, null, interval, conv);
    }
}
