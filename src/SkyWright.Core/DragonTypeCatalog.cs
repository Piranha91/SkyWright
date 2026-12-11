using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace SkyWright.Core;

public sealed record DragonRace(FormKey Key, string? EditorId, string Plugin, bool Dragon, bool Deleted,
    float MaleHeight, float FemaleHeight, string? MaleSkeleton, string? FemaleSkeleton,
    string? MaleBehavior, string? FemaleBehavior, FormKey Skin);

public sealed record DragonActor(FormKey Key, string? EditorId, string Name, string Plugin, bool Deleted,
    FormKey Race, FormKey Template, bool InheritsTraits, bool InheritsModel, bool Female,
    float Height, float Weight, FormKey Skin, bool DragonKeyword);

public sealed record DragonType(string Id, FormKey Actor, string Name, string Plugin, FormKey? Race,
    string? RaceName, bool Female, float StoredActorHeight, float StoredWeight, float? RaceHeight,
    float? NominalScale, string? Skeleton, string? Behavior, IReadOnlyList<string> BodyModels,
    IReadOnlyList<FormKey> TemplatePath, IReadOnlyList<string> NotMeasuredReasons);

/// <summary>Winning actor/race/skin inputs, with explicit template and leveled alternatives. Values
/// are detached from overlays before those overlays close. Unvalidated inheritance is never reported
/// as an effective size. Runtime membership/scale/animation remain outside this offline catalog.</summary>
public sealed class DragonTypeCatalog
{
    public Dictionary<FormKey, DragonRace> Races { get; } = new();
    public Dictionary<FormKey, DragonActor> Actors { get; } = new();
    readonly Dictionary<FormKey, FormKey[]> _lists = new();
    readonly Dictionary<FormKey, FormKey[]> _skins = new();
    readonly Dictionary<FormKey, (string? Male, string? Female)> _models = new();
    readonly HashSet<FormKey> _invalidLists = new();

    public void Note(IMajorRecordGetter record, string plugin)
    {
        switch (record)
        {
            case IRaceGetter r:
                Races[r.FormKey] = new(r.FormKey, r.EditorID, plugin,
                    r.Keywords?.Any(k => k.FormKey == DragonLandingCatalog.DragonKeyword) == true, r.IsDeleted,
                    r.Height.Male, r.Height.Female, r.SkeletalModel?.Male?.File.ToString(), r.SkeletalModel?.Female?.File.ToString(),
                    r.BehaviorGraph.Male?.File.ToString(), r.BehaviorGraph.Female?.File.ToString(), r.Skin.FormKey);
                break;
            case INpcGetter n:
                Actors[n.FormKey] = new(n.FormKey, n.EditorID, n.Name?.String ?? n.EditorID ?? n.FormKey.ToString(), plugin, n.IsDeleted,
                    n.Race.FormKey, n.Template.FormKey,
                    n.Configuration.TemplateFlags.HasFlag(NpcConfiguration.TemplateFlag.Traits),
                    n.Configuration.TemplateFlags.HasFlag(NpcConfiguration.TemplateFlag.ModelAnimation),
                    n.Configuration.Flags.HasFlag(NpcConfiguration.Flag.Female), n.Height, n.Weight, n.WornArmor.FormKey,
                    n.Keywords?.Any(k => k.FormKey == DragonLandingCatalog.DragonKeyword) == true);
                break;
            case ILeveledNpcGetter l:
                _lists[l.FormKey] = l.IsDeleted ? [] : l.Entries?.Where(e => e.Data is not null).Select(e => e.Data!.Reference.FormKey).Distinct().ToArray() ?? [];
                if (l.IsDeleted || l.Entries?.Any(e => e.Data is null) == true) _invalidLists.Add(l.FormKey);
                else _invalidLists.Remove(l.FormKey);
                break;
            case IArmorGetter a:
                _skins[a.FormKey] = a.IsDeleted ? [] : a.Armature.Select(x => x.FormKey).ToArray();
                break;
            case IArmorAddonGetter a:
                _models[a.FormKey] = a.IsDeleted ? (null, null) : (a.WorldModel?.Male?.File.ToString(), a.WorldModel?.Female?.File.ToString());
                break;
        }
    }

