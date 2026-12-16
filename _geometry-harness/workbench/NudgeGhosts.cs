using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using ViewProbe;
using Pose = ViewProbe.RefPlacementEdit.Pose;

namespace Workbench;

/// <summary>View-only suggestions. Sample the drawn surfaces beneath the object's footprint and
/// allow space for nearby walls. A rank is never evidence that the object fits.</summary>
internal static class NudgeGhosts
{
    internal sealed record Feedback(string Headline, bool Warning, string Detail)
    {
        internal static Feedback Failed(Exception ex) =>
            new("Couldn’t check this position", true, "Could not validate. " + ex.GetBaseException().Message);

        internal static Feedback From(NudgeProved proof)
        {
            var detail = proof.Word == "stopped" ? "Check stopped · Unchecked"
                : NudgeRule.DependencyIssue(proof.Note) is { } issue ? "Dependency check blocked this move. " + issue
                : proof.Banner.Replace("Staged move for ", "Candidate for ", StringComparison.Ordinal)
                    .Replace(" — try Nudge again or choose Discard edit.", ".", StringComparison.Ordinal);
            if (!proof.Confirmed)
                return new(proof.Word switch
                {
                    "route cut" => "Blocks a walking path",
                    "other edit" => "Check the other edits",
                    "new conflict" => "Creates a new conflict",
                    "still there" or "reclassified" => "Still overlaps",
                    "dependency refused" => "This object may need to stay here",
                    "dependencies not checked" => "Couldn’t check linked objects",
                    "stopped" => "Check stopped",
                    "not confirmed" => "Couldn’t fully verify this position",
                    _ => "Couldn’t verify this position"
                }, true, detail);

            if (proof.HasAdvisory) return new("Clears the overlap. Check quest links.", true, detail);
            if (proof.PathStillBlocked) return new("Clears the overlap. A path stays blocked.", true, detail);
            if (!proof.RoutesChecked) return new("Clears the overlap. Paths unchecked.", true, detail);
            if (proof.Word == "resolved here, but") return new("Clears this overlap. Other issues remain.", true, detail);
            return new("Clears the overlap", false, detail);
        }
    }

    internal sealed record HoverTip(string Headline, bool Warning, string Move, string? CheckAction);

    internal sealed record Choice(Pose Pose, bool Supported)
    {
        static readonly string[] Compass = ["N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE",
                                            "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW"];

        internal HoverTip Tip(int n, Pose home, Feedback? result, int checking = -1)
        {
            // Horizontal distance and height are separate. The full XYZ offset stays in the details.
            var d = new Vector2(Pose.Position.X - home.Position.X, Pose.Position.Y - home.Position.Y);
            var dz = Pose.Position.Z - home.Position.Z;
            int bearing = ((int)MathF.Round(MathF.Atan2(d.X, d.Y) * 8 / MathF.PI) + 16) % 16;
            var move = $"Position {n}";
            if (d.Length() >= .05f) move += FormattableString.Invariant($"   ·   {d.Length():0.#} units {Compass[bearing]}");
            if (MathF.Abs(dz) >= .05f) move += FormattableString.Invariant($"   ·   {MathF.Abs(dz):0.#} {(dz > 0 ? "up" : "down")}");
            if (checking == n - 1) return new("Checking…", false, move, null);
            return new(result?.Headline ?? (Supported ? "Unchecked" : "May float · Unchecked"),
                result?.Warning ?? !Supported, move, checking >= 0 ? null : result is null ? "check" : "recheck");
        }
    }

