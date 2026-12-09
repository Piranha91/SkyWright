using System.Globalization;

namespace Workbench;

/// <summary>Items 50 and 62: the 3D view's controls, with one owner. Each action, in the modder's words, and the gesture that
/// does it; the view decodes every press, key and wheel turn here, every tip and sentence that names a gesture takes it from
/// here, and the modder can change any of them in Settings (kept in the settings file). A gesture already in use is refused
/// in one sentence naming the action that has it.</summary>
internal static class ViewGestures
{
    internal enum Act
    {
        Look, FlyForward, FlyBack, FlyLeft, FlyRight, FlyUp, FlyDown, Fast, Zoom, Select, FreeMove, FreeTurn,
        LockX, LockY, LockZ, Hide, HidePart, Undo, ToggleHandle, ShowOriginal,
    }

    /// <summary>What a gesture is made of, by action: a key pressed (with any modifiers), a key held alone, a modifier held,
    /// a mouse button clicked or dragged, or the wheel.</summary>
    internal enum Kind { Key, HeldKey, Hold, Click, Drag, Wheel }

    [Flags] internal enum Mods { None = 0, Ctrl = 1, Alt = 2, Shift = 4 }
    internal enum Button { None, Left, Middle, Right }

    /// <summary>A gesture: modifiers, and a mouse button, or a key ("W", "F2", "Space"), or "Wheel".</summary>
    internal readonly record struct Gesture(Mods Mods, Button Button, string Key);

    /// <summary>One action: what it does in the modder's words, its kind and its default gesture.</summary>
    internal sealed record Binding(Act Act, Kind Kind, string Does, string Default);

    internal static readonly IReadOnlyList<Binding> All = new Binding[]
    {
        new(Act.Look, Kind.Drag, "look around", "Right-drag"),
        new(Act.FlyForward, Kind.HeldKey, "fly forward along the view", "W"),
        new(Act.FlyBack, Kind.HeldKey, "fly back", "S"),
        new(Act.FlyLeft, Kind.HeldKey, "fly left", "A"),
        new(Act.FlyRight, Kind.HeldKey, "fly right", "D"),
        new(Act.FlyUp, Kind.HeldKey, "fly up", "E"),
        new(Act.FlyDown, Kind.HeldKey, "fly down", "Q"),
        new(Act.Fast, Kind.Hold, "fly or zoom five times as fast (held)", "Shift"),
        new(Act.Zoom, Kind.Wheel, "move toward what is under the mouse", "Wheel"),
        new(Act.Select, Kind.Click, "select an object", "Left-click"),
        new(Act.FreeMove, Kind.Drag, "move the selected object freely", "Middle-drag"),
        new(Act.FreeTurn, Kind.Drag, "turn the selected object freely", "Shift+Middle-drag"),
        new(Act.LockX, Kind.HeldKey, "keep a free move or turn on the X axis (held during the drag)", "X"),
        new(Act.LockY, Kind.HeldKey, "keep a free move or turn on the Y axis (held during the drag)", "Y"),
        new(Act.LockZ, Kind.HeldKey, "keep a free move or turn on the Z axis (held during the drag)", "Z"),
        new(Act.Hide, Kind.Click, "hide an object", "Alt+Left-click"),
        new(Act.HidePart, Kind.Click, "hide one part of an object", "Alt+Shift+Left-click"),
        new(Act.Undo, Kind.Key, "take back the last staged edit", "Ctrl+Z"),
        new(Act.ToggleHandle, Kind.Key, "hide or show the move handle", "H"),
        new(Act.ShowOriginal, Kind.HeldKey, "show the edited objects where they were (held)", "Space"),
    };

    static readonly Dictionary<Act, Gesture> Chosen = new();

    internal static Binding Info(Act act) => All.First(b => b.Act == act);
    internal static Gesture Default(Act act) => Parse(Info(act).Kind, Info(act).Default, Info(act).Does);
    internal static Gesture Current(Act act) => Chosen.TryGetValue(act, out var g) ? g : Default(act);
    internal static bool IsChanged(Act act) => Chosen.ContainsKey(act);

    /// <summary>The gesture that does <paramref name="act"/>, as the modder reads it.</summary>
    internal static string Keys(Act act) => Text(Current(act), Info(act).Kind);

