using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using SkyWright.RunLog;

namespace Workbench;

/// <summary>A check in words: its title (what it looks for, for a lay modder) and its one-line description. The one
/// owner of both; every place the app names a check reads <see cref="Of"/>. A check with no title of its own reads as its
/// id in words ("Loadability: Masters and Order").</summary>
internal static class ProbeNames
{
    /// <summary>Each check's title, short and plain (the owner's list, decisions rows 185, 186 and 193): no word a lay modder
    /// would have to look up. Ids do not change.</summary>
    internal static string? Title(string id) => id switch
    {
        "loadability.masters-and-order" => "Missing masters and load order",
        "geometry.placement-contact" => "Floating or sunken objects",
        "geometry.navmesh-ownership" => "Lost navmesh edits",
        "geometry.object-overlap" => "Overlapping objects",
        "environment.land-seams" => "Gaps in the landscape",
        "environment.water-boundaries" => "Mismatched water levels",
        "geometry.fixture-empty-space" => "Orphaned objects",
        "geometry.bos-overlay" => "Base Object Swapper swaps",
        "geometry.route-cut" => "Blocked NPC paths",
        "functional.quest-alias-split" => "Quest markers and objects",
        "state.switch-census" => "Objects that switch on and off",
        "state.conditional-geometry" => "Clashes after a switch",
        "records.contested-fields" => "Reverted record changes",
        "records.cell-attributes" => "Reverted cell settings",
        "geometry.declared-dependencies" => "Linked objects moved apart",
        "environment.lighting" => "Orphaned or blocked lights",
        "loadability.dangling-references" => "References to missing records",
        "loadability.missing-assets" => "Files hidden by another mod",
        "records.registration-and-dialogue" => "Undone list, quest and dialogue changes",
        "geometry.stranded-object" => "Unreachable objects",
        "geometry.load-door" => "Broken load doors",
        "environment.occlusion" => "Wrongly hidden objects (experimental)",
        "geometry.terrain-support" => "Objects on reshaped ground",
        "functional.linked-dependencies" => "Links outside the mod's cells",
        // the checks no scan runs (worked out from others, done by hand, or not built), titled the same way
        "functional.collective-route-connectivity" => "Pathing impediments",
        "environment.generated-output-regeneration" => "Generated files to rebuild",
        "patch.order-evaluation" => "Which load order passes",
        "patch.candidate-qualification" => "Which fixes were tried",
        "runtime.crash-performance-appearance" => "Crashes, stutter and looks in game",
        _ => null,
    };

    static readonly HashSet<string> Small = new(StringComparer.Ordinal) { "and", "or", "of", "the", "to", "in", "on", "for", "a", "an", "by", "at" };
    static readonly Dictionary<string, string> Upper = new(StringComparer.OrdinalIgnoreCase) { ["bos"] = "BOS", ["npc"] = "NPC", ["lod"] = "LOD", ["mcp"] = "MCP", ["skse"] = "SKSE", ["fomod"] = "FOMOD" };

    internal static string Family(string id) => Word(id.Split('.')[0], first: true);

    /// <summary>Why a check of this registry kind is not a probe the launcher runs, in plain words.</summary>
    internal static string NotAProbe(string kind) => kind switch
    {
        "derived" => "is worked out from the other checks' results",
        "manual" => "is a step done by hand",
        _ => "is not built yet",
    };

    /// <summary>Why no scan runs a check the registry holds back, in one plain phrase for Details ("Title (why)"); null for a
    /// check with no reason written here, which Details then leaves out. A check that is not a probe at all says
    /// <see cref="NotAProbe"/> instead.</summary>
    internal static string? HeldWhy(string id) => id switch
    {
        "loadability.dangling-references" or "loadability.missing-assets" or "records.registration-and-dialogue"
            => "held back until it has found a real clash between two mods",
        "geometry.stranded-object" => "held back until one of its results has been confirmed in the game",
        "geometry.load-door" => "held back until how characters arrive through a door has been confirmed in the game",
        "environment.occlusion" => "experimental: held back until it has been tested in the game and on load orders it was not built with; you can try it on its own",
        _ => null,
    };

    /// <summary>What a probe looks for, in game terms, for the Start tab's tiles; empty when none is written.</summary>
    internal static string Says(string id) => id switch
    {
        "loadability.masters-and-order" => "Every master is present and the load order is one the game will load.",
        "loadability.dangling-references" => "Records that use a record of another mod which the installed version of that mod does not have.",
        "loadability.missing-assets" => "Files a mod's records use that the game cannot find because another mod's archive of the same name wins.",
        "records.contested-fields" => "Changes one mod made to a record that a later mod, not made with it, puts back or changes again.",
        "records.registration-and-dialogue" => "Items one mod added to a form list, and quest, dialogue, location and package changes, that a later mod, not made with it, undoes.",
        "records.cell-attributes" => "Cell settings one mod changed, such as lighting or water height, that a later mod, not made with it, puts back or changes again.",
        "geometry.navmesh-ownership" => "Navmesh edits a later plugin throws away, and broken links in the navmesh that wins.",
        "geometry.object-overlap" => "Objects one mod placed or moved into another mod's objects.",
        "geometry.placement-contact" => "Objects left floating, or sunk, after a later plugin moved what they sat on.",
        "environment.lighting" => "Lights left glowing where the lamp or torch they belong to is gone, shut behind another mod's wall, or lighting nothing.",
        "environment.occlusion" => "An experimental search for objects that occlusion planes may hide while they should be visible; game behavior is not confirmed.",
        "geometry.fixture-empty-space" => "Objects left hanging in empty air after another mod removed the room around them.",
        "geometry.stranded-object" => "Objects left out of reach after another mod moved the walkable ground away from them.",
        "geometry.load-door" => "Load doors whose partner no longer leads back as it did before; arrival safety and characters walking on remain unconfirmed.",
        "geometry.declared-dependencies" => "Objects tied to another object (enable parent, linked reference, activate parent) that a later plugin moved apart.",
        "geometry.bos-overlay" => "Which objects the game really shows once Base Object Swapper's _SWAP.ini files apply.",
        "geometry.route-cut" => "Objects placed across a path NPCs walk.",
        "functional.quest-alias-split" => "Quest characters and objects meant to be together that the winning load order puts apart.",
        "functional.linked-dependencies" => "Where the mod leads outside its own cells: door destinations, neighbouring cells and links out.",
        "geometry.terrain-support" => "Objects left floating or buried after another mod reshaped the ground under them.",
        "state.switch-census" => "Enable markers that switch groups of objects on and off: what they switch and what flips them.",
        "state.conditional-geometry" => "Overlaps, gaps and blocked paths that appear only once an enable marker switches objects on or off.",
        "environment.water-boundaries" => "Neighbouring cells whose water heights or types disagree.",
        "environment.land-seams" => "Neighbouring cells whose landscape edges no longer meet.",
        _ => "",
    };

