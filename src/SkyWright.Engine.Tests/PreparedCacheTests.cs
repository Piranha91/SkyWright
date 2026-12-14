using Xunit;

namespace SkyWright.Engine.Tests;

[Trait("tier", "unit")]
public sealed class PreparedCacheTests
{
    [Fact]
    public void A_busy_cache_skips_maintenance_but_registers_a_lease_before_reading()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("wr-busy-");
        try
        {
            var reader = Guid.NewGuid();
            string gate = PreparedCache.GateName(root.FullName);
            string generation = Path.GetFileName(WorldReadFile.BuildFolder(root.FullName, WorldRead.Schema, reader));
            using var ready = new ManualResetEventSlim();
            using var done = new ManualResetEventSlim();
            bool timedOut = false;
            var owner = new Thread(() =>
            {
                using var mutex = new Mutex(true, gate);
                ready.Set();
                timedOut = !done.Wait(TimeSpan.FromSeconds(5));
                mutex.ReleaseMutex();
            });
            owner.Start();
            try
            {
                Assert.True(ready.Wait(TimeSpan.FromSeconds(5)));
                PreparedCache.Maintain(root.FullName, reader, ["A.esp"], [new string('a', 64)]);
                using var lease = EventWaitHandle.OpenExisting(gate + generation);
            }
            finally { done.Set(); owner.Join(); }
            Assert.False(timedOut);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void Pruning_keeps_current_plugins_busy_generations_recent_files_and_unrelated_data()
    {
        var root = Directory.CreateTempSubdirectory("wr-retention-");
        try
        {
            var now = DateTime.UtcNow;
            string FileOf(Guid reader, char id, int days)
            {
                var hash = new string(id, 64);
                string path = WorldReadFile.PathFor(root.FullName, hash, "A.esp", 9, reader);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using (var w = new BinaryWriter(File.Create(path)))
                {
                    w.Write("SWWORLD1"u8); w.Write(9); w.Write(reader.ToByteArray());
                    w.Write(Convert.FromHexString(hash)); w.Write(68L);
                }
                File.SetLastWriteTimeUtc(path, now.AddDays(-days));
                Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(path)!, now.AddDays(-days));
                return path;
            }
            var reader = Guid.NewGuid();
            string current = WorldReadFile.BuildFolder(root.FullName, 9, reader);
            string old = FileOf(Guid.NewGuid(), '1', 4), busy = FileOf(Guid.NewGuid(), '2', 4);
            string recent = FileOf(Guid.NewGuid(), '3', 0), used = FileOf(reader, '4', 5);
            string evict = FileOf(reader, '5', 4), keep = FileOf(reader, '6', 3);
            string locked = FileOf(Guid.NewGuid(), '7', 4);
            string late = FileOf(Guid.NewGuid(), '8', 4);
            int checks = 0;
            string other = Path.Combine(current, "notes.swr");
            File.WriteAllText(other, "keep");
            using var held = File.OpenRead(locked);
            PreparedCache.Prune(root.FullName, current, [used], now.AddDays(-1), 136, n =>
                Path.GetFileName(Path.GetDirectoryName(busy)) == n ||
                (Path.GetFileName(Path.GetDirectoryName(late)) == n && ++checks > 1));
            Assert.False(File.Exists(old));
            Assert.False(File.Exists(evict));
            foreach (var path in new[] { busy, late, recent, used, keep, locked, other }) Assert.True(File.Exists(path), path);
        }
        finally { root.Delete(true); }
    }
}
