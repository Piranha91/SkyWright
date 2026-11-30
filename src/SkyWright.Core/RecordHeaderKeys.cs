using System.Text;
using System.Buffers.Binary;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Headers;
using Mutagen.Bethesda.Plugins.Binary.Translations;
using Mutagen.Bethesda.Plugins.Meta;
using Noggog;

namespace SkyWright.Core;

/// <summary>Keys in an unreadable plugin, obtained from record headers without parsing record bodies.</summary>
public static class RecordHeaderKeys
{
    public readonly record struct Entry(FormKey Key, bool Partial);

    public static List<Entry> Read(string path)
    {
        var meta = GameConstants.SkyrimSE;
        ReadOnlyMemorySlice<byte> all = File.ReadAllBytes(path);
        var self = ModKey.FromFileName(Path.GetFileName(path));
        var header = new MajorRecordFrame(meta, all);
        CheckLength(header.TotalLength, header.HeaderLength, all.Length);
        var masters = new List<ModKey>();
        foreach (var sub in RecordSpanExtensions.EnumerateSubrecords(header.Content, meta, 0))
            if (sub.RecordType.Type == "MAST")
                masters.Add(ModKey.FromFileName(Encoding.Latin1.GetString(sub.Content.Span).TrimEnd('\0')));

        var keys = new List<Entry>();
        var pending = new Stack<(ReadOnlyMemorySlice<byte> Bytes, bool InWorld)>();
        pending.Push((all.Slice(checked((int)header.TotalLength)), false));
        while (pending.TryPop(out var next))
        {
            var (range, inWorld) = next;
            for (long p = 0; p < range.Length;)
            {
                var here = range.Slice(checked((int)p));
                if (here.Span.Slice(0, 4).SequenceEqual("GRUP"u8))
                {
                    var group = new GroupFrame(meta, here);
                    CheckLength(group.TotalLength, group.HeaderLength, here.Length);
                    // World-children groups establish the same ancestry used by the readable context walk.
                    int kind = BinaryPrimitives.ReadInt32LittleEndian(here.Span.Slice(12, 4));
                    pending.Push((here.Slice(group.HeaderLength, checked((int)(group.TotalLength - group.HeaderLength))),
                        kind == 1 || (kind is not (2 or 3) && inWorld)));
                    p += group.TotalLength;
                    continue;
                }
                var rec = new MajorRecordFrame(meta, here);
                CheckLength(rec.TotalLength, rec.HeaderLength, here.Length);
                uint raw = rec.FormID.Raw;
                int index = (int)(raw >> 24);
                var key = new FormKey(index < masters.Count ? masters[index] : self, raw & 0xFFFFFF);
                uint flags = BinaryPrimitives.ReadUInt32LittleEndian(here.Span.Slice(8, 4));
                bool partial = key.ModKey != self && (flags & 0x4000) != 0 && (rec.RecordType.Type switch
                {
                    "WRLD" or "DIAL" => true,
                    "CELL" => !inWorld || (flags & 0x400) != 0,
                    _ => false,
                });
                keys.Add(new Entry(key, partial));
                p += rec.TotalLength;
            }
        }
        return keys;
    }

    // Keep each frame inside its containing group, and always advance. A malformed nested group must not
    // yield a partly populated exclusion fact or recurse without a bound.
    static void CheckLength(long length, int headerLength, int available)
    {
        if (length < headerLength || length > available)
            throw new InvalidDataException("a record or group extends outside its containing frame");
    }
}
