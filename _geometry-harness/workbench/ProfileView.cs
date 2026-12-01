using SkyWright.Core;

namespace Workbench;

/// <summary>SkyWright's own index of a write target's load order, for the reads the app answers itself (the context
/// panel's doors, the record conflict view): the same plugins in the same order the in-process houseCARL service reads for
/// that target (its profile's lists through <see cref="Mo2LoadOrder"/>, explicit Data and mods folders, and MO2's overwrite
/// folder as the instance's settings name it, relocated or not), kept fresh the same way: the profile's lists are read
/// again on every capture, a changed plugin list builds a new index, and a changed plugin file is re-read
/// (<see cref="LoadOrderResolver.RefreshIfStale"/>). One per target for the whole app (<see cref="ProfileViews"/>). A reader
/// holds the index it reads for as long as it reads (<see cref="Read"/>): an index replaced meanwhile (the plugin list
/// changed, or the view was let go) is disposed only once its last reader is done, never under a plan.</summary>
internal sealed class ProfileView : IDisposable
{
    readonly WriteTarget _target;
    readonly object _gate = new();
    LoadOrderResolver? _resolver;
    IReadOnlyList<string> _paths = Array.Empty<string>();
    // how many readers hold each index, and the indexes replaced while held (disposed when their last reader is done)
    readonly Dictionary<LoadOrderResolver, int> _readers = new(ReferenceEqualityComparer.Instance);
    readonly HashSet<LoadOrderResolver> _retired = new(ReferenceEqualityComparer.Instance);

    /// <summary>Raised as an index is disposed (a test watches that none is disposed while a reader holds it).</summary>
    internal static event Action<LoadOrderResolver>? Disposing;

    internal ProfileView(WriteTarget target) => _target = target;

    internal WriteTarget Target => _target;

    /// <summary>The target's ordered plugin files, read now, as the service reads them.</summary>
    internal IReadOnlyList<string> PathsNow()
    {
        // the overwrite folder too, as the service reads it (LoadOrderService.WithExplicitPaths takes it from the same folders)
        var order = Mo2LoadOrder.Build(_target.ProfileDir, _target.ModsDir, _target.DataDir, _target.Folders.OverwriteDir);
        if (order.OrderedPaths.Count == 0)
            throw new InvalidOperationException($"the load order of {_target} lists no active plugins ({string.Join("; ", order.Warnings.DefaultIfEmpty("its plugins.txt and loadorder.txt list nothing"))}), so nothing near a reference can be read.");
        return order.OrderedPaths;
    }

    /// <summary>The index of the load order as it is on disk now (built again when the plugin list changed, re-read where a
    /// plugin file changed), held until the reader disposes what this returns (the record conflict view's plans, the doors).</summary>
    internal Reader Read()
    {
        var paths = PathsNow();
        lock (_gate)
        {
            if (_resolver is null || !paths.SequenceEqual(_paths, StringComparer.OrdinalIgnoreCase))
            {
                if (_resolver is { } old) Retire(old);
                _resolver = LoadOrderResolver.Build(paths);
                _paths = paths;
            }
            else _resolver.RefreshIfStale();
            _readers[_resolver] = _readers.GetValueOrDefault(_resolver) + 1;
            return new Reader(this, _resolver);
        }
    }

    /// <summary>One reader's hold on an index; disposing it lets the index go once nothing else holds it.</summary>
    internal sealed class Reader(ProfileView view, LoadOrderResolver resolver) : IDisposable
    {
        int _done;
        internal LoadOrderResolver Resolver => resolver;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) view.Release(resolver); }
    }

    // under _gate: an index no longer current is disposed now, or when its last reader is done
    void Retire(LoadOrderResolver r) { if (_readers.ContainsKey(r)) _retired.Add(r); else Free(r); }

    void Release(LoadOrderResolver r)
    {
        lock (_gate)
        {
            if (!_readers.TryGetValue(r, out var n)) return;
            if (n > 1) { _readers[r] = n - 1; return; }
            _readers.Remove(r);
            if (_retired.Remove(r)) Free(r);
        }
    }

    static void Free(LoadOrderResolver r) { Disposing?.Invoke(r); r.Dispose(); }

    /// <summary>What the last <see cref="Read"/> built on: a new value when the plugin list or a plugin file changed.</summary>
    internal object? Stamp { get { lock (_gate) return _resolver is null ? null : (_resolver, _resolver.Epoch); } }

    public void Dispose()
    {
        lock (_gate) { if (_resolver is { } r) Retire(r); _resolver = null; }
    }
}

/// <summary>The one <see cref="ProfileView"/> of the write target the app works on, shared by every read the app answers
/// itself (the context panel's doors, the record conflict view), so a load order is indexed once, not once per reader.</summary>
internal static class ProfileViews
{
    static readonly object Gate = new();
    // the most recently used first; a target not used for the last few is let go (its index freed)
    static readonly List<ProfileView> Views = new();
    const int Kept = 3;

    internal static ProfileView For(WriteTarget target)
    {
        lock (Gate)
        {
            var view = Views.FirstOrDefault(v => v.Target == target) ?? new ProfileView(target);
            Views.Remove(view);
            Views.Insert(0, view);
            while (Views.Count > Kept) { Views[^1].Dispose(); Views.RemoveAt(Views.Count - 1); }
            return view;
        }
    }
}
