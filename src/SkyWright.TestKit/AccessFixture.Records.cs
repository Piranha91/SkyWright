using System.Numerics;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

namespace SkyWright.TestKit;

// Records the access scene reads that the first fixture did not write (stage S1): a door with a lock record (XLOC: Mutagen's
// PlacedObject.Lock, LockData { Level, Key, Flags }), a furniture base whose record states its markers (Mutagen's
// Furniture.Markers: FurnitureMarker { Enabled, EntryPoints { Type, Points }, DisabledEntryPoints }), an idle marker base, and
// a furniture or static base override in another plugin. The API was confirmed by reflection on Mutagen 0.54.4's assembly.

/// <summary>One marker as a furniture record states it: enabled, the animation type, the entry sides (Furniture.Entry flags:
/// Front 1, Behind 2, Right 4, Left 8, Up 16) and the sides it disables.</summary>
public sealed record FixtureRecordMarker(bool Enabled, Furniture.AnimationType Animation, Furniture.Entry Sides, Furniture.Entry Disabled = 0, bool Field = true);

public sealed partial class FixturePlugin
{
    /// <summary>A door of <paramref name="doorBase"/> with a lock record: <paramref name="level"/> is Mutagen's LockLevel
    /// (RequiresKey is the stored byte 255), with an optional key and the leveled flag.</summary>
    public FixtureRef LockedDoor(FixtureRoom room, FormKey doorBase, Vector3 at, float yaw, LockLevel level, FormKey? key = null, bool leveled = false)
    {
        var r = Ref(NewKey(), doorBase, at, yaw, 1);
        r.Lock = new LockData { Level = level, Flags = leveled ? LockData.Flag.LeveledLock : 0 };
        if (key is { } k) r.Lock.Key.SetTo(k);
        Cell(room).Persistent.Add(r);
        return new FixtureRef(r.FormKey, doorBase, room, at, yaw);
    }

    /// <summary>A door of <paramref name="doorBase"/> whose record says whether it starts open, with an optional lock level (and key) and an optional owner.</summary>
    public FixtureRef DoorOf(FixtureRoom room, FormKey doorBase, Vector3 at, float yaw, bool startsOpen = false, LockLevel? level = null, FormKey? key = null, FormKey? owner = null, float scale = 1)
    {
        var r = Ref(NewKey(), doorBase, at, yaw, scale);
        r.IsOpenByDefault = startsOpen;
        if (level is { } l) r.Lock = new LockData { Level = l };
        if (key is { } k) r.Lock!.Key.SetTo(k);
        if (owner is { } o) r.Owner.SetTo(o);
        Cell(room).Persistent.Add(r);
        return new FixtureRef(r.FormKey, doorBase, room, at, yaw);
    }

    /// <summary>Say in this plugin whether an existing placed door starts open (an override of it with nothing else changed, or with a move <paramref name="to"/> another place).</summary>
    public void StartsOpen(FixtureRef door, bool open, Vector3? to = null)
    {
        var r = Ref(door.Key, door.Base, to ?? door.Position, door.Yaw, 1);
        r.IsOpenByDefault = open;
        Cell(door.Room!).Persistent.Add(r);
    }

    /// <summary>Hang a door this plugin placed on another reference that switches it on and off.</summary>
    public void Parent(FixtureRef door, FixtureRef on)
    {
        var r = (PlacedObject)Cell(door.Room!).Persistent.Single(x => x.FormKey == door.Key);
        r.EnableParent = new EnableParent(); r.EnableParent.Reference.SetTo(on.Key);
    }

    /// <summary>Place a reference initially disabled by its own placer (not an override).</summary>
    public FixtureRef PlaceDisabled(FixtureRoom room, FormKey baseKey, Vector3 at, float yaw = 0)
    {
        var r = Ref(NewKey(), baseKey, at, yaw, 1);
        r.SkyrimMajorRecordFlags |= SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled;
        Cell(room).Temporary.Add(r);
        return new FixtureRef(r.FormKey, baseKey, room, at, yaw);
    }