    /// <summary>What a check could not judge, in the modder's words: one of the scan's unjudged populations (the
    /// disposition's <c>unjudgeablePopulations</c>, each check's own name for what it counts) as a plural noun and what could
    /// not be judged about them, true for every reason the check counts under it (the reasons are the keys of each row's
    /// <c>unjudgeable</c>, read from the real two-mod scan, fixtures/dispositions/two-mod-lab-scan.json); null for a
    /// population with no plain name here.</summary>
    internal static string? Population(string key) => key switch
    {
        // NoGeometry, InvalidTransform, DegenerateTransform
        "candidate refs" => "placed objects whose shape or placement it could not measure",
        // missing_asset, partial_geometry, missing_vertices
        "base records (strict render geometry)" => "object models it could not read whole (a mesh missing or partly unreadable)",
        // MeshQueryUnknown
        "cross-responsible actual-shape queries" => "pairs of objects whose exact shapes it could not compare",
        // NonPositionalArm, MultiPlacementUniqueActor, NoAuthoringView, NoWinningPlacement
        "quest aliases (positional resolution)" => "quest roles it could not tie to one place",
        // UnreadableLand, DeclaresNoHeights
        "exterior cells with a LAND" => "landscape cells with no heights it could read",
        // Undecodable, DeclaresNoHeights
        "edge-adjacent pairs" => "pairs of neighbouring landscape cells without heights it could read, so it could not tell whether their edges meet",
        // CannotTell, NoAuthoredGround, NoLand
        "navmesh vertices on LAND (ground)" => "navmesh points it could not tie to the ground under them",
        // NoBox (29 in the real scan), MarkerPrimitive, PlacedTrap, EffectVolume, TypeOutsideRoles, OverSizeCap
        "changed references with a box" => "switched objects it does not measure for overlaps, such as markers, traps and effect volumes, or ones with no size",
        // ActorOffNavmesh, ActorInSolid, ActorFloating, ActorBuried, ActorUnmeasured
        "changed placed actors" => "switched characters whose standing place it could not judge (off the navmesh, inside, above or below an object, or not measured)",
        // ActualSurfacePredicateUnavailable
        "state-overlap changed obstructing references" => "switched objects that may be in the way, whose actual surface it could not test",
        // NoNavmesh, NoGeometry, Unjudged; NavcutUnder, NavcutBeside, NavcutStraddles, NavcutUnreadable, NavcutOverCutNear, NavcutNotModelled, ShapeUnread, ShapeTooLarge, ModelNotFound (under, beside or across a navcut box, over-cut ground or a navcut sphere near it, or its shape unread); each worded by CheckCoverage.KeyWords
        "route obstacles" => "objects near NPC paths it could not test for blocking them",
        // Unmeasured
        "contact pairs" => "pairs of touching objects whose contact it could not measure",
        // not-loaded-by-this-arm
        "target footprints" => "plugins this load order does not load, so they were not checked there",
        // a field the plugins a version was built on hold differently (counted per field)
        "versions of contested cells that do not win (one plugin's copy of one cell)" => "fields in losing plugins' copies of contested cells, left unjudged because it does not guess which plugins a copy was built on",
        // the same, and a read marked incomplete
        "versions of contested records other than cells that do not win (one plugin's copy of one record)" => "fields in losing plugins' copies of contested records, left unjudged because it does not guess which plugins a copy was built on or could not read the copy whole",
        _ => null,
    };

    /// <summary>The same for one check's population: runcontrol names a population "rows" for every check whose numbers it
    /// reads from the registry's adapter.result (Validator.cs), so what such a population holds is the check's own (its
    /// adapter's unjudgeable count, read from its program); null for a check with no plain words here.</summary>
    internal static string? Population(string key, string check) => key == "rows"
        ? check switch
        {
            // depprobe's verdicts.Unjudgeable (DetectorModel: an end the player, deleted, not placeable, its authoring view
            // missing, or its enable state unresolved)
            "geometry.declared-dependencies" => "links between placed objects it could not judge, such as a link whose object is deleted or has no place or state it can read",
            // blockprobe's "navmesh triangles that could not be judged (inset consumed them)"
            "geometry.route-cut" => "navmesh triangles near objects that were too small for it to test",
            _ => null,
        }
        : Population(key);

    internal static string Of(string id)
    {
        if (Title(id) is { } title) return title;
        var dot = id.IndexOf('.');
        if (dot < 0) return Words(id);
        return $"{Family(id)}: {Words(id[(dot + 1)..])}";
    }

    static string Words(string s)
    {
        var parts = s.Split('-', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", parts.Select((p, i) => Word(p, i == 0)));
    }

    static string Word(string w, bool first)
    {
        if (Upper.TryGetValue(w, out var u)) return u;
        if (!first && Small.Contains(w)) return w;
        return w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w[1..];
    }
}

/// <summary>How a check ended without a result, said to the modder: its kind, the few words its tube shows (they also
/// follow a count on the finished line: "2 checks ended with an error"), and one sentence on what happened and what to try
/// (its tooltip and Details).</summary>
internal sealed record CheckEnd(string Kind, string Word, string Sentence);

/// <summary>The one home of what the page says about a check that ended without a result, keyed by the scan's own reason:
/// the ledger status runcontrol writes for the check (<c>failed</c>, <c>rejected(cause)</c>, <c>blocked(reason)</c>, …) or
/// the page's own two (<see cref="Crashed"/>: its program's process is gone with its record open; <see cref="NotReached"/>:
/// the scan ended with no row for it). runcontrol's own sentence is never shown; a reason with no kind here shows the
/// scan's raw reason after a plain lead-in, and a test reads every reason runcontrol's source writes, so none falls to it.</summary>
internal static class CheckEnds
{
    internal const string Crashed = "crashed", NotReached = "not-reached", ScanEnded = "scan-ended";

    /// <summary>Which of the two load orders a scan compares a reason is on (<see cref="For"/>'s side): the modder's load
    /// order without the ticked mods (the plan's baseline arm) or with them.</summary>
    internal const string Without = "without", With = "with";

