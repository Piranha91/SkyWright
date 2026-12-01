using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace SkyWright.Core;

/// <summary>Check the compressed storage of every record in a serialized Skyrim plugin before it is published.
/// Walk headers without loading records; decompress into one bounded buffer, including unknown record types.</summary>
public static class PluginCompression
{
    public sealed record Checked(long Records, long CompressedRecords, long UnpackedBytes);

    public static Checked Verify(string path)
    {
        string context = "record structure";
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
            var ends = new Stack<long>(); ends.Push(file.Length);
            Span<byte> header = stackalloc byte[24];
            Span<byte> word = stackalloc byte[4];
            var buffer = new byte[65536];
            long records = 0, compressed = 0, unpacked = 0;
            while (file.Position < file.Length)
            {
                while (file.Position == ends.Peek() && ends.Count > 1) ends.Pop();
                context = "record structure";
                if (ends.Peek() - file.Position < header.Length) throw new InvalidDataException("short header");
                file.ReadExactly(header);
                uint size = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
                bool group = header[..4].SequenceEqual("GRUP"u8);
                long end = checked(file.Position + size - (group ? 24 : 0));
                if (end < file.Position || end > ends.Peek()) throw new InvalidDataException("frame outside its group");
                if (group) { ends.Push(end); continue; }
                records++;
                if ((BinaryPrimitives.ReadUInt32LittleEndian(header[8..]) & 0x40000) != 0)
                {
                    context = $"compressed record {Encoding.ASCII.GetString(header[..4])} {BinaryPrimitives.ReadUInt32LittleEndian(header[12..]):X8}";
                    if (size < 10) throw new InvalidDataException("short zlib body");
                    file.ReadExactly(word);
                    uint expected = BinaryPrimitives.ReadUInt32LittleEndian(word);
                    using var bounded = new RecordStream(file, size - 4);
                    using var zlib = new ZLibStream(bounded, CompressionMode.Decompress, leaveOpen: true);
                    long total = 0; uint a = 1, b = 0;
                    int read;
                    while ((read = zlib.Read(buffer)) != 0)
                    {
                        total += read;
                        if (total > expected) throw new InvalidDataException("unpacked size exceeded");
                        // Adler-32 over bounded chunks also detects a missing trailer that ZLibStream can accept
                        // at EOF once all output bytes have been produced. 5552 is its safe uint accumulation bound.
                        for (int at = 0; at < read;)
                        {
                            int stop = Math.Min(read, at + 5552);
                            for (; at < stop; at++) { a += buffer[at]; b += a; }
                            a %= 65521; b %= 65521;
                        }
                    }
                    if (total != expected) throw new InvalidDataException("unpacked size differs");
                    file.Position = end - 4; file.ReadExactly(word);
                    if (BinaryPrimitives.ReadUInt32BigEndian(word) != (b << 16 | a))
                        throw new InvalidDataException("missing or incorrect zlib checksum");
                    compressed++; unpacked += total;
                }
                file.Position = end;
            }
            return new(records, compressed, unpacked);
        }
        // The staged file could not be opened or read (not a short or malformed one): a retry can work.
        catch (IOException ex) when (ex is not EndOfStreamException)
        {
            throw new InvalidOperationException($"The written patch '{Path.GetFileName(path)}' could not be read back to be checked ({ex.Message.TrimEnd('.')}); nothing was published; write it again.", ex);
        }
        // SkyWright's own writer made this file wrongly: nothing the modder changes fixes it, so the sentence says so.
        catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException or ArgumentException or OverflowException)
        {
            var what = context.StartsWith("compressed record", StringComparison.Ordinal) ? "this record" : "this patch";
            throw new InvalidOperationException($"The written patch '{Path.GetFileName(path)}' has unreadable {context}; nothing was published, because SkyWright cannot write {what} yet (please report this message).", ex);
        }
    }

    // A decompressor may read ahead; never let it consume the next record or group's header.
    sealed class RecordStream(Stream source, long remaining) : Stream
    {
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            int n = source.Read(buffer[..(int)Math.Min(buffer.Length, remaining)]);
            remaining -= n; return n;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
