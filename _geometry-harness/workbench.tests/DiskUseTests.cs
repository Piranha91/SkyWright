using System.Security.Cryptography;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The launcher's disk line: what the Work Folder and the Output Folder hold, in plain words with their paths,
/// and that reading it changes nothing on the disk.</summary>
public sealed class DiskUseTests(Xunit.Abstractions.ITestOutputHelper outputLog)
{
    // NTFS reports the original length while a write is cached. Flush only test-owned copies
    // before asserting their final sizes. The launcher's folder measurement stays read-only.
    static void FlushCopy(string path)
    {
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Write);
        RandomAccess.FlushToDisk(file);
    }

    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void The_verified_run_copy_opens_the_same_objects_and_cells_in_a_new_scan_folder()
    {
        var source = new DirectoryInfo(Environment.GetEnvironmentVariable("WB_RUNCOPY_BUNDLE")!).Parent!.Parent!.Parent!;
        Assert.True(File.Exists(Path.Combine(source.FullName, "entry.json")));
        var root = Directory.CreateTempSubdirectory("wb-scan-copy-");
        try
        {
            var scan = Path.Combine(root.FullName, "20261214T010001Z");
            bool compressed = ScanStorage.Create(scan);
            long logical = 0;
            int files = 0;
            foreach (var file in source.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                var dest = Path.Combine(scan, Path.GetRelativePath(source.FullName, file.FullName));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                file.CopyTo(dest);
                FlushCopy(dest);
                using var a = file.OpenRead();
                using var b = File.OpenRead(dest);
                Assert.Equal(SHA256.HashData(a), SHA256.HashData(b));
                logical += file.Length;
                files++;
            }
            long stored = DiskUse.Measure(scan)!.Bytes;
            outputLog.WriteLine($"Files {files}, logical {logical}, stored {stored}, Windows compression {compressed}");
            if (compressed) Assert.True(stored < logical);

            BundleConflicts Open(string folder, string verdict) => BundleConflicts.Open(
                Path.Combine(folder, "run", "bundle", "evidence"), "candidate-01", Path.Combine(root.FullName, verdict),
                RunEngine.OfBuiltIn(TestBuild.Runcontrol));
            var oldScan = Open(source.FullName, "old.json");
            var newScan = Open(scan, "new.json");
            foreach (var mode in new[] { ReportMode.LoadOrder, ReportMode.Everything })
            {
                var before = oldScan.In(mode);
                var after = newScan.In(mode);
                Assert.NotEmpty(before.Rows);
                Assert.NotEmpty(before.Findings);
                Assert.Equal(before.Rows.Select(Context), after.Rows.Select(Context));
                Assert.Equal(before.Findings.Select(Finding), after.Findings.Select(Finding));
                outputLog.WriteLine($"{mode} matched {after.Rows.Count} conflicts and {after.Findings.Count} findings");
            }
            static object Context(ConflictRow r) => new { r.Identity, r.Cell, r.PairCells, r.RefKey, r.OtherKey, r.Summary, r.Standing };
            static object Finding(FindingRow r) => new { r.Identity, r.Cell, r.PairCells, r.RefKey, r.OtherKey, r.Opens,
                r.IsNavmeshRow, r.OtherTriangle, r.A, r.B, r.WhyNot, r.Summary, r.Standing };
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void A_long_folder_is_reserved_even_when_compression_is_unavailable()
    {
        var root = Directory.CreateTempSubdirectory("wb-long-");
        try
        {
            var scan = Path.Combine(root.FullName, new string('a', 150), new string('b', 150), "20261214T010000Z");
            bool enabled = ScanStorage.Create(scan, p => { Assert.True(Directory.Exists(p)); return false; });
            Assert.False(enabled);
            Assert.Contains("unavailable", ScanStorage.CompressionNote(enabled));
            File.WriteAllText(Path.Combine(scan, "entry.json"), "{}");
            Assert.Throws<InvalidOperationException>(() => ScanStorage.Create(scan));
            Assert.Equal(2, DiskUse.Measure(scan)!.Bytes);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void Only_new_scans_inherit_compression_and_the_disk_line_counts_the_stored_bytes()
    {
        var root = Directory.CreateTempSubdirectory("wb-scan-storage-");
        try
        {
            var before = root.Attributes;
            string scan = Path.Combine(root.FullName, "20261214T010000Z");
            bool compressed = ScanStorage.Create(scan);
            string eval = Directory.CreateDirectory(Path.Combine(scan, "run", "evaluation")).FullName;
            string bundle = Directory.CreateDirectory(Path.Combine(scan, "run", "bundle", "evidence")).FullName;
            var source = Path.Combine(eval, "data.json");
            var copy = Path.Combine(bundle, "data.json");
            string data = new('a', 1 << 20);
            File.WriteAllText(source, data);
            File.Copy(source, copy);
            FlushCopy(source);
            FlushCopy(copy);
            Assert.Equal(before & FileAttributes.Compressed, root.Attributes & FileAttributes.Compressed);
            Assert.Throws<InvalidOperationException>(() => ScanStorage.Create(scan));
            Assert.Equal(data, File.ReadAllText(source));
            var sizes = new[] { source, copy }.Select(p => ScanStorage.StoredBytes(new FileInfo(p))).ToArray();
            Assert.Equal(sizes.Sum(), DiskUse.Measure(root.FullName)!.Bytes);
            if (compressed) Assert.All(sizes, size => Assert.InRange(size, 1, data.Length - 1));
            else Assert.Equal(data.Length * 2, sizes.Sum());
            File.WriteAllText(source, "resumed");
            Assert.Equal(data, File.ReadAllText(copy));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void The_line_names_each_folder_its_size_and_what_the_work_folder_holds_and_reading_it_changes_nothing()
    {
        var root = Path.Combine(Path.GetTempPath(), "hc-wb-diskuse-" + Guid.NewGuid().ToString("N"));
        try
        {
            string work = Path.Combine(root, "Work"), output = Path.Combine(root, "Output");
            var files = new Dictionary<string, int>
            {
                [Path.Combine(work, "20261101T100000Z", "run", "bundle.json")] = 2 << 20,
                [Path.Combine(work, "20261102T100000Z", "run", "bundle.json")] = 1 << 20,
                [Path.Combine(work, "20261103T100000Z", "entry.json")] = 1000,
                [Path.Combine(work, "trials", "20261127T200000Z-1", "1", "WbTrial.esp")] = 2000,
                [Path.Combine(work, "trials", "20261127T200100Z-2", "1", "WbTrial.esp")] = 2000,
                [Path.Combine(work, "nudge-20261127T200000Z", "answer.json")] = 300,
                [Path.Combine(work, "not-a-scan", "x.txt")] = 10,
                [Path.Combine(output, "houseCARL - WbRe", "WbRe.esp")] = 3 << 20,
            };
            foreach (var (f, n) in files) { Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllBytes(f, new byte[n]); }
            string Print(string f) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))) + "|" + File.GetLastWriteTimeUtc(f).Ticks;
            var before = files.Keys.ToDictionary(f => f, Print);

            var w = DiskUse.Measure(work)!; var o = DiskUse.Measure(output)!;
            Assert.Equal((3, 2, 1), (w.Scans, w.TrialAsks, w.Nudges));
            Assert.Equal(files.Where(kv => kv.Key.StartsWith(work + Path.DirectorySeparatorChar)).Sum(kv => (long)kv.Value), w.Bytes);
            Assert.Equal(3L << 20, o.Bytes);
            var said = DiskUse.Sentence(work, w, output, o);
            Assert.Equal("Work folder uses 3 MB (3 scans, 2 trial runs, 1 nudge). Output folder uses 3 MB. Files are kept until you remove them.", said);

            foreach (var f in files.Keys) Assert.True(File.Exists(f) && Print(f) == before[f], $"{f} was changed or removed by reading the sizes");
            Assert.Null(DiskUse.Measure(Path.Combine(root, "absent")));
            Assert.Equal("", DiskUse.Sentence(null, null, null, null));
        }
        finally { Directory.Delete(root, true); }
    }
}