    /// <summary>Each reason the scan writes, by its kind. <c>blocked(prerequisite:ID)</c> is keyed without its ID.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Kinds = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // the check's program ended badly, or what it wrote could not be taken as a result
        ["failed"] = "error", ["rejected(exit-nonzero)"] = "error", ["rejected(output-missing)"] = "error", ["rejected(completion-missing)"] = "error",
        ["rejected(coverage-missing)"] = "error",
        // the program refused what it was given (a refusal marker in its log), or refused the load order itself, which the
        // game would not load as written (Validator.cs)
        ["rejected(refused)"] = "refused", ["rejected(illegal-configuration)"] = "load-order",
        ["rejected(wrong-targets)"] = "error", ["rejected(wrong-check)"] = "error", ["rejected(duplicate-receipt)"] = "error",
        ["rejected(occlusion-contract)"] = "error", ["rejected(occlusion-exit)"] = "error",
        // a continued search that stopped before it had its earlier results back (Validator.cs, occlprobe's exit 4), where
        // the scan had no earlier result of it to keep as the check's own (Executor.Finish keeps one when it has it)
        ["rejected(occlusion-stopped-kept)"] = "occlusion-stopped",
        // a continued search that refused its earlier results because they belong to other inputs (Validator.cs,
        // occlprobe's exit 6: the load order, the mods or SkyWright itself changed since they were made)
        ["rejected(occlusion-inputs-changed)"] = "occlusion-changed",
        [Crashed] = Crashed,
        // the scan itself ended around it
        ["interrupted"] = ScanEnded, ["running"] = ScanEnded, [ScanEnded] = ScanEnded, ["planned"] = NotReached, [NotReached] = NotReached,
        // an earlier check must pass first
        ["blocked(prerequisite)"] = "prerequisite", ["blocked(no-switch-map)"] = "prerequisite", ["blocked(census-unreadable)"] = "census-unreadable",
        // one of the two runs it compares has no result
        ["blocked(no-baseline-measurement)"] = "other-side", ["blocked(no-reverse-measurement)"] = "other-side", ["blocked(baseline-not-accepted)"] = "other-side",
        ["blocked(arm-not-accepted)"] = "other-side", ["blocked(reverse-not-accepted)"] = "other-side",
        // SkyWright's own folder
        ["blocked(tool-missing)"] = "missing-program", ["blocked(no-states-file-flag)"] = "setup-fault",
        ["rejected(schema-unsupported)"] = "version", ["rejected(identity-missing)"] = "version",
        // the mods' files
        ["blocked(payload-missing)"] = "input-missing", ["blocked(no-target)"] = "no-plugin",
        // it judged nothing of what it read: "judged 0 with N unjudgeable" (Validator.NothingAssessed, NoneJudgedSomeNot)
        ["rejected(extraction-failed)"] = "judged-nothing",
        // the load order or an input changed while the scan ran
        ["blocked(candidate-missing)"] = "input-changed", ["blocked(candidate-changed)"] = "input-changed", ["blocked(population-changed)"] = "input-changed",
        ["blocked(primitive-table-changed)"] = "input-changed", ["rejected(output-stale)"] = "input-changed",
        // SkyWright's own program is not the build the plan recorded (Executor.cs, ToolPreflight.cs)
        ["rejected(tool-changed)"] = "program-changed",
        ["rejected(pair-results-changed)"] = "input-changed", ["rejected(population-mismatch)"] = "input-changed", ["rejected(mixed-snapshot)"] = "input-changed",
        ["rejected(identity-mismatch)"] = "input-changed", ["refused-reuse"] = "input-changed", ["invalidated"] = "input-changed",
        // the process could not be watched
        ["blocked(uncontained)"] = "could-not-start",
        // the time limit
        ["stopped(deadline)"] = "time", ["skipped-budget"] = "time-before",
        // the modder's Stop on this one check (runcontrol's Executor.RunChild, StopMarks)
        ["rejected(stopped-by-you)"] = "stopped-by-you",
        // a check this SkyWright cannot run in a scan
        ["unsupported"] = "not-built", ["manual"] = "manual",
        // continuing the search for wrongly hidden objects
        ["blocked(occlusion-finished)"] = "occlusion-finished", ["blocked(occlusion-selection)"] = "occlusion-selection",
        ["blocked(occlusion-options)"] = "occlusion-continue", ["blocked(occlusion-continuation)"] = "occlusion-continue",
    };

    /// <summary>The key a reason is found under: <c>blocked(prerequisite:ID)</c> without its ID, <c>refused-reuse(…)</c> and
    /// <c>invalidated(…)</c> by their family.</summary>
    internal static string Key(string reason) =>
        reason.StartsWith("blocked(prerequisite:", StringComparison.Ordinal) ? "blocked(prerequisite)"
        : reason.StartsWith("refused-reuse(", StringComparison.Ordinal) ? "refused-reuse"
        : reason.StartsWith("invalidated(", StringComparison.Ordinal) ? "invalidated"
        : reason;

    /// <summary>Whether the page has its own sentence for <paramref name="reason"/>.</summary>
    internal static bool Knows(string reason) => Kinds.ContainsKey(Key(reason));

    /// <summary>The check a reason names as the one that must pass first: <c>blocked(prerequisite:ID)</c>'s ID, the switch
    /// census for the reasons that need its map; null for any other reason.</summary>
    internal static string? First(string reason) =>
        reason.StartsWith("blocked(prerequisite:", StringComparison.Ordinal) && reason.EndsWith(')') ? reason["blocked(prerequisite:".Length..^1]
        : reason is "blocked(no-switch-map)" or "blocked(census-unreadable)" ? "state.switch-census" : null;

    /// <summary>How sure the page is that this reason is where the trouble began: a run with no result because its other
    /// half has none says less than the other half's own reason.</summary>
    internal static int Rank(string reason) => Kinds.GetValueOrDefault(Key(reason)) == "other-side" ? 1 : 0;

