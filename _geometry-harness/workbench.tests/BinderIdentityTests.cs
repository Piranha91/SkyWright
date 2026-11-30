using SkyWright.Patch;
using Xunit;

namespace WorkbenchTests;

/// <summary>The binder's identity (<see cref="HousecarlCalls.Identity"/>, which the app keeps with a written patch and the
/// in-process reader reports at initialize) covers every assembly whose code reads or writes a patch: the patch layer,
/// the core, and the run log, which holds AtomicFile, the commit step of every patch write (decoupling review 2bc, M1).
/// Each case works on the production list (<see cref="HousecarlCalls.AssemblyPaths"/>), never a hand-picked one.</summary>
[Trait("tier", "unit")]
public sealed class BinderIdentityTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-binder-identity-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    /// <summary>A copy of the production list's files in a folder of its own, in the same order.</summary>
    string[] CopyOfTheSet(string name)
    {
        var dir = Path.Combine(_root, name);
        Directory.CreateDirectory(dir);
        return HousecarlCalls.AssemblyPaths.Select(a => { var to = Path.Combine(dir, Path.GetFileName(a)); File.Copy(a, to); return to; }).ToArray();
    }

    [Fact]
    public void The_identity_covers_the_assembly_that_commits_a_patch()
    {
        var runLog = typeof(SkyWright.RunLog.AtomicFile).Assembly.Location;
        Assert.Contains(HousecarlCalls.AssemblyPaths, a => string.Equals(a, runLog, StringComparison.OrdinalIgnoreCase));
        Assert.Contains("SkyWright.RunLog.dll", HousecarlCalls.Identity);
    }

    [Fact]
    public void A_copy_of_the_set_names_the_same_identity_and_one_with_the_run_log_changed_names_another()
    {
        var same = CopyOfTheSet("same");
        Assert.Equal(HousecarlCalls.Identity, HousecarlCalls.IdentityOf(same));
        var changed = CopyOfTheSet("changed");
        var runLog = changed.Single(a => Path.GetFileName(a) == Path.GetFileName(typeof(SkyWright.RunLog.AtomicFile).Assembly.Location));
        using (var f = File.Open(runLog, FileMode.Open, FileAccess.ReadWrite)) { f.Seek(-1, SeekOrigin.End); int last = f.ReadByte(); f.Seek(-1, SeekOrigin.End); f.WriteByte((byte)(last ^ 0xFF)); }
        Assert.NotEqual(HousecarlCalls.Identity, HousecarlCalls.IdentityOf(changed));
    }
}
