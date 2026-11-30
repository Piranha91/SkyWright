using System.Collections.ObjectModel;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

/// <summary>Detached cell addresses for one immutable prepared read, shared by independent graph searches.
/// This indexes headers only: no geometry is decoded and no reachability result is shared.</summary>
public sealed class OcclusionNavDirectory
{
    readonly IReadOnlyList<WorldPluginCell>[] _tables;
    readonly IReadOnlyDictionary<FormKey, IReadOnlyList<int>>[] _rows;
    readonly IReadOnlyDictionary<FormKey, IReadOnlyList<(int Plugin, int Row, WorldPluginCell Cell)>> _worlds;
    public WorldRead Read { get; }
    public int CellCount { get; }
    public OcclusionNavDirectory(WorldRead read)
    {
        Read = read ?? throw new ArgumentNullException(nameof(read));
        _tables = Enumerable.Range(0, read.PluginNames.Count)
            .Select(p => (IReadOnlyList<WorldPluginCell>)Array.AsReadOnly(read.PluginCells(p).ToArray())).ToArray();
        CellCount = _tables.Sum(t => t.Count);
        _rows = _tables.Select(t => (IReadOnlyDictionary<FormKey, IReadOnlyList<int>>)new ReadOnlyDictionary<FormKey, IReadOnlyList<int>>(
            t.Select((cell, row) => (cell.Cell, Row: row)).GroupBy(c => c.Cell).ToDictionary(g => g.Key,
                g => (IReadOnlyList<int>)Array.AsReadOnly(g.Select(c => c.Row).ToArray())))).ToArray();
        _worlds = new ReadOnlyDictionary<FormKey, IReadOnlyList<(int Plugin, int Row, WorldPluginCell Cell)>>(
            _tables.SelectMany((t, p) => t.Select((cell, row) => (Plugin: p, Row: row, Cell: cell)))
                .Where(c => !c.Cell.Interior).GroupBy(c => c.Cell.Worldspace).ToDictionary(g => g.Key,
                    g => (IReadOnlyList<(int, int, WorldPluginCell)>)Array.AsReadOnly(g.ToArray())));
    }
    public WorldPluginCell Cell(int plugin, int row) => _tables[plugin][row];
    public IReadOnlyList<int> Rows(int plugin, FormKey cell) => _rows[plugin].GetValueOrDefault(cell) ?? Array.Empty<int>();
    public IReadOnlyList<(int Plugin, int Row, WorldPluginCell Cell)> Exterior(FormKey world)
        => _worlds.GetValueOrDefault(world) ?? Array.Empty<(int, int, WorldPluginCell)>();
}
