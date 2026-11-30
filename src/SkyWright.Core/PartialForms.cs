using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace SkyWright.Core;

/// <summary>The selected partial-form rule, shared by readable contexts and excluded-plugin headers.
/// It uses this copy's Persistent flag. The separate world-reading rules are not changed here.</summary>
internal static class PartialForms
{
    internal static bool InEffect(FormKey key, ModKey plugin, uint flags, string signature, bool inWorld) =>
        key.ModKey != plugin && (flags & 0x4000) != 0 && (signature switch
        {
            "WRLD" or "DIAL" => true,
            "CELL" => !inWorld || (flags & 0x400) != 0,
            _ => false,
        });

    internal static bool InEffect(IModContext context, ModKey plugin)
    {
        if (context.Record is not IMajorRecordGetter record) return false;
        bool inWorld = false;
        for (var up = context.Parent; up is not null; up = up.Parent)
            if (up.Record is IMajorRecordGetter ancestor) { inWorld = ancestor is IWorldspaceGetter; break; }
        string signature = record switch { ICellGetter => "CELL", IWorldspaceGetter => "WRLD", IDialogTopicGetter => "DIAL", _ => "" };
        return InEffect(record.FormKey, plugin, unchecked((uint)record.MajorRecordFlagsRaw), signature, inWorld);
    }
}
