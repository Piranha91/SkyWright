namespace SkyWright.Engine;

// THE GAME'S MOVE OF AN NPC IT HAS HELD UP, read from the attempts the calibration lists. It says what was seen, and is no promise
// that the game does it elsewhere.

/// <summary>What the lab saw of the game's one-frame move at an obstacle of some depth.</summary>
public enum AccessGameMoveSeen { NotTested, SeenCleared, SeenNotCleared }

/// <summary>The attempts at obstacles of one depth in u: how many the game moved past, of how many, over how many games, in which lanes.</summary>
public sealed record AccessGameMoveDepth(float Depth, int MovedPast, int Attempts, int Games, IReadOnlyList<string> Lanes);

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

    /// <summary>What was seen for an obstacle <paramref name="depth"/> u deep: cleared up to the deepest one cleared, not cleared from
    /// the shallowest one not cleared, and not tested between them or for a depth that is no positive number. No reader compares depths itself.</summary>
    public AccessGameMoveSeen ForDepth(float depth)
    {
        if (!float.IsFinite(depth) || depth <= 0) return AccessGameMoveSeen.NotTested;
        bool cleared = depth <= DeepestCleared + 0.01f, stays = depth >= ShallowestNotCleared - 0.01f;
        return cleared == stays ? AccessGameMoveSeen.NotTested : cleared ? AccessGameMoveSeen.SeenCleared : AccessGameMoveSeen.SeenNotCleared;
    }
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
