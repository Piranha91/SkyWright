namespace SkyWright.Core;

/// <summary>The shipping edit boundary, shared by reports and UI. Research has not established a
/// safe native per-type restriction, nor validated landing movement/disable in game. A UI cannot
/// turn a static preview into that evidence. Generic Nudge and Disable rules remain unchanged.</summary>
public static class DragonLandingEditPolicy
{
    public const string MoveRefusal = "Moving this landing spot is not available: the game's landing and departure behavior has not been validated.";
    public const string DisableRefusal = "Disabling this landing spot is not available: the possible dragons and scripted uses are not fully measured.";
    public const string RestrictRefusal = "Per-dragon restrictions are not supported: the game has no verified permission rule for this spot.";
}
