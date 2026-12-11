using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 48: a navmesh row's two versions. A triangle is the same in both versions whatever its index and winding;
/// only the triangles one version lacks are tinted strongly; each version is lifted its own height, the second's edges
/// dashed; the colour presets are saved by name, the default writing nothing.</summary>
[Trait("tier", "unit")]
public sealed class NavCompareTests
{
    static readonly FormKey Nav = FormKey.Factory("105319:Skyrim.esm");

    /// <summary>A strip of <paramref name="n"/> squares 100 units wide at height <paramref name="z"/>, two triangles each.</summary>
    static NavmeshGeometry Strip(int n, float z = 0, bool reversed = false)
    {
        var v = new List<Vec3>(); var t = new List<NavTri>();
        for (int i = 0; i <= n; i++) { v.Add(new Vec3(i * 100, 0, z)); v.Add(new Vec3(i * 100, 100, z)); }
        for (int i = 0; i < n; i++)
        {
            short a = (short)(2 * i), b = (short)(2 * i + 1), c = (short)(2 * i + 2), d = (short)(2 * i + 3);
            t.Add(reversed ? new NavTri(c, b, a, 0) : new NavTri(a, b, c, 0));
            t.Add(reversed ? new NavTri(d, c, b, 0) : new NavTri(b, d, c, 0));
        }
        if (reversed) t.Reverse();
        return new NavmeshGeometry(Nav, v, t, new Vec3(0, 0, z), new Vec3(n * 100, 100, z));
    }

    [Fact]
    public void TheSameTriangleIsSharedWhateverItsIndexOrWinding()
    {
        var a = Strip(3);
        var b = Strip(4, reversed: true);                                  // one square more, wound and ordered the other way
        Assert.Equal((0, 2, 6), NavCompare.Compare(a, b));
        Assert.Equal((0, 0, 6), NavCompare.Compare(a, a));
        var lifted = Strip(3, z: 5);                                       // moved 5 units up: nothing shared
        Assert.Equal((6, 6, 0), NavCompare.Compare(a, lifted));
    }

    /// <summary>Where two versions differ is the centre of the triangles only one has: a strip of 3 squares against one of
    /// 4 differs in the fourth square (300..400 by 0..100), centre (350, 50).</summary>
    [Fact]
    public void WhereTwoVersionsDifferIsTheCentreOfTheTrianglesOnlyOneHas()
    {
        var nav = new NavCompare();
        nav.Show(Nav.ToString(), new NavCompare.Version("A.esp", Strip(3)), new NavCompare.Version("B.esp", Strip(4)));
        var d = nav.Differing()!.Value;
        Assert.Equal(2, d.Triangles);
        Assert.Equal(350f, d.Centre.X, 1); Assert.Equal(50f, d.Centre.Y, 1);
        Assert.True(d.Radius is > 60f and < 80f, $"radius {d.Radius}");
        nav.Show(Nav.ToString(), new NavCompare.Version("A.esp", Strip(3)), new NavCompare.Version("B.esp", Strip(3)));
        Assert.Null(nav.Differing());                                      // the same: nothing to frame
    }

    static NavmeshGeometry Moved(NavmeshGeometry m, float dx) => m with { Vertices = m.Vertices.Select(v => new Vec3(v.X + dx, v.Y, v.Z)).ToList() };

    /// <summary>C10: corners are matched by distance, within <see cref="NavCompare.MatchTolerance"/>. A tenth of a unit apart
    /// across a half-unit mark (100.45 and 100.55, which round to 100 and 101) is the same triangle; 0.9 apart within one
    /// unit's rounding (99.55 and 100.45, which both round to 100) is not.</summary>
    [Fact]
    public void CornersAreMatchedByDistanceNotByRounding()
    {
        Assert.Equal(0.25f, NavCompare.MatchTolerance);
        var a = Strip(3);
        Assert.Equal((0, 0, 6), NavCompare.Compare(Moved(a, 0.45f), Moved(a, 0.55f)));
        Assert.Equal((6, 6, 0), NavCompare.Compare(Moved(a, -0.45f), Moved(a, 0.45f)));
        Assert.Equal((0, 0, 6), NavCompare.Compare(Moved(a, 0f), Moved(a, 0.24f)));     // just inside the tolerance
        Assert.Equal((6, 6, 0), NavCompare.Compare(Moved(a, 0f), Moved(a, 0.26f)));     // just outside it
        var c = new NavCompare();
        c.Show(Nav.ToString(), new NavCompare.Version("SurWR.esp", Moved(a, 0.45f)), new NavCompare.Version("SkyrimSewers.esp", Moved(a, 0.55f)));
        var (fo, fs, so, ss, _, _) = c.Built();
        Assert.Equal((0, 6, 0, 6), (fo.Count / 18, fs.Count / 18, so.Count / 18, ss.Count / 18));
    }

