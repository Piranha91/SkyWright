using System.Collections.Concurrent;
using System.Numerics;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;

namespace HarnessShared;

// THE CONTACT INDEX — the I/O half of the placement-contact pass (roadmap 4.5 / 4.6, the geometry half;
// charter milestone 8 over milestone 6's primitive).
//
// Everything here is bookkeeping and geometry plumbing over OverlapIndex's history: which references
// can be hosts (physical, furniture- or architecture-scale, and MOVED — or removed — by the last plugin
// to touch their placement), which can be dependents (physical, clutter- or furniture-scale, not a
// marker, not FX), the world boxes at each snap, the two spatial hashes (every dependent snap for the
// authoring arm; every physical winner for the winner arm), the world soups and host grids, and the
// facts for one (dependent, host) pair in both arms. The DECISION is DetectorModel.PlacementContact,
// owned by proofprobe; the contact test is SpatialOverlap.Contact, owned by crossprobe. Shared between
// contactprobe (the real order, meshes through the VFS) and proofprobe (a synthetic order written with
// Mutagen, OBND boxes turned into box soups), so the proof exercises the same extraction, the same arm
// construction and the same primitive the live run uses.
//
// The game boundary talked back on 2026-09-03 (the in-game arm on the lab's JK's–OCW pair) and four
// folds followed, each measured against that arm's verdicts:
//   R1  a reference EXISTS in an arm when its runtime enable state resolves enabled there — its own
//       initially-disabled flag when it has no XESP parent, the parent chain's state otherwise
//       (EnableState.Resolve, shared with viewprobe), resolved PER ARM: the winner's flags and parents,
//       or those of the arm without a mover. Hosts, dependents and the winner-arm population all read
//       it; a host can leave the world through a parent a later plugin disabled (the second Removed).
//   R2  a base is a marker — neither host, dependent, re-supporter nor Sunk target — by the record's
//       Is-Marker header flag, the engine's own rule; the editor-id and mesh-name heuristics are counted
//       against it (AuditMarkers) and no longer used.
//   R3  the volume cap gates what can be a MOVED host; anything with solid collision can re-support.
//   R4  the winner arm reports how wide the thing a penetration was measured against is, along the
//       contact normal, so the rule can refuse a depth no interior point could have.
//
// Standing rules applied: measured geometry first, OBND as a LABELLED fallback, no geometry = not judged,
// counted (rule 6); the geometry CHOICE (collision or render) labelled on every row; the floor measured
// before any count is read; nothing verified in game beyond the four folds' acceptance set.

/// <summary>One base record's geometry as the contact pass uses it. <paramref name="HostSoup"/> is the surface a thing
/// rests on or against — the solid collision bodies on the layers an actor (and a dropped item) meets; <paramref name="DepSoup"/>
/// is the dependent's own solid — every solid body but NONCOLLIDABLE; a dependent falls back to the render soup,
/// labelled. <paramref name="HostSrc"/> / <paramref name="DepSrc"/>: 'c' collision, 'r' render (the fallback), 'o' a
/// box built from OBND, '-' nothing. <paramref name="HostUsable"/>: this geometry may HOLD something — true only for a
/// closed, outward-wound solid (real collision; the proof's box soups). A render soup or an OBND box never hosts: in
/// the engine nothing rests on a mesh without collision, and the inside test needs a solid to be inside of (the
/// labelled set measured render and box hosts reading "sunk" 85–87 % of the time — the winding limit, in numbers).
/// <paramref name="SolidBodies"/> carries each solid body's layer and motion system for the movable split;
/// <paramref name="PhantomOnly"/> says the mesh has collision but none of it is solid (a trigger volume).</summary>
public sealed record RefGeometry(Aabb Box, TriangleSoup HostSoup, TriangleSoup DepSoup, char HostSrc, char DepSrc, bool HostUsable,
                                 IReadOnlyList<(string Layer, string MotionSystem)> SolidBodies, bool PhantomOnly,
                                 TriangleSoup? HostShell = null, TriangleSoup? DepShell = null)
{
    /// <summary>False means the decoded mesh had no eligible render surface. Null means unknown
    /// (including an unreadable mesh on record bounds). Independent of the collision roles.</summary>
    public bool? HasRenderSurface { get; init; }
    /// <summary>The soups are the record's bounds box because no mesh could be read. Such a box says roughly where the object is; a
    /// contact with it is no measurement, so it never shows that the object rests on, or holds, anything.</summary>
    public bool StandIn { get; init; }
    public bool HasGeometry => !Box.IsEmpty && (HostSrc != '-' || DepSrc != '-');
    public bool CanHost => HasGeometry && HostUsable && HostSoup.TriangleCount > 0;
    public bool CanDepend => HasGeometry && DepSoup.TriangleCount > 0;
    /// <summary>The largest per-triangle Havok radius on each role's core soup (model units; 0 when none recorded) — how far the grown
    /// surface can reach past the core, for the broad phase.</summary>
    public float HostRadiusMax { get; } = HostSoup.TriangleRadii is { Length: > 0 } hr ? hr.Max() : 0f;
    public float DepRadiusMax { get; } = DepSoup.TriangleRadii is { Length: > 0 } dr ? dr.Max() : 0f;
}

/// <summary>What every reader of a base's geometry except the soup builders reads: <see cref="RefGeometry"/> without its soups,
/// the same members by the same rules. Kept per base for the whole run; the soups are not (<see cref="ContactIndex"/>).</summary>
public sealed record GeomSummary(Aabb Box, char HostSrc, char DepSrc, bool HostUsable, int HostTriangles, int DepTriangles,
                                 float HostRadiusMax, float DepRadiusMax, IReadOnlyList<(string Layer, string MotionSystem)> SolidBodies, bool PhantomOnly)
{
    public bool HasGeometry => !Box.IsEmpty && (HostSrc != '-' || DepSrc != '-');
    public bool CanHost => HasGeometry && HostUsable && HostTriangles > 0;
    public bool CanDepend => HasGeometry && DepTriangles > 0;
    // Keep the decoded exclusion even after the soup cache has evicted the mesh.
    public bool NoEligibleSurface { get; init; }
    /// <summary><see cref="RefGeometry.StandIn"/>.</summary>
    public bool StandIn { get; init; }
    public static GeomSummary Of(RefGeometry g) => new(g.Box, g.HostSrc, g.DepSrc, g.HostUsable, g.HostSoup.TriangleCount, g.DepSoup.TriangleCount,
                                                       g.HostRadiusMax, g.DepRadiusMax, g.SolidBodies, g.PhantomOnly)
        { NoEligibleSurface = !g.HasGeometry && g.HasRenderSurface == false, StandIn = g.StandIn };
}

/// <summary>Why a host's placement changed under its last plugin: moved within its space, relocated to another, or
/// removed (disabled or deleted after having been placed — by its own record, or through an enable parent a later
/// plugin disabled).</summary>
/// <summary><see cref="Reshaped"/> (mesh-responsibility): placed where it was, but a mod folder's mesh changes its shape; the arm
/// without the folder is the host at its winning placement with the mesh that wins without the folder.</summary>
public enum HostChange { Moved, Relocated, Removed, Reshaped }

/// <summary>A host whose last placement step is a move or a removal. <paramref name="Previous"/> is the snap before the
/// mover's — the host's placement in the order without the mover (<paramref name="PrevIndex"/> its index in the
/// history); <paramref name="PrevBase"/> the base record it had then (an override that swapped the mesh at the same
/// time as moving is rebuilt with the right mesh). <paramref name="RemovedViaParent"/>: the host left the world through
/// its enable-parent chain, and the mover is the plugin whose step on that chain disabled it (R1).</summary>
public sealed record MovedHost(FormKey Key, Snap Previous, int PrevIndex, Snap Winner, HostChange Change, int Mover, FormKey PrevBase, FormKey WinBase,
                               bool RemovedViaParent = false);

/// <summary>Changed geometry can affect a remote dependent even when its old moved host is unchanged by the patch.
/// Unknown bounds or an unbounded asset counterfactual enlarge the affected space; they never certify separation.</summary>
public sealed record ContactDependencyDomain(IReadOnlySet<FormKey> Dependents, IReadOnlySet<FormKey> WholeSpaces, bool WholeOrder, int Queries)
{
    public const string Policy = "contact/geometry-dependency-closure/1";
}

/// <summary>One arm's contact: the primitive's result, what it was against, and the geometry sources on both sides.
/// <paramref name="AgainstExtent"/>: how wide the against-ref's surface is along the contact normal (its largest box
/// dimension when the normal cannot be read) — the bound a penetration has to respect (R4); NaN when unknown.
/// <paramref name="AgainstMaxDim"/>: the against-ref's largest world-box dimension, so a re-supporter over the old
/// volume cap can be counted (R3). <paramref name="RawDistance"/> / <paramref name="RawAgainst"/>: the least RAW surface
/// distance (winding- and facing-free) to anything in the population, and to what — reported so a row the facing rule
/// calls "touches nothing" can say how far the nearest surface really is (the symbols a unit behind a wall's collision
/// face, 2026-09-03); the verdict never reads it.</summary>
public sealed record ArmContact(SoupContact Contact, FormKey Against, char DepSrc, char HostSrc,
                                float AgainstExtent = float.NaN, float AgainstMaxDim = float.NaN,
                                float RawDistance = float.NaN, FormKey RawAgainst = default)
{
    /// <summary>The facing gap between the CORE surfaces, kept beside <see cref="SoupContact.FacingDistance"/> when that is read with
    /// the Havok radius (<see cref="ContactIndex.ReadRadius"/>), so a row can say what the radius changed; equal to it otherwise.</summary>
    public float CoreGap { get; init; } = float.NaN;
    /// <summary>The differential Sunk rule (opt-in, <see cref="ContactIndex.BestContact"/>): how deep the dependent already sat in
    /// <see cref="ArmContact.Against"/> as authored (0 when not measured), and whether this contact is that pre-existing overlap
    /// standing alone — nothing else within ε.</summary>
    public float PreexistingDepth { get; init; }
    public bool PreexistingOnly { get; init; }
    /// <summary>Separate, non-certified directional coverage evidence; never substituted for penetration.</summary>
    public DirectionalCoverageResult? Coverage { get; init; }
    public DirectionalCoverageResult? AuthoredCoverage { get; init; }
    public bool CoverageInputsExactlyUnchanged { get; init; }
    public IReadOnlyList<CoverageNeighbour>? CoverageNeighbours { get; init; }
    /// <summary>Diagnostic only (never read by the selection or the rule): every neighbour the dependent penetrated deeper than ε,
    /// with that depth and its measured authored depth — so a report can attribute a changed row to the differential rule.</summary>
    public IReadOnlyList<(FormKey Against, float Depth, float Authored)>? DeepNeighbours { get; init; }
}

/// <summary>One (dependent, moved host) pair, judged. <paramref name="DepAuthor"/> is the plugin that set the dependent's
/// placement in the arm without the mover; <paramref name="Seen"/> says that plugin is in the mover's master closure
/// (the arrangement was in the mover's editor); <paramref name="AuthorAfterMover"/> says it loads after the mover
/// (neither side could have seen the other). <paramref name="DepTouchedByMoverSide"/>: the mover's side carries an
/// override of the dependent's record without having re-placed it — awareness evidence the rule does not fold.</summary>
public sealed record CoverageNeighbour(FormKey Against, DirectionalCoverageResult Winner, DirectionalCoverageResult? Authored)
{ public CoverageInputComparison? InputComparison { get; init; } }

// Insert after CoverageNeighbour in ContactIndex.cs. Geometry-bearing frames remain local, not serialized.
public sealed record CoverageInputs(FormKey DependentBase, FormKey HostBase, char DependentSource, char HostSource,
    Snap DependentPose, Snap HostPose, EnableResolution DependentEnable, EnableResolution HostEnable,
    TriangleSoup? Dependent, TriangleGrid? Host, Vector3 Direction, float MaxGap, float FaceCos,
    int MaxTrianglePairs = 2_000_000, int MaxPieces = 4096, double Tolerance = 1e-5);

public sealed record AuthoredCoverageReading(DirectionalCoverageResult Result, CoverageInputs? Inputs = null,
    string? KnownAbsence = null);

public sealed record CoverageInputComparison(string Status, string? Reason, long ElementsCompared)
{
    public bool ExactlyEqual => Status == "identical";
    public static CoverageInputComparison Unknown(string reason) => new("unknown", reason, 0);
}

/// <summary>Exact equality of the complete modeled inputs consumed by the directional measure. Never an area,
/// gap, tolerance, source-hash or changed-history approximation. Equal geometry alone does not erase a work refusal.
/// Host comparison enumerates ordered consumed triangle vertices through the readonly grid accessor.</summary>
public static class CoverageInputComparisonReader
{
    // RED_GATE_METHOD_BEGIN
    public static CoverageInputComparison CompareExact(CoverageInputs? winner, CoverageInputs? authored,
        long maxElements = 2_000_000, CancellationToken cancellationToken = default)
    {
        CoverageInputComparison Different(string reason, long count = 0) => new("different", reason, count);
        CoverageInputComparison Unknown(string reason, long count = 0) => new("unknown", reason, count);
        if (cancellationToken.IsCancellationRequested) return Unknown("input_comparison_cancelled");
        if (winner is null || authored is null) return Unknown("input_frame_missing");
        if (winner.Dependent is null || authored.Dependent is null || winner.Host is null || authored.Host is null)
            return Unknown("input_geometry_missing");
        if (!winner.DependentEnable.Resolved || !winner.HostEnable.Resolved
            || !authored.DependentEnable.Resolved || !authored.HostEnable.Resolved)
            return Unknown("input_enable_unresolved");
        if (!winner.DependentEnable.Enabled || !winner.HostEnable.Enabled
            || !authored.DependentEnable.Enabled || !authored.HostEnable.Enabled)
            return Different("input_known_runtime_absence");
        if (!Finite(winner) || !Finite(authored)) return Unknown("input_parameters_nonfinite");
        if (maxElements < 0) return Unknown("input_comparison_invalid_budget");
        if (winner.DependentBase != authored.DependentBase || winner.HostBase != authored.HostBase)
            return Different("input_base_changed");
        if (winner.DependentSource != authored.DependentSource || winner.HostSource != authored.HostSource)
            return Different("input_role_source_changed");
        if (!Pose(winner.DependentPose, authored.DependentPose) || !Pose(winner.HostPose, authored.HostPose))
            return Different("input_pose_changed");
        if (winner.DependentEnable != authored.DependentEnable || winner.HostEnable != authored.HostEnable)
            return Different("input_enable_changed");
        if (!V(winner.Direction, authored.Direction) || !F(winner.MaxGap, authored.MaxGap)
            || !F(winner.FaceCos, authored.FaceCos) || !D(winner.Tolerance, authored.Tolerance)
            || winner.MaxTrianglePairs != authored.MaxTrianglePairs || winner.MaxPieces != authored.MaxPieces)
            return Different("input_measurement_parameters_changed");
        var a = winner.Dependent; var b = authored.Dependent;
        if (a.Indices.Length % 3 != 0 || b.Indices.Length % 3 != 0) return Unknown("input_indices_invalid");
        if (a.Vertices.Length != b.Vertices.Length || a.Indices.Length != b.Indices.Length
            || winner.Host.TriangleCount != authored.Host.TriangleCount)
            return Different("input_geometry_count_changed");
        long required = (long)a.Vertices.Length + a.Indices.Length + 3L * winner.Host.TriangleCount;
        if (required > maxElements) return Unknown("input_comparison_element_budget");
        long compared = 0;
        for (int i = 0; i < a.Vertices.Length; i++)
        {
            if (cancellationToken.IsCancellationRequested) return Unknown("input_comparison_cancelled", compared);
            if (!Finite(a.Vertices[i]) || !Finite(b.Vertices[i])) return Unknown("input_geometry_nonfinite", compared);
            compared++;
            if (!V(a.Vertices[i], b.Vertices[i])) return Different("input_dependent_vertices_changed", compared);
        }
        for (int i = 0; i < a.Indices.Length; i++)
        {
            if (cancellationToken.IsCancellationRequested) return Unknown("input_comparison_cancelled", compared);
            if ((uint)a.Indices[i] >= (uint)a.Vertices.Length || (uint)b.Indices[i] >= (uint)b.Vertices.Length)
                return Unknown("input_indices_invalid", compared);
            compared++;
            if (a.Indices[i] != b.Indices[i]) return Different("input_dependent_indices_changed", compared);
        }
        for (int i = 0; i < winner.Host.TriangleCount; i++)
        {
            if (cancellationToken.IsCancellationRequested) return Unknown("input_comparison_cancelled", compared);
            var x = winner.Host.GetTriangle(i); var y = authored.Host.GetTriangle(i);
            if (!Finite(x.A) || !Finite(x.B) || !Finite(x.C) || !Finite(y.A) || !Finite(y.B) || !Finite(y.C))
                return Unknown("input_geometry_nonfinite", compared);
            compared += 3;
            if (!V(x.A, y.A) || !V(x.B, y.B) || !V(x.C, y.C)) return Different("input_host_triangles_changed", compared);
        }
        return new("identical", null, compared);
    }
    // RED_GATE_METHOD_END

    static bool F(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);
    static bool D(double a, double b) => BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b);
    static bool V(Vector3 a, Vector3 b) => F(a.X,b.X) && F(a.Y,b.Y) && F(a.Z,b.Z);
    static bool V(Vec3 a, Vec3 b) => F(a.X,b.X) && F(a.Y,b.Y) && F(a.Z,b.Z);
    static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    static bool Finite(Vec3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    static bool Pose(Snap a, Snap b) => a.Cell == b.Cell && a.Worldspace == b.Worldspace && a.Disabled == b.Disabled
        && a.Deleted == b.Deleted && V(a.Pos,b.Pos) && V(a.Rot,b.Rot) && F(a.Scale,b.Scale);
    static bool Finite(CoverageInputs f) => Finite(f.Direction) && Finite(f.DependentPose.Pos) && Finite(f.DependentPose.Rot)
        && Finite(f.HostPose.Pos) && Finite(f.HostPose.Rot) && float.IsFinite(f.DependentPose.Scale)
        && float.IsFinite(f.HostPose.Scale) && float.IsFinite(f.MaxGap) && float.IsFinite(f.FaceCos) && double.IsFinite(f.Tolerance);
}


public sealed record ContactRow(MovedHost Host, FormKey Dependent, Snap DepAuthoring, Snap DepWinner, FormKey DepBase, int DepAuthor,
                                bool Seen, bool AuthorAfterMover, bool DepTouchedByMoverSide,
                                OverlapScale DepScale, OverlapScale HostScale, DependentMotion Motion,
                                ArmContact? Authoring, ArmContact? Winner,
                                DetectorModel.ContactFacts Facts, ContactRelation Relation, ContactVerdict Verdict, ContactBlocker Reason, string Why);

