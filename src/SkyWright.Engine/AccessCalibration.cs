using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace SkyWright.Engine;

// ACCESS CALIBRATION (plan section 4): one data file, Data\access-calibration.json (shipped from data\ by the build), with one
// entry per behaviour that decides a verdict. The access checks read every threshold from it and from nowhere else. A band
// has a generous end (the end that favours access) and a strict end (the end that is certain); a missing end is open, and
// the two passes do the rest. The reader refuses a file it cannot read, or a test file, with one plain sentence. The file's
// SHA-256 is part of the run's configuration identity (AccessConfigurationIdentity).

/// <summary>The behaviours the calibration file must hold, one id each, with the section-4 row it belongs to. A row that names
/// several quantities (the player's body, the jump) has one entry per quantity.</summary>
public static class AccessBehaviours
{
    public const string NpcStepUp = "npc.step-up";
    public const string NpcNarrowing = "npc.narrowing";
    public const string NpcBodyRadius = "npc.body-radius";
    public const string NpcFloatWall = "npc.float-wall";
    public const string NpcWalkingGroundGap = "npc.walking-ground-gap";
    public const string NpcWallOnWalkingGround = "npc.wall-on-walking-ground";
    public const string NpcSeatUse = "npc.seat-use";
    public const string SeatLastStretch = "seat.last-stretch";
    public const string SeatEntryOffWalkingGround = "seat.entry-off-walking-ground";
    public const string NpcNavcutBox = "npc.navcut-box";
    public const string NpcClosedDoor = "npc.closed-door";
    public const string WarpNotAccess = "rule.warp-not-access";
    public const string SeatReservation = "seat.reservation";
    public const string PlayerStepUp = "player.step-up";
    public const string PlayerBodyRadius = "player.body-radius";
    public const string PlayerBodyHeight = "player.body-height";
    public const string PlayerSlopeTerrain = "player.slope-terrain";
    public const string PlayerSlopeMesh = "player.slope-mesh";
    public const string PlayerJumpStandingHeight = "player.jump.standing-height";
    public const string PlayerJumpRunningHeight = "player.jump.running-height";
    public const string PlayerJumpGap = "player.jump.gap";
    public const string PlayerJumpSetups = "player.jump.setups";
    public const string PlayerDropNoDamage = "player.drop-no-damage";
    public const string PlayerPickLength = "player.pick-length";
    public const string PlayerPickLineStops = "player.pick-line-stops";
    public const string PlayerLoadDoorLanding = "player.load-door-landing";
    public const string LayersStaticWallsFloors = "layers.static-walls-floors";
    public const string LayersOther = "layers.other";

    /// <summary>Behaviours that can also be calibrated per movement setup: an entry "&lt;id&gt;@&lt;setup&gt;" holds that setup's
    /// value; the plain id holds the ordinary game's.</summary>
    public static readonly IReadOnlySet<string> PerSetup = new HashSet<string>(StringComparer.Ordinal)
        { PlayerJumpStandingHeight, PlayerJumpRunningHeight, PlayerJumpGap, PlayerDropNoDamage };

    /// <summary>The id of a behaviour under a setup ("ordinary" is the plain id).</summary>
    public static string ForSetup(string id, string setup) =>
        setup == MovementSetup.OrdinaryName ? id
        : PerSetup.Contains(id) ? id + "@" + setup : throw new ArgumentException($"the behaviour '{id}' is not calibrated per setup");

    public static readonly IReadOnlyList<string> All =
    [
        NpcStepUp, NpcNarrowing, NpcBodyRadius, NpcFloatWall, NpcWalkingGroundGap, NpcWallOnWalkingGround, NpcSeatUse,
        SeatLastStretch, SeatEntryOffWalkingGround, NpcNavcutBox, NpcClosedDoor, WarpNotAccess, SeatReservation,
        PlayerStepUp, PlayerBodyRadius, PlayerBodyHeight, PlayerSlopeTerrain, PlayerSlopeMesh, PlayerJumpStandingHeight,
        PlayerJumpRunningHeight, PlayerJumpGap, PlayerJumpSetups, PlayerDropNoDamage, PlayerPickLength, PlayerPickLineStops,
        PlayerLoadDoorLanding, LayersStaticWallsFloors, LayersOther,
    ];
}

/// <summary>A count behind a value: in <paramref name="Class"/>, <paramref name="Numerator"/> of <paramref name="Denominator"/>
/// trials did the thing the entry's quantity names; <paramref name="Scored"/> is false for a pilot the source did not score.</summary>
public sealed record AccessCount(string Class, int Numerator, int Denominator, bool Scored);

/// <summary>A band's two ends. Null is an open end. Each end says whether the value itself is inside.</summary>
public sealed record AccessBand(float? Generous, bool GenerousInclusive, float? Strict, bool StrictInclusive)
{
    public bool GenerousOpen => Generous is null;
    public bool StrictOpen => Strict is null;
}