    /// <summary>The plugin named by lighting's refusal that its header could not be read (runcontrol's sentence,
    /// LightingArrangements.Lists, read only to tell this failure from a refusal by design); null for any other note.</summary>
    internal static string? UnreadableHeader(string? note) =>
        note is not null && System.Text.RegularExpressions.Regex.Match(note, @"^The header of (.+?) could not be read") is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>The page's words on check <paramref name="title"/> ending with <paramref name="reason"/>. <paramref name="plugin"/>:
    /// the plugin whose header could not be read (<see cref="UnreadableHeader"/>), which makes it that failure.
    /// <paramref name="side"/>: the load order the row is on (<see cref="Without"/> or <see cref="With"/>), null when unknown.</summary>
    internal static CheckEnd For(string reason, string title, string? plugin = null, string? detail = null, string? firstState = null, string? side = null)
    {
        string t = $"\"{title}\"";
        const string Log = "the scan's log (named under Details)";
        string? first = First(reason) is { } f ? $"\"{ProbeNames.Of(f)}\"" : null;
        if (plugin is not null)
            return new("unreadable-plugin", "could not read a plugin",
                $"{t} could not read the header of {plugin}, so it does not know which plugins {plugin} needs. Check that {plugin} is a working plugin (it opens in xEdit), then check again.");
        string kind = Kinds.GetValueOrDefault(Key(reason)) ?? "";
        // one reason, several happenings: the ledger row's own detail (runcontrol's sentence, read here only to tell them
        // apart, by the anchors a test finds in runcontrol's source) says which, and each has its own sentence; a detail that
        // matches none gets the reason's base sentence, which claims only what the reason itself establishes, and the scan's
        // own words
        string d = detail ?? "";
        string own = Own(d);
        if (kind == "version" && d.StartsWith(NoVerdictAnchor, StringComparison.Ordinal))
            return new("no-verdict", "gave no verdict", $"{t} compared your load order with and without the ticked mods, but the comparison gave no verdict, so it has no result. Try \"Run only this check\"; if it happens again, send {Log}.");
        if (kind == "time-before" && d.Contains(HeldBackAnchor, StringComparison.Ordinal))
            return new("held-back", "was held back", $"{t} was held back by a limit on how many load orders the scan tries, so it has no result. Check again without that limit.");
        if (kind == "time-before" && !d.StartsWith(BudgetAnchor, StringComparison.Ordinal))
            return new("not-started", "was not started", $"The scan did not start {t}, so it has no result.{own} Check again; if it happens again, send {Log}.");
        if (kind == "not-built" && d.Contains(OlderPlanAnchor, StringComparison.Ordinal))
            return new("older-plan", "planned by another version", $"The scan's plan was made by another version of SkyWright and gives {t} a step this version does not run, so it has no result. Check again, so this version plans the scan itself.");
        if (kind == "not-built" && d.StartsWith(NotForSetupAnchor, StringComparison.Ordinal))
            return new("not-for-setup", "cannot measure this setup", $"{t} cannot measure one of the load orders this scan compares, so it has no result. Nothing needs fixing; switch it off if you do not want it in the scan.");
        // a registry check with a reason of its own (unsupportedReason, a sentence for the modder: "can only be seen by playing
        // the game", "SkyWright has no check yet for …") is said by that reason; only runcontrol's two internal details say
        // that this version cannot run it
        if (kind == "not-built" && !(d.StartsWith(NoAdapterAnchor, StringComparison.Ordinal) || d.Contains(DerivedAnchor, StringComparison.Ordinal)))
            return new("not-in-scan", "cannot run in a scan", $"{t} cannot run in a scan, so it has no result.{own} Switch it off to leave it out of the scan.");
        if (kind == "version" && d.Length > 0)
            return new("version", "gave an unreadable result", $"{t} wrote its result in a form this SkyWright cannot read, so it has no result; its program may come from a different SkyWright build.{own} Reinstall SkyWright (or rebuild all of it), then check again; if it happens again, send {Log}.");
        return kind switch
        {
            "error" => new("error", "ended with an error", $"{t} ended with an error, so it has no result. Its program stopped with an error or left a result the scan could not accept; its log (Details says where) holds what it printed: try \"Run only this check\", and if it fails again, send that log."),
            "load-order" => LoadOrder(t, Refusal(d), side),
            "refused" => new("refused", "refused what it was given", $"{t} refused what it was given (its log names why, for example a missing master or a plugin it cannot enable), so it has no result. Read the refusal in its log (Details says where), fix what it names, then check again."),
            // on the load order the row is on; what it could not judge may need repairing (a mesh missing, an object placed
            // with invalid numbers), so nothing is said about that; ticking another mod changes what it reads only on the
            // load order with the ticked mods. Nothing is said of Details: its list (Launcher.Unjudged) is the review arm's
            // alone (the load order with the ticked mods) and is made only once the scan has its bundle, which this row
            // cannot tell (review of round 8, must-fix 1)
            "judged-nothing" => new("judged-nothing", "could judge nothing", (Unjudged(d) is { } u
                ? u.Count > 0
                    ? $"On {Setup(side)}, {t} found {u.Count.ToString("N0", CultureInfo.InvariantCulture)} {(u.Population is { } p && ProbeNames.Population(p) is { } words ? words : "things it could not judge")}, and judged none of them, so it has no result."
                    : $"On {Setup(side)}, {t} judged nothing of what it read, so it has no result."
                : $"On {Setup(side)}, {t} judged nothing of what it read, so it has no result.{own}")
                + (side == With ? " Tick a mod with more for this check to judge, or switch this check off." : "")),
            Crashed => new(Crashed, "closed unexpectedly", $"{t} closed unexpectedly while it was running (a crash), so it has no result. Try \"Run only this check\"; if it closes again, send {Log}."),
            ScanEnded => new(ScanEnded, "stopped with the scan", $"The scan ended while {t} was running, so it has no result. Check again; if the scan ends early again, send {Log}."),
            NotReached => new(NotReached, "never started", $"The scan ended before it started {t}, so it has no result. Check again; if it happens again, send {Log}."),
            // how the earlier check ended here (ScanPipeline reads its state): runcontrol blocks on any prerequisite without an
            // accepted result on this load order, whether it failed, was stopped, was switched off or never settled
            "prerequisite" => new("prerequisite", "needed another check to pass", (firstState, first ?? "another check") switch
            {
                ("off", var p) => $"{t} needs {p} to pass first, and {p} is switched off, so {t} did not run. Switch {p} on, then check again.",
                ("stopped", var p) => $"{t} needs {p} to pass first, and {p} was stopped before it had a result, so {t} did not run. Check again and let {p} run to its end.",
                ("failed", var p) => $"{t} needs {p} to pass first, and {p} has no passing result on this load order, so {t} did not run. Deal with how {p} ended (its own line under Details), then check again.",
                (_, var p) => $"{t} needs {p} to have a passing result on this load order first, and it has none, so {t} did not run. Check again; if it happens again, send {Log}.",
            }),
            "census-unreadable" => new("census-unreadable", "could not read another check", $"{t} could not read what {first} found, so it has no result. Check again; if it happens again, send {Log}."),
            "other-side" => new("other-side", "had nothing to compare", $"{t} compares your load order with and without the ticked mods, and one of those two runs has no result, so there is nothing to compare. Try \"Run only this check\"; if it fails again, send {Log}."),
            "missing-program" => new("missing-program", "found no program to run", $"{t} could not run because its program is missing from this SkyWright folder. Reinstall SkyWright (or rebuild it, if you built it yourself), then check again."),
            "setup-fault" => new("setup-fault", "missed a setting", $"{t} could not run because SkyWright's list of checks lacks a setting it needs. Reinstall or update SkyWright, then check again."),
            "version" => new("version", "gave an unreadable result", $"{t} wrote its result in a form this SkyWright cannot read, so it has no result; its program may come from a different SkyWright build. Reinstall SkyWright (or rebuild all of it), then check again; if it happens again, send {Log}."),
            "input-missing" => new("input-missing", "found a file missing", $"{t} could not run because a file the load order lists is missing from the mod folders. Check that the ticked mods are fully installed, then check again."),
            "no-plugin" => new("no-plugin", "found no plugin to read", $"{t} could not run because the ticked mods add no plugin for it to read. Tick a mod with a plugin, or switch this check off."),
            "input-changed" => new("input-changed", "ran while files changed", $"{t} has no result because the load order or a file it reads changed while the scan ran. Check again once no mod is being installed or changed."),
            "program-changed" => new("program-changed", "ran while SkyWright changed", $"{t} has no result because one of SkyWright's own programs changed while the scan ran (its files were replaced, for example by a rebuild or an update). Check again once SkyWright is not being changed."),
            "could-not-start" => new("could-not-start", "could not be started", $"{t} could not be started, because Windows would not let SkyWright watch over its program. Check again; if it happens again, send {Log}."),
            "time" => new("time", "ran out of time", $"{t} was stopped when the scan reached its time limit, so it has no result. Try \"Run only this check\", so it has the scan's whole time to itself."),
            "stopped-by-you" => new("stopped-by-you", "stopped by you", $"You stopped {t} while it ran, so it has no result. Try \"Run only this check\" to run it again."),
            "time-before" => new("time-before", "ran out of time", $"The scan reached its time limit before {t} could start, so it has no result. Try \"Run only this check\"."),
            "not-built" => new("not-built", "cannot run here yet", $"{t} cannot run in this version of SkyWright yet, so it has no result. Switch it off, or update SkyWright."),
            // what to do is the registry's own sentence for the modder (unsupportedReason), which runcontrol puts in the row's
            // detail; its own fallback is internal, so the page says the general step instead
            "manual" => new("manual", "left to be done by hand", $"{t} is a step you do yourself, so a scan gives it no result. "
                + (d.Length > 0 && !d.StartsWith(ManualFallbackAnchor, StringComparison.Ordinal) ? char.ToUpperInvariant(d[0]) + d[1..].TrimEnd('.') + "."
                   : "Do it yourself when you change your load order, or switch it off to leave it out of the scan.")),
            "occlusion-finished" => new("occlusion-finished", "had already finished", $"{t} had already finished its search in this scan, so there was nothing to continue. To search again, start a new search from Details."),
            "occlusion-stopped" => new("occlusion-stopped", "stopped early", $"{t} stopped before it could go on from what it had found earlier, so it has no result here. Start a new search from Details."),
            "occlusion-changed" => new("occlusion-changed", "could not continue after a change", $"{t} cannot go on from its earlier search, because the load order, the mods or SkyWright itself changed since then; start a new search from Details."),
            "occlusion-selection" => new("occlusion-selection", "had other mods ticked", $"{t} cannot continue this search with other mods ticked than the ones it started with. Tick the same mods, or start a new search from Details."),
            // OcclusionRun.cs: options a search cannot be continued from (SkyWright's own call), or saved files it could not read
            "occlusion-continue" => Key(reason) == "blocked(occlusion-options)"
                ? new("occlusion-continue", "could not continue", $"{t} could not continue its saved search, because SkyWright asked it to with settings a search cannot be continued from (a fault in SkyWright, not in your mods). Start a new search from Details; if it happens again, send {Log}.")
                : new("occlusion-continue", "could not continue", $"{t} could not continue its saved search, because the files the search saved could not be read (they are missing or damaged). Start a new search from Details."),
            _ => new("unknown", "ended without a result", $"{t} ended without a result; the scan's own reason: {reason}."),
        };
    }

