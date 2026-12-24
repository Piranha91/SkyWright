namespace SkyWright.Engine;

// THE GAME'S MOVE OF AN NPC IT HAS HELD UP, read from the attempts the calibration lists. It says what was seen, and is no promise
// that the game does it elsewhere.

/// <summary>What the lab saw of the game's one-frame move at an obstacle of some depth.</summary>
public enum AccessGameMoveSeen { NotTested, SeenCleared, SeenNotCleared }

/// <summary>The attempts at obstacles of one depth in u: how many the game moved past, of how many, over how many games, in which lanes.</summary>
public sealed record AccessGameMoveDepth(float Depth, int MovedPast, int Attempts, int Games, IReadOnlyList<string> Lanes);

/// <summary>What was seen of the game's move for one depth: the attempts at that very depth (null: it was not tried), and for a depth
/// that was not tried the nearest tried ones on each side with their outcomes (null: none was tried on that side). A depth between two
/// depths that were both cleared reads as cleared and names both. <paramref name="Says"/> is one plain sentence.</summary>
public sealed record AccessGameMoveReading(AccessGameMoveSeen Seen, AccessGameMoveDepth? At, AccessGameMoveDepth? Below, AccessGameMoveDepth? Above, string Says);

/// <summary>The game's one-frame move as measured. <paramref name="Step"/> is the length of the moves that carried a held NPC past an
/// obstacle; <paramref name="StartStep"/> is the length of the moves at the start of the walk, over a strip
/// <paramref name="StartOver"/> u long, in <paramref name="StartAttempts"/> attempts over <paramref name="StartGames"/> games. Null where none was seen.</summary>
public sealed record AccessGameMove(IReadOnlyList<AccessGameMoveDepth> Depths, AccessSpan? Step, AccessSpan? StartStep, float? StartOver, int StartAttempts, int StartGames)
{
    // the lab's rule: at least four attempts over at least two games, every one with the same outcome
    static bool Settled(AccessGameMoveDepth d) => d.Attempts >= 4 && d.Games >= 2;

    /// <summary>The deepest obstacle the game was seen to move every held NPC past, in u.</summary>
    public float? DeepestCleared => Depths.Where(d => Settled(d) && d.MovedPast == d.Attempts).Select(d => (float?)d.Depth).Max();
    /// <summary>The shallowest obstacle it was seen to move no held NPC past in the watch, in u.</summary>
    public float? ShallowestNotCleared => Depths.Where(d => Settled(d) && d.MovedPast == 0).Select(d => (float?)d.Depth).Min();

    /// <summary>What was seen for an obstacle <paramref name="depth"/> u deep: cleared from the shallowest to the deepest depth tried and
    /// cleared, not cleared only at a depth that was tried and not cleared, and not tested anywhere else. No reader compares depths itself.</summary>
    public AccessGameMoveSeen ForDepth(float depth) => Reading(depth).Seen;

    /// <summary>What was seen for an obstacle <paramref name="depth"/> u deep, with the attempts it rests on or the nearest tried depths.</summary>
    public AccessGameMoveReading Reading(float depth)
    {
        if (!float.IsFinite(depth) || depth <= 0)
            return new(AccessGameMoveSeen.NotTested, null, null, null, "Whether the game moves a held NPC past this obstacle is not known: no depth in u was stated for it.");
        const float same = 0.01f;
        if (Depths.FirstOrDefault(d => MathF.Abs(d.Depth - depth) <= same) is { } at)
            return new(Seen(at), at, null, null, $"At an obstacle {Num(at.Depth)} u deep the game moved a held NPC past in {at.MovedPast} of {at.Attempts} attempts over {at.Games} {(at.Games == 1 ? "game" : "games")}"
                                                 + (Seen(at) == AccessGameMoveSeen.NotTested ? ", which settles nothing." : "."));
        var below = Depths.Where(d => d.Depth < depth).MaxBy(d => d.Depth);
        var above = Depths.Where(d => d.Depth > depth).MinBy(d => d.Depth);
        string near = string.Join(" and ", new[] { below, above }.Where(d => d is not null).Select(d => $"{Num(d!.Depth)} u (moved past in {d.MovedPast} of {d.Attempts})"));
        string tried = near.Length == 0 ? "no depth was tried" : $"the nearest {(below is null || above is null ? "tried depth is" : "tried depths are")} {near}";
        // between two depths that were both cleared; beyond the last one tried, and between two that ended differently, nothing is read
        return below is not null && above is not null && Seen(below) == AccessGameMoveSeen.SeenCleared && Seen(above) == AccessGameMoveSeen.SeenCleared
            ? new(AccessGameMoveSeen.SeenCleared, null, below, above, $"An obstacle {Num(depth)} u deep lies between depths the game was seen to move every held NPC past: {tried}.")
            : new(AccessGameMoveSeen.NotTested, null, below, above, $"Whether the game moves a held NPC past an obstacle {Num(depth)} u deep was not tested: {tried}.");
    }

    static AccessGameMoveSeen Seen(AccessGameMoveDepth d) =>
        !Settled(d) || d.MovedPast > 0 && d.MovedPast < d.Attempts ? AccessGameMoveSeen.NotTested : d.MovedPast > 0 ? AccessGameMoveSeen.SeenCleared : AccessGameMoveSeen.SeenNotCleared;

    static string Num(float v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
}

public sealed partial class AccessCalibration
{
    AccessGameMove? _gameMove;
    /// <summary>The game's move of a held NPC, from every attempt the file lists: one owner, so no reader compares depths itself.</summary>
    public AccessGameMove GameMove => _gameMove ??= ReadGameMove();

    AccessGameMove ReadGameMove()
    {
        var lanes = Entries.Values.SelectMany(e => e.Counts).Where(k => k.Scored && k.Depth is not null && k.Attempts.Count > 0).ToList();
        var held = lanes.Where(k => k.Attempts.Any(a => a.Moves.Any(m => !m.AtStart))).ToList();
        var start = lanes.Where(k => k.Attempts.Any(a => a.Moves.Any(m => m.AtStart))).ToList();
        AccessSpan? Lengths(IEnumerable<AccessGameStep> moves) => moves.Select(m => m.Length).ToList() is { Count: > 0 } l ? new AccessSpan(l.Min(), l.Max()) : null;
        return new AccessGameMove(
            held.GroupBy(k => k.Depth!.Value).OrderBy(g => g.Key)
                .Select(g => new AccessGameMoveDepth(g.Key, g.Sum(k => k.Attempts.Count(MovedPastAfterHold)), g.Sum(k => k.Attempts.Count), GamesOf(g), g.Select(k => k.Lane!).ToList())).ToList(),
            Lengths(held.SelectMany(k => k.Attempts).SelectMany(a => a.Moves).Where(m => m.Past && !m.AtStart)),
            Lengths(start.SelectMany(k => k.Attempts).SelectMany(a => a.Moves).Where(m => m.AtStart)),
            start.Select(k => k.Depth).Max(), start.Sum(k => k.Attempts.Count), GamesOf(start));
    }
}