/// <summary>What the pairing set aside, counted per rule 6. The runtime-state counters are R1's: a host or dependent
/// that does not exist in the arm under test (disabled at runtime through its own flag or its parent chain), or whose
/// chain the order cannot follow; and the winner-arm population's exclusions on the same grounds.</summary>
public sealed class ContactSkips
{
    public long HostNoGeometry, HostNoCollision, HostVolume, HostTooSmall, DepNoGeometry, DepVolume, DepIntroducedByMover, DepAbsentInArm, DepOtherSpace, BoxesApart;
    public long HostNoEligibleSurface, DepNoEligibleSurface;
    public long HostRuntimeDisabled, HostEnableUnresolved, DepEnableUnresolved, WinnerRuntimeDisabled, WinnerEnableUnresolved;
    /// <summary>Moved hosts and last dependent snaps left out because their base has no body (ContactIndex.IsBodiless), by the
    /// base's type: no coverage key (as for lights), counted for the console so they leave NoGeometry visibly.</summary>
    public long HostBodilessLight, HostBodilessActivator, HostBodilessDoor, DepBodilessLight, DepBodilessActivator, DepBodilessDoor;

    static readonly System.Reflection.FieldInfo[] Counters = typeof(ContactSkips).GetFields().Where(f => f.FieldType == typeof(long)).ToArray();
    /// <summary>Add one thread's counters into these: each worker counts its own, merged in the sequential step.</summary>
    public void Add(ContactSkips other)
    {
        foreach (var f in Counters) f.SetValue(this, (long)f.GetValue(this)! + (long)f.GetValue(other)!);
    }

    /// <summary>Count one bodiless base of type <paramref name="type"/> left out as a host or as a dependent.</summary>
    public void Bodiless(string type, bool host)
    {
        if (host) { if (type == "Light") HostBodilessLight++; else if (type == "Activator") HostBodilessActivator++; else HostBodilessDoor++; }
        else { if (type == "Light") DepBodilessLight++; else if (type == "Activator") DepBodilessActivator++; else DepBodilessDoor++; }
    }
}

/// <summary>A tile hash of world boxes inside a space partition (interior cell | worldspace) — the OverlapIndex pair
/// sweep's grid, kept as an object so two arms can each hold one.</summary>
public sealed class BoxHash<T>
{
    readonly Dictionary<(FormKey Space, int X, int Y), List<(T Item, Aabb Box)>> _grid = new();
    readonly float _tile;
    public BoxHash(float tile = 256f) => _tile = tile;
    public int Count { get; private set; }

    /// <summary>Whether inserting/querying this envelope fits a caller's tile-work allowance and integer grid.
    /// A false answer requires a conservative fallback, never an empty geometric answer.</summary>
    public bool WithinWorkBudget(Aabb box, float reach, long maxTiles)
    {
        if (box.IsEmpty || !float.IsFinite(reach) || reach < 0 || _tile <= 0 || maxTiles <= 0) return false;
        double x0 = Math.Floor(((double)box.Min.X - reach) / _tile), x1 = Math.Floor(((double)box.Max.X + reach) / _tile);
        double y0 = Math.Floor(((double)box.Min.Y - reach) / _tile), y1 = Math.Floor(((double)box.Max.Y + reach) / _tile);
        return double.IsFinite(x0) && double.IsFinite(x1) && double.IsFinite(y0) && double.IsFinite(y1)
            && x0 >= int.MinValue && y0 >= int.MinValue && x1 < int.MaxValue && y1 < int.MaxValue
            && x1 >= x0 && y1 >= y0 && (x1 - x0 + 1) * (y1 - y0 + 1) <= maxTiles;
    }

    public void Add(FormKey space, Aabb box, T item)
    {
        if (box.IsEmpty) return;
        Count++;
        int x0 = (int)MathF.Floor(box.Min.X / _tile), x1 = (int)MathF.Floor(box.Max.X / _tile);
        int y0 = (int)MathF.Floor(box.Min.Y / _tile), y1 = (int)MathF.Floor(box.Max.Y / _tile);
        for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
            {
                if (!_grid.TryGetValue((space, x, y), out var l)) _grid[(space, x, y)] = l = new List<(T, Aabb)>();
                l.Add((item, box));
            }
    }

    /// <summary>Every item whose box is within <paramref name="reach"/> of <paramref name="box"/>, each once.</summary>
    public IEnumerable<(T Item, Aabb Box, float Distance)> Near(FormKey space, Aabb box, float reach)
    {
        if (box.IsEmpty) yield break;
        var seen = new HashSet<T>();
        int x0 = (int)MathF.Floor((box.Min.X - reach) / _tile), x1 = (int)MathF.Floor((box.Max.X + reach) / _tile);
        int y0 = (int)MathF.Floor((box.Min.Y - reach) / _tile), y1 = (int)MathF.Floor((box.Max.Y + reach) / _tile);
        for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
            {
                if (!_grid.TryGetValue((space, x, y), out var l)) continue;
                foreach (var (item, b) in l)
                {
                    if (!seen.Add(item)) continue;
                    float d = SpatialOverlap.BoxDistance(box, b);
                    if (d <= reach) yield return (item, b, d);
                }
            }
    }
}

/// <summary>Opt-in timers for <see cref="ContactIndex.BestContact"/>, <see cref="ContactIndex.PairContact"/> and
/// <see cref="ContactIndex.Judge"/> (stateprobe and contactprobe <c>--phase-timers</c>): <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>
/// ticks and counts per sub-phase. Null on the index (the default): no clock is read and nothing here is touched. Never read by a
/// decision. Each entry's buckets partition its calls' wall exactly (a running stamp, every segment assigned to one bucket); the
/// repeat accounting's own work is kept out of every bucket and counted in <see cref="AccountingTicks"/>. One timer belongs to one
/// thread: <see cref="ContactIndex"/> gives each other thread its own and <see cref="ContactIndex.MergeThreadTimers"/> folds them in,
/// so after a threaded run ticks sum across threads and exceed the wall clock.</summary>
public sealed class ContactTimer
{
    public static long Now() => System.Diagnostics.Stopwatch.GetTimestamp();
    public static double Seconds(long ticks) => ticks / (double)System.Diagnostics.Stopwatch.Frequency;

    /// <summary>One entry point's buckets. <see cref="Lap"/> charges the time since the last stamp to one bucket.</summary>
    public sealed class Entry
    {
        internal long Stamp;
        public long Calls, WallTicks;
        public long DepSoupTicks, BroadTicks, PlacementOfTicks, BaseOfTicks, HostGridTicks, MeasureCoreTicks, ShellPrepTicks, ShellMeasureTicks,
                    ExtentTicks, PreexistingTicks, CoverPlausibleTicks, CoverMeasureTicks, CoverAuthoredTicks, CoverCompareTicks, OtherTicks;
        public long Neighbours, SelfSkips, PlacementNulls, RadiusRejects, GridNulls, SoupNulls, Measured, MemoHits, ExtentCalls, PreexistingCalls,
                    CoverPlausibleCalls, CoverMeasureCalls, CoverAuthoredCalls, CoverCompareCalls;
        internal void Lap(ref long bucket) { long now = Now(); bucket += now - Stamp; Stamp = now; }
        static readonly System.Reflection.FieldInfo[] Longs = typeof(Entry).GetFields().Where(f => f.FieldType == typeof(long)).ToArray();
        internal void Add(Entry o) { foreach (var f in Longs) f.SetValue(this, (long)f.GetValue(this)! + (long)f.GetValue(o)!); }
        public IEnumerable<(string Name, long Ticks)> Buckets() => new[]
        {
            ("dep-soup", DepSoupTicks), ("broad", BroadTicks), ("placementOf", PlacementOfTicks), ("baseOf", BaseOfTicks), ("host-grid", HostGridTicks),
            ("measure.core", MeasureCoreTicks), ("measure.shell-prep", ShellPrepTicks), ("measure.shell", ShellMeasureTicks), ("extent", ExtentTicks),
            ("preexisting", PreexistingTicks), ("coverage.plausible", CoverPlausibleTicks), ("coverage.measure", CoverMeasureTicks),
            ("coverage.authored", CoverAuthoredTicks), ("coverage.compare", CoverCompareTicks), ("other", OtherTicks),
        };
        /// <summary>Σ buckets: the calls' wall with the repeat accounting taken out.</summary>
        public long CallTicks => Buckets().Sum(b => b.Ticks);
        public IEnumerable<(string Name, long Count)> Counts() => new[]
        {
            ("calls", Calls), ("neighbours", Neighbours), ("self-skips", SelfSkips), ("placementOf-null", PlacementNulls), ("radius-rejects", RadiusRejects),
            ("grid-null", GridNulls), ("soup-null", SoupNulls), ("measured", Measured), ("memo-hits", MemoHits), ("extent", ExtentCalls), ("preexisting", PreexistingCalls),
            ("coverage.plausible", CoverPlausibleCalls), ("coverage.measure", CoverMeasureCalls), ("coverage.authored", CoverAuthoredCalls),
            ("coverage.compare", CoverCompareCalls),
        };
    }

    /// <summary>One per-placement cache: hits, misses, and a miss's time split into fetching the base's geometry (<c>GeomOf</c>: a
    /// memo read or a decode), placing it (<c>TransformSoup</c>), building the grid, and the rest (cache insert and eviction). A
    /// rebuild is a miss on a key this cache built before (it was evicted).</summary>
    public sealed class CacheTiming
    {
        public long Hits, Misses, MissTicks, GeomTicks, TransformTicks, BuildTicks, Rebuilds, RebuildTicks, NullValues, Coarsened, Overflowed;
        readonly HashSet<(FormKey, int, FormKey)> _built = new();
        internal void Miss((FormKey, int, FormKey) key, long m0, long m1, long m2, long m3, object? value)
        {
            long now = Now();
            Misses++; MissTicks += now - m0;
            if (m3 > m0) { GeomTicks += m1 - m0; TransformTicks += m2 - m1; BuildTicks += m3 - m2; }
            else if (m2 > m0) { GeomTicks += m1 - m0; TransformTicks += m2 - m1; }
            if (value is null) NullValues++;
            if (value is TriangleGrid g) { if (g.Sizing is { GroupingPower: > 0 }) Coarsened++; if (g.OverflowTriangleCount > 0) Overflowed++; }
            if (!_built.Add(key)) { Rebuilds++; RebuildTicks += now - m0; }
        }
        internal void Add(CacheTiming o)
        {
            Hits += o.Hits; Misses += o.Misses; MissTicks += o.MissTicks; GeomTicks += o.GeomTicks; TransformTicks += o.TransformTicks; BuildTicks += o.BuildTicks;
            Rebuilds += o.Rebuilds; RebuildTicks += o.RebuildTicks; NullValues += o.NullValues; Coarsened += o.Coarsened; Overflowed += o.Overflowed;
            foreach (var k in o._built) if (!_built.Add(k)) Rebuilds++;
        }
    }

    public Entry Best { get; } = new();
    public Entry BestInJudge { get; } = new();
    public Entry Pair { get; } = new();
    public Entry PairInJudge { get; } = new();
    public CacheTiming DepSoups { get; } = new();
    public CacheTiming HostGrids { get; } = new();
    public CacheTiming ShellDeps { get; } = new();
    public CacheTiming ShellGrids { get; } = new();
    public CacheTiming ArmGrids { get; } = new();
    /// <summary>The core step timers, one per call site of <see cref="SpatialOverlap.Contact(TriangleSoup, TriangleGrid, float, float, CancellationToken, ContactStepTimer)"/>.</summary>
    public ContactStepTimer CoreMeasure { get; } = new();
    public ContactStepTimer CoreShell { get; } = new();
    public ContactStepTimer CorePreexisting { get; } = new();
    /// <summary>Judge: calls, and wall with the repeat accounting taken out.</summary>
    public long JudgeCalls, JudgeTicks;
    /// <summary>The grid bucket targets grids were built with (bytes; more than one when the budget was lowered mid-run).</summary>
    public SortedSet<long> BucketTargets { get; } = new();

    // ---- repeat accounting: the ceiling of a per-index Measure memo (its own cost is AccountingTicks, outside every bucket) ----
    public long AccountingTicks, MeasureDistinct, MeasureRepeats, MeasureRepeatTicks;
    readonly HashSet<(FormKey, int, FormKey, Snap, FormKey, int, FormKey, Snap)> _measureKeys = new();
    readonly List<(long Ticks, FormKey Dep, FormKey DepBase, FormKey Host, FormKey HostBase, int DepTris, int HostTris)> _slowest = new();
    public IReadOnlyList<(long Ticks, FormKey Dep, FormKey DepBase, FormKey Host, FormKey HostBase, int DepTris, int HostTris)> Slowest => _slowest;

    internal void Account(Entry e, long measureTicks, FormKey depKey, int depSnap, FormKey depBase, Snap depS, FormKey hostKey, int hostSnap, FormKey hostBase, Snap hostS,
                          int depTris, int hostTris)
    {
        if (_measureKeys.Add((depKey, depSnap, depBase, depS, hostKey, hostSnap, hostBase, hostS))) MeasureDistinct++;
        else { MeasureRepeats++; MeasureRepeatTicks += measureTicks; }
        if (_slowest.Count < 20 || measureTicks > _slowest[^1].Ticks)
        {
            _slowest.Add((measureTicks, depKey, depBase, hostKey, hostBase, depTris, hostTris));
            _slowest.Sort((a, b) => b.Ticks.CompareTo(a.Ticks));
            if (_slowest.Count > 20) _slowest.RemoveAt(20);
        }
        long now = Now(); AccountingTicks += now - e.Stamp; e.Stamp = now;
    }

    /// <summary>Add another thread's timer into this one: sums, the distinct sets united, the slowest list kept to twenty.</summary>
    public void Merge(ContactTimer o)
    {
        Best.Add(o.Best); BestInJudge.Add(o.BestInJudge); Pair.Add(o.Pair); PairInJudge.Add(o.PairInJudge);
        DepSoups.Add(o.DepSoups); HostGrids.Add(o.HostGrids); ShellDeps.Add(o.ShellDeps); ShellGrids.Add(o.ShellGrids); ArmGrids.Add(o.ArmGrids);
        CoreMeasure.Add(o.CoreMeasure); CoreShell.Add(o.CoreShell); CorePreexisting.Add(o.CorePreexisting);
        JudgeCalls += o.JudgeCalls; JudgeTicks += o.JudgeTicks; AccountingTicks += o.AccountingTicks;
        BucketTargets.UnionWith(o.BucketTargets);
        MeasureDistinct += o.MeasureDistinct; MeasureRepeats += o.MeasureRepeats; MeasureRepeatTicks += o.MeasureRepeatTicks;
        foreach (var k in o._measureKeys) if (!_measureKeys.Add(k)) { MeasureDistinct--; MeasureRepeats++; }
        _slowest.AddRange(o._slowest);
        _slowest.Sort((a, b) => b.Ticks.CompareTo(a.Ticks));
        if (_slowest.Count > 20) _slowest.RemoveRange(20, _slowest.Count - 20);
    }

    /// <summary>The printed block (one line per bucket with seconds and its share of the entry's calls).</summary>
    public IEnumerable<string> Lines()
    {
        foreach (var (name, e) in Entries())
        {
            if (e.Calls == 0) continue;
            long call = e.CallTicks;
            yield return $"   {name}: {e.Calls:N0} calls, {Seconds(call):0.0}s (wall {Seconds(e.WallTicks):0.0}s with the accounting)";
            foreach (var (b, t) in e.Buckets())
                yield return $"      {b,-20} {Seconds(t),9:0.0}s {(call > 0 ? 100.0 * t / call : 0),6:0.0}%";
            yield return "      counts: " + string.Join(", ", e.Counts().Where(c => c.Count != 0).Select(c => $"{c.Name} {c.Count:N0}"));
        }
        if (JudgeCalls > 0) yield return $"   judge: {JudgeCalls:N0} calls, {Seconds(JudgeTicks):0.0}s";
        foreach (var (name, c) in Caches())
            yield return $"   cache {name}: {c.Hits:N0} hit / {c.Misses:N0} miss ({Seconds(c.MissTicks):0.0}s: geometry {Seconds(c.GeomTicks):0.0}s, transform {Seconds(c.TransformTicks):0.0}s, "
                       + $"build {Seconds(c.BuildTicks):0.0}s); rebuilt after eviction {c.Rebuilds:N0} ({Seconds(c.RebuildTicks):0.0}s); null {c.NullValues:N0}; coarsened {c.Coarsened:N0}; overflow {c.Overflowed:N0}";
        foreach (var (name, t) in Cores())
            yield return $"   core {name}: {t.Calls:N0} calls ({t.EmptyCalls:N0} empty), {ContactStepTimer.Seconds(t.CallTicks):0.0}s: nearest {ContactStepTimer.Seconds(t.NearestTicks):0.0}s "
                       + $"({t.NearestQueries:N0}), band {ContactStepTimer.Seconds(t.BandTicks):0.0}s ({t.BandQueries:N0}, {t.BandCandidates:N0} candidates), "
                       + $"candidates {ContactStepTimer.Seconds(t.CandidateTicks):0.0}s, penetration {ContactStepTimer.Seconds(t.PenetrationTicks):0.0}s ({t.PenetrationQueries:N0}), "
                       + $"enclosed {ContactStepTimer.Seconds(t.EnclosedTicks):0.0}s ({t.EnclosedQueries:N0}); triangles dep {t.DependentTriangles:N0} host {t.HostTriangles:N0}";
        yield return $"   repeats: Measure {MeasureDistinct:N0} distinct, {MeasureRepeats:N0} repeated ({Seconds(MeasureRepeatTicks):0.0}s); accounting {Seconds(AccountingTicks):0.0}s (outside every bucket); "
                   + $"grid bucket targets {string.Join(", ", BucketTargets)}";
    }

    public IEnumerable<(string Name, Entry E)> Entries() => new[] { ("best", Best), ("best-in-judge", BestInJudge), ("pair", Pair), ("pair-in-judge", PairInJudge) };
    public IEnumerable<(string Name, CacheTiming C)> Caches() => new[] { ("depSoups", DepSoups), ("hostGrids", HostGrids), ("shellDeps", ShellDeps), ("shellGrids", ShellGrids), ("armGrids", ArmGrids) };
    public IEnumerable<(string Name, ContactStepTimer T)> Cores() => new[] { ("measure", CoreMeasure), ("shell", CoreShell), ("preexisting", CorePreexisting) };

