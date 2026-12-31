using System;
using System.Collections.Generic;
using System.Linq;
using HarnessShared;
using SkyWright.Core;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

// The top is the taller of the tallest playable adult and the tallest person placed in the cell (race height x NPC height).
// The 128 u a height multiplies was measured on people: a hare's or a fox's race height scales its own small body, so a
// creature sets no headroom (Batch 1A, R2: hares gave 166 u and warned of an arch everyone walks under). Reference scale
// contributes only for a generated controller, which the engine builds at placement scale on cell load. Custom skeleton phantoms ignore it.
// ResolveControllers reads the winning skeleton, per sex; no race-name allowlist. A person whose
// scaled controller is unclassified makes the cell unjudgeable when they could be the tallest. The absolute controller
// dimensions remain outside this derivation.
// The bottom and radius remain the measured humanoid model; this fold changes the scale term, not creature locomotion.

internal static class ActorBand
{
    /// <summary>Head height of a scale-1 humanoid, the controller factor and the controller's top: their home is
    /// <see cref="DetectorModel"/> since 2026-12-08 (the workbench draws the walker's body column from them, and DetectorModel
    /// is compiled into it; this file is not). These forward so the band's callers keep one name.</summary>
    public const float ScaleOneHeight = DetectorModel.ScaleOneHeight;
    /// <summary>Step height — the band's bottom, above the navmesh. MEASURED 2026-09-05 (header): 48 u. The constant's
    /// home is <see cref="DetectorModel.StepHeight"/> (DetectorModel is compiled into every probe; this file is not);
    /// this forwards so the band's callers keep one name.</summary>
    public const float StepHeight = DetectorModel.StepHeight;

    /// <summary>The top of the step band (48, 60] the route-cut verdict names — <see cref="DetectorModel.StepBandTop"/>.</summary>
    public const float StepBandTop = DetectorModel.StepBandTop;

    public const float ControllerFactor = DetectorModel.ControllerFactor;
    public static float ControllerTop(float nominalTop) => DetectorModel.ControllerTop(nominalTop);

    /// <summary>The measuring station's navmesh-to-floor offset (<see cref="DetectorModel.StationOffset"/>, 10.4 u) and the
    /// band's ends above the walker's FEET (Q24, 2026-09-05): the measured rungs plus that offset.</summary>
    public const float StationOffset = DetectorModel.StationOffset;
    public const float PhysicalStep = DetectorModel.PhysicalStep;
    public const float PhysicalStepBandTop = DetectorModel.PhysicalStepBandTop;

    /// <summary>The floor-bottom term (Q26): an object whose lowest material within the capsule's footprint stands this far or
    /// more above the floor along the cut is a wall whatever its rise — <see cref="DetectorModel.FloatWall"/>.</summary>
    public const float FloatWall = DetectorModel.FloatWall;

    public static float PhysicalControllerTop(float nominalTop) => DetectorModel.PhysicalControllerTop(nominalTop);

    /// <param name="Templated">The NPC has a template at all (any template flag): what the band count reports.</param>
    /// <param name="Template">Its template (an NPC or a leveled NPC list), FormKey.Null when it has none.</param>
    /// <param name="TraitsTemplated">Its traits (race, sex, height) come from the template: core's
    /// <see cref="FaceGenCheck.InheritsAppearance"/>, the Traits template flag.</param>
    public sealed record NpcFacts(FormKey Race, bool Female, float Height, bool Templated, FormKey Template = default,
                                  bool TraitsTemplated = false);

    /// <summary>The facts that set an NPC's body (race, sex, height): its own, or, while the Traits template flag is set,
    /// its template's, to the end of the chain. Null with the reason when the chain reaches a leveled list or a record
    /// not read (the race varies or is not known) or loops.</summary>
    public static NpcFacts? TraitsSource(FormKey npc, IReadOnlyDictionary<FormKey, NpcFacts> npcs, out string why)
    {
        why = "";
        if (!npcs.TryGetValue(npc, out var n)) { why = "its base is not an NPC record (a leveled actor or unread)"; return null; }
        var seen = new HashSet<FormKey> { npc };
        while (n.TraitsTemplated)
        {
            if (!npcs.TryGetValue(n.Template, out var next))
            {
                why = $"a templated NPC whose race comes from {n.Template}, a leveled list or a record not read: its race varies or is not known";
                return null;
            }
            if (!seen.Add(n.Template)) { why = $"a templated NPC whose template chain loops at {n.Template}"; return null; }
            n = next;
        }
        return n;
    }
    public sealed record RaceFacts(float Male, float Female, bool Playable, string? EditorId,
        string? MaleSkeleton = null, string? FemaleSkeleton = null,
        ControllerShapeFact? MaleController = null, ControllerShapeFact? FemaleController = null)
    {
        /// <summary>The race's record carries the game's ActorTypeNPC keyword: people, playable or not.</summary>
        public bool ActorTypeNpc { get; init; }
        /// <summary>A person's race, the only kind whose height sets headroom.</summary>
        public bool Person => Playable || ActorTypeNpc;
    }
    static readonly FormKey ActorTypeNpcKeyword = FormKey.Factory("013794:Skyrim.esm");

