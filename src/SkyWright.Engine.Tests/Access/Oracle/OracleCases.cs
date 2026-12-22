using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine.Tests.Access.Acceptance;
using SkyWright.Engine.Tests.Access.Contracts;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Oracle;

/// <summary>What the oracle's case tests share: the test calibration's declared values (read from the test file, never
/// restated), where a body stands to use a seat's entry (from the seat's own marker data and the engine's one owner of an
/// entry's sense), whether it can sweep from there into the seat, and whether a seat is usable.</summary>
static class OracleCase
{
    static readonly AccessCalibration Cal = AccessCalibration.ReadFile(AccessCalibrationTests.TestPath(), allowTest: true);
    public static AccessCalibration Calibration => Cal;

    static float Value(string id) => Cal.Band(id).Strict ?? throw new InvalidOperationException($"the test calibration leaves {id} open");

    public static float NpcRadius => Value(AccessBehaviours.NpcBodyRadius);
    public static float PlayerRadius => Value(AccessBehaviours.PlayerBodyRadius);
    public static float PlayerHeight => Value(AccessBehaviours.PlayerBodyHeight);
    public static float Pick => Value(AccessBehaviours.PlayerPickLength);
    public static float NpcStepUp => Value(AccessBehaviours.NpcStepUp);
    public static float PlayerStepUp => Value(AccessBehaviours.PlayerStepUp);
    public static float JumpStanding => Value(AccessBehaviours.PlayerJumpStandingHeight);
    public static float JumpRunning => Value(AccessBehaviours.PlayerJumpRunningHeight);
    public static float JumpGap => Value(AccessBehaviours.PlayerJumpGap);
    /// <summary>The highest top the player gets onto in the ordinary game: a step or a running jump.</summary>
    public static float PlayerClimb => MathF.Max(PlayerStepUp, MathF.Max(JumpStanding, JumpRunning));
    /// <summary>The declared sense of a seat's entry flags (the test files declare one; the shipped file leaves it open).</summary>
    public static string? Sense => FurnitureEntrySides.Sense(Cal);

    /// <summary>The eye above the feet (plan 2.6 step 6).</summary>
    public const float Eye = 120.5f;
    public static readonly Vector2 Arrival = new(64, 256);

    public static Vector2 XY(Vector3 v) => new(v.X, v.Y);

    /// <summary>For each entry flag of the seat: where a body of <paramref name="radius"/> stands to use it (4 u clear of the
    /// seat's body box along the approach) and the marker it sweeps to. The seat's body is the fixture's 48 x 48 box.</summary>
    public static List<(string Flag, Vector2 Stand, Vector2 Marker)> Stands(OracleScene o, FixtureRef seat, float radius)
    {
        var st = o.Seat(seat);
        var box = o.Of(seat).Single();
        Assert.True(box.Min == new Vector3(-24, -24, 0) && box.Max.X == 24 && box.Max.Y == 24, $"the seat {seat.Key} is not the fixture's 48 x 48 seat");
        var c = XY(st.Position);
        return st.Approaches(Sense).Select(a => (a.Flag, c + a.Direction * (24 + radius + 4), XY(st.Marker(a.Entry)))).ToList();
    }