    /// <summary>Run features (name, value, unit) for RunLog's Final features: per entry its calls, seconds and bucket seconds; per
    /// cache misses, rebuilds and miss seconds; core seconds per site; the repeat ceiling and the accounting.</summary>
    public IEnumerable<(string Name, double Value, string Unit)> Features()
    {
        foreach (var (n, e) in Entries())
        {
            if (e.Calls == 0) continue;
            yield return ($"contact.{n}.calls", e.Calls, "calls");
            yield return ($"contact.{n}.seconds", Seconds(e.CallTicks), "seconds");
            foreach (var (b, t) in e.Buckets()) yield return ($"contact.{n}.{b}.seconds", Seconds(t), "seconds");
        }
        yield return ("contact.judge.seconds", Seconds(JudgeTicks), "seconds");
        foreach (var (n, c) in Caches())
        {
            yield return ($"contact.cache.{n}.misses", c.Misses, "count");
            yield return ($"contact.cache.{n}.rebuilds", c.Rebuilds, "count");
            yield return ($"contact.cache.{n}.miss-seconds", Seconds(c.MissTicks), "seconds");
        }
        foreach (var (n, t) in Cores()) yield return ($"contact.core.{n}.seconds", ContactStepTimer.Seconds(t.CallTicks), "seconds");
        yield return ("contact.repeats.measure", MeasureRepeats, "calls");
        yield return ("contact.repeats.measure-seconds", Seconds(MeasureRepeatTicks), "seconds");
        yield return ("contact.accounting-seconds", Seconds(AccountingTicks), "seconds");
    }

    /// <summary>The table as JSON (seconds and counts), for the gate files.</summary>
    public string ToJson(IReadOnlyDictionary<string, object>? extra = null)
    {
        static Dictionary<string, object> Core(ContactStepTimer t) => new()
        {
            ["calls"] = t.Calls, ["empty"] = t.EmptyCalls, ["seconds"] = ContactStepTimer.Seconds(t.CallTicks), ["nearest.seconds"] = ContactStepTimer.Seconds(t.NearestTicks),
            ["nearest.queries"] = t.NearestQueries, ["band.seconds"] = ContactStepTimer.Seconds(t.BandTicks), ["band.queries"] = t.BandQueries,
            ["band.candidates"] = t.BandCandidates, ["candidates.seconds"] = ContactStepTimer.Seconds(t.CandidateTicks),
            ["penetration.seconds"] = ContactStepTimer.Seconds(t.PenetrationTicks), ["penetration.queries"] = t.PenetrationQueries,
            ["enclosed.seconds"] = ContactStepTimer.Seconds(t.EnclosedTicks), ["enclosed.queries"] = t.EnclosedQueries,
            ["dependentTriangles"] = t.DependentTriangles, ["hostTriangles"] = t.HostTriangles,
        };
        var doc = new Dictionary<string, object>
        {
            ["entries"] = Entries().ToDictionary(x => x.Name, x => (object)new Dictionary<string, object>
            {
                ["calls"] = x.E.Calls, ["seconds"] = Seconds(x.E.CallTicks), ["wallSeconds"] = Seconds(x.E.WallTicks),
                ["buckets"] = x.E.Buckets().ToDictionary(b => b.Name, b => Seconds(b.Ticks)),
                ["counts"] = x.E.Counts().ToDictionary(c => c.Name, c => c.Count),
            }),
            ["judge"] = new Dictionary<string, object> { ["calls"] = JudgeCalls, ["seconds"] = Seconds(JudgeTicks) },
            ["caches"] = Caches().ToDictionary(x => x.Name, x => (object)new Dictionary<string, object>
            {
                ["hits"] = x.C.Hits, ["misses"] = x.C.Misses, ["missSeconds"] = Seconds(x.C.MissTicks), ["geometrySeconds"] = Seconds(x.C.GeomTicks),
                ["transformSeconds"] = Seconds(x.C.TransformTicks), ["buildSeconds"] = Seconds(x.C.BuildTicks), ["rebuilds"] = x.C.Rebuilds,
                ["rebuildSeconds"] = Seconds(x.C.RebuildTicks), ["nullValues"] = x.C.NullValues, ["coarsened"] = x.C.Coarsened, ["overflowed"] = x.C.Overflowed,
            }),
            ["core"] = Cores().ToDictionary(x => x.Name, x => (object)Core(x.T)),
            ["repeats"] = new Dictionary<string, object>
            {
                ["measureDistinct"] = MeasureDistinct, ["measureRepeats"] = MeasureRepeats, ["measureRepeatSeconds"] = Seconds(MeasureRepeatTicks),
                ["accountingSeconds"] = Seconds(AccountingTicks),
            },
            ["gridBucketTargets"] = BucketTargets.ToList(),
            ["slowestMeasure"] = _slowest.Select(x => new Dictionary<string, object>
            {
                ["seconds"] = Seconds(x.Ticks), ["dependent"] = x.Dep.ToString(), ["dependentBase"] = x.DepBase.ToString(), ["host"] = x.Host.ToString(),
                ["hostBase"] = x.HostBase.ToString(), ["dependentTriangles"] = x.DepTris, ["hostTriangles"] = x.HostTris,
            }).ToList(),
        };
        if (extra is not null) foreach (var (k, v) in extra) doc[k] = v;
        return System.Text.Json.JsonSerializer.Serialize(doc, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }
}

/// <summary>Build the index and the hashes on one thread; after that every query (<see cref="Judge"/>, <see cref="BestContact"/>,
/// <see cref="PairContact"/>, the enable and geometry reads) is safe from many threads, given a thread-safe <c>geomOf</c> and concurrent-safe
/// <see cref="TriangleGrid"/> queries. Each key of a memo is computed once; an evicted entry rebuilt later is the same value. A driver wanting
/// the same rows as one thread gives each host its own <see cref="ContactSkips"/>, passes <see cref="HostReachFloors"/> to <see cref="Judge"/>
/// and merges in host order. Setting <see cref="State"/>, <see cref="Trace"/> or <see cref="Timer"/>, and the budget refresh, stay single-threaded.</summary>
public sealed class ContactIndex
{
    public OverlapIndex Index { get; } = new(trackShape: true);
    /// <summary>Opt-in per-object trace (src/housecarl-core/ProbeTrace.cs). Null by default; attaching it never changes a verdict.
    /// Called at every exit of <see cref="MovedHosts"/>, <see cref="DependentSnaps"/>, <see cref="PhysicalWinners"/>,
    /// <see cref="PhysicalWithout"/> and <see cref="Judge"/>; each counted exit emits under the coverage key it counts.</summary>
    public IProbeTraceSink? Trace { get; set; }
    /// <summary>Diagnostic (contactprobe HC_MEMSTAGES): called every 10,000 references inside the two hashes. Null: nothing is called.</summary>
    public Action<string, int>? StageProbe { get; set; }
    /// <summary>Opt-in timers (<see cref="ContactTimer"/>). Null by default: no clock is read. Never read by a decision.</summary>
    public ContactTimer? Timer
    {
        get => _timer;
        set { _timer = value; _timerOwner = Environment.CurrentManagedThreadId; }
    }
    ContactTimer? _timer;
    int _timerOwner;

    /// <summary>What one thread is doing inside this index.</summary>
    sealed class ThreadState
    {
        internal int JudgeDepth;                                               // > 0 while Judge runs: a timer files nested calls apart
        internal float? HostReachFloor;                                        // the largest host radius one thread would have seen at this host
        internal List<TraceEvent>? TraceBuffer;                                // this host's events, merged in host order by the driver
        internal Dictionary<(string Role, string Outcome, string Rule), long>? TraceCounts;   // this host's counts, when the sink keeps no events
        internal ContactTimer? Fork;                                           // this thread's own timer, unless it attached Timer
    }
    readonly ThreadLocal<ThreadState> _thread = new(() => new ThreadState(), trackAllValues: true);

    /// <summary>The timer this thread writes: the attached one on its owner thread, this thread's own on any other. Null: no clock is read.</summary>
    ContactTimer? ActiveTimer
    {
        get
        {
            var t = _timer;
            if (t is null) return null;
            if (Environment.CurrentManagedThreadId == _timerOwner) return t;
            var st = _thread.Value!;
            return st.Fork ??= new ContactTimer();
        }
    }

    /// <summary>Fold every other thread's timer into <see cref="Timer"/>. Call from one thread once the workers have finished.</summary>
    public void MergeThreadTimers()
    {
        if (_timer is not { } t) return;
        foreach (var st in _thread.Values)
            if (st.Fork is { } f) { t.Merge(f); st.Fork = null; }
    }

    /// <summary>Whether the attached sink wants events for this key (false with no sink — the untraced path does no work).</summary>
    bool Tw(FormKey key) => Trace is { } t && t.Wants(key);
    void Te(FormKey key, string role, string outcome, string rule, FormKey other = default,
            IReadOnlyDictionary<string, double>? values = null, string? detail = null)
    {
        var st = _thread.Value!;
        if (st.TraceCounts is { } counts) { var k = (role, outcome, rule); counts[k] = counts.GetValueOrDefault(k) + 1; return; }
        var ev = new TraceEvent(key, role, outcome, rule, other, values, detail);
        if (st.TraceBuffer is { } buffer) { buffer.Add(ev); return; }
        lock (_traceGate) Trace!.Emit(ev);
    }
    readonly object _traceGate = new();
    static Dictionary<string, double> Tv(string n1, double v1, string n2, double v2) => new() { [n1] = v1, [n2] = v2 };
    readonly Func<FormKey, RefGeometry?> _geomOf;
    readonly ConcurrentDictionary<FormKey, RefGeometry?> _geomCache = new();
    readonly ConcurrentDictionary<FormKey, GeomSummary?> _summaries = new();
    // Per-key build locks: one key is computed once, and a lock is held only for its own stripe. Taken in this order, never back:
    // measure stripe, then build stripe, then base stripe; the caller's geomOf and the budget gate are leaves.
    const int StripeCount = 1024;
    static object[] NewStripes() { var s = new object[StripeCount]; for (int i = 0; i < s.Length; i++) s[i] = new object(); return s; }
    readonly object[] _measureStripes = NewStripes(), _buildStripes = NewStripes(), _baseStripes = NewStripes();
    static object StripeOf(object[] stripes, int hash) => stripes[(hash & int.MaxValue) % StripeCount];
    readonly object _armsGate = new();                                         // EnableArms' memos; held for a lookup or a short chain walk
    /// <summary>Memoise each base's full geometry for the run (the default). False: keep only a <see cref="GeomSummary"/> per base and
    /// ask the geometry delegate again whenever a soup is needed: the caller bounds its store and decodes again (contactprobe).</summary>
    readonly bool _memoiseGeometry;
    /// <summary>The byte budget the per-placement caches share (host grids, dependent soups, radius shells): least-recently-used,
    /// evicted by bytes (_shared/PlacementCache.cs). Automatic selection reads runtime, free physical and current managed
    /// memory; a preparation checkpoint may lower it. Explicit limits stay exact. Replaces the former entry-count bounds.</summary>
    public CacheBudget Budget { get; }
    readonly PlacementCache<TriangleGrid> _hostGrids;
    readonly PlacementCache<TriangleSoup> _depSoups;
    /// <summary>The per-arm enable chain (_shared/EnableArms.cs — lifted out of this file in Q27 so the overlap pass's
    /// without-plugin arm resolves the same way, and shared by construction rather than by copy).</summary>
    public EnableArms Arms { get; }
    /// <summary>The world-state arm (roadmap 4.11): a set of switches flipped from their baseline. Set BEFORE any enable
    /// state is read — the memos are cleared when it changes. Null is the load-time state, every run before 2026-09-04.</summary>
    public StateArm? State
    {
        get => Arms.State;
        set => Arms.State = value;
    }

    /// <summary>The reach a host looks for dependents within; the size bands — a host is furniture-scale or larger
    /// (<see cref="MinHostDim"/>, 64 u) up to the volume cap, a dependent is furniture-scale or smaller (under
    /// <see cref="MaxDependentDim"/>, 256 u). Parameters, stated; a table is 100–200 u across, a bowl 24 u.
    /// <see cref="MaxHostDim"/> gates MOVED hosts only (a whole shell is not a thing that moves out from under a bowl);
    /// the winner-arm population takes any solid collision whatever its size (R3).</summary>
    public float Reach { get; init; } = 128f;
    public float MinHostDim { get; init; } = 64f;
    public float MaxHostDim { get; init; } = 4096f;
    public float MaxDependentDim { get; init; } = 256f;
    public float Epsilon { get; init; } = 4f;
    /// <summary>A pair further apart than ε as authored has no relationship at ε — but one within the NEAR band still
    /// gets its winner arm measured, so the report can re-judge every row at a larger ε (sensitivity) from stored
    /// facts rather than a re-run. Twice ε by default.</summary>
    public float NearBand { get; init; } = 8f;
    /// <summary>The largest box gap that still gets a surface test — the near band plus a little, so a pair the rule
    /// could call touching at any ε under test is never rejected by the box lower bound.</summary>
    public float BoxBand { get; init; } = 10f;
    public float SupportCos { get; init; } = 0.866f;
    public float AttachCos { get; init; } = 0.5f;
    public float MoveThreshold { get; init; } = PlacementHistory.MoveThreshold;
    /// <summary>Read the Havok radius for the gap the rule reads (contactprobe <c>--radius on</c>): the gap between the soups with every
    /// radius grown (<see cref="RefGeometry.HostShell"/> / <see cref="RefGeometry.DepShell"/>); normal, depth and extent stay the core's.
    /// The pair's broad phase widens by both shapes' largest radius (x scale) so a pair only the grown surfaces bring together is tested.
    /// Chosen over reading everything on the grown soups (whose summed normal tilts and whose depth reads crossings at open faces) and
    /// over a lower ε, by the in-game placement-contact acceptance set; ε is unchanged.</summary>
    public bool ReadRadius { get; init; }
    /// <summary>Experimental comparison policy: query results have a stable host order, and dependency radii
    /// are local to their coordinate space. The probe records this explicit policy; the legacy comparison leaves it off.</summary>
    public bool LocalQueryOrder { get; init; }
    public const string LocalQueryPolicy = "contact/local-query-order/1";
    public IEnumerable<(FormKey Item, Aabb Box, float Distance)> Neighbours(BoxHash<FormKey> hash, FormKey space, Aabb box, float reach)
    {
        var neighbours = hash.Near(space, box, reach);
        return LocalQueryOrder ? neighbours.OrderBy(n => n.Item.ToString(), StringComparer.Ordinal) : neighbours;
    }
    float _maxHostRadiusW;                                                     // the largest host radius x scale hashed so far
    float _maxDependentRadiusW;
    readonly Dictionary<FormKey, float> _dependentRadiusBySpace = new();
    float HostPadOf(FormKey baseKey, Snap s) => Summary(baseKey) is { } g ? g.HostRadiusMax * s.Scale : 0f;
    float HostPadW(FormKey baseKey, Snap s)
    {
        if (!ReadRadius) return 0f;
        float r = HostPadOf(baseKey, s);
        RetainHostReach(r);
        return r;
    }
    /// <summary>Carry the full host prefix into subsequent passes when scoped judging skipped some hosts.
    /// The supplied floor comes from <see cref="HostReachFloors"/>; it only widens the existing radius window.</summary>
    public void RetainHostReach(float floor)
    {
        if (!ReadRadius) return;
        for (float seen = Volatile.Read(ref _maxHostRadiusW); floor > seen;)
        {
            float was = Interlocked.CompareExchange(ref _maxHostRadiusW, floor, seen);
            if (was == seen) break;
            seen = was;
        }
    }
    float HostReachNow => _thread.Value!.HostReachFloor ?? Volatile.Read(ref _maxHostRadiusW);

    /// <summary>The broad-phase host radius one thread would read while judging each of <paramref name="hosts"/>, given in judging order: it
    /// grows as hosts are judged, its window sets the order neighbours are visited in, and a tie is decided by that order. Pass each host's value
    /// to <see cref="Judge"/> so a threaded run visits neighbours exactly as a sequential one. Call after the hashes are built.</summary>
    public float[] HostReachFloors(IReadOnlyList<MovedHost> hosts, BoxHash<(FormKey Key, int Snap)> depSnaps, IReadOnlyList<HashSet<int>> closure)
    {
        var floors = new float[hosts.Count];
        if (!ReadRadius) return floors;
        float m = Volatile.Read(ref _maxHostRadiusW);
        for (int i = 0; i < hosts.Count; i++)
        {
            var h = hosts[i];
            float r = HostPadOf(h.PrevBase, h.Previous);
            if (r > m && ReadsHostPad(h, depSnaps, closure)) m = r;
            floors[i] = m;
        }
        return floors;
    }

    /// <summary>Whether <see cref="JudgeBody"/> reaches this host's box-gap test for any dependent: the same steps in the same order, nothing counted.</summary>
    bool ReadsHostPad(MovedHost host, BoxHash<(FormKey Key, int Snap)> depSnaps, IReadOnlyList<HashSet<int>> closure)
    {
        var hostBox = WorldBox(host.PrevBase, host.Previous);
        if (hostBox.IsEmpty) return false;
        foreach (var ((depKey, si), _, _) in depSnaps.Near(host.Previous.Space, hostBox, Reach))
        {
            var snaps = Index.History.Of(depKey)!;
            if (depKey == host.Key) continue;
            int ai = AuthoringSnapIndex(snaps, host.Mover, closure);
            if (ai != si || ai < 0) continue;
            if (snaps[ai].Space != host.Previous.Space) continue;
            var en = ArmEnable(depKey, host.Mover, closure);
            if (!en.Resolved || !en.Enabled) continue;
            if (ArmBase(depKey, host.Mover, closure).IsNull) continue;
            return true;
        }
        return false;
    }
    float DepPadW(FormKey baseKey, Snap s) => ReadRadius && Summary(baseKey) is { } g ? g.DepRadiusMax * s.Scale : 0f;
    readonly PlacementCache<TriangleGrid> _shellGrids;
    readonly PlacementCache<TriangleSoup> _shellDeps;

    /// <summary>A snap's fields as bits, so a memo key tells −0 from +0 and any NaN apart, as the arithmetic would.</summary>
    readonly record struct SnapBits(int Plugin, int PosX, int PosY, int PosZ, FormKey Cell, bool Disabled, bool Deleted, FormKey Worldspace,
                                    int RotX, int RotY, int RotZ, int Scale)
    {
        static int B(float f) => BitConverter.SingleToInt32Bits(f);
        public static SnapBits Of(Snap s) => new(s.Plugin, B(s.Pos.X), B(s.Pos.Y), B(s.Pos.Z), s.Cell, s.Disabled, s.Deleted, s.Worldspace,
                                                 B(s.Rot.X), B(s.Rot.Y), B(s.Rot.Z), B(s.Scale));
    }

    /// <summary>The key of one <see cref="Measure"/>: every parameter that is not derived from the others (the soup and the grid are
    /// built from the placements by <see cref="DepSoup"/> and <see cref="HostGrid"/>; the timer entry changes nothing). Field names are
    /// the parameter names, so a reflection test can hold the two lists equal.</summary>
    readonly record struct MeasureKey(FormKey DepKey, int DepSnap, FormKey DepBase, SnapBits DepS, FormKey HostKey, int HostSnap, FormKey HostBase,
                                      SnapBits HostS, bool AnySurface);