/// <summary>One entry of the file: the behaviour, its section-4 row, the quantity it measures (so the two ends have one
/// meaning), the unit (null for a rule or a category), its status, its band, what is known in words, the counts, the evidence
/// paths, the date, the owner, the test that will settle it, and what it withholds while open.</summary>
public sealed record AccessCalibrationEntry(string Id, string Row, string Quantity, string? Unit, string Status, AccessBand Band,
                                            string Known, IReadOnlyList<AccessCount> Counts, IReadOnlyList<string> Evidence,
                                            string Date, string Owner, string Test, string Withholds);

/// <summary>The file could not be used; the message is one plain sentence: what went wrong and what to try.</summary>
public sealed class AccessCalibrationException(string message) : Exception(message);

public sealed class AccessCalibration
{
    public const string FileName = "access-calibration.json";
    public const string Schema = "skywright-access-calibration";
    public const int Version = 1;
    public static readonly IReadOnlySet<string> Statuses = new HashSet<string>(StringComparer.Ordinal) { "measured", "band", "open", "rule" };

    /// <summary>The SHA-256 of the file's bytes (lower case): part of the configuration identity.</summary>
    public string Sha256 { get; }
    /// <summary>"shipped" or "test".</summary>
    public string Purpose { get; }
    public IReadOnlyDictionary<string, AccessCalibrationEntry> Entries { get; }

    AccessCalibration(string sha, string purpose, IReadOnlyDictionary<string, AccessCalibrationEntry> entries) { Sha256 = sha; Purpose = purpose; Entries = entries; }

    public AccessCalibrationEntry Entry(string id) => Entries.TryGetValue(id, out var e) ? e
        : throw new ArgumentException($"the access calibration has no behaviour '{id}'");

    public AccessBand Band(string id) => Entry(id).Band;
    /// <summary>The end that favours access (null: open).</summary>
    public float? GenerousEnd(string id) => Band(id).Generous;
    /// <summary>The end that is certain (null: open).</summary>
    public float? StrictEnd(string id) => Band(id).Strict;
    /// <summary>Whether a behaviour is settled: measured, or a rule.</summary>
    public bool IsSettled(string id) => Entry(id).Status is "measured" or "rule";

    /// <summary>The jump-mod setups the file calibrates (from its "&lt;id&gt;@&lt;setup&gt;" entries).</summary>
    public IReadOnlyList<string> CalibratedSetups => Entries.Keys.Where(k => k.Contains('@')).Select(k => k[(k.IndexOf('@') + 1)..])
                                                            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    /// <summary>A per-setup behaviour's entry under <paramref name="setup"/>, or null when that setup is not calibrated for it.</summary>
    public AccessCalibrationEntry? ForSetup(string id, string setup) => Entries.GetValueOrDefault(AccessBehaviours.ForSetup(id, setup));

    /// <summary>Read the file at <paramref name="path"/>. A test file (purpose "test") is refused unless
    /// <paramref name="allowTest"/>; only tests pass it.</summary>
    public static AccessCalibration ReadFile(string path, bool allowTest = false)
    {
        byte[] bytes;
        try { bytes = File.ReadAllBytes(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { throw Refuse(path, "it could not be opened (" + e.Message.TrimEnd('.') + ")"); }
        return Parse(bytes, path, allowTest);
    }

    public static AccessCalibration Parse(byte[] bytes, string source, bool allowTest = false)
    {
        string sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        JsonDocument doc;
        try { doc = JsonDocument.Parse(bytes.AsMemory(HasBom(bytes) ? 3 : 0), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Disallow }); }
        catch (JsonException e) { throw Refuse(source, $"it is not valid JSON ({e.Message.TrimEnd('.')})"); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw Refuse(source, "it does not hold one JSON object");
            if (Str(root, "schema", source) != Schema) throw Refuse(source, $"its schema is not {Schema}");
            if (!root.TryGetProperty("version", out var ver) || ver.ValueKind != JsonValueKind.Number || !ver.TryGetInt32(out int v) || v != Version)
                throw Refuse(source, $"it is not version {Version} of the format");
            string purpose = Str(root, "purpose", source);
            if (purpose is not ("shipped" or "test")) throw Refuse(source, "its purpose is neither shipped nor test");
            if (purpose == "test" && !allowTest)
                throw new AccessCalibrationException($"The access calibration file {Path.GetFileName(source)} is a test file, which a scan never uses; restore {FileName} from a fresh build of SkyWright.");
            if (!root.TryGetProperty("behaviours", out var list) || list.ValueKind != JsonValueKind.Array) throw Refuse(source, "it has no list of behaviours");
            var entries = new Dictionary<string, AccessCalibrationEntry>(StringComparer.Ordinal);
            foreach (var el in list.EnumerateArray())
            {
                var e = Entry(el, source);
                int at = e.Id.IndexOf('@');
                bool known = at < 0 ? AccessBehaviours.All.Contains(e.Id)
                    : AccessBehaviours.PerSetup.Contains(e.Id[..at]) && at < e.Id.Length - 1 && e.Id[(at + 1)..] != MovementSetup.OrdinaryName;
                if (!known) throw Refuse(source, $"it names an unknown behaviour '{e.Id}'");
                if (!entries.TryAdd(e.Id, e)) throw Refuse(source, $"it names the behaviour '{e.Id}' twice");
            }
            var missing = AccessBehaviours.All.Where(id => !entries.ContainsKey(id)).ToList();
            if (missing.Count > 0) throw Refuse(source, $"it has no entry for {string.Join(", ", missing)}");
            return new AccessCalibration(sha, purpose, entries);
        }
    }

    static bool HasBom(byte[] b) => b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;

    static AccessCalibrationException Refuse(string source, string what) =>
        new($"The access calibration file {Path.GetFileName(source)} could not be read because {what}; restore {FileName} from a fresh build of SkyWright.");

    static string Str(JsonElement o, string name, string source, bool optional = false)
    {
        if (o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())) return v.GetString()!;
        if (optional && (!o.TryGetProperty(name, out v) || v.ValueKind == JsonValueKind.Null)) return "";
        throw Refuse(source, $"a field '{name}' is missing or empty");
    }

