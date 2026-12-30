using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

namespace HarnessShared;

// What the order says of who may use a kind of furniture, for the NPC access check's list of interactions (NpcInteractions).
public sealed partial class AccessOrderRead
{
    static readonly FormKey ActorTypeNpc = FormKey.Factory("013794:Skyrim.esm");
    Dictionary<FormKey, List<FormKey>>? _furniturePlaced;
    readonly Dictionary<FormKey, bool> _ofCreatures = new();

    AccessBaseRecord? BaseOf(FormKey placed) => LastOf(placed) is { Interior: true } l && _interior.GetValueOrDefault(l.Cell) is { } seen
        && seen.SelectMany(x => x.Cp.Refs).LastOrDefault(r => r.FormKey == placed)?.Base is { } b && _bases.TryGetValue(b, out var v) ? v[^1].B : null;

    /// <summary>Whether the placed furniture is of a kind that states no actor keyword and that, wherever it is placed indoors, the records send animals or monsters to and never a person: a port, an ambush.
    /// A blank keyword alone says nothing (a throne has none), and creatures alone say nothing where the record asks for a person.</summary>
    public bool FurnitureOfCreatures(FormKey placed)
    {
        if (BaseOf(placed) is not { RecordType: "Furniture", InteractionKeyword: null } b) return false;
        if (_ofCreatures.TryGetValue(b.Key, out bool known)) return known;
        _furniturePlaced ??= _interior.Values.SelectMany(l => l).SelectMany(x => x.Cp.Refs).Where(r => !r.Deleted && r.Base is { } k && _bases.TryGetValue(k, out var v) && v[^1].B is { RecordType: "Furniture", InteractionKeyword: null })
            .GroupBy(r => r.Base!.Value).ToDictionary(g => g.Key, g => g.Select(r => r.FormKey).Distinct().ToList());
        var users = _furniturePlaced.GetValueOrDefault(b.Key, []).Select(UsersOf).ToList();
        return _ofCreatures[b.Key] = users.Any(u => u.Kind == AccessUsersKind.CreaturesOnly) && users.All(u => u.People.Count == 0);
    }

    /// <summary>Whether the placed object is a marker of a place and nothing else, so that a quest naming it may send somebody there.</summary>
    public bool IsPlaceMarker(FormKey placed) => BaseOf(placed) is { MarkerFlag: true, RecordType: "Static" };
}