    /// <summary>Resolve the census from the winning skeleton assets, per sex, after collecting the winning races.
    /// Cache by path within this order only; an overridden skeleton can change a race's controller without a RACE edit.</summary>
    public static void ResolveControllers(Dictionary<FormKey, RaceFacts> races, AssetResolver assets, Action<string, string?>? consumed = null)
    {
        var cache = new Dictionary<string, ControllerShapeFact>(StringComparer.OrdinalIgnoreCase);
        ControllerShapeFact Read(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return new(null, "race has no skeleton path");
            path = path.Replace('\\', '/');
            if (!path.StartsWith("meshes/", StringComparison.OrdinalIgnoreCase)) path = "meshes/" + path;
            if (cache.TryGetValue(path, out var hit)) return hit;
            var resolved = assets.ResolveForPlacement(path);
            ControllerShapeFact fact;
            if (resolved.Sources.Count == 0) { consumed?.Invoke(path, null); fact = new(null, $"skeleton not resolved: {path}"); }
            else
            {
                var (bytes, error) = AssetResolver.ReadPlacementSource(resolved.Sources[0]);
                if (consumed is not null) consumed(path, bytes is null ? null : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)));
                fact = bytes is null ? new(null, $"skeleton unreadable: {path}: {error}") : SkeletonController.Inspect(bytes);
            }
            return cache[path] = fact;
        }
        foreach (var (key, race) in races.ToArray())
            races[key] = race with { MaleController = Read(race.MaleSkeleton), FemaleController = Read(race.FemaleSkeleton) };
    }

    /// <summary>Read every NPC and race a mod carries. Call in load order so a later plugin's override wins.</summary>
    public static void Collect(ISkyrimModGetter mod, Dictionary<FormKey, NpcFacts> npcs, Dictionary<FormKey, RaceFacts> races)
    {
        foreach (var rec in mod.EnumerateMajorRecords()) CollectRecord(rec, npcs, races);
    }

    /// <summary>The per-record half of <see cref="Collect"/>, for a caller already walking a mod's records.</summary>
    public static void CollectRecord(IMajorRecordGetter rec, Dictionary<FormKey, NpcFacts> npcs, Dictionary<FormKey, RaceFacts> races)
    {
        if (rec is INpcGetter npc)
        {
            bool female = npc.Configuration.Flags.HasFlag(NpcConfiguration.Flag.Female);
            float h = float.IsFinite(npc.Height) && npc.Height > 0f ? npc.Height : 1f;
            bool templated = npc.Template is { IsNull: false };
            npcs[npc.FormKey] = new NpcFacts(npc.Race.FormKey, female, h, templated,
                                             templated ? npc.Template.FormKey : FormKey.Null, FaceGenCheck.InheritsAppearance(npc));
        }
        else if (rec is IRaceGetter race)
        {
            float m = race.Height.Male, f = race.Height.Female;
            races[race.FormKey] = new RaceFacts(float.IsFinite(m) && m > 0 ? m : 1f, float.IsFinite(f) && f > 0 ? f : 1f,
                                                race.Flags.HasFlag(Race.Flag.Playable), race.EditorID, race.SkeletalModel?.Male?.File.GivenPath, race.SkeletalModel?.Female?.File.GivenPath)
            { ActorTypeNpc = race.Keywords?.Any(k => k.FormKey == ActorTypeNpcKeyword) == true };
        }
    }

    /// <summary>The load order's tallest playable race, as a band top in units, with its name.</summary>
    public static (float Top, string Source) TallestPlayable(Dictionary<FormKey, RaceFacts> races)
    {
        RaceFacts? best = null; float bestH = 0f;
        foreach (var r in races.Values)
        {
            if (!r.Playable) continue;
            float h = MathF.Max(r.Male, r.Female);
            if (h > bestH) { bestH = h; best = r; }
        }
        if (best is null) return (ScaleOneHeight, "no playable race found; 128 u");
        return (ScaleOneHeight * bestH, $"tallest playable race {best.EditorId ?? "?"} x{bestH:0.###} = {ScaleOneHeight * bestH:0} u");
    }

    /// <summary>The band top for one cell: the head height of the tallest person placed in it, and never less than
    /// <paramref name="fallbackTop"/>, the tallest playable adult's (the player walks there too). Creatures set no headroom.
    /// A person is as tall as their template chain says; one whose template is a leveled list has no height of their own and
    /// counts as the baseline, which the source says.
    /// <paramref name="enabled"/>: the run's population (<c>EnablePopulation.Predicate</c>) — the load-time enable chain
    /// by default since Q27, a state arm's under <c>--state</c>. NULL is the flag population, what every run before then
    /// judged. It matters: an actor placed as a switch child is in the room only in the states its marker is on for, and
    /// before Q27 the band was on the flag even inside a state arm.</summary>
    public static (float Top, int Actors, int Templated, string Source) ForCell(
        IEnumerable<PlacedRef> refs, Dictionary<FormKey, NpcFacts> npcs, Dictionary<FormKey, RaceFacts> races,
        float fallbackTop, string fallbackSource, Func<FormKey, bool>? enabled = null)
    {
        float best = 0f; int actors = 0, templated = 0, creatures = 0, varying = 0; string who = "";
        foreach (var r in refs)
        {
            if (r.RecordType != "PlacedNpc" || r.Base is not { } bk || !npcs.TryGetValue(bk, out var own)) continue;
            if (r.Deleted) continue;
            if (enabled is null ? r.InitiallyDisabled : !enabled(r.FormKey)) continue;
            actors++;
            if (own.Templated) templated++;
            if (TraitsSource(bk, npcs, out _) is not { } n) { varying++; continue; }
            if (!races.TryGetValue(n.Race, out var rc))
                return (float.NaN, actors, templated, $"actor {r.FormKey}: race {n.Race} unresolved; band unjudgeable");
            if (!rc.Person) { creatures++; continue; }
            float raceH = n.Female ? rc.Female : rc.Male;
            var controller = n.Female ? rc.FemaleController : rc.MaleController;
            bool scaled = MathF.Abs(r.Scale - 1f) > 1e-6f;
            if (!float.IsFinite(r.Scale) || r.Scale <= 0f)
                return (float.NaN, actors, templated, $"actor {r.FormKey}: invalid placement scale {r.Scale}; band unjudgeable");
            float unscaled = ScaleOneHeight * raceH * n.Height;
            if (scaled && controller?.ControllerCustom is null)
            {
                if (unscaled * MathF.Max(1f, r.Scale) <= fallbackTop) continue;   // under the baseline whichever controller it has
                return (float.NaN, actors, templated, $"actor {r.FormKey}, race {rc.EditorId ?? n.Race.ToString()}: controller unclassified ({controller?.Why ?? "census not resolved"}), placement scale {r.Scale:0.###}; band unjudgeable");
            }
            float top = unscaled * (controller?.ControllerCustom == false ? r.Scale : 1f);
            if (top > best)
            {
                best = top;
                who = $"{r.FormKey}, race {rc.EditorId ?? n.Race.ToString()} x{raceH * n.Height:0.###}"
                    + (controller?.ControllerCustom == false
                        ? $" (generated controller; placement scale {r.Scale:0.###} counted at 3D build)"
                        : controller?.ControllerCustom == true
                            ? $" (custom controller; placement scale {r.Scale:0.###} not counted)"
                            : $" (controller unclassified: {controller?.Why ?? "census not resolved"}; unit placement scale has no effect)");
            }
        }
        string aside = (creatures > 0 ? $"; {creatures} creature(s) set no headroom" : "")
            + (varying > 0 ? $"; {varying} actor(s) from a leveled or unread template counted as the baseline" : "");
        if (best > fallbackTop) return (best, actors, templated, $"tallest placed actor {who} = {best:0} u{aside}");
        return (fallbackTop, actors, templated, (actors == 0 ? "no actors in cell: " : best > 0f ? $"no placed actor is taller (the tallest: {who} = {best:0} u): " : "no person placed in cell: ") + fallbackSource + aside);
    }
}
