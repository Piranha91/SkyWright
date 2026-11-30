using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using Xunit;

namespace SkyWright.Engine.Tests;

/// <summary>The prepared reader preserves the existing LoadDoors owner's directed facts, including absence.</summary>
public sealed class WorldReadDoorsTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "sw-door-read-" + Guid.NewGuid().ToString("N"));
    static readonly ModKey M = new("DoorRead", ModType.Master);
    static FormKey K(uint id) => new(M, id);
    static readonly FormKey Source = K(0x901), Far = K(0x902), EmptyLink = K(0x903), NoTeleport = K(0x904);
    readonly SkyrimMod _master;
    readonly string _path;
    readonly PlacedTeleport _expected;

    public WorldReadDoorsTests()
    {
        _master = new(M, WrPlugins.Rel);
        _master.Doors.Add(new Door(K(0x800), WrPlugins.Rel));
        var sourceCell = new Cell(K(0x810), WrPlugins.Rel) { Flags = Cell.Flag.IsInteriorCell };
        var farCell = new Cell(K(0x811), WrPlugins.Rel) { Flags = Cell.Flag.IsInteriorCell };
        PlacedObject DoorRef(FormKey key, P3Float pos)
        {
            var placed = new PlacedObject(key, WrPlugins.Rel) { Placement = new Placement { Position = pos } };
            placed.Base.SetTo(K(0x800)); return placed;
        }
        var source = DoorRef(Source, new(1, 2, 3));
        source.TeleportDestination = new TeleportDestination { Position = new(-100, 250, 40), Rotation = new(0.1f, -0.2f, 0.3f), Flags = TeleportDestination.Flag.NoAlarm };
        source.TeleportDestination.Door.SetTo(Far);
        _expected = LoadDoors.LinkOf(source)!.Value;
        sourceCell.Persistent.Add(source);
        var empty = DoorRef(EmptyLink, new(4, 5, 6));
        empty.TeleportDestination = new TeleportDestination { Position = new(7, 8, 9), Rotation = new(0, 0, 1) };
        sourceCell.Temporary.Add(empty);
        sourceCell.Temporary.Add(DoorRef(NoTeleport, new(10, 11, 12)));
        farCell.Temporary.Add(DoorRef(Far, new(900, 800, 700)));
        WrPlugins.FileInterior(_master, sourceCell); WrPlugins.FileInterior(_master, farCell);
        _path = WrPlugins.Save(_dir, _master);
    }

    [Fact]
    public void Cold_and_reused_files_preserve_directed_pose_rotation_flag_and_destination()
    {
        var cache = Path.Combine(_dir, "cache");
        foreach (int pass in new[] { 0, 1 })
        {
            var read = WorldRead.Open(new[] { _path }, cache);
            Assert.Equal(pass == 0 ? 1 : 0, read.Prepared);
            Assert.Equal(_expected, read.Lookup(Source)!.Ref!.Teleport);
            Assert.Equal(K(0x811), read.Lookup(Far)!.Cell);
            Assert.NotEqual(read.Lookup(Far)!.Ref!.Position, read.Lookup(Source)!.Ref!.Teleport!.Value.Arrival);
        }
    }

    [Fact]
    public void A_teleport_naming_no_door_is_distinct_from_an_absent_teleport()
    {
        var read = WorldRead.Open(new[] { _path }, Path.Combine(_dir, "cache"));
        var empty = Assert.IsType<PlacedTeleport>(read.Lookup(EmptyLink)!.Ref!.Teleport);
        Assert.True(empty.Door.IsNull);
        Assert.Equal(new Vec3(7, 8, 9), empty.Arrival);
        Assert.Equal(new Vec3(0, 0, 1), empty.Rotation);
        Assert.False(empty.NoAlarm);
        Assert.Null(read.Lookup(NoTeleport)!.Ref!.Teleport);
    }

    [Fact]
    public void Winning_removal_cannot_inherit_an_older_teleport()
    {
        var patch = new SkyrimMod(new ModKey("DoorPatch", ModType.Plugin), WrPlugins.Rel);
        var moved = new Cell(K(0x811), WrPlugins.Rel) { Flags = Cell.Flag.IsInteriorCell };
        var cleared = new PlacedObject(Source, WrPlugins.Rel) { Placement = new Placement { Position = new(30, 40, 50) } };
        cleared.Base.SetTo(K(0x800)); moved.Temporary.Add(cleared);
        moved.Temporary.Add(new PlacedObject(Far, WrPlugins.Rel) { IsDeleted = true });
        WrPlugins.FileInterior(patch, moved);
        var path = WrPlugins.Save(_dir, patch, _master);
        var read = WorldRead.Open(new[] { _path, path }, Path.Combine(_dir, "cache"));
        Assert.Null(read.Lookup(Source)!.Ref!.Teleport);
        Assert.Equal(K(0x811), read.Lookup(Source)!.Cell);
        Assert.True(read.Lookup(Far)!.Deleted);
        Assert.Equal(_expected, read.PluginCell(0, K(0x810))!.Refs.Single(r => r.FormKey == Source).Teleport);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
