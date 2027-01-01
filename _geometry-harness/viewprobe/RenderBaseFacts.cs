using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Aspects;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;

namespace ViewProbe;

/// <summary>The renderer's scalar base tables, updated by each actual record version. A known
/// base with no model is different from a missing base; clearing a model or marker flag wins too.</summary>
static class RenderBaseFacts
{
    internal static void Note(IMajorRecordGetter record, Dictionary<FormKey, string> meshes,
        HashSet<FormKey> markers, Dictionary<FormKey, string> editorIds, Dictionary<FormKey, string> types,
        Dictionary<FormKey, (Vec3 Min, Vec3 Max)> bounds, Dictionary<FormKey, string>? lights = null,
        Dictionary<FormKey, string>? dragonInteractions = null,
        Dictionary<FormKey, AlternateShape[]>? alternates = null)
    {
        if (record is not IModeledGetter && record is not IArmorGetter)
        {
            // a base with no model at all (a sound marker, a texture set placed as a decal): its editor ID and record type
            // still name it in the 3D view's marker menu and tip, where it was "Other, no model" (correction 13); it has no
            // mesh, mark or box. People and creatures are known too: they stand or walk, and are never a fixed obstacle.
            if (record is IPlaceableObjectGetter or ITextureSetGetter or INpcSpawnGetter && record is ISkyrimMajorRecordGetter pr)
            {
                if (!string.IsNullOrWhiteSpace(pr.EditorID)) editorIds[pr.FormKey] = pr.EditorID!;
                else editorIds.Remove(pr.FormKey);
                types[pr.FormKey] = pr.GetType().Name.Replace("BinaryOverlay", "");
            }
            return;
        }
        var rec = (ISkyrimMajorRecordGetter)record;
        if (dragonInteractions is not null)
        {
            if (!rec.IsDeleted && rec is IFurnitureGetter furniture && SkyWright.Core.DragonLandingCatalog.Classify(
                    rec.FormKey, true, (uint)(furniture.Flags ?? 0), (uint)rec.MajorRecordFlagsRaw,
                    furniture.InteractionKeyword.FormKey) is { } kind)
                dragonInteractions[rec.FormKey] = SkyWright.Core.DragonLandingCatalog.Words(kind);
            else dragonInteractions.Remove(rec.FormKey);
        }
        var model = BaseModel.WorldModelOf(record);
        if (model is not null) meshes[rec.FormKey] = model.File.GivenPath;
        else meshes.Remove(rec.FormKey);
        if (alternates is not null)
        {
            if (model?.AlternateTextures is { Count: > 0 } swaps)
                alternates[rec.FormKey] = swaps.Select(a => new AlternateShape(a.Name ?? "", a.Index)).ToArray();
            else alternates.Remove(rec.FormKey);
        }
        if ((rec.MajorRecordFlagsRaw & EnableState.IsMarkerFlag) != 0) markers.Add(rec.FormKey);
        else markers.Remove(rec.FormKey);
        if (!string.IsNullOrWhiteSpace(rec.EditorID)) editorIds[rec.FormKey] = rec.EditorID;
        else editorIds.Remove(rec.FormKey);
        types[rec.FormKey] = rec.GetType().Name.Replace("BinaryOverlay", "");
        if (lights is not null)
        {
            if (record is ILightGetter light) lights[rec.FormKey] = LightKind(light.Flags);
            else lights.Remove(rec.FormKey);
        }
        if (record is IObjectBoundedGetter ob && ob.ObjectBounds is { } b)
            bounds[rec.FormKey] = (new(Math.Min(b.First.X, b.Second.X), Math.Min(b.First.Y, b.Second.Y), Math.Min(b.First.Z, b.Second.Z)),
                                  new(Math.Max(b.First.X, b.Second.X), Math.Max(b.First.Y, b.Second.Y), Math.Max(b.First.Z, b.Second.Z)));
        else bounds.Remove(rec.FormKey);
    }

    /// <summary>Whether the game can move a placed object of this base type: a door opens, a loose object is pushed or taken.</summary>
    internal static bool CanMove(string? type) => type is "Door" or "MoveableStatic" or "MiscItem" or "Weapon" or "Armor"
        or "Ammunition" or "Book" or "Ingredient" or "Ingestible" or "Key" or "SoulGem" or "Scroll" or "AlchemicalApparatus";