    /// <summary>Raised when a gesture changes, so tips and buttons naming one can say it again.</summary>
    internal static event Action? Changed;

    internal static string Text(Gesture g, Kind kind)
    {
        var parts = new List<string>();
        if (g.Mods.HasFlag(Mods.Ctrl)) parts.Add("Ctrl");
        if (g.Mods.HasFlag(Mods.Alt)) parts.Add("Alt");
        if (g.Mods.HasFlag(Mods.Shift)) parts.Add("Shift");
        if (g.Button != Button.None) parts.Add(g.Button + (kind == Kind.Click ? "-click" : "-drag"));
        else if (g.Key.Length > 0) parts.Add(g.Key);
        return string.Join("+", parts);
    }

    /// <summary>Read a gesture written as the modder writes it ("Ctrl+Z", "Alt+Left-click", "Shift"); one sentence back for
    /// anything that is not one, or not one this action can use.</summary>
    internal static Gesture Parse(Kind kind, string text, string does)
    {
        var tokens = (text ?? "").Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) throw new InvalidOperationException("Write a key or a mouse button, for example W, Ctrl+Z or Shift+Middle-drag.");
        Mods mods = Mods.None; Button button = Button.None; string key = "";
        for (int i = 0; i < tokens.Length; i++)
        {
            var t = tokens[i];
            if (Modifier(t) is { } m) { mods |= m; continue; }
            if (i < tokens.Length - 1) throw new InvalidOperationException($"'{t}' is not Ctrl, Alt or Shift; only the last part of a gesture is a key or a mouse button.");
            if (MouseButton(t) is { } b) button = b;
            else if (t.Equals("Wheel", StringComparison.OrdinalIgnoreCase)) key = "Wheel";
            else if (KeyName(t) is { } k) key = k;
            else throw new InvalidOperationException($"'{t}' is not a key (A to Z, 0 to 9, F1 to F12, Space), a modifier (Ctrl, Alt, Shift) or a mouse button (Left, Middle, Right, Wheel).");
        }
        string? wrong = kind switch
        {
            Kind.Key when button != Button.None || key is "" or "Wheel" => $"'{does}' is done with a key, for example H or Ctrl+H.",
            Kind.HeldKey when button != Button.None || key is "" or "Wheel" || mods != Mods.None => $"'{does}' is a key held alone, so it takes no Ctrl, Alt or Shift.",
            Kind.Hold when button != Button.None || key != "" || mods is not (Mods.Ctrl or Mods.Alt or Mods.Shift) => $"'{does}' is one modifier held down: Ctrl, Alt or Shift.",
            Kind.Click or Kind.Drag when button == Button.None => $"'{does}' is done with a mouse button, for example Alt+Left-click or Middle-drag.",
            Kind.Wheel when key != "Wheel" || button != Button.None => $"'{does}' is the wheel, with or without Ctrl, Alt or Shift.",
            _ => null,
        };
        return wrong is null ? new Gesture(mods, button, key) : throw new InvalidOperationException(wrong);
    }

    static Mods? Modifier(string t) => t.ToLowerInvariant() switch
    {
        "ctrl" or "control" => Mods.Ctrl, "alt" => Mods.Alt, "shift" => Mods.Shift, _ => null,
    };

    static Button? MouseButton(string t)
    {
        var name = t.Split('-')[0].Trim().ToLowerInvariant();
        return name switch { "left" => Button.Left, "middle" => Button.Middle, "right" => Button.Right, _ => null };
    }

    static string? KeyName(string t)
    {
        var u = t.ToUpperInvariant();
        if (u.Length == 1 && (char.IsAsciiLetterUpper(u[0]) || char.IsAsciiDigit(u[0]))) return u;
        if (u == "SPACE") return "Space";
        if (u.Length is 2 or 3 && u[0] == 'F' && int.TryParse(u[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var f) && f is >= 1 and <= 12) return u;
        return null;
    }

    /// <summary>Two gestures the view could not tell apart: the same modifiers and the same key, or the same mouse button
    /// (a click and a drag of one button start the same way).</summary>
    static bool Same(Gesture a, Gesture b) => a.Mods == b.Mods && a.Button == b.Button && string.Equals(a.Key, b.Key, StringComparison.Ordinal);

    /// <summary>Give an action a gesture; one sentence back. A gesture another action has is refused, naming that action.</summary>
    internal static string Set(Act act, string text)
    {
        var info = Info(act);
        var g = Parse(info.Kind, text, info.Does);
        if (All.FirstOrDefault(o => o.Act != act && Same(Current(o.Act), g)) is { } other)
            throw new InvalidOperationException($"{Text(g, info.Kind)} already does \"{other.Does}\"; choose another, or give that one another gesture first.");
        if (Same(g, Default(act))) Chosen.Remove(act); else Chosen[act] = g;
        Changed?.Invoke();
        return $"{Cap(info.Does)}: {Keys(act)}";
    }

    internal static string Reset(Act act)
    {
        var info = Info(act);
        if (All.FirstOrDefault(o => o.Act != act && Same(Current(o.Act), Default(act))) is { } other)
            throw new InvalidOperationException($"{info.Default} now does \"{other.Does}\"; give that one another gesture first, or use Reset all.");
        Chosen.Remove(act); Changed?.Invoke();
        return $"{Cap(info.Does)}: back to {info.Default}";
    }

    internal static string ResetAll() { Chosen.Clear(); Changed?.Invoke(); return "every control is back to its default"; }

    static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>The changed gestures for the settings file: action name to gesture, only those that differ from the default.</summary>
    internal static Dictionary<string, string>? ToSettings() =>
        Chosen.Count == 0 ? null : Chosen.OrderBy(kv => kv.Key).ToDictionary(kv => kv.Key.ToString(), kv => Text(kv.Value, Info(kv.Key).Kind));

    /// <summary>Take the gestures a settings file holds. Every entry is read first and the finished set judged as a whole
    /// (R19), so controls the modder swapped or passed round in a chain come back as saved. An entry that names no action, is
    /// not a gesture, or still takes a gesture another action has in the finished set (the later of two entries in the file,
    /// or the entry against a control left at its default) keeps its default and is said, once, in the sentence returned, in
    /// the file's order (null when every entry was taken).</summary>
    internal static string? FromSettings(IReadOnlyDictionary<string, string>? saved)
    {
        Chosen.Clear();
        var bad = new List<(int At, string Said)>();
        var taken = new List<(int At, Act Act, Gesture G)>();
        int at = 0;
        foreach (var (name, text) in saved ?? new Dictionary<string, string>())
        {
            at++;
            if (!Enum.TryParse<Act>(name, ignoreCase: false, out var act) || !Enum.IsDefined(act)) { bad.Add((at, $"'{name}' names no control")); continue; }
            try { taken.Add((at, act, Parse(Info(act).Kind, text, Info(act).Does))); }
            catch (InvalidOperationException ex) { bad.Add((at, $"{Info(act).Does}: {ex.Message.TrimEnd('.')}")); }
        }
        // the finished set: refuse the later entry of a clash until none is left (each pass drops one entry, so it ends)
        while (true)
        {
            Gesture Final(Act a) => taken.FindIndex(t => t.Act == a) is var i and >= 0 ? taken[i].G : Default(a);
            var clash = (from t in taken
                         from o in All
                         where o.Act != t.Act && Same(Final(o.Act), t.G)
                         let other = taken.FindIndex(x => x.Act == o.Act)
                         where other < 0 || taken[other].At < t.At
                         select (t, o)).FirstOrDefault();
            if (clash.o is null) break;
            taken.Remove(clash.t);
            bad.Add((clash.t.At, $"{Info(clash.t.Act).Does}: {Text(clash.t.G, Info(clash.t.Act).Kind)} already does \"{clash.o.Does}\"; choose another, or give that one another gesture first"));
        }
        foreach (var (_, act, g) in taken) if (Same(g, Default(act))) Chosen.Remove(act); else Chosen[act] = g;
        Changed?.Invoke();
        return bad.Count == 0 ? null
            : $"the settings file's controls could not all be used ({string.Join("; ", bad.OrderBy(b => b.At).Select(b => b.Said))}), so {(bad.Count == 1 ? "that one keeps its" : "those keep their")} default.";
    }

    // ---- decoding what the view receives -------------------------------------------------------------------------------

    /// <summary>The action a mouse press starts. Its exact gesture first; else, for anything but a free move or turn, the
    /// action on that button whose modifiers the press holds (so Shift held to fly fast still looks and selects). A free
    /// move or turn starts only on its own gesture, so a near miss never edits. Null: the press does nothing.</summary>
    internal static Act? ForPress(Button button, Mods mods)
    {
        var on = All.Where(b => b.Kind is Kind.Click or Kind.Drag && Current(b.Act).Button == button).ToList();
        if (on.FirstOrDefault(b => Current(b.Act).Mods == mods) is { } exact) return exact.Act;
        return on.Where(b => b.Act is not (Act.FreeMove or Act.FreeTurn) && (Current(b.Act).Mods & ~mods) == 0)
                 .OrderByDescending(b => System.Numerics.BitOperations.PopCount((uint)Current(b.Act).Mods)).Select(b => (Act?)b.Act).FirstOrDefault();
    }

    /// <summary>The sentence for a press of a button that moves or turns objects but matched nothing: what that button does.
    /// Null for a button with no free move or turn.</summary>
    internal static string? NothingWords(Button button, Mods mods)
    {
        var edits = All.Where(b => b.Act is Act.FreeMove or Act.FreeTurn && Current(b.Act).Button == button).ToList();
        if (edits.Count == 0) return null;
        return $"{Text(new Gesture(mods, button, ""), Kind.Drag)} does nothing: "
             + string.Join(", ", edits.Select(b => $"{Keys(b.Act)} {(b.Act == Act.FreeTurn ? "turns" : "moves")} the selected object")) + ".";
    }

    /// <summary>The Windows key code of a key name (0 for none).</summary>
    internal static int Vk(string key) => key switch
    {
        "Space" => 0x20,
        { Length: 1 } k => k[0],
        ['F', ..] f when int.TryParse(f[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) => 0x6F + n,
        _ => 0,
    };

    /// <summary>The key code of a key action's key (a fly, lock or show-original key, undo, the handle).</summary>
    internal static int VkOf(Act act) => Vk(Current(act).Key);

    /// <summary>The key code of the modifier the Fast action holds.</summary>
    internal static int FastVk => Current(Act.Fast).Mods switch { Mods.Ctrl => 0x11, Mods.Alt => 0x12, _ => 0x10 };

    /// <summary>Whether a key press with these modifiers is a key action's own gesture.</summary>
    internal static bool Is(Act act, int vk, Mods mods) => Current(act) is var g && g.Button == Button.None && Vk(g.Key) == vk && g.Mods == mods;

    static readonly Act[] FlyActs = { Act.FlyForward, Act.FlyBack, Act.FlyLeft, Act.FlyRight, Act.FlyUp, Act.FlyDown };

    /// <summary>The fly action a key is, or null.</summary>
    internal static Act? FlyFor(int vk) => FlyActs.Where(a => VkOf(a) == vk).Select(a => (Act?)a).FirstOrDefault();

    /// <summary>The axis a held lock key keeps a free drag on, or null.</summary>
    internal static char? LockFor(int vk) => vk == VkOf(Act.LockX) ? 'X' : vk == VkOf(Act.LockY) ? 'Y' : vk == VkOf(Act.LockZ) ? 'Z' : null;

    /// <summary>Whether the wheel zooms with these modifiers held (it zooms when the press holds Zoom's own modifiers).</summary>
    internal static bool Zooms(Mods mods) => (Current(Act.Zoom).Mods & ~mods) == 0;

    /// <summary>The modifiers a mouse message's own flags carry (MK_SHIFT, MK_CONTROL), with Alt read from the keyboard.</summary>
    internal const long MkShift = 0x4, MkControl = 0x8;
    internal static Mods FromFlags(long flags, bool alt) =>
        ((flags & MkControl) != 0 ? Mods.Ctrl : 0) | ((flags & MkShift) != 0 ? Mods.Shift : 0) | (alt ? Mods.Alt : 0);

    /// <summary>The snap box's tip: what the handle and the free gestures do.</summary>
    internal static string SnapTip =>
        "snap moves to a grid and turns to a step. Drag the handle to move or turn along one axis; "
        + $"{Keys(Act.FreeMove)} moves the selected object freely, {Keys(Act.FreeTurn)} turns it freely; "
        + $"hold {Keys(Act.LockX)}, {Keys(Act.LockY)} or {Keys(Act.LockZ)} during the drag to keep either on that axis";
}
