using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Mutagen.Bethesda.Plugins;
using SkyWright.Core;

namespace SkyWright.Engine;

// ACCESS CONTRACTS: the words the player and NPC access checks, their blame search, their findings and the join at bundle
// time share (plan C:/hc-runs/2026-12-21-interaction-access/plan/PLAN.md, version 0.6; its section 9 overrides the rest).
// Nothing here measures anything. The row identity (AccessIdentity), the configuration identity's key and refusal, the
// repair and "needed" proof checks over a saved measurement table, the conditions an outcome holds under, and the keys of
// a lost connection are written here once; every reader uses them verbatim.
//
// STATUS: contracts only (stage S0, corrected after Codex's S0 review). The checks themselves are stubs (AccessEntryPoints.cs).

/// <summary>Which access check a use belongs to. Saved as the conflict kind <see cref="AccessKinds"/> names.</summary>
public enum AccessCheckKind { NpcAccess, PlayerAccess }

/// <summary>The actor class a use is for. A check owns one class: the NPC check NPCs, the player check the player.</summary>
public enum ActorClass { Npc, Player }

public static class AccessKinds
{
    public const string Npc = "NPC-ACCESS";
    public const string Player = "PLAYER-ACCESS";
    public static string Of(AccessCheckKind k) => k == AccessCheckKind.NpcAccess ? Npc : Player;
    public static ActorClass ClassOf(AccessCheckKind k) => k == AccessCheckKind.NpcAccess ? ActorClass.Npc : ActorClass.Player;
    /// <summary>The registry id of each check, spelled here only.</summary>
    public const string NpcCheckId = "functional.npc-interaction-access", PlayerCheckId = "functional.player-interaction-access";
    public static string CheckId(AccessCheckKind k) => k == AccessCheckKind.NpcAccess ? NpcCheckId : PlayerCheckId;

    public static AccessCheckKind? Parse(string s) => s switch { Npc => AccessCheckKind.NpcAccess, Player => AccessCheckKind.PlayerAccess, _ => null };
}

/// <summary>The one escaping of the access contracts' canonical texts: each field written as <c>tag:length:value;</c>, so no
/// value, whatever characters it holds, can be read as two fields or run into the next (the configuration identity, the
/// selection record and the previous-state keys all use it).</summary>
public static class AccessCanonical
{
    public static void Append(StringBuilder sb, string tag, string value) =>
        sb.Append(tag).Append(':').Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value).Append(';');

    public static string Of(string tag, IEnumerable<string> values)
    {
        var sb = new StringBuilder();
        foreach (var v in values) Append(sb, tag, v);
        return sb.ToString();
    }

    /// <summary>The values of a text <see cref="Append"/> wrote with one tag, or null when it is not exactly such a text.</summary>
    public static IReadOnlyList<string>? Read(string text, string tag)
    {
        var list = new List<string>();
        int i = 0;
        while (i < text.Length)
        {
            if (!text.AsSpan(i).StartsWith(tag + ":", StringComparison.Ordinal)) return null;
            i += tag.Length + 1;
            int colon = text.IndexOf(':', i);
            if (colon < 0 || !int.TryParse(text.AsSpan(i, colon - i), NumberStyles.None, CultureInfo.InvariantCulture, out int n)) return null;
            if (colon + 1 + n >= text.Length || text[colon + 1 + n] != ';') return null;
            list.Add(text.Substring(colon + 1, n));
            i = colon + 2 + n;
        }
        return Of(tag, list) == text ? list : null;
    }
}

/// <summary>The one form of a model path in the access contracts: back slashes, lower case, no leading separator and no
/// leading "meshes" folder, so "Meshes/Chair.nif", "\meshes\chair.nif" and "chair.nif" are one path (shape dependencies and
/// mesh-file units both use it).</summary>
public static class AccessModelPath
{
    public static string Of(string path)
    {
        var p = path.Trim().Replace('/', '\\').TrimStart('\\').ToLowerInvariant();
        return p.StartsWith("meshes\\", StringComparison.Ordinal) ? p["meshes\\".Length..].TrimStart('\\') : p;
    }
}

/// <summary>The fixed tokens for "actor or class" when no single actor is named. A named actor is its placed reference's
/// FormKey.</summary>
public static class AccessActors
{
    /// <summary>The player (the player check's only actor).</summary>
    public const string Player = "player";
    /// <summary>The class "NPCs who are in or enter this room": a use no package or alias names (plan 2.5 step 2).</summary>
    public const string NpcsInRoom = "npcs-in-room";
    public static bool IsToken(string s) => s is Player or NpcsInRoom;
}

/// <summary>One actor class (or named actor) doing one action on one placed reference (plan 2.1, 9.5).
/// <paramref name="Action"/> is the verb in lower case ("sit", "open", "take", "activate", "use"). <paramref name="Target"/>
/// is the placed reference's FormKey. <paramref name="ActorOrClass"/> is an <see cref="AccessActors"/> token or a placed
/// actor's FormKey. <paramref name="OriginOrPackage"/> is the package (or quest alias) FormKey that names the task, or null
/// when the use comes from no package; it separates two tasks of one actor on one chair.</summary>
public sealed record AccessUse(AccessCheckKind Kind, string Action, string Target, string ActorOrClass, string? OriginOrPackage = null)
{
    public ActorClass Class => AccessKinds.ClassOf(Kind);
}

/// <summary>How a sentence names a use: what is done, to what and by whom, and through which package where one NPC has two on one target. Only for reading: a use is told apart by
/// <see cref="AccessIdentity.Use"/>, never by these words.</summary>
public sealed class AccessUseWords(IEnumerable<AccessUse> uses)
{
    readonly HashSet<string> _twice = uses.GroupBy(Bare, StringComparer.Ordinal).Where(g => g.Select(AccessIdentity.Use).Distinct(StringComparer.Ordinal).Skip(1).Any()).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);

    static string Bare(AccessUse u) => AccessIdentity.Use(u with { OriginOrPackage = null });

    public string Of(AccessUse u, string? targetName = null, string? originName = null)
    {
        static string Named(string id, string? name) => name is null ? id : $"{name} ({id})";
        string who = u.ActorOrClass switch { AccessActors.NpcsInRoom => "the room's NPCs", AccessActors.Player => "the player", var actor => actor };
        string by = !_twice.Contains(Bare(u)) ? "" : u.OriginOrPackage is { } p ? $" (package {Named(p, originName)})" : " (through no package)";
        return $"{u.Action} {Named(u.Target, targetName)} by {who}{by}";
    }

    /// <summary>One, two or three by name; of more, the first two and how many others.</summary>
    public static string Listed(IReadOnlyList<string> all) => all.Count switch
    {
        <= 2 => string.Join(" and ", all),
        3 => $"{all[0]}, {all[1]} and {all[2]}",
        _ => $"{all[0]}, {all[1]} and {all.Count - 2} more",
    };
}

/// <summary>The row identity of the access checks (plan 2.10 and 9.5): written by the probe, read verbatim by every reader
/// (the --base predicates, the diff, the sweep's copy, both readers, stored decisions, the tests). Directional and never
/// sorted: <c>kind|action|target|actor or class|origin or package|cause</c>. The origin slot is always present, "-" when the
/// use has no package. A lost use with no isolated cause has cause <see cref="UnknownCause"/>, a word no real cause can be:
/// every FormKey slot must parse as a FormKey and is written in the one form the saved files of the existing checks use,
/// <see cref="FormIdToken.Of"/>. The movement setup is not in the key: setup-specific outcomes are a stable member of the row
/// (<see cref="AccessUseResult.BySetup"/>), and the active setup is part of the run's configuration identity.</summary>
public static class AccessIdentity
{
    public const string UnknownCause = "unknown";
    public const string NoOrigin = "-";
    /// <summary>The cause slot of a mesh-file unit (plan 10R.6): this prefix and the path (<see cref="RepairUnit.Cause"/>).</summary>
    public const string MeshCausePrefix = "mesh:";

    /// <summary>The use's own key: every slot of the row identity except the cause.</summary>
    public static string Use(AccessUse use) => KindFits(use) is { } bad ? throw new ArgumentException(bad) : string.Join("|",
        AccessKinds.Of(use.Kind), Action(use.Action), Key(use.Target, "target"),
        AccessActors.IsToken(use.ActorOrClass) ? use.ActorOrClass : Key(use.ActorOrClass, "actor or class"),
        use.OriginOrPackage is null ? NoOrigin : Key(use.OriginOrPackage, "origin or package"));

    /// <summary>Why a use's actor slot does not fit its kind, or null: a player use names the player and nothing else; an NPC use
    /// never names the player.</summary>
    static string? KindFits(AccessUse use) =>
        use.Kind == AccessCheckKind.PlayerAccess && use.ActorOrClass != AccessActors.Player ? $"a player use names '{use.ActorOrClass}' and not the player"
        : use.Kind == AccessCheckKind.NpcAccess && use.ActorOrClass == AccessActors.Player ? "an NPC use names the player"
        : null;

    /// <summary>The row identity of (use, cause). <paramref name="cause"/> is the repair unit's FormKey, or null when no cause
    /// is isolated (written <see cref="UnknownCause"/>). The word "unknown" itself is refused as a cause.</summary>
    public static string Row(AccessUse use, string? cause) => Use(use) + "|" + (cause is null ? UnknownCause : Cause(cause));

    /// <summary>The object of a use's identity, or null where the text is none.</summary>
    public static string? TargetOf(string use) => use.Split('|') is { Length: 5 } parts ? parts[2] : null;

    /// <summary>The use key a row identity (<see cref="Row"/>) begins with, everything before its last slot, the cause; null when the text is no whole row identity (by <see cref="Same"/>, which also compares two of them: a plugin spelled as another load order spelled it is no fault).</summary>
    public static string? UseOf(string row) => row.Count(c => c == '|') == 5 && SameIdentity.Whole.IsMatch(row) ? row[..row.LastIndexOf('|')] : null;

    static string Cause(string cause)
    {
        if (!cause.StartsWith(MeshCausePrefix, StringComparison.Ordinal)) return Key(cause, "cause");
        string path = RepairUnit.MeshPath(cause[MeshCausePrefix.Length..]);
        if (path.Length == 0 || path.Contains('|')) throw new ArgumentException($"the mesh cause '{cause}' of an access row identity names no path");
        return MeshCausePrefix + path;
    }

    /// <summary>Whether two row identities, or two use keys, name the same one: the only owner of that question (plan 13.117 (8)).
    /// The text is stored and read exactly as written; compared, a plugin's file name counts in any case, as the game loads
    /// it, and every other slot has one spelling. A text that is no whole identity equals only itself.</summary>
    public static readonly IEqualityComparer<string> Same = new SameIdentity();

    /// <summary>Whether two causes, or the keys of two records, name the same one: <see cref="Same"/>'s rule for one slot alone, which <see cref="Same"/> itself compares exactly because it is no whole identity.</summary>
    public static readonly IEqualityComparer<string> SameSlot = new SameOneSlot();

    /// <summary>The first of <paramref name="items"/> for each placed object their uses are with: the one count behind every sentence that says how many objects there are. An object is its key (<see cref="SameSlot"/>), however many interactions it has and whatever it is called.</summary>
    public static IReadOnlyList<T> PerObject<T>(IEnumerable<T> items, Func<T, AccessUse> use) => items.DistinctBy(x => use(x).Target.Trim(), SameSlot).ToList();

    /// <summary>Whether a text is one record's key in the form it is saved in: a slot that names a record, and no token.</summary>
    public static bool IsKey(string? text)
    {
        try { return text is not null && Key(text, "record") == text; }
        catch (ArgumentException) { return false; }
    }

    sealed class SameOneSlot : IEqualityComparer<string>
    {
        const string Before = "NPC-ACCESS|sit|000000:Skyrim.esm|npcs-in-room|-|";
        public bool Equals(string? a, string? b) => a is null || b is null ? a == b : Same.Equals(Before + a, Before + b);
        public int GetHashCode(string s) => StringComparer.OrdinalIgnoreCase.GetHashCode(s);
    }

    sealed class SameIdentity : IEqualityComparer<string>
    {
        internal static readonly System.Text.RegularExpressions.Regex Whole = new(
            @"^(NPC-ACCESS|PLAYER-ACCESS)\|[a-z]+\|[0-9A-F]{6}:[^|:]+\|(player|npcs-in-room|[0-9A-F]{6}:[^|:]+)\|(-|[0-9A-F]{6}:[^|:]+)(\|(unknown|mesh:[^|]+|[0-9A-F]{6}:[^|:]+))?$",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        public bool Equals(string? a, string? b) =>
            string.Equals(a, b, StringComparison.Ordinal)
            || a is not null && b is not null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase) && Whole.IsMatch(a) && Whole.IsMatch(b);
        public int GetHashCode(string s) => StringComparer.OrdinalIgnoreCase.GetHashCode(s);
    }

    /// <summary>The class a use key belongs to, or null when the key is not a whole access use key in its canonical form
    /// (<see cref="ParseUse"/>): a truncated or hand-made key names no class.</summary>
    public static ActorClass? ClassOfUseKey(string useKey) => ParseUse(useKey) is { } u ? u.Class : null;

    /// <summary>The use a use key names, or null when it is not exactly what <see cref="Use"/> writes: five slots, each valid,
    /// in the canonical form (so "NPC-ACCESS|" or a key with a lower-case FormKey is refused).</summary>
    public static AccessUse? ParseUse(string? useKey)
    {
        if (string.IsNullOrEmpty(useKey)) return null;
        var s = useKey.Split('|');
        if (s.Length != 5 || AccessKinds.Parse(s[0]) is not { } kind) return null;
        try
        {
            var use = new AccessUse(kind, s[1], s[2], s[3], s[4] == NoOrigin ? null : s[4]);
            return Use(use) == useKey ? use : null;
        }
        catch (ArgumentException) { return null; }
    }

    /// <summary>One FormKey slot in its canonical text: parsed by Mutagen and written by <see cref="FormIdToken.Of"/>, the
    /// owner of form-key text in the saved files.</summary>
    public static string Key(string value, string what)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException($"an access row identity needs a {what}");
        if (string.Equals(value.Trim(), UnknownCause, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"'{UnknownCause}' is reserved for a cause that is not isolated and cannot be a {what}");
        if (!FormKey.TryFactory(value.Trim(), out var k) || k.IsNull)
            throw new ArgumentException($"the {what} '{value}' of an access row identity is not a FormKey");
        return FormIdToken.Of(k);
    }

