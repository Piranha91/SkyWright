using System.Numerics;
using System.Text;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Contracts;
using SkyWright.TestKit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Support for the access acceptance tests (plan 2026-12-21 interaction access, sections 5 and 9). A test builds a scene with
// the access fixture, runs both checks, AccessCauses and the join through their entry points, and compares a canonical
// rendering of what came back with the rendering the plan's table states. One Assert.Equal per test, so a failure shows the
// expected and the actual summary whole. In stage S0 every entry point is a stub, so every test here is red on that assertion.

/// <summary>Which calibration file a run reads: the test file that declares the needed behaviours measured, the shipped
/// file as it stands today, or the test file frozen before the player lab games (plan 13.13), in which the player rows the lab
/// measured are still not measured.</summary>
public enum Cal { Test, Shipped, BeforePlayerLab }

/// <summary>Which parts of a run the rendering shows.</summary>
[Flags]
public enum Show
{
    Warnings = 1, Impacts = 2, NpcUses = 4, PlayerUses = 8, Totals = 16, Rows = 32, BySetup = 64,
    /// <summary>Each use's verified repairs, proved "needed" units and where its search stopped.</summary>
    Repairs = 128,
    /// <summary>Not-assessed lines show the code without the sentence (where the plan names no sentence).</summary>
    CodesOnly = 256,
    /// <summary>A player outcome's move (walk or jump) where it states one.</summary>
    Moves = 512,
    Uses = NpcUses | PlayerUses,
    Default = Warnings | Uses | Totals,
}

/// <summary>One run of both checks, AccessCauses and the join.</summary>
public sealed record AccessRun(AccessCheckResult Npc, AccessCheckResult Player, AccessFindings Findings, AccessJoinResult Join);

/// <summary>A synthetic scene: the fixture, labels for its records (used in the rendering in place of FormKeys), and the
/// standard hall most cases start from.</summary>
public sealed partial class Scene : IDisposable
{
    public readonly AccessFixture F;
    readonly Dictionary<string, string> _labels = new(StringComparer.OrdinalIgnoreCase);
    FixtureOrder? _order;

    readonly string _prefix;
    public Scene(string prefix = "Ax", string? masterName = null) 
    {
        _prefix = prefix; F = new AccessFixture(prefix, masterName);
        // every load order of the game has playable adults, and the check measures against the tallest of them
        F.Master.Mod.Races.Add(new Mutagen.Bethesda.Skyrim.Race(new FormKey(F.Master.Key, 0xFA0), AccessFixture.Rel) { EditorID = "TestAdultRace", Height = new Mutagen.Bethesda.Plugins.Records.GenderedItem<float>(1, 1), Flags = Mutagen.Bethesda.Skyrim.Race.Flag.Playable });
    }

    public FixtureRef L(FixtureRef r, string label) { _labels[r.Key.ToString()] = label; return r; }
    public FormKey L(FormKey k, string label) { _labels[k.ToString()] = label; return k; }
    /// <summary>Label a room's navmesh "navmesh &lt;name&gt;" and its cell "&lt;name&gt;" (the name without the fixture's prefix).</summary>
    public FixtureRoom L(FixtureRoom room)
    {
        var name = room.EditorId.StartsWith(_prefix, StringComparison.Ordinal) ? room.EditorId[_prefix.Length..] : room.EditorId;
        _labels[room.Navmesh.ToString()] = "navmesh " + name; _labels[room.Cell.ToString()] = name;
        return room;
    }

    /// <summary>How the access sentences name a placed object: its base's editor id and its reference.</summary>
    public string Name(FixtureRef r) => F.Name(r);

    /// <summary>Replace every labelled FormKey in <paramref name="s"/> with its label.</summary>
    public string Sub(string s)
    {
        foreach (var (k, v) in _labels.OrderByDescending(p => p.Key.Length)) s = s.Replace(k, v, StringComparison.OrdinalIgnoreCase);
        return s;
    }

    public FixtureOrder Order => _order ??= F.Write();

    readonly HashSet<string> _focus = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Render only the uses whose target is one of these (other uses of the cell, its doors among them, are left out).</summary>
    public void Focus(params FixtureRef[] targets) { foreach (var t in targets) _focus.Add(t.Key.ToString()); }
    public void Focus(IEnumerable<FixtureRef> targets) => Focus(targets.ToArray());
    /// <summary>Whether a use's target is rendered (no focus: every target).</summary>
    public bool InFocus(string target) => _focus.Count == 0 || _focus.Contains(target);

    // ---- the standard hall --------------------------------------------------------------------------------------------
    // Hall: x 0..1024, y 0..512 (the chair hall of cases 1 and 2: x 0..1792, y 0..1024), floor top at z 0, walls 256 high on
    // four sides. Its only way in is a load door in the west wall at y 256 from the fixture's exterior cell, whose ground (a
    // slab 1024 x 1024 round the door) joins the edge of its window. The arrival inside is at (64, 256). The master's navmesh
    // covers the hall in 64-unit squares; the door triangle is by the door.

    public const float HallX = 1024, HallY = 512;
    /// <summary>The chair hall of cases 1 and 2: wide enough for 20 chairs with clear rows and room round each.</summary>
    public const float ChairHallX = 1792, ChairHallY = 1024;