    /// <summary>A light's kind in the editor's words, from its flags: a spot or not, and whether it casts shadows (the
    /// 3D view's Markers layer picks the light's marker shape by it).</summary>
    internal static string LightKind(Light.Flag flags) =>
        flags.HasFlag(Light.Flag.ShadowSpotlight) ? "shadow spot"
        : flags.HasFlag(Light.Flag.SpotLight) ? "spot"
        : flags.HasFlag(Light.Flag.ShadowHemisphere) ? "shadow hemisphere"
        : flags.HasFlag(Light.Flag.ShadowOmnidirectional) ? "shadow omni"
        : "omni";

    internal static void SelfTest(Action<string, bool, bool> check)
    {
        var mod = new ModKey("RenderBaseFacts", ModType.Master); var key = new FormKey(mod, 0x800);
        var meshes = new Dictionary<FormKey, string>(); var markers = new HashSet<FormKey>();
        var edids = new Dictionary<FormKey, string>(); var types = new Dictionary<FormKey, string>();
        var bounds = new Dictionary<FormKey, (Vec3 Min, Vec3 Max)>();
        var swaps = new Dictionary<FormKey, AlternateShape[]>();
        void Observe(IMajorRecordGetter r) => Note(r, meshes, markers, edids, types, bounds, alternates: swaps);
        var first = new Static(key, SkyrimRelease.SkyrimSE) { Model = new Model { File = "old.nif" },
            EditorID = "old", MajorRecordFlagsRaw = (int)EnableState.IsMarkerFlag };
        Observe(first);
        check("RB1 modeled base and marker are recorded", meshes[key] == "old.nif" && markers.Contains(key), true);
        first.Model!.AlternateTextures = [new Mutagen.Bethesda.Skyrim.AlternateTexture { Name = "cut", Index = 2 }];
        Observe(first);
        check("RB10 the winning base carries a shape swap", swaps.GetValueOrDefault(key) is [{ Name: "cut", Index: 2 }], true);
        first.Model.AlternateTextures = null;
        Observe(first);
        check("RB11 a later record can clear a swap on the same mesh", swaps.ContainsKey(key), false);
        var cleared = new Static(key, SkyrimRelease.SkyrimSE); Observe(cleared);
        check("RB2 cleared winning model cannot inherit an older mesh", meshes.ContainsKey(key), false);
        check("RB3 a cleared marker flag and editor id replace old values", markers.Contains(key) || edids.ContainsKey(key), false);
        check("RB4 known model-less base is not an unread base", types.GetValueOrDefault(key) == "Static", true);
        var light = new FormKey(mod, 0x801); Observe(new Light(light, SkyrimRelease.SkyrimSE));
        check("RB5 model-less lights retain known identity", types.GetValueOrDefault(light) == "Light" && !meshes.ContainsKey(light), true);
        var person = new FormKey(mod, 0x804); Observe(new Npc(person, SkyrimRelease.SkyrimSE) { EditorID = "Lod" });
        check("RB12 a person is a known base, not an unread one", types.GetValueOrDefault(person) == "Npc" && !meshes.ContainsKey(person), true);
        check("RB13 a door can move and a static cannot", CanMove("Door") && !CanMove("Static") && !CanMove(null), true);
        check("RB6 a genuinely absent base remains unknown", types.ContainsKey(new FormKey(mod, 0x999)), false);
        Observe(new Static(key, SkyrimRelease.SkyrimSE) { Model = new Model { File = "new.nif" }, EditorID = "new" });
        check("RB7 later model and name are used", meshes[key] == "new.nif" && edids[key] == "new", true);
        var sound = new FormKey(mod, 0x802); Observe(new SoundMarker(sound, SkyrimRelease.SkyrimSE) { EditorID = "AMBWindLP" });
        check("RB8 a base with no model is named by its editor ID and type", edids.GetValueOrDefault(sound) == "AMBWindLP" && types.GetValueOrDefault(sound) == "SoundMarker" && !meshes.ContainsKey(sound), true);
        var decal = new FormKey(mod, 0x803); Observe(new TextureSet(decal, SkyrimRelease.SkyrimSE) { EditorID = "ShadowMarkDangerWood01" });
        check("RB9 a texture set placed as a decal is named by its editor ID and type", edids.GetValueOrDefault(decal) == "ShadowMarkDangerWood01" && types.GetValueOrDefault(decal) == "TextureSet" && !meshes.ContainsKey(decal), true);
    }
}
