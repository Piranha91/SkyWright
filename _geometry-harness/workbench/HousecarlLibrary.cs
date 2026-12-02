using SkyWright.Patch;
using HarnessShared;

namespace Workbench;

/// <summary>houseCARL's own tool code in this process for one write target (<see cref="HousecarlCalls"/>): calls run off
/// the calling thread and never on a window's thread; the service is closed only when no call is under way, and a
/// call after that is refused in one sentence.</summary>
internal sealed class HousecarlLibrary : IDisposable
{
    readonly LoadOrderService _svc;
    // calls share it; Dispose takes it alone, so the service is never closed under a call, nor used after
    readonly ReaderWriterLockSlim _use = new();
    int _disposed;

    /// <summary>What answers the calls (<see cref="HousecarlCalls.Identity"/>).</summary>
    internal static string Identity => HousecarlCalls.Identity;

    /// <summary>The houseCARL server assembly this process loaded.</summary>
    internal static string AssemblyPath => HousecarlCalls.AssemblyPath;

    HousecarlLibrary(LoadOrderService svc) => _svc = svc;

    /// <summary>A service over the target's explicit Data, mods and profile folders, its store and spilled results in
    /// <paramref name="dataDir"/>; one rulebook per process.</summary>
    internal static HousecarlLibrary Open(WriteTarget target, string dataDir, string corpusPath)
        => new(HousecarlCalls.Open(target.DataDir, target.ModsDir, target.ProfileDir, dataDir, corpusPath,
                                  instanceRoots: target.Folders.InstanceRoots));

    /// <summary>One tool call, run off the calling thread so a window never waits on houseCARL.</summary>
    internal Task<string> CallAsync(string tool, IReadOnlyDictionary<string, object?> args, CancellationToken ct = default)
        => Task.Run(() => Invoke(tool, args, ct), ct);

    /// <summary>The call itself (<see cref="HousecarlCalls.Invoke"/>); refused on a window's thread, and after <see cref="Dispose"/>.</summary>
    internal string Invoke(string tool, IReadOnlyDictionary<string, object?> args, CancellationToken ct = default)
    {
        if (OnWindowThread())
            throw new InvalidOperationException($"SkyWright's {tool} was called on a window's thread, where it would freeze the window; this is a fault in SkyWright, not in your load order.");
        _use.EnterReadLock();
        try
        {
            if (_disposed != 0)
                throw new InvalidOperationException($"SkyWright's {tool} was called after its profile was closed; open the profile again.");
            return HousecarlCalls.Invoke(_svc, tool, args, ct);
        }
        finally { _use.ExitReadLock(); }
    }

    /// <summary>The write into an existing plugin (<see cref="HousecarlCalls.InvokeEditing"/>), off the calling thread;
    /// only <see cref="ExistingPlugin.WriteAsync"/>'s write reaches it, after the switch, the refusals and the backup. The
    /// one place every route into a plugin's own file passes, so the Allow editing switch is read here, from the settings
    /// themselves: no caller can hand it a switch of its own.</summary>
    /// <para><paramref name="expectedPath"/>: the file the writer named before the backup; the write refuses under its own
    /// gate when its index names another one now (<see cref="SkyWright.Patch.InPlaceTargetMovedException"/>).</para>
    internal Task<string> CallEditingAsync(IReadOnlyDictionary<string, object?> args, CancellationToken ct = default, string? expectedPath = null)
    {
        if (!EditingSettings.Current.AllowEditing)
            return Task.FromException<string>(new InvalidOperationException(ExistingPlugin.Off(args.TryGetValue("in_place", out var p) && p is string { Length: > 0 } named ? named : "a plugin")));
        return Task.Run(() =>
        {
            _use.EnterReadLock();
            try
            {
                if (_disposed != 0)
                    throw new InvalidOperationException("The write into an existing plugin was asked for after its profile was closed; open the profile again.");
                return HousecarlCalls.InvokeEditing(_svc, args, ct, expectedPath);
            }
            finally { _use.ExitReadLock(); }
        }, ct);
    }

    /// <summary>The file the write into <paramref name="plugin"/> would go into, as the writer resolves it now, and its
    /// refusal before any byte changes (<see cref="HousecarlCalls.InPlaceTargetOf"/>), off the calling thread.</summary>
    internal Task<InPlaceTarget> InPlaceTargetAsync(string plugin, CancellationToken ct = default) => Task.Run(() =>
    {
        _use.EnterReadLock();
        try
        {
            if (_disposed != 0)
                throw new InvalidOperationException("The write into an existing plugin was asked for after its profile was closed; open the profile again.");
            return HousecarlCalls.InPlaceTargetOf(_svc, plugin);
        }
        finally { _use.ExitReadLock(); }
    }, ct);

    /// <summary>A fingerprint of houseCARL's code (<see cref="HousecarlCalls.IdentityOf"/>).</summary>
    internal static string IdentityOf(params string[] assemblies) => HousecarlCalls.IdentityOf(assemblies);

    /// <summary>A window's thread: a single-threaded apartment with a WPF dispatcher. A pool thread is never one, even when
    /// some code has attached a dispatcher to it (Dispatcher.CurrentDispatcher on a pool thread does that, for good).</summary>
    internal static bool OnWindowThread() =>
        Thread.CurrentThread.GetApartmentState() == ApartmentState.STA && System.Windows.Threading.Dispatcher.FromThread(Thread.CurrentThread) is not null;

    /// <summary>Waits for the calls under way, then closes the service; a later call is refused in one sentence. Refused
    /// on a window's thread, which must not wait on a read or an index build (<see cref="HousecarlWriters.RetireAll"/>
    /// closes on the pool).</summary>
    public void Dispose()
    {
        if (OnWindowThread())
            throw new InvalidOperationException("SkyWright's service was closed on a window's thread, where it would freeze the window until its calls end; this is a fault in SkyWright.");
        _use.EnterWriteLock();
        try { if (_disposed != 0) return; _disposed = 1; _svc.Dispose(); }
        finally { _use.ExitWriteLock(); }
    }
}