    static string Action(string value)
    {
        if (string.IsNullOrEmpty(value) || !value.All(c => c is >= 'a' and <= 'z'))
            throw new ArgumentException($"the action '{value}' of an access row identity is not one lower-case word");
        return value;
    }
}

/// <summary>Every step a use can be established for, in the order of each class (<see cref="AccessSteps.Of"/>).</summary>
public enum AccessStep
{
    /// <summary>A start exists and is proved (NPC: the actor's own place or the room's arrivals; player: a proven root).</summary>
    Start,
    /// <summary>NPC: the way from a start to the walking ground at the use point, which is there with room for the body on it. A use that
    /// stops here is cut somewhere on the way, not at the use point.</summary>
    OnTheWay,
    /// <summary>NPC: walking ground reached within the entry band of an allowed entry on the same storey.</summary>
    WalkingGroundAtUsePoint,
    /// <summary>NPC: body room at the entry point.</summary>
    BodyRoomAtEntry,
    /// <summary>NPC: the body's sweep from the entry point to the seat marker (furniture only).</summary>
    SweepIntoSeat,
    /// <summary>Player: a place to stand from which the target could be used.</summary>
    StanceReached,
    /// <summary>Player: a clear line from the eye to the target's pick shape within the pick length.</summary>
    AimLine,
    /// <summary>The use completes (seated, the far side held, the item taken). Claimed only where it was seen in game.</summary>
    Completion,
}

public static class AccessSteps
{
    static readonly AccessStep[] NpcSteps = [AccessStep.Start, AccessStep.OnTheWay, AccessStep.WalkingGroundAtUsePoint, AccessStep.BodyRoomAtEntry, AccessStep.SweepIntoSeat, AccessStep.Completion];
    static readonly AccessStep[] PlayerSteps = [AccessStep.Start, AccessStep.StanceReached, AccessStep.AimLine, AccessStep.Completion];

    /// <summary>The ordered steps of a use by this class (plan 2.5 step 4, 2.6 step 7). A use whose target has no seat
    /// skips <see cref="AccessStep.SweepIntoSeat"/>.</summary>
    public static IReadOnlyList<AccessStep> Of(ActorClass c) => c == ActorClass.Npc ? NpcSteps : PlayerSteps;

    /// <summary>Whether <paramref name="step"/> belongs to the class.</summary>
    public static bool Belongs(ActorClass c, AccessStep step) => Array.IndexOf(c == ActorClass.Npc ? NpcSteps : PlayerSteps, step) >= 0;

    /// <summary>The step's place in the class's order (0 for Start).</summary>
    public static int Index(ActorClass c, AccessStep step)
    {
        int i = Array.IndexOf(c == ActorClass.Npc ? NpcSteps : PlayerSteps, step);
        return i >= 0 ? i : throw new ArgumentException($"the step {step} does not belong to the {c} class");
    }

    /// <summary>Whether a measurement that established <paramref name="reached"/> got as far as <paramref name="claimed"/>.</summary>
    public static bool AtOrBeyond(ActorClass c, AccessStep reached, AccessStep claimed) => Index(c, reached) >= Index(c, claimed);

    /// <summary>The last step established by a measurement that failed at <paramref name="failed"/>, or null when it failed at the start.
    /// An NPC that fails for want of walking ground at the use point never got there either: nothing after its start is established.</summary>
    public static AccessStep? LastBefore(ActorClass c, AccessStep failed)
    {
        int i = Index(c, failed);
        return i == 0 ? null : c == ActorClass.Npc && failed == AccessStep.WalkingGroundAtUsePoint ? AccessStep.Start : Of(c)[i - 1];
    }

    /// <summary>Whether a use that now fails at <paramref name="now"/> passes the step it was lost at.</summary>
    public static bool Past(ActorClass c, AccessStep lostAt, AccessStep now) => LastBefore(c, now) is { } s && AtOrBeyond(c, s, lostAt);
}

/// <summary>The two bounding measurements of one order (plan 2.4): generous resolves every unknown in favour of access,
/// strict against it. Accessible needs strict; out of reach needs generous.</summary>
public enum AccessPass { Generous, Strict }

/// <summary>What one use is, in one order and setup (plan 2.7).</summary>
public enum AccessOutcomeKind
{
    Accessible,
    Lost,
    /// <summary>Plan 10R.5 (d): already out of reach in the previous state of the use, and within reach with the mod and its
    /// masters alone: "already out of reach without &lt;the other mod&gt;", <see cref="AccessOutcome.Mod"/> against
    /// <see cref="AccessOutcome.OtherMod"/>. Shown, not counted as a warning for the pair.</summary>
    AlreadyOutOfReachWithoutOtherMod,
    /// <summary>The combined order disables or re-parents the target: "state changed by &lt;mod&gt;". Not a loss.</summary>
    StateChanged,
    /// <summary>Plan 10R.5 (c), the former "blocked inside one mod": within reach (strict) with the mod's masters alone, out of
    /// reach (generous) with the mod and its masters alone, and every repair is the mod's own. Said for any use, vanilla
    /// targets included. Shown, not counted as a warning.</summary>
    OutOfReachWithItsMastersAlone,
    /// <summary>Plan 10R.5 (b): a loss whose smallest repair spans two evaluated mods, out of reach in each mod's own arm (i):
    /// "each of &lt;A&gt; and &lt;B&gt; closes it alone" (<see cref="AccessOutcome.Mod"/> and <see cref="AccessOutcome.OtherMod"/>);
    /// each mod then goes through (c).</summary>
    ClosedByEachAlone,
    NotAssessed,
    /// <summary>Out of reach (generous) in the combined setup and already out of reach (generous) in the earlier setup it was
    /// compared with (brief S2 turn 12 item 2): "already out of reach before these mods". Never a loss; shown, not counted.</summary>
    AlreadyOutOfReachBefore,
    /// <summary>One option (an entry, a start) is lost and another still works: a note on the use, not a warning.</summary>
    PreservedWithLostOption,
    /// <summary>The way of an NPC is not shown to be clear now, and no loss to these mods is shown either. It is a word on the comparison alone: how the way stands now is <see cref="AccessUseResult.Now"/>. Never a loss.</summary>
    NoLoss,
    /// <summary>The records send only animals, monsters or machines to the target (<see cref="AccessUsersKind.CreaturesOnly"/>), so it is no NPC's use and nothing of it was measured: listed apart with who they are, and in no
    /// count of what works, is lost or is not settled.</summary>
    OnlyCreatures,
}

/// <summary>What a conditional result depends on (plan 9.3, 9.5).</summary>
public enum AccessConditionKind
{
    /// <summary>The result holds with the named movement setup (a jump mod). Subject: the setup's name.</summary>
    MovementSetup,
    /// <summary>The result holds for a player who gets to the named place (a window edge, an assumed root). Subject: the
    /// root's FormKey (the load door whose outside approach is assumed).</summary>
    AssumedRoot,
}

/// <summary>How the player's established way to a use moves where it is hardest (plan 2.6 step 2, 9.2): walking (steps
/// within the step band on continuous support), or a jump within a movement setup's limits. Stated on a player outcome that
/// establishes stance or beyond; null where no way was established. A gap that a walk was not measured to cross is never
/// counted as walked.</summary>
public enum AccessMove { Walk, Jump }

/// <summary>Whether the condition was settled for this run: the active setup is the named one, the setup is another one, or
/// nothing tells (the active setup was not identified; a root is assumed, never asserted).</summary>
public enum AccessConditionState { Active, NotActive, NotIdentified, Assumed }

/// <summary>One condition an outcome holds under, by stable identifiers: the kind, the subject's id (a setup's name, a root's
/// FormKey) and the state. <paramref name="Label"/> is the subject's name as a modder reads it (not part of the identity).</summary>
public sealed record AccessCondition(AccessConditionKind Kind, string Subject, AccessConditionState State, string? Label = null)
{
    /// <summary>The condition's stable identity without its state: what a stored decision follows from run to run.</summary>
    public string SubjectKey => Kind + ":" + Subject;
}

/// <summary>An outcome with the step it was established for (plan 2.5 step 5-6, 2.6 step 7-8). For a loss, the first step
/// that held in the baseline and fails now; for accessible, the last step measured inside its witnessed domain; for not
/// assessed, the step where the verdict stops. <paramref name="Mod"/> names the mod for <c>StateChanged</c>,
/// <c>AlreadyOutOfReachWithoutOtherMod</c>, <c>OutOfReachWithItsMastersAlone</c> and <c>ClosedByEachAlone</c>.</summary>
public sealed record AccessOutcome([property: JsonRequired] AccessOutcomeKind Kind, [property: JsonRequired] AccessStep Step, NotAssessedReason? Reason = null, string? Mod = null,
                                   string? Note = null)
{
    /// <summary>Every condition the outcome holds under, each by its stable subject (an assumed outside start and a
    /// conditional jump setup can hold at once). Empty for an unconditional outcome.</summary>
    public IReadOnlyList<AccessCondition> Conditions { get; init; } = [];

    /// <summary>Reasons that would also withhold the verdict, in <see cref="NotAssessedOrder"/>'s order (plan 5 case 2: the
    /// cupboard chair is not assessed for the gap and, beyond it, for the last stretch into the seat).</summary>
    public IReadOnlyList<AccessWithheld> AlsoWithheldBy { get; init; } = [];

    /// <summary>For a player outcome that established a stance: how its way there moves (<see cref="AccessMove"/>).</summary>
    public AccessMove? Move { get; init; }

    /// <summary>The second mod of <c>AlreadyOutOfReachWithoutOtherMod</c> (the other mod) and of <c>ClosedByEachAlone</c>
    /// (B of "each of A and B").</summary>
    public string? OtherMod { get; init; }

    /// <summary>For <c>StateChanged</c>: whether the object is deleted or switched off when its room loads. Null: a result that does not say.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public AccessAtLoad? LeftAs { get; init; }

    /// <summary>The sentence of the outcomes of plan 10R.5 (b) to (d) for the named target, or null for any other kind. These
    /// are settled results, said in one sentence each; for a loss, only what is not known of another mod's part in it.</summary>
    public string? Words(string target) => Kind switch
    {
        AccessOutcomeKind.OutOfReachWithItsMastersAlone => $"{target} is out of reach with {Mod} and its masters alone." + (Note is null ? "" : " " + Note),
        AccessOutcomeKind.AlreadyOutOfReachWithoutOtherMod => $"{target} is already out of reach without {OtherMod}: {Mod} against the rest of the load order.",
        AccessOutcomeKind.ClosedByEachAlone => $"Each of {Mod} and {OtherMod} closes {target} alone.",
        AccessOutcomeKind.AlreadyOutOfReachBefore => $"{target} was already out of reach before these mods.",
        AccessOutcomeKind.Lost => Note,
        _ => null,
    };

    /// <summary>The outcome's problem, or null: a not-assessed outcome carries a reason and nothing else does; no condition's
    /// subject appears twice.</summary>
    public string? Problem() =>
        Kind == AccessOutcomeKind.NotAssessed && Reason is null ? "a not-assessed outcome needs a reason from the fixed list"
        : Kind != AccessOutcomeKind.NotAssessed && Reason is not null ? $"a {Kind} outcome carries a not-assessed reason"
        : Kind is AccessOutcomeKind.StateChanged or AccessOutcomeKind.AlreadyOutOfReachWithoutOtherMod or AccessOutcomeKind.OutOfReachWithItsMastersAlone
                  or AccessOutcomeKind.ClosedByEachAlone
          && string.IsNullOrWhiteSpace(Mod) ? $"a {Kind} outcome needs the mod it names"
        : Kind is AccessOutcomeKind.AlreadyOutOfReachWithoutOtherMod or AccessOutcomeKind.ClosedByEachAlone
          && (string.IsNullOrWhiteSpace(OtherMod) || string.Equals(OtherMod.Trim(), Mod!.Trim(), StringComparison.OrdinalIgnoreCase))
            ? $"a {Kind} outcome needs a second mod other than {Mod}"
        : Kind is not (AccessOutcomeKind.AlreadyOutOfReachWithoutOtherMod or AccessOutcomeKind.ClosedByEachAlone) && OtherMod is not null
            ? $"a {Kind} outcome names no second mod"
        : LeftAs is { } left && (Kind != AccessOutcomeKind.StateChanged || left is not (AccessAtLoad.Off or AccessAtLoad.Deleted)) ? $"a {Kind} outcome says an object is left {left}"
        : Conditions.GroupBy(c => c.SubjectKey).FirstOrDefault(g => g.Count() > 1) is { } twice ? $"the condition {twice.Key} is stated twice"
        : Conditions.FirstOrDefault(c => string.IsNullOrWhiteSpace(c.Subject)) is not null ? "a condition names no subject"
        : Kind != AccessOutcomeKind.NotAssessed && AlsoWithheldBy.Count > 0
            ? $"an outcome of the kind {Kind} carries {AlsoWithheldBy.Count} outstanding reason(s); only a not-assessed outcome is withheld by reasons"
        : AlsoWithheldBy.Any(x => x is null || x.Reason is null || !Enum.IsDefined(x.Step)) ? "an outstanding reason names no step or no reason"
        : Reason is { } r && !NotAssessedReason.IsVisible(r.Code) || AlsoWithheldBy.Any(x => !NotAssessedReason.IsVisible(x.Reason.Code))
            ? "an outcome the app or a report shows cannot carry the stubs' internal not-implemented state"
        : null;
}

/// <summary>A decision a modder stored against one row, with the evaluation state it was taken under (plan 9.5, 2.9): the
/// row identity and the conditions of the outcome it was taken on.</summary>
public sealed record AccessStoredDecision(string RowIdentity, string Decision, IReadOnlyList<AccessCondition> State);