    /// <summary>The size of the hall this scene built (<see cref="HallX"/> by <see cref="HallY"/> unless it is the chair hall).</summary>
    public float Width { get; private set; } = HallX;
    public float Depth { get; private set; } = HallY;

    /// <summary>The chair hall (<see cref="ChairHallX"/> by <see cref="ChairHallY"/>) for the 20 default chairs.</summary>
    public FixtureRoom BuildChairHall(string name = "Hall", Func<float, float, bool>? omitNav = null) =>
        BuildHall(name, omitNav, width: ChairHallX, depth: ChairHallY);

    /// <summary>The standard hall; with <paramref name="pitX"/> or <paramref name="pitY"/> its floor leaves out that band (a pit with nothing below).</summary>
    public FixtureRoom BuildHall(string name = "Hall", Func<float, float, bool>? omitNav = null, (float From, float To)? pitX = null, bool outsideDoor = true,
                                 float width = HallX, float depth = HallY, Action<NavShape>? addNav = null, (float From, float To)? pitY = null)
    {
        Width = width; Depth = depth;
        var hall = L(F.Room(name));
        var m = F.Master;
        if (pitX is { } pit) { m.Floor(hall, 0, 0, pit.From, depth); m.Floor(hall, pit.To, 0, width, depth); }
        else if (pitY is { } cut) { m.Floor(hall, 0, 0, width, cut.From); m.Floor(hall, 0, cut.To, width, depth); }
        else m.Floor(hall, 0, 0, width, depth);
        m.Wall(hall, new Vector2(0, 0), new Vector2(width, 0));
        m.Wall(hall, new Vector2(width, 0), new Vector2(width, depth));
        m.Wall(hall, new Vector2(width, depth), new Vector2(0, depth));
        m.Wall(hall, new Vector2(0, depth), new Vector2(0, 0));
        var nav = HallNav(omitNav, width, depth);
        addNav?.Invoke(nav);
        if (!outsideDoor) { m.Navmesh(hall, nav); return hall; }
        var (inside, outside) = m.LoadDoorOutside(hall, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0),
                                                  new Vector3(-512, 256, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(-600, 256, 0));
        L(inside, "hall door"); L(outside, "outside door");
        m.SolidOutside(new Vector3(-512, 256, -16), new Vector3(1024, 1024, 16));
        HallDoor = inside;
        m.Navmesh(hall, nav.DoorAt(new Vector2(32, 256), inside.Key));
        return hall;
    }

    /// <summary>Walls out from the hall's north wall at each of <paramref name="walls"/>, from y 384, with the master's navmesh left out beside them as a game's navmesh is: a way to an alcove then turns in clear of its walls.</summary>
    public void AlcoveWalls(FixtureRoom hall, params float[] walls)
    {
        foreach (var x in walls) F.Master.Wall(hall, new Vector2(x, 512), new Vector2(x, 384));
        F.Master.Cell(hall).NavigationMeshes.Clear();
        F.Master.Navmesh(hall, NavShape.Grid(0, 0, Width, Depth, 0, 32, (x, y) => y > 352 && walls.Any(w => MathF.Abs(x - w) < 32)).DoorAt(new Vector2(16, 256), HallDoor!.Key));
    }

    public FixtureRef? HallDoor { get; private set; }

    /// <summary>The record yaw that turns a model's +y axis (a door's or an actor's front) onto <paramref name="direction"/>:
    /// stated as a matrix and turned into the record's angles by the engine's own inverse (SpatialOverlap.RefrAngles), as
    /// <see cref="FixturePlugin.YawAlong"/> does for +x. A load door faces into its room, so its 128 u width lies along the
    /// wall, and the player arriving through it faces into the room too.</summary>
    public static float FacingYaw(Vector2 direction) =>
        SpatialOverlap.RefrAngles(Matrix4x4.CreateRotationZ(MathF.Atan2(direction.Y, direction.X) - MathF.PI / 2)).Z;

    /// <summary>The wall a later plugin stands across the hall's north-east corner, from (800, 512) to (1024, 288): it closes
    /// the corner off cleanly, 28 u clear of a chair at (960, 440).</summary>
    public static readonly (Vector2 From, Vector2 To) CornerWall = (new Vector2(800, 512), new Vector2(1024, 288));

    /// <summary>Add one square of walking ground from x0..x1, y0..y1, its west edge at <paramref name="zWest"/> and its east
    /// edge at <paramref name="zEast"/> (a ramp when they differ), split as <see cref="NavShape.Grid"/> splits its squares, so
    /// it links to the grid's squares where their edges meet.</summary>
    public static void Square(NavShape nav, float x0, float y0, float x1, float y1, float zWest, float zEast)
    {
        Vector3 a = new(x0, y0, zWest), b = new(x1, y0, zEast), c = new(x1, y1, zEast), d = new(x0, y1, zWest);
        nav.Triangles.Add((a, b, c, false));
        nav.Triangles.Add((a, c, d, false));
    }

    public static NavShape HallNav(Func<float, float, bool>? omit = null, float width = HallX, float depth = HallY) =>
        NavShape.Grid(0, 0, width, depth, 0, 64, omit);

