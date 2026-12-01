using SkyWright.Core;

namespace Workbench;

/// <summary>SkyWright's own index of a write target's load order, for the reads the app answers itself (the context
/// panel's doors, the record conflict view): the same plugins in the same order the in-process houseCARL service reads for
/// that target (its profile's lists through <see cref="Mo2LoadOrder"/>, explicit Data and mods folders, and MO2's overwrite
/// folder as the instance's settings name it, relocated or not), kept fresh the same way: the profile's lists are read
/// again on every capture, a changed plugin list builds a new index, and a changed plugin file is re-read
/// (<see cref="LoadOrderResolver.RefreshIfStale"/>). One per target for the whole app (<see cref="ProfileViews"/>).</summary>
internal sealed class ProfileView : IDisposable
{
    readonly WriteTarget _target;
    readonly object _gate = new();
    LoadOrderResolver? _resolver;
    IReadOnlyList<string> _paths = Array.Empty<string>();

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

    /// <summary>One captured build of the load order as it is on disk now.</summary>
    internal LoadOrderResolver.IndexView Capture()
    {
        lock (_gate) return Resolver().Capture();
    }

    /// <summary>The index of the load order as it is on disk now (built again when the plugin list changed, re-read where a
    /// plugin file changed), for a read that takes the resolver itself (the record conflict view's <c>ParentDelta.Plan</c>).</summary>
    internal LoadOrderResolver Resolver()
    {
        var paths = PathsNow();
        lock (_gate)
        {
            if (_resolver is null || !paths.SequenceEqual(_paths, StringComparer.OrdinalIgnoreCase))
            {
                _resolver?.Dispose();
                _resolver = LoadOrderResolver.Build(paths);
                _paths = paths;
            }
            else _resolver.RefreshIfStale();
            return _resolver;
        }
    }

    /// <summary>What the last <see cref="Resolver"/> built on: a new value when the plugin list or a plugin file changed.</summary>
    internal object? Stamp { get { lock (_gate) return _resolver is null ? null : (_resolver, _resolver.Epoch); } }

    public void Dispose()
    {
        lock (_gate) { _resolver?.Dispose(); _resolver = null; }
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