public static class AccessDecisions
{
    /// <summary>Whether a stored decision still holds for the row's current outcome: null when every condition it was taken
    /// under is unchanged, otherwise two parts reopening it: each change (a condition whose state changed, one that is new, one
    /// that no longer applies), then what the stored decision now depends on. A change in one condition reopens the decision
    /// even when another is the same.</summary>
    public static AccessSentence? ReopenBecause(AccessStoredDecision stored, AccessOutcome current)
    {
        var before = stored.State.GroupBy(c => c.SubjectKey).ToDictionary(g => g.Key, g => g.First());
        var now = current.Conditions.GroupBy(c => c.SubjectKey).ToDictionary(g => g.Key, g => g.First());
        var changes = new List<string>();
        foreach (var (k, c) in now.OrderBy(p => p.Key, StringComparer.Ordinal))
            if (!before.TryGetValue(k, out var b)) changes.Add($"{Name(c)} is a new condition ({Words(c.State)})");
            else if (b.State != c.State) changes.Add($"{Name(c)} was {Words(b.State)} and is now {Words(c.State)}");
        foreach (var (k, b) in before.OrderBy(p => p.Key, StringComparer.Ordinal))
            if (!now.ContainsKey(k)) changes.Add($"{Name(b)} no longer applies");
        return changes.Count == 0 ? null
            : new($"The conditions of this row changed since its decision was stored: {string.Join(", and ", changes)}.",
                  $"The stored decision may not fit {(changes.Count == 1 ? "that change" : "those changes")}, so it is shown as open again.");
        static string Name(AccessCondition c) => (c.Kind == AccessConditionKind.MovementSetup ? "the movement setup " : "the assumed start ") + (c.Label ?? c.Subject);
    }

    /// <summary>A condition's state in the modder's words.</summary>
    public static string Words(AccessConditionState s) => s switch
    {
        AccessConditionState.Active => "in use",
        AccessConditionState.NotActive => "not in use",
        AccessConditionState.NotIdentified => "not identified in the load order",
        AccessConditionState.Assumed => "assumed",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "a condition state that does not exist"),
    };
}

/// <summary>A record a modder can change (plan 2.1), or a mesh file a mod replaces (plan 10R.6).</summary>
public enum RepairUnitKind { NavmeshRecord, PlacedReference, BaseRecord, MeshFile }

/// <summary>The undo the blame search performs on a unit (plan 2.8): a real change a modder could make.</summary>
public enum UndoKind
{
    /// <summary>A navmesh record back to its baseline version, links re-matched.</summary>
    NavmeshBackToBaseline,
    /// <summary>A navmesh record new in the combined order, removed.</summary>
    NavmeshRemoved,
    /// <summary>An added reference, removed.</summary>
    ReferenceRemoved,
    /// <summary>A moved reference, put back.</summary>
    ReferencePutBack,
    /// <summary>A removed or disabled reference, restored.</summary>
    ReferenceRestored,
    /// <summary>A reference's enable parent, restored.</summary>
    EnableParentRestored,
    /// <summary>A base record (furniture entry sides, a static's model, a door's base) back to the baseline's winner.</summary>
    BaseRecordBackToBaseline,
    /// <summary>A mesh file a mod replaces, read instead from the previous arm's folders (plan 10R.6: "use the previous arm's
    /// file").</summary>
    MeshFileFromPreviousArm,
}

/// <summary>One repair unit and its undo. <paramref name="FormKey"/> is the record's FormKey, or for a
/// <see cref="RepairUnitKind.MeshFile"/> the file's path under Data; <paramref name="Plugin"/> the plugin whose change it is, or
/// for a mesh file the mod whose folder replaces it (a mesh mod need have no plugin).</summary>
/// <summary>What a mod changed of a door that starts open now or did before: whether it starts open, alone or with a move of it. The position in the record is changed by a move only.</summary>
public enum AccessDoorChange { StartsOpen, StartsClosed, MovedAndStartsOpen, MovedAndStartsClosed }

public sealed record RepairUnit(RepairUnitKind Kind, string FormKey, string Plugin, UndoKind Undo, string? Label = null)
{
    /// <summary>Of a door put back whose change is, or includes, whether it starts open. It words the change and is no part of what identifies it: the undo is the same, the reference as it was.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AccessDoorChange? Door { get; init; }

    /// <summary>Plan 10R.6: "&lt;mod&gt;'s replacement of &lt;file&gt;", undone by reading the file from the previous arm's folders.</summary>
    public static RepairUnit MeshFile(string mod, string file) =>
        new(RepairUnitKind.MeshFile, MeshPath(file), mod, UndoKind.MeshFileFromPreviousArm, $"{mod}'s replacement of {MeshPath(file)}");

    /// <summary>A mesh path in its one form: backslashes, lower case, no leading separator.</summary>
    public static string MeshPath(string file) => AccessModelPath.Of(file);

    /// <summary>The cause slot of the unit's row identity (<see cref="AccessIdentity.Row"/>): the record's FormKey, or
    /// <see cref="AccessIdentity.MeshCausePrefix"/> and the path for a mesh file.</summary>
    public string Cause => Kind == RepairUnitKind.MeshFile ? AccessIdentity.MeshCausePrefix + MeshPath(FormKey) : FormKey;

    public static bool UndoFits(RepairUnitKind kind, UndoKind undo) => Enum.IsDefined(kind) && Enum.IsDefined(undo) && kind switch
    {
        RepairUnitKind.NavmeshRecord => undo is UndoKind.NavmeshBackToBaseline or UndoKind.NavmeshRemoved,
        RepairUnitKind.PlacedReference => undo is UndoKind.ReferenceRemoved or UndoKind.ReferencePutBack or UndoKind.ReferenceRestored or UndoKind.EnableParentRestored,
        RepairUnitKind.BaseRecord => undo is UndoKind.BaseRecordBackToBaseline,
        RepairUnitKind.MeshFile => undo is UndoKind.MeshFileFromPreviousArm,
        _ => false,
    };

    /// <summary>What was undone, as a saved measurement and a proof must both name it: the kind, the unit in its canonical
    /// form, the plugin whose change it is and the undo performed. The label is not part of it.</summary>
    public string Identity => string.Join("|", Kind, Kind == RepairUnitKind.MeshFile ? MeshPath(FormKey) : FormKey.Trim().ToUpperInvariant(),
                                          Plugin.Trim().ToLowerInvariant(), Undo);

    /// <summary>The unit's own problem, or null.</summary>
    public string? Problem() =>
        !Enum.IsDefined(Kind) ? $"The unit {FormKey} has a kind ({(int)Kind}) that does not exist."
        : !Enum.IsDefined(Undo) ? $"The unit {FormKey} names an undo ({(int)Undo}) that does not exist."
        : string.IsNullOrWhiteSpace(FormKey) || string.IsNullOrWhiteSpace(Plugin) ? "A unit names no record or no plugin."
        : !UndoFits(Kind, Undo) ? $"The unit {FormKey} is a {Kind}, which cannot be undone by {Undo}."
        : Door is { } door && (!Enum.IsDefined(door) || Undo != UndoKind.ReferencePutBack) ? $"The unit {FormKey} says of a door what no scan writes."
        : Kind == RepairUnitKind.MeshFile && (FormKey.Contains('|') || MeshPath(FormKey).Length == 0) ? $"The mesh file '{FormKey}' is not a path under Data."
        : null;
}

/// <summary>The arms an evaluation builds, by id (plan 10R.1). An in-place entry (every scan the app starts) compares
/// <see cref="WithoutSelection"/> with <see cref="Combined"/>; a lab entry compares <see cref="Dependencies"/> with
/// <see cref="Combined"/>, with a selected mod's own arm <see cref="Subject"/> or <c>unit:i</c>.</summary>
public static class AccessArms
{
    public const string WithoutSelection = "without-selection";
    public const string Combined = "combined";
    public const string Dependencies = "dependencies";
    public const string Subject = "subject";
    public const string UnitPrefix = "unit:";

    /// <summary>Whether <paramref name="arm"/> is one of the ids above (<c>unit:i</c> with i a whole number written plainly).</summary>
    public static bool IsArm(string? arm) =>
        arm is WithoutSelection or Combined or Dependencies or Subject
        || arm is not null && arm.StartsWith(UnitPrefix, StringComparison.Ordinal)
           && int.TryParse(arm.AsSpan(UnitPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int i)
           && arm == UnitPrefix + i.ToString(CultureInfo.InvariantCulture);
}

/// <summary>How an evaluation was entered (plan 10R.1): a scan the app starts (and the pairs F, C, L), or a lab entry.</summary>
public enum AccessEntryKind { InPlace, Lab }

/// <summary>One selected mod of an evaluation's selection record (plan 10R.2): its name, its plugins and its folders.</summary>
public sealed record AccessSelectedMod(string Mod, IReadOnlyList<string> Plugins, IReadOnlyList<string> Folders);

/// <summary>Which arms a run compared and what was selected (plan 10R.1, 10R.2): the previous arm, the candidate arm, in a lab
/// entry the selected mod's own arm, and the selection record. Part of the configuration identity and of the join check: two
/// results that compared other arms or another selection are never set side by side.</summary>
public sealed record AccessArmSelection(AccessEntryKind Entry, string PreviousArm, string CandidateArm, IReadOnlyList<AccessSelectedMod> Selection,
                                        string? OwnArm = null)
{
    /// <summary>An in-place entry: <c>without-selection</c> against <c>combined</c>.</summary>
    public static AccessArmSelection InPlace(params AccessSelectedMod[] selection) =>
        new(AccessEntryKind.InPlace, AccessArms.WithoutSelection, AccessArms.Combined, selection);

    /// <summary>The selection's problem in two parts, or null: a pairing other than the two of plan 10R.1, an own arm that is
    /// not <c>subject</c> or <c>unit:i</c> (or any own arm in an in-place entry), no mod selected, a mod twice, a mod with
    /// neither a plugin nor a folder.</summary>
    public AccessSentence? Problem()
    {
        string expected = Entry == AccessEntryKind.InPlace ? AccessArms.WithoutSelection : AccessArms.Dependencies;
        string rule = Entry == AccessEntryKind.Lab ? "In a lab entry the access checks compare the selected mods' masters alone with the whole load order."
                                                   : "The access checks compare the load order with and without the selected mods.";
        if (!Enum.IsDefined(Entry) || PreviousArm != expected || CandidateArm != AccessArms.Combined)
            return new(rule, $"This run compared {Words(PreviousArm)} with {Words(CandidateArm)}, so no access result was made.");
        if (Entry == AccessEntryKind.InPlace ? OwnArm is not null : OwnArm is not null && (OwnArm == AccessArms.Combined || OwnArm == AccessArms.Dependencies || OwnArm == AccessArms.WithoutSelection || !AccessArms.IsArm(OwnArm)))
            return new(Entry == AccessEntryKind.InPlace ? rule : "In a lab entry the access checks measure the selected mod on its own with its masters.",
                       $"This run also named {Words(OwnArm!)} as the selected mod's own setup, so no access result was made.");
        if (Selection.Count == 0)
            return new("The access checks measure the mods a run selects.", "This run selected no mod, so no access result was made.");
        if (Selection.GroupBy(m => m.Mod.Trim().ToLowerInvariant()).FirstOrDefault(g => g.Count() > 1) is { } twice)
            return new("The access checks read each selected mod's files once.", $"This run's selection names {twice.First().Mod} twice, so no access result was made.");
        if (Selection.FirstOrDefault(m => string.IsNullOrWhiteSpace(m.Mod) || m.Plugins.Count == 0 && m.Folders.Count == 0) is { } empty)
            return new("The access checks read each selected mod's plugins and folders.",
                       $"This run's selection names {(string.IsNullOrWhiteSpace(empty.Mod) ? "a mod without a name" : empty.Mod)} with no plugin and no folder, so no access result was made.");
        return null;
    }

    /// <summary>An arm as a modder reads it.</summary>
    public static string Words(string arm) => arm switch
    {
        AccessArms.WithoutSelection => "the load order without the selected mods",
        AccessArms.Combined => "the whole load order",
        AccessArms.Dependencies => "the selected mods' masters alone",
        AccessArms.Subject => "the selected mod with its masters",
        _ when AccessArms.IsArm(arm) => $"part {arm[AccessArms.UnitPrefix.Length..]} of the selected mod with its masters",
        _ => $"a setup named '{arm}'",
    };

    /// <summary>The canonical text: entry, the arms, then each selected mod (by name, lower case) with its plugins and folders
    /// sorted, so the same selection in any order writes the same text.</summary>
    public string Canonical()
    {
        var sb = new StringBuilder();
        void F(string tag, string v) => AccessCanonical.Append(sb, tag, v);
        F("entry", Entry.ToString()); F("previous", PreviousArm); F("candidate", CandidateArm); F("own", OwnArm ?? "");
        foreach (var m in Selection.OrderBy(m => m.Mod.Trim().ToLowerInvariant(), StringComparer.Ordinal))
        {
            F("mod", m.Mod.Trim().ToLowerInvariant());
            foreach (var p in m.Plugins.Select(p => p.Trim().ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal)) F("plugin", p);
            foreach (var d in m.Folders.Select(d => d.Trim().Replace('/', '\\').TrimEnd('\\').ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal)) F("folder", d);
        }
        return sb.ToString();
    }

    /// <summary>The first difference between two selections as a sentence without its full stop, naming them
    /// <paramref name="first"/> and <paramref name="second"/>, or null when they agree.</summary>
    public static string? Difference(AccessArmSelection? a, AccessArmSelection? b, string first, string second) => Difference(a, b, first, second, []);

    /// <summary>The same where <paramref name="fixPlugins"/> are the plugin files named as the fix: they are left out of both
    /// selections, and a mod only one selection holds is left out with them when it holds no other plugin.</summary>
    public static string? Difference(AccessArmSelection? a, AccessArmSelection? b, string first, string second, IReadOnlyList<string> fixPlugins)
    {
        if (a is null && b is null) return null;
        if (a is null || b is null) return $"Only {(a is null ? second : first)} records which mods were selected";
        if (a.Entry != b.Entry || a.PreviousArm != b.PreviousArm || a.CandidateArm != b.CandidateArm || a.OwnArm != b.OwnArm)
            return Cap(first) + $" compared {Words(a.PreviousArm)} with {Words(a.CandidateArm)}{(a.OwnArm is null ? "" : $" and measured {Words(a.OwnArm)}")}, " +
                   $"{second} {Words(b.PreviousArm)} with {Words(b.CandidateArm)}{(b.OwnArm is null ? "" : $" and measured {Words(b.OwnArm)}")}";
        (a, b) = (Without(a, b, fixPlugins), Without(b, a, fixPlugins));
        if (a.Canonical() == b.Canonical()) return null;
        var an = a.Selection.Select(m => m.Mod.Trim()).ToList(); var bn = b.Selection.Select(m => m.Mod.Trim()).ToList();
        var onlyA = an.Where(x => !bn.Contains(x, StringComparer.OrdinalIgnoreCase)).ToList();
        var onlyB = bn.Where(x => !an.Contains(x, StringComparer.OrdinalIgnoreCase)).ToList();
        if (onlyA.Count + onlyB.Count > 0)
            return "The selected mods differ: " + string.Join("; ", new[] { onlyB.Count > 0 ? string.Join(", ", onlyB) + " only in " + second : null,
                                                                          onlyA.Count > 0 ? string.Join(", ", onlyA) + " only in " + first : null }.OfType<string>());
        AccessSelectedMod Other(AccessSelectedMod m) => b!.Selection.First(n => SameName(n.Mod, m.Mod));
        var changed = a.Selection.First(m => !Parts(m).SetEquals(Parts(Other(m))));
        SortedSet<string> pa = Parts(changed), pb = Parts(Other(changed));
        return $"The selected mod {changed.Mod.Trim()} has other plugins or folders in {first} than in {second}: "
             + string.Join("; ", new[] { Only(pb.Except(pa, StringComparer.OrdinalIgnoreCase), second), Only(pa.Except(pb, StringComparer.OrdinalIgnoreCase), first) }.OfType<string>());

        static string? Only(IEnumerable<string> names, string where) => string.Join(", ", names) is { Length: > 0 } x ? $"{x} only in {where}" : null;
        static bool SameName(string x, string y) => string.Equals(x.Trim(), y.Trim(), StringComparison.OrdinalIgnoreCase);
        // compared without letter case, and named as the selection writes them
        static SortedSet<string> Parts(AccessSelectedMod m) =>
            new(m.Plugins.Select(p => p.Trim()).Concat(m.Folders.Select(d => d.Trim().Replace('/', '\\').TrimEnd('\\'))), StringComparer.OrdinalIgnoreCase);
        static AccessArmSelection Without(AccessArmSelection of, AccessArmSelection other, IReadOnlyList<string> fix)
        {
            bool Fix(string plugin) => fix.Any(f => SameName(f, plugin));
            return of with
            {
                Selection = of.Selection.Where(m => !(m.Plugins.Count > 0 && m.Plugins.All(Fix) && !other.Selection.Any(n => SameName(n.Mod, m.Mod))))
                                        .Select(m => m with { Plugins = m.Plugins.Where(p => !Fix(p)).ToList() }).ToList(),
            };
        }
        static string Cap(string x) => char.ToUpperInvariant(x[0]) + x[1..];
    }
}

/// <summary>Which previous state a use's row was decided against (plan 10R.4): an arm by id; (i) the previous arm with the
/// named mods' plugins and folders added (in a lab entry, the mod's own arm); or (ii) one mod with its masters alone.
/// <see cref="Key"/> is what a saved measurement names as its baseline.</summary>
public sealed record AccessPreviousState(AccessPreviousKind Kind, string? Arm, IReadOnlyList<string> Mods)
{
    public static AccessPreviousState OfArm(string arm) => new(AccessPreviousKind.Arm, arm, []);
    public static AccessPreviousState ModsOwnArm(params string[] mods) => new(AccessPreviousKind.ModsOwnArm, null, mods);
    public static AccessPreviousState MastersAlone(string mod) => new(AccessPreviousKind.MastersAlone, null, [mod]);
    public static AccessPreviousState BaseGameAlone { get; } = new(AccessPreviousKind.BaseGame, null, []);