    /// <summary>Lock the other end of an existing placed door (an override of it in this plugin, a lock added).</summary>
    public void Lock(FixtureRef door, LockLevel level, FormKey? key = null)
    {
        if (door.IsActor || door.Room is null) throw new InvalidOperationException("the fixture locks placed doors in rooms only");
        var r = Ref(door.Key, door.Base, door.Position, door.Yaw, 1);
        r.Lock = new LockData { Level = level };
        if (key is { } k) r.Lock.Key.SetTo(k);
        Cell(door.Room).Persistent.Add(r);
    }
}

public sealed partial class AccessFixture
{
    /// <summary>A seat whose record states its markers (index i of <paramref name="markers"/> is the model's marker i), with
    /// the model's entries as <see cref="Chair"/> makes them.</summary>
    public FormKey ChairWithRecordMarkers(string name, IReadOnlyList<FixtureEntry> entries, IReadOnlyList<FixtureRecordMarker> markers, string layer = Static)
    {
        var path = Mesh(name.ToLowerInvariant(), new FixtureMesh([new FixtureBox(new(-24, -24, 0), new(24, 24, 40), layer)], entries));
        var f = new Furniture(BaseKey(), Rel) { EditorID = _prefix + name, Model = new Model { File = path }, Markers = new() };
        foreach (var m in markers) f.Markers.Add(Marker(m));
        return AddBase(f);
    }

    /// <summary>A plugin's override of a furniture base that keeps its model and states other markers (the entry sides a
    /// mod changes in the record, plan 2.1's base record override).</summary>
    public void OverrideChairMarkers(FixturePlugin plugin, FormKey chairBase, string modelPath, IReadOnlyList<FixtureRecordMarker> markers)
    {
        var f = new Furniture(chairBase, Rel) { EditorID = _edids[chairBase], Model = new Model { File = modelPath }, Markers = new() };
        foreach (var m in markers) f.Markers.Add(Marker(m));
        plugin.Mod.Furniture.Add(f);
    }

    static FurnitureMarker Marker(FixtureRecordMarker m) => new()
    {
        Enabled = m.Enabled,
        EntryPoints = m.Field ? new EntryPoints { Type = m.Animation, Points = m.Sides } : null,
        DisabledEntryPoints = new EntryPoints { Type = m.Animation, Points = m.Disabled },
    };

    /// <summary>An idle marker base (no model: an idle marker is a point an NPC stands at).</summary>
    /// <summary>A plugin's override of a static base with another model: a base record change shared by every placed copy.</summary>
    public void OverrideStatic(FixturePlugin plugin, FormKey staticBase, string meshName, FixtureMesh mesh) =>
        plugin.Mod.Statics.Add(new Static(staticBase, Rel) { EditorID = _edids[staticBase], Model = new Model { File = Mesh(meshName.ToLowerInvariant(), mesh) } });

    public FormKey IdleMarker(string name = "IdleMarker")
    {
        var r = new IdleMarker(BaseKey(), Rel) { EditorID = _prefix + name };
        Master.Mod.IdleMarkers.Add(r);
        _edids[r.FormKey] = r.EditorID!;
        return r.FormKey;
    }

    /// <summary>A static base whose record carries the Is-Marker header flag (an editor marker), with a readable model.</summary>
    public FormKey EditorMarkerStatic(string name = "XMarker")
    {
        var path = Mesh(name.ToLowerInvariant(), new FixtureMesh([], []));
        var s = new Static(BaseKey(), Rel) { EditorID = _prefix + name, Model = new Model { File = path } };
        s.MajorRecordFlagsRaw |= (int)SkyWright.Engine.EnableState.IsMarkerFlag;
        return AddBase(s);
    }

    /// <summary>A key base (for a locked door's key).</summary>
    public FormKey KeyBase(string name = "Key")
    {
        var k = new Key(BaseKey(), Rel) { EditorID = _prefix + name };
        Master.Mod.Keys.Add(k);
        _edids[k.FormKey] = k.EditorID!;
        return k.FormKey;
    }
}
