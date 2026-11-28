namespace SkyWright.Engine;

/// <summary>The exterior grid square a position stands in: 4096 units a side, by the origin's X and Y. The one owner of the
/// rule: the nudge's neighbourhood (<see cref="NudgeQuick"/>), the world read's ring and its prepared files' placed-square
/// boxes all call it.</summary>
public static class WorldGrid
{
    public const float Size = 4096f;

    // STUB (Gate 2): the rule is not wired yet; the strict tests are red against it.
    public static (int X, int Y) Of(Vec3 p) => (0, 0);
}
