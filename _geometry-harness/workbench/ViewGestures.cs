namespace Workbench;

/// <summary>Item 50: the 3D view's gestures, with one owner. Each action, in the modder's words, and the gesture that does it;
/// the view decodes the middle button's press here, and every tip and sentence that names a gesture takes it from here, so
/// a gesture changes in one place (item 62 makes them changeable in Settings).</summary>
internal static class ViewGestures
{
    internal enum Act { Look, Fly, Fast, Zoom, Select, FreeMove, FreeTurn, AxisLock, Hide, HidePart, Undo, ToggleHandle }

    /// <summary>One action: what it does, in the modder's words, and its gesture as the modder reads it.</summary>
    internal sealed record Gesture(Act Act, string Does, string Keys);

    internal static readonly IReadOnlyList<Gesture> All = new Gesture[]
    {
        new(Act.Look, "look around", "right-drag"),
        new(Act.Fly, "fly", "W, A, S, D along the view; E up, Q down"),
        new(Act.Fast, "fly or zoom five times as fast", "hold Shift"),
        new(Act.Zoom, "move toward what is under the mouse", "wheel"),
        new(Act.Select, "select an object", "click"),
        new(Act.FreeMove, "move the selected object freely", "middle-drag"),
        new(Act.FreeTurn, "turn the selected object freely", "Shift+middle-drag"),
        new(Act.AxisLock, "keep a free move or turn on one world axis", "hold X, Y or Z during the drag"),
        new(Act.Hide, "hide an object", "Alt+click"),
        new(Act.HidePart, "hide one part of an object", "Alt+Shift+click"),
        new(Act.Undo, "take back the last staged edit", "Ctrl+Z"),
        new(Act.ToggleHandle, "hide or show the move handle", "H"),
    };

    /// <summary>The gesture that does <paramref name="act"/>, as the modder reads it.</summary>
    internal static string Keys(Act act) => All.First(g => g.Act == act).Keys;

    // ---- the middle button's press: the mouse message's own modifier flags (MK_SHIFT, MK_CONTROL) -------------------------
    internal const long MkShift = 0x4, MkControl = 0x8;
    internal enum Middle { Move, Turn, Refused }

    /// <summary>What a middle press starts: Shift turns, a bare press moves. Ctrl was the turn before item 50; a Ctrl press
    /// is refused with <see cref="CtrlMiddleWords"/>, so an old habit does not move the object instead.</summary>
    internal static Middle MiddleFor(long flags) =>
        (flags & MkShift) != 0 ? Middle.Turn : (flags & MkControl) != 0 ? Middle.Refused : Middle.Move;

    internal static string CtrlMiddleWords =>
        $"Ctrl+middle-drag does nothing now: {Keys(Act.FreeTurn)} turns the selected object, {Keys(Act.FreeMove)} moves it.";

    /// <summary>The snap box's tip: what the handle and the middle button do.</summary>
    internal static string SnapTip =>
        "snap moves to a grid and turns to a step. Drag the handle to move or turn along one axis; "
        + $"{Keys(Act.FreeMove)} moves the selected object freely, {Keys(Act.FreeTurn)} turns it freely; "
        + $"{Keys(Act.AxisLock)} to keep either on that axis";
}