    /// <summary>The scan's own words on a row (its detail) after a base sentence: empty when it has none.</summary>
    static string Own(string d) => d.Length == 0 ? "" : $" The scan's own words: \"{d}\"" + (".!?…".Contains(d[^1]) ? "" : ".");

    // runcontrol's details that choose a sentence (each found in runcontrol's source by a test, so a reworded detail turns
    // that test red instead of quietly choosing another sentence)
    internal const string NoVerdictAnchor = "conflictdiff produced no verdict line";          // SweepRows.cs, schema-unsupported
    internal const string HeldBackAnchor = "--max-candidates";                               // EvaluateRun.cs, skipped-budget
    internal const string BudgetAnchor = "this run's budget of ";                            // Executor.BudgetSentence, skipped-budget
    internal const string OlderPlanAnchor = "which this SkyWright does not evaluate";         // EvaluateRun.cs, unsupported
    internal const string NotForSetupAnchor = "this adapter does not accept the ";          // EvaluateRun.cs, unsupported
    internal const string NoAdapterAnchor = "the registry records no CLI adapter for this check";   // EvaluateRun.cs, unsupported
    internal const string DerivedAnchor = "is not one this controller computes";             // DerivedRows.cs, unsupported
    internal const string ManualFallbackAnchor = "this check is completed by";               // EvaluateRun.cs, manual
    internal const string PopulationAnchor = "population '", AdapterUnjudgedAnchor = "adapter.result judged 0 with ", UnjudgeableAnchor = " unjudgeable";   // Validator.cs, extraction-failed

    /// <summary>Every piece of runcontrol's text the page matches to choose a sentence.</summary>
    internal static readonly string[] Anchors =
    {
        NoVerdictAnchor, HeldBackAnchor, BudgetAnchor, OlderPlanAnchor, NotForSetupAnchor, NoAdapterAnchor, DerivedAnchor, ManualFallbackAnchor,
        PopulationAnchor, AdapterUnjudgedAnchor, UnjudgeableAnchor, RefusalAnchor, MissingMasterMark, CannotEnableMark, ProfileMismatchMark,
    };

    /// <summary>The load order a row is on, in the modder's words.</summary>
    static string Setup(string? side) => side switch
    {
        Without => "your load order without the ticked mods",
        With => "your load order with the ticked mods",
        _ => "this load order",
    };

    /// <summary>The refusal markers runcontrol's Validator looks for at the start of a log line (Validator.RefusedRe), as the
    /// order readers print them (OrderMasters.Sentence, HarnessOrderCli.EnableRefusal and ProfileMismatch).</summary>
    internal const string MissingMasterMark = "MISSING MASTER", CannotEnableMark = "CANNOT ENABLE", ProfileMismatchMark = "PROFILE MISMATCH";

    /// <summary>Where runcontrol's detail on rejected(illegal-configuration) quotes the check's refusal line (Validator.cs).</summary>
    internal const string RefusalAnchor = "the child's refusal: ";

    /// <summary>rejected(illegal-configuration): the check refused the load order itself (exit 2, a refusal marker, no
    /// output; Validator.cs), which covers a missing master, a plugin it could not switch on, a load order made on another
    /// profile and any other refusal. Said by the check's own refusal line (<paramref name="line"/>, from the row's detail)
    /// and on which load order; that the game would not load it is said only for a missing master.</summary>
    static CheckEnd LoadOrder(string t, string? line, string? side)
    {
        const string Word = "refused the load order", Rest = "its log (Details says where) holds the rest.";
        string s = Setup(side);
        string own = line is null ? "" : $" Its own words: \"{line}\"" + (line.Length > 0 && ".!?…".Contains(line[^1]) ? "" : ".");
        if (line is not null && line.Contains(ProfileMismatchMark, StringComparison.Ordinal))
            return new("load-order", Word, $"{t} was given a load order that does not say it was built on the Mod Organizer 2 profile this scan reads, so it has no result.{own} This comes from how the scan was set up, not from your mods: check again, and if it happens again, send its log (Details says where).");
        if (line is not null && line.Contains(CannotEnableMark, StringComparison.Ordinal))
            return new("load-order", Word, $"{t} could not set up {s}, because a plugin it was to switch on is not installed or has no place in your load order, so it has no result.{own} Install the mod that provides that plugin, or switch it on once in Mod Organizer 2 so your load order lists it, then check again; {Rest}");
        if (line is not null && line.Contains(MissingMasterMark, StringComparison.Ordinal))
            return new("load-order", Word, $"{t} found that the game would not load {s} as written, because a plugin in it needs a master that is not loaded, so it has no result.{own} "
                + (side == Without ? "If the master it names comes with a ticked mod, a plugin you did not tick needs that mod: tick that plugin's mod too, or fix what it names in your load order, then check again; "
                                   : "Fix that in your load order, then check again; ") + Rest);
        return new("load-order", Word, $"{t} refused {s}, so it has no result.{own} Its log (Details says where) says why: fix what it names, then check again.");
    }

    /// <summary>The check's own refusal line that runcontrol's detail on rejected(illegal-configuration) quotes after
    /// <see cref="RefusalAnchor"/> (Python's repr of the line's first 300 characters, Validator.cs), unquoted; "…" ends a
    /// line cut there; null when the detail quotes none.</summary>
    internal static string? Refusal(string? detail)
    {
        int at = detail?.IndexOf(RefusalAnchor, StringComparison.Ordinal) ?? -1;
        if (at < 0) return null;
        var q = detail![(at + RefusalAnchor.Length)..];
        if (q.Length < 2 || q[0] is not ('\'' or '"') || q[^1] != q[0]) return null;
        var sb = new System.Text.StringBuilder();
        for (int i = 1; i < q.Length - 1; i++)
        {
            char c = q[i];
            if (c != '\\' || i + 1 >= q.Length - 1) { sb.Append(c); continue; }
            char e = q[++i];
            int hex = e switch { 'x' => 2, 'u' => 4, 'U' => 8, _ => 0 };
            if (hex > 0 && i + hex < q.Length - 1 && int.TryParse(q.AsSpan(i + 1, hex), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var cp))
            {
                sb.Append(cp is >= 0x20 and not 0x7F and <= 0x10FFFF and not (>= 0xD800 and <= 0xDFFF) ? char.ConvertFromUtf32(cp) : " ");
                i += hex;
            }
            else sb.Append(e switch { 't' or 'n' or 'r' => ' ', _ => e });
        }
        var line = sb.ToString().Trim();
        if (line.Length == 0) return null;
        // Validator keeps the line's first 300 characters as Python counts them (code points)
        return line.EnumerateRunes().Count() >= 300 ? line + "…" : line;
    }