    /// <summary>Measure's answers on this index. A pair's answer is a function of its key and of this index's init-only settings
    /// (<see cref="Reach"/>, <see cref="NearBand"/>, <see cref="ReadRadius"/>), so it is computed once per index; a grid rebuilt after
    /// eviction, at whatever bucket target, answers the same (storage only: proof CT-7). Unbounded: one small entry per distinct pair.
    /// One key is measured once under its stripe; a lookup takes no lock.</summary>
    readonly ConcurrentDictionary<MeasureKey, (SoupContact Contact, float CoreGap)> _measureMemo = new();
    /// <summary>Distinct pairs memoised, and their approximate bytes (entry structs plus the dictionary's own arrays).</summary>
    public int MeasureMemoCount => _measureMemo.Count;
    public long MeasureMemoApproxBytes => (long)_measureMemo.Count * (System.Runtime.CompilerServices.Unsafe.SizeOf<MeasureKey>()
        + System.Runtime.CompilerServices.Unsafe.SizeOf<(SoupContact, float)>() + 12) + (long)_measureMemo.Count * 4;

    /// <summary>One pair measured: the core contact (normal, penetration, enclosed depth — the rule's reading), and with
    /// <see cref="ReadRadius"/> its facing gap replaced by the gap between the grown soups. The core gap rides beside it. Memoised
    /// per index (<see cref="_measureMemo"/>).</summary>
    (SoupContact Contact, float CoreGap) Measure(TriangleSoup soup, TriangleGrid grid, FormKey depKey, int depSnap, FormKey depBase, Snap depS,
                                                 FormKey hostKey, int hostSnap, FormKey hostBase, Snap hostS, bool anySurface, ContactTimer.Entry? e = null)
    {
        var tm = e is null ? null : ActiveTimer;
        long m0 = 0;
        if (e is not null) { e.Lap(ref e.OtherTicks); m0 = e.Stamp; }
        var key = new MeasureKey(depKey, depSnap, depBase, SnapBits.Of(depS), hostKey, hostSnap, hostBase, SnapBits.Of(hostS), anySurface);
        void AccountHit()
        {
            if (e is null) return;
            e.Lap(ref e.MeasureCoreTicks); e.Measured++; e.MemoHits++;
            tm!.Account(e, e.Stamp - m0, depKey, depSnap, depBase, depS, hostKey, hostSnap, hostBase, hostS, soup.TriangleCount, grid.TriangleCount);
        }
        if (_measureMemo.TryGetValue(key, out var known)) { AccountHit(); return known; }
        lock (StripeOf(_measureStripes, key.GetHashCode()))
        {
            if (_measureMemo.TryGetValue(key, out known)) { AccountHit(); return known; }
            var result = MeasureOnce(soup, grid, depKey, depSnap, depBase, depS, hostKey, hostSnap, hostBase, hostS, e, tm, m0);
            _measureMemo[key] = result;
            return result;
        }
    }

    (SoupContact Contact, float CoreGap) MeasureOnce(TriangleSoup soup, TriangleGrid grid, FormKey depKey, int depSnap, FormKey depBase, Snap depS,
                                                     FormKey hostKey, int hostSnap, FormKey hostBase, Snap hostS, ContactTimer.Entry? e, ContactTimer? tm, long m0)
    {
        var c = SpatialOverlap.Contact(soup, grid, Reach, NearBand, default, tm?.CoreMeasure);
        if (e is not null) { e.Lap(ref e.MeasureCoreTicks); e.Measured++; }
        if (!ReadRadius)
        {
            if (e is not null) tm!.Account(e, e.Stamp - m0, depKey, depSnap, depBase, depS, hostKey, hostSnap, hostBase, hostS, soup.TriangleCount, grid.TriangleCount);
            return (c, c.FacingDistance);
        }
        var ss = ShellDep(depKey, depSnap, depBase, depS); var sg = ShellGrid(hostKey, hostSnap, hostBase, hostS);
        if (e is not null) e.Lap(ref e.ShellPrepTicks);
        // Only the shell's facing gap is read: ContactFacing runs Contact's own steps 1-2 and returns that gap, skipping the shell's
        // penetration and enclosed-depth steps, whose results were discarded here.
        float shellFacing = ss is not null && sg is not null ? SpatialOverlap.ContactFacing(ss, sg, Reach, NearBand, default, tm?.CoreShell) : c.FacingDistance;
        if (e is not null)
        {
            e.Lap(ref e.ShellMeasureTicks);
            tm!.Account(e, e.Stamp - m0, depKey, depSnap, depBase, depS, hostKey, hostSnap, hostBase, hostS, soup.TriangleCount, grid.TriangleCount);
        }
        return (c with { FacingDistance = shellFacing }, c.FacingDistance);
    }

    /// <summary>The bucket-storage target for one host grid: half the contact cache budget, never below 64 MiB. With memory
    /// to spare a grid keeps the fixed 32-unit cells (the fastest query path); only under a tight budget is a large mesh's
    /// grid coarsened, which saves memory and can cost query time. Coarsening changes storage, never an answer.</summary>
    public long GridBucketTarget => Math.Max(64L << 20, Budget.Limit / 2);

    TriangleGrid? ShellGrid(FormKey key, int snapIndex, FormKey baseKey, Snap s)
    {
        var tm = ActiveTimer; var ct = tm?.ShellGrids;
        if (_shellGrids.TryGetValue((key, snapIndex, baseKey), out var g)) { if (ct is not null) ct.Hits++; return g; }
        lock (StripeOf(_buildStripes, (key, snapIndex, baseKey).GetHashCode()))
        {
            if (_shellGrids.TryPeek((key, snapIndex, baseKey), out g)) return g;
            long m0 = ct is null ? 0 : ContactTimer.Now(), m1 = m0, m2 = m0, m3 = m0;
            TriangleGrid? grid = null;
            if (Summary(baseKey) is { CanHost: true } && GeomOf(baseKey) is { } geom)
            {
                if (ct is not null) m1 = ContactTimer.Now();
                var w = SpatialOverlap.TransformSoup(geom.HostShell ?? geom.HostSoup, s.Pos, s.Rot, s.Scale);
                if (ct is not null) m2 = ContactTimer.Now();
                grid = TriangleGrid.BuildAdaptive(w, targetBucketApproxBytes: GridBucketTarget);
                if (ct is not null) { m3 = ContactTimer.Now(); tm!.BucketTargets.Add(GridBucketTarget); }
            }
            _shellGrids[(key, snapIndex, baseKey)] = grid;
            ct?.Miss((key, snapIndex, baseKey), m0, m1, m2, m3, grid);
            return grid;
        }
    }

    TriangleSoup? ShellDep(FormKey key, int snapIndex, FormKey baseKey, Snap s)
    {
        var ct = ActiveTimer?.ShellDeps;
        if (_shellDeps.TryGetValue((key, snapIndex, baseKey), out var so)) { if (ct is not null) ct.Hits++; return so; }
        lock (StripeOf(_buildStripes, (key, snapIndex, baseKey).GetHashCode()))
        {
            if (_shellDeps.TryPeek((key, snapIndex, baseKey), out so)) return so;
            long m0 = ct is null ? 0 : ContactTimer.Now(), m1 = m0, m2 = m0;
            TriangleSoup? soup = null;
            if (Summary(baseKey) is { CanDepend: true } && GeomOf(baseKey) is { } geom)
            {
                if (ct is not null) m1 = ContactTimer.Now();
                soup = SpatialOverlap.TransformSoup(geom.DepShell ?? geom.DepSoup, s.Pos, s.Rot, s.Scale);
                if (ct is not null) m2 = ContactTimer.Now();
            }
            _shellDeps[(key, snapIndex, baseKey)] = soup;
            ct?.Miss((key, snapIndex, baseKey), m0, m1, m2, m0, soup);
            return soup;
        }
    }

    readonly bool _automaticBudget;
    readonly Func<CacheBudget.AutomaticSelection> _readAutomaticBudget;
    /// <summary>The latest successful automatic reading; null for an explicitly sized index.</summary>
    public CacheBudget.AutomaticSelection? AutomaticBudgetSelection { get; private set; }
    /// <summary>The reading that established the effective limit, which a later refresh may not raise.</summary>
    public CacheBudget.AutomaticSelection? EffectiveAutomaticBudgetSelection { get; private set; }

    /// <param name="geomOf">geometry for a base record — the driver resolves meshes through the VFS, the proof builds
    /// box soups from OBND. Null (or Src '-') when there is none; cached here per base.</param>
    /// <param name="cacheBudgetBytes">the per-placement caches' shared byte budget; null selects from current runtime,
    /// physical and uncollected managed readings. Explicit budgets are kept exactly, including synthetic tiny budgets.</param>
    /// <param name="automaticSelection">optional reading seam for deterministic known answers; never called for an explicit budget.</param>
    /// <param name="memoiseGeometry">false: keep only a summary per base; <paramref name="geomOf"/> is asked again for every soup
    /// and must return the same geometry each time (the caller's own bounded store).</param>
    /// <param name="automaticThreads">the threads the pass will query on, which sets the automatic budget's ceiling (<see cref="CacheBudget.CeilingFor"/>).</param>
    public ContactIndex(Func<FormKey, RefGeometry?> geomOf, long? cacheBudgetBytes = null,
        Func<CacheBudget.AutomaticSelection>? automaticSelection = null, bool memoiseGeometry = true, int automaticThreads = 1)
    {
        _geomOf = geomOf; _memoiseGeometry = memoiseGeometry; Arms = new EnableArms(Index);
        _automaticBudget = cacheBudgetBytes is null;
        _readAutomaticBudget = automaticSelection ?? (() => CacheBudget.ReadAutomatic(automaticThreads));
        long limit;
        if (cacheBudgetBytes is { } explicitBytes) limit = explicitBytes;
        else
        {
            var selection = _readAutomaticBudget();
            limit = selection.RequireBytes();
            AutomaticBudgetSelection = EffectiveAutomaticBudgetSelection = selection;
        }
        Budget = new CacheBudget(limit);
        _hostGrids = new(Budget, "hostGrids", g => g.ApproxBytes);
        _depSoups = new(Budget, "depSoups", PlacementCache<TriangleSoup>.SoupBytes);
        _shellGrids = new(Budget, "shellGrids", g => g.ApproxBytes);
        _shellDeps = new(Budget, "shellDeps", PlacementCache<TriangleSoup>.SoupBytes);
        _armGrids = new(Budget, "armGrids", g => g.ApproxBytes);
    }

    /// <summary>Refresh automatic selection after preparation, lowering only. Explicit indexes do not invoke either
    /// reading delegate. An unavailable reading refuses without replacing the last successful selection or limit.</summary>
    public bool RefreshAutomaticBudget(Func<CacheBudget.AutomaticSelection>? readSelection = null)
    {
        if (!_automaticBudget) return false;
        var selection = (readSelection ?? _readAutomaticBudget)();
        long selected = selection.RequireBytes();
        long before = Budget.Limit;
        Budget.LowerTo(selected);
        AutomaticBudgetSelection = selection;
        if (Budget.Limit < before) EffectiveAutomaticBudgetSelection = selection;
        return Budget.Limit < before;
    }

    /// <summary>Latest inputs and the effective limit; explicitly names a smaller limit retained from an earlier reading.</summary>
    public string AutomaticBudgetReport()
    {
        if (AutomaticBudgetSelection is not { } latest) return $"explicit contact cache {Budget.Limit} bytes (kept as asked)";
        string report = $"auto contact cache {Budget.Limit} bytes; latest [{latest.Describe()}]";
        if (Budget.Limit < latest.RequireBytes() && EffectiveAutomaticBudgetSelection is { } earlier)
            report += $"; retained earlier limit [{earlier.Describe()}]";
        return report;
    }

    /// <summary>Lookups that asked a (reference, snap) for a different base than the previous lookup there, per cache — only
    /// counted with env HC_STALEBASE set (a diagnostic for comparing against the (reference, snap)-keyed build).</summary>
    /// <summary>The largest host grid built this run (reference, snap, base, bytes, triangles) — for the end-of-run report.</summary>
    public ((FormKey Key, int Snap, FormKey Base) Key, long Bytes, int Triangles)? LargestHostGrid => _hostGrids.Largest;

    public IEnumerable<(string Cache, long Count, IReadOnlyList<(FormKey Key, int Snap, FormKey Was, FormKey Now)> Keys)> StaleBase()
    {
        var none = Array.Empty<(FormKey, int, FormKey, FormKey)>();
        yield return ("hostGrids", _hostGrids.StaleBaseLookups, (IReadOnlyList<(FormKey, int, FormKey, FormKey)>?)_hostGrids.StaleBaseKeys ?? none);
        yield return ("depSoups", _depSoups.StaleBaseLookups, (IReadOnlyList<(FormKey, int, FormKey, FormKey)>?)_depSoups.StaleBaseKeys ?? none);
        yield return ("shellGrids", _shellGrids.StaleBaseLookups, (IReadOnlyList<(FormKey, int, FormKey, FormKey)>?)_shellGrids.StaleBaseKeys ?? none);
        yield return ("shellDeps", _shellDeps.StaleBaseLookups, (IReadOnlyList<(FormKey, int, FormKey, FormKey)>?)_shellDeps.StaleBaseKeys ?? none);
    }

    /// <summary>The geometry memo: bases memoised, and the bytes of the distinct soups it holds (the HC_MEMSTAGES diagnostic).</summary>
    public (int Bases, long SoupBytes) GeometryMemo()
    {
        var seen = new HashSet<TriangleSoup>(ReferenceEqualityComparer.Instance);
        long bytes = 0;
        foreach (var g in _geomCache.Values)
            if (g is not null)
                foreach (var so in new[] { g.HostSoup, g.DepSoup, g.HostShell, g.DepShell })
                    if (so is not null && seen.Add(so)) bytes += PlacementCache<TriangleSoup>.SoupBytes(so);
        return (_memoiseGeometry ? _geomCache.Count : _summaries.Count, bytes);
    }

    /// <summary>A base's full geometry, soups included. With memoiseGeometry false it is not kept here: every call asks the delegate.</summary>
    public RefGeometry? GeomOf(FormKey baseKey)
    {
        if (!_memoiseGeometry) return _geomOf(baseKey);
        if (_geomCache.TryGetValue(baseKey, out var g)) return g;
        lock (StripeOf(_baseStripes, baseKey.GetHashCode()))
        {
            if (_geomCache.TryGetValue(baseKey, out g)) return g;
            return _geomCache[baseKey] = _geomOf(baseKey);
        }
    }

    /// <summary>A base's geometry without its soups: what everything but the soup builders reads. Kept per base.</summary>
    public GeomSummary? Summary(FormKey baseKey)
    {
        if (_summaries.TryGetValue(baseKey, out var s)) return s;
        lock (StripeOf(_baseStripes, baseKey.GetHashCode()))
        {
            if (_summaries.TryGetValue(baseKey, out s)) return s;
            return _summaries[baseKey] = GeomOf(baseKey) is { } g ? GeomSummary.Of(g) : null;
        }
    }

    // ---- roles ---------------------------------------------------------------------------------

    (string Type, string? Edid) BaseInfoOf(FormKey baseKey) => Index.BaseInfo.TryGetValue(baseKey, out var bi) ? bi : ("?", null);

    /// <summary>The engine's own marker rule: the record's Is-Marker header flag (R2). Nothing with it is drawn, so
    /// nothing with it holds, rests, re-supports or swallows anything.</summary>
    public bool IsMarker(FormKey baseKey) => Index.BaseIsMarker.Contains(baseKey);

    /// <summary>Something that can hold or carry something: a Physical host class by ClassifyHost under the flag rule,
    /// and not a base with no body (a door with no model holds nothing: station AD). What it can hold is then its solid
    /// collision's business (<see cref="GeomSummary.CanHost"/>), never its name's.</summary>
    public bool IsHostType(FormKey baseKey)
    {
        var (t, e) = BaseInfoOf(baseKey);
        bool m = IsMarker(baseKey);
        return DetectorModel.ClassifyHost(t, e, m) == HostClass.Physical
            && DetectorModel.ClassifyDependent("PlacedObject", t, e, m) != DependentClass.Control
            && !IsBodiless(baseKey);
    }

    /// <summary>Something that can rest on or hang from something: a Physical dependent class by ClassifyDependent
    /// under the flag rule (statics, furniture, containers, doors, lights, activators, trees, flora, every item type),
    /// not a marker.</summary>
    public bool IsDependentType(FormKey baseKey)
    {
        var (t, e) = BaseInfoOf(baseKey);
        bool m = IsMarker(baseKey);
        return DetectorModel.ClassifyDependent("PlacedObject", t, e, m) == DependentClass.Physical
            && DetectorModel.ClassifyHost(t, e, m) != HostClass.Marker
            && !IsBodiless(baseKey);
    }

    /// <summary>A base with no body in game: a light, activator or door whose record has no model (DetectorModel.HasNoBody). A
    /// model path the reader could not load is not this: that base keeps its labelled bounds box. An unread base is never
    /// bodiless.</summary>
    public bool IsBodiless(FormKey baseKey)
        => DetectorModel.HasNoBody(BaseInfoOf(baseKey).Type, Index.BaseInfo.ContainsKey(baseKey) ? Index.BaseMesh.ContainsKey(baseKey) : null);

    /// <summary>The placed references whose winning base has no body (IsBodiless), counted once each by the base's record type:
    /// what the run leaves out as not a physical object, for the console and --json.</summary>
    public (int Lights, int Activators, int Doors) BodilessReferences()
    {
        int l = 0, a = 0, d = 0;
        foreach (var (key, snaps) in Index.History.Refs)
            if (snaps.Count > 0 && !snaps[^1].Deleted && !Index.IsDeletedNow(key) && WinnerBase(key) is var b && !b.IsNull && IsBodiless(b))
                switch (BaseInfoOf(b).Type) { case "Light": l++; break; case "Activator": a++; break; default: d++; break; }
        return (l, a, d);
    }

    /// <summary>The record type of a bodiless base, for its trace rule and set-aside entry ("Light", "Activator" or "Door").</summary>
    public string BodilessType(FormKey baseKey) => BaseInfoOf(baseKey).Type;

    /// <summary>Any physical thing a dependent could be re-supported by under the winner: hosts and dependents both.</summary>
    public bool IsPhysicalType(FormKey baseKey) => IsHostType(baseKey) || IsDependentType(baseKey);

    /// <summary>The old marker heuristics, read against the flag and reported: "marker" in the editor id, or a mesh
    /// named MarkerX*. Neither is a gate any more; a base on either list is where the two rules disagree.</summary>
    public (List<FormKey> FlagOnly, List<FormKey> NameOnly) AuditMarkers()
    {
        var flagOnly = new List<FormKey>(); var nameOnly = new List<FormKey>();
        foreach (var (key, (_, edid)) in Index.BaseInfo)
        {
            bool byName = (edid is not null && edid.Contains("marker", StringComparison.OrdinalIgnoreCase))
                       || (Index.BaseMesh.TryGetValue(key, out var mesh) && Path.GetFileName(mesh).StartsWith("MarkerX", StringComparison.OrdinalIgnoreCase));
            bool byFlag = IsMarker(key);
            if (byFlag && !byName) flagOnly.Add(key);
            else if (byName && !byFlag) nameOnly.Add(key);
        }
        return (flagOnly, nameOnly);
    }

