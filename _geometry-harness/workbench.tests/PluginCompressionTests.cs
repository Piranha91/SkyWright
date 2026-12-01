using System.IO.Compression;
using System.Reflection;
using SkyWright.Core;
using Xunit;

namespace WorkbenchTests;

public sealed class PluginCompressionTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-compression-" + Guid.NewGuid().ToString("N"));
    public PluginCompressionTests() => Directory.CreateDirectory(_root);

    static byte[] Compressed(byte[] body)
    {
        using var bytes = new MemoryStream();
        bytes.Write(BitConverter.GetBytes(body.Length));
        using (var z = new ZLibStream(bytes, CompressionLevel.SmallestSize, true)) z.Write(body);
        return bytes.ToArray();
    }

    static void Record(BinaryWriter w, string sig, uint id, byte[] body, bool compressed)
    {
        w.Write(System.Text.Encoding.ASCII.GetBytes(sig)); w.Write((uint)body.Length);
        w.Write(compressed ? 0x40000u : 0u); w.Write(id); w.Write(new byte[8]); w.Write(body);
    }

    string Plugin(string name, string fault)
    {
        var path = Path.Combine(_root, name);
        using var w = new BinaryWriter(File.Create(path));
        Record(w, "TES4", 0, [], false);
        var raw = "EDID\x05\0Test\0"u8.ToArray();
        var packed = Compressed(raw);
        // Put a valid compressed record first: validation must continue through nested groups and unknown types.
        Record(w, "CELL", 0x800, packed, true);
        var bad = fault switch {
            "plain" => raw,
            "size" => packed.Select((b, i) => i == 0 ? (byte)(b + 1) : b).ToArray(),
            "trailer" => packed[..^2],
            "checksum" => packed[..^1].Append((byte)(packed[^1] ^ 1)).ToArray(),
            _ => packed
        };
        w.Write("GRUP"u8); w.Write((uint)(24 + 24 + bad.Length)); w.Write(new byte[16]);
        Record(w, "ZZZZ", 0x801, bad, true);
        return path;
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("size")]
    [InlineData("trailer")]
    [InlineData("checksum")]
    public void Publication_refuses_any_malformed_compressed_record_and_keeps_the_old_file(string fault)
    {
        var staged = Plugin("staged.esp", fault);
        var destination = Path.Combine(_root, "output.esp");
        File.WriteAllText(destination, "untouched destination");
        var commit = typeof(WriteEngine).GetMethod("CommitStagedPatch", BindingFlags.NonPublic | BindingFlags.Static)!;
        var thrown = Assert.Throws<TargetInvocationException>(() => commit.Invoke(null, new object[] { staged, destination }));
        var refusal = Assert.IsType<InvalidOperationException>(thrown.InnerException);
        Assert.Contains("compressed record ZZZZ 00000801", refusal.Message);
        Assert.Contains("nothing was published", refusal.Message);
        // what to try: the record is the writer's fault, which the modder cannot fix, so the sentence says so
        Assert.EndsWith("because SkyWright cannot write this record yet (please report this message).", refusal.Message);
        Assert.DoesNotContain('\n', refusal.Message);
        Assert.Equal("untouched destination", File.ReadAllText(destination));
        Assert.False(File.Exists(staged));
    }

    [Fact]
    public void A_staged_patch_that_cannot_be_read_back_asks_to_write_again()
    {
        var staged = Plugin("staged.esp", "valid");
        using var held = new FileStream(staged, FileMode.Open, FileAccess.Read, FileShare.None);
        var refusal = Assert.Throws<InvalidOperationException>(() => PluginCompression.Verify(staged));
        Assert.StartsWith("The written patch 'staged.esp' could not be read back to be checked (", refusal.Message);
        Assert.EndsWith("); nothing was published; write it again.", refusal.Message);
        Assert.DoesNotContain('\n', refusal.Message);
    }

    [Fact]
    public void Valid_unknown_compressed_records_are_checked_and_publish_unchanged()
    {
        var staged = Plugin("staged.esp", "valid");
        var bytes = File.ReadAllBytes(staged);
        var checkedFile = PluginCompression.Verify(staged);
        Assert.Equal(3, checkedFile.Records); Assert.Equal(2, checkedFile.CompressedRecords);
        var destination = Path.Combine(_root, "output.esp");
        typeof(WriteEngine).GetMethod("CommitStagedPatch", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, new object[] { staged, destination });
        Assert.Equal(bytes, File.ReadAllBytes(destination));
    }

    public void Dispose() => Directory.Delete(_root, true);
}
