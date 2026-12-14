using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace SkyWright.Core;

/// <summary>Authored interaction kinds, not a promise that combat AI selects every instance.</summary>
public enum DragonLandingKind { Ground, Crash, Tower, Rock, WordWall, Perch, Mound, Nest, Trap, TowerHole, WaterDive, Interaction }

public sealed record DragonLandingBase(FormKey Key, string? EditorId, string Plugin, string? Model,
    DragonLandingKind Kind, bool Deleted, string Evidence, IReadOnlyList<string> Scripts)
{
    public string KindWords => DragonLandingCatalog.Words(Kind);
}

/// <summary>The single structural classification of dragon sites. DOBJ entries merge by Use across
/// plugins; FURN flags and KNAM are read from the actual winning base. Names/mesh filenames are not gates.
/// Source: Skyrim DLZM/DCZM; TESFurniture::ActiveMarker/RecordFlags (CommonLibSSE-NG 98f770bf).
/// This catalog describes authored records only, never runtime candidate selection or actor permission.</summary>
public sealed class DragonLandingCatalog
{
    public static readonly FormKey DragonKeyword = Key(0x35D59);
    public const uint PerchFlag = 1u << 26, PerchMajorFlag = 1u << 7;
    readonly Dictionary<FormKey, (string? EditorId, string Plugin, string? Model, bool Deleted, bool Furniture, uint Flags, uint Major, FormKey Keyword)> _bases = new();
    readonly Dictionary<string, FormKey> _defaults = new(StringComparer.Ordinal);
    readonly Dictionary<FormKey, DragonLandingKind> _deletedFurniture = new();
    readonly Dictionary<FormKey, string[]> _baseScripts = new();

    public static FormKey Key(uint id, string plugin = "Skyrim.esm") => new(ModKey.FromNameAndExtension(plugin), id);

    public void Note(IMajorRecordGetter record, string plugin)
    {
        if (record is IDefaultObjectManagerGetter manager)
        {
            if (manager.IsDeleted) throw new InvalidDataException($"The default object manager in {plugin} is deleted; its dragon marker selection is not measured.");
            foreach (var item in manager.Objects ?? [])
            {
                string use = item.Use.ToString();
                if (use is "DLZM" or "DCZM") _defaults[use] = item.Object.FormKey;
            }
        }
        if (record is IFurnitureGetter f)
        {
            _baseScripts[f.FormKey] = f.IsDeleted ? [] : f.VirtualMachineAdapter?.Scripts.Select(s => s.Name).ToArray() ?? [];
            if (!f.IsDeleted) _deletedFurniture.Remove(f.FormKey);
            else if (_bases.TryGetValue(f.FormKey, out var before) && Classify(f.FormKey, before.Furniture,
                before.Flags, before.Major, before.Keyword, _defaults) is { } former)
                _deletedFurniture[f.FormKey] = former;
            _bases[f.FormKey] = (f.EditorID, plugin, f.Model?.File.ToString(), f.IsDeleted, true,
                (uint)(f.Flags ?? 0), (uint)f.MajorRecordFlagsRaw, f.InteractionKeyword.FormKey);
        }
        else if (record is IStaticGetter s)
            _bases[s.FormKey] = (s.EditorID, plugin, s.Model?.File.ToString(), s.IsDeleted, false, 0, (uint)s.MajorRecordFlagsRaw, FormKey.Null);
    }

    public IReadOnlyDictionary<string, FormKey> DefaultMarkers => _defaults;
    public IReadOnlyList<string> Limits => new[] { "DLZM", "DCZM" }
        .Where(k => !_defaults.TryGetValue(k, out var key) || key.IsNull || !_bases.ContainsKey(key))
        .Select(k => $"The {k} default landing marker has no readable base; that marker class is not measured.").ToArray();

    public IReadOnlyList<DragonLandingBase> Bases => _bases.Select(pair =>
    {
        var b = pair.Value;
        var kind = Classify(pair.Key, b.Furniture, b.Flags, b.Major, b.Keyword, _defaults);
        if (b.Deleted && _deletedFurniture.TryGetValue(pair.Key, out var former)) kind = former;
        return kind is { } k ? new DragonLandingBase(pair.Key, b.EditorId, b.Plugin, b.Model, k, b.Deleted,
            k is DragonLandingKind.Ground or DragonLandingKind.Crash ? "DOBJ default marker" :
            IsPerch(b.Flags, b.Major) ? "Furniture perch flag" : b.Keyword == DragonKeyword ? "ActorTypeDragon interaction keyword" : "Known quest interaction",
            _baseScripts.GetValueOrDefault(pair.Key) ?? []) : null;
    }).OfType<DragonLandingBase>().OrderBy(b => b.Key.ToString(), StringComparer.Ordinal).ToArray();

    public static bool IsPerch(uint furnitureFlags, uint majorFlags) =>
        (furnitureFlags & PerchFlag) != 0 || (majorFlags & PerchMajorFlag) != 0;

    public static DragonLandingKind? Classify(FormKey key, bool furniture, uint flags, uint major,
        FormKey keyword, IReadOnlyDictionary<string, FormKey>? defaults = null)
    {
        if (!furniture)
        {
            if (defaults?.GetValueOrDefault("DLZM") == key && !key.IsNull) return DragonLandingKind.Ground;
            if (defaults?.GetValueOrDefault("DCZM") == key && !key.IsNull) return DragonLandingKind.Crash;
            return null;
        }
        if (key == Key(0x1A315)) return DragonLandingKind.Trap;
        if (!IsPerch(flags, major) && keyword != DragonKeyword) return null;
        if (key == Key(0x6CF46)) return DragonLandingKind.TowerHole;
        if (key == Key(0x700C, "Dawnguard.esm")) return DragonLandingKind.WaterDive;
        if (key == Key(0xCAB95)) return DragonLandingKind.Mound;
        if (key == Key(0xC4E54)) return DragonLandingKind.Nest;
        if (IsPerch(flags, major))
        {
            if (key == Key(0x1E595)) return DragonLandingKind.Tower;
            if (key == Key(0xAA934)) return DragonLandingKind.Rock;
            if (key == Key(0x1CC4A)) return DragonLandingKind.WordWall;
            return DragonLandingKind.Perch;
        }
        return DragonLandingKind.Interaction;
    }

    public static string Words(DragonLandingKind kind) => kind switch
    {
        DragonLandingKind.Ground => "Ground landing", DragonLandingKind.Crash => "Crash strip",
        DragonLandingKind.Tower => "Tower perch", DragonLandingKind.Rock => "Rock perch",
        DragonLandingKind.WordWall => "Word-wall perch", DragonLandingKind.Perch => "Dragon perch",
        DragonLandingKind.Mound => "Dragon mound", DragonLandingKind.Nest => "Dragon nest",
        DragonLandingKind.Trap => "Dragon trap", DragonLandingKind.TowerHole => "Tower collapse interaction",
        DragonLandingKind.WaterDive => "Dragon dive interaction", _ => "Dragon interaction"
    };
}
