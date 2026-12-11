using System.Globalization;
using System.Text.Json;
using HarnessShared;
using SkyWright.Core;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using ViewProbe;

namespace Workbench;

/// <summary>Item 5's answers for the workbench's write target (its arm's profile): the doors near a reference from
/// SkyWright's own query (<see cref="DoorsNear"/> over <see cref="ProfileView"/>, the same plugins the in-process service
/// reads); from that service (<see cref="PatchWriter"/>), <c>references=</c> for what names a reference, the door's <c>TeleportDestination</c>, a base's record type, and the
/// commit's placement check (F4) for the reference as drawn.</summary>
internal sealed class ServerContextSource : IContextSource
{
    readonly Task<PatchWriter> _writer;
    readonly Func<FormKey, RefPlacementEdit.Pose?> _drawn;

    /// <summary>Takes the writer on the UI thread, where it is started; the reads then run on the pool.</summary>
    internal ServerContextSource(Task<PatchWriter> writer, Func<FormKey, RefPlacementEdit.Pose?> drawn) { _writer = writer; _drawn = drawn; }

    async Task<JsonElement> Records(Dictionary<string, object?> args)
    {
        args["format"] = "json";
        args.TryAdd("max_chars", 1_000_000);
        var text = await (await _writer.ConfigureAwait(false)).CallAsync("housecarl_records", args).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(text);
        if (doc.RootElement.TryGetProperty("truncated", out var cut) && cut.ValueKind == JsonValueKind.True)
            throw new InvalidOperationException("SkyWright cut its answer short, so it is not read; reopen the scene to read it again.");
        return doc.RootElement.Clone();
    }

    static IEnumerable<JsonElement> Rows(JsonElement root, string name) =>
        root.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : Enumerable.Empty<JsonElement>();

    static string? S(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    Task<Dictionary<string, string>> Fields(string key, params string[] fields) => Fields(key, 3, fields);

    async Task<Dictionary<string, string>> Fields(string key, int depth, params string[] fields)
    {
        var root = await Records(new() { ["formids"] = new[] { key }, ["project"] = new Dictionary<string, object?> { ["form"] = "fields", ["fields"] = fields, ["depth"] = depth } });
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var r in Rows(root, "records"))
        {
            if (S(r, "error") is { } err) throw new InvalidOperationException($"SkyWright could not read {key}: {err}");
            foreach (var f in Rows(r, "fields"))
                if (S(f, "path") is { } p && f.TryGetProperty("value", out var v)) d[p] = v.ValueKind == JsonValueKind.String ? v.GetString()! : v.GetRawText();
        }
        return d;
    }

    /// <summary>The most rows one read lists; more are counted from the answer's total, never cut silently.</summary>
    internal const int Cap = 200;

    static int Total(JsonElement root, int listed) => root.TryGetProperty("total", out var t)
        ? t.ValueKind == JsonValueKind.Number ? t.GetInt32() : int.TryParse(t.GetString(), out var n) ? n : listed
        : listed;

    public async Task<IReadOnlyList<string>> DoorsNearAsync(FormKey key, double within) => (await DoorsNearCountedAsync(key, within)).Doors;

    public async Task<(IReadOnlyList<string> Doors, int NotListed)> DoorsNearCountedAsync(FormKey key, double within)
    {
        var (doors, notListed, _) = await DoorsNearReadAsync(key, within).ConfigureAwait(false);
        return (doors, notListed);
    }

    /// <summary>The doors near the reference, nearest first, at most <see cref="Cap"/>, from SkyWright's own index of the
    /// write target's load order; a refusal is thrown as its one sentence.</summary>
    public async Task<(IReadOnlyList<string> Doors, int NotListed, string? Unread)> DoorsNearReadAsync(FormKey key, double within)
    {
        var target = (await _writer.ConfigureAwait(false)).Target;
        return await Task.Run(() =>
        {
            var view = ProfileViews.For(target);   // the app's one index of this load order, shared with the record view
            using var held = view.Read();   // held while the doors are read: never disposed under this read
            var a = DoorsNear.Of(held.Resolver.Capture(), key, within, Cap);
            if (a.Refusal is { } why) throw new InvalidOperationException(why);
            return ((IReadOnlyList<string>)a.Listed.Select(FormIdToken.Of).ToList(), a.Total - a.Listed.Count, a.Unread);
        }).ConfigureAwait(false);
    }

