using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using SkyWright.Core;
using Workbench;
using Xunit;

namespace WorkbenchTests;

public sealed class ScanJsonTests
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLinkW(string name, string source, IntPtr security);

    [Fact]
    public void Replacing_an_output_preserves_the_snapshot_and_counts_shared_bytes_once()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(dir.FullName, "probe.json"), copy = Path.Combine(dir.FullName, "snapshot.json.gz");
            File.WriteAllText(path, "{}");
            Assert.Equal(path, ScanJson.Pack(path));
            Assert.Equal("{}"u8.ToArray(), ScanJson.Read(path));
            var original = JsonSerializer.SerializeToUtf8Bytes(new string('a', 40000));
            File.WriteAllBytes(path, original);
            string file = ScanJson.Pack(path);
            Assert.False(File.Exists(path));
            Assert.True(CreateHardLinkW(copy, file, IntPtr.Zero));
            Assert.Equal(ScanStorage.StoredBytes(new FileInfo(file)), DiskUse.Measure(dir.FullName)!.Bytes);
            File.WriteAllText(path, JsonSerializer.Serialize(new string('b', 40000)));
            Assert.Equal(file, ScanJson.Pack(path));
            Assert.Equal(original, ScanJson.Read(copy));
            Assert.NotEqual(original, ScanJson.Read(file));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Census_reorders_repeats_and_changes_rows_and_checks_the_exact_baseline()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string folder = dir.CreateSubdirectory("state.switch-census").FullName;
            string Pack(string arm, int[] ids, string? hash = null)
            {
                string file = Path.Combine(folder, arm + ".json");
                byte[] raw = JsonSerializer.SerializeToUtf8Bytes(new { arm, switches = ids.Select(id => new { id, data = new string('x', 20000) }) });
                File.WriteAllBytes(file, raw);
                string packed = ScanJson.Pack(file, hash);
                Assert.Equal(file + ".gz", packed);
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(raw), JsonNode.Parse(ScanJson.Read(packed))));
                return packed;
            }
            var first = Pack("baseline", [1, 2, 3]);
            string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(first)));
            string next = Pack("candidate-01", [3, 1, 1, 4], hash);
            var delta = JsonNode.Parse(ScanJson.Inflate(File.OpenRead(next)))!;
            Assert.Equal(2, delta["switches"]![0]!.GetValue<int>());
            Assert.Equal(4, delta["switches"]![3]!["id"]!.GetValue<int>());
            delta["switches"]![0] = -1;
            using (var stream = new GZipStream(File.Create(next), CompressionLevel.Fastest))
                JsonSerializer.Serialize(stream, delta);
            Assert.Throws<InvalidDataException>(() => ScanJson.Read(next));
            next = Pack("candidate-02", [1, 3], hash);
            Pack("baseline", [1, 7, 3]);
            Assert.Throws<InvalidDataException>(() => ScanJson.Read(next));
        }
        finally { dir.Delete(true); }
    }
}