    /// <summary>The two triangles of <paramref name="shape"/> that share the edge from <paramref name="a"/> to <paramref name="b"/>
    /// (by their index in the shape as written), for naming a lost edge.</summary>
    public static (int From, int To) TrianglesAcross(NavShape shape, Vector3 a, Vector3 b)
    {
        static bool Has(Vector3 p, (Vector3 A, Vector3 B, Vector3 C, bool Deleted) t) => t.A == p || t.B == p || t.C == p;
        var hits = Enumerable.Range(0, shape.Triangles.Count).Where(i => Has(a, shape.Triangles[i]) && Has(b, shape.Triangles[i])).ToList();
        if (hits.Count != 2) throw new InvalidOperationException($"the fixture's navmesh has {hits.Count} triangles on the edge {a} to {b}, not 2");
        return (hits[0], hits[1]);
    }

    /// <summary>The navmesh as a later plugin states it, with the hall door's triangle kept.</summary>
    public NavShape HallNavWithDoor(Func<float, float, bool>? omit = null) => HallNav(omit, Width, Depth).DoorAt(new Vector2(32, 256), HallDoor!.Key);

    /// <summary>Column and row spacing of the chairs: a chair is 48 x 48, so 144 leaves 96 u between neighbours (more than twice
    /// the 44 u an NPC of the test calibration's radius 22 needs) and 176 leaves 128 u in front of each row, so a body standing
    /// at one chair's front (26 to 70 u from its edge) is clear of the row behind and a 40 u cupboard in front of one chair
    /// leaves a 76 u lane past it.</summary>
    public const float ChairColumnSpacing = 144, ChairRowSpacing = 176;

    /// <summary><paramref name="count"/> chairs of the master in rows of five from (<paramref name="fromX"/>, <paramref name="y"/>)
    /// eastwards, each further row <see cref="ChairRowSpacing"/> to the south, each chair facing south. The default 20 stand in
    /// the chair hall (<see cref="BuildChairHall"/>) east of x 1064 (x 1088..1664, y 880..352); <paramref name="toX"/> is kept
    /// for the one-chair calls and must not be passed below the last column.</summary>
    public List<FixtureRef> Chairs(FixtureRoom hall, int count = 20, float fromX = 1088, float toX = 1664, float y = 880, FormKey? chairBase = null)
    {
        var b = chairBase ?? F.Chair();
        var list = new List<FixtureRef>();
        int perRow = Math.Min(count, 5);
        if (count > 1 && fromX + (perRow - 1) * ChairColumnSpacing + 24 > Width - 64)
            throw new ArgumentException($"{count} chairs from x {fromX} need the chair hall (BuildChairHall), not a hall {Width} wide");
        if (count > 1 && fromX + (perRow - 1) * ChairColumnSpacing > toX + 0.01f)
            throw new ArgumentException($"{count} chairs in rows of {perRow} from x {fromX} do not fit before x {toX}");
        for (int i = 0; i < count; i++)
        {
            int row = i / perRow, col = i % perRow;
            list.Add(L(F.Master.Place(hall, b, new Vector3(fromX + col * ChairColumnSpacing, y - row * ChairRowSpacing, 0), MathF.PI), $"chair{i + 1:00}"));
        }
        return list;
    }

    // ---- running -------------------------------------------------------------------------------------------------------

    public static AccessCalibration Calibration(Cal cal, string testFile = "test-measured.json") => cal switch
    {
        Cal.Test => AccessCalibration.ReadFile(AccessCalibrationTests.TestPath(testFile), allowTest: true),
        Cal.BeforePlayerLab => AccessCalibration.ReadFile(AccessCalibrationTests.TestPath(AccessTestCalibrationFileTests.BeforePlayerLab), allowTest: true),
        _ => AccessCalibration.ReadFile(AccessCalibrationTests.ShippedPath),
    };

    public static readonly ActiveSetup Ordinary = ActiveSetup.OrdinaryStated("named by the test");
    public static ActiveSetup C1 => new(new MovementSetup("C1", ["C1Jumping.esp"]), SetupIdentification.Stated, "named by the test", []);
    public static ActiveSetup NotIdentified => new(null, SetupIdentification.NotIdentified, "no jump mod could be matched in the profile", []);

    public AccessCheckInput Input(Cal cal, IReadOnlyList<FixturePlugin> order, ActiveSetup? setup = null, AccessLimits? limits = null,
                                  AccessCheckResult? baseResult = null, string testFile = "test-measured.json")
    {
        var (table, sha) = PrimitiveSolidity.ReadFile(Path.Combine(AccessTestCalibrationGuardTests.BuildData(), "primitive-solidity.json"));
        var selected = Selected(order);
        return new AccessCheckInput(Order.Of([.. order]), Calibration(cal, testFile), Reader, table, sha, setup ?? Ordinary,
                                    limits ?? AccessLimits.Default, null, baseResult)
        { Arms = Selection(order), Scenes = new FixtureSceneSource(this, order, selected, table) };
    }

    /// <summary>The mods a fixture run evaluates: every plugin of the order but the fixture's master, an in-place selection.</summary>
    public IReadOnlyList<FixturePlugin> Selected(IReadOnlyList<FixturePlugin> order) => order.Where(p => p.Key != F.Master.Key && !NotSelected.Contains(p)).ToList();

