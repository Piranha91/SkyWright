using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;
using Xunit.Abstractions;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>The places an NPC is tried at lie 16 units apart from the least corner of the room's navmesh, so a scrap of navmesh nothing leads to moves all of them and changes nothing an NPC meets.</summary>
public class AccessGridShiftTests(ITestOutputHelper output)
{
    static NavShape Scrap(NavShape nav, Vector2 o) { nav.AddGrid(-256 - o.X, -256 - o.Y, -192 - o.X, -192 - o.Y, 0); return nav; }

    /// <summary>A chair in an alcove the mod's object closes, and a fix plugin that only moves the places tried: the row of that chair and that object says it still blocks.
    /// With the object taken out by the same fix, the same row says it is cleared and the chair works again, at either of two places tried that answer a narrow gap differently (the next test).</summary>
    [Theory]
    [InlineData(false, 5, 11)] [InlineData(true, 5, 11)] [InlineData(true, 13, 2)]
    public void A_fix_that_only_moves_the_places_tried_repairs_nothing_and_one_that_takes_the_object_out_does(bool remove, float x, float y)
    {
        using var s = new Scene("Gsr");
        var hall = s.BuildHall(); var m = s.F.Master;
        foreach (float at in new[] { 576f, 704 }) m.Wall(hall, new Vector2(at, 512), new Vector2(at, 384));
        var chair = s.L(m.Place(hall, s.F.Chair(), new Vector3(640, 470, 0), MathF.PI), "chair"); s.Focus(chair);
        var mod = s.F.Plugin("Mod"); var box = s.L(mod.Solid(hall, new(640, 392, 0), new(128, 16, 256)), "box");
        var fix = s.F.Plugin("Fix", [m, mod]); fix.Navmesh(hall, Scrap(s.HallNavWithDoor(), new(x, y)), hall.Navmesh);
        if (remove) fix.Remove(box);
        var before = s.Run(Cal.Test, [m, mod]);
        var after = NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod, fix], baseResult: before.Npc) with { FixPlugins = [fix.FileName] });
        var rec = AccessRecheck.Of(before.Join, after, null, fixPlugins: [fix.FileName]);
        Assert.Null(rec.Refusal);
        string said = s.RenderRecheck(before, rec, byIdentity: true); output.WriteLine(said);
        Assert.Contains($"NPC-ACCESS|sit|chair|npcs-in-room|-|box: cause {(remove ? "Cleared, use WorksAgain" : "StillBlocks, use StillOutOfReach")}", said);
        Assert.Equal(remove, Assert.Single(rec.Warnings).Cleared);
    }

    /// <summary>TODAY'S BEHAVIOUR, not what is wanted: the same plugins at two places the raster can start. Through a gap 8 units wide, face to face, the answer changes between a loss and a way that ends between two body widths;
    /// The loss reaches the modder as a warning. When where the raster starts no longer decides, an assertion that both agree replaces this.</summary>
    [Fact]
    public void The_same_plugins_can_be_answered_otherwise_where_the_raster_starts_otherwise()
    {
        string Run(Vector2 phase)
        {
            const float size = 768;
            using var s = new Scene("Gsp", "Skyrim"); var m = s.F.Master; var room = s.L(s.F.Room("Room"));
            s.L(m.Solid(room, new(size / 2, size / 2, -16), new(size, size, 16)), "floor");
            var key = m.Navmesh(room, NavShape.Grid(0, 0, size, size, 0, 64));
            s.Focus(s.L(m.Place(room, s.F.IdleMarker("Idle"), new Vector3(392, 392, 0)), "idle"));
            s.L(m.Actor(room, s.F.Npc("Guest").Npc, new Vector3(600, 200, 0)), "guest");
            var mod = s.F.Plugin("Mod");
            s.L(mod.Solid(room, new(480, 89.5f, 0), new(16, 243, 256)), "one"); s.L(mod.Solid(room, new(480, 509.5f, 0), new(16, 581, 256)), "two");
            var fix = s.F.Plugin("Fix"); fix.Navmesh(room, Scrap(NavShape.Grid(0, 0, size, size, 0, 64), phase), key);
            var run = s.Run(Cal.Test, [m, mod, fix]); var o = Assert.Single(run.Npc.Uses, u => s.InFocus(u.Use.Target)).Outcome; var join = run.Join;
            string said = $"{o.Kind} at {o.Step}; rows {join.Rows.Count} with a warning {join.Rows.Count(x => x.FindingId is not null)}; warnings {join.Warnings.Count}";
            output.WriteLine($"gap 8 u face to face, raster moved by {phase}: {said} {o.Reason?.Code}");
            foreach (var w in join.Warnings) output.WriteLine($"  the modder reads: {w.Words?.Title} {w.Words?.Change} {w.Words?.Repair}");
            return said;
        }
        Assert.Equal(("Lost at OnTheWay; rows 3 with a warning 3; warnings 1", "NotAssessed at OnTheWay; rows 0 with a warning 0; warnings 0"), (Run(new(5, 11)), Run(new(13, 2))));
    }
}