    public DependentMotion MotionOf(FormKey baseKey)
    {
        var (t, _) = BaseInfoOf(baseKey);
        var g = Summary(baseKey);
        return DetectorModel.ClassifyMotion(t == "?" ? null : t, g?.SolidBodies);
    }

    // State support uncertainty needs the actual local corners. ObndBox centres dimensions on
    // the origin, which can put a shelf on the opposite side of a room. Never make a soup from these.
    internal readonly Dictionary<FormKey, Aabb> SupportBounds = new();
    internal readonly System.Collections.Concurrent.ConcurrentDictionary<FormKey, string> SupportReadErrors = new();

    // Ask the same geometric question on arrival and departure. A MoveableStatic
    // needs body evidence. Neither a render fallback nor a fixed attachment qualifies.
    // The retained/removed salt controls establish a contact role, never later motion.
    public bool IsCollisionItem(FormKey basis) =>
        MotionOf(basis) == DependentMotion.Movable && Summary(basis)?.DepSrc == 'c';

    /// <summary>One marker at its winning pose. The reference owns its XPRM, never the base or its mesh cache.</summary>
    public sealed record ItemSupportBox(FormKey Reference, FormKey Base, Snap Pose, Aabb Model);

    internal Func<FormKey, TriangleSoup?>? ItemShell { get; init; }
    internal float ItemPad(FormKey basis, Snap pose) => Summary(basis) is { DepSrc: 'c' } g ? g.DepRadiusMax * pose.Scale : 0f;

    // Widening the ordinary query changes its first tile. That can swap two equally deep
    // contacts (Fort Greenwall 06916F). Visit the extra marker candidates afterwards.
    internal IEnumerable<(FormKey Item, Aabb Box, float Distance)> SupportNeighbours(
        BoxHash<FormKey> hash, FormKey space, Aabb box, float band, float markerBand,
        IReadOnlyDictionary<FormKey, ItemSupportBox> supports)
    {
        var original = Neighbours(hash, space, box, band);
        if (markerBand <= band) return original;
        return original.Concat(Neighbours(hash, space, box, markerBand)
            .Where(n => n.Distance > band && supports.ContainsKey(n.Item)));
    }

    public bool SupportsItem(SoupContact hit) =>
        hit.NormalUp >= SupportCos && hit.FacingDistance <= Epsilon && hit.EffectivePenetration <= Epsilon;

    public static OverlapScale ScaleOf(Aabb world) =>
        DetectorModel.ClassifyOverlapScale(MathF.Max(world.Max.X - world.Min.X, MathF.Max(world.Max.Y - world.Min.Y, world.Max.Z - world.Min.Z)));

    static float MaxDim(Aabb b) => MathF.Max(b.Max.X - b.Min.X, MathF.Max(b.Max.Y - b.Min.Y, b.Max.Z - b.Min.Z));

    // ---- runtime enable state, per arm (R1) ------------------------------------------------------

    /// <summary>A reference's runtime enable state under the winner: its winning flag and winning XESP, the chain
    /// followed through everything else's winning state. A reference the order does not place, or has deleted, is
    /// unknown to the chain (reported unresolved). <see cref="EnableArms.Winner"/>.</summary>
    public EnableResolution WinnerEnable(FormKey key) { lock (_armsGate) return Arms.Winner(key); }

    /// <summary>A reference's runtime enable state in the arm WITHOUT <paramref name="mover"/>'s side: each chain
    /// reference's flag at its authoring snap and its XESP as last set outside the mover's side. Memoised per mover.
    /// <see cref="EnableArms.Without"/>.</summary>
    public EnableResolution ArmEnable(FormKey key, int mover, IReadOnlyList<HashSet<int>> closure)
    { lock (_armsGate) return Arms.Without(key, mover, closure); }

    /// <summary>The plugin whose step on a reference's enable chain last changed its runtime state under the winner —
    /// the mover of a host that left the world through its parent: the latest plugin among every chain element's XESP
    /// changes (past the definer's own) and the root's disabled-flag steps. −1 when the chain has no step after the
    /// definers (the thing was born disabled and nobody changed that).</summary>
    public int ChainMover(FormKey key)
    {
        int best = -1;
        var seen = new HashSet<FormKey>();
        var k = key;
        while (k.ID != EnableState.PlayerRefId && seen.Add(k))
        {
            var snaps = Index.History.Of(k);
            int definer = snaps is { Count: > 0 } ? snaps[0].Plugin : -1;
            if (Index.EnableChanges.TryGetValue(k, out var ch))
                foreach (var c in ch) if (c.Plugin != definer) best = Math.Max(best, c.Plugin);
            var (p, _) = Arms.EnableParentAt(k, int.MaxValue);
            if (p is null)
            {
                if (snaps is not null)
                    for (int i = snaps.Count - 1; i >= 1; i--)
                        if (snaps[i].Disabled != snaps[i - 1].Disabled) { best = Math.Max(best, snaps[i].Plugin); break; }
                break;
            }
            k = p.Value;
        }
        return best;
    }

    // ---- placement at a snap --------------------------------------------------------------------

    /// <summary>The base record a reference had at plugin <paramref name="plugin"/>'s load position: the last base change
    /// at or before it, else the winner's. For the HASHES only — a box per snap. An ARM's base is not this: a base
    /// swap is not a position step, so the plugin that set a placement is not the plugin that set the base (OCW turns
    /// a vanilla shell reference into its own floor without moving it; the winner's placement is still Skyrim.esm's).
    /// Use <see cref="WinnerBase"/> for the winner arm and <see cref="ArmBase"/> for the arm without a mover.</summary>
    public FormKey BaseAt(FormKey key, int plugin)
    {
        if (Index.BaseChanges.TryGetValue(key, out var changes))
            for (int i = changes.Count - 1; i >= 0; i--)
                if (changes[i].Plugin <= plugin) return changes[i].Base;
        return Index.RefBase.TryGetValue(key, out var b) ? b : FormKey.Null;
    }

    /// <summary>The base under the winner: the last plugin to set it, whether or not it moved the reference.</summary>
    public FormKey WinnerBase(FormKey key) => Index.RefBase.TryGetValue(key, out var b) ? b : FormKey.Null;

    /// <summary>The base in the arm WITHOUT <paramref name="mover"/>'s side: the last base change by a plugin that is
    /// neither the mover nor downstream of it — every other override still applies in that arm.</summary>
    public FormKey ArmBase(FormKey key, int mover, IReadOnlyList<HashSet<int>> closure)
    {
        if (Index.BaseChanges.TryGetValue(key, out var changes))
            for (int i = changes.Count - 1; i >= 0; i--)
            {
                int p = changes[i].Plugin;
                if (p == mover || closure[p].Contains(mover)) continue;
                return changes[i].Base;
            }
        return FormKey.Null;
    }

    public Aabb WorldBox(FormKey baseKey, Snap s)
    {
        var g = Summary(baseKey);
        return g is null || !g.HasGeometry ? Aabb.Empty : SpatialOverlap.ToWorld(g.Box, s.Pos, s.Rot, s.Scale);
    }

    /// <param name="anySurface">take the host soup whatever its source — a render fallback included — for a test that
    /// asks whether two SURFACES meet (the overlap ranker), not whether one HOLDS the other.</param>
    TriangleGrid? HostGrid(FormKey key, int snapIndex, FormKey baseKey, Snap s, bool anySurface = false)
    {
        var tm = ActiveTimer; var ct = tm?.HostGrids;
        if (_hostGrids.TryGetValue((key, snapIndex, baseKey), out var g) && (g is not null || !anySurface)) { if (ct is not null) ct.Hits++; return g; }
        lock (StripeOf(_buildStripes, (key, snapIndex, baseKey).GetHashCode()))
        {
            if (_hostGrids.TryPeek((key, snapIndex, baseKey), out g) && (g is not null || !anySurface)) return g;
            long m0 = ct is null ? 0 : ContactTimer.Now(), m1 = m0, m2 = m0, m3 = m0;
            var sum = Summary(baseKey);
            TriangleGrid? grid = null;
            if ((sum is { CanHost: true } || (anySurface && sum is { HasGeometry: true } && sum.HostTriangles > 0)) && GeomOf(baseKey) is { } geom)
            {
                if (ct is not null) m1 = ContactTimer.Now();
                var w = SpatialOverlap.TransformSoup(geom.HostSoup, s.Pos, s.Rot, s.Scale);
                if (ct is not null) m2 = ContactTimer.Now();
                grid = TriangleGrid.BuildAdaptive(w, targetBucketApproxBytes: GridBucketTarget);
                if (ct is not null) { m3 = ContactTimer.Now(); tm!.BucketTargets.Add(GridBucketTarget); }
            }
            _hostGrids[(key, snapIndex, baseKey)] = grid;
            ct?.Miss((key, snapIndex, baseKey), m0, m1, m2, m3, grid);
            return grid;
        }
    }

    /// <summary>A neighbour's host grid at its AUTHORING placement, for the differential Sunk rule. Keyed by base as well as snap: the
    /// arm's base can differ from the winner's at the same snap (a base swap is not a position step). Its own kind in the shared byte
    /// budget (<see cref="Budget"/>), counted and evicted with the other four.</summary>
    TriangleGrid? ArmGrid(FormKey key, int snapIndex, FormKey baseKey, Snap s)
    {
        var tm = ActiveTimer; var ct = tm?.ArmGrids;
        if (_armGrids.TryGetValue((key, snapIndex, baseKey), out var g)) { if (ct is not null) ct.Hits++; return g; }
        lock (StripeOf(_buildStripes, (key, snapIndex, baseKey).GetHashCode()))
        {
            if (_armGrids.TryPeek((key, snapIndex, baseKey), out g)) return g;
            long m0 = ct is null ? 0 : ContactTimer.Now(), m1 = m0, m2 = m0, m3 = m0;
            TriangleGrid? grid = null;
            if (Summary(baseKey) is { CanHost: true } && GeomOf(baseKey) is { } geom)
            {
                if (ct is not null) m1 = ContactTimer.Now();
                var w = SpatialOverlap.TransformSoup(geom.HostSoup, s.Pos, s.Rot, s.Scale);
                if (ct is not null) m2 = ContactTimer.Now();
                grid = TriangleGrid.BuildAdaptive(w, targetBucketApproxBytes: GridBucketTarget);
                if (ct is not null) { m3 = ContactTimer.Now(); tm!.BucketTargets.Add(GridBucketTarget); }
            }
            _armGrids[(key, snapIndex, baseKey)] = grid;
            ct?.Miss((key, snapIndex, baseKey), m0, m1, m2, m3, grid);
            return grid;
        }
    }
    readonly PlacementCache<TriangleGrid> _armGrids;

    TriangleSoup? DepSoup(FormKey key, int snapIndex, FormKey baseKey, Snap s)
    {
        var ct = ActiveTimer?.DepSoups;
        if (_depSoups.TryGetValue((key, snapIndex, baseKey), out var so)) { if (ct is not null) ct.Hits++; return so; }
        lock (StripeOf(_buildStripes, (key, snapIndex, baseKey).GetHashCode()))
        {
            if (_depSoups.TryPeek((key, snapIndex, baseKey), out so)) return so;
            long m0 = ct is null ? 0 : ContactTimer.Now(), m1 = m0, m2 = m0;
            TriangleSoup? soup = null;
            if (Summary(baseKey) is { CanDepend: true } && GeomOf(baseKey) is { } geom)
            {
                if (ct is not null) m1 = ContactTimer.Now();
                soup = SpatialOverlap.TransformSoup(geom.DepSoup, s.Pos, s.Rot, s.Scale);
                if (ct is not null) m2 = ContactTimer.Now();
            }
            _depSoups[(key, snapIndex, baseKey)] = soup;
            ct?.Miss((key, snapIndex, baseKey), m0, m1, m2, m0, soup);
            return soup;
        }
    }

    // ---- the moved hosts -------------------------------------------------------------------------

    /// <summary>Every host-typed reference whose LAST placement step is a move (within its space, over the threshold),
    /// a relocation (another space), or a removal — enabled at runtime and placed before, deleted or disabled at
    /// runtime now. The mover is the last snap's plugin; for a deletion that stripped the placement (no snap), the
    /// deleting plugin; for a host disabled through its enable-parent chain (R1), the plugin whose step on that chain
    /// disabled it, when that step is later than any placement step. A host must exist at runtime in the arm without
    /// its mover — a host that never existed there is counted, not listed.
    /// A host is furniture-scale or larger by its box at the previous snap; smaller things (a bowl moved with its
    /// table) are dependents, not hosts, and are counted aside. <paramref name="excludeMover"/> sets movers aside
    /// (the base game, when the floor is not wanted).</summary>
    public List<MovedHost> MovedHosts(ContactSkips skips, IReadOnlyList<HashSet<int>> closure, Func<int, bool>? excludeMover = null)
    {
        var list = new List<MovedHost>();
        foreach (var (key, snaps) in Index.History.Refs)
        {
            Snap prev, win; HostChange change; int mover; int prevIndex; bool viaParent = false; bool found = false;
            prev = default; win = default; change = default; mover = -1; prevIndex = -1;
            string notFound = "NoQualifyingStep"; double moved = double.NaN;               // trace only: why found stays false
            // A deletion that stripped the placement leaves the history one snap short: the winning snap is the
            // last PLACED one, and the deleting plugin is the mover of a Removed host.
            // Q34: the removal is read from the record that WINS, not from the last plugin that ever deleted the
            // reference. A deletion later undone by a restoring record is no removal at all, and the deleting plugin
            // is the mover only while its deletion still stands.
            int delBy = Index.Deletions.WinningDeleter(key);
            if (snaps.Count >= 1 && delBy >= 0 && delBy > snaps[^1].Plugin && !snaps[^1].Deleted)
            {
                prev = snaps[^1]; prevIndex = snaps.Count - 1;
                win = prev with { Plugin = delBy, Deleted = true }; change = HostChange.Removed; mover = delBy; found = true;
            }
            else if (snaps.Count >= 2)
            {
                win = snaps[^1]; prev = snaps[^2]; prevIndex = snaps.Count - 2; mover = win.Plugin; found = true;
                if (prev.Deleted) { found = false; notFound = "NotPresentBefore"; }       // it was not there before either
                else if (win.Deleted || Index.IsDeletedNow(key) || !WinnerEnable(key).Enabled) change = HostChange.Removed;
                else if (win.Space != prev.Space) change = HostChange.Relocated;
                // Translation still has a distance gate. A turn or change of scale can remove support
                // at zero displacement. Judge still requires contact before and loss of support after.
                else if (prev.ShapeChanged(win) || PlacementHistory.Dist(prev.Pos, win.Pos) > MoveThreshold) change = HostChange.Moved;
                else { found = false; notFound = "NotMovedOverThreshold"; moved = PlacementHistory.Dist(prev.Pos, win.Pos); }
            }
            // The second way a host leaves (R1): disabled at runtime through its parent chain by a plugin whose step
            // is later than any placement step of the host's own.
            if (snaps.Count >= 1 && !snaps[^1].Deleted && !Index.IsDeletedNow(key))
            {
                var we = WinnerEnable(key);
                if (we.Resolved && !we.Enabled && we.ViaParent)
                {
                    int x = ChainMover(key);
                    if (x >= 0 && (!found || x > mover))
                    {
                        int ai = AuthoringSnapIndex(snaps, x, closure);
                        if (ai >= 0 && !snaps[ai].Deleted)
                        {
                            prev = snaps[ai]; prevIndex = ai; win = snaps[^1]; change = HostChange.Removed; mover = x; viaParent = true; found = true;
                        }
                    }
                }
            }
            bool tw = Tw(key);
            const string MH = TraceRole.MovedHost;
            if (!found)
            {
                if (tw) Te(key, MH, TraceOutcome.Never, notFound, values: notFound == "NotMovedOverThreshold" ? Tv("move", moved, "limit", MoveThreshold) : null,
                           detail: notFound == "NoQualifyingStep" ? $"{snaps.Count} placement snap(s); no later step moved, relocated or removed it" : null);
                continue;
            }
            if (excludeMover?.Invoke(mover) == true) { if (tw) Te(key, MH, TraceOutcome.Never, "MoverExcluded", detail: $"mover plugin {mover}"); continue; }
            var prevBase = ArmBase(key, mover, closure);
            if (HostGates(key, prev, prevIndex, win, change, mover, prevBase, WinnerBase(key), viaParent, closure, skips, tw) is { } host) list.Add(host);
        }
        return list;
    }

    /// <summary>The host gates every changed host passes (type, runtime state in the arm without the change, box, solid collision,
    /// size), shared by <see cref="MovedHosts"/> and <see cref="ReshapedHost"/>; null, counted, when one fails.</summary>
    MovedHost? HostGates(FormKey key, Snap prev, int prevIndex, Snap win, HostChange change, int mover, FormKey prevBase, FormKey winBase,
                         bool viaParent, IReadOnlyList<HashSet<int>> closure, ContactSkips skips, bool tw)
    {
        const string MH = TraceRole.MovedHost;
        if (prevBase.IsNull) { if (tw) Te(key, MH, TraceOutcome.Never, "NoArmBase"); return null; }
        if (!IsHostType(prevBase))
        {
            bool nb = IsBodiless(prevBase);
            if (nb) skips.Bodiless(BodilessType(prevBase), host: true);
            if (tw) Te(key, MH, TraceOutcome.Never, nb ? "NoModel" + BodilessType(prevBase) : "NotHostType", detail: $"base {prevBase}");
            return null;
        }
        var armEn = ArmEnable(key, mover, closure);
        if (!armEn.Resolved) { skips.HostEnableUnresolved++; if (tw) Te(key, MH, TraceOutcome.Unjudgeable, "EnableChainUnresolved"); return null; }
        if (!armEn.Enabled) { skips.HostRuntimeDisabled++; if (tw) Te(key, MH, TraceOutcome.SetAside, "RuntimeDisabledInArm"); return null; }   // it did not exist before either
        var box = WorldBox(prevBase, prev);
        if (box.IsEmpty)
        {
            if (Summary(prevBase) is { NoEligibleSurface: true })
            {
                skips.HostNoEligibleSurface++;
                if (tw) Te(key, MH, TraceOutcome.SetAside, "NoEligibleSurface");
            }
            else
            {
                skips.HostNoGeometry++;
                if (tw) Te(key, MH, TraceOutcome.Unjudgeable, "NoGeometry");
            }
            return null;
        }
        if (Summary(prevBase) is not { CanHost: true }) { skips.HostNoCollision++; if (tw) Te(key, MH, TraceOutcome.SetAside, "NoSolidCollision"); return null; }
        float dim = MaxDim(box);
        if (dim > MaxHostDim) { skips.HostVolume++; if (tw) Te(key, MH, TraceOutcome.SetAside, "VolumeScale", values: Tv("maxDim", dim, "limit", MaxHostDim)); return null; }
        if (dim < MinHostDim) { skips.HostTooSmall++; if (tw) Te(key, MH, TraceOutcome.SetAside, "TooSmallToHost", values: Tv("maxDim", dim, "limit", MinHostDim)); return null; }
        if (tw) Te(key, MH, TraceOutcome.Entered, change.ToString(), detail: $"mover plugin {mover}{(viaParent ? ", through its enable parent" : "")}");
        return new MovedHost(key, prev, prevIndex, win, change, mover, prevBase, winBase, viaParent);
    }