    /// <summary>Plugins of the order that are enabled but not selected (they stay in <c>without-selection</c>).</summary>
    public readonly HashSet<FixturePlugin> NotSelected = new();

    /// <summary>The default actor's height factor before its placed scale: its race's height times its own height setting, a
    /// Nord at height setting 1 (race height 1.03), so it stands 128 x 1.03 = 131.84 u at scale 1.</summary>
    public const float DefaultHeightFactor = 1.03f;

    /// <summary>The height factor the scene source gives an NPC base other than the default; null: could not be read.</summary>
    public readonly Dictionary<Mutagen.Bethesda.Plugins.FormKey, float?> HeightFactors = new();

    /// <summary>The height factor of a placed actor's NPC base (<see cref="DefaultHeightFactor"/> unless the test says otherwise).</summary>
    public float? HeightFactor(Mutagen.Bethesda.Plugins.FormKey? npc) =>
        npc is { } k && HeightFactors.TryGetValue(k, out var f) ? f : DefaultHeightFactor;

    /// <summary>An NPC base's race height, own height setting and body kind as a use's actor list gives them, where the test
    /// sets them; otherwise a Nord adult (race height 1.03) at own height 1.0, and unread (both null) where
    /// <see cref="HeightFactors"/> says the height could not be read.</summary>
    public readonly Dictionary<Mutagen.Bethesda.Plugins.FormKey, (float Race, float Own, AccessNpcBodyKind Body)> Bodies = new();
    /// <summary>The race and sex a scene gives an NPC base; any other NPC is the man of NordRace of the lab's trials.</summary>
    public readonly Dictionary<Mutagen.Bethesda.Plugins.FormKey, (Mutagen.Bethesda.Plugins.FormKey Race, string Name, AccessNpcSex Sex)> Races = new();

    /// <summary>The default heights of the playable adults every setup gives; null, unless the test sets them: none are given, and head room is then not judged by height.</summary>
    public AccessPlayableHeights? PlayableHeights;

    /// <summary>A change the test makes to every use the scene source gives (to stand in for what a reader would fill).</summary>
    public Func<AccessCandidateUse, AccessCandidateUse>? UseHook;

    /// <summary>Model files that only some arms carry (plan 10R.6): a loose file of a mod with no plugin, selected as a mod of
    /// its own, or a file only an archive plugin provides. An arm reads one when it holds <c>Provider</c> (a mod name or a
    /// plugin file name); a provider listed later wins.</summary>
    public readonly List<(string Path, FixtureMesh Mesh, string Provider)> ArmMeshes = new();

    /// <summary>Mods with no plugin, selected by name (their loose files are in <see cref="ArmMeshes"/>).</summary>
    public readonly List<string> LooseMods = new();

    /// <summary>The selection record of a fixture run (plan 10R.2): an in-place entry, one mod per selected plugin.</summary>
    public AccessArmSelection Selection(IReadOnlyList<FixturePlugin> order) =>
        AccessArmSelection.InPlace([.. Selected(order).Select(p => new AccessSelectedMod(p.FileName, [p.FileName], [])),
                                    .. LooseMods.Select(m => new AccessSelectedMod(m, [], [m]))]);

    public AccessMeshFacts? Reader(string path) => ReaderFor(null)(path);

    /// <summary>The mesh reader of an arm that holds <paramref name="providers"/> (null: every provider, the combined arm).</summary>
    public AccessMeshReader ReaderFor(IReadOnlySet<string>? providers) => path =>
    {
        var p = path.Replace('/', '\\');
        if (p.StartsWith("meshes\\", StringComparison.OrdinalIgnoreCase)) p = p["meshes\\".Length..];
        var arm = ArmMeshes.LastOrDefault(a => string.Equals(a.Path, p, StringComparison.OrdinalIgnoreCase) && (providers is null || providers.Contains(a.Provider)));
        return Facts(arm.Mesh ?? F.Lookup(path));
    };

    static AccessMeshFacts? Facts(FixtureMesh? fm) => fm is { } m
        ? new AccessMeshFacts(m.Collision.Select(b => new AccessBox(b.Min, b.Max, b.Layer) { Filter = b.Filter }).ToList(),
                              m.Triangles.Select(t => new AccessTriangle(t.A, t.B, t.C, t.Layer)).ToList(),
                              m.Entries.Select(e => new FurnitureEntry(e.Offset, e.Heading, e.Animation, e.EntryPoints)).ToList(),
                              m.Complete, m.Provider) { DoorPoses = m.DoorPoses }
        : null;

    public static AccessReceipt Receipt(AccessCheckResult r, AccessProgramState state = AccessProgramState.Ran, string setup = MovementSetup.OrdinaryName,
                                        AccessArmSelection? arms = null) =>
        new(r.Kind, state, state == AccessProgramState.Ran ? r : null, AccessArms.Combined, "inputs-1", AccessPreviousState.OfArm(AccessArms.WithoutSelection).Key,
            setup, AccessConfigurationIdentity.CurrentModelVersion) { Arms = arms };