    [Fact]
    public void OnlyTheTrianglesOneVersionLacksAreStrongAndEachVersionHasItsOwnLift()
    {
        var c = new NavCompare();
        c.Show(Nav.ToString(), new NavCompare.Version("SurWR.esp", Strip(3)), new NavCompare.Version("SkyrimSewers.esp", Strip(4)));
        var (fo, fs, so, ss, fe, se) = c.Built();
        int Tris(IReadOnlyList<float> f) => f.Count / 18;
        Assert.Equal(0, Tris(fo));                                         // the first has nothing the second lacks
        Assert.Equal(6, Tris(fs));
        Assert.Equal(2, Tris(so));                                         // the second's extra square, strong
        Assert.Equal(6, Tris(ss));
        // height is the second float of each corner (Y up): the first version 3 up, the second 7
        Assert.All(Enumerable.Range(0, fs.Count / 6), i => Assert.Equal(NavCompare.LiftFirst, fs[6 * i + 1]));
        Assert.All(Enumerable.Range(0, so.Count / 6), i => Assert.Equal(NavCompare.LiftSecond, so[6 * i + 1]));
        Assert.All(Enumerable.Range(0, fs.Count / 6), i => Assert.True(fs[6 * i + 4] > 0.99f));   // facing up, so it is drawn from above
        // the first's edges are whole; the second's are dashed into pieces at most 24 units long
        Assert.Contains(fe, e => (e.B - e.A).Length > 99);
        Assert.All(se, e => Assert.True((e.B - e.A).Length <= 24.01f));
        Assert.True(se.Count > fe.Count);
        var key = c.KeyEntries();
        Assert.Equal(3, key.Count);
        Assert.StartsWith("SurWR.esp's navmesh", key[0].Words);
        Assert.StartsWith("SkyrimSewers.esp's navmesh", key[1].Words);
        Assert.Equal(NavColours.Current.First, key[0].Colour);
        // RU1-5: the faint tint of the 6 triangles both have has its own entry, and every fill is said to be see-through
        Assert.Equal("In both versions, faint: 6", key[2].Words);
        Assert.All(key, k => Assert.Contains("the fill is see-through", k.Tip));
    }

    /// <summary>RU1-5: two of the first's triangles matching one of the second's: the faint entry gives each version's count.</summary>
    [Fact]
    public void RU1_5_the_key_names_the_faint_tint_of_the_triangles_both_versions_have_with_its_count()
    {
        var c = new NavCompare();
        c.Show(Nav.ToString(), new NavCompare.Version("A.esp", Tri(7.9f, copies: 2)), new NavCompare.Version("B.esp", Tri(8.1f)));
        var key = c.KeyEntries();
        Assert.Equal(3, key.Count);
        Assert.Equal("In both versions, faint: 2 of the first's, 1 of the second's", key[2].Words);
        Assert.DoesNotContain(NavColours.Current.FirstName, key[2].Words);    // no colour named in the entry's own words
    }

    /// <summary>C7: a row naming one plugin draws that plugin's version alone, in the first colour, never an invented second
    /// version; the sentence and the key say there is no other. The same when the other plugin it names has no version.</summary>
    [Fact]
    public void ARowNamingOnePluginDrawsItsVersionAloneAndSaysWhy()
    {
        var a = Strip(3);
        foreach (var second in new[] { "", "SurWR.esp" })
        {
            var (f, s, alone, said) = NavCompare.Arrange(Nav.ToString(), "SurWR.esp", a, second, null, null, standIn: false);
            Assert.Null(s);
            Assert.Same(a, f.Mesh);
            Assert.False(f.StandIn);
            Assert.Equal("Navmesh 105319:Skyrim.esm: SurWR.esp's version is drawn alone, as the row names no other plugin with a version of navmesh 105319:Skyrim.esm.", said);
            var c = new NavCompare();
            c.ShowAlone(Nav.ToString(), f, alone!);
            Assert.True(c.Shown);
            var (fo, fs, so, ss, fe, se) = c.Built();
            Assert.Equal(6, fo.Count / 18);                                 // every triangle in the first colour
            Assert.Empty(fs); Assert.Empty(so); Assert.Empty(ss); Assert.Empty(se);
            Assert.NotEmpty(fe);
            var key = Assert.Single(c.KeyEntries());
            Assert.Equal(NavColours.Current.First, key.Colour);
            Assert.Equal("SurWR.esp's navmesh, drawn alone", key.Words);
        }
        var none = NavCompare.Arrange(Nav.ToString(), "Skyrim.esm", a, "SkyrimSewers.esp", null, "SkyrimSewers.esp has no version of navmesh 105319:Skyrim.esm.", standIn: false);
        Assert.Null(none.Second);
        Assert.Equal("Navmesh 105319:Skyrim.esm: Skyrim.esm's version is drawn alone, as SkyrimSewers.esp has no version of navmesh 105319:Skyrim.esm.", none.Said);
        var two = NavCompare.Arrange(Nav.ToString(), "SurWR.esp", a, "SkyrimSewers.esp", Strip(4), null, standIn: false);
        Assert.Equal("SkyrimSewers.esp", two.Second!.Plugin);
        Assert.False(two.Second.StandIn);
    }