    /// <summary>A host at its winning placement whose arm without a change has it with <paramref name="authoringBase"/> (the base
    /// whose geometry is the mesh that wins without a folder, or its own base when the dependent is the reshaped side); the
    /// <paramref name="mover"/> is a plugin index no closure holds, so every other arm is the winner's. Null when the host is
    /// deleted or absent under the winner, or fails a host gate.</summary>
    public MovedHost? ReshapedHost(FormKey key, FormKey authoringBase, int mover, IReadOnlyList<HashSet<int>> closure, ContactSkips skips)
    {
        if (Index.History.Of(key) is not { Count: > 0 } snaps) return null;
        var win = snaps[^1];
        if (win.Deleted || Index.IsDeletedNow(key) || WinnerEnable(key) is not { Resolved: true, Enabled: true }) return null;
        return HostGates(key, win, snaps.Count - 1, win, HostChange.Reshaped, mover, authoringBase, WinnerBase(key), false, closure, skips, Tw(key));
    }

    /// <summary>The dependent's base in the authoring arm when it is not the arm without the host's mover: the folder rule's
    /// reshaped dependent, whose authoring base reads the mesh that wins without the folder. Null keeps <see cref="ArmBase"/>.</summary>
    public Func<FormKey, FormKey?>? DependentAuthoringBase { get; set; }

    /// <summary>The folder rule's pass only: the dependents a judged host considers (null: every one). Set and cleared by that
    /// single-threaded pass.</summary>
    public Func<FormKey, bool>? DependentFilter { get; set; }

    // ---- the two hashes ----------------------------------------------------------------------------

    /// <summary>Every dependent-typed reference at every undeleted snap, hashed by that snap's world box — the authoring
    /// arm's population (which snap applies, and whether the reference EXISTS at runtime in that arm, is decided per
    /// host by its mover in <see cref="Judge"/>; a flag-disabled snap is hashed too, because its parent may enable it).</summary>
    public BoxHash<(FormKey Key, int Snap)> DependentSnaps(ContactSkips skips)
    {
        var h = new BoxHash<(FormKey, int)>();
        _maxDependentRadiusW = 0;
        _dependentRadiusBySpace.Clear();
        int seenRefs = 0;
        foreach (var (key, snaps) in Index.History.Refs)
        {
            if (StageProbe is not null && ++seenRefs % 10_000 == 0) StageProbe("dependents hashing", seenRefs);
            // Trace: one role-level event per key, decided at the LAST snap (the snap the coverage counters count), with the
            // number of snaps hashed in the detail — the authoring arm may still judge an earlier one.
            bool tw = Tw(key);
            int hashed = 0;
            string lastOutcome = TraceOutcome.Entered, lastRule = "Hashed"; IReadOnlyDictionary<string, double>? lastValues = null;
            for (int i = 0; i < snaps.Count; i++)
            {
                var s = snaps[i];
                bool last = i == snaps.Count - 1;
                if (s.Deleted) { if (last) (lastOutcome, lastRule) = (TraceOutcome.Never, "DeletedSnap"); continue; }
                var b = BaseAt(key, s.Plugin);
                if (!IsDependentType(b))
                {
                    if (last) { bool nb = IsBodiless(b); if (nb) skips.Bodiless(BodilessType(b), host: false); (lastOutcome, lastRule) = (TraceOutcome.Never, nb ? "NoModel" + BodilessType(b) : "NotDependentType"); }
                    continue;
                }
                var box = WorldBox(b, s);
                if (box.IsEmpty)
                {
                    if (!last) continue;
                    if (Summary(b) is { NoEligibleSurface: true })
                    {
                        skips.DepNoEligibleSurface++;
                        (lastOutcome, lastRule) = (TraceOutcome.SetAside, "NoEligibleSurface");
                    }
                    else
                    {
                        skips.DepNoGeometry++;
                        (lastOutcome, lastRule) = (TraceOutcome.Unjudgeable, "NoGeometry");
                    }
                    continue;
                }
                if (MaxDim(box) > MaxDependentDim)
                {
                    if (last) { skips.DepVolume++; (lastOutcome, lastRule) = (TraceOutcome.SetAside, "OverDependentSize"); if (tw) lastValues = Tv("maxDim", MaxDim(box), "limit", MaxDependentDim); }
                    continue;
                }
                h.Add(s.Space, box, (key, i));
                float pad = DepPadW(b, s);
                _maxDependentRadiusW = MathF.Max(_maxDependentRadiusW, pad);
                _dependentRadiusBySpace[s.Space] = MathF.Max(_dependentRadiusBySpace.GetValueOrDefault(s.Space), pad);
                hashed++;
            }
            if (tw) Te(key, TraceRole.Dependent, lastOutcome, lastRule, values: lastValues, detail: $"{hashed} of {snaps.Count} snap(s) hashed");
        }
        return h;
    }

    /// <summary>Query the already complete dependent index with the actual old/new seed bodies. This discovers
    /// replacement-support questions, not just observed contacts. Every affected dependent is later judged with
    /// every relevant moved host and the existing complete winner-host index. No falling-body simulation is implied.</summary>
    public ContactDependencyDomain AffectedDependents(IEnumerable<(FormKey Base, Snap Pose)> seedPoses,
        BoxHash<(FormKey Key, int Snap)> dependents, Func<FormKey, bool>? assetCounterfactualUnknown = null)
    {
        var affected = new HashSet<FormKey>(); var wide = new HashSet<FormKey>(); bool whole = false; int queries = 0;
        var poses = seedPoses.Distinct().ToList();
        var seedSpaces = LocalQueryOrder && poses.All(p => !p.Pose.Space.IsNull) ? poses.Select(p => p.Pose.Space).ToHashSet() : null;
        void Enlarge(Snap pose) { if (pose.Space.IsNull) whole = true; else wide.Add(pose.Space); }
        // A base-only override adds no placement step. The author's dependent hash can therefore carry
        // the old body while Judge measures the winning body elsewhere. Index only those changed bodies
        // for discovery; do not alter the authoring hash or the full rule's candidate population.
        var changedBodies = new BoxHash<FormKey>();
        float dependentRadius = _maxDependentRadiusW;
        var localRadius = new Dictionary<FormKey, float>(_dependentRadiusBySpace);
        foreach (var (key, changes) in Index.BaseChanges)
        {
            if (changes.Count < 2 || Index.History.Of(key) is not { Count: > 0 } snaps) continue;
            var pose = snaps[^1]; var body = WinnerBase(key);
            if (seedSpaces is not null && !seedSpaces.Contains(pose.Space)) continue;
            if (body == BaseAt(key, pose.Plugin)) continue;
            var box = WorldBox(body, pose); float radius = DepPadW(body, pose);
            if (box.IsEmpty || !Finite(box) || !float.IsFinite(radius)
                || !changedBodies.WithinWorkBudget(box, 0, 4_096)) { affected.Add(key); continue; }
            changedBodies.Add(pose.Space, box, key);
            dependentRadius = MathF.Max(dependentRadius, radius);
            localRadius[pose.Space] = MathF.Max(localRadius.GetValueOrDefault(pose.Space), radius);
        }
        static bool Finite(Aabb box) => float.IsFinite(box.Min.X) && float.IsFinite(box.Min.Y) && float.IsFinite(box.Min.Z)
            && float.IsFinite(box.Max.X) && float.IsFinite(box.Max.Y) && float.IsFinite(box.Max.Z);
        foreach (var (body, pose) in poses)
        {
            if (!Index.BaseInfo.ContainsKey(body)) { Enlarge(pose); continue; }
            if (!IsPhysicalType(body)) continue;
            if (assetCounterfactualUnknown?.Invoke(body) == true) { Enlarge(pose); continue; }
            var box = WorldBox(body, pose);
            float radius = LocalQueryOrder ? localRadius.GetValueOrDefault(pose.Space) : dependentRadius;
            float reach = MathF.Max(Reach, BoxBand + (ReadRadius ? HostPadOf(body, pose) + radius : 0));
            if (box.IsEmpty || !float.IsFinite(reach) || !Finite(box) || !dependents.WithinWorkBudget(box, reach, 65_536))
            { Enlarge(pose); continue; }
            queries++;
            foreach (var d in dependents.Near(pose.Space, box, reach)) affected.Add(d.Item.Key);
            foreach (var d in changedBodies.Near(pose.Space, box, reach)) affected.Add(d.Item);
        }
        return new(affected, wide, whole, queries);
    }

    /// <summary>Every physical reference (host- or dependent-typed, ANY size — R3) that CAN HOLD something — solid
    /// collision — at its winning placement, undeleted and enabled at runtime under the winner: the winner arm's
    /// population. A reference whose enable chain cannot be followed is left out and counted.</summary>
    public BoxHash<FormKey> PhysicalWinners(Func<Snap, bool>? inScope = null, ContactSkips? skips = null)
    {
        var h = new BoxHash<FormKey>();
        const string W = TraceRole.WinnerArm;
        int seenRefs = 0;
        foreach (var (key, snaps) in Index.History.Refs)
        {
            if (StageProbe is not null && ++seenRefs % 10_000 == 0) StageProbe("winner arm hashing", seenRefs);
            bool tw = Tw(key);
            var s = snaps[^1];
            if (s.Deleted || Index.IsDeletedNow(key)) { if (tw) Te(key, W, TraceOutcome.Never, "DeletedNow"); continue; }
            if (inScope is not null && !inScope(s)) { if (tw) Te(key, W, TraceOutcome.Never, "OutOfScope"); continue; }
            var b = WinnerBase(key);
            if (!IsPhysicalType(b) || Summary(b) is not { CanHost: true }) { if (tw) Te(key, W, TraceOutcome.Never, "NotPhysicalCanHost"); continue; }
            var en = WinnerEnable(key);
            if (!en.Resolved) { if (skips is not null) skips.WinnerEnableUnresolved++; if (tw) Te(key, W, TraceOutcome.Unjudgeable, "EnableChainUnresolved"); continue; }
            if (!en.Enabled) { if (skips is not null) skips.WinnerRuntimeDisabled++; if (tw) Te(key, W, TraceOutcome.SetAside, "RuntimeDisabled"); continue; }
            var box = WorldBox(b, s);
            if (box.IsEmpty) { if (tw) Te(key, W, TraceOutcome.Never, "NoWinnerBox"); continue; }
            if (tw) Te(key, W, TraceOutcome.Entered, "Hashed", detail: "winner arm");
            h.Add(s.Space, box, key); HostPadW(b, s);
        }
        return h;
    }

    /// <summary>The winner arm's placement of a reference: its winning snap when undeleted and enabled at runtime, else null.</summary>
    public (Snap Snap, int SnapIndex)? WinnerPlacement(FormKey key)
    {
        var snaps = Index.History.Of(key);
        if (snaps is null || snaps.Count == 0) return null;
        var w = snaps[^1];
        if (w.Deleted || Index.IsDeletedNow(key)) return null;
        var en = WinnerEnable(key);
        if (en.Resolved && !en.Enabled) return null;
        return (w, snaps.Count - 1);
    }

    /// <summary>Every physical reference at its placement in the arm WITHOUT a given mover side — the last snap not by
    /// the mover or a plugin downstream of it, enabled at runtime there. For a labelled-mover check (USSEP before vs after).</summary>
    public BoxHash<FormKey> PhysicalWithout(int mover, IReadOnlyList<HashSet<int>> closure, Func<Snap, bool>? inScope, out Dictionary<FormKey, int> snapIndex,
                                            ContactSkips? skips = null)
    {
        var h = new BoxHash<FormKey>();
        snapIndex = new Dictionary<FormKey, int>();
        const string W = TraceRole.WinnerArm; const string Arm = "arm without the labelled mover";
        foreach (var (key, snaps) in Index.History.Refs)
        {
            bool tw = Tw(key);
            int i = AuthoringSnapIndex(snaps, mover, closure);
            if (i < 0) { if (tw) Te(key, W, TraceOutcome.Never, "IntroducedByMover", detail: Arm); continue; }
            var s = snaps[i];
            if (s.Deleted) { if (tw) Te(key, W, TraceOutcome.Never, "DeletedSnap", detail: Arm); continue; }
            if (inScope is not null && !inScope(s)) { if (tw) Te(key, W, TraceOutcome.Never, "OutOfScope", detail: Arm); continue; }
            var b = ArmBase(key, mover, closure);
            if (b.IsNull || !IsPhysicalType(b) || Summary(b) is not { CanHost: true }) { if (tw) Te(key, W, TraceOutcome.Never, "NotPhysicalCanHost", detail: Arm); continue; }
            var en = ArmEnable(key, mover, closure);
            if (!en.Resolved) { if (skips is not null) skips.WinnerEnableUnresolved++; if (tw) Te(key, W, TraceOutcome.Unjudgeable, "EnableChainUnresolved", detail: Arm); continue; }
            if (!en.Enabled) { if (skips is not null) skips.WinnerRuntimeDisabled++; if (tw) Te(key, W, TraceOutcome.SetAside, "RuntimeDisabled", detail: Arm); continue; }
            var box = WorldBox(b, s);
            if (box.IsEmpty) { if (tw) Te(key, W, TraceOutcome.Never, "NoWinnerBox", detail: Arm); continue; }
            if (tw) Te(key, W, TraceOutcome.Entered, "Hashed", detail: Arm);
            h.Add(s.Space, box, key); HostPadW(b, s);
            snapIndex[key] = i;
        }
        return h;
    }

    /// <summary>The index of a reference's snap in the order without <paramref name="mover"/>'s side: the last one whose
    /// plugin is neither the mover nor downstream of it. −1 when every snap is the mover's side (it introduced the ref).
    /// The body moved to <see cref="PlacementHistory.AuthoringSnapIndex"/> in Q27 (the enable arms ask it too); this
    /// forwards, so every caller here is unchanged.</summary>
    public static int AuthoringSnapIndex(IReadOnlyList<Snap> snaps, int mover, IReadOnlyList<HashSet<int>> closure)
        => PlacementHistory.AuthoringSnapIndex(snaps, mover, closure);

    // ---- the best contact of one dependent against a population ------------------------------------

