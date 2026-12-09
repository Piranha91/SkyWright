// THE ROUTE RULE'S GATE (R42, 2026-12-08), the one owner of its order: what happens to an object before its route is
// measured. blockprobe's route test and stateprobe's oracle both call it, so the same object near the same navcut box gets
// the same answer in both. First the base record's type: a Door is passable by design (the navmesh runs through the
// doorway), a MoveableStatic is pushed aside (Part C's urn); both are set aside, whatever stands near them. Then where the
// object stands against the navcut boxes (NavcutRule.Stand): under, beside or across one, it is not tested, with the
// rule's reason. Then whether a navcut primitive the cut leaves out (not a box, B14) lies near it (R43): the ground its
// route would be found on may not be the game's, so it is not tested either. Then whether its solid enters an actor
// column over walkable ground at all. Only then is the route
// measured. The geometry each test reads stays the caller's (each probe builds its own columns and cut); the order is
// here.
static class RouteGate
{
    public enum Outcome { Measure, Door, Movable, NotTested, NeverEnters }

    public const string DoorWhy = "a Door: passable by design, set aside";
    public const string MovableWhy = "a MoveableStatic: pushed aside, set aside";
    public const string NeverEntersWhy = "never enters an actor column over walkable ground";

    /// <summary>The set-aside by the base record's type alone: <see cref="Outcome.Door"/>, <see cref="Outcome.Movable"/>,
    /// or <see cref="Outcome.Measure"/> (with an empty reason) for everything else.</summary>
    public static Outcome SetAside(string baseType, out string why)
    {
        if (baseType == "Door") { why = DoorWhy; return Outcome.Door; }
        if (baseType == "MoveableStatic") { why = MovableWhy; return Outcome.Movable; }
        why = "";
        return Outcome.Measure;
    }

    /// <summary>The gate, in its one order. <paramref name="stand"/> is null when no cut ground lies near the object (the
    /// caller's broad test), else asked only once the set-aside has passed; <paramref name="nearNotModelled"/> (the reason, or
    /// null) after the stand; <paramref name="entersActorColumn"/> last. <paramref name="standing"/> is where it stands (None
    /// when not asked).</summary>
    public static Outcome Decide(string baseType, Func<NavcutRule.CutStand>? stand, Func<string?>? nearNotModelled, Func<bool> entersActorColumn,
                                 out string why, out NavcutRule.CutStand standing)
    {
        standing = NavcutRule.CutStand.None;
        var aside = SetAside(baseType, out why);
        if (aside != Outcome.Measure) return aside;
        if (stand is not null && NavcutRule.NotTested(standing = stand()) is { } notTested) { why = notTested; return Outcome.NotTested; }
        if (nearNotModelled?.Invoke() is { } unmodelled) { why = unmodelled; return Outcome.NotTested; }
        if (!entersActorColumn()) { why = NeverEntersWhy; return Outcome.NeverEnters; }
        why = "";
        return Outcome.Measure;
    }
}