    /// <summary>C7: only the state tool's explicit picture call draws stand-ins: two copies of the one version, each with a
    /// different third of its triangles left out, so both colours show strong; both said as stand-ins.</summary>
    [Fact]
    public void StandInsForAPictureLeaveDifferentTrianglesOutOfEachSide()
    {
        var a = Strip(3);
        var (f, s, alone, said) = NavCompare.Arrange(Nav.ToString(), "SurWR.esp", a, null, null, null, standIn: true);
        Assert.Null(alone);
        Assert.True(f.StandIn); Assert.True(s!.StandIn);
        Assert.Equal((2, 2, 2), NavCompare.Compare(f.Mesh, s.Mesh));
        var c = new NavCompare();
        c.Show(Nav.ToString(), f, s);
        var (fo, _, so, _, _, _) = c.Built();
        Assert.Equal(2, fo.Count / 18);
        Assert.Equal(2, so.Count / 18);
        Assert.All(c.KeyEntries(), k => Assert.Contains("stand-in", k.Words));
        Assert.StartsWith("Navmesh 105319:Skyrim.esm: two stand-ins made from SurWR.esp's version (6 triangles), each leaving out a different third, for a picture", said);   // P8: the total
    }

    /// <summary>P8: "156 only in the first, 156 only in the second, 155 in both" read as wrong for a 156-triangle navmesh; the
    /// navmesh had 467 triangles, whose thirds are 156, 156 and 155. The sentence now gives the total.</summary>
    [Fact]
    public void StandInCountsAreThirdsOfTheNavmeshAndTheSentenceGivesItsTotal()
    {
        var a = Strip(234); a = a with { Triangles = a.Triangles.Take(467).ToList() };
        var (f, s, _, said) = NavCompare.Arrange(Nav.ToString(), "SurWR.esp", a, null, null, null, standIn: true);
        Assert.Equal((156, 156, 155), NavCompare.Compare(f.Mesh, s!.Mesh));
        Assert.Equal("Navmesh 105319:Skyrim.esm: two stand-ins made from SurWR.esp's version (467 triangles), each leaving out a different third, for a picture; 156 triangle(s) only in the first, 156 only in the second, 155 in both.", said);
    }

    /// <summary>One triangle whose centre is at (<paramref name="cx"/>, 0, 0): corners (cx-2, 0), (cx+1, 3), (cx+1, -3).</summary>
    static NavmeshGeometry Tri(float cx, int copies = 1)
    {
        var v = new List<Vec3> { new(cx - 2, 0, 0), new(cx + 1, 3, 0), new(cx + 1, -3, 0) };
        var t = Enumerable.Repeat(new NavTri(0, 1, 2, 0), copies).ToList();
        return new NavmeshGeometry(Nav, v, t, new Vec3(cx - 2, -3, 0), new Vec3(cx + 1, 3, 0));
    }

    /// <summary>R57: two versions of one triangle, 0.2 units apart, whose centres fall at x = 7.9 and 8.1, either side of
    /// the 8-unit candidate grid's line: found by the neighbouring cell's search and read "in both". And two of the
    /// first's triangles matching one of the second's are said per version, not as one count of the first's. Through
    /// <see cref="NavCompare.Arrange"/>, which gives the banner its sentence.</summary>
    [Fact]
    public void R57_a_shared_triangle_across_a_grid_line_is_in_both_and_the_sentence_says_whose_count_it_is()
    {
        Assert.Equal((0, 1), ((int)MathF.Floor(7.9f / 8f), (int)MathF.Floor(8.1f / 8f)));    // two grid cells
        var across = NavCompare.Arrange(Nav.ToString(), "A.esp", Tri(7.9f), "B.esp", Tri(8.1f), null, standIn: false);
        Assert.Equal("Navmesh 105319:Skyrim.esm: A.esp's version and B.esp's; 0 triangle(s) only in the first, 0 only in the second, 1 in both.", across.Said);
        var twoToOne = NavCompare.Arrange(Nav.ToString(), "A.esp", Tri(7.9f, copies: 2), "B.esp", Tri(8.1f), null, standIn: false);
        Assert.Equal("Navmesh 105319:Skyrim.esm: A.esp's version and B.esp's; 0 triangle(s) only in the first, 0 only in the second, 2 of the first's and 1 of the second's in both.", twoToOne.Said);
    }

