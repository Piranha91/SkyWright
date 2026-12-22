using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

/// <summary>Runs only when ACCESS_GAME_DATA names the game's Data folder (it reads Skyrim.esm there, writes nothing).</summary>
public sealed class AccessGameDataFactAttribute : FactAttribute
{
    public AccessGameDataFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("ACCESS_GAME_DATA") is not { Length: > 0 } d || !File.Exists(Path.Combine(d, "Skyrim.esm")))
            Skip = "set ACCESS_GAME_DATA to the game's Data folder (holding Skyrim.esm) to read the real furniture markers and lock records";
    }
}

// The furniture markers and lock records the scene reads, on the base game's own records (Skyrim.esm, read only). Values were
// first read off the file by a reflection scan (stage S1); these tests hold the reader to them.
[Trait("tier", "real-run")]
public class AccessRealRecordTests
{
    static ISkyrimModGetter Skyrim() =>
        SkyrimMod.CreateFromBinaryOverlay(Path.Combine(Environment.GetEnvironmentVariable("ACCESS_GAME_DATA")!, "Skyrim.esm"), SkyrimRelease.SkyrimSE);

    static FormKey K(uint id) => new(new ModKey("Skyrim", ModType.Master), id);

    [AccessGameDataFact]
    public void NobleChair02Front_allows_only_its_front_and_CommonChair01_its_three_sides()
    {
        using var mod = (IDisposable)Skyrim();
        var m = (ISkyrimModGetter)mod;
        var noble = AccessOrderRead.Markers(m.Furniture.First(f => f.FormKey == K(0x0C2A01)));
        var only = Assert.Single(noble);
        Assert.True(only.Enabled); Assert.Equal("Sit", only.Animation);
        Assert.Equal(AccessEntrySides.Front | AccessEntrySides.Right | AccessEntrySides.Left, only.Sides);
        Assert.Equal(AccessEntrySides.Front, only.Allowed);
        var common = Assert.Single(AccessOrderRead.Markers(m.Furniture.First(f => f.FormKey == K(0x02EC1C))));
        Assert.Equal(AccessEntrySides.Front | AccessEntrySides.Right | AccessEntrySides.Left, common.Allowed);
        var lean = Assert.Single(AccessOrderRead.Markers(m.Furniture.First(f => f.FormKey == K(0x052FF5))));
        Assert.Equal("Lean", lean.Animation);
        Assert.Equal(3, AccessOrderRead.Markers(m.Furniture.First(f => f.FormKey == K(0x02E6CF))).Count);
    }

    [AccessGameDataFact]
    public void Lock_records_keep_the_stored_level_and_key()
    {
        using var mod = (IDisposable)Skyrim();
        var m = (ISkyrimModGetter)mod;
        var want = new HashSet<FormKey> { K(0x013DD2), K(0x09BE57), K(0x05D394) };
        var got = new Dictionary<FormKey, AccessLockRecord>();
        foreach (var r in m.EnumerateMajorRecords<IPlacedObjectGetter>())
            if (want.Contains(r.FormKey) && r.Lock is { } l) got[r.FormKey] = AccessOrderRead.Lock(l);
        Assert.Equal(new AccessLockRecord(0, K(0x0B8764), false), got[K(0x013DD2)]);     // DragonBridgeLylvieveHouseDoor
        Assert.Equal(new AccessLockRecord(0, K(0x08B232), false), got[K(0x05D394)]);     // CWPrisonerDoor1FortNeugrad
        Assert.Equal(255, got[K(0x09BE57)].Level);
        Assert.Null(got[K(0x09BE57)].Key);
    }
}