    static readonly string[] NamingFields = { "EnableParent", "LinkedReferences", "ActivateParents", "TeleportDestination", "VirtualMachineAdapter" };

    public async Task<IReadOnlyList<(string Key, string Field)>> NamesAsync(FormKey key) => (await NamesCountedAsync(key)).Names;

    public async Task<(IReadOnlyList<(string Key, string Field)> Names, int NotListed)> NamesCountedAsync(FormKey key)
    {
        var root = await Records(new() { ["references"] = new[] { key.ToString() }, ["limit"] = Cap }).ConfigureAwait(false);
        var list = new List<(string, string)>();
        foreach (var m in Rows(root, "matches"))
        {
            if (S(m, "formid") is not { } id) continue;
            string type = S(m, "type") ?? "record", ed = S(m, "editorid") ?? "";
            if (type is "PlacedObject" or "PlacedNpc")
            {
                // the field of the referencer that holds the key, as the server reads it
                // depth 6 reaches a list element's link (ActivateParents.Parents[0].Reference at 4, a script property's
                // object, VirtualMachineAdapter.Scripts[0].Properties[0].Object, at 5); depth 3 stops at the element
                var f = await Fields(id, 6, NamingFields).ConfigureAwait(false);
                // the field's name without its element index (LinkedReferences[0].Reference names it as LinkedReferences)
                var hit = f.Where(kv => kv.Value.Contains(key.ToString(), StringComparison.OrdinalIgnoreCase))
                           .Select(kv => kv.Key.Split('.')[0].Split('[')[0]).Distinct().ToList();
                list.Add((id, hit.Count > 0 ? string.Join(", ", hit) : $"{type} (a field outside {string.Join(", ", NamingFields)})"));
            }
            else list.Add((id, ed.Length > 0 ? $"{type} {ed}" : type));
        }
        return (list, Math.Max(0, Total(root, Rows(root, "matches").Count()) - Rows(root, "matches").Count()));
    }

    public async Task<(string? FarDoor, string? FarCell, Vec3? Arrival)> DestinationAsync(string door)
    {
        var f = await Fields(door, "TeleportDestination").ConfigureAwait(false);
        if (!f.TryGetValue("TeleportDestination.Door", out var far)) return (null, null, null);
        // the doorstep a player arrives at coming out through this door is the FAR door's destination, not this door's own
        // (this door's TeleportDestination is the arrival point on the far side)
        var c = await Fields(far, "*parent.FormKey", "TeleportDestination").ConfigureAwait(false);
        Vec3? at = c.TryGetValue("TeleportDestination.Position", out var p) ? Parse(p) : null;
        return (far, c.TryGetValue("*parent.FormKey", out var cell) ? cell : null, at);
    }

    public async Task<string?> BaseTypeAsync(string key)
    {
        var f = await Fields(key, "Base").ConfigureAwait(false);
        if (!f.TryGetValue("Base", out var b) || b.Split(' ')[0] is not { Length: > 0 } bk) return null;
        var root = await Records(new() { ["formids"] = new[] { bk } }).ConfigureAwait(false);
        return Rows(root, "records").Select(r => S(r, "type")).FirstOrDefault(t => t is not null);
    }

    public async Task<string?> EnableParentAsync(FormKey key)
    {
        var f = await Fields(key.ToString(), "EnableParent").ConfigureAwait(false);
        return f.TryGetValue("EnableParent.Reference", out var r) ? r : f.TryGetValue("EnableParent", out var e) ? e : null;
    }