    /// <summary>The state a <see cref="Key"/> names, or null when the text is not exactly a key this record writes.</summary>
    public static AccessPreviousState? Parse(string? key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        AccessPreviousState? s = key == "base-game" ? BaseGameAlone
            : key.StartsWith("arm:", StringComparison.Ordinal) ? OfArm(key[4..])
            : key.StartsWith("i:", StringComparison.Ordinal) ? AccessCanonical.Read(key[2..], "mod") is { Count: > 0 } mods ? ModsOwnArm([.. mods]) : null
            : key.StartsWith("ii:", StringComparison.Ordinal) ? MastersAlone(key[3..]) : null;
        return s is not null && s.Problem() is null && s.Key == key ? s : null;
    }

    /// <summary><c>arm:&lt;id&gt;</c>, <c>i:</c> and the mods, lower case and sorted, each written by <see cref="AccessCanonical"/> or <c>ii:&lt;mod&gt;</c>.</summary>
    public string Key => Kind switch
    {
        AccessPreviousKind.Arm => "arm:" + Arm,
        AccessPreviousKind.ModsOwnArm => "i:" + AccessCanonical.Of("mod", Mods.Select(m => m.Trim().ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal)),
        AccessPreviousKind.MastersAlone => "ii:" + Mods[0].Trim().ToLowerInvariant(),
        AccessPreviousKind.BaseGame => "base-game",
        _ => throw new ArgumentOutOfRangeException(nameof(Kind), Kind, "a previous state that does not exist"),
    };

    /// <summary>The state in the modder's words, at the start of a sentence. A result file names the state by the parts above.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Words => Kind switch
    {
        AccessPreviousKind.Arm => Arm == AccessArms.Dependencies ? "The load order with " + AccessArmSelection.Words(Arm) : AccessArmSelection.Words(Arm!) is var w ? char.ToUpperInvariant(w[0]) + w[1..] : "",
        AccessPreviousKind.ModsOwnArm => $"The load order with {(Mods.Count == 1 ? Mods[0] : string.Join(", ", Mods.SkipLast(1)) + " and " + Mods[^1])} as the only selected {(Mods.Count == 1 ? "mod besides its" : "mods besides their")} masters",
        AccessPreviousKind.MastersAlone => $"The load order with {Mods[0]} and its masters alone",
        AccessPreviousKind.BaseGame => "The load order with the base game's own plugins alone",
        _ => throw new ArgumentOutOfRangeException(nameof(Kind), Kind, "a previous state that does not exist"),
    };

    /// <summary>The state's problem, or null: an arm that is not a previous arm of plan 10R.1, (i) with no mod or a mod twice,
    /// (ii) with other than one mod, a mod or arm where its kind has none.</summary>
    public string? Problem() => Kind switch
    {
        AccessPreviousKind.Arm => Arm is AccessArms.WithoutSelection or AccessArms.Dependencies && Mods.Count == 0 ? null
            : $"The previous state names the setup '{Arm}', which is not a previous setup of an evaluation.",
        AccessPreviousKind.ModsOwnArm => Arm is not null || Mods.Count == 0 || Mods.Any(string.IsNullOrWhiteSpace) ? "The previous state (i) names no mod."
            : Mods.Select(m => m.Trim().ToLowerInvariant()).Distinct().Count() != Mods.Count ? "The previous state (i) names a mod twice." : null,
        AccessPreviousKind.MastersAlone => Arm is null && Mods.Count == 1 && !string.IsNullOrWhiteSpace(Mods[0]) ? null : "The previous state (ii) names other than one mod.",
        AccessPreviousKind.BaseGame => Arm is null && Mods.Count == 0 ? null : "The base game alone names a mod or a setup.",
        _ => $"The previous state has a kind ({(int)Kind}) that does not exist.",
    };
}

/// <summary>The kinds of previous state of plan 10R.4, and the base game's own plugins with nothing else (10R.5 (c): "the base game for a
/// vanilla target").</summary>
public enum AccessPreviousKind { Arm, ModsOwnArm, MastersAlone, BaseGame }

/// <summary>What a scene source built for one arm with one undo set (plan 10R.7): the arm, the units it undid, the plugin
/// paths in load order and the mesh reader over that arm's own folders; or, when it could not be built, why (one plain
/// clause), which becomes <see cref="NotAssessedCode.UndoNotPerformed"/> or <see cref="NotAssessedCode.BaselineNotMeasured"/>.</summary>
public sealed record AccessArmBuild(string Arm, IReadOnlyList<RepairUnit> Undone, IReadOnlyList<string> LoadOrder, AccessMeshReader? Meshes, string? Failure = null)
{
    public bool Built => Failure is null;

    /// <summary>The built arm as the checks read it (stage S2): its cells, each cell's scene and uses, and the door arrivals
    /// into each cell. Null from a source that only names the order; the checks then say the arm could not be read.</summary>
    public IAccessArmView? View { get; init; }

    /// <summary>For a set of changes refused because undoing it would leave objects without their switch: each such change, by form key, with those objects.</summary>
    public IReadOnlyDictionary<string, AccessLeftObjects>? LeftWithoutSwitch { get; init; }

    public static AccessArmBuild WithoutSwitch(string arm, IReadOnlyList<RepairUnit> undo, IReadOnlyDictionary<string, AccessLeftObjects> left) =>
        new(arm, undo, [], null, $"it would {string.Join(" and ", left.Values.Select(x => x.Would(k => k)).Distinct())}") { LeftWithoutSwitch = left };

    public static string Objects(int n) => n == 1 ? "1 object without its switch" : $"{n.ToString(System.Globalization.CultureInfo.InvariantCulture)} objects without their switch";
}

/// <summary>What undoing a change would do to the switches (enable parents). Either it leaves <paramref name="Objects"/> distinct objects without theirs, or <paramref name="Circle"/> names the references that would
/// then hang on each other. A set that holds the change is another matter only where it also undoes every reference of <paramref name="All"/>, or, where that is empty, one of <paramref name="Any"/>.</summary>
public sealed record AccessLeftObjects(IReadOnlyList<string> All, IReadOnlyList<string> Any, int Objects, IReadOnlyList<string> Circle)
{
    /// <summary>Whether every set that undoes the change and, of the rest, only what <paramref name="undone"/> says does the same.</summary>
    public bool Still(Func<string, bool> undone) => All.Count > 0 ? !All.All(undone) : !Any.Any(undone);

    /// <summary>What the undo would do, after "undoing X would".</summary>
    public string Would(Func<string, string> name) => Circle.Count switch
    {
        0 => "leave " + AccessArmBuild.Objects(Objects),
        1 => $"make {name(Circle[0])} depend on itself",
        2 => $"make {name(Circle[0])} and {name(Circle[1])} each depend on the other",
        _ => $"make {string.Join(", ", Circle.SkipLast(1).Select(name))} and {name(Circle[^1])} depend on each other in a circle",
    };
}

/// <summary>Why a chain of enable parents cannot be read to its end.</summary>
public enum AccessSwitchUnread { NotPlaced, PluginNotLoaded, Deleted, Circle }

/// <summary>One switch (enable parent) of a chain: the plugin that places it (null: none does), and whether what hangs on it takes the opposite state.</summary>
public sealed record AccessSwitchLink(string Switch, string? Plugin, bool Opposite);

/// <summary>The switches a reference rests on where they cannot be read to the end: every one in order, the last being the one that cannot be read, and why.</summary>
public sealed record AccessUnreadSwitch(IReadOnlyList<AccessSwitchLink> Chain, AccessSwitchUnread Why)
{
    /// <summary>The chain as a sentence says it after "is switched on and off by".</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string Said => string.Join(", which is switched on and off by ", Chain.Select(l => l.Switch + ((l.Plugin, l.Opposite) switch
    {
        (null, false) => "", (null, true) => " (opposite of parent)", ({ } p, false) => $" ({p})", ({ } p, true) => $" ({p}, opposite of parent)",
    }))) + ", which " + Why switch
    {
        AccessSwitchUnread.PluginNotLoaded => $"belongs to {Chain[^1].Switch[(Chain[^1].Switch.IndexOf(':') + 1)..]}, a plugin that is not loaded",
        AccessSwitchUnread.Deleted => "is deleted by a plugin of this load order",
        AccessSwitchUnread.Circle => "hangs on itself through its own switches",
        _ => "is placed by no plugin of this load order",
    };
}

/// <summary>An object of a room of which the records do not decide whether it is there when the room loads, and which could change what an NPC can do there.</summary>
public sealed record AccessUndecidedRef(FormKey Key, string Plugin, AccessRefRole Role, AccessUnreadSwitch? Switch)
{
    /// <summary>The upright box round it where it would stand.</summary>
    public Aabb Room { get; init; } = Aabb.Empty;

    /// <summary>Why it is not known to be there, as a clause.</summary>
    public string Said => $"{Key} from {Plugin} " + (Switch is { } s ? $"is switched on and off by {s.Said}" : "hangs on a switch that could not be read");
}

/// <summary>A reference in a room of which a setup's records do not decide whether it is there when the room loads, as a saved result keeps it: its name, and the switches it hangs on with why they could not be read.</summary>
public sealed record AccessSwitchNotRead(string Reference, string Name, string Switch)
{
    /// <summary>What is not known of it, and why, in one sentence.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string Said => $"Whether {Name} is there when the room loads is not known: it is switched on and off by {Switch}.";
}

/// <summary>What the records say of a placed reference when its room loads; <c>NotDecided</c>: the chain of enable parents it rests on could not be read to its end.</summary>
public enum AccessAtLoad { On, Off, Deleted, NotDecided }

/// <summary>One built arm as the access checks read it (plan 10R.7): the scene source reads the order and builds the scenes,
/// so the engine never reads a load order itself. Cells are named by their form key's text.</summary>
public interface IAccessArmView
{
    /// <summary>The interior cells the arm places anything in.</summary>
    IReadOnlyList<string> Cells { get; }

    /// <summary>The least and greatest default height of the arm's playable adults, or why they are not known. Null: this view reads no races, as in a test; a load order's own view always answers.</summary>
    AccessPlayableHeights? PlayableHeights => null;

    /// <summary>The cell as the arm leaves it (null: the arm has no such cell).</summary>
    AccessScene? Scene(string cell);

    /// <summary>The check is done with a room: what was read of it need not be held. Asked for again, it is read again, the same.</summary>
    void LetGo(string cell) { }

    /// <summary>The uses of the cell in this arm (plan 2.2), named and unnamed.</summary>
    IReadOnlyList<AccessCandidateUse> Uses(string cell);

    /// <summary>Every load-door arrival into the cell in this arm: the door of this cell the arrival belongs to, the arrival
    /// point, and the cell the far door stands in (null: outside).</summary>
    IReadOnlyList<AccessArrival> Arrivals(string cell);