    /// <summary>Whether a body of <paramref name="radius"/> moves from <paramref name="from"/> to <paramref name="to"/> on the
    /// floor without touching any box of the room but the seat's own (checked every unit).</summary>
    public static bool SweepClear(OracleScene o, FixtureRoom room, Vector2 from, Vector2 to, float radius, FormKey seat, float height = 128)
    {
        var boxes = o.In(room).Where(b => b.Ref != seat).ToList();
        int n = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(from, to)));
        for (int i = 0; i <= n; i++)
            if (OracleScene.BodyBlocked(boxes, Vector2.Lerp(from, to, i / (float)n), radius, 0, height)) return false;
        return true;
    }

    /// <summary>Whether some entry of the seat is usable by a body: its stand point reached and the sweep into the seat clear.</summary>
    public static bool SeatUsable(OracleScene o, FixtureRoom room, BodyReach reach, FixtureRef seat, float radius) =>
        Stands(o, seat, radius).Any(x => reach.ReachedNear(x.Stand, 4) && SweepClear(o, room, x.Stand, x.Marker, radius, seat.Key));

    /// <summary>Whether a reached stance has its eye within the pick length of the target's boxes (a place to stand to use it).</summary>
    public static bool StanceWithinReach(OracleScene o, BodyReach reach, FixtureRef target, float stanceStep = 4)
    {
        var boxes = o.Of(target).ToList();
        return reach.Points(stanceStep).Any(p => boxes.Any(b => Distance(b, new Vector3(p, Eye)) <= Pick));
    }

    /// <summary>The distance from a point to a box (turned about z only).</summary>
    public static float Distance(OracleBox b, Vector3 p)
    {
        var l = b.ToLocal(p);
        var d = Vector3.Max(Vector3.Max(b.Min - l, l - b.Max), Vector3.Zero);
        return d.Length() * b.Scale;
    }

    /// <summary>How close the reached floor comes to the outer edge of the ground slab <paramref name="ground"/> (the edge of
    /// the outdoor window in the fixture): 0 means a body stands on the edge.</summary>
    public static float GapToEdge(BodyReach reach, OracleBox ground)
    {
        float best = float.MaxValue;
        foreach (var p in reach.Points(4))
        {
            var l = ground.ToLocal(new Vector3(p, ground.WorldMaxZ));
            if (l.X < ground.Min.X || l.X > ground.Max.X || l.Y < ground.Min.Y || l.Y > ground.Max.Y) continue;
            best = MathF.Min(best, MathF.Min(MathF.Min(l.X - ground.Min.X, ground.Max.X - l.X), MathF.Min(l.Y - ground.Min.Y, ground.Max.Y - l.Y)));
        }
        return best;
    }

    /// <summary>The four sides of a seat by the engine's entry flags, and the word a sentence uses for each.</summary>
    public static readonly (string Flag, string Word)[] SideNames = [("Front", "front"), ("Left", "left"), ("Right", "right"), ("Behind", "back")];

    /// <summary>The floods a side reading needs, made once per scene and actor: the body of <paramref name="radius"/> and a
    /// point (radius 1) that ignores the seat itself, both from <paramref name="arrival"/> inside <paramref name="bounds"/>.</summary>
    public static (BodyReach Body, BodyReach Point) Floods(OracleScene o, FixtureRoom room, Vector2 arrival, float radius, (float, float, float, float) bounds) =>
        (o.Reach(room, arrival, radius, bounds: bounds), o.Reach(room, arrival, 1, bounds: bounds));

    /// <summary>How open each side of the seat is, physically, whatever its entry flags allow (plan 11.7): Open when a body of
    /// <paramref name="radius"/> stands on that side (4 u clear of the seat) and moves from there to the seat's marker without
    /// touching anything; Closed when no point from the arrival comes within 4 u of that side's face (an object flush against
    /// it, or the seat inside a solid); Narrowed otherwise (an opening a point gets through and the body does not).</summary>
    public static Dictionary<string, SeatSideOpening> Sides(OracleScene o, FixtureRoom room, FixtureRef seat, (BodyReach Body, BodyReach Point) floods, float radius)
    {
        var st = o.Seat(seat);
        var c = XY(st.Position);
        var marker = XY(st.Marker(st.Entries[0]));
        var sides = new Dictionary<string, SeatSideOpening>(StringComparer.Ordinal);
        foreach (var (flag, word) in SideNames)
        {
            var d = FurnitureEntrySides.ApproachFrom(Sense, st.Rotation.Z, 0, flag)!.Value;
            var across = new Vector2(-d.Y, d.X);
            var stand = c + d * (24 + radius + 4);
            if (floods.Body.ReachedNear(stand, 4) && SweepClear(o, room, stand, marker, radius, seat.Key)) { sides[word] = SeatSideOpening.Open; continue; }
            bool touched = false;
            for (float t = -20; t <= 20 && !touched; t += 4) touched = floods.Point.ReachedNear(c + d * 28 + across * t, 3);
            sides[word] = touched ? SeatSideOpening.Narrowed : SeatSideOpening.Closed;
        }
        return sides;
    }

    /// <summary>How many units of walking ground a wall stands across: its centre line, sampled every unit along its long
    /// side, counted where an undeleted navmesh triangle lies under it (the width a NpcWallUnmeasured reason states).</summary>
    public static int WalkingGroundSpan(OracleScene o, FixtureRoom room, FixtureRef wall)
    {
        var b = o.Of(wall).Single();
        var nav = o.Navmesh(room);
        bool alongX = b.Max.X - b.Min.X >= b.Max.Y - b.Min.Y;
        float lo = alongX ? b.Min.X : b.Min.Y, hi = alongX ? b.Max.X : b.Max.Y, mid = alongX ? (b.Min.Y + b.Max.Y) / 2 : (b.Min.X + b.Max.X) / 2;
        int covered = 0;
        for (float t = lo + 0.5f / b.Scale; t < hi; t += 1 / b.Scale)
            if (nav.At(XY(b.ToWorld(alongX ? new Vector3(t, mid, b.Min.Z) : new Vector3(mid, t, b.Min.Z)))) >= 0) covered++;
        return covered;
    }

    public static string Show(Dictionary<string, SeatSideOpening> sides) => string.Join(", ", sides.Select(p => $"{p.Key} {p.Value}"));
}