    /// <summary>The reference's own record as the server reads it (type, flags, enable parent, the door it leads to, its
    /// collision layer and whether that layer cuts the navmesh), and whether it is a large reference by the viewer's and the
    /// probes' rule (<see cref="LargeReferenceLists"/> over the write target's plugins).</summary>
    public async Task<DisableFacts> DisableFactsAsync(FormKey key)
    {
        var root = await Records(new() { ["formids"] = new[] { key.ToString() }, ["project"] = new Dictionary<string, object?>
            { ["form"] = "fields", ["fields"] = new[] { "MajorRecordFlagsRaw", "IsDeleted", "EnableParent", "TeleportDestination", "CollisionLayer", "Base", "Primitive", "MapMarker" }, ["depth"] = 3 } }).ConfigureAwait(false);
        string? type = null; var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var r in Rows(root, "records"))
        {
            if (S(r, "error") is { } err) throw new InvalidOperationException($"SkyWright could not read {key}: {err}");
            type = S(r, "type");
            foreach (var f in Rows(r, "fields"))
                if (S(f, "path") is { } p && f.TryGetProperty("value", out var v)) d[p] = v.ValueKind == JsonValueKind.String ? v.GetString()! : v.GetRawText();
        }
        if (type is null) throw new InvalidOperationException($"SkyWright's answer had no record for {key}; reopen the scene to read it again.");
        long raw = d.TryGetValue("MajorRecordFlagsRaw", out var rf) && long.TryParse(rf, out var n) ? n : 0;
        bool navcut = false;
        // XTRI is the collision layer's Index, not a link: the load order's COLL table says whether that layer cuts the navmesh
        // (B28: the winner by index, never any COLL record that once held it)
        if (d.TryGetValue("CollisionLayer", out var cl) && uint.TryParse(cl, out var index))
            navcut = (await CollisionLayersAsync().ConfigureAwait(false)).IsNavcut(index);
        // the base record: its type, EditorID and flags (the Is-Marker flag), by the same reader
        string? baseType = null, baseEdid = null, baseModel = null; long? baseRaw = null;   // null: the base's flags were not read, which is not "clear"
        if (d.TryGetValue("Base", out var bv) && System.Text.RegularExpressions.Regex.Match(bv, @"[0-9A-Fa-f]{6}:[^\s\)\]]+\.es[mpl]") is { Success: true } bm)
        {
            var b = await Records(new() { ["formids"] = new[] { bm.Value }, ["project"] = new Dictionary<string, object?>
                { ["form"] = "fields", ["fields"] = new[] { "EditorID", "MajorRecordFlagsRaw", "Model" }, ["depth"] = 2 } }).ConfigureAwait(false);
            foreach (var r in Rows(b, "records"))
            {
                baseType = S(r, "type");
                foreach (var f in Rows(r, "fields"))
                {
                    if (S(f, "path") is not { } p || !f.TryGetProperty("value", out var v)) continue;
                    var text = v.ValueKind == JsonValueKind.String ? v.GetString()! : v.GetRawText();
                    if (p == "EditorID") baseEdid = text;
                    else if (p == "MajorRecordFlagsRaw" && long.TryParse(text, out var n2)) baseRaw = n2;
                    else if (p == "Model.File" && text is { Length: > 0 } and not ("(absent)" or "null")) baseModel = text;
                }
            }
        }
        // a flag-clear base whose model the game does not draw is a marker too, by the probes' marker-model rule (M4c); a set
        // flag needs no mesh, and an unread base has no model to ask about. The mesh is read only when the nudge asks
        // (DisableFacts.BaseMarkerModel): a disable and the commit's disable gate read none and build no asset view (M4d)
        Func<bool?>? markerModel = null;
        if (baseRaw is { } clear && (clear & 0x00800000) == 0 && baseModel is { } model)
        {
            var t = (await _writer.ConfigureAwait(false)).Target;
            markerModel = () => MarkerModel(t, model);
        }
        static bool Present(Dictionary<string, string> d, string field) =>
            d.Any(kv => (kv.Key == field || kv.Key.StartsWith(field + ".", StringComparison.Ordinal)) && kv.Value is not ("(absent)" or "" or "null"));
        return new DisableFacts(key.ToString(), type, raw, d.TryGetValue("IsDeleted", out var del) && del == "True",
            d.TryGetValue("EnableParent.Reference", out var ep) ? ep : null,
            d.TryGetValue("TeleportDestination.Door", out var door) ? door : null,
            navcut, await LargeInAsync(key).ConfigureAwait(false), Array.Empty<(string, string)>(), 0)
        {
            BaseType = baseType, BaseEditorId = baseEdid, BaseMarkerFlag = baseRaw is { } br ? (br & 0x00800000) != 0 : null,
            MarkerModelRead = markerModel,
            Primitive = Present(d, "Primitive"), MapMarker = Present(d, "MapMarker"),
        };
    }

    /// <summary>How many times this source has asked whether a base's model is a marker model (each ask builds the asset view
    /// and reads the mesh); counted for the tests that show which presses ask it.</summary>
    internal int MarkerModelReads;

    /// <summary>The write target's asset view, as <see cref="BuildingMeshes.For(WriteTarget)"/> builds it; a test stands a
    /// failing build in here.</summary>
    internal Func<WriteTarget, BuildingMeshes> AssetView { get; init; } = BuildingMeshes.For;

    /// <summary>Whether a model is a marker model (<see cref="BuildingMeshes.MarkerModelOf"/>), over the write target's asset
    /// view (its profile's enabled mods and active archives) as it is NOW: CB1-3, the view is built afresh for every ask and
    /// the mesh read again, so a mesh replaced at the same path, an asset-only mod switched on, off or moved, an archive
    /// setting changed, or a mesh that could not be read before and can now, is what the answer rests on. Nothing is kept
    /// between presses (a view kept until a PLUGIN changed answered from a mesh no longer there); a batch nudge's asks share
    /// the batch's one view instead (RCB1-1, <see cref="OpenMarkerView"/>). Null (not known, so the name
    /// decides) when the asset view cannot be built; never an exception. Runs on the caller's thread: the nudge asks it on
    /// the pool, once per press (<see cref="NudgeRule.ReadAsync"/>).</summary>
    bool? MarkerModel(WriteTarget t, string model)
    {
        Interlocked.Increment(ref MarkerModelReads);
        // RCB1-1: inside a batch nudge, the batch's one view (opened by OpenMarkerView on this flow); otherwise this ask's own
        if (_batchView.Value is { } batch && batch.Of(this, t)) return batch.MarkerModelOf(model);
        try
        {
            using var assets = AssetView(t);
            return assets.MarkerModelOf(model);
        }
        catch (Exception) { return null; }   // an asset view that cannot be built leaves the model unknown (M4d)
    }

    /// <summary>The batch view open on the current flow (an async-local, so another press running beside it on the same source
    /// builds its own); null outside a batch.</summary>
    readonly AsyncLocal<MarkerView?> _batchView = new();

    /// <summary>RCB1-1 (CB2-1): opens ONE asset view for a whole batch nudge press. Its lifetime is explicit: it begins here, at
    /// the start of the batch's refusal reads (<see cref="NudgeRule.BatchRefusalsAsync"/>), and ends when the batch disposes
    /// it at the end of those reads; it is never kept across presses. The view is built at the batch's first marker ask
    /// (a batch with no flag-clear object that names a model builds none), and each object's mesh is resolved and its bytes
    /// read through it afresh; no marker decision is kept beyond the batch. If it cannot be built, every object of the batch
    /// is unknown (its name decides) and <see cref="MarkerView.Unread"/> says so once. A single nudge press opens none: its
    /// one ask builds its own view (<see cref="MarkerModel"/>).
    /// Limits, as the reviews word them: on results opened from a check, the marker check reads the check's own mod list
    /// (the staged profile), as the nudge's proof does, so a mesh-only mod enabled, disabled or moved in MO2 since the check is
    /// not seen until the results are opened again (RCB1-2); and the marker check runs when the nudge is pressed: a staged
    /// nudge is not marker-checked again at commit, so a mesh replaced between the press and Write patch is not checked
    /// again (RCB1-3).</summary>
    public MarkerView? OpenMarkerView()
    {
        var view = new MarkerView(this, AssetView, _batchView);
        _batchView.Value = view;
        return view;
    }

    /// <summary>One batch's asset view (<see cref="OpenMarkerView"/>).</summary>
    internal sealed class MarkerView : IDisposable
    {
        readonly ServerContextSource _owner;
        readonly Func<WriteTarget, BuildingMeshes> _build;
        readonly AsyncLocal<MarkerView?> _slot;
        readonly object _gate = new();
        WriteTarget? _target; BuildingMeshes? _view; bool _tried, _disposed;

        internal MarkerView(ServerContextSource owner, Func<WriteTarget, BuildingMeshes> build, AsyncLocal<MarkerView?> slot) { _owner = owner; _build = build; _slot = slot; }

        /// <summary>One plain sentence when the view could not be built; null when it was, or was never needed.</summary>
        internal string? Unread { get; private set; }

        /// <summary>Whether this view serves an ask of <paramref name="owner"/> for <paramref name="t"/>: the same source, still
        /// open, and the target it was built for (or not built yet).</summary>
        internal bool Of(ServerContextSource owner, WriteTarget t)
        {
            lock (_gate)
            {
                if (!ReferenceEquals(owner, _owner) || _disposed) return false;
                _target ??= t;
                return _target.Equals(t);
            }
        }

        internal bool? MarkerModelOf(string model)
        {
            lock (_gate)
            {
                if (!_tried)
                {
                    _tried = true;
                    try { _view = _build(_target!); }
                    catch (Exception ex)
                    {
                        Unread = $"the marker check could not read the load order's meshes and archives ({ex.Message}), so whether each object's model is a marker is unknown and its name decides; nudge again to read them again.";
                    }
                }
                if (_view is null) return null;
                try { return _view.MarkerModelOf(model); }
                catch (Exception) { return null; }   // as MarkerModel: never an exception
            }
        }

        public void Dispose()
        {
            lock (_gate) { _disposed = true; _view?.Dispose(); _view = null; }
            if (ReferenceEquals(_slot.Value, this)) _slot.Value = null;
        }
    }

    (IReadOnlyList<(string Path, DateTime Stamp)> Plugins, Dictionary<FormKey, LargeReferenceLists> Lists)? _large;
    (IReadOnlyList<(string Path, DateTime Stamp)> Plugins, CollisionLayerTable Table)? _coll;

    /// <summary>The load order's COLL table (SkyWright.Engine.CollisionLayerTable, the one builder: the later plugin wins an
    /// index), read from the write target's plugins in load order and kept until a plugin or the order changes.</summary>
    internal async Task<CollisionLayerTable> CollisionLayersAsync()
    {
        var t = (await _writer.ConfigureAwait(false)).Target;
        return await Task.Run(() =>
        {
            var paths = t.LoadOrder().OrderedPaths;
            var stamps = paths.Select(p => (p, File.GetLastWriteTimeUtc(p))).ToList();
            lock (this) if (_coll is { } c && c.Plugins.SequenceEqual(stamps)) return c.Table;
            var table = new CollisionLayerTable();
            foreach (var p in paths)
            {
                using var mod = Mutagen.Bethesda.Skyrim.SkyrimMod.CreateFromBinaryOverlay(p, Mutagen.Bethesda.Skyrim.SkyrimRelease.SkyrimSE);
                table.Note(mod);
            }
            lock (this) _coll = (stamps, table);
            return table;
        }).ConfigureAwait(false);
    }

    /// <summary>The worldspace whose large-reference lists list the reference, by the owner's selection rule (a root
    /// worldspace: the union of every plugin's copy; a child: its own copies' union), read from the write target's plugins
    /// in load order and kept until a plugin or the order changes.</summary>
    async Task<string?> LargeInAsync(FormKey key)
    {
        var t = (await _writer.ConfigureAwait(false)).Target;
        return await Task.Run(() =>
        {
            var paths = t.LoadOrder().OrderedPaths;
            var stamps = paths.Select(p => (p, File.GetLastWriteTimeUtc(p))).ToList();
            Dictionary<FormKey, LargeReferenceLists> lists;
            lock (this)
            {
                if (_large is { } c && c.Plugins.SequenceEqual(stamps)) lists = c.Lists;
                else
                {
                    lists = new();
                    foreach (var p in paths)
                    {
                        using var mod = Mutagen.Bethesda.Skyrim.SkyrimMod.CreateFromBinaryOverlay(p, Mutagen.Bethesda.Skyrim.SkyrimRelease.SkyrimSE);
                        foreach (var ws in mod.Worldspaces)
                        {
                            if (!lists.TryGetValue(ws.FormKey, out var l)) lists[ws.FormKey] = l = new LargeReferenceLists();
                            l.Observe(Path.GetFileName(p), ws);
                        }
                    }
                    _large = (stamps, lists);
                }
            }
            foreach (var (ws, l) in lists)
                if (l.Selected(FloorFeed.ReachChildUnion, RingReach.RootUsesUnion).Contains(key)) return ws.ToString();
            return null;
        }).ConfigureAwait(false);
    }

    public async Task<string?> MismatchAsync(FormKey key)
        => _drawn(key) is { } pose ? await (await _writer.ConfigureAwait(false)).PlacementMismatchAsync(key, pose).ConfigureAwait(false) : null;

    static Vec3? Parse(string s)
    {
        var parts = s.Trim('[', ']', '(', ')', ' ').Split(',');
        if (parts.Length != 3) return null;
        return float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
            && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
            && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var z) ? new Vec3(x, y, z) : null;
    }
}