    /// <summary>The uses of a room as this arm's records have them, whether or not the room is judged: what another setup's use is compared
    /// with. <see cref="Uses"/> gives those of a judged room alone.</summary>
    IReadOnlyList<AccessCandidateUse> UsesOf(string cell) => Uses(cell);

    /// <summary>Whether a load door in the room leads outdoors, by the door's own record: a door from outdoors into the room says nothing
    /// of a way out. Null: not known (the view does not tell, or a door leads to one that no plugin places).</summary>
    bool? LeadsOutdoors(string cell) => null;

    /// <summary>The interior cell a reference stands in in this arm (null: outside or not placed).</summary>
    string? CellOf(FormKey reference);

    /// <summary>The interior rooms the load doors this arm's records place in the cell lead into, whatever state the doors are in (a room no
    /// plugin places included, a door outdoors not); a door whose other side no plugin places leads nobody knows where, and is listed as a room of
    /// its own that is among no arm's cells ("beyond" and the door). Null when the view does not know; nothing is then left out on its word.</summary>
    IReadOnlyList<string>? RoomsBeyond(string cell) => null;

    /// <summary>What this arm's records say of a reference placed in a room, when that room loads: from the records themselves, before anything is left out of the room's scene. Null: they give it no room, or
    /// the view does not know.</summary>
    AccessAtLoad? AtLoad(FormKey reference) => null;

    /// <summary>For a reference whose presence is <see cref="AccessAtLoad.NotDecided"/>: where its chain of enable parents breaks off. Null: it does not, or the view does not know.</summary>
    AccessUnreadSwitch? SwitchUnread(FormKey reference) => null;

    /// <summary>Every reference in any room of this arm whose presence is <see cref="AccessAtLoad.NotDecided"/>, by its form key. Empty: every switch was read. Null: the view does not know.</summary>
    IReadOnlyList<AccessSwitchNotRead>? SwitchesNotRead => null;

    /// <summary>A reference as a modder names it in a sentence: its base's editor id and its form key.</summary>
    string Name(FormKey reference);

    /// <summary>A cell as a reason's place names it: its editor id, or its form key when it has none.</summary>
    string Place(string cell);

    /// <summary>The plugin whose version of a reference wins in this arm, also when that version removes it (plan 2.8: the
    /// plugin a removal is undone in); null when the view does not know.</summary>
    string? WinnerPlugin(FormKey reference) => null;

    /// <summary>The NPCs <paramref name="use"/> speaks for as this arm has them: who is tied to its target here, each with the race,
    /// the heights and the scale this arm's records give it. A use listed in one arm and measured in another is measured there with
    /// that arm's bodies (its own <see cref="AccessCandidateUse.Actors"/> are those of the arm that listed it). Null when the view does
    /// not know, or the target is not in a room of this arm.</summary>
    IReadOnlyList<AccessUseActor>? ActorsOf(AccessCandidateUse use) => null;

    /// <summary>The links that lead into a room from navmesh outside it. Null: the view did not look.</summary>
    NpcLinksIn? LinksInto(string cell) => null;

    /// <summary>What a reference's last version says of its state when its room loads. Null: no plugin places it, one deletes it, or the view does not know.</summary>
    EnableFacts? EnableOf(FormKey reference) => null;

    /// <summary>The last plugin whose version of a reference says something else of its state than the version before it, a deletion included. Null: every version says the same, or the view does not know.</summary>
    string? EnableChangedBy(FormKey reference) => null;

    /// <summary>Whether a reference marks a place to stand.</summary>
    bool IsPlaceMarker(FormKey reference) => false;
}

/// <summary>One load-door arrival into a cell: the door of that cell, where the arrival puts an actor, and the far door's cell
/// (null: outside).</summary>
public sealed record AccessArrival(FormKey Door, Vector3 Point, string? FromCell)
{
    /// <summary>The door's presence rests on an enable chain that could not be read to its end (a parent the order does not
    /// place, or a loop): the arrival is kept, and a check that relies on it says the way is not settled
    /// (<see cref="NotAssessedCode.NpcPresenceUnread"/>).</summary>
    public bool PresenceUnresolved { get; init; }
}

/// <summary>The engine's scene source (plan 10R.7): the probe implements it over the harness (link re-matching for a navmesh
/// undo), the fixtures over the test plugins. The engine asks for an arm by id with an undo set and never builds scenes
/// itself, so the engine library keeps no dependency on harness code.</summary>
public interface IAccessSceneSource
{
    /// <summary>Build <paramref name="arm"/> (an <see cref="AccessArms"/> id, or a previous state's
    /// <see cref="AccessPreviousState.Key"/>) with <paramref name="undo"/> undone.</summary>
    AccessArmBuild Build(string arm, IReadOnlyList<RepairUnit> undo);

    /// <summary>Build <paramref name="arm"/> with <paramref name="undo"/> undone, each unit's record back to the version the
    /// earlier setup <paramref name="baseline"/> (an <see cref="AccessPreviousState.Key"/>) has (plan 2.8). Leaving out only the
    /// winning plugin's version is not that where another plugin the earlier setup lacks changed the record too, so a source
    /// that does not say it goes back to the earlier setup's version refuses here, and the search names the undo as untested.</summary>
    AccessArmBuild Build(string arm, IReadOnlyList<RepairUnit> undo, string baseline) =>
        undo.Count == 0 ? Build(arm, undo) : new(arm, undo, [], null, "the scan cannot yet put a change back to the earlier setup's version");
}

/// <summary>Whether a saved measurement ran to its end. An aborted measurement (a crash, a limit, an undo the engine could not
/// perform) is not a failure to reach: it proves nothing either way and names why it stopped.</summary>
public enum AccessMeasurementStatus { Completed, Aborted }

/// <summary>The six dimensions plan 9.4 requires the most generous world to cover before "needed" is claimed.</summary>
public enum NeededDimension { BaseRecord, Placement, Support, Roots, Geometry, EntryFlags }

/// <summary>One saved measurement of a cell with some units undone (the proof of a repair or of "needed"). It names the use it
/// measured (<see cref="AccessIdentity.Use"/>), the movement setup, the run's configuration key
/// (<see cref="AccessConfigurationIdentity.Key"/>), the arm its scene was built from (<see cref="AccessArms"/>), the previous
/// state it compared against (its key, written by the run), the units undone with the plugin and the undo actually
/// performed on each, the pass, whether it completed (and if not, why it stopped), and the last step it established for the
/// use (null: not even the start). <see cref="Varied"/> names the dimensions of plan 9.4 this measurement's world set to their
/// most generous choice, for a "needed" proof.</summary>
public sealed record AccessMeasurement(string Id, string UseKey, string Setup, string ConfigurationKey, string Arm, string Baseline,
                                       IReadOnlyList<RepairUnit> Undone, AccessPass Pass, AccessMeasurementStatus Status,
                                       AccessStep? LastStep, string? AbortReason = null)
{
    public IReadOnlyList<NeededDimension> Varied { get; init; } = [];

    /// <summary>For a strict walk that gets to the use's walking ground only in a way this check does not call open: why. <see cref="LastStep"/> is then the last step before that way.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public NotAssessedReason? Held { get; init; }
    /// <summary>What stops that walk further on, past the way; null: nothing does.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public NotAssessedReason? Further { get; init; }

    /// <summary>Whether this measurement completed and established <paramref name="claimed"/> or a later step: a comparison
    /// may fail earlier; a success may not stop earlier.</summary>
    public bool Reached(AccessStep claimed) =>
        Status == AccessMeasurementStatus.Completed && LastStep is { } s && AccessIdentity.ClassOfUseKey(UseKey) is { } c
        && AccessSteps.Belongs(c, s) && AccessSteps.Belongs(c, claimed) && AccessSteps.AtOrBeyond(c, s, claimed);

    /// <summary>The undone units by <see cref="RepairUnit.Identity"/>: a unit undone another way, or attributed to another
    /// plugin, is another undo.</summary>
    public IReadOnlySet<string> UndoneSet => Undone.Select(u => u.Identity).ToHashSet(StringComparer.Ordinal);

    /// <summary>The measurement's own problem, or null.</summary>
    public string? Problem()
    {
        if (string.IsNullOrWhiteSpace(Id)) return "A saved measurement has no id.";
        if (AccessIdentity.ClassOfUseKey(UseKey) is not { } c) return $"The measurement {Id} does not name a whole access use ({UseKey}).";
        if (string.IsNullOrWhiteSpace(Setup) || string.IsNullOrWhiteSpace(ConfigurationKey) || string.IsNullOrWhiteSpace(Arm) || string.IsNullOrWhiteSpace(Baseline))
            return $"The measurement {Id} does not name its setup, configuration, arm and previous state.";
        if (!AccessArms.IsArm(Arm)) return $"The measurement {Id} names the setup '{Arm}', which is not a setup an evaluation builds.";
        if (AccessPreviousState.Parse(Baseline) is not { } prev || prev.Problem() is not null)
            return $"The measurement {Id} names the previous state '{Baseline}', which is not a previous state an evaluation decides against.";
        if (!Enum.IsDefined(Pass)) return $"The measurement {Id} has a pass ({(int)Pass}) that does not exist.";
        if (!Enum.IsDefined(Status)) return $"The measurement {Id} has a status ({(int)Status}) that does not exist.";
        if (LastStep is { } ls && !Enum.IsDefined(ls)) return $"The measurement {Id} claims a step ({(int)ls}) that does not exist.";
        foreach (var d in Varied) if (!Enum.IsDefined(d)) return $"The measurement {Id} varied a dimension ({(int)d}) that does not exist.";
        if (Varied.Distinct().Count() != Varied.Count) return $"The measurement {Id} lists a varied dimension twice.";
        foreach (var u in Undone) if (u.Problem() is { } up) return $"The measurement {Id} lists an undo that is not valid: {up}";
        if (Undone.Select(u => u.Cause.Trim().ToUpperInvariant()).Distinct().Count() != Undone.Count) return $"The measurement {Id} lists a unit as undone twice.";
        if (Status == AccessMeasurementStatus.Aborted && string.IsNullOrWhiteSpace(AbortReason)) return $"The measurement {Id} was aborted without saying why.";
        if (Status == AccessMeasurementStatus.Completed && AbortReason is not null) return $"The measurement {Id} completed but carries an abort reason.";
        if (LastStep is { } s && !AccessSteps.Belongs(c, s)) return $"The measurement {Id} claims the step {s}, which is not a step of a {c} use.";
        return null;
    }
}

/// <summary>The saved measurement table of one run: every proof refers to its measurements by id, so a proof can only cite a
/// measurement that was saved, under the run's own configuration key and on the run's candidate arm. A proof is checked
/// against the whole table, not only against what it cites (<see cref="Peers"/>). <see cref="Problem"/> is the first fault of
/// the table itself (a repeated id, a measurement's own fault), or null.</summary>
public sealed class AccessMeasurementTable
{
    public string ConfigurationKey { get; }
    /// <summary>The arm every repair and needed proof of this run measured: the candidate arm (<see cref="AccessArms.Combined"/>).</summary>
    public string CandidateArm { get; }
    public IReadOnlyDictionary<string, AccessMeasurement> ById { get; }
    public string? Problem { get; }

    public AccessMeasurementTable(string configurationKey, IEnumerable<AccessMeasurement> measurements, string candidateArm = AccessArms.Combined)
    {
        ConfigurationKey = configurationKey;
        CandidateArm = candidateArm;
        var byId = new Dictionary<string, AccessMeasurement>(StringComparer.Ordinal);
        foreach (var m in measurements)
        {
            Problem ??= m.Problem();
            if (!byId.TryAdd(m.Id ?? "", m)) Problem ??= $"The measurement table holds the id {m.Id} twice.";
        }
        if (string.IsNullOrWhiteSpace(configurationKey)) Problem ??= "The measurement table names no configuration.";
        if (!AccessArms.IsArm(candidateArm)) Problem ??= $"The measurement table names '{candidateArm}' as its candidate arm, which is not an arm.";
        ById = byId;
    }

    /// <summary>Resolve <paramref name="id"/> and check it is bound to the use, setup, this table's configuration and
    /// candidate arm and (when given) the previous state; the problem in one sentence, or the measurement.</summary>
    internal (AccessMeasurement? M, string? Problem) Bound(string id, string what, string useKey, string setup, string? baseline)
    {
        if (string.IsNullOrWhiteSpace(id) || !ById.TryGetValue(id, out var m))
            return (null, $"The {what} names the measurement '{id}', which is not in the saved measurement table.");
        if (m.UseKey != useKey) return (null, $"The {what} {id} measured another use ({m.UseKey}), not {useKey}.");
        if (m.Setup != setup) return (null, $"The {what} {id} was measured with the setup {m.Setup}, not {setup}; every measurement of a proof uses one setup.");
        if (m.ConfigurationKey != ConfigurationKey) return (null, $"The {what} {id} was measured under another configuration than this run's.");
        if (m.Arm != CandidateArm) return (null, $"The {what} {id} was measured on the arm {m.Arm}, not on this run's candidate arm {CandidateArm}.");
        if (baseline is not null && m.Baseline != baseline) return (null, $"The {what} {id} compared against the previous state {m.Baseline}, not {baseline}.");
        if (m.Status == AccessMeasurementStatus.Aborted) return (null, $"The {what} {id} was aborted ({m.AbortReason}), so it proves nothing.");
        return (m, null);
    }

    /// <summary>Every completed measurement of the table that answers the same question as a proof: the same use, setup,
    /// configuration, candidate arm and previous state. A proof must agree with all of them, cited or not.</summary>
    internal IEnumerable<AccessMeasurement> Peers(string useKey, string setup, string baseline) =>
        ById.Values.Where(m => m.Status == AccessMeasurementStatus.Completed && m.UseKey == useKey && m.Setup == setup
                               && m.ConfigurationKey == ConfigurationKey && m.Arm == CandidateArm && m.Baseline == baseline)
                   .OrderBy(m => m.Id, StringComparer.Ordinal);