    /// <summary>Possible trait sources, not a predicted random draw. Cycles, empty/missing lists and
    /// unknown actors are retained as failures even beside a readable dragon alternative.</summary>
    public IReadOnlyList<(DragonActor? Actor, FormKey[] Path, string? Reason)> TraitSources(FormKey key)
    {
        var rows = new List<(DragonActor?, FormKey[], string?)>();
        void Walk(FormKey k, List<FormKey> path)
        {
            if (path.Contains(k)) { rows.Add((null, path.Append(k).ToArray(), "An actor template or leveled list contains a cycle.")); return; }
            if (path.Count >= 128) { rows.Add((null, path.ToArray(), "The actor template chain exceeds the supported depth.")); return; }
            var next = path.Append(k).ToList();
            if (_lists.TryGetValue(k, out var children))
            {
                if (_invalidLists.Contains(k) || children.Length == 0) rows.Add((null, next.ToArray(), "A leveled actor list is empty, deleted or has an unreadable entry."));
                foreach (var child in children) Walk(child, next);
            }
            else if (Actors.TryGetValue(k, out var a) && !a.Deleted)
            {
                if (a.InheritsTraits)
                {
                    if (a.Template.IsNull) rows.Add((null, next.ToArray(), "An actor inherits traits but has no template."));
                    else Walk(a.Template, next);
                }
                else rows.Add((a, next.ToArray(), null));
            }
            else rows.Add((null, next.ToArray(), $"Actor template {k} is missing or deleted."));
        }
        Walk(key, []);
        return rows;
    }

    public IReadOnlyList<DragonType> Types()
    {
        var result = new List<DragonType>();
        foreach (var actor in Actors.Values.Where(a => !a.Deleted).OrderBy(a => a.Key.ToString(), StringComparer.Ordinal))
        {
            var sources = TraitSources(actor.Key);
            bool directDragon = actor.DragonKeyword || Races.GetValueOrDefault(actor.Race)?.Dragon == true;
            bool possibleDragon = sources.Any(s => s.Actor is { } a && (a.DragonKeyword || Races.GetValueOrDefault(a.Race)?.Dragon == true));
            if (!directDragon && !possibleDragon) continue;
            int variant = 0;
            foreach (var (source, path, why) in sources)
            {
                var race = source is null ? null : Races.GetValueOrDefault(source.Race);
                if (source is not null && race?.Dragon != true && !source.DragonKeyword && !directDragon) continue;
                var reasons = new List<string>();
                if (why is not null) reasons.Add(why);
                if (race is null || race.Deleted) reasons.Add("The dragon's race is missing or deleted.");
                // Template application to the runtime actor has not been validated, even when
                // this particular link does not inherit Traits. Keep the stored inputs, not an effective size.
                bool inherited = !actor.Template.IsNull || path.Length > 1 || actor.InheritsModel;
                if (inherited) reasons.Add("The template alternatives are listed, but their effective model, sex and height inheritance has not been validated.");
                bool female = source?.Female ?? actor.Female;
                float? height = race is null ? null : female ? race.FemaleHeight : race.MaleHeight;
                float? scale = race is { Deleted: false } && !inherited && height is > 0 && float.IsFinite(height.Value) && actor.Height > 0 && float.IsFinite(actor.Height)
                    ? height.Value * actor.Height : null;
                if (scale is { } v && (!float.IsFinite(v) || v <= 0)) scale = null;
                if (scale is null && !inherited) reasons.Add("The nominal race and actor scale cannot be measured.");
                string? skeleton = race is null ? null : female ? race.FemaleSkeleton : race.MaleSkeleton;
                string? behavior = race is null ? null : female ? race.FemaleBehavior : race.MaleBehavior;
                if (string.IsNullOrWhiteSpace(skeleton)) reasons.Add("The selected race and sex have no skeleton path.");
                var skin = source is not null && !source.Skin.IsNull ? source.Skin : race?.Skin ?? FormKey.Null;
                var body = new List<string>();
                if (skin.IsNull || !_skins.TryGetValue(skin, out var addons) || addons.Length == 0)
                    reasons.Add("The dragon's skin has no readable armor add-ons.");
                else foreach (var addon in addons)
                {
                    if (_models.TryGetValue(addon, out var models) && (female ? models.Female : models.Male) is { Length: > 0 } model) body.Add(model);
                    else reasons.Add($"Skin add-on {addon} has no readable model for this sex.");
                }
                reasons.Add("The skin add-on selection and external skeleton have not been assembled into a validated landed pose.");
                reasons.Add("Scale, equipment and animation changes while playing are not measured.");
                result.Add(new($"{actor.Key}/{variant++}", actor.Key, actor.Name, actor.Plugin, race?.Key, race?.EditorId, female,
                    actor.Height, actor.Weight, height, scale, skeleton, behavior, body.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), path, reasons.Distinct().ToArray()));
            }
        }
        return result;
    }

    public IReadOnlyList<string> PopulationLimits =>
    ["The catalog includes record-defined dragons and their template alternatives; it does not prove which actors spawn in a playthrough.",
     "Runtime-created actors, native or scripted replacements and runtime size changes are not bounded; automatic disabling is unavailable."];
}
