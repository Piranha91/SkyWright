namespace SkyWright.Engine;

/// <summary>The head room for one NPC, asked by its own height: the ends when its very body was measured, otherwise open with the
/// reason and the measured bodies nearest to it in height, shorter and taller (several where they are equally near). The nearest
/// bodies are named and lend it nothing.</summary>
public sealed record AccessHeadRoomReading(AccessVerdictBand Verdict, bool BodyMeasured, string? Open, IReadOnlyList<AccessActorScope> NearestShorter, IReadOnlyList<AccessActorScope> NearestTaller);

public sealed partial class AccessCalibration
{
    /// <summary>The head room for the NPC the claim names. No rule between bodies exists: a height that was not measured is open,
    /// also between two measured ones that agree.</summary>
    public AccessHeadRoomReading HeadRoomFor(AccessScopeClaim claim)
    {
        const string id = AccessBehaviours.NpcHeadRoom;
        var v = ForScope(id, claim);
        var measured = Entry(id).AppliesTo?.Actors ?? [];
        if (claim.Actor is { } own && measured.Any(a => a.Matches(own))) return new(v, true, v.StrictHeldOpen, [], []);
        // only bodies like this one in all but height are compared with it; for any other the scope's own sentence stands
        if (claim.Actor is not { } body || !float.IsFinite(body.LoadScale) || body.LoadScale <= 0) return new(v, false, v.StrictHeldOpen, [], []);
        var like = measured.Where(a => a.Body == body.Body && a.Underside == body.Underside && a.Gait == body.Gait).ToList();
        if (like.Count == 0) return new(v, false, v.StrictHeldOpen, [], []);
        float h = body.LoadScale;
        bool Same(float a, float b) => MathF.Abs(a - b) < 1e-3f;
        List<AccessActorScope> Nearest(IEnumerable<AccessActorScope> side) => side.ToList() is { Count: > 0 } s ? s.Where(a => Same(MathF.Abs(a.LoadScale - h), s.Min(x => MathF.Abs(x.LoadScale - h)))).ToList() : [];
        string Named(IReadOnlyList<AccessActorScope> some) => string.Join(" and ", some.Select(Describe));
        string why;
        List<AccessActorScope> shorter, taller;
        if (like.Where(a => Same(a.LoadScale, h)).ToList() is { Count: > 0 } same)
        {
            (shorter, taller) = (same, same);
            why = $"'{id}' is open for this NPC: its height, load-time scale {Num(h)}, was measured only on a body built up another way ({Named(same)}), and one body lends another nothing.";
        }
        else
        {
            (shorter, taller) = (Nearest(like.Where(a => a.LoadScale < h)), Nearest(like.Where(a => a.LoadScale > h)));
            why = $"'{id}' is open for this NPC, load-time scale {Num(h)}: no body of this height was measured. "
                  + $"The nearest shorter: {(shorter.Count > 0 ? Named(shorter) : "none")}. The nearest taller: {(taller.Count > 0 ? Named(taller) : "none")}.";
        }
        why = Plain(why)!;
        return new(v with { GenerousHeldOpen = why, StrictHeldOpen = why }, false, why, shorter, taller);
    }
}
