using Mutagen.Bethesda.Skyrim;

namespace HarnessShared;

// READING EACH PLUGIN FILE ONCE IN A RUN (plan 13.70 (1); stage S3 part a, turn 5): the arms of an evaluation share most of
// their plugin files; each file is opened and read into its extraction (AccessOrderRead.Extract) once, and every arm replays the
// extractions in its own order (AccessOrderRead.Walk).

/// <summary>Each plugin file read once within a run and shared by every arm that loads that file (plan 13.70 (1)): the file
/// opened once, and its extraction for a reading made once, by the file's resolved path and the name the order gives it. Each
/// arm still replays the extractions in its own order with its own masters (AccessOrderRead.Walk), so an arm that loads a plugin
/// from another file reads that file, and one that loads it in another place applies it there. Disposing closes the files.</summary>
public sealed class AccessPluginReads : IDisposable
{
    readonly Dictionary<string, ISkyrimModGetter> _mods = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<(string Path, string Name, AccessOrderRead.RoomsScope? Scope), AccessOrderRead.PluginExtract> _ex = new();

    /// <summary>Extractions read, and asked for again and reused.</summary>
    public int Reads { get; private set; }
    public int Reuses { get; private set; }

    public ISkyrimModGetter Open(string path)
    {
        string full = Path.GetFullPath(path);
        lock (_mods)
            return _mods.TryGetValue(full, out var m) ? m : _mods[full] = PluginOpen.Open(full, "npcaccessprobe's arm walk");
    }

    public AccessOrderRead.PluginExtract Extract(string path, string name, AccessOrderRead.RoomsScope? scope)
    {
        var key = (Path.GetFullPath(path).ToLowerInvariant(), name.ToLowerInvariant(), scope);
        lock (_ex)
        {
            if (_ex.TryGetValue(key, out var hit)) { Reuses++; return hit; }
            Reads++;
            return _ex[key] = AccessOrderRead.Extract(Open(path), name, scope);
        }
    }

    public void Dispose()
    {
        lock (_mods) { foreach (var m in _mods.Values) (m as IDisposable)?.Dispose(); _mods.Clear(); }
        lock (_ex) _ex.Clear();
    }
}