    public AccessRun Run(Cal cal, IReadOnlyList<FixturePlugin> order, ActiveSetup? setup = null, AccessLimits? limits = null,
                         IReadOnlyList<OtherCheckRow>? others = null, string testFile = "test-measured.json")
    {
        var input = Input(cal, order, setup, limits, testFile: testFile);
        var npc = NpcAccessCheck.Run(input);
        var player = PlayerAccessCheck.Run(input);
        var findings = AccessCauses.Findings([npc, player]);
        SkyWright.Engine.Tests.Access.Findings.LossPlaces.Check(findings, npc, player);
        string setupName = (setup ?? Ordinary).Setup?.Name ?? "not identified";
        var arms = Selection(order);
        var join = AccessJoin.Join(Receipt(npc, setup: setupName, arms: arms), Receipt(player, setup: setupName, arms: arms), others ?? []);
        return new AccessRun(npc, player, findings, join);
    }

    // ---- rendering -----------------------------------------------------------------------------------------------------

    public string Render(AccessRun r, Show show = Show.Default)
    {
        var sb = new StringBuilder();
        var byId = r.Join.Warnings.ToDictionary(f => f.FindingId, Units);
        if (show.HasFlag(Show.Warnings))
        {
            sb.Append("warnings: ").Append(r.Join.Totals.Warnings).Append('\n');
            foreach (var line in r.Join.Warnings.Select(f => Finding(f, byId, show)).Order(StringComparer.Ordinal)) sb.Append(line);
        }
        if (show.HasFlag(Show.NpcUses)) Uses(sb, "npc", r.Npc, show);
        if (show.HasFlag(Show.PlayerUses)) Uses(sb, "player", r.Player, show);
        if (show.HasFlag(Show.Rows))
            foreach (var row in r.Findings.Rows.Select(x => Sub(x.Identity)).Order(StringComparer.Ordinal)) sb.Append("row ").Append(row).Append('\n');
        if (show.HasFlag(Show.Totals))
        {
            var t = r.Join.Totals;
            sb.Append($"totals: warnings {t.Warnings}, lost uses {t.LostUses}, npc impacts {t.NpcImpacts}, player impacts {t.PlayerImpacts?.ToString() ?? "none"}, " +
                      $"listed under several {t.ListedUnderSeveral}, with its masters alone {t.InsideOneMod}\n");
        }
        return sb.ToString();
    }

    string Units(AccessFinding f) => string.Join(" | ", f.Units.Select(u => $"{Sub(u.FormKey)} by {u.Plugin}"));

    string Finding(AccessFinding f, Dictionary<string, string> byId, Show show)
    {
        var sb = new StringBuilder();
        int npc = f.Impacts.Count(i => i.Use.Kind == AccessCheckKind.NpcAccess), player = f.Impacts.Count - npc;
        sb.Append($"finding {f.Shape} [{Units(f)}]{(f.LikelyRepairs is { } l ? $" or likely [{string.Join(" | ", l.Select(r => string.Join(" + ", r.Units.Select(u => $"{Sub(u.FormKey)} by {u.Plugin}"))).Distinct().Order(StringComparer.Ordinal))}]" : "")} npc {npc} player {player}");
        if (f.HostedBy is not null) sb.Append(" hosted by ").Append(Sub(f.HostedBy));
        foreach (var refId in f.RefersTo.Select(x => byId.TryGetValue(x, out var u) ? "[" + u + "]" : Sub(x)).Order(StringComparer.Ordinal))
            sb.Append(" refers to ").Append(refId);
        if (f.InsideOneMod is not null) sb.Append(" with its masters alone ").Append(f.InsideOneMod);
        sb.Append('\n');
        if (show.HasFlag(Show.Impacts))
            foreach (var line in f.Impacts.Select(Impact).Order(StringComparer.Ordinal)) sb.Append(line);
        return sb.ToString();
    }

    string Impact(AccessImpact i)
    {
        var sb = new StringBuilder($"  impact {Sub(AccessIdentity.Use(i.Use))}: {Outcome(i.Outcome)}; repaired by {Sub(i.RepairedBy)}");
        if (i.AlsoNeeds.Count > 0) sb.Append("; also needs ").Append(string.Join(" + ", i.AlsoNeeds.Select(u => Sub(u.FormKey))));
        if (i.ListedUnder > 1) sb.Append($"; listed under {i.ListedUnder} changes");
        foreach (var s in i.BySetup) sb.Append("; ").Append(Outcome(s));
        return sb.Append('\n').ToString();
    }

    void Uses(StringBuilder sb, string cls, AccessCheckResult r, Show show)
    {
        var uses = r.Uses.Where(u => _focus.Count == 0 || _focus.Contains(u.Use.Target)).ToList();
        sb.Append(cls).Append(" uses: ").Append(uses.Count).Append('\n');
        foreach (var g in uses.GroupBy(u => UseLine(u, show)).OrderBy(g => g.Key, StringComparer.Ordinal))
            sb.Append("  ").Append(g.Count()).Append(" x ").Append(g.Key).Append('\n');
    }