    /// <summary>The first conflict among the table's measurements of one question (<see cref="Peers"/>), grouped by setup and
    /// undo set, whatever a proof cites: two measurements of the same undo set whose results cannot both hold (the same pass
    /// with one reaching <paramref name="claimed"/> and one not, or the strict pass reaching where the generous pass did not).
    /// Null when every group agrees.</summary>
    internal string? Conflict(string useKey, string setup, string baseline, AccessStep claimed)
    {
        foreach (var g in Peers(useKey, setup, baseline).GroupBy(m => string.Join("\n", m.UndoneSet.Order(StringComparer.Ordinal))))
        {
            var list = g.ToList();
            for (int i = 0; i < list.Count; i++)
                for (int j = i + 1; j < list.Count; j++)
                {
                    var (x, y) = (list[i], list[j]);
                    bool rx = x.Reached(claimed), ry = y.Reached(claimed);
                    bool clash = x.Pass == y.Pass ? rx != ry
                        : (x.Pass == AccessPass.Strict ? rx && !ry : ry && !rx);
                    if (clash)
                        return $"The saved measurements {x.Id} and {y.Id} undo the same units with the same setup and give conflicting results, so no proof over them holds.";
                }
        }
        return null;
    }
}

public enum RepairStrength
{
    /// <summary>Accessible in the strict pass with every unit undone; every proper subset out of reach in the generous pass.</summary>
    Proved,
    /// <summary>Accessible only in the generous pass with every unit undone (the strict pass of the same set did not reach):
    /// "likely, not proved", naming the unknown.</summary>
    Likely,
}

/// <summary>A repair of a lost use (plan 2.8): a set of undos for one use, setup and claimed step, the tested combination it
/// is, and its proof by measurement ids in the saved table: <paramref name="WithAll"/> (every unit undone),
/// <paramref name="ProperSubsets"/> (one per proper subset, each generous and not reaching), and for a likely repair the
/// strict measurement of the full set that did not reach (<paramref name="StrictWithAll"/>) and the unknown it names.</summary>
public sealed record AccessRepair(string UseKey, string Setup, AccessStep ClaimedStep, IReadOnlyList<RepairUnit> Units, RepairStrength Strength,
                                  string WithAll, IReadOnlyList<string> ProperSubsets, NotAssessedReason? Unknown = null, string? StrictWithAll = null)
{
    /// <summary>The plan's small upper limit on a repair's size (plan 2.8: singles, pairs, triples). A larger set is refused
    /// before any subset is formed.</summary>
    public const int MaxUnits = 3;

    /// <summary>The lost connections this repair restores, as the search measured them (the navmesh edge or obstacle whose
    /// transition the use's path takes once the units are undone and did not take before). Plan 13.5: impacts of one navmesh
    /// record are one cause only when they share one; plan 2.9 "The join" (b): another check's row hosts a finding only when it
    /// names one of them. Empty when the search recorded none.</summary>
    public IReadOnlyList<AccessConnection> Restores { get; init; } = [];

    /// <summary>Whether the units are every change found in the rooms followed, tried together because fewer left the way open but not settled: the
    /// way is then the one the earlier setup had, proved by its own strict walk.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] public bool AsBefore { get; init; }

    /// <summary>For a proved repair that puts a navmesh back to what it was: that navmesh in the very scene the proof walked, one for each such change. A change with none here has none that a later scan can compare.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<AccessNavmeshState>? NavmeshesBefore { get; init; }

    /// <summary>The tested combination, as the row states it: the units' FormKeys in the order the search undid them.</summary>
    public string Combination => string.Join(" + ", Units.Select(u => u.FormKey));

    /// <summary>The proof's problem in one sentence, or null when it holds against <paramref name="table"/>: against what it
    /// cites and against every other completed measurement of the table that answers the same question.</summary>
    public string? ProofProblem(AccessMeasurementTable table)
    {
        if (Units.Count == 0) return "A repair needs at least one unit.";
        if (Units.Count > MaxUnits) return $"A repair of {Units.Count} units is larger than the {MaxUnits} the search proves; it can only be shown as worked together.";
        foreach (var u in Units) if (u.Problem() is { } up) return up;
        if (!Enum.IsDefined(Strength)) return $"A repair has a strength ({(int)Strength}) that does not exist.";
        if (Units.Select(u => u.FormKey.Trim().ToUpperInvariant()).Distinct().Count() != Units.Count) return "A repair names one unit twice.";
        var keys = Units.Select(u => u.Identity).ToHashSet(StringComparer.Ordinal);
        if (table.Problem is { } tp) return tp;
        if (AccessIdentity.ClassOfUseKey(UseKey) is not { } cls) return $"The repair names '{UseKey}', which is not a whole access use.";
        if (!AccessSteps.Belongs(cls, ClaimedStep)) return $"The repair claims the step {ClaimedStep}, which is not a step of a {cls} use.";

        var (all, p) = table.Bound(WithAll, "repair's measurement with every unit undone", UseKey, Setup, null);
        if (all is null) return p;
        if (!all.UndoneSet.SetEquals(keys)) return $"The measurement {all.Id} does not undo exactly the repair's units, each with the same plugin and the same undo.";
        if (!all.Reached(ClaimedStep))
            return $"The measurement {all.Id} established only {(all.LastStep?.ToString() ?? "nothing")}, short of the claimed step {ClaimedStep}.";
        string baseline = all.Baseline;
        if (Strength == RepairStrength.Proved)
        {
            if (all.Pass != AccessPass.Strict) return "A proved repair needs the use reached in the strict pass.";
            if (Unknown is not null || StrictWithAll is not null) return "A proved repair names no unknown and no failed strict measurement.";
        }
        else
        {
            if (all.Pass != AccessPass.Generous) return "A likely repair is reached in the generous pass; one reached in the strict pass is proved.";
            if (Unknown is null) return "A likely repair names what is unknown.";
            if (StrictWithAll is null) return "A likely repair needs the strict measurement of the same units that did not reach the use.";
            var (strict, sp) = table.Bound(StrictWithAll, "likely repair's strict measurement", UseKey, Setup, baseline);
            if (strict is null) return sp;
            if (strict.Pass != AccessPass.Strict || !strict.UndoneSet.SetEquals(keys)) return $"The measurement {strict.Id} is not the strict pass of the repair's units.";
            if (strict.Reached(ClaimedStep)) return $"The strict measurement {strict.Id} reached the use, so the repair is proved, not likely.";
        }

        var bySet = new Dictionary<string, List<AccessMeasurement>>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in ProperSubsets)
        {
            if (!seen.Add(id ?? "")) return $"The repair lists the measurement {id} twice.";
            var (m, mp) = table.Bound(id ?? "", "repair's subset measurement", UseKey, Setup, baseline);
            if (m is null) return mp;
            if (!m.UndoneSet.IsProperSubsetOf(keys)) return $"The measurement {m.Id} undoes {Name(m)}, which is not a proper subset of the repair's units with the same undos.";
            if (m.Pass != AccessPass.Generous) return $"The measurement {m.Id} with {Name(m)} was not the generous pass.";
            var k = SetKey(m.UndoneSet);
            if (!bySet.TryGetValue(k, out var l)) bySet[k] = l = new();
            l.Add(m);
        }
        foreach (var l in bySet.Values.Where(l => l.Count > 1))
            return l.Select(m => m.Reached(ClaimedStep)).Distinct().Count() > 1
                ? $"The measurements {string.Join(" and ", l.Select(m => m.Id))} with {Name(l[0])} contradict each other."
                : $"The measurements {string.Join(" and ", l.Select(m => m.Id))} measure {Name(l[0])} twice.";

        var arr = Units.ToArray();
        for (int mask = 0; mask < (1 << arr.Length) - 1; mask++)
        {
            var w = Enumerable.Range(0, arr.Length).Where(i => (mask & (1 << i)) != 0).Select(i => arr[i]).ToList();
            if (!bySet.TryGetValue(SetKey(w.Select(u => u.Identity)), out var l)) return $"No saved measurement with {Name(w)}.";
            // a smaller set that leaves a way which its own strict walk does not settle is no smaller proof
            if (l[0].Reached(ClaimedStep) && !(Strength == RepairStrength.Proved
                && table.Peers(UseKey, Setup, baseline).Any(m => m.Pass == AccessPass.Strict && !m.Reached(ClaimedStep) && m.UndoneSet.SetEquals(l[0].UndoneSet))))
                return $"The use was reached with {Name(w)}, so the set is not minimal.";
        }

        // The whole table: a measurement the proof does not cite still counts. Any completed measurement of a proper subset
        // that reached the use (in either pass) contradicts minimality; a strict measurement of the whole set that did not
        // reach contradicts a proved repair.
        if (table.Conflict(UseKey, Setup, baseline, ClaimedStep) is { } conflict) return conflict;
        foreach (var peer in table.Peers(UseKey, Setup, baseline))
        {
            if (seen.Contains(peer.Id) || peer.Id == all.Id || peer.Id == StrictWithAll) continue;
            var set = peer.UndoneSet;
            if (set.IsProperSubsetOf(keys) && peer.Reached(ClaimedStep))
                return $"The saved measurement {peer.Id} reached the use with {Name(peer)}, which contradicts the proof's measurement {bySet[SetKey(set)][0].Id}.";
            if (set.SetEquals(keys) && peer.Pass == AccessPass.Strict && Strength == RepairStrength.Proved && !peer.Reached(ClaimedStep))
                return $"The saved strict measurement {peer.Id} of the repair's units did not reach the use, which contradicts the proof's measurement {all.Id}.";
            if (set.SetEquals(keys) && peer.Pass == AccessPass.Strict && Strength == RepairStrength.Likely && peer.Reached(ClaimedStep))
                return $"The saved strict measurement {peer.Id} reached the use with the repair's units undone, so the repair is proved, not likely.";
        }
        return null;
    }

    static string Name(AccessMeasurement m) => Name(m.Undone);
    static string Name(IEnumerable<RepairUnit> w) => w.Any() ? string.Join(" + ", w.Select(u => u.FormKey).Order(StringComparer.OrdinalIgnoreCase)) : "nothing undone";
    static string SetKey(IEnumerable<string> identities) => string.Join("\n", identities.Order(StringComparer.Ordinal));
}

/// <summary>A combination of undos after which the use was reached, but whose minimality is not proved (more units than
/// <see cref="AccessRepair.MaxUnits"/>, or proper subsets not all measured). It is labelled "worked together"; it is never a
/// repair and never makes a unit "needed".</summary>
public sealed record AccessWorkedTogether(string UseKey, string Setup, AccessStep ClaimedStep, IReadOnlyList<RepairUnit> Units, string WithAll)
{
    public const string Words = "worked together, not proved to be the smallest change";

    public string Combination => string.Join(" + ", Units.Select(u => u.FormKey));

    public string? ProofProblem(AccessMeasurementTable table)
    {
        if (Units.Count == 0) return "A combination that worked together needs at least one unit.";
        foreach (var u in Units) if (u.Problem() is { } up) return up;
        if (Units.Select(u => u.FormKey.Trim().ToUpperInvariant()).Distinct().Count() != Units.Count) return "A combination that worked together names one unit twice.";
        if (table.Problem is { } tp) return tp;
        if (AccessIdentity.ClassOfUseKey(UseKey) is not { } cls || !AccessSteps.Belongs(cls, ClaimedStep))
            return $"The combination that worked together claims the step {ClaimedStep}, which is not a step of the use {UseKey}.";
        var (all, p) = table.Bound(WithAll, "measurement of what worked together", UseKey, Setup, null);
        if (all is null) return p;
        if (!all.UndoneSet.SetEquals(Units.Select(u => u.Identity).ToHashSet(StringComparer.Ordinal)))
            return $"The measurement {all.Id} does not undo exactly the units that worked together, each with the same plugin and the same undo.";
        if (all.Pass != AccessPass.Strict) return $"The measurement {all.Id} reached the use only in the generous pass, so the units did not restore it.";
        if (!all.Reached(ClaimedStep)) return $"The measurement {all.Id} did not reach the claimed step {ClaimedStep}.";
        if (table.Conflict(UseKey, Setup, all.Baseline, ClaimedStep) is { } conflict) return conflict;
        return null;
    }
}

/// <summary>One dimension of plan 9.4 in a "needed" proof: the measurements (ids in the saved table) that varied it in the
/// most generous world, or a stated justification why it does not apply to this use. Never both, never neither.</summary>
public sealed record NeededCoverage(NeededDimension Dimension, IReadOnlyList<string> Measurements, string? Inapplicable = null);

/// <summary>"Needed" is its own proved fact (plan 2.8, 9.4): the most generous world that leaves <paramref name="Unit"/> alone,
/// measured in the generous pass, did not reach the use. That world sets every dimension of 9.4 that applies to its most
/// generous choice at once (the cross-combination: single-factor variations alone do not make it), each dimension is also
/// covered by measurements that varied it (none reaching the use) or stated inapplicable with a reason, and no completed
/// measurement of the saved table that leaves the unit alone reached the use, whether the proof cites it or not. Being in
/// every repair found so far is not this.</summary>
public sealed record NeededFact(string UseKey, string Setup, AccessStep ClaimedStep, RepairUnit Unit, string MostGenerousWorld,
                                IReadOnlyList<NeededCoverage> Coverage)
{
    public string? ProofProblem(AccessMeasurementTable table)
    {
        if (Unit.Problem() is { } up) return up;
        if (table.Problem is { } tp) return tp;
        if (AccessIdentity.ClassOfUseKey(UseKey) is not { } cls || !AccessSteps.Belongs(cls, ClaimedStep))
            return $"The needed proof claims the step {ClaimedStep}, which is not a step of the use {UseKey}.";
        if (Coverage.FirstOrDefault(c => !Enum.IsDefined(c.Dimension)) is { } odd) return $"The needed proof covers a dimension ({(int)odd.Dimension}) that does not exist.";
        var (world, p) = table.Bound(MostGenerousWorld, "most generous world", UseKey, Setup, null);
        if (world is null) return p;
        if (Problem(world) is { } wp) return wp;
        var applicable = new List<NeededDimension>();
        foreach (var d in Enum.GetValues<NeededDimension>())
        {
            var cs = Coverage.Where(c => c.Dimension == d).ToList();
            if (cs.Count == 0) return $"The needed proof does not cover the dimension {d}.";
            if (cs.Count > 1) return $"The needed proof covers the dimension {d} twice.";
            var c = cs[0];
            bool justified = !string.IsNullOrWhiteSpace(c.Inapplicable);
            if (c.Inapplicable is not null && !justified) return $"The dimension {d} is marked inapplicable without a reason.";
            if (justified && c.Measurements.Count > 0) return $"The dimension {d} is both measured and marked inapplicable.";
            if (!justified && c.Measurements.Count == 0) return $"The dimension {d} names no measurement and no reason it does not apply.";
            if (!justified) applicable.Add(d);
            foreach (var id in c.Measurements)
            {
                var (m, mp) = table.Bound(id ?? "", $"measurement for {d}", UseKey, Setup, world.Baseline);
                if (m is null) return mp;
                if (!m.Varied.Contains(d)) return $"The measurement {m.Id} did not vary {d}.";
                if (Problem(m) is { } q) return q;
            }
        }
        var apart = applicable.Where(d => !world.Varied.Contains(d)).ToList();
        if (apart.Count > 0)
            return $"The most generous world {world.Id} did not set {string.Join(", ", apart)} to its most generous choice together with the other dimensions, so the cross-combinations are not covered.";
        if (table.Conflict(UseKey, Setup, world.Baseline, ClaimedStep) is { } conflict) return conflict;
        foreach (var peer in table.Peers(UseKey, Setup, world.Baseline))
            if (peer.Reached(ClaimedStep) && !peer.UndoneSet.Contains(Unit.Identity))
                return $"The saved measurement {peer.Id} reached the use without undoing {Unit.FormKey}, so the unit is not needed.";
        return null;

        string? Problem(AccessMeasurement m) =>
            m.Pass != AccessPass.Generous ? $"The measurement {m.Id} was not the generous pass; needed is proved only there."
            : m.Reached(ClaimedStep) ? $"The use was reached in the measurement {m.Id} without {Unit.FormKey}, so the unit is not needed."
            : m.Undone.Any(u => string.Equals(u.FormKey.Trim(), Unit.FormKey.Trim(), StringComparison.OrdinalIgnoreCase))
                ? $"The measurement {m.Id} undoes {Unit.FormKey}, which the most generous world must leave alone."
            : null;
    }
}