    /// <summary>What a check that judged nothing could not judge, from runcontrol's detail on rejected(extraction-failed)
    /// ("population 'P' judged 0 with N unjudgeable…", or "adapter.result judged 0 with N unjudgeable…"): the population's
    /// own name (null in the adapter's form) and N; null when the detail does not say.</summary>
    internal static (string? Population, long Count)? Unjudged(string? detail)
    {
        if (detail is null) return null;
        var R = System.Text.RegularExpressions.Regex.Escape;
        var m = System.Text.RegularExpressions.Regex.Match(detail, $@"^(?:{R(PopulationAnchor)}(?<p>.+?)' judged 0 with |{R(AdapterUnjudgedAnchor)})(?<n>\d+){R(UnjudgeableAnchor)}");
        return m.Success && long.TryParse(m.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            ? (m.Groups["p"].Success ? m.Groups["p"].Value : null, n) : null;
    }
}

/// <summary>One probe's state in the current run, as its own run records report it.</summary>
internal sealed record ProbeProgress(string State, double? Fraction, string Line, string? Eta);

/// <summary>Where the pipeline is, from its own run record: the stage going now (null before the first), its step, the
/// step count, when that stage started, and when the probes' own checks began (null while the run still prepares).</summary>
internal sealed record PipelineAt(string? Stage, int Step, int Steps, DateTimeOffset? StageStarted, DateTimeOffset Started, DateTimeOffset? ChecksStarted)
{
    /// <summary>The stages before the checks: the run is preparing while one of these is going.</summary>
    internal static readonly string[] Preparation = { "census", "prepare", "scope", "plan" };

    internal static string Words(string? stage) => stage switch
    {
        "census" => "reading what the selected mods change",
        "prepare" => "setting up the load orders to compare",
        "scope" => "checking that each load order loads",
        "plan" => "planning the checks",
        "evaluate" => "running the checks",
        "records" or "scenes" => "gathering what the checks found",
        "bundle" => "collecting the results",
        null => "starting",
        _ => stage,
    };

    internal string Line(DateTimeOffset now)
    {
        string prep = ChecksStarted is null ? "preparing the run: " : "";
        string since = StageStarted is { } t ? $", {Clock((now - t).TotalSeconds)}" : "";
        return $"{prep}{Words(Stage)} (step {Step} of {Steps}){since}";
    }

    static string Clock(double seconds) => TimeSpan.FromSeconds(Math.Max(0, Math.Round(seconds))).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);
}

