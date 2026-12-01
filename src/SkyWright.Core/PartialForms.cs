using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace SkyWright.Core;

/// <summary>The partial-form rule shared by readable contexts and excluded-plugin headers. A non-defining flagged
/// CELL is partial regardless of containment or Persistent; measured water-field evidence and limits are in
/// docs/architecture/load-order-resolver.md. The separate world-reading rules are not changed here.</summary>
public static class PartialForms
{
    /// <summary>The record header's partial-form bit. The field scope lists it as a storage bit
    /// (data/record-field-scope.json recordFlags; a test ties the two); what it means is this class's rule.</summary>
    public const uint Flag = 0x4000;

    internal static bool InEffect(FormKey key, ModKey plugin, uint flags, string signature) =>
        key.ModKey != plugin && (flags & Flag) != 0 && signature is "CELL" or "WRLD" or "DIAL";

    public static bool InEffect(IModContext context, ModKey plugin)
    {
        if (context.Record is not IMajorRecordGetter record) return false;
        return InEffect(record, plugin);
    }

    /// <summary>The same rule for a record getter already being walked, without allocating a context.</summary>
    public static bool InEffect(IMajorRecordGetter record, ModKey plugin)
    {
        string signature = record switch { ICellGetter => "CELL", IWorldspaceGetter => "WRLD", IDialogTopicGetter => "DIAL", _ => "" };
        return InEffect(record.FormKey, plugin, unchecked((uint)record.MajorRecordFlagsRaw), signature);
    }

    /// <summary>After the first copy, a full copy always wins; a partial copy wins only over a partial copy.
    /// This preserves the resolver's fallback when every available copy is partial.</summary>
    public static bool LaterCopyWins(bool winnerPartial, bool incomingPartial) => !incomingPartial || winnerPartial;
}
