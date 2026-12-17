using Mutagen.Bethesda.Plugins.Aspects;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace SkyWright.Engine;

/// <summary>The model a base record is drawn with in the world. One rule, here: the whole-order pass
/// (<c>OverlapIndex.ModelOf</c> forwards to it), navedit's cut by a placed obstacle and the shared world read's base facts
/// all call it.</summary>
public static class BaseModel
{
    /// <summary>The model a base record is drawn with in the world, as the record gives it: armour's ground model from its
    /// WorldModel (the male one, else the female), any other modeled record's Model. Null when it has none.</summary>
    public static string? Of(IMajorRecordGetter rec) => WorldModelOf(rec)?.File.GivenPath;

    /// <summary>Borrow the selected model so the path and alternate textures come from the same record.
    /// Copy the values before the plugin overlay is disposed.</summary>
    public static IModelGetter? WorldModelOf(IMajorRecordGetter rec)
    {
        static IModelGetter? Present(IModelGetter? model) =>
            string.IsNullOrWhiteSpace(model?.File.GivenPath) ? null : model;
        return rec is IArmorGetter ar
            ? Present(ar.WorldModel?.Male?.Model) ?? Present(ar.WorldModel?.Female?.Model)
            : Present((rec as IModeledGetter)?.Model);
    }

    /// <summary>An armour's female ground model where the record gives one, else its male one; null for any other record
    /// or when it gives neither. What the whole-order pass keeps as <c>BaseMeshFemale</c>.</summary>
    public static string? FemaleOf(IArmorGetter ar)
    {
        string? male = ar.WorldModel?.Male?.Model?.File is { } mf && !string.IsNullOrWhiteSpace(mf.GivenPath) ? mf.GivenPath : null;
        string? female = ar.WorldModel?.Female?.Model?.File is { } ff && !string.IsNullOrWhiteSpace(ff.GivenPath) ? ff.GivenPath : null;
        return female ?? male;
    }
}