    string UseLine(AccessUseResult u, Show show)
    {
        var s = Outcome(u.Outcome, show);
        foreach (var n in u.Notes) s += $"; note \"{Sub(n)}\"";
        if (show.HasFlag(Show.BySetup)) foreach (var b in u.BySetup) s += "; " + Outcome(b, show);
        if (show.HasFlag(Show.Repairs))
        {
            s += "; repairs: " + (u.Repairs.Count == 0 ? "none" : string.Join(" or ", u.Repairs.Select(r => $"[{Sub(r.Combination)}] {r.Strength}").Order(StringComparer.Ordinal)));
            s += "; needed: " + (u.Needed.Count == 0 ? "none" : string.Join(" + ", u.Needed.Select(n => Sub(n.Unit.FormKey)).Order(StringComparer.Ordinal)));
            if (u.Search?.StoppedAt is { } stop) s += $"; search stopped: \"{Sub(stop.Sentence)}\"";
        }
        return s;
    }

    public string Outcome(AccessOutcome o, Show show = Show.Default)
    {
        var s = $"{o.Kind} at {o.Step}";
        if (o.Mod is not null) s += $" by {o.Mod}";
        bool codes = show.HasFlag(Show.CodesOnly);
        if (o.Reason is not null) s += codes ? $": {o.Reason.Code}" : $": {o.Reason.Code} \"{Sub(o.Reason.Sentence)}\"";
        foreach (var a in o.AlsoWithheldBy) s += codes ? $"; also withheld: {a.Reason.Code}" : $"; also withheld: {a.Reason.Code} \"{Sub(a.Reason.Sentence)}\"";
        foreach (var c in o.Conditions) s += $" (if {c.Kind} {c.Subject}: {c.State})";
        if (o.Note is not null) s += $" [{Sub(o.Note)}]";
        if (show.HasFlag(Show.Moves) && o.Move is { } move) s += $"; move {move}";
        return s;
    }

    /// <summary>A recheck: each earlier row's two statuses (grouped), then each earlier warning by its units.</summary>
    public string RenderRecheck(AccessRun before, AccessRecheckResult rec, bool byIdentity = false)
    {
        var sb = new StringBuilder();
        var units = before.Join.Warnings.ToDictionary(f => f.FindingId, Units);
        sb.Append("rows: ").Append(rec.Rows.Count).Append('\n');
        if (byIdentity)
            foreach (var line in rec.Rows.Select(p => $"  {Sub(p.Key)}: cause {p.Value.Cause}, use {p.Value.Use}").Order(StringComparer.Ordinal)) sb.Append(line).Append('\n');
        else
            foreach (var g in rec.Rows.Values.GroupBy(v => $"cause {v.Cause}, use {v.Use}").OrderBy(g => g.Key, StringComparer.Ordinal))
                sb.Append("  ").Append(g.Count()).Append(" x ").Append(g.Key).Append('\n');
        foreach (var line in rec.Warnings.Select(w => $"warning [{(units.TryGetValue(w.FindingId, out var u) ? u : Sub(w.FindingId))}]: " +
                                                      $"{(w.Cleared ? "cleared" : "not cleared")}, {w.UsesWorkAgain} work again, {w.UsesStillOut} still out, {w.UsesNotMeasured} not measured")
                                          .Order(StringComparer.Ordinal))
            sb.Append(line).Append('\n');
        return sb.ToString();
    }

    /// <summary>The one assertion of an acceptance test: the expected rendering (labels substituted the same way) against the
    /// run's.</summary>
    public void Check(Expect expected, AccessRun run, Show show = Show.Default) =>
        Xunit.Assert.Equal(Sub(expected.Render(show)), Render(run, show));

    /// <summary>Plugins the arm views opened, closed before the fixture's folder is removed.</summary>
    public readonly List<IDisposable> Opened = new();

    public void Dispose()
    {
        foreach (var d in Opened) d.Dispose();
        Opened.Clear();
        _order?.Dispose();
    }
}

/// <summary>Builds the expected rendering line by line, in the rendering's order and form.</summary>
public sealed partial class Expect
{
    readonly List<string> _warnings = new(), _rows = new();
    readonly List<(int N, string Line)> _npc = new(), _player = new();
    int _w; int?[]? _totals; bool _npcShown, _playerShown; int _npcCount, _playerCount;

    public Expect Warnings(int n) { _w = n; return this; }
    /// <summary>A finding line (and, for Show.Impacts, its impact lines, each starting with two spaces).</summary>
    public Expect Finding(string text) { _warnings.Add(text); return this; }
    public Expect Npc(int total, params (int N, string Line)[] lines) { _npcShown = true; _npcCount = total; _npc.AddRange(lines); return this; }
    public Expect Player(int total, params (int N, string Line)[] lines) { _playerShown = true; _playerCount = total; _player.AddRange(lines); return this; }
    public Expect Row(string identity) { _rows.Add(identity); return this; }
    public Expect Totals(int warnings, int lost, int npc, int player, int several = 0, int inside = 0) { _totals = [warnings, lost, npc, player, several, inside]; return this; }