    internal readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C, bool Partner);

    // The viewer is Y-up. Work in Skyrim axes relative to the centre of the original footprint.
    internal static IEnumerable<Triangle> Nearby(IEnumerable<PickShape> shapes, FormKey key, FormKey other,
        Aabb box, Func<FormKey, bool> disabled)
    {
        var origin = new Vector3(box.Center.X, box.Min.Z, -box.Center.Y);
        var reach = new Vector3(NudgeRule.Cap + (box.Max.X - box.Min.X) / 2, 0, NudgeRule.Cap + (box.Max.Y - box.Min.Y) / 2);
        var lo = origin - reach - Vector3.UnitY * 24;
        var hi = origin + reach + Vector3.UnitY * (box.Max.Z - box.Min.Z + 16);
        Vector3 Local(Vector3 p) => new(p.X - origin.X, origin.Z - p.Z, p.Y - origin.Y);
        bool Outside(Vector3 a, Vector3 b) => a.X > hi.X || b.X < lo.X || a.Y > hi.Y || b.Y < lo.Y || a.Z > hi.Z || b.Z < lo.Z;
        foreach (var shape in shapes)
        {
            if (Outside(shape.Min, shape.Max) || shape.Kind is not (PickKind.Ref or PickKind.Terrain)) continue;
            if (shape.Kind == PickKind.Ref && (shape.Ref.RefKey == key || disabled(shape.Ref.RefKey))) continue;
            bool partner = shape.Kind == PickKind.Ref && shape.Ref.RefKey == other;
            var indices = shape.Tris;
            var v = shape.Verts;
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                var a = v[indices[i]]; var b = v[indices[i + 1]]; var c = v[indices[i + 2]];
                if (Outside(Vector3.Min(a, Vector3.Min(b, c)), Vector3.Max(a, Vector3.Max(b, c)))) continue;
                yield return new(Local(a), Local(b), Local(c), partner);
            }
        }
    }

    static Vector2 XY(Vector3 v) => new(v.X, v.Y);
    static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    // A horizontal cross section of a nearby obstruction, in units of the mover's half widths.
    readonly record struct Edge(Vector2 A, Vector2 D, float InvLength, bool Partner)
    {
        internal float DistanceSquared(Vector2 centre)
        {
            var p = centre - A;
            return (p - D * Math.Clamp(Vector2.Dot(p, D) * InvLength, 0, 1)).LengthSquared();
        }
    }

    internal static List<Choice> Rank(Pose home, Aabb box, Aabb peer, IEnumerable<Triangle> nearby, int count)
    {
        var radius = new Vector2(Math.Max(1, (box.Max.X - box.Min.X) / 2), Math.Max(1, (box.Max.Y - box.Min.Y) / 2));
        float height = Math.Max(1, box.Max.Z - box.Min.Z);
        var edges = new List<Edge>();
        var floors = new List<(Vector3 A, Vector3 U, Vector3 V, float Inv)>();
        foreach (var t in nearby)
        {
            var u = t.B - t.A; var v = t.C - t.A;
            var normal = Vector3.Cross(u, v);
            if (MathF.Abs(normal.Z) > 1e-4f && normal.Z * normal.Z >= .36f * normal.LengthSquared())
                floors.Add((t.A, u, v, 1 / normal.Z));
            // Slice at two heights so a broad building box does not hide an alcove or doorway.
            Slice(t, .3f * height);
            Slice(t, .75f * height);
        }

        void Slice(Triangle t, float z)
        {
            bool a = t.A.Z > z, b = t.B.Z > z, c = t.C.Z > z;
            if (a == b && b == c) return;
            var (tip, left, right) = a == b ? (t.C, t.A, t.B) : a == c ? (t.B, t.A, t.C) : (t.A, t.B, t.C);
            Vector2 At(Vector3 p) => XY(Vector3.Lerp(tip, p, (z - tip.Z) / (p.Z - tip.Z))) / radius;
            var from = At(left); var d = At(right) - from;
            edges.Add(new(from, d, 1 / Math.Max(1e-8f, d.LengthSquared()), t.Partner));
        }

        // Reject tall steps as support and keep the current height if the sample misses.
        float? Ground(Vector2 point)
        {
            float? best = null;
            foreach (var (a, u, v, inv) in floors)
            {
                var d = point - XY(a);
                float s = Cross(d, XY(v)) * inv;
                if (s < 0 || s > 1) continue;
                float q = Cross(XY(u), d) * inv;
                if (q < 0 || s + q > 1) continue;
                float z = a.Z + s * u.Z + q * v.Z;
                if (z is >= -24 and <= 16 && (best is null || z > best)) best = z;
            }
            return best;
        }

        var scored = new List<(Choice Choice, Vector2 Move, float Cost)>();
        foreach (var candidate in NudgeSearch.Promising(box, peer))
        {
            var d = candidate.Move;
            var xy = d / radius;
            float partner = 0, obstacle = 0;
            foreach (var e in edges)
            {
                float risk = 1 - e.DistanceSquared(xy);
                if (e.Partner) partner = Math.Max(partner, risk);
                else obstacle = Math.Max(obstacle, risk);
            }
            var floor = Ground(d);
            float dz = floor ?? 0;
            var dist = MathF.Sqrt(d.LengthSquared() + dz * dz);
            if (!float.IsFinite(dist) || dist > NudgeRule.Cap) continue;
            var p = home.Position;
            var pose = home with { Position = new Vec3(p.X + d.X, p.Y + d.Y, p.Z + dz) };
            float cost = dist + MathF.Abs(dz) + 200 * partner + 130 * obstacle + (floor is null ? 115 : 0);
            scored.Add((new(pose, floor.HasValue), d, cost));
        }

        var selected = new List<Vector2>();
        var result = new List<Choice>();
        // Prefer separate, clickable alternatives over three successive steps in the same direction.
        float gap = Math.Clamp(1.6f * Math.Max(radius.X, radius.Y), 20, 65);
        foreach (var (choice, move, _) in scored.OrderBy(s => s.Cost))
        {
            if (selected.Any(used => Vector2.DistanceSquared(used, move) < gap * gap)) continue;
            selected.Add(move);
            result.Add(choice);
            if (result.Count >= Math.Clamp(count, 1, Candidates.Max)) break;
        }
        return result;
    }
}
