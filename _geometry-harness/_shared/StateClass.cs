using System.Numerics;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;

namespace HarnessShared;

// THE STATE CLASS — StateConditional / StateResolved rows across a switch flip (roadmap 4.11, handoff
// 2026-09-20 Part C.2), computed from the switch's OWN sets rather than by re-running the world.
//
// A row not involving a reference whose existence the flip changes is identical in both arms, so a
// state's class is the differential over the references that ARRIVE (disabled at baseline, enabled in
// the state) and DEPART (the reverse):
//
//   OVERLAP  compares placed render surfaces before and after the transition. World boxes narrow the
//            search. The synthetic historical fixture alone uses the former box decisions.
//   CONTACT  a HOST that departs (physical, furniture-scale or larger, solid collision) strands what
//            rested on or hung from it, unless something else in the state holds it — the contact rule
//            with the switch as the mover (the R1 shape, a plugin's disable replaced by a flip). A host
//            that arrives sinks what it arrives inside of. A DEPENDENT that arrives inside something is
//            Sunk; one that arrives touching nothing is "floating on arrival" — a row only when the
//            nearest thing under it was moved or removed by a later plugin (the Stranded shape),
//            otherwise the absolute floor's business, tallied.
//   ROUTE    an arriving obstacle or navcut box that the route-cut rule reads BLOCKED or LIKELY on the
//            cell's winning navmesh is a StateConditional row; a departing one is StateResolved. The
//            measurement is the probe's (it holds the navmesh and the meshes) through RouteAsk; the
//            proof passes a stand-in.
//
// Decisions are DetectorModel.StateDifferential and DetectorModel.PlacementContact; the enable
// state is EnableState under StateArm.Wrap; everything here is the walk, the hashes and the facts.
// Shared between stateprobe (the real order) and proofprobe (a synthetic order with OBND boxes).

public enum StateRowKind { Overlap, Contact, Route }

/// <summary>One row of the class. <paramref name="Member"/> is the reference the flip changed (arriving when
/// <paramref name="Arrives"/>); <paramref name="Other"/> the reference on the other side (null for a route row).
/// <paramref name="MemberDepends"/>: the member is the dependent of the measurement (the dependent pass's Sunk row).</summary>
public sealed record StateRow(
    string State, FormKey Switch, int SwitchOwner,
    StateRowKind Kind, StateVerdict Verdict, string Why,
    FormKey Member, bool Arrives, int MemberPlacer, int MemberAttacher, FormKey MemberBase,
    FormKey? Other, int OtherPlacer, FormKey OtherBase,
    FormKey Cell, FormKey Space, bool Interior,
    StatePopulation Population, bool SameSet,
    float Depth = float.NaN, float Frac = float.NaN,
    bool SameAuthor = false, int MemberResponsible = -1, int OtherResponsible = -1,
    ContactVerdict? ContactVerdict = null, ContactRelation Relation = ContactRelation.None,
    float Distance = float.NaN, float Penetration = float.NaN, float RawDistance = float.NaN, DependentMotion Motion = DependentMotion.Unknown,
    RouteCutVerdict? Route = null, bool Navcut = false,
    PhysicalState Physical = PhysicalState.Holds, string PhysicalDetail = "", bool MemberDepends = false,
    bool PrimitiveBox = false);

/// <summary>What one evaluation walked and set aside, counted per rule 6.</summary>
public sealed class StateTally
{
    public int SurfaceChanges;
    public readonly List<(string State, FormKey Key, bool Arrives)> LocatedChanges = [];
    public readonly List<(string State, FormKey Key)> EditorOnlyChanges = [];
    public readonly List<(string State, FormKey Key, FormKey? Other, string Reason)> SurfaceGaps = [];
    public readonly List<(string State, FormKey Key, FormKey Other, StateVerdict Verdict, string Reason)> SurfacePairs = [];
    public int States, Changes, Arrivals, Departures, SwitchesThemselves;
    public int NoGeometry, NoBox, NotObstructing, Volume, PairsTested, SameSetPairs, Unchanged, StateOverlapUnmeasured;
    public int HostsLeaving, HostsArriving, DepsArriving, DepsLeaving, DepsRemainOnHost, ReSupported, FloatingOnArrival, TouchingOnArrival, ContactUnmeasured;
    public int MissingContactGeometry, IndeterminateContact, ExcessiveDepth;
    // Keep every candidate, counting each unresolved arrival or host/item pair once.
    // An arriving item has no departing host.
    public readonly List<(string State, FormKey? Host, FormKey Item, FormKey Candidate, string Reason)> UnmeasuredSupports = new();
    public readonly List<(string State, FormKey? Host, FormKey Item, FormKey Marker, string Result, float? Gap, float? CoreGap)> MarkerContacts = new();
    public readonly List<(string State, FormKey Reference)> UnboundedSupports = new();
    public int RouteAsked, RouteUnjudged, RouteNoLine, RouteClipped, RouteNone;
    /// <summary>Of <see cref="RouteUnjudged"/>, those the route oracle left Unjudgeable for where they stand against the state's
    /// navcut boxes (B24), by the rule's coverage key (NavcutRule.CoverageKey).</summary>
    public Dictionary<string, int> RouteCutStand = new(StringComparer.Ordinal);
    /// <summary>Navcut boxes a state brings in or takes away, never asked as an obstacle (item 46, B11: NavcutRule).</summary>
    public int RouteNavcutNeverObstacle;
    public double ElapsedMs;
    /// <summary>Changed references a population scope did not process (window 2, task 1).</summary>
    public int OutsidePopulation;
    /// <summary>Sunk contact rows folded into another row of the same state and pair (<see cref="StateEvaluator.Evaluate"/>).</summary>
    public int MergedContactRows;
    /// <summary>Changed references that are a light with no model (ContactIndex.IsBodiless): no body, so not judged as an object,
    /// and set aside by name — never counted with the references the check could not judge (NoBox).</summary>
    public int NoBody;
    /// <summary>The same for an activator, and for a door, whose base record has no model (station AD, 2026-10-25).</summary>
    public int NoBodyActivator, NoBodyDoor;
    /// <summary>Changed references whose base carries the Is-Marker flag and whose reference carries no collision primitive: drawn
    /// as nothing and colliding with nothing, set aside by name.</summary>
    public int EditorMarker;
    /// <summary>Changed references whose base carries the Is-Marker flag and whose reference carries a collision primitive (a
    /// CollisionMarker's box, which may block) but no applicable station result. Unjudged, by name.</summary>
    public int MarkerPrimitive;
    /// <summary>Marker boxes with a measured role and primitives measured to have no body, respectively.</summary>
    public int MarkerPrimitiveSolid, MarkerPrimitiveNotSolid;
    /// <summary>The rest of the changed references without a box, by cause. Set aside: a decal (a placed TextureSet: a projected
    /// texture, no model and no collision). Unjudged, by name: a placed actor (the check judges objects), a placed hazard or trap
    /// (Base is empty on those arms; the arm's own link is ArmBase, named in PlacedTrapCensus), a mesh with no eligible render surface or contact role, a type in none of the check's role
    /// sets, and a box over the volume cap in no role.</summary>
    public int Decal, PlacedTrap, EffectVolume, TypeOutsideRoles, OverSizeCap;
    /// <summary>Placed actors a state changes (never a row: what happens to an enabled actor is not measured in game). Set aside:
    /// one that leaves (no object rests on an actor). Judged from placement: one arriving over the navmesh, on the floor, its body
    /// clear. Unjudged, by name: off the navmesh, its body in a solid, floating, buried, or not measured.</summary>
    public int ActorDeparts, ActorClear, ActorOffNavmesh, ActorInSolid, ActorFloating, ActorBuried, ActorUnmeasured;
    /// <summary>One entry per (state, arriving actor), in evaluation order: the category and what decided it.</summary>
    public List<(string State, FormKey Key, ActorPlacement Placement, string Detail)> ActorCensus { get; } = new();
    /// <summary>One entry per (state, placed hazard or trap) counted in <see cref="PlacedTrap"/>: which reference, so the census
    /// can name its arm's own base (OverlapIndex.RefArmBase). Still unjudged: a hazard's or projectile's body is not measured.</summary>
    public List<(string State, FormKey Key)> PlacedTrapCensus { get; } = new();
}

/// <summary>Where an actor a state brings in stands, from its placement: see <see cref="ActorAsk"/>.</summary>
public enum ActorPlacement { Clear, OffNavmesh, InSolid, Floating, Buried, Unmeasured }

/// <summary>The probe's placement reading for an actor arriving IN ONE STATE: over the cell's winning navmesh or not, its feet
/// against the state's physical floor, and whether an actor-solid surface of <paramref name="solidsNear"/> (physical references
/// enabled in the state whose box meets the body's) enters the humanoid body. <paramref name="detail"/> says what decided it.</summary>
public delegate ActorPlacement ActorAsk(StateArm arm, FormKey key, IReadOnlyList<FormKey> solidsNear, out string detail);

/// <summary>Opt-in phase timers for <see cref="StateEvaluator.Evaluate"/> (stateprobe --phase-timers): ticks of
/// <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/> per phase, summed over every state. Null on the evaluator: no clock reads.</summary>
public sealed class StatePhaseTimer
{
    public long Setup, Route, HostLeaving, HostArriving, DependentArriving, Other;
    public long RouteCalls, RouteMemoHits;
    public static double Seconds(long ticks) => ticks / (double)System.Diagnostics.Stopwatch.Frequency;
}