    public string Render(Show show = Show.Default)
    {
        var sb = new StringBuilder();
        if (show.HasFlag(Show.Warnings))
        {
            sb.Append("warnings: ").Append(_w).Append('\n');
            foreach (var w in _warnings.Order(StringComparer.Ordinal)) sb.Append(w.TrimEnd('\n')).Append('\n');
        }
        if (show.HasFlag(Show.NpcUses) && _npcShown) Uses(sb, "npc", _npcCount, _npc);
        if (show.HasFlag(Show.PlayerUses) && _playerShown) Uses(sb, "player", _playerCount, _player);
        if (show.HasFlag(Show.Rows)) foreach (var r in _rows.Order(StringComparer.Ordinal)) sb.Append("row ").Append(r).Append('\n');
        if (show.HasFlag(Show.Totals) && _totals is { } t)
            sb.Append($"totals: warnings {t[0]}, lost uses {t[1]}, npc impacts {t[2]}, player impacts {t[3]?.ToString() ?? "none"}, listed under several {t[4]}, with its masters alone {t[5]}\n");
        return sb.ToString();
    }

    static void Uses(StringBuilder sb, string cls, int total, List<(int N, string Line)> lines)
    {
        sb.Append(cls).Append(" uses: ").Append(total).Append('\n');
        foreach (var (n, line) in lines.OrderBy(l => l.Line, StringComparer.Ordinal)) sb.Append("  ").Append(n).Append(" x ").Append(line).Append('\n');
    }
}

/// <summary>Sentences and outcome words the expectations use, built from the fixed templates (never typed twice).</summary>
public static class Say
{
    public static string NA(AccessStep step, NotAssessedCode code, params (string, string)[] values) =>
        $"NotAssessed at {step}: {code} \"{NotAssessedReason.Of(code, values).Sentence}\"";

    public static string Also(NotAssessedCode code, params (string, string)[] values) =>
        $"; also withheld: {code} \"{NotAssessedReason.Of(code, values).Sentence}\"";

    /// <summary>The same for a reason of the player check, which has its own list.</summary>
    public static string NA(AccessStep step, PlayerNotAssessedCode code, params (string, string)[] values)
    {
        var (established, open) = PlayerNotAssessedWords.Templates[code]; string said = established + " " + open;
        foreach (var (name, value) in values) said = said.Replace("{" + name + "}", value, StringComparison.Ordinal);
        return $"NotAssessed at {step}: {code} \"{said}\"";
    }

    /// <summary>A reason the deferred player check gives by name, for one whose words are not written yet.</summary>
    public static string NAOpen(AccessStep step, string code) => $"NotAssessed at {step}: {code}";

    public static string NACode(AccessStep step, NotAssessedCode code) => $"NotAssessed at {step}: {code}";

    public static string Lost(AccessStep step) => $"Lost at {step}";

    /// <summary>A note on a use, as the rendering prints one: a seat sentence of plan 11.6 among them.</summary>
    public static string Note(AccessSentence s) => $"; note \"{s.Text}\"";
    public static string Ok(AccessStep step) => $"Accessible at {step}";
}

