namespace SkyWright.Engine;

// WHAT AN NPC'S BODY CAN DO, the whole of what the NPC access check takes from the game (rescue plan 2026-12-30, section 3 C). Each row
// is measured in the lab or assumed. An assumed row alone never makes a way Blocked: it can only make it PotentiallyProblematic.
// Lab records: C:/hc-runs/2026-12-21-interaction-access/lab/phaseD (R2, S1, S2, D2) and data/access-calibration.json.

/// <param name="Value">In game units.</param>
public sealed record NpcRule(string Name, float Value, bool Measured, string From);

public static class NpcPhysics
{
    static readonly List<NpcRule> _rows = [];
    public static IReadOnlyList<NpcRule> Rows => _rows;
    static float Measured(string name, float value, string from) { _rows.Add(new(name, value, true, from)); return value; }
    static float Assumed(string name, float value, string from) { _rows.Add(new(name, value, false, from)); return value; }

    /// <summary>Half the width of the body on its way.</summary>
    public static readonly float Radius = Measured("half the body's width", 22, "a line nothing cuts within 22 was always walked; a gap of 48 or more in a wall was walked 4 of 4, one of 44 or less stopped 4 of 4");
    /// <summary>What rises no higher than this above the walking ground is a step. The navmesh lies up to 12 under the floor it stands for.</summary>
    public static readonly float Step = Assumed("a step", 33, "a step of 32, the height the game's own platforms are built to, and 1 for a navmesh not quite on its floor; a box 20 high and 100 deep was walked over 4 of 4, and a navmesh was measured to lie up to 12 under its floor; the sum of the two is a choice");
    /// <summary>What stands on the floor and rises no higher than this may be climbed: a thin beam up to 64 always was, one of 66 to 72 now and then, one of 76 never; a deep box 48 high never. The limit lies just under 76.</summary>
    public static readonly float Climb = Measured("a low obstacle that may be climbed", 75.8f, "a beam on the floor up to 64 was crossed every time, at 66, 68, 70 and 72 1 of 3 each, at 76 never; between 72 and 76 nothing was measured; a box 48 high and 128 deep stopped 4 of 4; which depth decides is not known");
    /// <summary>What lies no further than this above or below belongs to the same place: a navcut and the ground it cuts, the two sides of a break in the navmesh, a table before a seat.</summary>
    public static readonly float SamePlace = Assumed("the height within which ground belongs together", 64, "half a body; no lab run was about it");
    /// <summary>A box this high above the ground and this wide every way is no beam: it stopped every try.</summary>
    public static readonly float DeepHigh = Measured("the height of a deep box that stops", 48, "a box 48 high and 128 deep stopped 4 of 4");
    public static readonly float DeepWide = Measured("the depth of a deep box that stops", 128, "the same box; how much less still stops is not known");
    /// <summary>A thing whose underside is higher than this over the floor is no step: the body meets it.</summary>
    public static readonly float Floating = Measured("a floating underside that is still stepped on", 22, "undersides at 8 to 14 were stepped on, one at 16 sometimes, 22 to 32 refused");
    public static readonly float HeadStop = Measured("head room that stops", 128, "an underside at 104 to 128 stopped every body measured, up to scale 1.339");
    public static readonly float HeadPass = Measured("head room that passes", 136, "an underside at 136 or more let every body measured through, up to scale 1.339");
    /// <summary>The largest body the head-room rows were measured with. A larger one is asked for room in proportion.</summary>
    public static readonly float HeadScale = Measured("the largest body measured for head room", 1.339f, "head-room series");
    /// <summary>How far to one side of its line an NPC slides round the edge of a thing.</summary>
    public static readonly float Slide = Measured("a slide past an edge", 23, "a post with one edge on the line was passed 4 of 4, which takes half the body's width aside (22, and 1 for the arithmetic); one centred on the line, which takes 46, 0 of 4");
    /// <summary>How far from a seat's marker the walk may end, with nothing between.</summary>
    public static readonly float SeatReach = Measured("the walk may end this far from a seat", 102, "walking ground ending 100 short of the chair's middle was used 4 of 4; its marker lies 2 behind the middle");
    public static readonly float SeatRefused = Measured("a seat this far from walking ground is refused", 150, "walking ground ending 150 and 200 short was refused 4 of 4");
    /// <summary>With a solid between, a seat is still taken from here: what ends at 81 in front of it leaves the body at 103.</summary>
    public static readonly float SeatPastSolid = Measured("a seat taken past a solid", 106, "a solid 34 deep whose outer face was 81 from the chair's middle: sat 4 of 4; the body then stands 103 from it and 105 from the marker");
    /// <summary>A solid on the way to a seat whose outer face is within this of it ended the walk, though there was room beside it.</summary>
    public static readonly float SeatLane = Measured("a solid before a seat ends the walk", 187, "outer faces at 101, 121, 147, 167 and 187 stopped every try, some with open floor at both ends");
    /// <summary>A strip of navmesh this narrow, for this long, was not walked.</summary>
    public static readonly float NarrowNavmesh = Assumed("a navmesh strip too narrow", 52, "strips 384 long: 56 and 64 wide were walked 4 of 4, 48 and 32 never; the middle is a choice");
    public static readonly float NarrowFor = Assumed("the length from which a narrow strip matters", 320, "only 384 was measured; navmesh in ordinary doorways is as narrow for a few steps and is walked");
    /// <summary>The use of a marker or a door from navmesh that ends short of it is taken to be as at a seat.</summary>
    public static readonly float MarkerReach = Assumed("the walk may end this far from a marker or door", 100, "taken from the seat row");
    /// <summary>How far apart two parts of the navmesh may lie for the break between them to be told as a gap.</summary>
    public static readonly float Gap = Assumed("a gap in the navmesh", 400, "gaps of 16 to 312 were never crossed, one of 400 was crossed 4 of 4");

    /// <summary>How much more head room a body of this scale is asked for than the bodies measured.</summary>
    public static float HeadFactor(float scale) => MathF.Max(1, scale / HeadScale);
}
