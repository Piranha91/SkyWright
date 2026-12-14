using System.Globalization;
using GlVec3 = OpenTK.Mathematics.Vector3;

namespace Workbench;

/// <summary>Item 64: what each colour in the 3D view means, with one owner. Every draw site asks for its colour by role;
/// no view colour is written anywhere else (the palette guard test checks it). Each role has the modder's words for it,
/// its default (the approved palette, 2026-12-08) and the words its key entry uses; the modder can change any role in
/// Settings, and the choice is kept in the settings file. Alphas stay with the draw sites: a role is a hue.</summary>
internal static class Palette
{
    internal enum Role
    {
        Selected, Candidate1, Candidate2, Candidate3, OtherObject, Overlap, InTheWay, Walkable, Navmesh,
        NavCompareMine, NavCompareOther, Navcut, CellBorder, CellFence, HandleHot, RowBox, SetAside,
        HandleX, HandleY, HandleZ, CollisionBox, TriggerVolume, OcclusionPlane, MarkerNoModelRead, DragonLanding,
    }

    /// <summary>One role: the modder's words for what it marks, its default colour and the key's words.</summary>
    internal sealed record RoleInfo(Role Role, string Words, string Default, string Key);

    internal static readonly IReadOnlyList<RoleInfo> Roles = new RoleInfo[]
    {
        new(Role.Selected, "The selected object (and a stand-in for one with no model)", "#00FFFF", "selected"),
        new(Role.Candidate1, "Candidate place 1", "#80FFFF", "candidate 1"),
        new(Role.Candidate2, "Candidate place 2", "#B3F0FF", "candidate 2"),
        new(Role.Candidate3, "Candidate place 3", "#D9FFFF", "candidate 3"),
        new(Role.OtherObject, "The other object of the clash (and where a removed light stood)", "#FF00FF", "the other object"),
        new(Role.Overlap, "Where the two objects overlap: the crossing band and the buried part", "#FFE60D", "overlap"),
        new(Role.InTheWay, "What is in the way of the test path", "#F22626", "in the way"),
        new(Role.Walkable, "Walkable: the test path, and the navmesh under the selected object", "#33FF4C", "walkable"),
        new(Role.Navmesh, "The navmesh layer", "#4073FF", "navmesh"),
        new(Role.NavCompareMine, "Navmesh comparison: the checked mod's version", "#E69F00", "the checked mod's navmesh"),
        new(Role.NavCompareOther, "Navmesh comparison: the other plugin's version", "#8A4DFF", "the other plugin's navmesh"),
        new(Role.Navcut, "Navcut box", "#1ACCB2", "navcut box"),
        new(Role.CellBorder, "Cell border outline", "#FFFFFF", "cell border"),
        new(Role.CellFence, "Cell fence", "#FFFFFF", "cell fence"),
        new(Role.HandleHot, "The handle part under the mouse", "#FFFFFF", "handle under the mouse"),
        new(Role.RowBox, "Object boxes (Patch comparisons)", "#FFFFFF", "row box"),
        new(Role.SetAside, "Set aside: see-through objects, the edited object's ghost, an object with no model", "#B8B8B8", "set aside"),
        new(Role.HandleX, "Handle: X", "#FF3333", "X"),
        new(Role.HandleY, "Handle: Y", "#33FF33", "Y"),
        new(Role.HandleZ, "Handle: Z (and its turn ring)", "#4C80FF", "Z"),
        new(Role.CollisionBox, "Collision box", "#B5651D", "collision box"),
        new(Role.TriggerVolume, "Trigger volume", "#FF8FB3", "trigger volume"),
        new(Role.OcclusionPlane, "Occlusion plane", "#FFFFFF", "occlusion plane"),
        new(Role.MarkerNoModelRead, "Editor marker the game hides: a stem, a cross at its foot and an arrow the way it faces", "#A673FF", "editor marker"),
        new(Role.DragonLanding, "Dragon landing marker", "#C43B2B", "dragon landing"),
    };

    static readonly Dictionary<Role, string> Chosen = new();

    /// <summary>Roles an earlier SkyWright had and this one draws nothing in: a settings file that still holds one loads
    /// without a word, and the entry is not written back. DropLanded: what the branch's Drop landed on (main's Drop marks
    /// nothing).</summary>
    static readonly HashSet<string> Retired = new(StringComparer.Ordinal) { "DropLanded" };

    /// <summary>The role's colour in use: the modder's choice, else the default.</summary>
    internal static string Hex(Role r) => Chosen.TryGetValue(r, out var h) ? h : Info(r).Default;
    internal static RoleInfo Info(Role r) => Roles.First(i => i.Role == r);
    internal static GlVec3 Gl(Role r) { var (x, y, z) = Rgb(Hex(r)); return new GlVec3(x, y, z); }
    internal static System.Numerics.Vector3 Num(Role r) { var (x, y, z) = Rgb(Hex(r)); return new System.Numerics.Vector3(x, y, z); }
    internal static bool IsChanged(Role r) => Chosen.ContainsKey(r);

    /// <summary>Raised when a role's colour changes, so the view and the key can redraw.</summary>
    internal static event Action? Changed;