    /// <summary>RU1-6: while a comparison is shown the key carries a note worded by the Navmesh layer's state: paused when the
    /// layer is on, off and not part of the comparison when it is off; no note with no comparison.</summary>
    [Fact]
    public void RU1_6_the_keys_note_says_the_navmesh_layers_state_while_a_comparison_is_shown()
    {
        Assert.Equal("Navmesh layer paused while the versions are shown", WorkbenchHost.NavLayerNote(true, true)?.Text);
        Assert.Equal("Navmesh layer off; not part of this comparison", WorkbenchHost.NavLayerNote(false, true)?.Text);
        Assert.Null(WorkbenchHost.NavLayerNote(true, false));
        Assert.Null(WorkbenchHost.NavLayerNote(false, false));
    }

    [Fact]
    public void ThePresetsAreSavedByNameAndTheDefaultWritesNothing()
    {
        Assert.Equal(5, NavColours.Presets.Count);
        Assert.Equal("Orange and violet", NavColours.Presets[0].Label);
        Assert.Null(NavColours.Word(NavColours.Presets[0]));
        Assert.Equal(NavColours.Presets[0], NavColours.Parse(null));
        foreach (var p in NavColours.Presets.Skip(1)) Assert.Equal(p, NavColours.Parse(NavColours.Word(p)));
        Assert.Throws<InvalidOperationException>(() => NavColours.Parse("plaid"));

        var dir = Path.Combine(Path.GetTempPath(), "sw-navcol-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, LauncherSettings.FileName);
            var s = new LauncherSettings("X:/Lab", "Default", "C:/Game", "X:/Out", null);
            Assert.Null(LauncherSettings.Save(path, s with { NavColours = NavColours.Word(NavColours.Presets[3]) }));
            Assert.Contains("\"magenta-green\"", File.ReadAllText(path), StringComparison.Ordinal);
            Assert.Equal(NavColours.Presets[3], NavColours.Parse(LauncherSettings.Load(path).Settings!.NavColours));
            Assert.Null(LauncherSettings.Save(path, s with { NavColours = NavColours.Word(NavColours.Presets[0]) }));
            Assert.DoesNotContain("navColours", File.ReadAllText(path), StringComparison.Ordinal);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    /// <summary>The navmesh check records no cell for its rows: the row opens the cell the checked plugin files the navmesh
    /// under, read from that plugin's file in the load order; a plugin with no version of it, or not in the order, finds none.</summary>
    [Fact]
    public void A_navmesh_row_with_no_cell_opens_the_cell_its_plugin_files_the_navmesh_under()
    {
        using var w = new WorldTreeWorld();
        Assert.Equal(WorldTreeWorld.Wild01.ToString(), Shell.NavmeshCellIn(w.Paths, WorldTreeWorld.NavWild, WorldTreeWorld.Base.FileName));
        Assert.Null(Shell.NavmeshCellIn(w.Paths, WorldTreeWorld.NavWild, WorldTreeWorld.Gone.FileName));   // overrides the cell, not the navmesh
        Assert.Null(Shell.NavmeshCellIn(w.Paths, WorldTreeWorld.NavWild, "NotInThisOrder.esp"));
    }

    /// <summary>A navmesh row opens in the 3D view though the check recorded no cell for it (its cell is found when it is
    /// opened), and its line says so; any other row with no cell still does not open.</summary>
    [Fact]
    public void A_navmesh_row_with_no_cell_opens_and_another_row_with_no_cell_does_not()
    {
        var nav = new FindingRow("geometry.navmesh-ownership", "EDGE-IDX", "Skyrim.esm", "SkyrimSewers.esp",
            "navmesh 0FC120:Skyrim.esm in WindhelmExterior01 (ext) edge-links 079BD9:Skyrim.esm triangle 57 of 57",
            "0FC120:Skyrim.esm", null, "the bundle records no cell for this reference", "finding", "edge-idx|0fc120");
        var clobbered = nav with { Kind = "CLOBBERED", Summary = "1 navmesh record(s) re-cut by SurWR.esp and then re-cut again by SkyrimSewers.esp", RefRole = "navmesh" };
        var other = nav with { CheckId = "geometry.route-cut", Kind = "Blocked", Summary = "0FC120:Skyrim.esm stands across the path", RefKey = "0FC120:Skyrim.esm" };
        Assert.True(nav.Opens); Assert.True(clobbered.Opens);
        Assert.False(other.Opens);
        Assert.Contains("opens in the 3D view", FindingWords.Line(new RankedFinding(1, nav, true, "", 25), manual: false));
        Assert.Contains("does not open in the 3D view", FindingWords.Line(new RankedFinding(2, other, true, "", 25), manual: false));
    }
}
