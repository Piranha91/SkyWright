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
        // a body told apart by its race or sex alone is not a question of height: the scope's own sentence says so
        if (claim.Actor is { } stated && measured.Count > 0 && Identity(measured, stated) is not null) return new(v, false, v.StrictHeldOpen, [], []);
        // only bodies like this one in all but height are compared with it; for any other the scope's own sentence stands
        if (claim.Actor is not { } body || !float.IsFinite(body.LoadScale) || body.LoadScale <= 0) return new(v, false, v.StrictHeldOpen, [], []);
        var like = measured.Where(a => a.Body == body.Body && a.Underside == body.Underside && a.Gait == body.Gait).ToList();
        if (like.Count == 0) return new(v, false, v.StrictHeldOpen, [], []);
        float h = body.LoadScale;
        // a measured body stands at the scale the game loaded it at, where that was read
        static float Height(AccessActorScope a) => a.LoadedScale ?? a.LoadScale;
        bool Same(float a, float b) => MathF.Abs(a - b) < 1e-3f;
        List<AccessActorScope> Nearest(IEnumerable<AccessActorScope> side) => side.ToList() is { Count: > 0 } s ? s.Where(a => Same(MathF.Abs(Height(a) - h), s.Min(x => MathF.Abs(Height(x) - h)))).ToList() : [];
        string Named(IReadOnlyList<AccessActorScope> some) => string.Join(" and ", some.Select(Describe));
        string why;
        List<AccessActorScope> shorter, taller;
        if (like.Where(a => Same(Height(a), h)).ToList() is { Count: > 0 } same)
        {
            (shorter, taller) = (same, same);
            why = $"'{id}' is open for this NPC: its height, load-time scale {Scale(h)}, was measured only on a body built up another way ({Named(same)}), and one body lends another nothing.";
        }
        else
        {
            (shorter, taller) = (Nearest(like.Where(a => Height(a) < h)), Nearest(like.Where(a => Height(a) > h)));
            why = $"'{id}' is open for this NPC, load-time scale {Scale(h)}: no body of this height was measured. "
                  + $"The nearest shorter: {(shorter.Count > 0 ? Named(shorter) : "none")}. The nearest taller: {(taller.Count > 0 ? Named(taller) : "none")}.";
        }
        why = Plain(why)!;
        return new(v with { GenerousHeldOpen = why, StrictHeldOpen = why }, false, why, shorter, taller);
    }
}