    /// <summary>The dependent's best contact against everything in <paramref name="hash"/> (itself excluded) whose box
    /// is within the box band: a contact that touches by the rule before one that does not (<see cref="Better"/>), then the
    /// deepest penetration if any penetrates, else the least distance. Null when nothing is
    /// within the band, or the dependent has no soup. <paramref name="placementOf"/> gives each neighbour's snap in this
    /// arm; <paramref name="baseOf"/> its base then. The against-ref of the best contact is the one the reported depth
    /// was measured against, and the arm carries how wide that ref is along the contact normal (R4).
    /// <para><paramref name="preexistingDepth"/> (the differential Sunk rule, opt-in; <see cref="Judge"/> passes it): for a neighbour
    /// the dependent penetrates deeper than ε, how deep the dependent already sat in that same reference in the authoring arm
    /// (0 when it did not exist there or did not overlap). Neighbours are then ranked by NEW depth (penetration minus that), so a
    /// deep authored overlap cannot mask a shallower new one. A neighbour whose new depth is within ε is a PRE-EXISTING overlap:
    /// it is chosen only when nothing else touches within ε, and the result then says so (<see cref="ArmContact.PreexistingOnly"/>).
    /// Without the function the selection is exactly the one before the rule.</para></summary>
    public ArmContact? BestContact(FormKey depKey, int depSnapIndex, FormKey depBase, Snap depSnap, Aabb depBox,
                                   BoxHash<FormKey> hash, Func<FormKey, (Snap Snap, int SnapIndex)?> placementOf, Func<FormKey, int, FormKey> baseOf,
                                   out int neighboursTested, Func<FormKey, float>? preexistingDepth = null,
                                   Func<FormKey, DirectionalCoverageResult, CoverageInputs, AuthoredCoverageReading>? authoredCoverage = null,
                                   bool coverageMaySelect = true, IReadOnlyDictionary<FormKey, ItemSupportBox>? supports = null)
    {
        var tm = ActiveTimer;
        var e = tm is null ? null : _thread.Value!.JudgeDepth > 0 ? tm.BestInJudge : tm.Best;
        long wall0 = 0;
        if (e is not null) { e.Calls++; e.Stamp = wall0 = ContactTimer.Now(); }
        neighboursTested = 0;
        var soup = DepSoup(depKey, depSnapIndex, depBase, depSnap);
        if (e is not null) e.Lap(ref e.DepSoupTicks);
        if (soup is null) { if (e is not null) { e.SoupNulls++; e.WallTicks += ContactTimer.Now() - wall0; } return null; }
        var depGeom = Summary(depBase)!;
        bool fixedDep = MotionOf(depBase) == DependentMotion.Fixed;
        ArmContact? best = null; float bestRank = 0f;          // the best contact that is not a pre-existing overlap, ranked by new depth
        ArmContact? bestPre = null;                            // the deepest pre-existing overlap
        List<(FormKey, float, float)>? deep = null;            // diagnostic: every neighbour deeper than ε and its authored depth
        ArmContact? bestCover = null, incompleteCover = null;
        List<CoverageNeighbour>? covers = null;
        bool readCover = ReadRadius && preexistingDepth is not null && authoredCoverage is not null && depBox.Size.Z <= Epsilon;
        float bestRaw = float.PositiveInfinity; FormKey rawAgainst = default;
        float depPad = DepPadW(depBase, depSnap);
        if (e is not null) e.Lap(ref e.OtherTicks);
        float normalBand = BoxBand + depPad + (ReadRadius ? HostReachNow : 0f);
        var candidates = supports is { Count: > 0 } && IsCollisionItem(depBase)
            ? SupportNeighbours(hash, depSnap.Space, depBox, normalBand, BoxBand + ItemPad(depBase, depSnap), supports)
            : Neighbours(hash, depSnap.Space, depBox, normalBand);
        foreach (var (nKey, nBox, _) in candidates)
        {
            if (e is not null) { e.Lap(ref e.BroadTicks); e.Neighbours++; }
            if (nKey == depKey) { if (e is not null) e.SelfSkips++; continue; }
            var npq = placementOf(nKey);
            if (e is not null) e.Lap(ref e.PlacementOfTicks);
            if (npq is not { } np) { if (e is not null) e.PlacementNulls++; continue; }
            var nBase = baseOf(nKey, np.Snap.Plugin);
            if (e is not null) e.Lap(ref e.BaseOfTicks);
            if (fixedDep && MotionOf(nBase) == DependentMotion.Movable) continue;   // loose clutter holds up no fixture
            if (supports is not null && supports.TryGetValue(nKey, out var box))
            {
                // Allow replacement support only. Side contacts and penetration cannot establish a new role.
                var support = PairContact(depKey, depSnapIndex, depBase, depSnap, nKey, np.SnapIndex, nBase, np.Snap, support: box);
                if (support is null) continue;
                neighboursTested++;
                var hit = support.Contact;
                if (!SupportsItem(hit)) continue;
                if (hit.Distance < bestRaw) { bestRaw = hit.Distance; rawAgainst = nKey; }
                if (best is null || Better(hit.EffectivePenetration, hit.FacingDistance, bestRank, best.Contact.FacingDistance, Epsilon))
                {
                    best = support;
                    bestRank = hit.EffectivePenetration;
                }
                continue;
            }
            if (ReadRadius && SpatialOverlap.BoxDistance(depBox, nBox) > BoxBand + depPad + HostPadW(nBase, np.Snap)) { if (e is not null) { e.Lap(ref e.OtherTicks); e.RadiusRejects++; } continue; }
            if (e is not null) e.Lap(ref e.OtherTicks);
            var grid = HostGrid(nKey, np.SnapIndex, nBase, np.Snap);
            if (e is not null) e.Lap(ref e.HostGridTicks);
            if (grid is null) { if (e is not null) e.GridNulls++; continue; }
            neighboursTested++;
            var (c, coreGap) = Measure(soup, grid, depKey, depSnapIndex, depBase, depSnap, nKey, np.SnapIndex, nBase, np.Snap, false, e);
            if (c.Distance < bestRaw) { bestRaw = c.Distance; rawAgainst = nKey; }
            float pen = c.EffectivePenetration, pre = 0f;
            float pd;
            if (preexistingDepth is not null && pen > Epsilon)
            {
                if (e is not null) e.Lap(ref e.OtherTicks);
                pd = preexistingDepth(nKey);
                if (e is not null) { e.Lap(ref e.PreexistingTicks); e.PreexistingCalls++; }
            }
            else pd = float.NaN;
            if (pd > 0f) pre = pd;
            if (!float.IsNaN(pd)) (deep ??= new()).Add((nKey, pen, pd));
            float rank = pen - pre;
            bool isPre = pre > 0f && rank <= Epsilon;
            var hg = Summary(nBase)!;
            if (e is not null) e.Lap(ref e.OtherTicks);
            float extent;
            if (c.Normal.LengthSquared() > 1e-12f)
            {
                extent = grid.ExtentAlong(Vector3.Normalize(c.Normal));
                if (e is not null) { e.Lap(ref e.ExtentTicks); e.ExtentCalls++; }
            }
            else extent = MaxDim(nBox);
            var arm = new ArmContact(c, nKey, depGeom.DepSrc, hg.HostSrc, extent, MaxDim(nBox)) { CoreGap = coreGap, PreexistingDepth = pre, PreexistingOnly = isPre };
            bool plausible = false;
            if (readCover)
            {
                if (e is not null) e.Lap(ref e.OtherTicks);
                plausible = PlausibleShallowCover(depBox, grid, Epsilon, SupportCos);
                if (e is not null) { e.Lap(ref e.CoverPlausibleTicks); e.CoverPlausibleCalls++; }
            }
            if (readCover && plausible)
            {
                var input = new CoverageInputs(depBase, nBase, depGeom.DepSrc, hg.HostSrc,
                    depSnap, np.Snap, WinnerEnable(depKey), WinnerEnable(nKey), soup, grid, Vector3.UnitZ, Epsilon, SupportCos);
                if (e is not null) e.Lap(ref e.OtherTicks);
                var cover = DirectionalCoverage.Measure(soup, grid, input.Direction, input.MaxGap, input.FaceCos,
                    input.MaxTrianglePairs, input.MaxPieces, input.Tolerance);
                if (e is not null) { e.Lap(ref e.CoverMeasureTicks); e.CoverMeasureCalls++; }
                AuthoredCoverageReading? reading = null;
                if (WholeCover(cover) || !cover.Complete || cover.FullCoverReading == "numerically_uncertain")
                {
                    if (e is not null) e.Lap(ref e.OtherTicks);
                    reading = authoredCoverage!(nKey, cover, input);
                    if (e is not null) { e.Lap(ref e.CoverAuthoredTicks); e.CoverAuthoredCalls++; }
                }
                var authored = reading?.Result;
                CoverageInputComparison? comparison = null;
                if (reading is not null)
                {
                    if (e is not null) e.Lap(ref e.OtherTicks);
                    comparison = !cover.Complete ? CoverageInputComparison.Unknown("winner_coverage_incomplete: " + cover.RefusalReason)
                        : !reading.Result.Complete ? CoverageInputComparison.Unknown("authored_coverage_incomplete: " + reading.Result.RefusalReason)
                        : reading.KnownAbsence is not null ? new("different", reading.KnownAbsence, 0)
                        : CoverageInputComparisonReader.CompareExact(input, reading.Inputs);
                    if (e is not null) { e.Lap(ref e.CoverCompareTicks); e.CoverCompareCalls++; }
                }
                bool unchanged = cover.Complete && authored is { Complete: true } && comparison?.ExactlyEqual == true;
                (covers ??= new()).Add(new(nKey, cover, authored) { InputComparison = comparison });
                var witness = arm with { Coverage = cover, AuthoredCoverage = authored, CoverageInputsExactlyUnchanged = unchanged };
                // Exact complete input identity proves no differential change. Positive remainders and absolute
                // uncertainty stay in the raw readings; incomplete/missing work is never forgiven by this flag.
                if (!unchanged)
                {
                    bool uncertain = !cover.Complete || cover.FullCoverReading == "numerically_uncertain"
                        || authored is { Complete: false } || authored?.FullCoverReading == "numerically_uncertain";
                    if (uncertain) incompleteCover ??= witness;
                    else if (WholeCover(cover) && authored is not null && !WholeCover(authored)
                        && (bestCover is null || cover.MaxGap > bestCover.Coverage!.MaxGap)) bestCover = witness;
                }
            }
            if (isPre ? bestPre is not null && pen <= bestPre.Contact.EffectivePenetration
                      : best is not null && !Better(rank, c.FacingDistance, bestRank, best.Contact.FacingDistance, Epsilon)) continue;
            if (isPre) bestPre = arm; else { best = arm; bestRank = rank; }
            if (e is not null) e.Lap(ref e.OtherTicks);
        }
        if (e is not null) e.Lap(ref e.BroadTicks);
        var chosen = best is not null && bestRank > Epsilon ? best
                   : (coverageMaySelect ? bestCover ?? incompleteCover : null) ?? ChooseContact(best, bestRank, bestPre, Epsilon);
        var result = chosen is null ? null : chosen with { RawDistance = bestRaw, RawAgainst = rawAgainst, DeepNeighbours = deep, CoverageNeighbours = covers };
        if (e is not null) { e.Lap(ref e.OtherTicks); e.WallTicks += ContactTimer.Now() - wall0; }
        return result;
    }

    static DetectorModel.CoverageFacts? CoverFacts(DirectionalCoverageResult? c) => c is null ? null
        : new(c.ProjectedArea, c.CoveredArea, c.UncoveredArea, c.MinGap, c.MaxGap, c.Complete,
            c.RefusalReason, c.FullCoverReading, c.UncertaintyReason);

    static bool WholeCover(DirectionalCoverageResult c) => c.Complete && c.ProjectedArea > 0
        && c.FullCoverReading == "nominal_whole_cover" && c.UncoveredArea == 0;

    static bool PlausibleShallowCover(Aabb dep, TriangleGrid host, float gap, float faceCos)
    {
        for (int i = 0; i < host.TriangleCount; i++)
        {
            if (host.UnitNormal(i).Z < faceCos) continue;
            var b = host.BoundsOf(i);
            if (b.Max.X < dep.Min.X || b.Min.X > dep.Max.X || b.Max.Y < dep.Min.Y || b.Min.Y > dep.Max.Y) continue;
            if (b.Max.Z > dep.Min.Z && b.Min.Z <= dep.Max.Z + gap) return true;
        }
        return false;
    }

    /// <summary>The differential selection's last step: a pre-existing overlap (<paramref name="bestPre"/>) stands as the contact only
    /// when the best other contact (<paramref name="best"/>, its new depth <paramref name="bestRank"/>) neither sinks nor touches.</summary>
    public static ArmContact? ChooseContact(ArmContact? best, float bestRank, ArmContact? bestPre, float epsilon)
    {
        // "Touches" exactly as the rule reads it: a new depth over ε (Sunk) or a facing gap within ε (ReSupported). A contact that only
        // grazes (0 < depth <= ε) with a facing gap over ε reads Stranded/Orphaned, so it must not displace a pre-existing overlap.
        bool bestTouches = best is not null && Touches(bestRank, best.Contact.FacingDistance, epsilon);
        return bestPre is not null && !bestTouches ? bestPre : best;
    }

    /// <summary>Whether a contact touches by the rule (<see cref="DetectorModel.PlacementContact"/>): a new depth over ε (Sunk) or a
    /// facing gap within ε (ReSupported). A graze, 0 &lt; depth &lt;= ε with a facing gap over ε, does not.</summary>
    public static bool Touches(float depth, float facing, float epsilon) => depth > epsilon || facing <= epsilon;

    /// <summary>The ranking of two plain contacts (A replaces B when true). A contact that touches by the rule beats one that does
    /// not, so a graze into a neighbour can never stand in for a contact that holds the dependent; among contacts on the same side
    /// of that line, depth first (new depth under the differential rule, raw penetration otherwise), then the facing gap.</summary>
    public static bool Better(float depthA, float facingA, float depthB, float facingB, float epsilon)
    {
        bool ta = Touches(depthA, facingA, epsilon), tb = Touches(depthB, facingB, epsilon);
        if (ta != tb) return ta;
        if (depthA > 0f || depthB > 0f) return depthA > depthB;
        return facingA < facingB;
    }

    /// <summary>One dependent against one host in one arm. <paramref name="anySurface"/>: let a render-only mesh stand as
    /// the surface under test (labelled 'r' on the row) — for the overlap ranker, which asks whether two surfaces meet,
    /// never for the rule, where a host must be able to hold something.</summary>
    public ArmContact? PairContact(FormKey depKey, int depSnapIndex, FormKey depBase, Snap depSnap,
                                   FormKey hostKey, int hostSnapIndex, FormKey hostBase, Snap hostSnap, bool anySurface = false,
                                   ItemSupportBox? support = null)
    {
        if (support is not null)
        {
            if (support.Reference != hostKey || support.Base != hostBase || support.Pose != hostSnap ||
                !IsCollisionItem(depBase) || DepSoup(depKey, depSnapIndex, depBase, depSnap) is not { } item) return null;
            // Keep these twelve triangles out of the mesh grids and pair memo, even for a shared base.
            var world = SpatialOverlap.TransformSoup(BoxSoup(support.Model), hostSnap.Pos, hostSnap.Rot, hostSnap.Scale);
            var surface = TriangleGrid.BuildAdaptive(world, targetBucketApproxBytes: GridBucketTarget);
            var hit = SpatialOverlap.Contact(item, surface, Reach, NearBand);
            // The core of Riften apple 0DB267 clears two tops by over four units. It stays on either
            // when released. Measure the facing gap over just the finite top, using
            // the item's grown collision. A nearby side or bottom cannot supply this gap.
            // Keep penetration against the closed box on the core, as in MeasureOnce.
            if (SupportReadErrors.ContainsKey(depBase)) return null;
            var outer = item;
            if (ItemPad(depBase, depSnap) > 0f)
            {
                var local = GeomOf(depBase)?.DepShell ?? ItemShell?.Invoke(depBase);
                if (local is not { TriangleCount: > 0 }) return null;
                outer = SpatialOverlap.TransformSoup(local, depSnap.Pos, depSnap.Rot, depSnap.Scale);
            }
            // The second pair of triangles in BoxSoup is the upward face.
            var top = TriangleGrid.BuildAdaptive(new TriangleSoup(world.Vertices, world.Indices[6..12]), targetBucketApproxBytes: GridBucketTarget);
            float gap = SpatialOverlap.ContactFacing(outer, top, Reach, NearBand, default, null);
            float coreTopGap = ReferenceEquals(outer, item) ? gap : SpatialOverlap.ContactFacing(item, top, Reach, NearBand, default, null);
            var reading = hit with { FacingDistance = gap, Normal = gap < Reach ? Vector3.UnitZ : Vector3.Zero };
            return new ArmContact(reading, hostKey, 'c', 'c', surface.ExtentAlong(Vector3.UnitZ),
                RawDistance: hit.Distance, RawAgainst: hostKey) { CoreGap = coreTopGap };
        }
        var tm = ActiveTimer;
        var e = tm is null ? null : _thread.Value!.JudgeDepth > 0 ? tm.PairInJudge : tm.Pair;
        long wall0 = 0;
        if (e is not null) { e.Calls++; e.Stamp = wall0 = ContactTimer.Now(); }
        var soup = DepSoup(depKey, depSnapIndex, depBase, depSnap);
        if (e is not null) e.Lap(ref e.DepSoupTicks);
        var grid = HostGrid(hostKey, hostSnapIndex, hostBase, hostSnap, anySurface);
        if (e is not null) e.Lap(ref e.HostGridTicks);
        if (soup is null || grid is null)
        {
            if (e is not null) { if (soup is null) e.SoupNulls++; else e.GridNulls++; e.WallTicks += ContactTimer.Now() - wall0; }
            return null;
        }
        var (c, coreGap) = Measure(soup, grid, depKey, depSnapIndex, depBase, depSnap, hostKey, hostSnapIndex, hostBase, hostSnap, anySurface, e);
        if (e is not null) e.Lap(ref e.OtherTicks);
        float extent;
        if (c.Normal.LengthSquared() > 1e-12f)
        {
            extent = grid.ExtentAlong(Vector3.Normalize(c.Normal));
            if (e is not null) { e.Lap(ref e.ExtentTicks); e.ExtentCalls++; }
        }
        else extent = float.NaN;
        var result = new ArmContact(c, hostKey, Summary(depBase)!.DepSrc, Summary(hostBase)!.HostSrc, extent, RawDistance: c.Distance, RawAgainst: hostKey) { CoreGap = coreGap };
        if (e is not null) { e.Lap(ref e.OtherTicks); e.WallTicks += ContactTimer.Now() - wall0; }
        return result;
    }

    // ---- the ground, and the wider look round one object ------------------------------------------------

    /// <summary>The outdoor ground the order loads under a body placed in a worldspace: how far the body's lowest point over it clears it
    /// (negative: in it; +∞: no ground there), or why it could not be read.</summary>
    public readonly record struct GroundReading(float Clearance, string? Unread = null);

    /// <summary>The caller's ground reader (a world-space body in a worldspace), or null when the run reads no ground. The terrain
    /// reader owns the measurement (TerrainContactIndex.WinningGround).</summary>
    public Func<FormKey, TriangleSoup, GroundReading>? Ground { get; set; }

    /// <summary>The ground under a reference at a placement; null indoors, without a reader, or with no body.</summary>
    public GroundReading? GroundUnder(FormKey key, int snapIndex, FormKey baseKey, Snap snap)
        => snap.Interior || Ground is null || DepSoup(key, snapIndex, baseKey, snap) is not { } body ? null : Ground(snap.Worldspace, body);

    /// <summary>The nearest measured thing to a reference as the order loads it, looking out to <see cref="Reach"/> (the verdict itself
    /// reads only <see cref="BoxBand"/> round the box), and whether anything measured lies beneath it within that reach. Loose things
    /// count beneath, and <paramref name="hash"/> holds only references with solid collision.</summary>
    public (float? Nearest, FormKey? By, bool Beneath) LookRound(FormKey key, BoxHash<FormKey> hash)
    {
        var snaps = Index.History.Of(key)!;
        var s = snaps[^1]; var b = WinnerBase(key);
        var box = WorldBox(b, s);
        if (DepSoup(key, snaps.Count - 1, b, s) is not { } body) return (null, null, false);
        float? nearest = null; FormKey? by = null; bool beneath = false, fixedDep = MotionOf(b) == DependentMotion.Fixed;
        if (GroundUnder(key, snaps.Count - 1, b, s) is { Unread: null } g && g.Clearance <= Reach) { nearest = MathF.Max(0f, g.Clearance); beneath = true; }
        foreach (var (n, nBox, boxGap) in hash.Near(s.Space, box, Reach))
        {
            if (n == key || WinnerPlacement(n) is not { } np) continue;
            if (fixedDep && MotionOf(WinnerBase(n)) == DependentMotion.Movable) continue;   // as the verdict: loose clutter holds up no fixture
            bool under = !beneath && nBox.Min.Z < box.Min.Z && nBox.Max.X >= box.Min.X && nBox.Min.X <= box.Max.X && nBox.Max.Y >= box.Min.Y && nBox.Min.Y <= box.Max.Y;
            if (!under && nearest is { } have && boxGap >= have) continue;
            if (HostGrid(n, np.SnapIndex, WinnerBase(n), np.Snap) is not { } grid) continue;
            if (under)
            {
                // only the triangles under the body's own plan box can stop it, so a whole house costs no more than a shelf
                var tri = new List<int>();
                for (int i = 0; i < grid.TriangleCount; i++)
                {
                    var t = grid.BoundsOf(i);
                    if (t.Max.X >= box.Min.X && t.Min.X <= box.Max.X && t.Max.Y >= box.Min.Y && t.Min.Y <= box.Max.Y && t.Min.Z <= box.Max.Z) tri.Add(i);
                }
                if (tri.Count > 0)
                {
                    var v = new Vector3[tri.Count * 3];
                    for (int i = 0; i < tri.Count; i++) (v[i * 3], v[i * 3 + 1], v[i * 3 + 2]) = grid.GetTriangle(tri[i]);
                    var drop = PhysicsReach.Contact(body, new TriangleSoup(v, Enumerable.Range(0, v.Length).ToArray()));
                    beneath = drop.Held || drop.D is { } d && d <= Reach;
                }
            }
            float gap = SpatialOverlap.Contact(body, grid, Reach, NearBand).FacingDistance;
            if (gap < Reach && (nearest is null || gap < nearest)) { nearest = gap; by = n; }
        }
        return (nearest, by, beneath);
    }

    // ---- judge one host ------------------------------------------------------------------------------

    /// <summary>Every dependent within reach of <paramref name="host"/> in the authoring arm, judged. The authoring arm
    /// is the order without the host's mover: the host at its previous snap, each dependent at its last snap not on the
    /// mover's side — and existing at runtime there (R1). The winner arm tests the dependent against everything physical
    /// near it under the winner.</summary>
    /// <param name="hostReachFloor">this host's value from <see cref="HostReachFloors"/>, for a threaded driver; null reads the running value.</param>
    /// <param name="traceBuffer">collects this host's trace events instead of emitting them, for a driver merging in host order.</param>
    /// <param name="traceCounts">counts this host's trace events by (role, outcome, rule) and keeps none, for a sink in counting mode; wins over <paramref name="traceBuffer"/>.</param>
    public List<ContactRow> Judge(MovedHost host, BoxHash<(FormKey Key, int Snap)> depSnaps, BoxHash<FormKey> winners,
                                  IReadOnlyList<HashSet<int>> closure, ContactSkips skips, bool keepNoRelation = false,
                                  float? hostReachFloor = null, List<TraceEvent>? traceBuffer = null,
                                  Dictionary<(string Role, string Outcome, string Rule), long>? traceCounts = null)
    {
        var tmJ = ActiveTimer;
        long j0 = tmJ is null ? 0 : ContactTimer.Now(), a0 = tmJ?.AccountingTicks ?? 0;
        var st = _thread.Value!;
        st.JudgeDepth++; st.HostReachFloor = hostReachFloor; st.TraceBuffer = traceBuffer; st.TraceCounts = traceCounts;
        try { return JudgeBody(host, depSnaps, winners, closure, skips, keepNoRelation); }
        finally
        {
            st.JudgeDepth--; st.HostReachFloor = null; st.TraceBuffer = null; st.TraceCounts = null;
            if (tmJ is not null) { tmJ.JudgeCalls++; tmJ.JudgeTicks += ContactTimer.Now() - j0 - (tmJ.AccountingTicks - a0); }
        }
    }