/// <summary>Probe runs read from a pipeline run's own run-log store (<c>SKYWRIGHT_RUNLOG_DIR</c>): each probe opens a run
/// record there with its pid, its stage counters and a remaining estimate (the run-events contract). The workbench reads
/// those records; it never invents a fraction, and a probe that reports no counters is said to report none.</summary>
internal static class ProbeRuns
{
    static IEnumerable<RunRecord> Read(string dir)
    {
        if (!Directory.Exists(dir)) yield break;
        foreach (var f in Directory.EnumerateFiles(dir, "*.json"))
        {
            RunRecord? r = null;
            try { r = JsonSerializer.Deserialize<RunRecord>(File.ReadAllText(f), RunContract.Json); }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }   // a snapshot being replaced is read next tick
            if (r is not null) yield return r;
        }
    }

    /// <summary>The live snapshots of runs of <paramref name="op"/> in this store, newest first.</summary>
    internal static List<RunRecord> Active(string store, string op)
        => Read(Path.Combine(store, "active")).Where(r => string.Equals(r.Op, op, StringComparison.OrdinalIgnoreCase) && r.EndedUtc is null)
                                              .OrderByDescending(r => r.StartedUtc).ToList();

    /// <summary>The finished runs of <paramref name="op"/> in this store's history.</summary>
    internal static List<RunRecord> Finished(string store, string op) => History(Path.Combine(store, "history.jsonl"))
        .Where(r => string.Equals(r.Op, op, StringComparison.OrdinalIgnoreCase)).ToList();

    internal static IEnumerable<RunRecord> History(string path)
    {
        if (!File.Exists(path)) yield break;
        List<string> lines;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs);
            lines = new List<string>();
            while (sr.ReadLine() is { } l) lines.Add(l);
        }
        catch (IOException) { yield break; }
        foreach (var l in lines)
        {
            RunRecord? r = null;
            try { r = JsonSerializer.Deserialize<RunRecord>(l, RunContract.Json); } catch (JsonException) { }
            if (r is not null) yield return r;
        }
    }

    /// <summary>Whether a run's own process is still running (its pid, checked against its recorded start time).</summary>
    internal static bool Alive(RunRecord r)
    {
        if (r.Pid <= 0) return false;
        try
        {
            using var p = Process.GetProcessById(r.Pid);
            return !p.HasExited && (r.ProcessStartUtc is not { } s || Math.Abs((p.StartTime.ToUniversalTime() - s.UtcDateTime).TotalSeconds) <= 2);
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        // a reused process number the app may not open (a system or elevated process): not the probe
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    static string Clock(double seconds) => TimeSpan.FromSeconds(Math.Max(0, Math.Round(seconds))).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);

    /// <summary>The stage the pipeline record <paramref name="p"/> is in and when it started, from its last
    /// "stage NAME started TIME" note (runcontrol's Driver writes it); (null, null) before the first.</summary>
    internal static (string? Stage, DateTimeOffset? Started) StageNote(RunRecord p)
    {
        var last = p.Notes.LastOrDefault(n => n.StartsWith("stage ", StringComparison.Ordinal));
        if (last is null) return (null, null);
        var parts = last.Split(' ');
        DateTimeOffset? at = parts.Length > 3 && DateTimeOffset.TryParse(parts[3], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;
        return (parts.Length > 1 ? parts[1] : null, at);
    }

    /// <summary>The pipeline's place in this store's run, or null when no pipeline record is live.</summary>
    internal static PipelineAt? Pipeline(string store)
    {
        var p = Active(store, "runcontrol-run").FirstOrDefault();
        if (p is null) return null;
        var (stage, at) = StageNote(p);
        var st = p.Stages.FirstOrDefault(s => s.Id == "stages");
        int steps = (int)(st?.Total ?? 0), step = (int)Math.Min((st?.Processed ?? 0) + 1, Math.Max(1, steps));
        return new PipelineAt(stage, step, steps, at, p.StartedUtc, ChecksStart(store));
    }

    /// <summary>When the probes' own checks began in this store: the pipeline's evaluate step (its runner's start); null before.
    /// A probe run before it (the census, the load-order checks, the plan's preflight) is preparation, not a check.</summary>
    internal static DateTimeOffset? ChecksStart(string store) => ChecksStart(Read(Path.Combine(store, "active")).Concat(History(Path.Combine(store, "history.jsonl"))));

    static DateTimeOffset? ChecksStart(IEnumerable<RunRecord> records)
    {
        var starts = records.Where(r => r.Op.StartsWith("runcontrol-evaluate", StringComparison.OrdinalIgnoreCase)).Select(r => r.StartedUtc).ToList();
        return starts.Count == 0 ? null : starts.Min();
    }

    /// <summary>How long earlier runs in these stores took to prepare (from the pipeline's start to its evaluate step), by
    /// their median, and how many runs that is; null when none is recorded.</summary>
    internal static (double Seconds, int Runs)? PreparationGuess(IEnumerable<string> historyFiles)
    {
        var took = new List<double>();
        foreach (var f in historyFiles)
        {
            var all = History(f).ToList();
            var pipe = all.Where(r => r.Op == "runcontrol-run").OrderBy(r => r.StartedUtc).FirstOrDefault();
            if (pipe is null || ChecksStart(all) is not { } c) continue;
            took.Add((c - pipe.StartedUtc).TotalSeconds);
        }
        if (took.Count == 0) return null;
        took.Sort();
        return (took[took.Count / 2], took.Count);
    }

    /// <summary>What the tile shows for a probe: waiting, running with its stage counters and ETA (or "no progress reported"
    /// and the elapsed time), done, failed or aborted.</summary>
    internal static ProbeProgress Of(string? store, string op, bool aborted, bool runEnded, DateTimeOffset now, RunEstimate? first, bool pipelined = false, Func<string, string>? nameOf = null)
    {
        if (store is null) return new("idle", null, "", null);
        // in a pipeline run only the probe's runs from the checks on are this check's; earlier ones were the preparation
        DateTimeOffset? since = pipelined ? ChecksStart(store) : null;
        var pipe = pipelined ? Pipeline(store) : null;
        if (pipelined && since is null && !runEnded && !aborted)
            return new("waiting", null, pipe is null ? "waiting for the run to start" : pipe.Line(now), null);
        bool Ours(RunRecord r) => since is null || r.StartedUtc >= since.Value;
        var live = Active(store, op).Where(Ours).FirstOrDefault();
        var done = Finished(store, op).Where(Ours).ToList();
        string passes = done.Count == 0 ? "" : $"; {Runs(done.Count)} finished";
        if (aborted) return new("aborted", null, (live is null || !Alive(live) ? "aborted" : "aborting") + passes, null);
        if (live is not null)
        {
            double elapsed = (now - live.StartedUtc).TotalSeconds;
            var stage = live.Stages.LastOrDefault(s => s.Id == live.Stage) ?? live.Stages.LastOrDefault();
            if (stage is { Total: > 0 } st)
            {
                double frac = Math.Clamp((double)st.Processed / st.Total.Value, 0, 1);
                var rem = live.Remaining is { HasNumber: true } r ? r : Estimator.Remaining(live, live.ActiveSeconds > 0 ? live.ActiveSeconds : elapsed, now);
                string eta = rem.HasNumber ? $"about {Clock(rem.Seconds!.Value)} left ({Basis(rem.Basis)})" : "no time estimate yet";
                return new("running", frac, $"{st.Title ?? st.Id} {st.Processed}/{st.Total} {st.Unit}; {Clock(elapsed)} elapsed{passes}", eta);
            }
            return new("running", null, $"{stage?.Title ?? stage?.Id ?? "running"}: this check does not report how far it is; {Clock(elapsed)} elapsed{passes}", null);
        }
        // between runs: a probe runs once per mod setup compared, so finished runs are not the end until the whole run ends
        if (done.Count > 0 && !runEnded)
            return new("waiting", null, $"{Runs(done.Count)} finished, {Clock(done.Sum(r => r.WallSeconds))}; it runs again for each mod setup compared", null);
        if (done.Count > 0)
        {
            // the reason is the failed run's own, never the last run's when that one succeeded
            var bad = done.Where(r => r.Outcome != RunOutcome.Ok).OrderBy(r => r.StartedUtc).ToList();
            string time = $"{Runs(done.Count)}, {Clock(done.Sum(r => r.WallSeconds))}";
            if (bad.Count == 0) return new("done", 1, $"done: {time}", null);
            return new("failed", 1, $"{Ended(bad, done.Count)}; {Clock(done.Sum(r => r.WallSeconds))}", null);
        }
        // the scan ended with no run of it: the page's "never started" (CheckEnds.NotReached)
        if (runEnded) return new("not run", null, "never started", null);
        // "waiting its turn" only when another probe really is running ahead of it
        var ahead = since is null ? null : Read(Path.Combine(store, "active"))
            .Where(r => r.EndedUtc is null && r.StartedUtc >= since.Value && !string.Equals(r.Op, op, StringComparison.OrdinalIgnoreCase) && r.Pid > 0 && r.ParentRunId is null && r.Mode != "mcp" && !r.Op.StartsWith("evalrun", StringComparison.OrdinalIgnoreCase) && !r.Op.StartsWith("runcontrol", StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.StartedUtc).FirstOrDefault();
        string guess = first is { HasNumber: true } f ? $"; about {Clock(f.Seconds!.Value)} a run once it starts, judged from {Runs(f.Samples)} before" : "";
        if (!pipelined) return new("waiting", null, "waiting its turn" + guess, null);
        return new("waiting", null, (ahead is not null ? $"waiting its turn: {nameOf?.Invoke(ahead.Op) ?? ahead.Op} is running" : pipe is not null ? pipe.Line(now) : "waiting for the run to reach it") + guess, null);
    }

    static string Runs(int n) => n == 1 ? "1 run" : $"{n} runs";

    /// <summary>How the probe's runs that did not end well ended (its own records, Op = its program), saying only what each
    /// record establishes: RunLog's exit hook records a non-zero exit after the body ran to its end as Refused with
    /// "exit code K", said as its exit code, never as a refusal; a run that failed with its own sentence (RunLog.Fail)
    /// ended with an error; an Interrupted run ended before it recorded how; Partial ended with part of its result; a
    /// Cancelled run was stopped. The last run's words of each kind, when they say more than the exit code.</summary>
    static string Ended(List<RunRecord> bad, int all)
    {
        static string? Code(RunRecord r) =>
            r.Error is { } e && System.Text.RegularExpressions.Regex.Match(e, @"^exit code (-?\d+)$") is { Success: true } m ? m.Groups[1].Value
            : r.ExitCode?.ToString(CultureInfo.InvariantCulture);
        // the words quoted are the last run's of that kind, and say so when there are more (review of round 9, should-fix 2)
        static string Own(List<RunRecord> rs) => rs[^1].Error is { Length: > 0 } e && Code(rs[^1]) is var c && e != $"exit code {c}"
            ? $" ({(rs.Count > 1 ? "the last one's" : "its own")} words: {e})" : "";
        static string And(IReadOnlyList<string> xs) => xs.Count == 1 ? xs[0] : string.Join(", ", xs.Take(xs.Count - 1)) + " and " + xs[^1];
        static string Codes(List<RunRecord> rs) => rs.Select(Code).Distinct().ToList() is var cs && cs.All(c => c is not null)
            ? $"exit code{(cs.Count > 1 ? "s" : "")} {And(cs.Select(c => c!).ToList())}" : "";
        var exits = bad.Where(r => r.Outcome == RunOutcome.Refused).ToList();
        var stopped = bad.Where(r => r.Outcome != RunOutcome.Refused && r.Status == RunStatus.Cancelled).ToList();
        // the exit hook's record of a body that had not run to its end, or the store's repair of a run left with no terminal
        // record (killed at its deadline, stopped, or crashed): the program ended before it recorded how (should-fix 1)
        var cut = bad.Where(r => r.Outcome == RunOutcome.Unknown && r.Status == RunStatus.Interrupted).ToList();
        var partial = bad.Where(r => r.Outcome == RunOutcome.Partial && r.Status != RunStatus.Cancelled).ToList();
        var errors = bad.Except(exits).Except(stopped).Except(cut).Except(partial).ToList();
        var parts = new List<(int N, string Words)>();
        if (exits.Count > 0)
            parts.Add((exits.Count, (Codes(exits) is { Length: > 0 } x ? "ended with " + x : "ended with an exit code other than 0") + Own(exits)));
        if (errors.Count > 0) parts.Add((errors.Count, "ended with an error" + Own(errors)));
        if (cut.Count > 0)
            parts.Add((cut.Count, "ended " + (Codes(cut) is { Length: > 0 } y ? "with " + y + " " : "") + (cut.Count == 1 ? "before it recorded how it ended" : "before they recorded how they ended")));
        if (partial.Count > 0) parts.Add((partial.Count, $"ended with part of {(partial.Count == 1 ? "its" : "their")} result" + Own(partial)));
        if (stopped.Count > 0) parts.Add((stopped.Count, $"{(stopped.Count == 1 ? "was" : "were")} stopped" + Own(stopped)));
        return $"{parts[0].N} of {Runs(all)} {parts[0].Words}" + string.Concat(parts.Skip(1).Select((p, i) => (i == parts.Count - 2 ? " and " : ", ") + $"{p.N} {p.Words}"));
    }

    /// <summary>How an estimate was made, in words.</summary>
    static string Basis(string basis) => basis switch
    {
        "measured-rate" => "from its speed so far",
        "median" or "fitted" => "from earlier runs",
        "provisional" => "a rough guess from few earlier runs",
        "reference" => "from one earlier run",
        _ => "a rough guess",
    };

    /// <summary>What the run's ledger says about one check once the run has ended, or null when it has no row for it.
    /// The ledger is the run's verdict: a probe's raw exit is not (scopeprobe exits 1 on a setup that does not load the
    /// selected plugins, which the ledger accepts as that setup's answer and states as not measured there).</summary>
    internal static ProbeProgress? Verdict(string evaluationDir, string checkId)
    {
        var path = Path.Combine(evaluationDir, "ledger.json");
        if (!File.Exists(path)) return null;
        JsonElement rows;
        try { rows = JsonDocument.Parse(File.ReadAllText(path)).RootElement; }
        catch (Exception ex) when (ex is IOException or JsonException) { return null; }
        if (rows.TryGetProperty("entries", out var e)) rows = e;
        if (rows.ValueKind != JsonValueKind.Object) return null;
        static string? S(JsonElement o, string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var parts = new List<string>(); string? failed = null;
        var saidFor = new Dictionary<string, (string Said, bool Main)>();
        foreach (var row in rows.EnumerateObject().Select(p => p.Value).Where(v => v.ValueKind == JsonValueKind.Object && S(v, "checkId") == checkId)
                                .OrderBy(v => S(v, "armId") == "baseline" ? 0 : 1))
        {
            var arm = S(row, "armId") == "baseline" ? "without the ticked mods" : "with the ticked mods";
            var status = S(row, "status") ?? "";
            if (status == "not-applicable")
            {
                // the check has nothing to measure on this setup (route-cut on the setup without the selected mods): not a failure
                if (!saidFor.ContainsKey(arm)) saidFor[arm] = ("not applicable", false);
                continue;
            }
            if (status is "skipped-user" or "not-opted-in" or "held-back") continue;
            if (status is not ("completed" or "reused"))
            {
                failed ??= $"failed {arm}: {status}" + (S(row, "cause") is { } c ? $" ({c})" : "") + (S(row, "detail") is { } d ? $": {d}" : "");
                continue;
            }
            bool notLoaded = false;
            // R35: "nothing found" only on counts that were read
            var counted = S(row, "receiptPath") is { } rcp ? CheckCoverage.FromReceipt(Path.Combine(evaluationDir, rcp)) : CheckCoverage.NoReceipt;
            if (S(row, "receiptPath") is { } rp && File.Exists(Path.Combine(evaluationDir, rp)))
            {
                try
                {
                    var res = JsonDocument.Parse(File.ReadAllText(Path.Combine(evaluationDir, rp))).RootElement;
                    notLoaded = res.TryGetProperty("result", out var r) && r.TryGetProperty("coverage", out var cov) && cov.ValueKind == JsonValueKind.Array
                                && cov.EnumerateArray().Any(l => l.TryGetProperty("Unjudgeable", out var u) && u.ValueKind == JsonValueKind.Object && u.TryGetProperty("not-loaded-by-this-arm", out _));
                }
                catch (Exception ex) when (ex is IOException or JsonException) { }
            }
            var said = S(row, "detector") switch
            {
                "finding" => "found something",
                "no-finding" => notLoaded ? "loads; the ticked mods' plugins are not in it, so they were not checked there"
                    : counted.Unread is { } unread ? $"{CheckCoverage.CountsUnread} ({unread.TrimEnd('.')})"
                    : counted.NothingWhy is { } nw ? $"{CheckCoverage.NothingCompared} ({nw})" : "nothing found",
                "inconclusive" => "not settled",
                "catalogue" => "listed",
                _ => "done",
            };
            // one phrase per setup: a check's measurement row speaks for it; its reverse and comparison rows (an
            // ordersweep check's other parts) only when the setup has no measurement row of its own
            bool main = S(row, "part") is null or "arm";
            if (!saidFor.TryGetValue(arm, out var prev) || (main && !prev.Main)) saidFor[arm] = (said, main);
        }
        foreach (var (arm, v) in saidFor.OrderBy(kv => kv.Key == "without the ticked mods" ? 0 : 1)) parts.Add($"{arm}: {v.Said}");
        if (failed is not null) return new("failed", 1, failed, null);
        return parts.Count == 0 ? null : new("done", 1, "done. " + string.Join("; ", parts) + ".", null);
    }

    /// <summary>The first guess for one pass of a probe, by the run-log estimator over earlier runs' histories.</summary>
    internal static RunEstimate First(IEnumerable<string> historyFiles, string op, DateTimeOffset now)
    {
        // a check's own runs only: a run of the same probe during preparation (the plan's preflight) is far shorter
        var all = new List<RunRecord>();
        foreach (var f in historyFiles)
        {
            var recs = History(f).ToList();
            var since = ChecksStart(recs);
            all.AddRange(recs.Where(r => string.Equals(r.Op, op, StringComparison.OrdinalIgnoreCase) && (since is null || r.StartedUtc >= since.Value)));
        }
        if (all.Count == 0) return RunEstimate.None("learning", $"no earlier run of {op} is recorded", now);
        var template = all.OrderBy(r => r.StartedUtc).Last();
        return Estimator.Predict(all, template, now);
    }

    /// <summary>Stop the live run(s) of <paramref name="op"/> in this store and nothing else: each run's own process, checked
    /// against its recorded start time so a reused pid is never killed. Returns the pids stopped.</summary>
    internal static List<int> Abort(string store, string op)
    {
        var stopped = new List<int>();
        foreach (var r in Active(store, op))
        {
            if (r.Pid <= 0) continue;
            try
            {
                using var p = Process.GetProcessById(r.Pid);
                if (r.ProcessStartUtc is { } started && Math.Abs((p.StartTime.ToUniversalTime() - started.UtcDateTime).TotalSeconds) > 2) continue;   // a reused pid
                p.Kill(entireProcessTree: true);
                stopped.Add(r.Pid);
            }
            catch (ArgumentException) { }                       // already gone
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }    // a reused pid the app may not open: not the probe
        }
        return stopped;
    }
}