/// <summary>Where the blame search for one use stopped (plan 2.8, 11.2): complete, or, after its own continuation with the larger
/// budget, the reason in two parts (<see cref="NotAssessedCode.BlameSearchLimit"/>), and any undo it could not perform.</summary>
public sealed record RepairSearch(bool Complete, int Measurements, NotAssessedReason? StoppedAt, IReadOnlyList<NotAssessedReason> UntestedUndos)
{
    /// <summary>When the budget ended before the cause was isolated (plan 13.5): among how many changes; the loss stands.</summary>
    public int? NotIsolatedAmong { get; init; }

    /// <summary>The differing units the search undid, in the order it tried them (plan 2.8): those touching what the earlier
    /// setup reached, those touching the combined setup's generous reach, then the rest.</summary>
    public IReadOnlyList<RepairUnit> Candidates { get; init; } = [];

    /// <summary>Why the one change in every repair is not said to be needed, when a room behind the doors was not scanned (null: said, or not
    /// said for another reason).</summary>
    public string? NeededNotTold { get; init; }

    /// <summary>The units in every repair found, where "needed" is not proved for them (plan 2.8): "part of every repair found".</summary>
    public IReadOnlyList<RepairUnit> InEveryRepair { get; init; } = [];

    /// <summary>Where the search stopped at its budget after it had found repairs (plan 2.8: the repairs found so far are
    /// listed and the row says where it stopped); null when it did not stop so.</summary>
    public string? StoppedAfterRepairs { get; init; }

    /// <summary>Where a repair was proved and combinations round a likely one were left untried because of it: the sentence that says so; null when none were.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] public string? LeftUntried { get; init; }
}

/// <summary>The two statuses a row keeps apart after --base or a recheck (plan 2.10).</summary>
public enum CauseStatus { StillBlocks, Cleared, NotMeasured, Reclassified }
public enum UseStatus
{
    WorksAgain, StillOutOfReach, NotMeasured,
    /// <summary>The object is no longer there in the same way; <see cref="RowStatus.UseWhy"/> holds the proof, and an answer
    /// without one is read as not measured.</summary>
    NoLongerPresent,
}
/// <summary>What a later scan says of a use that was lost with only likely repairs.</summary>
public enum LikelyAgain { StillUnconfirmed, NowProved, NoneNow, AnotherNow, Unusable, Open, NotKnown, OtherOutcome,
    /// <summary>The object is no longer there in the same way, with the proof in <see cref="RowStatus.UseWhy"/>.</summary>
    Gone }
public sealed record RowStatus(CauseStatus Cause, UseStatus Use, string? UseWhy = null)
{
    /// <summary>For a use that was lost with only likely repairs: which of the outcomes <see cref="CauseWhy"/> says.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public LikelyAgain? Likely { get; init; }

    /// <summary>For a use still lost whose earlier cause this scan does not show to block it: why, in the modder's words.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? CauseWhy { get; init; }

    /// <summary>The status of a cause that putting back is only likely to help now.</summary>
    public static RowStatus NotShown(AccessRow row, string why, UseStatus use, string? useWhy, AccessStep step) =>
        new(CauseStatus.NotMeasured, use, useWhy) { LastFailingStep = step, CauseWhy = $"It is {(row.Likely is null ? "no longer" : "not")} shown to block: {why}" };

    /// <summary>The use's last failing step as the earlier result saved it, kept beside a use that is not measured now
    /// (plan 13.6).</summary>
    public AccessStep? LastFailingStep { get; init; }

    /// <summary>For a cause that was proved only together with others: what the later scan's own records say of each change of those sets, its own among them. Null: nothing was looked up.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<AccessUnitNow>? Units { get; init; }

    /// <summary>For a cause cleared because its navmesh edit was put back: the evidence.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public AccessNavmeshMatch? Navmesh { get; init; }
}

/// <summary>What a load order's records say of an object a mod had added, when its room loads. There is presence alone: neither that it blocks, nor where it stands. PutBack: of a navmesh edit, that the navmesh's walkable surface and connections are
/// those the earlier proof walked.</summary>
public enum AccessUnitState { Deleted, SwitchedOff, There, NotKnown, PutBack }

/// <summary>The record of one change (<see cref="RepairUnit.Identity"/>) in a later scan.</summary>
public sealed record AccessUnitNow(string Unit, AccessUnitState State)
{
    /// <summary>For one that is not known: the sentence that says why; null: it was not looked up.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? Why { get; init; }

    /// <summary>For one that is there: the plugin whose version of it wins, where that is not the one that had added it.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? ChangedBy { get; init; }

    /// <summary>For one that is put back: the evidence.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public AccessNavmeshMatch? Navmesh { get; init; }
}

/// <summary>A movement setup (plan 2.6 step 3): "ordinary" or a calibrated jump-mod setup, with the mods it stands for.</summary>
public sealed record MovementSetup(string Name, IReadOnlyList<string> Mods)
{
    public const string OrdinaryName = "ordinary";
    public static readonly MovementSetup Ordinary = new(OrdinaryName, []);
}

public enum SetupIdentification
{
    /// <summary>Read from the profile: its plugin names and SKSE plugin folder.</summary>
    FromProfile,
    /// <summary>Named by the caller (a test, a stated setup).</summary>
    Stated,
    /// <summary>Could not be identified: no warning depends on a setup.</summary>
    NotIdentified,
}

/// <summary>A file the active movement setup consists of (a plugin, an SKSE plugin, its settings file), by content.</summary>
public sealed record SetupFile(string Path, string ContentSha256);

/// <summary>The setup a run treats as active, how it was identified, and any climbing or vaulting mod it found that no setup
/// calibrates (each makes the dependent uses not assessed). <see cref="Settings"/> are the game settings the setup actually
/// has in this load order (fJumpHeightMin and the like, as read); <see cref="Files"/> its files by content.</summary>
public sealed record ActiveSetup(MovementSetup? Setup, SetupIdentification How, string Evidence, IReadOnlyList<string> UncalibratedClimbingMods)
{
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();
    public IReadOnlyList<SetupFile> Files { get; init; } = [];

    public static ActiveSetup OrdinaryStated(string evidence) => new(MovementSetup.Ordinary, SetupIdentification.Stated, evidence, []);
}

/// <summary>One shape a run read: the model path as a record names it, who provided the file (a plugin's archive, a loose
/// file's mod) and the SHA-256 of the bytes read.</summary>
public sealed record ShapeDependency(string Model, string Provider, string ContentSha256)
{
    /// <summary>The model path in one form (<see cref="AccessModelPath"/>).</summary>
    public string Path => AccessModelPath.Of(Model);
}