/// <summary>The probe's route measurement for one reference IN ONE STATE — the route-cut verdict of its obstacle (its
/// actor-solid collision, or its navcut box) against its cell's winning navmesh — or null when it cannot be measured,
/// with why. <c>navcut</c> (the bool) asks for the reference's XPRM primitive box rather than its mesh: a navcut's, or a
/// collision marker's measured solid (task 2). The arm is a parameter (Q27, 2026-09-06) because the floor the band stands on and the band's own top
/// belong to the state being judged: a flip can bring in a floor piece or a taller actor, and measuring an arriving
/// obstacle against the baseline's floor mixes two worlds.</summary>
public delegate RouteCutVerdict? RouteAsk(StateArm arm, FormKey key, bool navcut, out string why);

public sealed class StateEvaluator
{
    public ContactIndex Contact { get; }
    public SwitchIndex Switches { get; }
    public OverlapIndex Index => Contact.Index;
    public float MinDepth { get; init; } = 16f;
    public float MinFrac { get; init; } = 0.25f;
    /// <summary>The overlap pass's volume cap: a box larger than this on any axis (fog, LOD, skydomes) overlaps
    /// everything by design and is never an overlap row.</summary>
    public float MaxDim { get; init; } = 4096f;
    /// <summary>The overlap pass's obstructing base types (overlapprobe's set).</summary>
    public ISet<string> Obstructing { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    { "Static", "MoveableStatic", "Tree", "Furniture", "Door", "Container", "Activator", "Flora" };
    public RouteAsk? Route { get; set; }
    /// <summary>The probe's placement reading for arriving actors (null: every arriving actor is ActorUnmeasured).</summary>
    public ActorAsk? ActorAt { get; set; }
    /// <summary>The box searched for solids around an arriving actor's placed point: the capsule radius sideways, up to this.</summary>
    public const float ActorSearchTop = 260f;
    /// <summary>The measured primitive table (stateprobe --primitive-solidity): decides a marker's primitive. Null: none given.
    /// Setting it gives every marker primitive it measures solid its primitive box (task 2), as a navcut has: set it once.</summary>
    public IReadOnlyList<PrimitiveMeasurement>? PrimitiveTable
    {
        get => _primitiveTable;
        set
        {
            if (_primitiveTableSet) throw new InvalidOperationException("the primitive table is set once, before any state is evaluated");
            _primitiveTableSet = true; _primitiveTable = value;
            if (value is null) return;
            foreach (var (key, m) in _markerPrimitive)
            {
                if (Measurement(key) is not { } measurement || !Index.RefPrimitive.TryGetValue(key, out var prim)) continue;
                if (measurement.Verdict == "not_solid") { _nonSolid.Add(key); continue; }
                var sample = measurement.ItemSurface;
                var model = sample == null ? NavcutGeometry.ModelBox(prim) :
                    new Aabb(new(-prim.Bounds.X/2, -prim.Bounds.Y/2, -prim.Bounds.Z/2),
                             new(prim.Bounds.X/2, prim.Bounds.Y/2, prim.Bounds.Z/2), false);
                if (model.IsEmpty || !(prim.Bounds.X > 0 && prim.Bounds.Y > 0 && prim.Bounds.Z > 0) ||
                    !Finite(prim.Bounds) || !Finite(m.Pose.Pos) || !Finite(m.Pose.Rot)) continue;
                var box = SpatialOverlap.ToWorld(model, m.Pose.Pos, sample?.Shape == "Sphere" ? default : m.Pose.Rot, m.Pose.Scale);
                if (box.IsEmpty || !SpatialOverlap.IsFinite(box)) continue;
                if (sample != null) _measuredExtents[key] = box;
                // A cap or sloping edge can exclude a remote candidate. It supplies no level top here.
                if (sample?.Use == "extent") continue;
                var roles = sample == null && measurement.Stops.Contains("player") ? Role.PrimitiveBox : Role.None;
                if (measurement.Stops.Contains("items") && m.Pose.Rot.X == 0 && m.Pose.Rot.Y == 0)
                {
                    _supports[key] = new(key, m.Base, m.Pose, model);
                    _measuredExtents[key] = box;
                    roles |= Role.ItemSupport;
                }
                if (roles == Role.None) continue;
                _facts[key] = (box, roles, m.Base);
                _boxes.Add(m.Pose.Space, box, key);
            }
            static bool Finite(Vec3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
        }
    }
    IReadOnlyList<PrimitiveMeasurement>? _primitiveTable;
    bool _primitiveTableSet;
    /// <summary>A plan's population (window 2, task 1): a changed reference this says false for is not processed. Every row is
    /// computed from its own changed reference and the whole-order index, so the rows of a processed one are the whole-order
    /// run's. Null: every changed reference.</summary>
    public Func<FormKey, bool>? KeyInScope { get; set; }
    /// <summary>Opt-in phase timers (null: none, and no clock reads beyond the existing per-state stopwatch).</summary>
    public StatePhaseTimer? Timer { get; set; }

    // The player and loose item are separate station Q observations. Neither proves an attachment role.
    [Flags] enum Role { None = 0, Obstructing = 1, Dependent = 2, Physical = 4, Host = 8, Navcut = 16, PrimitiveBox = 32, ItemSupport = 64 }
    readonly BoxHash<FormKey> _boxes = new();
    readonly Dictionary<FormKey, (Aabb Box, Role Role, FormKey Base)> _facts = new();
    // What each condition's evaluation found for an object that disappears and an item beside it, kept so a later
    // scan can answer for exactly that pair and condition. Conditions are evaluated side by side.
    readonly System.Collections.Concurrent.ConcurrentDictionary<(string State, FormKey Host, FormKey Item), (PhysicalState Physical, string Detail)> _lostSupport = new();
    readonly System.Collections.Concurrent.ConcurrentDictionary<(string State, FormKey Host), bool> _hostsLeft = new();
    readonly HashSet<FormKey> _stateOverlapScope = new();
    readonly System.Collections.Concurrent.ConcurrentDictionary<(string Arm, FormKey Key), (RouteCutVerdict? V, string Why)> _routeMemo = new();
    readonly bool _allowLegacyBoundsOverlapForProof;
    // The contact index can be narrower than the model, and it accepts collision and record bounds.
    // Use a separate broad phase from the same render shapes and winning poses as overlapprobe.
    sealed record Surface(Snap Pose, FormKey Base, TriangleSoup Model, Aabb Bounds);
    readonly Dictionary<FormKey, Surface> _surfaces = new();
    readonly Dictionary<FormKey, string> _unread = new();
    BoxHash<FormKey> _renderBoxes = new(1024);
    public const double SurfaceTolerance = 1e-5;
    public IReadOnlyDictionary<FormKey, string> UnlocatedSurfaces => _unread;

    public void PrepareSurfaces(IEnumerable<StateArm> arms, Func<FormKey, (TriangleSoup? Soup, string? Why)> geometry,
        IReadOnlySet<FormKey>? original = null, Func<FormKey, bool>? measuredShut = null)
    {
        _surfaces.Clear();
        _unread.Clear();
        _renderBoxes = new(1024);
        var spaces = arms.SelectMany(a => a.Changes(Switches)).Select(c => c.Key)
            .Where(k => _stateOverlapScope.Contains(k) && (KeyInScope?.Invoke(k) ?? true))
            .Select(k => Index.WinningGeometryPose(k)?.Space).ToHashSet();
        foreach (var k in _stateOverlapScope)
        {
            if (Index.WinningGeometryPose(k) is not { } pose) { _unread[k] = "missing winning placement"; continue; }
            if (!spaces.Contains(pose.Space) && original?.Contains(k) != true) continue;
            var b = Contact.WinnerBase(k);
            var (soup, reason) = geometry(b);
            if (Index.RefOpenByDefault.Contains(k) && measuredShut?.Invoke(b) == true)
            { _unread[k] = "the object starts open, and its model is measured shut"; continue; }
            if (soup is not { TriangleCount: > 0 }) { _unread[k] = reason ?? "no complete model surface"; continue; }
            if (pose.Scale == 0 || !float.IsFinite(pose.Scale)) { _unread[k] = "invalid placement scale"; continue; }
            var bounds = SpatialOverlap.ToWorld(SpatialOverlap.SoupBounds(soup), pose.Pos, pose.Rot, pose.Scale);
            if (bounds.IsEmpty || !SpatialOverlap.IsFinite(bounds) || !_renderBoxes.WithinWorkBudget(bounds, .125f, 65536))
            { _unread[k] = "invalid or oversized placed model bounds"; continue; }
            _surfaces[k] = new(pose, b, soup, bounds);
            _renderBoxes.Add(pose.Space, bounds, k);
        }
    }

    // A missing differential row says nothing about a specific placement. Re-measure the same two
    // meshes in the requested arm, even if moving one took it outside the discovery neighbourhood.
    public (PhysicalState Physical, string Detail) MeasureEnclosure(StateArm arm, FormKey host, FormKey item)
    {
        if (KeyInScope != null && !KeyInScope(host))
            return (PhysicalState.Unmeasured, "the host is outside this scan");
        if (!_facts.TryGetValue(host, out var h) || (h.Role & Role.Host) == 0)
            return (PhysicalState.Unmeasured, $"no usable host geometry for {host}");
        if (!_facts.TryGetValue(item, out var d) || (d.Role & Role.Dependent) == 0)
            return (PhysicalState.Unmeasured, $"no usable dependent geometry for {item}");
        var facts = arm.Wrap(Switches.WinnerFacts, Switches.Baseline);
        var memo = new Dictionary<FormKey, EnableResolution>();
        var a = EnableState.Resolve(host, facts, memo);
        var b = EnableState.Resolve(item, facts, memo);
        if (!a.Resolved || !b.Resolved || !Switches.Baseline(host).Resolved || !Switches.Baseline(item).Resolved)
            return (PhysicalState.Unmeasured, "a switch or its parent is unresolved");
        if (!a.Enabled || !b.Enabled)
            return (PhysicalState.Gone, "the two objects are not both there under this condition");
        var hs = Index.History.Of(host)!;
        var ds = Index.History.Of(item)!;
        if (hs[^1].Space != ds[^1].Space)
            return (PhysicalState.Unmeasured, "the objects no longer share a space");
        var reading = Contact.PairContact(item, ds.Count - 1, d.Base, ds[^1], host, hs.Count - 1, h.Base, hs[^1]);
        if (reading is null) return (PhysicalState.Unmeasured, "one of the two meshes could not be read for contact");
        var depth = reading.Contact.EffectivePenetration;
        if (!float.IsFinite(depth) || depth > reading.AgainstExtent)
            return (PhysicalState.Unmeasured, "the measured depth is invalid or exceeds the size of the enclosing object");
        return depth > Contact.Epsilon ? (PhysicalState.Holds, $"{depth:0.#}u inside the arrived host")
            : (PhysicalState.Gone, $"the measured depth of {depth:0.#} units is within the {Contact.Epsilon:0.#} unit contact tolerance");
    }

    /// <summary>The answer for one earlier warning that an item loses what held it when an object disappears: the same
    /// object, item and condition, from this scan's own evaluation of that condition (run <see cref="Evaluate"/> first).
    /// A clearance is given only for a fact this scan established; anything it could not establish says why.</summary>
    public (PhysicalState Physical, string Detail) MeasureLostSupport(StateArm arm, FormKey host, FormKey item)
    {
        if (KeyInScope != null && !KeyInScope(host))
            return (PhysicalState.Unmeasured, "the object that disappears is outside this scan");
        // A reference this scan did not read is no clearance: only a removal it read is.
        if (Index.History.Winning(item) is not { } itemNow) return (PhysicalState.Unmeasured, "the item was not read in this scan");
        if (Index.History.Winning(host) is not { } hostNow) return (PhysicalState.Unmeasured, "the object that disappears was not read in this scan");
        if (itemNow.Deleted || Index.IsDeletedNow(item)) return (PhysicalState.Gone, "the item was removed");
        if (hostNow.Deleted || Index.IsDeletedNow(host))
            return (PhysicalState.Unmeasured, "the object was removed outright, and this check does not measure what holds the item without it");
        var facts = arm.Wrap(Switches.WinnerFacts, Switches.Baseline);
        var memo = new Dictionary<FormKey, EnableResolution>();
        var hostAfter = EnableState.Resolve(host, facts, memo);
        var itemAfter = EnableState.Resolve(item, facts, memo);
        var hostBefore = Switches.Baseline(host);
        var itemBefore = Switches.Baseline(item);
        if (!hostAfter.Resolved || !itemAfter.Resolved || !hostBefore.Resolved || !itemBefore.Resolved)
            return (PhysicalState.Unmeasured, "a switch or its parent is unresolved");
        if (hostAfter.Enabled)
            return (PhysicalState.Gone, "the object stays under this condition");
        if (!hostBefore.Enabled)
            return (PhysicalState.Unmeasured, "the object is no longer there before the change, and this check does not measure what holds the item without it");
        if (!itemBefore.Enabled || !itemAfter.Enabled)
            return (PhysicalState.Gone, "the item is not there both before and under this condition");
        if (_lostSupport.TryGetValue((arm.Name, host, item), out var found)) return found;
        if (!_hostsLeft.ContainsKey((arm.Name, host)) || !_facts.TryGetValue(host, out var h))
            return (PhysicalState.Unmeasured, "the object that disappears could not be measured in this scan");
        if (!_facts.TryGetValue(item, out var d) || (d.Role & Role.Dependent) == 0
            || (h.Role & Role.ItemSupport) != 0 && !Contact.IsCollisionItem(d.Base))
            return (PhysicalState.Unmeasured, "the item could not be measured in this scan");
        // Every measurable item within reach of the object was answered above, so this one is out of its reach.
        return (PhysicalState.Gone, "the item is no longer close enough to the object for the object to hold it");
    }

    public (PhysicalState Physical, string Detail, bool AtLoad) MeasureSurfaces(StateArm arm, FormKey a, FormKey b)
    {
        if (!_surfaces.TryGetValue(a, out var sa) || !_surfaces.TryGetValue(b, out var sb))
            return (PhysicalState.Unmeasured, _unread.GetValueOrDefault(a) ?? _unread.GetValueOrDefault(b) ?? "the pair lacks two eligible placed models", false);
        var facts = arm.Wrap(Switches.WinnerFacts, Switches.Baseline);
        var memo = new Dictionary<FormKey, EnableResolution>();
        var wa = EnableState.Resolve(a, facts, memo);
        var wb = EnableState.Resolve(b, facts, memo);
        var ba = Switches.Baseline(a);
        var bb = Switches.Baseline(b);
        if (!wa.Resolved || !wb.Resolved || !ba.Resolved || !bb.Resolved)
            return (PhysicalState.Unmeasured, "the enable chain could not be resolved", false);
        if (sa.Pose.Space != sb.Pose.Space || !(wa.Enabled && wb.Enabled || ba.Enabled && bb.Enabled))
            return (PhysicalState.Gone, "the objects share no space while both are enabled", false);
        static SurfaceQueryOutcome.Placed Placed(Surface s) => new(s.Model, s.Pose.Pos, s.Pose.Rot, s.Pose.Scale);
        static TriangleSoup World(Surface s) => SpatialOverlap.TransformSoup(s.Model, s.Pose.Pos, s.Pose.Rot, s.Pose.Scale);
        var worldA = World(sa);
        var worldB = World(sb);
        var q = SurfaceQueryOutcome.QueryPlaced(worldA, Placed(sa), worldB, Placed(sb), SurfaceTolerance,
            2_000_000, TimeSpan.FromSeconds(120));
        // The triangle test finished but containment needed a closed, consistently oriented model.
        // A plane strictly between all vertices excludes containment even on that model.
        if (q.Unknown && q.SurfaceRelation == "separated"
            && q.Reason is "self_intersecting_or_self_touching_mesh" or "inconsistent_surface_orientation"
            && Separation(worldA, worldB) is { } distance)
            return (PhysicalState.Gone, $"a plane separates the placed triangles by {distance:G4} units", false);
        if (q.Unknown) return (PhysicalState.Unmeasured, q.Reason ?? "the placed surfaces could not be compared", false);
        if (q.Intersects != true) return (PhysicalState.Gone, "the placed model surfaces do not intersect", false);
        return wa.Enabled && wb.Enabled ? (PhysicalState.Holds, "the placed model surfaces intersect after the switch", ba.Enabled && bb.Enabled)
            : (PhysicalState.Gone, "the surfaces intersect at load time only", true);
    }

    // Every point of each triangle projects between its vertices. Failure to find a plane
    // proves nothing. Use only vertices in the measured soups, never the discovery boxes.
    internal static double? Separation(TriangleSoup a, TriangleSoup b)
    {
        static (double Low, double High) Interval(TriangleSoup mesh, int x, int y, int z)
        {
            double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
            foreach (var i in mesh.Indices)
            {
                var p = mesh.Vertices[i];
                double v = (double)p.X * x + (double)p.Y * y + (double)p.Z * z;
                lo = Math.Min(lo, v);
                hi = Math.Max(hi, v);
            }
            return (lo, hi);
        }
        if (a.TriangleCount == 0 || b.TriangleCount == 0) return null;
        double widest = SurfaceTolerance;
        for (int x = 0; x <= 1; x++)
        for (int y = -1; y <= 1; y++)
        for (int z = -1; z <= 1; z++)
        {
            if (x == 0 && (y < 0 || y == 0 && z <= 0)) continue;
            var left = Interval(a, x, y, z);
            var right = Interval(b, x, y, z);
            double gap = Math.Max(left.Low - right.High, right.Low - left.High) / Math.Sqrt(x*x + y*y + z*z);
            if (double.IsFinite(gap)) widest = Math.Max(widest, gap);
        }
        return widest > SurfaceTolerance ? widest : null;
    }

    public int Boxed => _facts.Count;
    public int BoxedNoGeometry, BoxedMarkers, BoxedFxVolumes;

    public StateEvaluator(ContactIndex cidx, SwitchIndex sx) : this(cidx, sx, false) { }

    internal StateEvaluator(ContactIndex cidx, SwitchIndex sx, bool allowLegacyBoundsOverlapForProof)
    {
        Contact = cidx; Switches = sx;
        _allowLegacyBoundsOverlapForProof = allowLegacyBoundsOverlapForProof;
        // Every winning, undeleted reference with geometry, WHATEVER its enable state — the arm decides who is there.
        foreach (var (key, snaps) in Index.History.Refs)
        {
            var s = snaps[^1];
            if (s.Deleted || Index.IsDeletedNow(key)) continue;
            var b = cidx.WinnerBase(key);
            if (b.IsNull) { if (Index.RefArm.TryGetValue(key, out var ta) && ta is not ("PlacedObject" or "PlacedNpc")) _why[key] = Why.PlacedTrap; continue; }
            if (Index.RefArm.TryGetValue(key, out var arm) && arm == "PlacedNpc") { _actors.Add(key); BoxedNoGeometry++; continue; }
            if (Index.TextureSetDiffuse.ContainsKey(b)) { _why[key] = Why.Decal; BoxedNoGeometry++; continue; }
            // A navcut box: its obstacle is the XPRM primitive, not a mesh (its base is a flagged marker with no drawn shape).
            if (sx.IsNavcut(key))
            {
                if (!Index.RefPrimitive.TryGetValue(key, out var prim)) continue;
                var nbox = SpatialOverlap.ToWorld(NavcutGeometry.ModelBox(prim), s.Pos, s.Rot, s.Scale);
                if (nbox.IsEmpty) continue;
                _facts[key] = (nbox, Role.Navcut, b);
                _boxes.Add(s.Space, nbox, key);
                continue;
            }
            // A marker draws nothing; one whose reference carries a primitive may still block by it (station Q), so the two are
            // counted apart: the first set aside, the second awaiting the optional measurement table.
            if (cidx.IsMarker(b))
            {
                BoxedMarkers++;
                if (Index.RefPrimitive.TryGetValue(key, out var marker))
                {
                    _markerPrimitive[key] = (b, s);
                    IndexMarkerEnvelope(key, s, marker);
                }
                else _marker.Add(key);
                continue;
            }
            // A light, activator or door with no model has no body: nothing to box, and nothing the check failed to judge.
            if (cidx.IsBodiless(b)) { _bodiless[key] = cidx.BodilessType(b); continue; }
            string type = Index.BaseInfo.TryGetValue(b, out var bi) ? bi.Type : "?";
            // Unknowns (including OBND fallback) still belong to the unmeasured population.
            // Only a decoded exclusion can remove a base from it. Collision has separate roles.
            var g = cidx.GeomOf(b);
            // Only a failed or partial collision read qualifies. A decoded render-only mesh, phantom or
            // known bodiless record cannot become an unknown support just by having bounds.
            if (cidx.SupportReadErrors.ContainsKey(b) && cidx.IsPhysicalType(b))
            {
                if (cidx.SupportBounds.TryGetValue(b, out var local) && s.Scale > 0 && float.IsFinite(s.Scale))
                    IndexEnvelope(key, s, SpatialOverlap.ToWorld(local, s.Pos, s.Rot, s.Scale));
                else
                {
                    if (!_unbounded.TryGetValue(s.Space, out var refs)) _unbounded[s.Space] = refs = [];
                    refs.Add(key);
                }
            }
            bool excluded = g?.HasRenderSurface == false;
            if (Obstructing.Contains(type) && !excluded) _stateOverlapScope.Add(key);
            if (excluded)
            {
                BoxedFxVolumes++;
                if (!g!.HasGeometry) { _why[key] = Why.EffectVolume; continue; }
            }
            if (g is null || !g.HasGeometry) { BoxedNoGeometry++; continue; }
            var box = cidx.WorldBox(b, s);
            if (box.IsEmpty) { BoxedNoGeometry++; continue; }
            var role = Role.None;
            float dim = MathF.Max(box.Max.X - box.Min.X, MathF.Max(box.Max.Y - box.Min.Y, box.Max.Z - box.Min.Z));
            if (Obstructing.Contains(type) && dim <= MaxDim && !excluded) role |= Role.Obstructing;
            if (cidx.IsDependentType(b) && g.CanDepend && dim <= cidx.MaxDependentDim) role |= Role.Dependent;
            if (cidx.IsPhysicalType(b) && g.CanHost) role |= Role.Physical;
            if (cidx.IsHostType(b) && g.CanHost && dim >= cidx.MinHostDim && dim <= cidx.MaxHostDim) role |= Role.Host;
            if (role == Role.None)
            {
                _why[key] = excluded ? Why.EffectVolume : dim > MaxDim ? Why.OverSizeCap
                    : !Obstructing.Contains(type) && !cidx.IsDependentType(b) && !cidx.IsPhysicalType(b) && !cidx.IsHostType(b) ? Why.TypeOutsideRoles : Why.None;
                continue;
            }
            if ((role & Role.Dependent) != 0 && g.DepSrc == 'c') _maxItemPad = MathF.Max(_maxItemPad, g.DepRadiusMax * s.Scale);
            _facts[key] = (box, role, b);
            _boxes.Add(s.Space, box, key);
        }
    }

    public bool HasBox(FormKey k) => _facts.ContainsKey(k);
    readonly Dictionary<FormKey, string> _bodiless = new();
    readonly HashSet<FormKey> _marker = new();
    enum Why { None, PlacedTrap, Decal, EffectVolume, OverSizeCap, TypeOutsideRoles }
    readonly HashSet<FormKey> _actors = new();
    readonly Dictionary<FormKey, Why> _why = new();
    readonly Dictionary<FormKey, (FormKey Base, Snap Pose)> _markerPrimitive = new();
    readonly float _maxItemPad;
    readonly HashSet<FormKey> _nonSolid = new();
    readonly Dictionary<FormKey, ContactIndex.ItemSupportBox> _supports = new();
    readonly Dictionary<FormKey, Aabb> _measuredExtents = new();

    readonly Dictionary<FormKey, List<FormKey>> _unbounded = new();
    // A marker or unreadable model can be present in both arms without ever becoming a measured host. Keep its
    // search envelope separate from _boxes: proximity can withhold a loss, never prove support.
    readonly BoxHash<FormKey> _supportEnvelopes = new();
    readonly List<(FormKey Space, FormKey Key, Aabb Bounds)> _largeEnvelopes = new();

    void IndexMarkerEnvelope(FormKey key, Snap pose, PlacedPrimitiveInfo prim)
    {
        var model = NavcutGeometry.ModelBox(prim);
        Aabb bounds;
        if (!model.IsEmpty && pose.Scale > 0 && prim.Bounds.X > 0 && prim.Bounds.Y > 0 && prim.Bounds.Z > 0)
            bounds = SpatialOverlap.ToWorld(model, pose.Pos, pose.Rot, pose.Scale);
        else
        {
            // Same conservative envelope as NavcutRule.Reach for an unmodelled shape.
            // In particular, never give a sphere a box's measured top surface.
            var b = prim.Bounds;
            float r = MathF.Sqrt(b.X * b.X + b.Y * b.Y + b.Z * b.Z) * MathF.Abs(pose.Scale);
            var p = pose.Pos;
            bounds = new(new(p.X - r, p.Y - r, p.Z - r), new(p.X + r, p.Y + r, p.Z + r), false);
        }
        IndexEnvelope(key, pose, bounds);
    }

    void IndexEnvelope(FormKey key, Snap pose, Aabb bounds)
    {
        if (_supportEnvelopes.WithinWorkBudget(bounds, 0, 4096)) _supportEnvelopes.Add(pose.Space, bounds, key);
        else _largeEnvelopes.Add((pose.Space, key, bounds));
    }

    float MarkerBand(FormKey item) => Contact.BoxBand +
        (Index.History.Winning(item) is { } snap ? Contact.ItemPad(Contact.WinnerBase(item), snap) : 0f);

    IEnumerable<FormKey> PossibleSupports(FormKey space, Aabb item, float band)
    {
        foreach (var (key, _, d) in _supportEnvelopes.Near(space, item, band))
            if (d <= Contact.BoxBand || _markerPrimitive.ContainsKey(key)) yield return key;
        foreach (var (s, key, box) in _largeEnvelopes)
            if (s == space && SpatialOverlap.BoxDistance(item, box) <= (_markerPrimitive.ContainsKey(key) ? band : Contact.BoxBand)) yield return key;
    }

    public static string ContactLimit(ContactVerdict? verdict) =>
        verdict == ContactVerdict.Stranded ? " Whether the item falls depends on in-game physics." : "";

    string MissingSupportReason(FormKey key)
    {
        if (!_markerPrimitive.TryGetValue(key, out var marker)) return Contact.SupportReadErrors[Contact.WinnerBase(key)];
        var pose = marker.Pose;
        var prim = Index.RefPrimitive[key];
        if (_measuredExtents.ContainsKey(key))
            return prim.Type == "Sphere" ? "the item lies near a curved marker and its contact point could not be measured"
                : "the marker is tilted and this item could slide off";
        if (!NavcutGeometry.Modelled(prim)) return "a nearby invisible marker has a shape SkyWright cannot measure";
        if (!(MathF.Abs(pose.Scale - 1f) <= 1e-4f)) return "the box scale was outside the measured range";
        if (pose.Rot.X != 0 || pose.Rot.Y != 0) return "the marker top is tilted";
        if (PrimitiveTable is null) return "this scan received no measurements of which invisible boxes can support items";
        // An unread layer is its own reason: the box may well have a measurement under the layer it really has.
        if (PrimitiveSolidity.LayerLimit(Index.RefCollisionLayer.TryGetValue(key, out var layer) ? layer : null, Index.CollisionLayers) is { } unread)
            return unread;
        if (Measurement(key) is not { } m) return "this kind of invisible box has no recorded measurement";
        return m.Stops.Contains("items") ? "the marker bounds could not be read" : "item collision was not measured";
    }

    /// <summary>Match the winning base and layer once before parallel state evaluation.</summary>
    PrimitiveMeasurement? Measurement(FormKey k)
    {
        if (PrimitiveTable is not { } table || !_markerPrimitive.TryGetValue(k, out var m) || !Index.RefPrimitive.TryGetValue(k, out var prim)) return null;
        string? btype = Index.BaseInfo.TryGetValue(m.Base, out var bi) ? bi.Type : null;
        var facts = new PrimitiveFacts(m.Base.ToString(), btype, null, prim.Type, new Vector3(prim.Bounds.X / 2, prim.Bounds.Y / 2, prim.Bounds.Z / 2), m.Pose.Pos, m.Pose.Rot) { BaseDeleted = Index.BaseDeleted.Contains(m.Base) };
        uint? layer = Index.RefCollisionLayer.TryGetValue(k, out var li) ? li : null;
        if (PrimitiveSolidity.ForItemSurface(facts, m.Pose.Scale, layer, Index.CollisionLayers, table) is { } surface)
            return surface;
        PrimitiveSolidity.ForPlacement(facts, m.Pose.Scale, layer,
            Index.CollisionLayers, table, out var measurement);
        return measurement;
    }

    /// <summary>Whether any boxed reference within <paramref name="reach"/> of <paramref name="k"/>'s winning box (its winning space)
    /// satisfies <paramref name="pred"/>: the neighbourhood the contact half reads.</summary>
    public bool AnyNear(FormKey k, float reach, Func<FormKey, bool> pred)
    {
        if (!_facts.TryGetValue(k, out var f) || Index.History.Winning(k) is not { } w) return false;
        foreach (var (n, _, _) in _boxes.Near(w.Space, f.Box, reach))
            if (n != k && pred(n)) return true;
        return false;
    }

    /// <summary>The class for one state. <paramref name="isVanilla"/> / <paramref name="isUssep"/> classify a plugin index.</summary>
    public List<StateRow> Evaluate(StateArm arm, Func<int, bool> isVanilla, Func<int, bool> isUssep, StateTally tally)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var tm = Timer;
        long t0 = tm is null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
        long Lap(ref long bucket) { long now = System.Diagnostics.Stopwatch.GetTimestamp(); Interlocked.Add(ref bucket, now - t0); t0 = now; return now; }
        var rows = new List<StateRow>();
        var sx = Switches;
        var facts = arm.Wrap(sx.WinnerFacts, sx.Baseline);
        var memo = new Dictionary<FormKey, EnableResolution>();
        bool InState(FormKey k) => EnableState.Resolve(k, facts, memo).Enabled;
        // A support is credited only when its chain of switches was read to the end.
        bool SureInState(FormKey k) => EnableState.Resolve(k, facts, memo) is { Enabled: true, Resolved: true };
        bool InBase(FormKey k) => sx.Baseline(k).Enabled;
        bool Placed(FormKey k) => Index.History.Winning(k) is { Deleted: false } && !Index.IsDeletedNow(k);
        // One gap per item on arrival, or per host/item pair on departure. Keep every
        // candidate separately. An unlocated mesh cannot establish proximity to any item.
        var checkedSpaces = new HashSet<FormKey>();
        var missingMarkerContacts = new HashSet<(FormKey Item, FormKey Marker)>();
        // Retain both supporting and ruled-out placement-specific markers, including candidates
        // which the original, deliberately generous primitive neighbourhood admitted.
        void MarkerContacts(FormKey? host, FormKey item, FormKey space, Aabb box)
        {
            if (_measuredExtents.Count == 0 || !Contact.IsCollisionItem(Contact.WinnerBase(item))) return;
            float band = MarkerBand(item);
            foreach (var k in PossibleSupports(space, box, band))
            {
                if (k == host || k == item || !_measuredExtents.TryGetValue(k, out var extent) || !Placed(k) || !InState(k)) continue;
                var distance = SpatialOverlap.BoxDistance(box, extent);
                string result;
                float? gap = null, coreGap = null;
                if (distance > band)
                {
                    result = "outside the marker";
                    gap = distance;
                }
                else if (_supports.TryGetValue(k, out var support))
                {
                    var history = Index.History.Of(item)!;
                    var reading = Contact.PairContact(item, history.Count-1, Contact.WinnerBase(item), history[^1],
                        k, Index.History.Of(k)!.Count-1, support.Base, support.Pose, support: support);
                    result = "the item's full collision surface, including its radius, could not be read";
                    if (reading != null)
                    {
                        var hit = reading.Contact;
                        if (float.IsFinite(hit.FacingDistance) && hit.FacingDistance < Contact.Reach) gap = hit.FacingDistance;
                        if (float.IsFinite(reading.CoreGap) && reading.CoreGap < Contact.Reach) coreGap = reading.CoreGap;
                        result = Contact.SupportsItem(hit) ? "top under the item" : "no supporting top under the item";
                    }
                    else missingMarkerContacts.Add((item, k));
                }
                else result = MissingSupportReason(k);
                tally.MarkerContacts.Add((arm.Name, host, item, k, result, gap, coreGap));
            }
        }
        bool UncertainSupport(FormKey? host, FormKey item, FormKey space, Aabb box)
        {
            if (checkedSpaces.Add(space) && _unbounded.TryGetValue(space, out var refs))
                foreach (var k in refs)
                    if (Placed(k) && InState(k)) tally.UnboundedSupports.Add((arm.Name, k));

            int prior = tally.UnmeasuredSupports.Count;
            float band = MarkerBand(item);
            foreach (var k in PossibleSupports(space, box, band))
            {
                if (k == host || k == item || _nonSolid.Contains(k) || !Placed(k) || !InState(k)) continue;
                if (_supports.ContainsKey(k))
                {
                    if (missingMarkerContacts.Contains((item, k)))
                        tally.UnmeasuredSupports.Add((arm.Name, host, item, k, "the item's full collision surface, including its radius, could not be read"));
                    continue;
                }
                if (_measuredExtents.TryGetValue(k, out var extent) && SpatialOverlap.BoxDistance(box, extent) > band) continue;
                tally.UnmeasuredSupports.Add((arm.Name, host, item, k, MissingSupportReason(k)));
            }
            if (tally.UnmeasuredSupports.Count == prior) return false;
            tally.ContactUnmeasured++;
            return true;
        }
        var changes = arm.Changes(sx).ToList();
        var changed = new Dictionary<FormKey, (SwitchInfo Root, SetMember? Member, bool After)>();
        foreach (var c in changes) changed[c.Key] = (c.Root, c.Member, c.After);
        tally.States++; tally.Changes += changes.Count;
        StatePopulation Pop(int memberResp, int otherResp) => DetectorModel.ClassifyStatePopulation(isVanilla(memberResp), isVanilla(otherResp), isUssep(memberResp), isUssep(otherResp));
        bool SameSet(FormKey a, FormKey b) => changed.TryGetValue(a, out var ca) && changed.TryGetValue(b, out var cb) && ca.Root.Key == cb.Root.Key && ca.After == cb.After;
        int PlacerOf(FormKey k) => sx.PlacerOf(k);
        // The plugin whose work the reference's geometry IS: the later of its last placement step and its last base change
        // (a re-based vanilla shell piece is the re-baser's). The overlap pass's "responsible" plus the base half.
        int ResponsibleOf(FormKey k)
        {
            int r = Index.History.Winning(k)?.Plugin ?? -1;
            if (Index.BaseChanges.TryGetValue(k, out var bc) && bc.Count > 0 && bc[^1].Plugin > r) r = bc[^1].Plugin;
            return r;
        }

        if (tm is not null) Lap(ref tm.Setup);
        foreach (var (key, before, after, root, member) in changes)
        {
            if (KeyInScope is not null && !KeyInScope(key)) { tally.OutsidePopulation++; continue; }
            if (after) tally.Arrivals++; else tally.Departures++;
            if (member is null) tally.SwitchesThemselves++;
            if (!_allowLegacyBoundsOverlapForProof && _stateOverlapScope.Contains(key))
            {
                if (_unread.GetValueOrDefault(key) == "only editor markers")
                    tally.EditorOnlyChanges.Add((arm.Name, key));
                else if (!_surfaces.TryGetValue(key, out var surface))
                {
                    tally.StateOverlapUnmeasured++;
                    tally.SurfaceGaps.Add((arm.Name, key, null, _unread.GetValueOrDefault(key) ?? "no placed model supplied"));
                }
                else
                {
                    tally.SurfaceChanges++;
                    tally.LocatedChanges.Add((arm.Name, key, after));
                    foreach (var (n, _, _) in _renderBoxes.Near(surface.Pose.Space, surface.Bounds, .125f))
                    {
                        if (key == n || changed.ContainsKey(n) && (KeyInScope?.Invoke(n) ?? true) && PairKey(key,n).Item1 != key) continue;
                        var reading = MeasureSurfaces(arm, key, n);
                        if (reading.Physical == PhysicalState.Unmeasured)
                        {
                            tally.SurfaceGaps.Add((arm.Name, key, n, reading.Detail));
                            continue;
                        }
                        tally.PairsTested++;
                        bool crosses = reading.Physical == PhysicalState.Holds || reading.AtLoad;
                        var (verdict, _) = DetectorModel.StateDifferential(crosses && before && InBase(n), crosses && after && InState(n));
                        tally.SurfacePairs.Add((arm.Name, key, n, verdict, reading.Detail));
                        if (verdict is StateVerdict.Unchanged or StateVerdict.Absent) { tally.Unchanged++; continue; }
                        var other = _surfaces[n];
                        int owner = ResponsibleOf(key), neighbour = ResponsibleOf(n);
                        bool together = SameSet(key, n);
                        if (together) tally.SameSetPairs++;
                        rows.Add(new StateRow(arm.Name, root.Key, root.Owner, StateRowKind.Overlap, verdict, reading.Detail,
                            key, after, PlacerOf(key), member?.Attacher ?? sx.AttacherOf(key), surface.Base,
                            n, PlacerOf(n), other.Base, surface.Pose.Cell, surface.Pose.Space, surface.Pose.Interior,
                            Pop(owner, neighbour), together, SameAuthor: owner == neighbour, MemberResponsible: owner,
                            OtherResponsible: neighbour, Physical: reading.Physical, PhysicalDetail: reading.Detail));
                    }
                }
            }
            if (!_facts.TryGetValue(key, out var f))
            {
                if (_bodiless.TryGetValue(key, out var bt)) { if (bt == "Light") tally.NoBody++; else if (bt == "Activator") tally.NoBodyActivator++; else tally.NoBodyDoor++; }
                else if (_marker.Contains(key)) tally.EditorMarker++;
                else if (_actors.Contains(key))
                {
                    if (!after) { tally.ActorDeparts++; continue; }
                    string detail = "no placement reading (the route half is off)";
                    var p = ActorPlacement.Unmeasured;
                    if (ActorAt is not null && Index.History.Winning(key) is { } aw)
                    {
                        var at = aw.Pos;
                        var body = new Aabb(new Vec3(at.X - RouteConnectivity.DefaultCapsuleRadius, at.Y - RouteConnectivity.DefaultCapsuleRadius, at.Z),
                                            new Vec3(at.X + RouteConnectivity.DefaultCapsuleRadius, at.Y + RouteConnectivity.DefaultCapsuleRadius, at.Z + ActorSearchTop), false);
                        var near = new List<FormKey>();
                        foreach (var (n, _, _) in _boxes.Near(aw.Space, body, 0f))
                            if (n != key && (_facts[n].Role & Role.Physical) != 0 && Placed(n) && InState(n)) near.Add(n);
                        p = ActorAt(arm, key, near, out detail);
                    }
                    switch (p)
                    {
                        case ActorPlacement.Clear: tally.ActorClear++; break;
                        case ActorPlacement.OffNavmesh: tally.ActorOffNavmesh++; break;
                        case ActorPlacement.InSolid: tally.ActorInSolid++; break;
                        case ActorPlacement.Floating: tally.ActorFloating++; break;
                        case ActorPlacement.Buried: tally.ActorBuried++; break;
                        default: tally.ActorUnmeasured++; break;
                    }
                    tally.ActorCensus.Add((arm.Name, key, p, detail));
                }
                else if (_markerPrimitive.ContainsKey(key))
                {
                    if (_nonSolid.Contains(key)) tally.MarkerPrimitiveNotSolid++; else tally.MarkerPrimitive++;
                }
                else switch (_why.GetValueOrDefault(key))
                {
                    case Why.PlacedTrap: tally.PlacedTrap++; tally.PlacedTrapCensus.Add((arm.Name, key)); break;
                    case Why.Decal: tally.Decal++; break;
                    case Why.EffectVolume: tally.EffectVolume++; break;
                    case Why.OverSizeCap: tally.OverSizeCap++; break;
                    case Why.TypeOutsideRoles: tally.TypeOutsideRoles++; break;
                    default: tally.NoBox++; break;
                }
                continue;
            }
            bool itemSupport = (f.Role & Role.ItemSupport) != 0;
            if (itemSupport || (f.Role & Role.PrimitiveBox) != 0) tally.MarkerPrimitiveSolid++;
            var win = Index.History.Winning(key)!.Value;
            int placer = PlacerOf(key), attacher = member?.Attacher ?? sx.AttacherOf(key), resp = ResponsibleOf(key);
            bool interior = win.Interior;

            // ---- OVERLAP ----
            // Only the historical fixture uses contact boxes as an overlap predicate.
            if ((f.Role & Role.Obstructing) != 0 && _allowLegacyBoundsOverlapForProof)
            {
                foreach (var (n, nbox, _) in _boxes.Near(win.Space, f.Box, 0f))
                {
                    if (n == key) continue;
                    var nf = _facts[n];
                    if ((nf.Role & Role.Obstructing) == 0) continue;
                    bool nChanged = changed.ContainsKey(n);
                    if (nChanged && string.CompareOrdinal(key.ToString(), n.ToString()) > 0) continue;   // the pair once
                    var ov = OverlapIndex.Overlap(f.Box, nbox);
                    if (ov is not { } o || o.MinDepth < MinDepth || o.VolumeFraction < MinFrac) continue;
                    tally.PairsTested++;
                    bool inBase = before && InBase(n), inState = after && InState(n);
                    var (v, why) = DetectorModel.StateDifferential(inBase, inState);
                    if (v is StateVerdict.Unchanged or StateVerdict.Absent) { tally.Unchanged++; continue; }
                    bool same = SameSet(key, n);
                    if (same) tally.SameSetPairs++;
                    int nr = ResponsibleOf(n);
                    rows.Add(new StateRow(arm.Name, root.Key, root.Owner, StateRowKind.Overlap, v, why,
                        key, after, placer, attacher, f.Base, n, PlacerOf(n), nf.Base, win.Cell, win.Space, interior,
                        Pop(resp, nr), same, o.MinDepth, o.VolumeFraction, SameAuthor: resp == nr, MemberResponsible: resp, OtherResponsible: nr,
                        Physical: PhysicalState.Holds, PhysicalDetail: $"historical proof only: the boxes overlap {o.MinDepth:0}u deep, {o.VolumeFraction:0.00} of the smaller, in the {(v == StateVerdict.StateConditional ? "state" : "baseline")}"));
                }
            }

            if (tm is not null) Lap(ref tm.Other);
            // ---- ROUTE ----
            // a navcut box is a navmesh edit, never an obstacle (NavcutRule, B11): the route test of what a state brings in
            // reads the ground the state's navcut boxes leave (the probe's RouteAsk), and the box itself is never asked
            if (Route is not null && (f.Role & Role.Navcut) != 0 && !NavcutRule.Obstacle(isNavcut: true)) tally.RouteNavcutNeverObstacle++;
            if (Route is not null && (f.Role & (Role.Navcut | Role.Physical | Role.PrimitiveBox)) != 0 && NavcutRule.Obstacle(isNavcut: (f.Role & Role.Navcut) != 0))
            {
                bool navcut = false, pbox = (f.Role & Role.PrimitiveBox) != 0;
                // Memoised per (state, reference): the same reference measured in two different states can differ, because
                // each state has its own floor and band (Q27). Before then the memo was keyed on the reference alone.
                if (!_routeMemo.TryGetValue((arm.Name, key), out var rm)) { var v0 = Route(arm, key, navcut || pbox, out var w0); _routeMemo[(arm.Name, key)] = rm = (v0, w0); if (tm is not null) Interlocked.Increment(ref tm.RouteCalls); }
                else if (tm is not null) Interlocked.Increment(ref tm.RouteMemoHits);
                tally.RouteAsked++;
                if (rm.V is null || rm.V == RouteCutVerdict.Unjudgeable)
                {
                    tally.RouteUnjudged++;
                    if (rm.V == RouteCutVerdict.Unjudgeable && NavcutRule.CoverageKey(rm.Why) is { } ck) tally.RouteCutStand[ck] = tally.RouteCutStand.GetValueOrDefault(ck) + 1;
                }
                else if (rm.V == RouteCutVerdict.NoLine) tally.RouteNoLine++;
                else if (rm.V == RouteCutVerdict.Clipped) tally.RouteClipped++;
                else if (rm.V == RouteCutVerdict.None) tally.RouteNone++;
                else
                {
                    var (v, why) = DetectorModel.StateDifferential(before, after);
                    // A route row has no other reference: its other side is the switch that brings the obstacle in or takes it out.
                    rows.Add(new StateRow(arm.Name, root.Key, root.Owner, StateRowKind.Route, v,
                        pbox ? $"{rm.V}: {rm.Why}; the obstacle is an invisible collision box (a collision marker measured solid), so a picture shows nothing at it" : $"{rm.V}: {rm.Why}",
                        key, after, placer, attacher, f.Base, null, -1, FormKey.Null, win.Cell, win.Space, interior,
                        Pop(resp, root.Owner), false, Route: rm.V, Navcut: navcut, MemberResponsible: resp,
                        Physical: PhysicalState.Holds, PrimitiveBox: pbox,
                        PhysicalDetail: pbox ? $"{rm.V} on the cell's winning navmesh: a collision marker's box, measured solid (station Q: it stops the player); NPC pathing through it is not measured"
                                             : $"{rm.V} on the cell's winning navmesh"));
                }
            }

            if (tm is not null) Lap(ref tm.Route);
            // ---- CONTACT: a host leaves or arrives ----
            if ((f.Role & Role.Host) != 0 || (itemSupport && before && !after))
            {
                var snaps = Index.History.Of(key)!;
                int hostSnap = snaps.Count - 1;
                if (before && !after)
                {
                    tally.HostsLeaving++;
                    _hostsLeft[(arm.Name, key)] = true;
                    void Lost(FormKey item, PhysicalState state, string why) => _lostSupport[(arm.Name, key, item)] = (state, why);
                    try {
                    float search = itemSupport ? MathF.Max(Contact.Reach, Contact.BoxBand + _maxItemPad) : Contact.Reach;
                    foreach (var (d, dbox, _) in _boxes.Near(win.Space, f.Box, search))
                    {
                        if (d == key) continue;
                        var df = _facts[d];
                        if ((df.Role & Role.Dependent) == 0) continue;
                        if (itemSupport && !Contact.IsCollisionItem(df.Base)) continue;
                        if (!InBase(d) || !InState(d)) { if (InBase(d)) tally.DepsLeaving++; continue; }   // it leaves too, or was never there
                        if (SpatialOverlap.BoxDistance(dbox, f.Box) > (itemSupport ? MarkerBand(d) : Contact.BoxBand)) continue;
                        var dsnaps = Index.History.Of(d)!; var dwin = dsnaps[^1];
                        var auth = Contact.PairContact(d, dsnaps.Count - 1, df.Base, dwin, key, hostSnap, f.Base, win,
                            support: _supports.GetValueOrDefault(key));
                        if (auth is null)
                        {
                            if (itemSupport) tally.UnmeasuredSupports.Add((arm.Name, key, d, key,
                                "the item's full collision surface, including its radius, could not be read before the box disappeared"));
                            tally.MissingContactGeometry++;
                            tally.ContactUnmeasured++;
                            Lost(d, PhysicalState.Unmeasured, "the item's collision surface could not be read against the object that disappears");
                            continue;
                        }
                        var motion = Contact.MotionOf(df.Base);
                        var f0 = new DetectorModel.ContactFacts(true, true, true, auth.Contact.FacingDistance, auth.Contact.EffectivePenetration, auth.Contact.NormalUp,
                            false, false, false, false, float.NaN, float.NaN, false, motion);
                        var r0 = DetectorModel.PlacementContact(f0, Contact.Epsilon, Contact.SupportCos, Contact.AttachCos);
                        if (r0.Relation == ContactRelation.None)                              // it was not on this host
                        { Lost(d, PhysicalState.Gone, "the item does not touch the object that disappears"); continue; }
                        if (itemSupport && (r0.Relation != ContactRelation.Supported || !Contact.SupportsItem(auth.Contact)))
                        { Lost(d, PhysicalState.Gone, "the invisible collision box is not under the item"); continue; }
                        // The state arm: everything physical and enabled in the state, the departed host excluded.
                        bool anyUnsure = false;
                        (Snap, int)? Standing(FormKey k, bool unsure)
                        {
                            if (k == key || (_facts[k].Role & (Role.Physical | Role.ItemSupport)) == 0 || !Placed(k) || !InState(k)) return null;
                            if (!SureInState(k)) { anyUnsure = true; if (!unsure) return null; }
                            return (Index.History.Winning(k)!.Value, Index.History.Of(k)!.Count - 1);
                        }
                        var best = Contact.BestContact(d, dsnaps.Count - 1, df.Base, dwin, dbox, _boxes,
                            k => Standing(k, unsure: false), (k, _) => Contact.WinnerBase(k), out _, supports: _supports);
                        var f1 = f0 with { WinnerMeasured = true, WinnerDistance = best?.Contact.FacingDistance ?? Contact.Reach, WinnerPenetration = best?.Contact.EffectivePenetration ?? 0f,
                                           WinnerContactIsHost = false, WinnerAgainstExtent = best?.AgainstExtent ?? float.NaN };
                        var r = DetectorModel.PlacementContact(f1, Contact.Epsilon, Contact.SupportCos, Contact.AttachCos);
                        MarkerContacts(key, d, dwin.Space, dbox);
                        if (r.Verdict is ContactVerdict.ReSupported)
                        {
                            tally.ReSupported++;
                            Lost(d, PhysicalState.Gone, "something else that was measured holds the item when the object disappears");
                            continue;
                        }
                        if (r.Verdict is not (ContactVerdict.Stranded or ContactVerdict.Orphaned or ContactVerdict.Sunk))
                        {
                            tally.IndeterminateContact++; tally.ContactUnmeasured++;
                            Lost(d, PhysicalState.Unmeasured, "what the item touches under this condition could not be classified");
                            continue;
                        }
                        // A spare support whose own switch could not be followed may or may not be there: it repairs nothing and it
                        // leaves the loss unproved. One that is not touching the item changes nothing.
                        if (r.Verdict != ContactVerdict.Sunk && anyUnsure
                            && Contact.BestContact(d, dsnaps.Count - 1, df.Base, dwin, dbox, _boxes, k => Standing(k, unsure: true),
                                (k, _) => Contact.WinnerBase(k), out _, supports: _supports) is { } spare
                            && ContactIndex.Touches(spare.Contact.EffectivePenetration, spare.Contact.FacingDistance, Contact.Epsilon))
                        {
                            tally.ContactUnmeasured++;
                            Lost(d, PhysicalState.Unmeasured, "another object may hold the item, but the switch that object depends on could not be read");
                            continue;
                        }
                        // A real replacement above settles the question. An unreadable neighbour can
                        // defeat a loss of support, but cannot erase a measured penetration.
                        bool movable = motion == DependentMotion.Movable;
                        if (movable && r.Verdict == ContactVerdict.Stranded && UncertainSupport(key, d, dwin.Space, dbox))
                        { Lost(d, PhysicalState.Unmeasured, "something near the item that might hold it could not be measured"); continue; }
                        var (v, why) = DetectorModel.StateDifferential(false, true);
                        int dr = ResponsibleOf(d);
                        // A flip is not a cell load. A missing neighbour supplies a search limit, not a distance.
                        string detail = r.Verdict == ContactVerdict.Sunk ? $"{f1.WinnerPenetration:0.#}u inside something in the state"
                            : movable ? $"no other measured contact within {Contact.Epsilon:0.#}u"
                            : $"touches nothing within {Contact.Epsilon:0.#}u in the state (nearest {f1.WinnerDistance:0.#}u)";
                        string outcome = r.Verdict == ContactVerdict.Sunk ? $"The item sits {detail}" : $"The item has {detail}";
                        string host = itemSupport ? "invisible collision box" : "object";
                        string role = r.Relation == ContactRelation.Supported ? "supporting" : "touching";
                        string reason = movable
                            ? $"{r.Verdict}: the {host} {role} the item disappears. {outcome}.{ContactLimit(r.Verdict)}"
                            : $"{r.Verdict}: the host leaves with the flip — {r.Why}";
                        bool noReading = movable && best is null;
                        rows.Add(new StateRow(arm.Name, root.Key, root.Owner, StateRowKind.Contact, v, reason,
                            key, false, placer, attacher, f.Base, d, PlacerOf(d), df.Base, dwin.Cell, win.Space, interior,
                            Pop(resp, dr), SameSet(key, d), SameAuthor: resp == dr, MemberResponsible: resp, OtherResponsible: dr, PrimitiveBox: itemSupport,
                            ContactVerdict: r.Verdict, Relation: r.Relation, Distance: noReading ? float.NaN : f1.WinnerDistance,
                            Penetration: noReading ? float.NaN : f1.WinnerPenetration, RawDistance: best?.RawDistance ?? float.NaN, Motion: motion,
                            Physical: PhysicalState.Holds, PhysicalDetail: detail));
                        Lost(d, PhysicalState.Holds, detail);
                    }
                    } finally { if (tm is not null) Lap(ref tm.HostLeaving); }
                }
                else if (!before && after)
                {
                    tally.HostsArriving++;
                    try {
                    foreach (var (d, dbox, _) in _boxes.Near(win.Space, f.Box, Contact.BoxBand))
                    {
                        if (d == key) continue;
                        var df = _facts[d];
                        if ((df.Role & Role.Dependent) == 0 || !InState(d)) continue;
                        if (SpatialOverlap.BoxDistance(dbox, f.Box) > Contact.BoxBand) continue;
                        var dsnaps = Index.History.Of(d)!; var dwin = dsnaps[^1];
                        var c = Contact.PairContact(d, dsnaps.Count - 1, df.Base, dwin, key, hostSnap, f.Base, win);
                        if (c is null) { tally.MissingContactGeometry++; tally.ContactUnmeasured++; continue; }
                        bool same = SameSet(key, d);
                        if (c.Contact.EffectivePenetration > Contact.Epsilon)
                        {
                            bool refused = !float.IsNaN(c.AgainstExtent) && c.Contact.EffectivePenetration > c.AgainstExtent;   // R4
                            if (refused) { tally.ExcessiveDepth++; tally.ContactUnmeasured++; continue; }
                            if (same) tally.SameSetPairs++;
                            int dr2 = ResponsibleOf(d);
                            rows.Add(new StateRow(arm.Name, root.Key, root.Owner, StateRowKind.Contact, StateVerdict.StateConditional, $"Sunk: the arriving host encloses the dependent {c.Contact.EffectivePenetration:0.#}u deep",
                                key, true, placer, attacher, f.Base, d, PlacerOf(d), df.Base, dwin.Cell, win.Space, interior, Pop(resp, dr2), same, SameAuthor: resp == dr2, MemberResponsible: resp, OtherResponsible: dr2,
                                ContactVerdict: ContactVerdict.Sunk, Relation: ContactRelation.None, Distance: c.Contact.FacingDistance, Penetration: c.Contact.EffectivePenetration, Motion: Contact.MotionOf(df.Base),
                                Physical: PhysicalState.Holds, PhysicalDetail: $"{c.Contact.EffectivePenetration:0.#}u inside the arrived host"));
                        }
                        else if (c.Contact.FacingDistance <= Contact.Epsilon) tally.ReSupported++;
                    }
                    } finally { if (tm is not null) Lap(ref tm.HostArriving); }
                }
            }

            // ---- CONTACT: a dependent arrives ----
            if (tm is not null) Lap(ref tm.Other);
            if ((f.Role & Role.Dependent) != 0 && !before && after)
            {
                tally.DepsArriving++;
                try {
                var dsnaps = Index.History.Of(key)!;
                MarkerContacts(null, key, win.Space, f.Box);
                var best = Contact.BestContact(key, dsnaps.Count - 1, f.Base, win, f.Box, _boxes,
                    k => k != key && (_facts[k].Role & (Role.Physical | Role.ItemSupport)) != 0 && Placed(k) && InState(k) ? (Index.History.Winning(k)!.Value, Index.History.Of(k)!.Count - 1) : null,
                    (k, _) => Contact.WinnerBase(k), out _, supports: _supports);
                var motion = Contact.MotionOf(f.Base);
                if (best is not null && best.Contact.EffectivePenetration > Contact.Epsilon && (float.IsNaN(best.AgainstExtent) || best.Contact.EffectivePenetration <= best.AgainstExtent))
                {
                    bool same = SameSet(key, best.Against);
                    if (same) tally.SameSetPairs++;
                    int ar = ResponsibleOf(best.Against);
                    rows.Add(new StateRow(arm.Name, root.Key, root.Owner, StateRowKind.Contact, StateVerdict.StateConditional, $"Sunk: the arriving dependent sits {best.Contact.EffectivePenetration:0.#}u inside something enabled in the state",
                        key, true, placer, attacher, f.Base, best.Against, PlacerOf(best.Against), Contact.WinnerBase(best.Against), win.Cell, win.Space, interior, Pop(resp, ar), same, SameAuthor: resp == ar, MemberResponsible: resp, OtherResponsible: ar,
                        ContactVerdict: ContactVerdict.Sunk, Distance: best.Contact.FacingDistance, Penetration: best.Contact.EffectivePenetration, RawDistance: best.RawDistance, Motion: motion,
                        Physical: PhysicalState.Holds, PhysicalDetail: $"{best.Contact.EffectivePenetration:0.#}u inside {best.Against}", MemberDepends: true));
                }
                else if (best is not null && best.Contact.FacingDistance <= Contact.Epsilon) tally.TouchingOnArrival++;
                else
                {
                    if (Contact.IsCollisionItem(f.Base) && UncertainSupport(null, key, win.Space, f.Box)) continue;
                    // Floating on arrival. A row only when a plugin later than the member's own placement moved something the
                    // member's surface touched where that thing stood before — the Stranded shape with the flip as the moment it
                    // shows; else the set shipped floating, tallied. Being near a moved object says nothing about having rested on it.
                    tally.FloatingOnArrival++;
                    if (MovedSupport(key, dsnaps, f, win, k => Placed(k) && InState(k)) is { } near)
                    {
                            float nearD = best?.Contact.FacingDistance ?? float.NaN;
                            string stands = $"touches nothing within {Contact.Epsilon:0.#}u in the state; it touched {near} before a later plugin moved that object";
                            rows.Add(new StateRow(arm.Name, root.Key, root.Owner, StateRowKind.Contact, StateVerdict.StateConditional,
                                $"Stranded on arrival: {stands}",
                                key, true, placer, attacher, f.Base, near, PlacerOf(near), Contact.WinnerBase(near), win.Cell, win.Space, interior, Pop(resp, ResponsibleOf(near)), SameSet(key, near), SameAuthor: resp == ResponsibleOf(near), MemberResponsible: resp, OtherResponsible: ResponsibleOf(near),
                                ContactVerdict: ContactVerdict.Stranded, Distance: nearD, Penetration: 0f, RawDistance: best?.RawDistance ?? float.NaN, Motion: motion,
                                Physical: PhysicalState.Holds, PhysicalDetail: stands));
                    }
                }
                } finally { if (tm is not null) Lap(ref tm.DependentArriving); }
            }
            if (tm is not null) Lap(ref tm.Other);
        }
        tally.ElapsedMs += sw.Elapsed.TotalMilliseconds;
        return OnePerPair(rows, tally);
    }

    // Where the physical references a plugin moved stood before each move: what a stranded member may once have touched.
    Lazy<BoxHash<(FormKey Key, int Snap)>>? _earlierPlaces;
    readonly object _earlierGate = new();
    BoxHash<(FormKey Key, int Snap)> EarlierPlaces()
    {
        lock (_earlierGate) _earlierPlaces ??= new(() =>
        {
            var hash = new BoxHash<(FormKey, int)>();
            foreach (var (k, f) in _facts)
            {
                if ((f.Role & Role.Physical) == 0 || Index.History.Of(k) is not { Count: >= 2 } snaps) continue;
                for (int i = 0; i < snaps.Count - 1; i++)
                {
                    if (snaps[i].Deleted || !Moved(snaps[i], snaps[^1])) continue;
                    var box = Contact.WorldBox(Contact.BaseAt(k, snaps[i].Plugin), snaps[i]);
                    if (!box.IsEmpty && SpatialOverlap.IsFinite(box)) hash.Add(snaps[i].Space, box, (k, i));
                }
            }
            return hash;
        });
        return _earlierPlaces.Value;
    }

    static bool Moved(Snap from, Snap to) => from.Cell != to.Cell || PlacementHistory.Dist(from.Pos, to.Pos) > PlacementHistory.MoveThreshold;

    /// <summary>The object the member's own surface touched at the member's placement, where that object stood before a plugin later than
    /// the member's placement moved it: the closest such one, or null. Surfaces decide; a box only finds the candidates.</summary>
    FormKey? MovedSupport(FormKey member, IReadOnlyList<Snap> snaps, (Aabb Box, Role Role, FormKey Base) fact, Snap win, Func<FormKey, bool> there)
    {
        FormKey? found = null; float closest = float.PositiveInfinity;
        foreach (var ((k, i), _, _) in EarlierPlaces().Near(win.Space, fact.Box, Contact.BoxBand))
        {
            var ks = Index.History.Of(k)!;
            // the placement the member's author saw: the last one no later than the member's own
            if (k == member || ks[i].Plugin > win.Plugin || ks[i + 1].Plugin <= win.Plugin || !there(k)) continue;
            if (Contact.PairContact(member, snaps.Count - 1, fact.Base, win, k, i, Contact.BaseAt(k, win.Plugin), ks[i]) is not { } was) continue;
            if (!ContactIndex.Touches(was.Contact.EffectivePenetration, was.Contact.FacingDistance, Contact.Epsilon)) continue;
            if (was.Contact.FacingDistance < closest || found is null) { closest = was.Contact.FacingDistance; found = k; }
        }
        return found;
    }

    /// <summary>One row per pair: the host pass and the dependent pass can each write a Sunk row for the same two references in one
    /// state, sometimes read in the two directions (each one's deepest vertex inside the other's solid). They are one clip in the
    /// game, so they are one row. Each reading is a lower bound on the move that clears the clip, so the deeper is kept; on equal
    /// depth (the same direction read twice) the dependent pass's row is kept. The kept row takes the pair's first row's place.</summary>
    static List<StateRow> OnePerPair(List<StateRow> rows, StateTally tally)
    {
        var at = new Dictionary<(FormKey, FormKey), int>();
        var kept = new List<StateRow>(rows.Count);
        foreach (var r in rows)
        {
            if (r.Kind != StateRowKind.Contact || r.ContactVerdict != ContactVerdict.Sunk || r.Other is not { } o) { kept.Add(r); continue; }
            var pair = PairKey(r.Member, o);
            if (!at.TryGetValue(pair, out var i)) { at[pair] = kept.Count; kept.Add(r); continue; }
            tally.MergedContactRows++;
            if (Deeper(r, kept[i])) kept[i] = r;
        }
        return kept;
    }

    static (FormKey, FormKey) PairKey(FormKey a, FormKey b) => string.CompareOrdinal(a.ToString(), b.ToString()) <= 0 ? (a, b) : (b, a);

    static bool Deeper(StateRow a, StateRow b) => a.Penetration != b.Penetration ? a.Penetration > b.Penetration : a.MemberDepends && !b.MemberDepends;

}