    /// <summary>Set a role's colour from "#RRGGBB"; one sentence back, a refusal for anything else.</summary>
    internal static string Set(Role r, string hex)
    {
        var h = Normal(hex) ?? throw new InvalidOperationException($"'{hex}' is not a colour; write it as #RRGGBB, for example #FF8800.");
        if (h == Info(r).Default) Chosen.Remove(r); else Chosen[r] = h;
        Changed?.Invoke();
        return $"{Info(r).Words}: {h}";
    }

    internal static string Reset(Role r) { Chosen.Remove(r); Changed?.Invoke(); return $"{Info(r).Words}: back to {Info(r).Default}"; }
    internal static string ResetAll() { Chosen.Clear(); Changed?.Invoke(); return "every colour is back to its default"; }

    /// <summary>The chosen colours for the settings file: role name to hex, only those that differ from the default.</summary>
    internal static Dictionary<string, string>? ToSettings() =>
        Chosen.Count == 0 ? null : Chosen.OrderBy(kv => kv.Key).ToDictionary(kv => kv.Key.ToString(), kv => kv.Value);

    /// <summary>Take the colours a settings file holds. Each entry that names no role or no colour keeps its default and is
    /// said, once, in the sentence returned (null when every entry was taken).</summary>
    internal static string? FromSettings(IReadOnlyDictionary<string, string>? saved)
    {
        Chosen.Clear();
        var bad = new List<string>();
        foreach (var (name, hex) in saved ?? new Dictionary<string, string>())
        {
            if (Retired.Contains(name)) continue;
            if (!Enum.TryParse<Role>(name, ignoreCase: false, out var r) || !Enum.IsDefined(r)) { bad.Add($"'{name}' names no colour"); continue; }
            if (Normal(hex) is not { } h) { bad.Add($"{Info(r).Words} is '{hex}', not a colour"); continue; }
            if (h != Info(r).Default) Chosen[r] = h;
        }
        Changed?.Invoke();
        return bad.Count == 0 ? null
            : $"the settings file's colours could not all be used ({string.Join("; ", bad)}), so {(bad.Count == 1 ? "that one keeps its" : "those keep their")} default.";
    }

    /// <summary>Roles seen together in one view whose colours are near enough to be mistaken (item 64 (3)).</summary>
    internal static readonly IReadOnlyList<Role[]> SeenTogether = new[]
    {
        new[] { Role.Selected, Role.OtherObject, Role.Overlap, Role.InTheWay, Role.Walkable, Role.Navmesh, Role.SetAside,
                Role.Candidate1, Role.Candidate2, Role.Candidate3 },
        new[] { Role.NavCompareMine, Role.NavCompareOther, Role.Selected, Role.Walkable },
        new[] { Role.Navcut, Role.CollisionBox, Role.TriggerVolume, Role.MarkerNoModelRead, Role.DragonLanding, Role.Selected },
        // P7: the Markers layer stays on while a navmesh's versions are compared and over a blocked path's marks
        new[] { Role.Navcut, Role.CollisionBox, Role.TriggerVolume, Role.MarkerNoModelRead, Role.DragonLanding,
                Role.NavCompareMine, Role.NavCompareOther, Role.InTheWay, Role.Walkable },
        new[] { Role.HandleX, Role.HandleY, Role.HandleZ, Role.HandleHot },
    };

    /// <summary>The colour distance under which two roles seen together are called near-same (RGB, 0 to 441).</summary>
    internal const float NearSame = 48f;

    /// <summary>One sentence per role whose colour is near-same as another role's seen with it; empty when none is.</summary>
    internal static IReadOnlyDictionary<Role, string> Warnings()
    {
        var w = new Dictionary<Role, string>();
        foreach (var group in SeenTogether)
            foreach (var a in group)
                foreach (var b in group)
                    if (a < b && Distance(Hex(a), Hex(b)) < NearSame && (IsChanged(a) || IsChanged(b)))
                    {
                        w[a] = $"close to {Info(b).Words.ToLowerInvariant()}, shown with it; they may be hard to tell apart.";
                        w[b] = $"close to {Info(a).Words.ToLowerInvariant()}, shown with it; they may be hard to tell apart.";
                    }
        return w;
    }

    internal static float Distance(string a, string b)
    {
        var (r1, g1, b1) = Rgb(a); var (r2, g2, b2) = Rgb(b);
        return 255f * MathF.Sqrt((r1 - r2) * (r1 - r2) + (g1 - g2) * (g1 - g2) + (b1 - b2) * (b1 - b2));
    }

    /// <summary>"#RRGGBB" in capitals, or null for anything else.</summary>
    internal static string? Normal(string? hex)
    {
        var t = (hex ?? "").Trim();
        if (t.StartsWith('#')) t = t[1..];
        return t.Length == 6 && int.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _) ? "#" + t.ToUpperInvariant() : null;
    }

    static (float R, float G, float B) Rgb(string hex)
    {
        int v = int.Parse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return (((v >> 16) & 0xFF) / 255f, ((v >> 8) & 0xFF) / 255f, (v & 0xFF) / 255f);
    }
}