/// <summary>The fixtures' scene source (plan 10R.7): each arm of an in-place entry, and (i) and (ii), as the fixture's own
/// plugins in load order, with the fixture's mesh reader. An undo set is built by reading the arm's plugins with every
/// version of each unit's record left out that the earlier setup lacks (the order reader's skip set), so the record is back to
/// the earlier setup's version (a record new since is gone; a removal or a move is undone; a navmesh's links are matched again
/// by the view). A unit whose plugin is not in the arm, a unit that is not a record (a mesh file) or an undo the test sets in
/// <see cref="Refuse"/> is answered with the reason it was not built.</summary>
public sealed class FixtureSceneSource(Scene scene, IReadOnlyList<FixturePlugin> order, IReadOnlyList<FixturePlugin> selected,
                                       IReadOnlyList<PrimitiveMeasurement>? markers = null) : IAccessSceneSource
{
    /// <summary>Every build asked of this source, in order: the arm and the size of its undo set (plan 13.2's counts).</summary>
    public readonly List<(string Arm, int Undone)> Builds = new();

    public AccessArmBuild Build(string arm, IReadOnlyList<RepairUnit> undo) => Make(arm, undo, null);
    public AccessArmBuild Build(string arm, IReadOnlyList<RepairUnit> undo, string baseline) => Make(arm, undo, baseline);

    AccessArmBuild Make(string arm, IReadOnlyList<RepairUnit> undo, string? baseline)
    {
        Builds.Add((arm, undo.Count));
        var plugins = Plugins(arm);
        if (plugins is null) return new(arm, undo, [], null, $"the test scene has no setup named '{arm}'");
        var earlier = baseline is null ? null : Plugins(baseline);
        if (undo.FirstOrDefault(u => u.Kind == RepairUnitKind.MeshFile) is { } mesh)
            return new(arm, undo, [], null, $"the test scene cannot write its plugins with {mesh.Label ?? mesh.Cause} undone");
        if (undo.Count > 0 && earlier is null) return new(arm, undo, [], null, "the test scene was not told which earlier setup the undo goes back to");
        var skip = new HashSet<(int P, Mutagen.Bethesda.Plugins.FormKey Record)>();
        foreach (var u in undo)
        {
            if (Refuse.TryGetValue(u.FormKey, out var why)) return new(arm, undo, [], null, why);
            int p = plugins.ToList().FindIndex(x => string.Equals(x.FileName, u.Plugin, StringComparison.OrdinalIgnoreCase));
            if (!Mutagen.Bethesda.Plugins.FormKey.TryFactory(u.FormKey, out var k)) return new(arm, undo, [], null, $"{u.FormKey} names no record");
            if (p < 0) return new(arm, undo, [], null, $"{u.Plugin} is not in this setup");
            for (int i = 0; i < plugins.Count; i++) if (!earlier!.Contains(plugins[i])) skip.Add((i, k));
        }
        var reader = scene.ReaderFor(Providers(arm, plugins));
        var view = new FixtureArmView(scene, plugins, reader, markers, skip);
        if (skip.Count > 0 && view.LeftWithoutSwitch(skip.Select(x => x.Record)) is { Count: > 0 } left) return AccessArmBuild.WithoutSwitch(arm, undo, left);
        return new(arm, undo, scene.Order.Of([.. plugins]), reader) { View = view };
    }

    /// <summary>Units (by form key) whose undo the test makes fail, with the clause the source gives.</summary>
    public readonly Dictionary<string, string> Refuse = new(StringComparer.Ordinal);

    /// <summary>The providers an arm holds: its plugins' file names and the loose mods it carries.</summary>
    IReadOnlySet<string> Providers(string arm, IReadOnlyList<FixturePlugin> plugins)
    {
        var set = new HashSet<string>(plugins.Select(p => p.FileName), StringComparer.OrdinalIgnoreCase);
        var prev = AccessPreviousState.Parse(arm);
        foreach (var m in scene.LooseMods)
            if (arm == AccessArms.Combined || prev is { Kind: not AccessPreviousKind.Arm } && prev.Mods.Contains(m, StringComparer.OrdinalIgnoreCase)) set.Add(m);
        return set;
    }

    IReadOnlyList<FixturePlugin>? Plugins(string arm)
    {
        var without = order.Where(p => !selected.Contains(p)).ToList();
        if (arm == AccessArms.Combined) return order;
        if (arm == AccessArms.WithoutSelection || arm == AccessPreviousState.OfArm(AccessArms.WithoutSelection).Key) return without;
        if (AccessPreviousState.Parse(arm) is not { } prev) return null;
        if (prev.Kind == AccessPreviousKind.BaseGame) return order.Where(p => HarnessShared.BaseGamePlugins.IsBaseGame(p.FileName)).ToList();
        var named = selected.Where(p => prev.Mods.Contains(p.FileName, StringComparer.OrdinalIgnoreCase)).ToList();
        int loose = prev.Mods.Count(m => scene.LooseMods.Contains(m, StringComparer.OrdinalIgnoreCase));
        if (named.Count + loose != prev.Mods.Count) return null;
        if (named.Count == 0) return prev.Kind == AccessPreviousKind.ModsOwnArm ? without : order.Where(p => p.Key == scene.F.Master.Key).ToList();
        if (prev.Kind == AccessPreviousKind.ModsOwnArm) return order.Where(p => without.Contains(p) || named.Contains(p)).ToList();
        // (ii): the mod and the closure of its masters, in load order
        var closure = new HashSet<FixturePlugin>();
        void Add(FixturePlugin p) { if (closure.Add(p)) foreach (var m in p.Masters) Add(m); }
        foreach (var n in named) Add(n);
        return order.Where(closure.Contains).ToList();
    }
}

/// <summary>A scene source whose views answer as <paramref name="answer"/> says: given the setup, the question's name, what it was asked with, and what asks
/// the view itself.</summary>
sealed class ViewsAnswering(IAccessSceneSource inner, Func<string, string, object?[], Func<object?>, object?> answer) : IAccessSceneSource
{
    public AccessArmBuild Build(string arm, IReadOnlyList<RepairUnit> undo) => Over(arm, inner.Build(arm, undo));
    public AccessArmBuild Build(string arm, IReadOnlyList<RepairUnit> undo, string baseline) => Over(arm, inner.Build(arm, undo, baseline));
    AccessArmBuild Over(string arm, AccessArmBuild b) => b.View is { } view ? b with { View = AnsweringView.Over(view, (method, args, ask) => answer(arm, method, args, ask)) } : b;
}

/// <summary>Made at run time over a view; public because the runtime asks that of the class it derives from.</summary>
public class AnsweringView : System.Reflection.DispatchProxy
{
    IAccessArmView _view = null!; Func<string, object?[], Func<object?>, object?> _answer = null!;
    internal static IAccessArmView Over(IAccessArmView view, Func<string, object?[], Func<object?>, object?> answer)
    {
        var p = Create<IAccessArmView, AnsweringView>(); var its = (AnsweringView)(object)p;
        its._view = view; its._answer = answer;
        return p;
    }

    protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args) => _answer(method!.Name, args ?? [], () =>
    {
        try { return method.Invoke(_view, args); }
        catch (System.Reflection.TargetInvocationException e) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException!).Throw(); throw; }
    });
}

/// <summary>A plain room of 384 by 256 units with navmesh over it and a floor slab whose top is at z 0.</summary>
public static class PlainRoom
{
    public static FixtureRoom Build(Scene s, string name)
    {
        var room = s.L(s.F.Room(name));
        s.L(s.F.Master.Floor(room, 0, 0, 384, 256), "floor");
        s.F.Master.Navmesh(room, NavShape.Grid(0, 0, 384, 256, 0));
        return room;
    }
}