    static (float? Value, bool Inclusive) End(JsonElement o, string name, string id, string source)
    {
        if (!o.TryGetProperty(name, out var v)) throw Refuse(source, $"the behaviour '{id}' does not state its {name} end (null when open)");
        if (v.ValueKind == JsonValueKind.Null) return (null, false);
        if (v.ValueKind != JsonValueKind.Number || !float.IsFinite(v.GetSingle())) throw Refuse(source, $"the {name} end of '{id}' is not a number");
        if (!o.TryGetProperty(name + "Inclusive", out var inc) || inc.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw Refuse(source, $"the {name} end of '{id}' does not say whether it is inclusive");
        return (v.GetSingle(), inc.GetBoolean());
    }

    static AccessCalibrationEntry Entry(JsonElement el, string source)
    {
        if (el.ValueKind != JsonValueKind.Object) throw Refuse(source, "a behaviour is not a JSON object");
        string id = Str(el, "id", source);
        string status = Str(el, "status", source);
        if (!Statuses.Contains(status)) throw Refuse(source, $"the behaviour '{id}' has the unknown status '{status}'");
        string unit = Str(el, "unit", source, optional: true);
        var (g, gi) = End(el, "generous", id, source);
        var (s, si) = End(el, "strict", id, source);
        bool numeric = unit.Length > 0;
        if (!numeric && (g is not null || s is not null)) throw Refuse(source, $"the behaviour '{id}' states a band without a unit");
        if (status == "open" && (g is not null || s is not null)) throw Refuse(source, $"the open behaviour '{id}' states a band end");
        if (status == "measured" && numeric && (g is null || s is null)) throw Refuse(source, $"the measured behaviour '{id}' has an open end");
        if (status == "band" && (!numeric || g is null && s is null)) throw Refuse(source, $"the band '{id}' states neither end");
        if (status == "rule" && numeric) throw Refuse(source, $"the rule '{id}' states a unit");
        var counts = new List<AccessCount>();
        if (!el.TryGetProperty("counts", out var cs) || cs.ValueKind != JsonValueKind.Array) throw Refuse(source, $"the behaviour '{id}' has no list of counts");
        foreach (var c in cs.EnumerateArray())
        {
            if (c.ValueKind != JsonValueKind.Object) throw Refuse(source, $"a count of '{id}' is not a JSON object");
            string cls = Str(c, "class", source);
            if (!c.TryGetProperty("numerator", out var n) || n.ValueKind != JsonValueKind.Number || !n.TryGetInt32(out int ni)
                || !c.TryGetProperty("denominator", out var d) || d.ValueKind != JsonValueKind.Number || !d.TryGetInt32(out int di)
                || di <= 0 || ni < 0 || ni > di)
                throw Refuse(source, $"the count '{cls}' of '{id}' is not a whole number of trials out of a positive whole number");
            if (!c.TryGetProperty("scored", out var sc) || sc.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw Refuse(source, $"the count '{cls}' of '{id}' does not say whether it was scored");
            counts.Add(new AccessCount(cls, ni, di, sc.GetBoolean()));
        }
        var evidence = new List<string>();
        if (!el.TryGetProperty("evidence", out var ev) || ev.ValueKind != JsonValueKind.Array) throw Refuse(source, $"the behaviour '{id}' has no list of evidence");
        foreach (var p in ev.EnumerateArray())
        {
            if (p.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(p.GetString())) throw Refuse(source, $"an evidence path of '{id}' is empty");
            evidence.Add(p.GetString()!);
        }
        if (status != "open" && evidence.Count == 0) throw Refuse(source, $"the behaviour '{id}' states a value without evidence");
        if (counts.Count > 0 && evidence.Count == 0) throw Refuse(source, $"the behaviour '{id}' states counts without evidence");
        string date = Str(el, "date", source);
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw Refuse(source, $"the date of '{id}' is not written as yyyy-mm-dd");
        return new AccessCalibrationEntry(id, Str(el, "row", source), Str(el, "quantity", source), numeric ? unit : null, status,
                                          new AccessBand(g, gi, s, si), Str(el, "known", source), counts, evidence, date,
                                          Str(el, "owner", source), Str(el, "test", source), Str(el, "withholds", source));
    }
}