    List<ContactRow> JudgeBody(MovedHost host, BoxHash<(FormKey Key, int Snap)> depSnaps, BoxHash<FormKey> winners,
                               IReadOnlyList<HashSet<int>> closure, ContactSkips skips, bool keepNoRelation)
    {
        var rows = new List<ContactRow>();
        var hostBox = WorldBox(host.PrevBase, host.Previous);
        if (hostBox.IsEmpty) return rows;                                        // MovedHosts already counted it
        var hostScale = ScaleOf(hostBox);
        int hostPrevIndex = host.PrevIndex;

        const string DR = TraceRole.Dependent;
        foreach (var ((depKey, si), depBox, _) in depSnaps.Near(host.Previous.Space, hostBox, Reach))
        {
            var snaps = Index.History.Of(depKey)!;
            bool tw = Tw(depKey);
            bool lastSnap = si == snaps.Count - 1;
            if (depKey == host.Key) { if (tw && lastSnap) Te(depKey, DR, TraceOutcome.Never, "SelfPair", host.Key); continue; }
            if (DependentFilter is { } keep && !keep(depKey)) continue;   // the folder rule's pass: only dependents a Blind row can involve
            int ai = AuthoringSnapIndex(snaps, host.Mover, closure);
            if (ai < 0) { if (lastSnap) { skips.DepIntroducedByMover++; if (tw) Te(depKey, DR, TraceOutcome.SetAside, "DepIntroducedByMover", host.Key); } continue; }
            if (ai != si)                                                        // this snap is not the authoring arm's
            {
                // Trace: only when the authoring snap was never hashed (so no other event for this pair can follow).
                if (tw && lastSnap && !HashedAsDependent(depKey, snaps, ai))
                    Te(depKey, DR, TraceOutcome.Never, "NotAuthoringSnap", host.Key, detail: $"authoring snap {ai} was not hashed as a dependent");
                continue;
            }
            var depAuth = snaps[ai];
            if (depAuth.Space != host.Previous.Space) { skips.DepOtherSpace++; if (tw) Te(depKey, DR, TraceOutcome.SetAside, "DepOtherSpace", host.Key); continue; }
            var depArmEn = ArmEnable(depKey, host.Mover, closure);
            if (!depArmEn.Resolved) { skips.DepEnableUnresolved++; if (tw) Te(depKey, DR, TraceOutcome.Unjudgeable, "DepEnableChainUnresolved", host.Key); continue; }
            if (!depArmEn.Enabled) { skips.DepAbsentInArm++; if (tw) Te(depKey, DR, TraceOutcome.SetAside, "DepAbsentInArm", host.Key); continue; }   // never there to rest on anything
            var depBase = DependentAuthoringBase?.Invoke(depKey) ?? ArmBase(depKey, host.Mover, closure);
            if (depBase.IsNull) { skips.DepIntroducedByMover++; if (tw) Te(depKey, DR, TraceOutcome.SetAside, "DepIntroducedByMover", host.Key, detail: "no base in the arm without the mover"); continue; }
            var depArmBox = WorldBox(depBase, depAuth);
            if (depArmBox.IsEmpty) depArmBox = depBox;
            float gap = SpatialOverlap.BoxDistance(depArmBox, hostBox);
            if (gap > BoxBand + DepPadW(depBase, depAuth) + HostPadW(host.PrevBase, host.Previous)) { skips.BoxesApart++; if (tw) Te(depKey, DR, TraceOutcome.SetAside, "BoxesApart", host.Key, Tv("gap", gap, "limit", BoxBand)); continue; }

            var depWin = snaps[^1];
            bool depDeletedNow = Index.IsDeletedNow(depKey);
            var depWinEn = WinnerEnable(depKey);
            bool moverSide = depWin.Plugin == host.Mover || closure[depWin.Plugin].Contains(host.Mover);
            bool rePlacedByMoverSide = ai != snaps.Count - 1 && moverSide;
            bool seen = closure[host.Mover].Contains(depAuth.Plugin) || depAuth.Plugin == host.Mover;
            bool authorAfter = depAuth.Plugin > host.Mover;
            bool touched = Index.Touchers.TryGetValue(depKey, out var tl) && tl.Any(t => t == host.Mover || closure[t].Contains(host.Mover));

            var auth = PairContact(depKey, ai, depBase, depAuth, host.Key, hostPrevIndex, host.PrevBase, host.Previous);
            var depGeom = Summary(depBase);
            var hostGeom = Summary(host.PrevBase);
            bool depHasGeom = depGeom is { CanDepend: true };
            bool hostHasGeom = hostGeom is { CanHost: true };
            var motion = MotionOf(depBase);

            // The authoring facts first — a pair with no relationship never needs the winner arm measured.
            var f0 = new DetectorModel.ContactFacts(depHasGeom, hostHasGeom, auth is not null,
                auth?.Contact.FacingDistance ?? float.NaN, auth?.Contact.EffectivePenetration ?? float.NaN, auth?.Contact.NormalUp ?? float.NaN,
                depWin.Deleted || depDeletedNow, !depWinEn.Enabled, rePlacedByMoverSide, false, float.NaN, float.NaN, false, motion,
                DependentDisabledViaParent: depWinEn.ViaParent, DependentEnableUnresolved: !depWinEn.Resolved);
            var r0 = DetectorModel.PlacementContact(f0, Epsilon, SupportCos, AttachCos);
            // A bounds box standing in for an unread mesh: what it touches is not a contact that was measured.
            if (depGeom is { StandIn: true } && r0.Verdict is not (ContactVerdict.NoRelation or ContactVerdict.Removed))
            {
                f0 = f0 with { DependentGeometry = false };
                r0 = DetectorModel.PlacementContact(f0, Epsilon, SupportCos, AttachCos);
            }
            // A near miss — no relationship at ε, but within the near band — still gets its winner arm measured, so a
            // re-judgement at a larger ε has the facts it needs (the report's sensitivity table).
            bool nearMiss = r0.Verdict == ContactVerdict.NoRelation && auth is { } ac
                         && ac.Contact.FacingDistance <= NearBand && ac.Contact.EffectivePenetration <= NearBand && !float.IsNaN(ac.Contact.NormalUp);
            // A re-placed dependent (MovedTogether) keeps its verdict whatever the winner arm says, but the winner arm is
            // measured for it anyway (2026-09-03): the differential's physical predicate — does it still touch nothing? —
            // needs the number, and a sham that nudges a dependent 1 u onto the mover's side IS a MovedTogether row.
            bool settledWithoutWinner = (r0.Verdict == ContactVerdict.NoRelation && !nearMiss)
                                     || r0.Verdict == ContactVerdict.Removed
                                     || (r0.Verdict == ContactVerdict.Unjudgeable && r0.Reason != ContactBlocker.WinnerArmMissing);
            if (settledWithoutWinner)
            {
                if (tw) TraceJudged(depKey, host.Key, r0.Relation, r0.Verdict, r0.Reason, false, auth);
                if (r0.Verdict != ContactVerdict.NoRelation || keepNoRelation)
                    rows.Add(new ContactRow(host, depKey, depAuth, depWin, depBase, depAuth.Plugin, seen, authorAfter, touched,
                                            ScaleOf(depArmBox), hostScale, motion, auth, null, f0, r0.Relation, r0.Verdict, r0.Reason, r0.Why));
                continue;
            }

            // The winner arm: the dependent where the winner leaves it, against everything physical near it.
            var winBase = WinnerBase(depKey);
            var winBox = WorldBox(winBase, depWin);
            // The differential Sunk rule: how deep the dependent already sat in a neighbour as authored — both at their authoring
            // placements in the arm without the host's mover (GATE-A §3.3, closed-slabs lane). The dependent's authoring soup is
            // built once per row, and only when some neighbour penetrates deeper than ε.
            TriangleSoup? depAuthSoup = null; bool depAuthBuilt = false;
            float Preexisting(FormKey nKey)
            {
                if (!depAuthBuilt) { depAuthBuilt = true; depAuthSoup = depGeom is { CanDepend: true } && GeomOf(depBase) is { } dg ? SpatialOverlap.TransformSoup(dg.DepSoup, depAuth.Pos, depAuth.Rot, depAuth.Scale) : null; }
                if (depAuthSoup is null) return 0f;
                var ns = Index.History.Of(nKey);
                if (ns is null || ns.Count == 0) return 0f;
                int ni = AuthoringSnapIndex(ns, host.Mover, closure);
                if (ni < 0) return 0f;                                           // the mover's side introduced it
                var nAuth = ns[ni];
                if (nAuth.Deleted || nAuth.Space != depAuth.Space) return 0f;
                var nEn = ArmEnable(nKey, host.Mover, closure);
                if (!nEn.Resolved || !nEn.Enabled) return 0f;                     // not there at runtime as authored
                var nBase = ArmBase(nKey, host.Mover, closure);
                if (nBase.IsNull) return 0f;
                var grid = ArmGrid(nKey, ni, nBase, nAuth);
                if (grid is null) return 0f;
                return SpatialOverlap.Contact(depAuthSoup, grid, Reach, NearBand, default, ActiveTimer?.CorePreexisting).EffectivePenetration;   // the core depth, as Measure reads it
            }
            AuthoredCoverageReading AuthoredCover(FormKey nKey, DirectionalCoverageResult winner, CoverageInputs winnerInput)
            {
                AuthoredCoverageReading Absent(string reason) => new(new(winner.ProjectedArea, 0, winner.ProjectedArea,
                    null, null, true, null, 0, "partial", 0, 0), KnownAbsence: reason);
                AuthoredCoverageReading Unknown(string reason) => new(new(winner.ProjectedArea, 0, winner.ProjectedArea,
                    null, null, false, reason, winner.ProjectedArea, "incomplete", 0, 0));
                var ns = Index.History.Of(nKey);
                if (ns is null || ns.Count == 0) return Absent("authored_reference_known_absent");
                int ni = AuthoringSnapIndex(ns, host.Mover, closure);
                if (ni < 0) return Absent("authored_reference_introduced_by_mover");
                var nAuth = ns[ni];
                if (nAuth.Deleted || nAuth.Space != depAuth.Space) return Absent("authored_reference_deleted_or_other_space");
                var en = ArmEnable(nKey, host.Mover, closure);
                if (!en.Resolved) return Unknown("authored_enable_unresolved");
                if (!en.Enabled) return Absent("authored_reference_runtime_absent");
                var nBase = ArmBase(nKey, host.Mover, closure);
                if (nBase.IsNull) return Unknown("authored_base_missing");
                var geom = Summary(nBase);
                if (geom is null || !geom.HasGeometry) return Unknown("authored_host_geometry_missing");
                if (!geom.CanHost) return Unknown("authored_host_surface_unavailable");
                if (!depAuthBuilt) { depAuthBuilt = true; depAuthSoup = depGeom is { CanDepend: true } && GeomOf(depBase) is { } dg
                    ? SpatialOverlap.TransformSoup(dg.DepSoup, depAuth.Pos, depAuth.Rot, depAuth.Scale) : null; }
                if (depAuthSoup is null) return Unknown("authored_dependent_geometry_missing");
                var grid = ArmGrid(nKey, ni, nBase, nAuth);
                if (grid is null) return Unknown("authored_host_grid_missing");
                var input = new CoverageInputs(depBase, nBase, depGeom!.DepSrc, geom.HostSrc, depAuth, nAuth,
                    depArmEn, en, depAuthSoup, grid, winnerInput.Direction, winnerInput.MaxGap, winnerInput.FaceCos,
                    winnerInput.MaxTrianglePairs, winnerInput.MaxPieces, winnerInput.Tolerance);
                return new(DirectionalCoverage.Measure(depAuthSoup, grid, input.Direction, input.MaxGap, input.FaceCos,
                    input.MaxTrianglePairs, input.MaxPieces, input.Tolerance), input);
            }
            var win = winBox.IsEmpty ? null
                    : BestContact(depKey, snaps.Count - 1, winBase, depWin, winBox, winners, WinnerPlacement, (k, _) => WinnerBase(k), out _, Preexisting, ReadRadius ? AuthoredCover : null,
                        coverageMaySelect: r0.Verdict == ContactVerdict.Unjudgeable && r0.Reason == ContactBlocker.WinnerArmMissing);
            bool winMeasured = !winBox.IsEmpty && Summary(winBase) is not { StandIn: true };
            // Outdoors the ground holds things too. Asked only when no reference touches it.
            bool onGround = false;
            if (winMeasured && !(win is not null && (win.PreexistingOnly || Touches(win.Contact.EffectivePenetration, win.Contact.FacingDistance, Epsilon)))
                && GroundUnder(depKey, snaps.Count - 1, winBase, depWin) is { } ground)
            {
                if (ground.Unread is not null) winMeasured = false;
                else onGround = ground.Clearance <= Epsilon;
            }
            var f = f0 with
            {
                WinnerMeasured = winMeasured,
                WinnerDistance = win?.Contact.FacingDistance ?? Reach,
                WinnerPenetration = win?.Contact.EffectivePenetration ?? 0f,
                WinnerContactIsHost = win is not null && win.Against == host.Key,
                WinnerAgainstExtent = win?.AgainstExtent ?? float.NaN,
                WinnerPreexistingPenetration = win?.PreexistingDepth ?? 0f,
                WinnerPreexistingOnly = win?.PreexistingOnly ?? false,
                WinnerCoverage = CoverFacts(win?.Coverage),
                WinnerAuthoredCoverage = CoverFacts(win?.AuthoredCoverage),
                WinnerCoverageInputsExactlyUnchanged = win?.CoverageInputsExactlyUnchanged ?? false,
                WinnerOnGround = onGround, WinnerNothingNear = win is null,
            };
            var r = DetectorModel.PlacementContact(f, Epsilon, SupportCos, AttachCos);
            if (tw) TraceJudged(depKey, host.Key, r.Relation, r.Verdict, r.Reason, nearMiss, auth);
            if (r.Verdict == ContactVerdict.NoRelation && !keepNoRelation && !nearMiss) continue;
            rows.Add(new ContactRow(host, depKey, depAuth, depWin, depBase, depAuth.Plugin, seen, authorAfter, touched,
                                    ScaleOf(depArmBox), hostScale, motion, auth, win, f, r.Relation, r.Verdict, r.Reason, r.Why));
        }
        return rows;
    }

    /// <summary>Trace a judged pair (GATE-A §2.1, §12 M2): a clash verdict is <c>judged_relation</c>; a correct non-clash
    /// (MovedTogether, ReSupported, Removed) is <c>judged_relation_not_clash</c>; a near miss (no relation at ε, inside the
    /// near band) is <c>judged_below_threshold / NearMiss</c> with the distance, ε and the margin; otherwise
    /// <c>judged_no_relation</c>. Unjudgeable names its blocker.</summary>
    void TraceJudged(FormKey dep, FormKey host, ContactRelation rel, ContactVerdict verdict, ContactBlocker reason, bool nearMiss, ArmContact? auth)
    {
        const string DR = TraceRole.Dependent;
        string detail = $"{rel}/{verdict}";
        switch (verdict)
        {
            case ContactVerdict.Unjudgeable:
                Te(dep, DR, TraceOutcome.Unjudgeable, reason.ToString(), host, detail: detail); break;
            case ContactVerdict.NoRelation when nearMiss && auth is { } ac:
                double d = ac.Contact.FacingDistance;
                Te(dep, DR, TraceOutcome.JudgedBelowThreshold, "NearMiss", host,
                   new Dictionary<string, double> { ["distance"] = d, ["penetration"] = ac.Contact.EffectivePenetration, ["epsilon"] = Epsilon,
                                                    ["margin"] = d - Epsilon, ["nearBand"] = NearBand }, detail); break;
            case ContactVerdict.NoRelation:
                Te(dep, DR, TraceOutcome.JudgedNoRelation, "NoRelation", host,
                   auth is { } an ? Tv("distance", an.Contact.FacingDistance, "penetration", an.Contact.EffectivePenetration) : null,
                   auth is null ? detail + " (no authoring contact within reach)" : detail); break;
            case ContactVerdict.MovedTogether or ContactVerdict.ReSupported or ContactVerdict.Removed:
                Te(dep, DR, TraceOutcome.JudgedRelationNotClash, verdict.ToString(), host, detail: detail); break;
            default:
                Te(dep, DR, TraceOutcome.JudgedRelation, verdict.ToString(), host, detail: detail); break;
        }
    }

    /// <summary>Whether <see cref="DependentSnaps"/> hashed snap <paramref name="i"/> of this reference (the same predicate).</summary>
    bool HashedAsDependent(FormKey key, IReadOnlyList<Snap> snaps, int i)
    {
        var s = snaps[i];
        if (s.Deleted) return false;
        var b = BaseAt(key, s.Plugin);
        if (!IsDependentType(b)) return false;
        var box = WorldBox(b, s);
        return !box.IsEmpty && MaxDim(box) <= MaxDependentDim;
    }

    /// <summary>A closed box as twelve outward-facing triangles — the OBND fallback's soup, and the proof's stand-in for a
    /// mesh. Corners in the box's own frame.</summary>
    public static TriangleSoup BoxSoup(Aabb b)
    {
        if (b.IsEmpty) return TriangleSoup.Empty;
        var lo = new Vector3(b.Min.X, b.Min.Y, b.Min.Z); var hi = new Vector3(b.Max.X, b.Max.Y, b.Max.Z);
        var v = new[]
        {
            new Vector3(lo.X, lo.Y, lo.Z), new Vector3(hi.X, lo.Y, lo.Z), new Vector3(hi.X, hi.Y, lo.Z), new Vector3(lo.X, hi.Y, lo.Z),
            new Vector3(lo.X, lo.Y, hi.Z), new Vector3(hi.X, lo.Y, hi.Z), new Vector3(hi.X, hi.Y, hi.Z), new Vector3(lo.X, hi.Y, hi.Z),
        };
        var i = new[] { 0,2,1, 0,3,2, 4,5,6, 4,6,7, 0,1,5, 0,5,4, 2,3,7, 2,7,6, 1,2,6, 1,6,5, 3,0,4, 3,4,7 };
        return new TriangleSoup(v, i);
    }
}