/// <summary>The configuration identity of an access run (plan 2.10): the evidence it ran on, not names. The calibration file's
/// hash; the active movement setup's name, how it was identified, its actual settings and its files' hashes; for each shape
/// read its path, provider and content hash; the marker table's hash; the model version. <see cref="Key"/> is the run's
/// cache key, a hash of a length-prefixed serialization of every field. A comparison of two runs
/// (<see cref="RefuseComparison"/>) goes dependency by dependency: a shape both read must be the same bytes from the same
/// provider; a shape only one read is not a mismatch (the NPC and player programs read different subsets).</summary>
public sealed record AccessConfigurationIdentity(string CalibrationSha256, ActiveSetup Setup, IReadOnlyList<ShapeDependency> Shapes,
                                                 string MarkerTableSha256, string ModelVersion)
{
    /// <summary>The arms the run compared and the selection record (plan 10R.2, 10R.4). Null only for a run that names none
    /// (the stage-S0 stubs); two runs of which only one names it are not compared.</summary>
    public AccessArmSelection? Arms { get; init; }

    /// <summary>Whether the NPC check looked for other obstacles past unmeasured head room (<see cref="AccessCheckInput.PastHeadRoom"/>): it names other steps
    /// and reasons then. Null for the player check, and in a result saved before it was kept.</summary>
    public bool? PastHeadRoom { get; init; }

    /// <summary>The model files of a run as a result lists them: each path, provider and content once, by path in one form and then by
    /// provider. The one owner of that order: a result's text is compared as it stands.</summary>
    public static List<ShapeDependency> Listed(IEnumerable<ShapeDependency> shapes) =>
        shapes.OrderBy(x => x.Path, StringComparer.Ordinal).ThenBy(x => x.Provider, StringComparer.Ordinal).ThenBy(x => x.Model, StringComparer.Ordinal)
              .DistinctBy(x => (x.Path, x.Provider, x.ContentSha256.ToLowerInvariant())).ToList();

    /// <summary>The access model's version: raised whenever a rule's meaning changes.</summary>
    public const string CurrentModelVersion = "access-model-40";

    /// <summary>The identity's own problem, or null: a shape read twice with different bytes in one run, a setup file listed
    /// twice with different contents, a movement setting stated twice. Shown as two parts (what this run read, and what is
    /// open because of it).</summary>
    public AccessSentence? Problem()
    {
        if (Arms?.Problem() is { } arms) return arms;
        if (Shapes.GroupBy(s => s.Path).FirstOrDefault(g => g.Select(s => (s.Provider, s.ContentSha256.ToLowerInvariant())).Distinct().Count() > 1) is { } g)
            return new($"This run read the shape {g.Key} twice with different contents, from {string.Join(" and ", g.Select(s => s.Provider).Distinct())}.", KeptApartOpen);
        if (Setup.Files.GroupBy(f => f.Path.Replace('/', '\\').ToLowerInvariant()).FirstOrDefault(x => x.Select(f => f.ContentSha256.ToLowerInvariant()).Distinct().Count() > 1) is { } f)
            return new($"This run listed the movement setup's file {f.Key} twice with different contents.", KeptApartOpen);
        if (Setup.Settings.GroupBy(p => p.Key.ToLowerInvariant()).FirstOrDefault(x => x.Select(p => p.Value).Distinct().Count() > 1) is { } k)
            return new($"This run read the movement setting {k.First().Key} twice, as {string.Join(" and ", k.Select(p => p.Value).Distinct())}.", KeptApartOpen);
        return null;
    }

    /// <summary>The canonical serialization: every field length-prefixed, lists in a fixed order, so no two identities share it.
    /// It holds the movement setup's mods and the climbing or vaulting mods found as well as its settings and files.</summary>
    public string Canonical()
    {
        var sb = new StringBuilder();
        void F(string tag, string v) => AccessCanonical.Append(sb, tag, v);
        F("calibration", CalibrationSha256.ToLowerInvariant());
        F("setup", Setup.Setup?.Name ?? "");
        F("setup-by", Setup.How.ToString());
        foreach (var m in Mods(Setup.Setup?.Mods)) F("setup-mod", m);
        foreach (var m in Mods(Setup.UncalibratedClimbingMods)) F("climbing-mod", m);
        foreach (var (k, v) in Setup.Settings.Select(p => (K: p.Key.ToLowerInvariant(), V: p.Value)).Distinct().OrderBy(p => p.K, StringComparer.Ordinal).ThenBy(p => p.V, StringComparer.Ordinal)) { F("setting", k); F("value", v); }
        foreach (var f in Setup.Files.Select(f => (P: f.Path.Replace('/', '\\').ToLowerInvariant(), S: f.ContentSha256.ToLowerInvariant())).Distinct()
                                     .OrderBy(f => f.P, StringComparer.Ordinal).ThenBy(f => f.S, StringComparer.Ordinal)) { F("setup-file", f.P); F("sha", f.S); }
        F("markers", MarkerTableSha256.ToLowerInvariant());
        F("model", ModelVersion);
        F("arms", Arms?.Canonical() ?? "");
        if (PastHeadRoom is { } past) F("past-head-room", past ? "yes" : "no");
        foreach (var s in Shapes.Select(s => (s.Path, s.Provider, Sha: s.ContentSha256.ToLowerInvariant())).Distinct()
                                .OrderBy(s => s.Path, StringComparer.Ordinal).ThenBy(s => s.Provider, StringComparer.Ordinal))
        { F("shape", s.Path); F("provider", s.Provider); F("sha", s.Sha); }
        return sb.ToString();
    }

    static IEnumerable<string> Mods(IEnumerable<string>? mods) =>
        (mods ?? []).Select(m => m.Trim().ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal);

    public string Key => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical())));

    /// <summary>What a refusal or a mismatch between two results leaves open, the same for every difference.</summary>
    public const string SideBySideOpen = "A use that differs between the two results may differ because of that and not because of the load orders, so their rows are not shown side by side.";

    /// <summary>The refusal where the two results name different versions of the access model, whatever else differs with it: the calibration and the table of measured shapes change with the version. The versions' own names mean nothing to a modder.</summary>
    public static readonly AccessSentence OtherChecks = new("The two scans used different versions of SkyWright's access checks.", "A change in the checks could explain a difference in the warnings.");

    /// <summary>The same version with another calibration file, or with another table of measured shapes: that is all that is known of the two.</summary>
    public static readonly AccessSentence OtherCalibration = new("The access calibration file differs between the two results.", SideBySideOpen),
                                          OtherShapes = new("The table of collision shapes SkyWright measured differs between the two results.", SideBySideOpen);

    /// <summary>Whether the refusal comes from SkyWright's own files, so that a scan of the earlier load order with this version can be compared.</summary>
    public static bool SettledByThisVersion(AccessSentence refusal) => refusal == OtherChecks || refusal == OtherCalibration || refusal == OtherShapes;

    /// <summary>What a run's own fault leaves open.</summary>
    public const string KeptApartOpen = "Which one the game uses was not determined, so this run's access results are kept apart from other runs'.";

    /// <summary>The refusal of a comparison of two runs in two parts: the first difference with its values, then
    /// <see cref="SideBySideOpen"/>; or the run's own fault; or null when every dependency they share agrees.</summary>
    public static AccessSentence? RefuseComparison(AccessConfigurationIdentity a, AccessConfigurationIdentity b) => RefuseComparison(a, b, []);

    /// <summary>The same refusal where <paramref name="fixPlugins"/>, named one by one, are the fix added or taken away between the
    /// two runs: those plugins alone may differ between the two selections, and every other difference is still refused.</summary>
    public static AccessSentence? RefuseComparison(AccessConfigurationIdentity a, AccessConfigurationIdentity b, IReadOnlyList<string> fixPlugins)
    {
        if ((a.Problem() ?? b.Problem()) is { } own) return own;
        if (a.ModelVersion != b.ModelVersion) return OtherChecks;
        if (!string.Equals(a.CalibrationSha256, b.CalibrationSha256, StringComparison.OrdinalIgnoreCase)) return OtherCalibration;
        string? d = !string.Equals(a.Setup.Setup?.Name, b.Setup.Setup?.Name, StringComparison.Ordinal) || a.Setup.How != b.Setup.How
                ? $"The movement setup differs: {SetupName(a.Setup)} in the first result, {SetupName(b.Setup)} in the second" : null;
        d ??= ModsChange("movement setup's mods", a.Setup.Setup?.Mods, b.Setup.Setup?.Mods);
        d ??= ModsChange("climbing or vaulting mods", a.Setup.UncalibratedClimbingMods, b.Setup.UncalibratedClimbingMods);
        d ??= SettingChange(a.Setup, b.Setup);
        d ??= SetupFileChange(a.Setup, b.Setup);
        if (d is null && !string.Equals(a.MarkerTableSha256, b.MarkerTableSha256, StringComparison.OrdinalIgnoreCase)) return OtherShapes;
        d ??= a.PastHeadRoom == b.PastHeadRoom ? null
            : a.PastHeadRoom is null || b.PastHeadRoom is null ? "One of the two results does not say whether its NPC check looked for other obstacles past head room the lab has not measured"
            : $"The NPC check looked for other obstacles past head room the lab has not measured in the {(a.PastHeadRoom == true ? "first" : "second")} result and not in the other";
        d ??= AccessArmSelection.Difference(a.Arms, b.Arms, "the first result", "the second", fixPlugins);
        d ??= ShapeChange(a, b);
        return d is null ? null : new(d + ".", SideBySideOpen);

        static string SetupName(ActiveSetup s) => s.Setup?.Name ?? "a setup that was not identified";
        static string? ModsChange(string what, IEnumerable<string>? x, IEnumerable<string>? y)
        {
            var xs = Mods(x).ToList(); var ys = Mods(y).ToList();
            if (xs.SequenceEqual(ys)) return null;
            var added = ys.Except(xs).ToList(); var gone = xs.Except(ys).ToList();
            var parts = new List<string>();
            if (added.Count > 0) parts.Add(string.Join(", ", added) + " only in the second result");
            if (gone.Count > 0) parts.Add(string.Join(", ", gone) + " only in the first");
            return $"The {what} differ: {string.Join("; ", parts)}";
        }
        static string? SettingChange(ActiveSetup x, ActiveSetup y)
        {
            var xs = x.Settings.GroupBy(p => p.Key.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First().Value);
            var ys = y.Settings.GroupBy(p => p.Key.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First().Value);
            foreach (var k in xs.Keys.Union(ys.Keys).Order(StringComparer.Ordinal))
                if (xs.GetValueOrDefault(k) != ys.GetValueOrDefault(k))
                {
                    string name = x.Settings.Keys.Concat(y.Settings.Keys).First(n => n.ToLowerInvariant() == k);
                    return $"The movement setting {name} is {xs.GetValueOrDefault(k) ?? "absent"} in the first result and {ys.GetValueOrDefault(k) ?? "absent"} in the second";
                }
            return null;
        }
        static string? SetupFileChange(ActiveSetup x, ActiveSetup y)
        {
            var xs = x.Files.GroupBy(f => f.Path.Replace('/', '\\').ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First().ContentSha256.ToLowerInvariant());
            var ys = y.Files.GroupBy(f => f.Path.Replace('/', '\\').ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First().ContentSha256.ToLowerInvariant());
            foreach (var k in xs.Keys.Union(ys.Keys).Order(StringComparer.Ordinal))
                if (xs.GetValueOrDefault(k) != ys.GetValueOrDefault(k))
                    return $"The movement setup's file {k} has different contents in the two results";
            return null;
        }
        static string? ShapeChange(AccessConfigurationIdentity x, AccessConfigurationIdentity y)
        {
            var ys = y.Shapes.GroupBy(s => s.Path).ToDictionary(g => g.Key, g => g.First());
            foreach (var s in x.Shapes.OrderBy(s => s.Path, StringComparer.Ordinal))
            {
                if (!ys.TryGetValue(s.Path, out var o)) continue;
                if (!string.Equals(s.Provider, o.Provider, StringComparison.Ordinal))
                    return $"The shape {s.Path} was read from {s.Provider} in the first result and from {o.Provider} in the second";
                if (!string.Equals(s.ContentSha256, o.ContentSha256, StringComparison.OrdinalIgnoreCase))
                    return $"The shape {s.Path} has different contents in the two results";
            }
            return null;
        }
    }
}

/// <summary>The kind of a lost connection: a navmesh edge between two triangles of one navmesh, an obstacle (a placed
/// reference) on a transition, or a link one navmesh stores to a triangle of another.</summary>
public enum AccessConnectionKind { NavmeshEdge, Obstacle, NavmeshLink }

/// <summary>A move from one face to the next that a lost connection breaks: the space it lies in (a navmesh record's FormKey,
/// or the player grid of a cell, "player-grid:&lt;cell&gt;"), the face it leaves and the face it enters (a triangle index or
/// a grid cell), and whether the break holds in that direction only (a ledge, a one-way door) or both ways.</summary>
public sealed record AccessTransition(string Space, string From, string To, bool Directed);

/// <summary>One lost connection, the thing a saved access proof and another check's row must name alike for the join to
/// host one by the other (plan 2.9 "The join" (b)). A navmesh edge keeps the record, its two adjacent triangles (the
/// transition), the exact end points and, where the break is directional, the direction; an obstacle keeps the reference
/// and the transition it blocks, so one long wall beside two unrelated routes gives two keys.</summary>
public sealed record AccessConnection(AccessConnectionKind Kind, string Record, AccessTransition Transition, Vector3? A = null, Vector3? B = null)
{
    /// <summary>The key: every field length-prefixed, floats written exactly (round-trip), so no two connections share one, and
    /// one connection named from either side has one key: an undirected transition writes its two faces in ordinal order
    /// and an edge its two end points in ordinal order; a directed one keeps its faces as given.</summary>
    public string Key
    {
        get
        {
            var sb = new StringBuilder(Kind switch { AccessConnectionKind.NavmeshEdge => "navmesh-edge", AccessConnectionKind.NavmeshLink => "navmesh-link", _ => "obstacle" });
            void F(string v) => sb.Append('|').Append(v.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(v);
            string from = Transition.From, to = Transition.To;
            if (!Transition.Directed && string.CompareOrdinal(from, to) > 0) (from, to) = (to, from);
            // a plugin name in a link is one name in any letter case, as the navmesh check reads it
            string Of(string record) => Kind == AccessConnectionKind.NavmeshLink ? record.ToLowerInvariant() : record;
            F(Of(Record)); F(Of(Transition.Space)); F(from); F(to); F(Transition.Directed ? "directed" : "both");
            if (A is { } a && B is { } b)
            {
                string pa = P(a), pb = P(b);
                if (string.CompareOrdinal(pa, pb) > 0) (pa, pb) = (pb, pa);
                F(pa); F(pb);
            }
            return sb.ToString();
        }
    }

    // a coordinate of -0 is the same place as 0, and Same compares them equal, so the key writes both as 0
    static string P(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"{v.X + 0f:R},{v.Y + 0f:R},{v.Z + 0f:R}");

    static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    /// <summary>The connection's own problem, or null.</summary>
    public string? Problem() =>
        !Enum.IsDefined(Kind) ? $"A lost connection has a kind ({(int)Kind}) that does not exist."
        : string.IsNullOrWhiteSpace(Record) || string.IsNullOrWhiteSpace(Transition.Space) || string.IsNullOrWhiteSpace(Transition.From) || string.IsNullOrWhiteSpace(Transition.To)
            ? "A lost connection names no record or no transition."
        : Kind == AccessConnectionKind.NavmeshEdge && (A is null || B is null) ? "A lost navmesh edge needs its two end points."
        : Kind == AccessConnectionKind.NavmeshEdge && (!Finite(A!.Value) || !Finite(B!.Value)) ? "A lost navmesh edge has an end point that is not a finite number."
        : Kind == AccessConnectionKind.NavmeshEdge && A == B ? "A lost navmesh edge has its two end points at one place, so it is no edge."
        : Kind == AccessConnectionKind.NavmeshLink && (A is not null || B is not null || !Transition.Directed) ? "A navmesh link is named by its two navmeshes and the triangles it joins, from the navmesh that stores it."
        : Kind == AccessConnectionKind.Obstacle && (A is not null || B is not null) ? "An obstacle is named by its reference and transition, not by points."
        : null;

    /// <summary>Whether <paramref name="other"/> names this same connection: the same kind, record and space; the same faces
    /// (in either order unless both are directed, then in the same order); for an edge, the same two end points exactly; for a
    /// link, the same triangle it leads to and, where both name it, the same triangle it leaves.</summary>
    public bool Same(AccessConnection other)
    {
        if (Kind != other.Kind) return false;
        if (Kind == AccessConnectionKind.NavmeshLink)
            return string.Equals(Record, other.Record, StringComparison.OrdinalIgnoreCase) && string.Equals(Transition.Space, other.Transition.Space, StringComparison.OrdinalIgnoreCase)
                && Transition.To == other.Transition.To
                && (Transition.From == other.Transition.From || Transition.From == AccessConnections.TriangleNotNamed || other.Transition.From == AccessConnections.TriangleNotNamed);
        if (Record != other.Record || Transition.Space != other.Transition.Space) return false;
        if (Transition.Directed != other.Transition.Directed) return false;
        bool sameWay = Transition.From == other.Transition.From && Transition.To == other.Transition.To;
        bool otherWay = Transition.From == other.Transition.To && Transition.To == other.Transition.From;
        if (Transition.Directed ? !sameWay : !(sameWay || otherWay)) return false;
        if (Kind == AccessConnectionKind.NavmeshEdge)
            return A == other.A && B == other.B || A == other.B && B == other.A;
        return true;
    }
}

public static class AccessConnections
{
    /// <summary>The key of a lost navmesh edge between two triangles of <paramref name="navmesh"/>.</summary>
    public static AccessConnection NavmeshEdge(string navmesh, int fromTriangle, int toTriangle, Vector3 a, Vector3 b, bool directed = false) =>
        new(AccessConnectionKind.NavmeshEdge, navmesh, new AccessTransition(navmesh,
            fromTriangle.ToString(CultureInfo.InvariantCulture), toTriangle.ToString(CultureInfo.InvariantCulture), directed), a, b);

    /// <summary>Stands for the triangle a link leaves where the check that reports it saved none.</summary>
    public const string TriangleNotNamed = "not named";

    /// <summary>The key of a broken link from <paramref name="navmesh"/> to <paramref name="triangle"/> of <paramref name="target"/>,
    /// as the load order with the clash stores it: the parts by which the navmesh check names one broken link.
    /// <paramref name="fromTriangle"/>: the triangle of <paramref name="navmesh"/> that holds it, or null where it is not saved.</summary>
    public static AccessConnection NavmeshLink(string navmesh, string target, int triangle, int? fromTriangle = null) =>
        new(AccessConnectionKind.NavmeshLink, navmesh, new AccessTransition(target,
            fromTriangle?.ToString(CultureInfo.InvariantCulture) ?? TriangleNotNamed, triangle.ToString(CultureInfo.InvariantCulture), true));

    /// <summary>The key of an obstacle: the placed reference and the transition it blocks.</summary>
    public static AccessConnection Obstacle(string reference, AccessTransition blocks) => new(AccessConnectionKind.Obstacle, reference, blocks);

    /// <summary>The resolver contract: another check's row names a connection; it hosts a finding only when that connection
    /// is the same as exactly one of the lost connections the finding's saved proof restores. Returns that one, or the reason
    /// in one sentence (it names nothing, it is malformed, or it fits more than one).</summary>
    public static (AccessConnection? Match, string? Problem) Resolve(AccessConnection named, IReadOnlyList<AccessConnection> lost)
    {
        if (named.Problem() is { } p) return (null, p);
        var hits = lost.Where(l => l.Problem() is null && l.Same(named)).ToList();
        return hits.Count switch
        {
            1 => (hits[0], null),
            0 => (null, "The other check's row names a connection that none of this finding's lost connections is, so it does not host the finding."),
            _ => (null, $"The other check's row names a connection that fits {hits.Count} lost connections, so it cannot host the finding."),
        };
    }
}
