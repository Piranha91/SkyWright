using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Core;
using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Contracts;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Stage S3 part a, turn 6: the NPC check over its saved results (HarnessShared.AccessSavedRun), through the real scene source
// as npcaccessprobe --check --saved-results runs it. A second run with nothing changed reuses every room; a change judges again
// exactly the rooms whose key names the changed part, and says which part; undoing it reuses the old result; a stopped or
// failed room is never reused; a reused result is byte-equal to a fresh one.

public class AccessSavedRunTests
{
    sealed class Closer(IEnumerable<ISkyrimModGetter> mods) : IDisposable
    {
        public void Dispose() { foreach (var m in mods) (m as IDisposable)?.Dispose(); }
    }

    /// <summary>Opens an arm's plugins from the fixture's folder; a model's identity is its shape's digest, with " changed"
    /// added for the models <paramref name="changed"/> names (their bytes changed between runs). With <paramref name="provider"/>,
    /// a model it names is supplied by that provider instead, and the identity is the one the real source writes. A setup
    /// <paramref name="refused"/> gives a reason for (by the label it is opened as and how often that was asked, this time included) cannot be opened.</summary>
    sealed class Opener(Scene s, Func<string, bool>? changed = null, Func<string, string?>? provider = null, Func<string, int, string?>? refused = null) : IAccessArmOpener
    {
        readonly Dictionary<string, int> _asked = new(StringComparer.Ordinal);
        public AccessOpenedArm Open(string label, IReadOnlyList<string> plugins, IReadOnlyList<string> mods, string? candidatePath)
        {
            if (refused?.Invoke(label, _asked[label] = _asked.GetValueOrDefault(label) + 1) is { } no) throw new IOException(no);
            var byName = s.Order.Paths.ToDictionary(p => p.Key.FileName.String, p => p.Value, StringComparer.OrdinalIgnoreCase);
            var paths = plugins.Select(p => byName[p]).ToList();
            var opened = paths.Select(p => (ISkyrimModGetter)SkyrimMod.CreateFromBinaryOverlay(p, AccessFixture.Rel)).ToList();
            var read = AccessOrderRead.Walk(opened, plugins.ToList());
            var reader = s.ReaderFor(plugins.ToHashSet(StringComparer.OrdinalIgnoreCase));
            AccessShapeRead Shape(string path) => reader(path) is { } f
                ? new AccessShapeRead(path, provider?.Invoke(path) ?? f.Provider,
                                      AccessSceneBuilder.FactsSha256(f) + (provider is not null && changed?.Invoke(path) == true ? "-changed" : ""), f, null)
                : new AccessShapeRead(path, null, null, null, "no file of this path is in the load order");
            return provider is not null ? new AccessOpenedArm(read, opened, paths, Shape, p => p, new Closer(opened))
                : new AccessOpenedArm(read, opened, paths, Shape, p => p, new Closer(opened))
                { Undone = skip => read.Undone(skip, p => AccessOrderRead.Extract(opened[p], plugins[p], null)), ModelDigest = m => $"{Shape(m).Provider}|{Shape(m).ContentSha256}{(changed?.Invoke(m) == true ? " changed" : "")}" };
        }
    }

    sealed record Fixture(Scene S, FixturePlugin Sel, FixturePlugin Later, FixtureRoom Hall, FixtureRoom Den) : IDisposable
    {
        public void Dispose() => S.Dispose();
        public string HallKey => Hall.Cell.ToString();
        public string DenKey => Den.Cell.ToString();
    }

    /// <summary>Two chair halls, Hall and Den, each with its own door outdoors and three chairs; the selected plugin Sel moves
    /// Den's third chair to x <paramref name="selX"/>; the plugin Later (not selected) moves Hall's first chair.</summary>
    static Fixture Build(float selX = 1300)
    {
        var s = new Scene("Sv1");
        var hall = s.BuildChairHall("Hall");
        var hallChairs = s.Chairs(hall, count: 3);
        var den = s.BuildChairHall("Den");
        var denChairs = s.Chairs(den, count: 3);
        var sel = s.F.Plugin("Sel");
        sel.Move(denChairs[2], new Vector3(selX, 600, 0));
        var later = s.F.Plugin("Later");
        later.Move(hallChairs[0], new Vector3(1100, 700, 0));
        s.NotSelected.Add(later);
        return new Fixture(s, sel, later, hall, den);
    }

    /// <summary>The model files each room's scene reads in the combined setup, read by the scene builder (not by the key).</summary>
    static Func<string, IReadOnlyList<string>> Scenes(Fixture f, IReadOnlyList<FixturePlugin> order)
    {
        var s = f.S;
        var selected = s.Selected(order);
        var orders = new AccessArmOrders(AccessArmOrders.CurrentSchema, AccessArmOrders.InPlace, new AccessArmRef(AccessArms.WithoutSelection, "previous.json"),
                                         new AccessArmRef(AccessArms.Combined, "candidate.json"),
                                         selected.Select(p => new AccessArmSelectionMod(p.FileName, [p.FileName], [])).ToList());
        var src = new AccessRealScenes(orders, order.Where(p => !selected.Contains(p)).Select(p => p.FileName).ToList(), [],
                                       order.Select(p => p.FileName).ToList(), [], new Opener(s), null, null);
        s.Opened.Add(src);
        var view = src.Build(AccessArms.Combined, []).View!;
        return room => view.Scene(room)!.ShapesRead.Select(x => x.Path).ToList();
    }

    static readonly AccessRunParts Parts = new("engine-1", "reader-1", "calibration-1", "markers-1", "options-1");

    internal sealed record Ran(AccessCheckResult Result, IReadOnlyList<AccessRoomReuse> Rooms, string Fresh, string? SaveProblem)
    {
        /// <summary>The setups the run asked for, and how each was answered.</summary>
        public IReadOnlyList<(string Arm, string How)> Setups { get; init; } = [];
        /// <summary>The uses as a scan without saved results gives them.</summary>
        public IReadOnlyList<AccessUseResult> FreshUses { get; init; } = [];
        public AccessRoomReuse Of(string room) => Rooms.Single(r => r.Room == room);
        public IReadOnlyList<string> WithoutAKey { get; init; } = [];
        public int WithoutAKeyCounted { get; init; }
    }

    /// <summary>One run of the check over the saved results in <paramref name="store"/>, and the check's own answers on the same
    /// order without them.</summary>
    static Ran Go(Fixture f, IReadOnlyList<FixturePlugin> order, string store, AccessRunParts? parts = null, bool verify = false,
                  Func<string, bool>? changed = null, TimeSpan? budget = null, bool fail = false, Func<string, string?>? provider = null,
                  IReadOnlyDictionary<string, IReadOnlySet<string>>? ways = null, Action? during = null,
                  Func<string, int, string?>? refused = null, Func<string, string>? label = null) =>
        Go(f.S, f.S.Input(Cal.Test, order), order, store, _ => parts ?? Parts, _ => ways, verify, changed, budget, fail, provider, during, refused, label);

    /// <summary>The same on a scene of the test's own, with the check's input and, from the source, the parts of the run's key and
    /// the ways to each room's named uses given by the test.</summary>
    internal static Ran Go(Scene s, AccessCheckInput fixture, IReadOnlyList<FixturePlugin> order, string store, Func<AccessCheckInput, AccessRunParts> parts,
                           Func<AccessRealScenes, IReadOnlyDictionary<string, IReadOnlySet<string>>?> ways, bool verify = false,
                           Func<string, bool>? changed = null, TimeSpan? budget = null, bool fail = false, Func<string, string?>? provider = null,
                           Action? during = null, Func<string, int, string?>? refused = null, Func<string, string>? label = null,
                           IReadOnlySet<string>? judged = null, IReadOnlySet<string>? readable = null, Action<string>? naming = null, NpcAccessOptions? options = null,
                           Action<AccessCheckInput>? inputs = null)
    {
        var selected = s.Selected(order);
        var orders = new AccessArmOrders(AccessArmOrders.CurrentSchema, AccessArmOrders.InPlace, new AccessArmRef(AccessArms.WithoutSelection, "previous.json"),
                                         new AccessArmRef(AccessArms.Combined, "candidate.json"),
                                         selected.Select(p => new AccessArmSelectionMod(label?.Invoke(p.FileName) ?? p.FileName, [p.FileName], [])).ToList());
        var (table, _) = PrimitiveSolidity.ReadFile(Path.Combine(AccessTestCalibrationGuardTests.BuildData(), "primitive-solidity.json"));
        AccessRealScenes Source()
        {
            var src = new AccessRealScenes(orders, order.Where(p => !selected.Contains(p)).Select(p => p.FileName).ToList(), [],
                                           order.Select(p => p.FileName).ToList(), [], new Opener(s, changed, provider, refused), table, null);
            s.Opened.Add(src);
            src.Judge = judged;
            return src;
        }
        var source = Source();
        fixture = fixture with { Cells = readable };
        var run = new AccessSavedRun(source, orders, readable, parts(fixture), store, verify, ways(source));
        // the inputs the check judges, not the one the test made: the rooms and the bodies in them are read from the plugins here
        var input = fixture with { Scenes = source, Arms = source.Selection }; inputs?.Invoke(input);
        var (result, rooms) = run.Finish(() => { during?.Invoke(); return fail ? throw new IOException("the check failed")
                                                       : NpcAccessCheck.Run(input, options ?? new NpcAccessOptions { Budget = budget, Naming = naming }); });
        Assert.All(rooms, r => AccessSavedResultsTests.Plain(r.Why));
        var other = Source(); other.Judge = judged;
        var again = fixture with { Scenes = other, Arms = other.Selection }; inputs?.Invoke(again);
        var without = NpcAccessCheck.Run(again);
        return new Ran(result, rooms, AccessSavedRun.Answers(without), run.SaveProblem) { WithoutAKey = run.RoomsWithoutAKey, WithoutAKeyCounted = run.KeyWork.RoomsWithoutAKey, FreshUses = without.Uses, Setups = source.Log.Select(l => (l.Arm, l.How)).ToList() };
    }

    /// <summary>A mod's label and a record's model path hold any text, the characters that part a key's name among it: the results are saved
    /// and used again, and the names in the key give the label and the path as they are.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Any_text_in_a_mods_label_or_in_a_models_path_is_saved_and_reused(bool inLabel)
    {
        using var f = Build();
        using var store = new StoreDir();
        const string label = "Town > interiors | 50%";
        string path = "";
        if (!inLabel)
        {
            f.Sel.Place(f.Den, f.S.F.StaticOf("Odd>name%003E", new FixtureMesh([new FixtureBox(new(-8, -8, 0), new(8, 8, 8), "Static")], [])), new Vector3(60, 60, 0));
            path = Assert.Single(Scenes(f, [f.S.F.Master, f.Sel])(f.DenKey), p => p.Contains('>'));
        }
        var order = new[] { f.S.F.Master, f.Sel };
        Func<string, string>? named = inLabel ? _ => label : null;
        var first = Go(f, order, store, label: named);
        Assert.All(first.Rooms, r => { Assert.True(r.Saved && r.Complete); Assert.Null(r.Why); });
        Assert.Empty(first.WithoutAKey);
        var parts = AccessSavedResults.LatestParts(store, f.DenKey)!.Select(AccessKeyPart.Read).ToList();
        if (inLabel) Assert.Contains(new(AccessKeyPart.Inputs, AccessPreviousState.ModsOwnArm(label).Key, f.DenKey), parts);
        else Assert.Contains(new(AccessKeyPart.Model, null, path), parts);
        var second = Go(f, order, store, label: named);
        Assert.All(second.Rooms, r => Assert.True(r.Reused, $"{r.Place} was judged again: {r.Why}"));
        Assert.Equal((first.Fresh, first.Fresh), (AccessSavedRun.Answers(first.Result), AccessSavedRun.Answers(second.Result)));
    }

    /// <summary>What fails while one room's key is made costs that room's saving alone: the check goes on, the room's row says in one sentence
    /// that its result was not saved and why, the other room is saved and used again, and every answer is that of a scan without saved
    /// results. When the failure is over, the room is saved too.</summary>
    [Fact]
    public void A_room_whose_key_cannot_be_made_is_not_saved_and_the_others_are()
    {
        using var f = Build();
        using var store = new StoreDir();
        f.Sel.Place(f.Den, f.S.F.BoxStatic(new(33, 33, 33)), new Vector3(60, 60, 0));
        var order = new[] { f.S.F.Master, f.Sel };
        var scenes = Scenes(f, order);
        string path = Assert.Single(scenes(f.DenKey).Except(scenes(f.HallKey), StringComparer.OrdinalIgnoreCase), p => p.Contains("33x33x33", StringComparison.Ordinal));
        bool Fails(string m) => m.Equals(path, StringComparison.OrdinalIgnoreCase) ? throw new InvalidDataException("the forced failure\r\nof one model.") : false;
        foreach (bool hallReused in new[] { false, true })
        {
            var ran = Go(f, order, store, changed: Fails);
            Assert.Equal(ran.Fresh, AccessSavedRun.Answers(ran.Result));
            Assert.Equal((hallReused, true), (ran.Of(f.HallKey).Reused, ran.Of(f.HallKey).Saved));
            string why = $"The result of {ran.Of(f.DenKey).Place} ({f.DenKey}) was not saved, because what the mods place in it could not be read (the forced failure of one model); it is checked again in the next scan.";
            Assert.Equal((false, false, why), (ran.Of(f.DenKey).Reused, ran.Of(f.DenKey).Saved, ran.Of(f.DenKey).Why));
            Assert.Equal([why], ran.WithoutAKey);
            Assert.Equal((1, (string?)null), (ran.WithoutAKeyCounted, ran.SaveProblem));
            Assert.Null(AccessSavedResults.LatestParts(store, f.DenKey));
        }
        var mended = Go(f, order, store);
        Assert.Equal((true, false, true, 0), (mended.Of(f.HallKey).Reused, mended.Of(f.DenKey).Reused, mended.Of(f.DenKey).Saved, mended.WithoutAKeyCounted));
        Assert.All(Go(f, order, store).Rooms, r => Assert.True(r.Reused, $"{r.Place} was judged again: {r.Why}"));
    }

    /// <summary>A store folder of its own, removed after the test.</summary>
    internal sealed class StoreDir : IDisposable
    {
        public readonly string Path = Directory.CreateTempSubdirectory("sw-saved-run-").FullName;
        public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
        public static implicit operator string(StoreDir d) => d.Path;
    }

    [Fact]
    public void A_second_run_with_nothing_changed_reuses_every_room_with_the_answers_of_a_fresh_run()
    {
        using var f = Build();
        using var store = new StoreDir();
        var order = new[] { f.S.F.Master, f.Sel };
        var first = Go(f, order, store);
        Assert.Contains(first.Rooms, r => r.Room == f.HallKey);
        Assert.Contains(first.Rooms, r => r.Room == f.DenKey);
        Assert.All(first.Rooms, r => { Assert.False(r.Reused); Assert.Null(r.Why); Assert.True(r.Saved && r.Complete); });
        Assert.Equal(first.Fresh, AccessSavedRun.Answers(first.Result));
        Assert.Contains(first.Result.Uses, u => u.Cell == f.HallKey);
        Assert.Contains(first.Result.Uses, u => u.Cell == f.DenKey);

        var second = Go(f, order, store);
        Assert.All(second.Rooms, r => Assert.True(r.Reused, $"{r.Place} was judged again: {r.Why}"));
        Assert.Equal(first.Fresh, AccessSavedRun.Answers(second.Result));

        // verifying: every room judged afresh, each result byte-equal to the saved one it would have reused
        var third = Go(f, order, store, verify: true);
        Assert.All(third.Rooms, r => Assert.True(r.SameAsSaved, $"{r.Place}: the fresh result differs from the saved one"));
        Assert.Equal(first.Fresh, AccessSavedRun.Answers(third.Result));
    }

    /// <summary>The saved results removed between two scans, or while one runs after it found some of them: every room's answers are a fresh
    /// run's, and the results are saved again for the next scan.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Saved_results_that_are_removed_are_made_again_with_the_same_answers(bool during)
    {
        using var f = Build();
        using var store = new StoreDir();
        var order = new[] { f.S.F.Master, f.Sel };
        var moved = new[] { f.S.F.Master, f.Later, f.Sel };
        Go(f, order, store);
        void Remove() { Directory.Delete(store.Path, true); Assert.False(Directory.Exists(store.Path)); }
        if (!during) Remove();
        // the later plugin moves a chair of one room, so with the results still there one room is reused and one judged
        var ran = Go(f, moved, store, during: during ? Remove : null);
        Assert.Equal(during ? 1 : 0, ran.Rooms.Count(r => r.Reused));
        Assert.Equal(ran.Fresh, AccessSavedRun.Answers(ran.Result));
        Assert.Null(ran.SaveProblem);
        var next = Go(f, moved, store);
        Assert.Equal(during ? 1 : 2, next.Rooms.Count(r => r.Reused));
        Assert.Equal(ran.Fresh, AccessSavedRun.Answers(next.Result));
        Assert.All(Go(f, moved, store).Rooms, r => Assert.True(r.Reused, $"{r.Place} was judged again: {r.Why}"));
    }

    /// <summary>A room whose folder of saved results is a link is judged afresh with its reason, what is behind the link stays, and the other
    /// room is reused as ever.</summary>
    [Fact]
    public void A_room_whose_saved_results_are_behind_a_link_is_judged_afresh_and_the_others_are_reused()
    {
        using var f = Build();
        using var store = new StoreDir();
        using var outside = new StoreDir();
        var order = new[] { f.S.F.Master, f.Sel };
        Go(f, order, store);
        string at = Directory.GetDirectories(store.Path).Single(d => Path.GetFileName(d).StartsWith(f.HallKey[..6], StringComparison.Ordinal)), kept = Assert.Single(Directory.GetFiles(at));
        File.WriteAllText(Path.Combine(outside.Path, Path.GetFileName(kept)), "cut");
        Directory.Delete(at, true);
        AccessSavedUseTests.Junction(at, outside.Path);
        try
        {
            var ran = Go(f, order, store);
            Assert.Equal("cut", File.ReadAllText(Assert.Single(Directory.GetFiles(outside.Path))));
            Assert.Equal((false, false), (ran.Of(f.HallKey).Reused, ran.Of(f.HallKey).Saved));
            Assert.Contains($"{at} is a link to another place and was left alone", ran.Of(f.HallKey).Why);
            Assert.True(ran.Of(f.DenKey).Reused, $"Den was judged again: {ran.Of(f.DenKey).Why}");
            Assert.Null(ran.SaveProblem);
            Assert.Equal(ran.Fresh, AccessSavedRun.Answers(ran.Result));
        }
        finally { Directory.Delete(at); }
    }

    /// <summary>Why a use was lost rests on rooms the key does not name, and the measurements that prove its repairs belong to the run
    /// that made them: a room with a lost use is judged in every run, and the whole result is the fresh one, proofs included.</summary>
    [Fact]
    public void A_room_with_a_lost_use_is_judged_again_every_time_and_its_proofs_hold()
    {
        using var f = Build();
        using var store = new StoreDir();
        f.Sel.Navmesh(f.Den, f.S.HallNavWithDoor((x, y) => x > 512 && x < 576));
        var order = new[] { f.S.F.Master, f.Sel };
        var first = Go(f, order, store);
        Assert.Contains(first.Result.Uses, u => u.Cell == f.DenKey && u.Outcome.Kind == AccessOutcomeKind.Lost && u.Search is not null);
        Assert.Equal(first.Fresh, AccessSavedRun.Answers(first.Result));
        var second = Go(f, order, store);
        Assert.True(second.Of(f.HallKey).Reused, $"Hall was judged again: {second.Of(f.HallKey).Why}");
        Assert.False(second.Of(f.DenKey).Reused);
        Assert.Contains("it holds lost uses, whose causes rest on other rooms as well", second.Of(f.DenKey).Why);
        Assert.Equal(first.Fresh, AccessSavedRun.Answers(second.Result));
        var table = new AccessMeasurementTable(second.Result.Configuration!.Key, second.Result.Measurements);
        var proofs = second.Result.Uses.SelectMany(u => u.Repairs).Select(x => x.ProofProblem(table)).ToList();
        Assert.NotEmpty(proofs);
        Assert.All(proofs, p => Assert.Null(p));
    }

    [Fact]
    public void A_chair_moved_by_a_later_plugin_judges_only_its_room_and_undoing_it_reuses_the_old_result()
    {
        using var f = Build();
        using var store = new StoreDir();
        var before = new[] { f.S.F.Master, f.Sel };
        var first = Go(f, before, store);

        var moved = Go(f, [f.S.F.Master, f.Sel, f.Later], store);
        Assert.False(moved.Of(f.HallKey).Reused);
        Assert.Contains($"inputs>{AccessArms.Combined}>{f.HallKey}", moved.Of(f.HallKey).Changed);
        Assert.DoesNotContain(f.DenKey, moved.Of(f.HallKey).Changed);
        Assert.True(moved.Of(f.DenKey).Reused, $"Den was judged again: {moved.Of(f.DenKey).Why}");
        Assert.Equal(moved.Fresh, AccessSavedRun.Answers(moved.Result));

        var undone = Go(f, before, store);
        Assert.All(undone.Rooms, r => Assert.True(r.Reused, $"{r.Place} was judged again: {r.Why}"));
        Assert.Equal(first.Fresh, AccessSavedRun.Answers(undone.Result));
    }

    [Fact]
    public void A_plugin_whose_bytes_changed_judges_again_only_the_room_its_records_change()
    {
        using var store = new StoreDir();
        string hall, den;
        using (var a = Build(selX: 1300))
        {
            Go(a, [a.S.F.Master, a.Sel], store);
            (hall, den) = (a.HallKey, a.DenKey);
        }
        using var b = Build(selX: 1400);
        Assert.Equal((hall, den), (b.HallKey, b.DenKey));
        var run = Go(b, [b.S.F.Master, b.Sel], store);
        Assert.True(run.Of(hall).Reused, $"Hall was judged again: {run.Of(hall).Why}");
        Assert.False(run.Of(den).Reused);
        Assert.Contains($"inputs>{AccessArms.Combined}>{den}", run.Of(den).Changed);
        Assert.Equal(run.Fresh, AccessSavedRun.Answers(run.Result));
    }

    [Theory]
    [InlineData("calibration")]
    [InlineData("build engine")]
    [InlineData("model")]
    public void A_changed_part_judges_again_exactly_the_rooms_whose_key_names_it_and_says_so(string part)
    {
        using var f = Build();
        using var store = new StoreDir();
        var order = new[] { f.S.F.Master, f.Sel };
        Go(f, order, store);
        // a model file Hall's scene reads, as the scene builder names it; the rooms whose scenes read it are the rooms it may change
        var scenes = Scenes(f, order);
        string path = scenes(f.HallKey).First();
        string model = "model>>" + path;
        var naming = new[] { f.HallKey, f.DenKey }.Where(r => part != "model" || scenes(r).Contains(path, StringComparer.OrdinalIgnoreCase)).ToHashSet();
        var run = part switch
        {
            "calibration" => Go(f, order, store, Parts with { Calibration = "calibration-2" }),
            "build engine" => Go(f, order, store, Parts with { EngineBuild = "engine-2" }),
            _ => Go(f, order, store, changed: m => string.Equals(m, path, StringComparison.OrdinalIgnoreCase)),
        };
        string named = part == "model" ? model : part;
        foreach (var r in run.Rooms)
            if (naming.Contains(r.Room)) { Assert.False(r.Reused, $"{r.Place} was reused after its {named} changed"); Assert.Contains(named, r.Changed); }
            else Assert.True(r.Reused, $"{r.Place} was judged again: {r.Why}");
        Assert.Equal(run.Fresh, AccessSavedRun.Answers(run.Result));
    }

    [Fact]
    public void A_room_stopped_at_the_budget_is_saved_as_not_complete_and_never_reused()
    {
        using var f = Build();
        using var store = new StoreDir();
        var order = new[] { f.S.F.Master, f.Sel };
        var stopped = Go(f, order, store, budget: TimeSpan.Zero);
        Assert.All(stopped.Rooms, r => Assert.False(r.Complete));
        Assert.Contains(stopped.Result.Uses, u => u.Outcome.Reason?.Code == NotAssessedCode.RunBudgetReached);

        var next = Go(f, order, store);
        Assert.All(next.Rooms, r =>
        {
            Assert.False(r.Reused, $"{r.Place} was reused from a run stopped at its budget");
            Assert.Contains("did not finish every use", r.Why);
        });
        Assert.Equal(next.Fresh, AccessSavedRun.Answers(next.Result));
    }

    [Fact]
    public void A_check_that_fails_saves_nothing_and_the_next_run_judges_every_room()
    {
        using var f = Build();
        using var store = new StoreDir();
        var order = new[] { f.S.F.Master, f.Sel };
        var ex = Assert.Throws<IOException>(() => Go(f, order, store, fail: true));
        Assert.Equal("the check failed", ex.Message);
        Assert.Null(AccessSavedResults.LatestParts(store, f.HallKey));
        Assert.Null(AccessSavedResults.LatestParts(store, f.DenKey));
        var next = Go(f, order, store);
        Assert.All(next.Rooms, r => { Assert.False(r.Reused); Assert.Null(r.Why); });
    }

    [Fact]
    public void A_saved_result_that_cannot_be_read_judges_its_room_again_and_says_why()
    {
        using var f = Build();
        using var store = new StoreDir();
        var order = new[] { f.S.F.Master, f.Sel };
        Go(f, order, store);
        foreach (var file in Directory.GetFiles(AccessSavedResults.FolderOf(store, f.HallKey), "*.json"))
            File.WriteAllBytes(file, File.ReadAllBytes(file)[..100]);
        Ran? run = null;
        var ex = Record.Exception(() => run = Go(f, order, store));
        Assert.True(ex is null, $"the run let an exception escape: {ex}");
        Assert.False(run!.Of(f.HallKey).Reused);
        Assert.Contains("cut short or not a saved result", run.Of(f.HallKey).Why);
        Assert.True(run.Of(f.DenKey).Reused, $"Den was judged again: {run.Of(f.DenKey).Why}");
        Assert.Equal(run.Fresh, AccessSavedRun.Answers(run.Result));
    }

    [Fact]
    public void A_store_that_cannot_be_written_keeps_every_verdict_and_says_so_once()
    {
        using var f = Build();
        using var store = new StoreDir();
        // the store named is a file, so no folder can be made in it
        string blocked = Path.Combine(store, "not-a-folder");
        File.WriteAllText(blocked, "x");
        var order = new[] { f.S.F.Master, f.Sel };
        Ran? run = null;
        var ex = Record.Exception(() => run = Go(f, order, blocked));
        Assert.True(ex is null, $"a store that cannot be written failed the scan: {ex}");
        Assert.Equal(run!.Fresh, AccessSavedRun.Answers(run.Result));
        Assert.All(run.Rooms, r => { Assert.False(r.Reused); Assert.False(r.Saved); });
        Assert.NotNull(run.SaveProblem);
        string named = $"{run.Rooms[0].Place} ({run.Rooms[0].Room})";
        Assert.StartsWith($"The results of 2 rooms ({named} and {run.Rooms[1].Place} ({run.Rooms[1].Room})) were not saved to {blocked}: saving stopped at {named} (", run.SaveProblem);
        Assert.EndsWith("). Later scans may need to check those rooms again; check that the folder is an ordinary one, can be written and has free space.", run.SaveProblem);
    }

    /// <summary>A store that takes some rooms' results and not another's: the run names exactly the rooms it did not save, and the next scan
    /// reuses the others.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public void A_scan_that_saved_some_rooms_names_the_ones_it_did_not_save(int stopped)
    {
        using var f = Build();
        using var store = new StoreDir();
        using var plain = new StoreDir();
        var order = new[] { f.S.F.Master, f.Sel };
        var rooms = Go(f, order, plain).Rooms;
        Assert.Equal(2, rooms.Count);
        string file = AccessSavedResults.FolderOf(store.Path, rooms[stopped].Room);
        File.WriteAllText(file, "a file where the room's folder would be");
        var run = Go(f, order, store);
        Assert.Equal(rooms.Select((_, i) => i < stopped), run.Rooms.Select(r => r.Saved));
        string Name(int i) => $"{rooms[i].Place} ({rooms[i].Room})";
        Assert.StartsWith(stopped == 1 ? $"The result of {Name(1)} was not saved to {store.Path} (" : $"The results of 2 rooms ({Name(0)} and {Name(1)}) were not saved to {store.Path}: saving stopped at {Name(0)} (", run.SaveProblem);
        Assert.Contains($"Later scans may need to check {(stopped == 1 ? "that room" : "those rooms")} again;", run.SaveProblem);
        File.Delete(file);
        Assert.Equal(run.Rooms.Select(r => r.Saved), Go(f, order, store).Rooms.Select(r => r.Reused));
    }

    // ---- Codex 18:21: four more identity cases ----

    /// <summary>Case 1, the provider (plan 13.140 (1)): a model file of the same path supplied by another mod with other bytes judges
    /// again the rooms whose scenes read it, and the reason names the model; with the same bytes every room is reused, and each
    /// names the mod that provides the file now. Either way the answers are a fresh run's.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_model_supplied_by_another_mod_is_judged_again_only_when_its_bytes_differ_and_is_named_by_its_provider_now(bool otherBytes)
    {
        using var f = Build();
        using var store = new StoreDir();
        var order = new[] { f.S.F.Master, f.Sel };
        var scenes = Scenes(f, order);
        string path = scenes(f.HallKey).First();
        Go(f, order, store, provider: _ => null);
        var same = Go(f, order, store, provider: _ => null);
        Assert.All(same.Rooms, r => Assert.True(r.Reused, $"{r.Place} was judged again: {r.Why}"));
        bool Is(string m) => string.Equals(m, path, StringComparison.OrdinalIgnoreCase);
        var run = Go(f, order, store, provider: m => Is(m) ? "AnotherMod" : null, changed: otherBytes ? Is : null);
        foreach (var r in run.Rooms)
            if (otherBytes && scenes(r.Room).Contains(path, StringComparer.OrdinalIgnoreCase)) { Assert.False(r.Reused, $"{r.Place} was reused with its model from another mod"); Assert.Contains("model>>" + path, r.Changed); }
            else Assert.True(r.Reused, $"{r.Place} was judged again: {r.Why}");
        Assert.All(run.Rooms.Where(r => scenes(r.Room).Contains(path, StringComparer.OrdinalIgnoreCase)),
                   r => Assert.Equal("AnotherMod", r.Providers.Single(p => p.Key.Equals($"{AccessArms.Combined} {path}", StringComparison.OrdinalIgnoreCase)).Value));
        Assert.Equal(run.Fresh, AccessSavedRun.Answers(run.Result));
    }

    /// <summary>With the ways to each room's named uses given, a room rests on its own inputs and on those rooms': a chair moved
    /// in Hall judges Den again only when Hall is on a way to a use in Den, and the reason names Hall's inputs. Without them every
    /// room joined by a door is judged with it. The answers are a fresh run's each time.</summary>
    [Theory]
    [InlineData("not given", false)]
    [InlineData("none", true)]
    [InlineData("Hall", false)]
    public void A_room_is_judged_again_for_another_rooms_change_only_when_that_room_is_on_a_way_to_it(string given, bool denReused)
    {
        using var f = Build();
        using var store = new StoreDir();
        f.S.F.Master.LoadDoors(f.Hall, new Vector3(1700, 32, 0), Scene.FacingYaw(new(0, 1)), new Vector3(1700, 96, 0),
                               f.Den, new Vector3(600, 32, 0), Scene.FacingYaw(new(0, 1)), new Vector3(600, 96, 0));
        var ways = given == "not given" ? null : new Dictionary<string, IReadOnlySet<string>>();
        if (given == "Hall") ways![f.DenKey] = new HashSet<string> { f.HallKey };
        Go(f, [f.S.F.Master, f.Sel], store, ways: ways);
        var run = Go(f, [f.S.F.Master, f.Sel, f.Later], store, ways: ways);
        Assert.False(run.Of(f.HallKey).Reused);
        Assert.Equal(denReused, run.Of(f.DenKey).Reused);
        if (!denReused) Assert.Contains(given == "Hall" ? $"inputs>{AccessArms.Combined}>{f.HallKey}" : f.HallKey, $"{run.Of(f.DenKey).Why} | {run.Of(f.DenKey).Changed}");
        Assert.Equal(run.Fresh, AccessSavedRun.Answers(run.Result));
    }

    /// <summary>Plan 13.140 (1): a fresh run, a run reusing every room and a run reusing half of them give the same bytes.</summary>
    [Fact]
    public void All_rooms_reused_or_half_of_them_give_the_bytes_of_a_fresh_run()
    {
        using var f = Build();
        using var store = new StoreDir();
        var order = new[] { f.S.F.Master, f.Sel, f.Later };
        var fresh = Go(f, order, store);
        var all = Go(f, order, store);
        Assert.All(all.Rooms, r => Assert.True(r.Reused));
        Directory.Delete(AccessSavedResults.FolderOf(store.Path, f.HallKey), true);
        var half = Go(f, order, store);
        Assert.Equal((false, true), (half.Of(f.HallKey).Reused, half.Of(f.DenKey).Reused));
        Assert.Equal(fresh.Fresh, AccessSavedRun.Answers(fresh.Result));
        Assert.Equal(fresh.Fresh, AccessSavedRun.Answers(all.Result));
        Assert.Equal(fresh.Fresh, AccessSavedRun.Answers(half.Result));
    }

    /// <summary>Case 1, the provider rule itself: the identity of a model file is the provider the check names and its bytes. A mod
    /// moving its file from loose to its own archive with the same bytes keeps the identity; the same bytes from another mod, or
    /// from the game's Data folder against an archive there, are another identity.</summary>
    [Fact]
    public void A_model_files_identity_is_its_provider_as_the_check_names_it_and_its_bytes()
    {
        const string entry = @"meshes\sv\chair.nif", sha = "ab12";
        var looseA = new PlacementSource("ModA", AssetKind.Loose, @"X:\mods\ModA\meshes\sv\chair.nif", null, entry);
        var archiveA = new PlacementSource("ModA.bsa", AssetKind.Bsa, null, @"X:\mods\ModA\ModA.bsa", entry, OwningMod: "ModA");
        var looseB = new PlacementSource("ModB", AssetKind.Loose, @"X:\mods\ModB\meshes\sv\chair.nif", null, entry);
        var dataLoose = new PlacementSource("Data", AssetKind.Loose, @"X:\game\Data\meshes\sv\chair.nif", null, entry);
        var dataArchive = new PlacementSource("Skyrim - Meshes0.bsa", AssetKind.Bsa, null, @"X:\game\Data\Skyrim - Meshes0.bsa", entry);
        string Id(PlacementSource s, string digest = sha) => AccessModelIdentity.Of(AccessModelIdentity.ProviderOf(s), digest, null);
        Assert.Equal(Id(looseA), Id(archiveA));
        Assert.NotEqual(Id(looseA), Id(looseA, "cd34"));
        Assert.NotEqual(Id(looseA), Id(looseB));
        Assert.NotEqual(Id(dataLoose), Id(dataArchive));
        Assert.NotEqual(Id(dataArchive), Id(archiveA));
        Assert.NotEqual(AccessModelIdentity.Of("ModA", null, "the file could not be read (gone)"), AccessModelIdentity.Of("ModA", null, "the file could not be read (locked)"));
    }

    /// <summary>A hall stranded by Strip (its walking ground cut between the door and the chairs) in which Strip also takes the
    /// first chair's placement and places a decoration chair, Skin overrides the chair base and the decoration's model, and Late
    /// (selected too) overrides the decoration's model again. The first chair's previous state is then (i) Strip + Skin, a setup
    /// the check builds only when it needs it, and Skin's decoration model is placed in that setup alone.</summary>
    static (Fixture F, FixturePlugin[] Order) OnDemand()
    {
        var s = new Scene("Sv3");
        var hall = s.BuildChairHall("Hall");
        var chairs = s.Chairs(hall, count: 3);
        var den = s.BuildChairHall("Den");
        s.Chairs(den, count: 2);
        var deco = s.F.Chair("Deco");
        var entries = new[] { new FixtureEntry(new Vector3(0, -2, 34), 0, "Sit", "Front") };
        var strip = s.F.Plugin("Strip");
        strip.Navmesh(hall, s.HallNavWithDoor((x, y) => x > 512 && x < 576));
        strip.Move(chairs[0], chairs[0].Position);
        strip.Place(hall, deco, new Vector3(1300, 400, 0));
        var skin = s.F.Plugin("Skin");
        s.F.OverrideChair(skin, chairs[0].Base, "ChairSkin", entries);
        s.F.OverrideChair(skin, deco, "DecoSkin", entries);
        var late = s.F.Plugin("Late");
        s.F.OverrideChair(late, deco, "DecoLate", entries);
        s.Focus(chairs);
        return (new Fixture(s, strip, late, hall, den), [s.F.Master, strip, skin, late]);
    }

    /// <summary>Case 2: a model file changed only in a setup the check built on demand judges its room again, and the reason
    /// names that setup's model part; the key holds that setup's model bytes, not only its records.</summary>
    [Fact]
    public void A_model_changed_only_in_a_setup_built_on_demand_judges_its_room_again_and_names_it()
    {
        var (f, order) = OnDemand();
        using var _f = f;
        using var store = new StoreDir();
        var first = Go(f, order, store);
        var parts = AccessSavedResults.LatestParts(store, f.HallKey)!;
        Assert.Contains(parts, p => p.StartsWith("inputs>i:", StringComparison.Ordinal) && p.Contains("strip", StringComparison.OrdinalIgnoreCase) && p.Contains("skin", StringComparison.OrdinalIgnoreCase));
        var again = Go(f, order, store);
        // the hall holds a lost use, so it is judged in every run; the other room is reused
        Assert.False(again.Of(f.HallKey).Reused);
        Assert.Contains("it holds lost uses", again.Of(f.HallKey).Why);
        Assert.True(again.Of(f.DenKey).Reused, $"Den was judged again: {again.Of(f.DenKey).Why}");
        Assert.Equal(first.Fresh, AccessSavedRun.Answers(again.Result));
        var run = Go(f, order, store, changed: m => m.Contains("decoskin", StringComparison.OrdinalIgnoreCase));
        Assert.False(run.Of(f.HallKey).Reused, "the hall was reused after a model only its on-demand setup places changed");
        string part = Assert.Single(parts, p => p.StartsWith("model>i:", StringComparison.Ordinal) && p.Contains("decoskin", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(parts, p => p.StartsWith("model>", StringComparison.Ordinal) && !p.StartsWith("model>i:", StringComparison.Ordinal) && p.Contains("decoskin", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(part, run.Of(f.HallKey).Changed);
        Assert.True(run.Of(f.DenKey).Reused, $"Den was judged again: {run.Of(f.DenKey).Why}");
        Assert.Equal(run.Fresh, AccessSavedRun.Answers(run.Result));
        Assert.Equal(first.Fresh, run.Fresh);
    }

    /// <summary>A hall and a den. Crates, not selected, closes the hall's north-east corner; Seats, selected, places a new chair there, with
    /// Crates among its masters or not (<paramref name="needsCrates"/>). Whether the chair is a clash is decided by Seats with its masters
    /// alone: out of reach there too when Crates is one of them, within reach when it is not. Nothing else of the two orders differs.</summary>
    static (Fixture F, FixturePlugin[] Order, FixtureRef Chair) ClosedOutside(bool needsCrates)
    {
        var s = new Scene("Sv6");
        var hall = s.BuildHall();
        var den = s.BuildChairHall("Den");
        s.Chairs(den, count: 2);
        var kind = s.F.Chair();
        var crates = s.F.Plugin("Crates");
        crates.Wall(hall, Scene.CornerWall.From, Scene.CornerWall.To);
        s.NotSelected.Add(crates);
        var seats = needsCrates ? s.F.Plugin("Seats", s.F.Master, crates) : s.F.Plugin("Seats");
        var chair = seats.Place(hall, kind, new Vector3(960, 440, 0), MathF.PI);
        return (new Fixture(s, seats, crates, hall, den), [s.F.Master, crates, seats], chair);
    }

    /// <summary>A setup the check asked for and did not open belongs to a saved result's key like one it opened. In the first scan the
    /// selected mod with its masters alone is the same plugins as its own setup (Crates is its master), or could not be opened; in the
    /// second it is another list (Crates is no longer its master), or opens. Every other input is the same, and a scan without saved
    /// results then gives the hall's chair another answer: the hall is judged again, for that setup and nothing else.</summary>
    [Theory]
    [InlineData("the same as another setup")]
    [InlineData("not opened")]
    public void A_setup_answered_without_opening_it_is_in_the_key_so_the_room_is_judged_again_when_it_changes(string first)
    {
        bool same = first == "the same as another setup";
        using var store = new StoreDir();
        string alone, own; Ran one; List<List<string>> named;
        var (a, orderA, chair) = ClosedOutside(needsCrates: same);
        using (a)
        {
            alone = AccessPreviousState.MastersAlone(a.Sel.FileName).Key; own = AccessPreviousState.ModsOwnArm(a.Sel.FileName).Key;
            one = Go(a, orderA, store, refused: (l, _) => !same && l.StartsWith("(ii)", StringComparison.Ordinal) ? "the plugin is open in another program" : null);
            // the premise: the setup was asked for and not opened, and the hall's result is one a later scan may reuse
            Assert.Equal(same ? $"the same plugins and folders as {own}" : "not built: the plugin is open in another program", Assert.Single(one.Setups, x => x.Arm == alone).How);
            Assert.True(one.Of(a.HallKey) is { Saved: true, Complete: true });
            Assert.Equal(one.Fresh, AccessSavedRun.Answers(one.Result));
            Assert.Equal(same ? AccessOutcomeKind.OutOfReachWithItsMastersAlone : AccessOutcomeKind.NotAssessed, Chair(one).Outcome.Kind);
            Assert.All(one.Result.Uses, u => Assert.Null(u.Search));
            named = new[] { a.HallKey, a.DenKey }.Select(room => AccessSavedResults.LatestParts(store, room)!.Select(AccessKeyPart.Read)
                                                                    .Where(p => p.Kind == AccessKeyPart.Inputs && p.Of == room).Select(p => p.Setup!).Order(StringComparer.Ordinal).ToList()).ToList();
        }
        var (b, orderB, chairB) = ClosedOutside(needsCrates: false);
        using var _b = b;
        Assert.Equal((a.HallKey, a.DenKey, chair.Key), (b.HallKey, b.DenKey, chairB.Key));
        var two = Go(b, orderB, store);
        // the answers first: what this scan says of the chair, and what a scan without saved results says
        Assert.Equal((AccessOutcomeKind.Lost, AccessOutcomeKind.Lost), (Chair(two).Outcome.Kind, Assert.Single(two.FreshUses, u => u.Use.Target == chair.Key.ToString()).Outcome.Kind));
        Assert.False(two.Of(b.HallKey).Reused, $"the hall was reused although the setup {alone} changed");
        Assert.StartsWith("opened as (ii)", Assert.Single(two.Setups, x => x.Arm == alone).How);
        Assert.Equal(two.Fresh, AccessSavedRun.Answers(two.Result));
        var changed = two.Of(b.HallKey).Changed!.Split(" | ");
        Assert.Contains($"inputs>{alone}>{b.HallKey}", changed);
        Assert.All(changed, p => Assert.Equal(alone, AccessKeyPart.Read(p).Setup));
        // the first scan's keys named the setups every key holds and that one, each once and by one name
        Assert.All(named, n => Assert.Equal(new[] { AccessArms.Combined, AccessArms.WithoutSelection, own, alone }.Order(StringComparer.Ordinal), n));
        // the den is the same in both of the setup's lists, so only a setup that could not be opened has it judged again
        Assert.Equal(same, two.Of(b.DenKey).Reused);

        AccessUseResult Chair(Ran r) => Assert.Single(r.Result.Uses, u => u.Use.Target == chair.Key.ToString());
    }

    /// <summary>The model files a result lists stand in one order, whether rooms were saved, reused or judged without saved results: by path in one
    /// form, whatever letters a record writes it with. The result's answers, compared as text, are then the same.</summary>
    [Fact]
    public void The_model_files_of_a_result_stand_in_one_order_with_and_without_saved_results()
    {
        using var f = Build();
        // a crate whose record writes its model in capitals: before the chair's by its letters, after it by its path
        var crate = f.S.F.StaticOf("Wide", new FixtureMesh([new FixtureBox(new(-8, -8, 0), new(8, 8, 20), "SKYL_STATIC")], []));
        var record = f.S.F.Master.Mod.Statics.Single(r => r.FormKey == crate);
        record.Model!.File = record.Model.File.GivenPath.ToUpperInvariant();
        f.S.F.Master.Place(f.Hall, crate, new Vector3(1400, 700, 0));
        using var store = new StoreDir();
        FixturePlugin[] order = [f.S.F.Master, f.Sel];
        var saved = Go(f, order, store);
        var listed = saved.Result.Configuration!.Shapes;
        Assert.NotEqual(listed.OrderBy(x => x.Path, StringComparer.Ordinal), listed.OrderBy(x => x.Model, StringComparer.Ordinal));
        Assert.Equal(saved.Fresh, AccessSavedRun.Answers(saved.Result));
        var reused = Go(f, order, store);
        Assert.All(reused.Rooms, r => Assert.True(r.Reused, r.Why));
        Assert.Equal(reused.Fresh, AccessSavedRun.Answers(reused.Result));

        // one file that two records write differently is listed once, and the same way whichever was read first
        ShapeDependency[] read = [new("b.nif", "M", "1"), new("Meshes\\A.nif", "M", "2"), new("a.NIF", "M", "2"), new("a.nif", "L", "2")];
        Assert.Equal([new("a.nif", "L", "2"), new("Meshes\\A.nif", "M", "2"), new("b.nif", "M", "1")], AccessConfigurationIdentity.Listed(read));
        Assert.Equal(AccessConfigurationIdentity.Listed(read), AccessConfigurationIdentity.Listed(read.Reverse()));
    }

    /// <summary>A hall whose far chair is out of reach before the selected mod is added: Crates, not selected, closes its corner, and Seats,
    /// selected, places another chair elsewhere. Whether the far chair was within reach before rests on the load order without Seats.</summary>
    static (Fixture F, FixturePlugin[] Order, FixtureRef Chair) OutOfReachBefore()
    {
        var s = new Scene("Sv8");
        var hall = s.BuildHall();
        var kind = s.F.Chair();
        var chair = s.F.Master.Place(hall, kind, new Vector3(960, 440, 0), MathF.PI);
        var crates = s.F.Plugin("Crates");
        crates.Wall(hall, Scene.CornerWall.From, Scene.CornerWall.To);
        s.NotSelected.Add(crates);
        var seats = s.F.Plugin("Seats");
        seats.Place(hall, kind, new Vector3(500, 256, 0), MathF.PI);
        return (new Fixture(s, seats, crates, hall, hall), [s.F.Master, crates, seats], chair);
    }

    /// <summary>A saved result's key holds why a load order could not be opened, not only that it could not: when the reason is another in the
    /// next scan, the room is judged again and the use says why it is not assessed now.</summary>
    [Fact]
    public void A_load_order_not_opened_for_another_reason_judges_the_room_again_and_says_the_reason_of_now()
    {
        var (f, order, chair) = OutOfReachBefore();
        using var _f = f;
        using var store = new StoreDir();
        const string busy = "the plugin is open in another program", gone = "no file named Crates.esp is there";
        string Said(IReadOnlyList<AccessUseResult> uses) => Assert.Single(uses, u => u.Use.Target == chair.Key.ToString()).Outcome.Reason!.Established;
        static string Of(string why) => $"The load order without the selected mods could not be built: its plugins could not be read ({why}).";
        var one = Go(f, order, store, refused: (l, _) => l == AccessArms.WithoutSelection ? busy : null);
        Assert.Equal((Of(busy), true), (Said(one.Result.Uses), one.Of(f.HallKey).Saved));
        var two = Go(f, order, store, refused: (l, _) => l == AccessArms.WithoutSelection ? gone : null);
        Assert.Equal((Of(gone), Of(gone)), (Said(two.Result.Uses), Said(two.FreshUses)));
        Assert.Equal(two.Fresh, AccessSavedRun.Answers(two.Result));
        Assert.False(two.Of(f.HallKey).Reused);
        // the same reason again: nothing changed, and that scan's result is used
        var three = Go(f, order, store, refused: (l, _) => l == AccessArms.WithoutSelection ? gone : null);
        Assert.True(three.Of(f.HallKey).Reused, three.Of(f.HallKey).Why);
        Assert.Equal(two.Fresh, AccessSavedRun.Answers(three.Result));
    }

    /// <summary>The load order without the selected mods is asked for by two names, and has one answer in a scan: when it could not be opened for
    /// the one, it is not opened for the other a moment later. A saved result's key says what the first name was answered, so a result
    /// made with an answer the key does not name would be reused in a scan where that load order cannot be opened at all.</summary>
    [Fact]
    public void The_load_order_without_the_selected_mods_has_one_answer_in_a_scan_under_both_its_names()
    {
        var (f, order, chair) = OutOfReachBefore();
        using var _f = f;
        using var store = new StoreDir();
        const string busy = "the plugin is open in another program";
        AccessOutcomeKind Chair(IReadOnlyList<AccessUseResult> uses) => Assert.Single(uses, u => u.Use.Target == chair.Key.ToString()).Outcome.Kind;

        // the first opening is refused, a second would be let through
        var one = Go(f, order, store, refused: (l, n) => l == AccessArms.WithoutSelection && n == 1 ? busy : null);
        Assert.True(one.Of(f.HallKey) is { Saved: true, Complete: true });
        // then it is refused however often it is asked for
        var two = Go(f, order, store, refused: (l, _) => l == AccessArms.WithoutSelection ? busy : null);
        Assert.Equal((AccessOutcomeKind.NotAssessed, AccessOutcomeKind.NotAssessed), (Chair(two.Result.Uses), Chair(two.FreshUses)));
        Assert.Equal(two.Fresh, AccessSavedRun.Answers(two.Result));
        Assert.True(two.Of(f.HallKey).Reused, two.Of(f.HallKey).Why);
        Assert.Equal(one.Fresh, AccessSavedRun.Answers(one.Result));
        string other = AccessPreviousState.OfArm(AccessArms.WithoutSelection).Key;
        Assert.Equal(new[] { (AccessArms.WithoutSelection, $"not built: {busy}"), (other, $"the same as {AccessArms.WithoutSelection}") },
                     one.Setups.Where(x => x.Arm is AccessArms.WithoutSelection || x.Arm == other));
        // the premise: opened, that load order gives the chair another answer
        using var opened = new StoreDir();
        var open = Go(f, order, opened);
        Assert.Equal(AccessOutcomeKind.AlreadyOutOfReachBefore, Chair(open.Result.Uses));
        Assert.Equal(new[] { (AccessArms.WithoutSelection, "opened, 2 plugins"), (other, $"the same as {AccessArms.WithoutSelection}") },
                     open.Setups.Where(x => x.Arm is AccessArms.WithoutSelection || x.Arm == other));
        // in that same folder: it cannot be opened, so the hall is judged afresh; then it opens again, and the first scan's result, which
        // rests on the very same inputs and still stands beside the second's, is used. Every scan answers as one without saved results
        var shut = Go(f, order, opened, refused: (l, _) => l == AccessArms.WithoutSelection ? busy : null);
        var again = Go(f, order, opened);
        Assert.Equal((AccessOutcomeKind.NotAssessed, AccessOutcomeKind.AlreadyOutOfReachBefore), (Chair(shut.Result.Uses), Chair(again.Result.Uses)));
        Assert.Equal((false, false, true), (open.Of(f.HallKey).Reused, shut.Of(f.HallKey).Reused, again.Of(f.HallKey).Reused));
        Assert.Contains($"inputs>{AccessArms.WithoutSelection}>{f.HallKey}", shut.Of(f.HallKey).Changed);
        Assert.All(new[] { open, shut, again }, r => Assert.Equal(r.Fresh, AccessSavedRun.Answers(r.Result)));
        Assert.Equal(open.Fresh, again.Fresh);
    }

    /// <summary>Two load orders that differ in one selected plugin, Skin or Skim, each of which makes the check build a setup of its own on
    /// demand (Strip with it), and of which Skim also places one more chair in Den: Den then has other uses, so another answer, in the two.</summary>
    static (Fixture F, FixturePlugin[] A, FixturePlugin[] B) TwoOnDemand()
    {
        var s = new Scene("Sv5");
        var hall = s.BuildChairHall("Hall");
        var chairs = s.Chairs(hall, count: 3);
        var den = s.BuildChairHall("Den");
        var denChairs = s.Chairs(den, count: 2);
        var entries = new[] { new FixtureEntry(new Vector3(0, -2, 34), 0, "Sit", "Front") };
        var strip = s.F.Plugin("Strip");
        strip.Navmesh(hall, s.HallNavWithDoor((x, y) => x > 512 && x < 576));
        strip.Move(chairs[0], chairs[0].Position);
        var skin = s.F.Plugin("Skin");
        s.F.OverrideChair(skin, chairs[0].Base, "ChairSkin", entries);
        var skim = s.F.Plugin("Skim");
        s.F.OverrideChair(skim, chairs[0].Base, "ChairSkim", entries);
        skim.Place(den, denChairs[1].Base, new Vector3(1300, 600, 0));
        return (new Fixture(s, strip, skin, hall, den), [s.F.Master, strip, skin], [s.F.Master, strip, skim]);
    }

    /// <summary>Two real results of one room, made in two load orders with different setups built on demand, and different answers, lie in one
    /// folder, written at one time or one after the other. Which of them is taken as the latest decides only which setups the key
    /// names, so whether the room is reused: never what is answered. In each order the answers are those of a scan without saved results, a
    /// result is reused only when it is that order's own, and a miss names a setup of the other result, which is the latest.</summary>
    [Theory]
    [InlineData("tied")]
    [InlineData("A later")]
    [InlineData("B later")]
    public void Of_two_results_with_other_setups_the_one_taken_as_the_latest_decides_no_answer(string when)
    {
        var (f, a, b) = TwoOnDemand();
        using var _f = f;
        var files = new List<string>(); var setups = new List<string>(); var answers = new List<string>(); var stores = new List<StoreDir>();
        try
        {
            foreach (var order in new[] { a, b })
            {
                var own = new StoreDir(); stores.Add(own);
                var ran = Go(f, order, own);
                Assert.True(ran.Of(f.DenKey).Complete);
                answers.Add(AccessJson.Write(ran.Result.Uses.Where(u => u.Cell == f.DenKey).ToList()));
                files.Add(Assert.Single(Directory.GetFiles(AccessSavedResults.FolderOf(own.Path, f.DenKey))));
                setups.Add(Assert.Single(AccessSavedResults.LatestParts(own.Path, f.DenKey)!, p => p.StartsWith("inputs>i:", StringComparison.Ordinal) && p.EndsWith(f.DenKey, StringComparison.Ordinal)
                    && p.Contains("strip", StringComparison.OrdinalIgnoreCase) && (p.Contains("skin", StringComparison.OrdinalIgnoreCase) || p.Contains("skim", StringComparison.OrdinalIgnoreCase))));
            }
            Assert.NotEqual(setups[0], setups[1]);
            Assert.NotEqual(answers[0], answers[1]);
            Assert.NotEqual(Path.GetFileName(files[0]), Path.GetFileName(files[1]));
            int first = string.CompareOrdinal(Path.GetFileName(files[0]), Path.GetFileName(files[1])) < 0 ? 0 : 1;
            int latest = when switch { "A later" => 0, "B later" => 1, _ => first };
            var reused = new List<bool>();
            for (int now = 0; now < 2; now++)
            {
                using var store = new StoreDir();
                string den = Directory.CreateDirectory(AccessSavedResults.FolderOf(store.Path, f.DenKey)).FullName;
                var t = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
                for (int i = 0; i < 2; i++)
                {
                    string at = Path.Combine(den, Path.GetFileName(files[i]));
                    File.Copy(files[i], at);
                    File.SetLastWriteTimeUtc(at, when != "tied" && i == latest ? t.AddSeconds(1) : t);
                }
                var ran = Go(f, now == 0 ? a : b, store);
                var room = ran.Of(f.DenKey);
                Assert.Equal(ran.Fresh, AccessSavedRun.Answers(ran.Result));
                Assert.Equal(answers[now], AccessJson.Write(ran.Result.Uses.Where(u => u.Cell == f.DenKey).ToList()));
                Assert.Equal(now == latest, room.Reused);
                if (room.Reused) Assert.Null(room.Why);
                else
                {
                    Assert.StartsWith($"SkyWright checked {room.Place} ({f.DenKey}) again because ", room.Why);
                    Assert.Contains(setups[latest], room.Changed);
                    Assert.DoesNotContain(setups[now], room.Changed);
                }
                reused.Add(room.Reused);
                var next = Go(f, now == 0 ? a : b, store);
                Assert.True(next.Of(f.DenKey).Reused, $"Den was judged again: {next.Of(f.DenKey).Why}");
                Assert.Equal(ran.Fresh, AccessSavedRun.Answers(next.Result));
            }
            Assert.Equal(1, reused.Count(r => r));   // both outcomes were met
        }
        finally { foreach (var s in stores) s.Dispose(); }
    }

    /// <summary>Three chair halls; Sel (selected) moves Den's third chair and Later (not selected) moves Hall's first chair, and
    /// with <paramref name="bothMoveHall"/> Sel moves Hall's first chair elsewhere too, so the order of the two decides its winner.
    /// Far is touched by neither.</summary>
    static (Fixture F, string Far) Reordered(bool bothMoveHall)
    {
        var s = new Scene("Sv4");
        var hall = s.BuildChairHall("Hall");
        var hallChairs = s.Chairs(hall, count: 3);
        var den = s.BuildChairHall("Den");
        var denChairs = s.Chairs(den, count: 3);
        var far = s.BuildChairHall("Far");
        s.Chairs(far, count: 2);
        var sel = s.F.Plugin("Sel");
        sel.Move(denChairs[2], new Vector3(1300, 600, 0));
        if (bothMoveHall) sel.Move(hallChairs[0], new Vector3(1250, 650, 0));
        var later = s.F.Plugin("Later");
        later.Move(hallChairs[0], new Vector3(1100, 700, 0));
        s.NotSelected.Add(later);
        return (new Fixture(s, sel, later, hall, den), far.Cell.ToString());
    }

    /// <summary>Case 3: the same plugin files in another order. Where the order changes a winner, the room is judged again and
    /// the reason names its inputs. Where no winner changes, every room is reused: a room's inputs name the plugin a record comes
    /// from, not its place in the order. Either way the answers are a fresh run's.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_same_plugins_in_another_order_judge_again_only_the_rooms_where_a_winner_changes(bool bothMoveHall)
    {
        var (f, far) = Reordered(bothMoveHall);
        using var _f = f;
        using var store = new StoreDir();
        var m = f.S.F.Master;
        Go(f, [m, f.Sel, f.Later], store);
        var run = Go(f, [m, f.Later, f.Sel], store);
        Assert.True(run.Of(f.DenKey).Reused, $"Den was judged again: {run.Of(f.DenKey).Why}");
        Assert.Equal(!bothMoveHall, run.Of(f.HallKey).Reused);
        if (bothMoveHall) Assert.Contains($"inputs>{AccessArms.Combined}>{f.HallKey}", run.Of(f.HallKey).Changed);
        Assert.True(run.Of(far).Reused, $"Far was judged again: {run.Of(far).Why}");
        Assert.Equal(run.Fresh, AccessSavedRun.Answers(run.Result));
        // the winner of Hall's first chair is the plugin later in the order
        var hallLines = AccessRoomsReading.Digest((AccessReadArmView)SceneView(f, [m, f.Later, f.Sel]), f.HallKey);
        if (bothMoveHall) Assert.Contains(hallLines, l => l.StartsWith("ref ", StringComparison.Ordinal) && l.Contains("1250", StringComparison.Ordinal));
    }

    static object SceneView(Fixture f, IReadOnlyList<FixturePlugin> order)
    {
        var s = f.S;
        var selected = s.Selected(order);
        var orders = new AccessArmOrders(AccessArmOrders.CurrentSchema, AccessArmOrders.InPlace, new AccessArmRef(AccessArms.WithoutSelection, "previous.json"),
                                         new AccessArmRef(AccessArms.Combined, "candidate.json"),
                                         selected.Select(p => new AccessArmSelectionMod(p.FileName, [p.FileName], [])).ToList());
        var src = new AccessRealScenes(orders, order.Where(p => !selected.Contains(p)).Select(p => p.FileName).ToList(), [],
                                       order.Select(p => p.FileName).ToList(), [], new Opener(s), null, null);
        s.Opened.Add(src);
        return src.Build(AccessArms.Combined, []).View!;
    }

    /// <summary>Case 4: a saved result naming a property twice, in its outer object or in its body (whose checksum is right), is
    /// a miss with its reason like any other damaged file; neither the first nor the last of the two values is taken, and no
    /// exception escapes.</summary>
    [Theory]
    [InlineData("outer")]
    [InlineData("body")]
    public void A_saved_result_naming_a_property_twice_is_a_miss_with_its_reason(string where)
    {
        using var f = Build();
        using var store = new StoreDir();
        var order = new[] { f.S.F.Master, f.Sel };
        Go(f, order, store);
        foreach (var file in Directory.GetFiles(AccessSavedResults.FolderOf(store, f.HallKey), "*.json"))
        {
            string raw = File.ReadAllText(file);
            Assert.StartsWith("{", raw);
            string text;
            if (where == "outer") text = "{\"sha256\":\"0\"," + raw[1..];
            else
            {
                var outer = System.Text.Json.Nodes.JsonNode.Parse(raw)!.AsObject();
                string body = outer["body"]!.GetValue<string>();
                string twice = "{\"room\":\"another room\"," + body[1..];
                text = System.Text.Json.JsonSerializer.Serialize(new System.Text.Json.Nodes.JsonObject { ["sha256"] = AccessSavedKey.Of(twice), ["body"] = twice });
            }
            File.WriteAllText(file, text);
        }
        Ran? run = null;
        var ex = Record.Exception(() => run = Go(f, order, store));
        Assert.True(ex is null, $"the run let an exception escape: {ex}");
        Assert.False(run!.Of(f.HallKey).Reused, "a saved result naming a property twice was used");
        Assert.Contains("cut short or not a saved result", run.Of(f.HallKey).Why);
        Assert.True(run.Of(f.DenKey).Reused, $"Den was judged again: {run.Of(f.DenKey).Why}");
        Assert.Equal(run.Fresh, AccessSavedRun.Answers(run.Result));
    }

    /// <summary>Hall and Den, neither with a door, each with an NPC of its own. Sel (selected) moves Hall's chair behind the wall that closes off
    /// Den's far end; Later (not selected) closes Hall's far end, with the chair behind it.</summary>
    static (Fixture F, FixtureRef Chair, FixtureRef HallsOwn, FixtureRef DensOwn) ChairMovedToAnotherRoom(bool hallsOwnIsACreature = false)
    {
        var s = new Scene("Sv9");
        var hall = s.BuildHall("Hall", outsideDoor: false);
        var den = s.BuildHall("Den", (x, y) => x > 512 && x < 576, outsideDoor: false);
        s.F.Master.Wall(den, new Vector2(544, 0), new Vector2(544, Scene.HallY));
        var chair = s.F.Master.Place(hall, s.F.Chair(), new Vector3(800, 256, 0), MathF.PI);
        var halls = s.F.Npc("HallsOwn").Npc;
        if (hallsOwnIsACreature)
        {
            var bear = new Race(new Mutagen.Bethesda.Plugins.FormKey(s.F.Master.Key, 0xF10), AccessFixture.Rel) { EditorID = "Sv9BearRace", Height = new Mutagen.Bethesda.Plugins.Records.GenderedItem<float>(1, 1) };
            s.F.Master.Mod.Races.Add(bear);
            s.F.Master.Mod.Npcs.Single(n => n.FormKey == halls).Race.SetTo(bear.FormKey);
        }
        var hallsOwn = s.F.Master.Actor(hall, halls, new Vector3(200, 256, 0));
        var densOwn = s.F.Master.Actor(den, s.F.Npc("DensOwn").Npc, new Vector3(200, 256, 0));
        var sel = s.F.Plugin("Sel");
        sel.Move(chair, new Vector3(800, 256, 0), into: den);
        var later = s.F.Plugin("Later");
        later.Wall(hall, new Vector2(544, 0), new Vector2(544, Scene.HallY));
        later.Navmesh(hall, Scene.HallNav((x, y) => x > 512 && x < 576));
        s.NotSelected.Add(later);
        return (new Fixture(s, sel, later, hall, den), chair, hallsOwn, densOwn);
    }

    static AccessUseResult ByTheRoomsNpcs(IReadOnlyList<AccessUseResult> uses, FixtureRef target) =>
        Assert.Single(uses, u => u.Use.Target == target.Key.ToString() && AccessActors.IsToken(u.Use.ActorOrClass));

    /// <summary>The selected mod alone sends an NPC to Hall's chair and places the NPC in HomeC. Before it the NPC stood in HomeA or in HomeB, with the same
    /// records in every other way and the same doors. A way that was not followed names the room it starts in, so when the earlier home alone changes,
    /// Hall is judged again and names the home a fresh scan names, whether the scan may read neither home or HomeB alone.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void A_room_is_judged_again_when_the_home_its_named_npc_had_before_changed(bool aFirst, bool readB)
    {
        using var store = new StoreDir();
        (Ran Ran, string Hall, string Before) Once(bool inA)
        {
            var s = new Scene("Sv12");
            using var _s = s;
            var m = s.F.Master;
            var hall = s.BuildHall("Hall", outsideDoor: false);
            var homes = new[] { "HomeA", "HomeB", "HomeC" }.Select(n => s.BuildHall(n, outsideDoor: false)).ToArray();
            var chair = m.Place(hall, s.F.Chair(), new Vector3(800, 256, 0), MathF.PI);
            for (int i = 0; i < 3; i++)
                m.LoadDoors(homes[i], new Vector3(8, 256, 0), Review.Facing(1, 0), new Vector3(64, 256, 0), hall, new Vector3(8, 128 + 128 * i, 0), Review.Facing(1, 0), new Vector3(64, 128 + 128 * i, 0));
            var npc = s.F.Npc("One", chair).Npc;
            var record = m.Mod.Npcs.Single(n => n.FormKey == npc);
            var actor = m.Actor(homes[inA ? 0 : 1], npc, new Vector3(200, 256, 0));
            var sel = s.F.Plugin("Sel");
            sel.Mod.Npcs.Add(record.DeepCopy());
            sel.Rescale(actor with { Room = homes[2] }, 1);
            record.Packages.Clear();
            string key = hall.Cell.ToString();
            var ran = Go(s, s.Input(Cal.Test, [m, sel]), [m, sel], store, _ => Parts, _ => null, judged: new HashSet<string> { key },
                         readable: readB ? new HashSet<string> { key, homes[1].Cell.ToString() } : new HashSet<string> { key });
            var row = Assert.Single(ran.FreshUses, u => u.Use.ActorOrClass == actor.Key.ToString() && u.Use.Target == chair.Key.ToString());
            return (ran, key, AccessJson.Write(row.Comparisons));
        }
        var first = Once(aFirst); var then = Once(!aFirst);
        // premises: the first result was saved; a fresh scan names the earlier home it does not read, and no other
        Assert.True(first.Ran.Of(first.Hall).Saved);
        foreach (var (before, inA) in new[] { (first.Before, aFirst), (then.Before, !aFirst) })
            Assert.Equal((inA, !inA && !readB), (before.Contains("Sv12HomeA", StringComparison.Ordinal), before.Contains("Sv12HomeB", StringComparison.Ordinal)));
        Assert.False(then.Ran.Of(then.Hall).Reused, "Hall's saved result was used after its NPC's earlier home had changed");
        Assert.Equal(then.Ran.Fresh, AccessSavedRun.Answers(then.Ran.Result));
        // with nothing changed it is used, unless it holds a loss, which is always judged again
        Assert.Equal(!then.Ran.FreshUses.Any(u => u.Search is not null), Once(!aFirst).Ran.Of(then.Hall).Reused);
    }

    /// <summary>One NPC stands in Home, which the scan is not asked for, and only the selected mod sends that NPC to Hall's chair: the earlier setup lists
    /// no such use, so nothing in Hall's own inputs there says who the NPC was. Whether the NPC was there before, was known to be a person and was alive is
    /// said with the comparison, so when that alone changes in the earlier setup, Hall is judged again, and says what a fresh scan says.</summary>
    [Theory]
    [InlineData("presence", true)]
    [InlineData("presence", false)]
    [InlineData("kind", true)]
    [InlineData("kind", false)]
    [InlineData("dead", true)]
    [InlineData("dead", false)]
    public void A_room_is_judged_again_when_only_who_its_named_npc_was_before_changed(string what, bool knownFirst)
    {
        using var store = new StoreDir();
        (Ran Ran, string Hall, string Row) Once(bool known)
        {
            var s = new Scene("Sv11");
            using var _s = s;
            var m = s.F.Master;
            var hall = s.BuildHall("Hall", outsideDoor: false);
            var home = s.BuildHall("Home", outsideDoor: false);
            var chair = m.Place(hall, s.F.Chair(), new Vector3(800, 256, 0), MathF.PI);
            m.LoadDoors(home, new Vector3(8, 256, 0), Review.Facing(1, 0), new Vector3(64, 256, 0), hall, new Vector3(8, 256, 0), Review.Facing(1, 0), new Vector3(64, 256, 0));
            var npc = s.F.Npc("One", chair).Npc;
            var record = m.Mod.Npcs.Single(n => n.FormKey == npc);
            var actor = m.Actor(home, npc, new Vector3(200, 256, 0), startsDead: what == "dead" && !known);
            var sel = s.F.Plugin("Sel");
            sel.Mod.Npcs.Add(record.DeepCopy());
            sel.Rescale(actor, 1, startsDead: false);
            record.Packages.Clear();
            if (what == "kind" && !known) record.Race.SetTo(new Mutagen.Bethesda.Plugins.FormKey(m.Key, 0xABC));
            if (what == "presence" && !known)
            {
                var to = new Mutagen.Bethesda.Skyrim.EnableParent(); to.Reference.SetTo(new Mutagen.Bethesda.Plugins.FormKey(m.Key, 0xDEAD));
                m.Cell(home).Temporary.Concat(m.Cell(home).Persistent).OfType<PlacedNpc>().Single(r => r.FormKey == actor.Key).EnableParent = to;
            }
            string key = hall.Cell.ToString();
            var rooms = new HashSet<string> { key };
            var ran = Go(s, s.Input(Cal.Test, [m, sel]), [m, sel], store, _ => Parts, _ => null, judged: rooms, readable: rooms);
            var row = Assert.Single(ran.FreshUses, u => u.Use.ActorOrClass == actor.Key.ToString() && u.Use.Target == chair.Key.ToString());
            if (what == "presence") Presence(ran, known, actor.Key.ToString(), chair.Key.ToString());
            return (ran, key, AccessJson.Write(row));
        }
        // judged or reused: the comparison stops at the room that was not read, whatever the switch says, and is no loss and no missing input; the switch is said of this use, and of no other
        static void Presence(Ran ran, bool known, string actor, string chair)
        {
            var u = Assert.Single(ran.Result.Uses, x => x.Use.ActorOrClass == actor && x.Use.Target == chair);
            Assert.NotEmpty(u.Comparisons);
            Assert.All(u.Comparisons, c =>
            {
                Assert.Equal((AccessComparisonVerdict.Open, (NoPreviousUseKind?)null, (NotAssessedCode?)NotAssessedCode.RoomNotScanned), (c.Verdict, c.NoPreviousUse, c.Open?.Code));
                Assert.Contains("Sv11Home", c.Open!.Parts["place"]);
            });
            var reasons = new[] { u.Outcome.Reason! }.Concat(u.Outcome.AlsoWithheldBy.Select(x => x.Reason)).ToList();
            Assert.Equal(known ? [NotAssessedCode.RoomNotScanned] : new[] { NotAssessedCode.ObjectPresenceUnread, NotAssessedCode.RoomNotScanned }, reasons.Select(r => r.Code));
            if (!known)
            {
                Assert.Equal("in the setup this load order is compared with", reasons[0].Parts["setup"]);
                Assert.Contains(actor, reasons[0].Parts["object"]); Assert.StartsWith("00DEAD:", reasons[0].Parts["switch"]); Assert.Contains("Sv11Home", reasons[0].Parts["place"]);
            }
            // the use by the room's NPCs is not withheld by it: it only lists this NPC's own answer beside its own
            Assert.All(ran.Result.Uses.Where(x => !ReferenceEquals(x, u)), x =>
            {
                Assert.DoesNotContain("00DEAD", AccessJson.Write(x.Outcome)); Assert.All(x.Comparisons, c => Assert.DoesNotContain("00DEAD", AccessJson.Write(c)));
                Assert.All(x.Notes.Where(n => n.Contains("00DEAD", StringComparison.Ordinal)), n => Assert.Contains(actor, n));
                Assert.All(x.NamedElsewhere.Where(n => AccessJson.Write(n).Contains("00DEAD", StringComparison.Ordinal)), n => Assert.Equal((actor, reasons[0].Sentence), (n.Actor, n.Why!.Sentence)));
            });
        }
        var first = Once(knownFirst); var then = Once(!knownFirst);
        // premises: the first result was saved and nothing of it held it back, and a fresh scan says another thing now
        Assert.Equal(first.Hall, then.Hall);
        Assert.True(first.Ran.Of(first.Hall).Saved);
        Assert.NotEqual(first.Row, then.Row);
        // what the comparison with the earlier setup says of the NPC there: with the one thing not so, and with nothing changed
        // (whether the NPC was there is the first reason of the use, before the room of theirs that was not read)
        (string?, string?) Before(string row)
        {
            var u = AccessJson.Read<AccessUseResult>(row);
            return what == "presence" ? (u.Outcome.Reason?.Code.ToString(), u.Outcome.Reason?.Parts.GetValueOrDefault("setup")) : u.Comparisons[0].Open is { } open ? (open.Code.ToString(), open.Parts.GetValueOrDefault("what")) : (null, null);
        }
        (string?, string?) said = what switch { "presence" => ("ObjectPresenceUnread", "in the setup this load order is compared with"), "kind" => ("NpcNoPersonBefore", "an actor whose kind is not read"), _ => ("NpcNoPersonBefore", "dead when the room loads") };
        Assert.Equal(said, Before(knownFirst ? then.Row : first.Row));
        Assert.NotEqual(said, Before(knownFirst ? first.Row : then.Row));
        Assert.False(then.Ran.Of(then.Hall).Reused, "Hall's saved result was used after who its NPC was in the earlier setup had changed");
        Assert.Equal(then.Ran.Fresh, AccessSavedRun.Answers(then.Ran.Result));
        // with nothing changed it is used
        Assert.True(Once(!knownFirst).Ran.Of(then.Hall).Reused);
    }

    /// <summary>A selected mod moves a chair from a room whose saved result is used to one that is judged. Whether it was lost is measured in the
    /// room it stood in before, with that room's own NPCs, though that room is not judged: the answer is a fresh scan's.</summary>
    [Fact]
    public void A_chair_moved_out_of_a_reused_room_is_compared_with_that_rooms_own_npcs()
    {
        var (f, chair, hallsOwn, densOwn) = ChairMovedToAnotherRoom();
        using var _f = f;
        using var store = new StoreDir();
        var order = new[] { f.S.F.Master, f.Sel };
        var first = Go(f, order, store);
        var fresh = ByTheRoomsNpcs(first.FreshUses, chair);
        Assert.Equal((f.DenKey, AccessOutcomeKind.Lost), (fresh.Cell, fresh.Outcome.Kind));
        var second = Go(f, order, store);
        // the premises: the room the chair stood in is reused, the one it stands in now is judged
        Assert.Equal((1, true, false), (second.Rooms.Count(r => r.Reused), second.Of(f.HallKey).Reused, second.Of(f.DenKey).Reused));
        Assert.Equal(AccessOutcomeKind.Lost, ByTheRoomsNpcs(second.Result.Uses, chair).Outcome.Kind);
        Assert.Equal(second.Fresh, AccessSavedRun.Answers(second.Result));
    }

    /// <summary>The same chair, out of reach in the room it stood in too, until that room is opened up: the answer in the room it stands in now
    /// rests on the other room, so its saved result is not used when only the other room changed.</summary>
    [Fact]
    public void A_room_is_judged_again_when_the_room_its_chair_stood_in_before_changed()
    {
        var (f, chair, hallsOwn, densOwn) = ChairMovedToAnotherRoom();
        using var _f = f;
        using var store = new StoreDir();
        var closed = Go(f, [f.S.F.Master, f.Later, f.Sel], store);
        Assert.Equal((true, AccessOutcomeKind.AlreadyOutOfReachBefore), (closed.Of(f.DenKey).Saved, ByTheRoomsNpcs(closed.Result.Uses, chair).Outcome.Kind));
        // with nothing changed it is used
        Assert.True(Go(f, [f.S.F.Master, f.Later, f.Sel], store).Of(f.DenKey).Reused);
        var open = Go(f, [f.S.F.Master, f.Sel], store);
        Assert.Equal(AccessOutcomeKind.Lost, ByTheRoomsNpcs(open.FreshUses, chair).Outcome.Kind);
        Assert.False(open.Of(f.DenKey).Reused, "Den's saved result was used after the room its chair stood in had changed");
        Assert.Equal(open.Fresh, AccessSavedRun.Answers(open.Result));
    }

    static string SaidOf(IReadOnlyList<AccessUseResult> uses, FixtureRef chair) => ByTheRoomsNpcs(uses, chair).Outcome is var o && o.Reason is { } why
        ? $"{o.Kind} {why.Code} at {o.Step} in {why.Parts.FirstOrDefault(p => p.Key == "place").Value}" : $"{o.Kind} at {o.Step}";

    /// <summary>The room the chair stood in holds a creature alone, so nobody this check judges could have got to it there before the mod: that
    /// is what is said, and the NPC of the room it stands in now is never asked instead. A scan that reuses the other room answers as a
    /// whole scan does.</summary>
    [Fact]
    public void A_room_the_chair_stood_in_that_holds_no_person_is_not_given_the_npcs_of_the_room_it_stands_in()
    {
        var (f, chair, _, _) = ChairMovedToAnotherRoom(hallsOwnIsACreature: true);
        using var _f = f;
        using var store = new StoreDir();
        var order = new[] { f.S.F.Master, f.Sel };
        var first = Go(f, order, store);
        Assert.Equal("NotAssessed NpcNoStart at OnTheWay in Sv9Hall", SaidOf(first.FreshUses, chair));
        Directory.Delete(AccessSavedResults.FolderOf(store, f.DenKey), true);
        var beside = Go(f, order, store);
        Assert.Equal((1, true, false), (beside.Rooms.Count(r => r.Reused), beside.Of(f.HallKey).Reused, beside.Of(f.DenKey).Reused));
        Assert.Equal("NotAssessed NpcNoStart at OnTheWay in Sv9Hall", SaidOf(beside.Result.Uses, chair));
        Assert.Equal(beside.Fresh, AccessSavedRun.Answers(beside.Result));
    }

    static (Fixture F, FixtureRef Chair, FixtureRef Own) CreatureTakenAlongAsAPerson()
    {
        var (f, chair, own, _) = ChairMovedToAnotherRoom(hallsOwnIsACreature: true);
        var m = f.S.F.Master.Mod;
        var npc = f.S.F.Master.Cell(f.Hall).Temporary.Concat(f.S.F.Master.Cell(f.Hall).Persistent).OfType<PlacedNpc>().Single(r => r.FormKey == own.Key).Base.FormKey;
        var person = m.Npcs.Single(n => n.FormKey == npc).DeepCopy();
        person.Race.SetTo(f.S.F.AdultRace());
        f.Sel.Mod.Npcs.Add(person);
        f.Sel.Rescale(own with { Room = f.Den }, 1);
        return (f, chair, own);
    }

    /// <summary>The mod turns the creature of the room the chair stood in into a person and takes it along with the chair. Before, nobody this check judges
    /// was in that room; that the one who sits there now stood in it too, as a creature, is no loss.</summary>
    [Fact]
    public void One_who_was_a_creature_in_the_room_the_chair_stood_in_is_not_taken_for_a_person_there()
    {
        var (f, chair, own) = CreatureTakenAlongAsAPerson();
        using var _f = f;
        using var store = new StoreDir();
        var ran = Go(f, [f.S.F.Master, f.Sel], store);
        // premise: the use speaks for that NPC now
        Assert.Contains(f.S.Input(Cal.Test, [f.S.F.Master, f.Sel]).Scenes!.Build(AccessArms.Combined, []).View!.Uses(f.DenKey).Where(u => u.Use.Target == chair.Key.ToString()).SelectMany(u => u.Actors ?? []), a => a.Actor == own.Key);
        Assert.Equal("NotAssessed NpcNoStart at OnTheWay in Sv9Hall", SaidOf(ran.FreshUses, chair));
    }

    /// <summary>Only the creature of the room the chair stood in becomes a person: the chair's room is judged again, and the loss is said.</summary>
    [Fact]
    public void The_creature_of_the_room_its_chair_stood_in_becoming_a_person_judges_the_chairs_room_again()
    {
        using var store = new StoreDir();
        string den;
        using (var a = ChairMovedToAnotherRoom(hallsOwnIsACreature: true).F)
        {
            var order = new[] { a.S.F.Master, a.Sel };
            Assert.True(Go(a, order, store).Of(den = a.DenKey) is { Saved: true, Complete: true });
            Assert.True(Go(a, order, store).Of(den).Reused);
        }
        var (b, chair, _, _) = ChairMovedToAnotherRoom();
        using var _b = b;
        Assert.Equal(den, b.DenKey);
        var person = Go(b, [b.S.F.Master, b.Sel], store);
        Assert.Equal("Lost at OnTheWay", SaidOf(person.FreshUses, chair));
        Assert.False(person.Of(den).Reused, "Den's saved result was used after the creature of the room its chair stood in became a person");
        Assert.Contains($">{b.HallKey}", person.Of(den).Changed);
        Assert.Equal(person.Fresh, AccessSavedRun.Answers(person.Result));
    }

    /// <summary>A scan asked for the chair's room alone does not read the room it stood in: it says no loss and no "out of reach before".</summary>
    [Fact]
    public void A_scan_of_the_chairs_room_alone_says_the_room_it_stood_in_was_not_read()
    {
        var (f, chair, _, _) = ChairMovedToAnotherRoom();
        using var _f = f;
        var alone = NpcAccessCheck.Run(f.S.Input(Cal.Test, [f.S.F.Master, f.Sel]) with { Cells = new HashSet<string> { f.DenKey } });
        Assert.Equal("NotAssessed RoomNotScanned at OnTheWay in Sv9Hall", SaidOf(alone.Uses, chair));
    }

    /// <summary>One room judged, over one folder of saved results, in scans that may read it alone, the room its chair stood in as well, and it alone
    /// twice again. What the two kinds of scan say differs, so neither is answered from the other's result. The third scan looks its key up with the
    /// setups the latest result (the second's) named, so it finds none and judges again, which costs a check and says nothing false; the fourth is
    /// answered from the third's.</summary>
    [Fact]
    public void Whether_the_room_a_chair_stood_in_may_be_read_is_part_of_what_a_saved_result_rests_on()
    {
        var (f, chair, _, _) = ChairMovedToAnotherRoom();
        using var _f = f;
        using var store = new StoreDir();
        var order = new[] { f.S.F.Master, f.Later, f.Sel };
        var den = new HashSet<string> { f.DenKey }; var both = new HashSet<string> { f.DenKey, f.HallKey };
        var said = new List<string>(); var reused = new List<bool>();
        foreach (var readable in new[] { den, both, den, den })
        {
            var ran = Go(f.S, f.S.Input(Cal.Test, order), order, store, _ => Parts, _ => null, judged: den, readable: readable);
            Assert.Equal(f.DenKey, Assert.Single(ran.Rooms).Room);
            Assert.Equal(AccessJson.Write(ran.FreshUses), AccessJson.Write(ran.Result.Uses));
            said.Add(SaidOf(ran.FreshUses, chair)); reused.Add(ran.Of(f.DenKey).Reused);
        }
        Assert.Equal(new[] { "NotAssessed RoomNotScanned at OnTheWay in Sv9Hall", "AlreadyOutOfReachBefore at OnTheWay", "NotAssessed RoomNotScanned at OnTheWay in Sv9Hall", "NotAssessed RoomNotScanned at OnTheWay in Sv9Hall" }, said);
        Assert.Equal(new[] { false, false, false, true }, reused);
    }

    /// <summary>A selected mod moves a load door from Hall into Den, behind Den's wall. In Hall the door had no way back from the chair NPCs walk to,
    /// so whether it was used there is not settled, and neither is a loss. That holds when Hall is read but not judged too: its chair is
    /// a place NPCs go to whether or not this scan answers for it.</summary>
    [Fact]
    public void The_way_back_to_a_door_is_asked_of_the_room_it_stood_in_though_that_room_is_not_judged()
    {
        using var s = new Scene("Sv10");
        var m = s.F.Master;
        var hall = s.BuildHall("Hall", addNav: n => n.OneWayAtX(576, eastward: true));
        var door = s.HallDoor!;
        m.Place(hall, s.F.Chair(), new Vector3(800, 256, 0), MathF.PI);
        m.Actor(hall, s.F.Npc("HallsOwn").Npc, new Vector3(200, 256, 0));
        var den = s.BuildHall("Den", (x, y) => x > 512 && x < 576, outsideDoor: false, addNav: n => n.DoorAt(new Vector2(992, 256), door.Key));
        m.Wall(den, new Vector2(544, 0), new Vector2(544, Scene.HallY));
        m.Actor(den, s.F.Npc("DensOwn").Npc, new Vector3(200, 256, 0));
        var sel = s.F.Plugin("Sel");
        sel.Move(door, new Vector3(1016, 256, 0), Scene.FacingYaw(new Vector2(-1, 0)), into: den);
        // the override keeps where the door leads
        PlacedObject Of(FixturePlugin p, FixtureRoom room) => p.Cell(room).Temporary.Concat(p.Cell(room).Persistent).OfType<PlacedObject>().Single(r => r.FormKey == door.Key);
        Of(sel, den).TeleportDestination = Of(m, hall).TeleportDestination!.DeepCopy();
        var order = new[] { m, sel };
        string denKey = den.Cell.ToString();
        AccessUseResult Said(IReadOnlySet<string>? judged)
        {
            using var store = new StoreDir();
            return ByTheRoomsNpcs(Go(s, s.Input(Cal.Test, order), order, store, _ => Parts, _ => null, judged: judged).FreshUses, door);
        }
        var whole = Said(null); var alone = Said(new HashSet<string> { denKey });
        Assert.Equal((denKey, "NotAssessed NpcWayBackOneWay"), (whole.Cell, $"{whole.Outcome.Kind} {whole.Outcome.Reason?.Code}"));
        Assert.Equal("NotAssessed NpcWayBackOneWay", $"{alone.Outcome.Kind} {alone.Outcome.Reason?.Code}");
        Assert.Equal(AccessJson.Write(whole), AccessJson.Write(alone));
    }

    /// <summary>One fault while a reason is named costs that use alone: the use says so, every other use of the scan is answered as ever, and the
    /// room's result is not used again, so the next scan of the same setups gives the use its answer. A stop at the time limit and a stop asked
    /// for are no such fault.</summary>
    [Fact]
    public void A_fault_while_naming_a_reason_costs_one_use_and_is_not_kept()
    {
        var (f, chair, _, _) = ChairMovedToAnotherRoom();
        using var _f = f;
        using var store = new StoreDir();
        // a second chair in Den, on the near side of its wall
        var near = f.S.F.Master.Place(f.Den, f.S.F.Chair(), new Vector3(400, 256, 0), MathF.PI);
        var order = new[] { f.S.F.Master, f.Later, f.Sel };
        // one fault: the comparison with the walks would judge every use a second time, without it
        int thrown = 0;
        Ran? ran = null;
        var ended = Record.Exception(() => ran = Go(f.S, f.S.Input(Cal.Test, order) with { CompareWalks = false }, order, store, _ => Parts, _ => null,
            naming: use => { if (use.Contains(chair.Key.ToString(), StringComparison.Ordinal) && thrown++ == 0) throw new InvalidOperationException("the test's own fault."); }));
        Assert.True(thrown > 0, "no reason was named for the chair, so nothing was tried");
        Assert.True(ended is null, $"the fault ended the scan: {ended?.Message}");
        var use = ByTheRoomsNpcs(ran!.Result.Uses, chair);
        Assert.Equal("NotAssessed ReasonNotNamed", $"{use.Outcome.Kind} {use.Outcome.Reason?.Code}");
        Assert.Contains("the reason could not be named: the test's own fault.", use.Outcome.Reason!.Sentence);
        Assert.Equal(AccessJson.Write(ByTheRoomsNpcs(ran.FreshUses, near)), AccessJson.Write(ByTheRoomsNpcs(ran.Result.Uses, near)));
        Assert.Equal((false, true), (ran.Of(f.DenKey).Complete, ran.Of(f.HallKey).Complete));
        // the same setups again: the room is judged afresh and the use has its answer, and only then is the result used
        var next = Go(f, order, store);
        Assert.Equal((false, true), (next.Of(f.DenKey).Reused, next.Of(f.HallKey).Reused));
        Assert.Equal(AccessOutcomeKind.AlreadyOutOfReachBefore, ByTheRoomsNpcs(next.Result.Uses, chair).Outcome.Kind);
        Assert.Equal(next.Fresh, AccessSavedRun.Answers(next.Result));
        Assert.True(Go(f, order, store).Of(f.DenKey).Reused);
    }

    /// <summary>A stop asked for while a reason is named is that stop, not a fault of the naming.</summary>
    [Fact]
    public void A_stop_asked_for_while_a_reason_is_named_still_stops_the_scan()
    {
        var (f, _, _, _) = ChairMovedToAnotherRoom();
        using var _f = f;
        var order = new[] { f.S.F.Master, f.Later, f.Sel };
        Assert.Throws<OperationCanceledException>(() => NpcAccessCheck.Run(f.S.Input(Cal.Test, order), new NpcAccessOptions { Naming = _ => throw new OperationCanceledException() }));
    }

    /// <summary>The comparison of the room table with the walks judges every use twice. A fault that comes once is in one of the two answers and not in the
    /// other, and the comparison says so; a fault that comes every time is contained alike in both, and costs its one use.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_comparison_with_the_walks_tells_a_fault_that_comes_once_from_one_that_stays(bool once)
    {
        var (f, chair, _, _) = ChairMovedToAnotherRoom();
        using var _f = f;
        var input = f.S.Input(Cal.Test, [f.S.F.Master, f.Later, f.Sel]);
        Assert.True(input.CompareWalks);
        int thrown = 0;
        AccessCheckResult? r = null;
        var ended = Record.Exception(() => r = NpcAccessCheck.Run(input, new NpcAccessOptions
            { Naming = use => { if (use.Contains(chair.Key.ToString(), StringComparison.Ordinal) && (thrown++ == 0 || !once)) throw new InvalidOperationException("the test's own fault."); } }));
        Assert.True(thrown > 1, "the second walk named no reason, so nothing was compared");
        if (once) { Assert.StartsWith("The NPC check's room table gives another answer than walking from every start.", ended?.Message); return; }
        Assert.True(ended is null, $"the fault ended the scan: {ended?.Message}");
        Assert.Equal(chair.Key.ToString(), Assert.Single(r!.Uses, u => u.Outcome.Reason?.Code == NotAssessedCode.ReasonNotNamed).Use.Target);
    }

    /// <summary>The same creature, where the setup without the mod still has the chair in that room but no longer lists it as a use there: the setup is then
    /// asked for whom the use speaks, and its answer, nobody, is an answer too.</summary>
    [Fact]
    public void Nobody_is_the_answer_too_where_the_earlier_setup_does_not_list_the_use()
    {
        var (f, chair, own) = CreatureTakenAlongAsAPerson();
        using var _f = f;
        var input = f.S.Input(Cal.Test, [f.S.F.Master, f.Sel]);
        string target = chair.Key.ToString();
        input = input with { Scenes = new ViewsAnswering(input.Scenes!, (arm, method, args, ask) =>
            arm != AccessArms.Combined && method == nameof(IAccessArmView.UsesOf) && (string)args[0]! == f.HallKey ? ((IEnumerable<AccessCandidateUse>)ask()!).Where(u => u.Use.Target != target).ToList() : ask()) };
        // premises: the use speaks for that NPC now, the earlier setup lists no such use in the room, and asked for whom it speaks there it says nobody
        var now = input.Scenes!.Build(AccessArms.Combined, []).View!.Uses(f.DenKey).Single(u => u.Use.Kind == AccessCheckKind.NpcAccess && u.Use.Target == target && AccessActors.IsToken(u.Use.ActorOrClass));
        Assert.Contains(now.Actors!, a => a.Actor == own.Key && a.NotAPerson is null);
        var before = input.Scenes.Build(AccessArms.WithoutSelection, []).View!;
        Assert.Equal((f.HallKey, 0), (before.CellOf(chair.Key), before.UsesOf(f.HallKey).Count(u => u.Use.Target == target)));
        Assert.Empty(before.ActorsOf(now)!);
        Assert.Equal("NotAssessed NpcNoStart at OnTheWay in Sv9Hall", SaidOf(NpcAccessCheck.Run(input).Uses, chair));
    }

    /// <summary>A named NPC a reader does not know to be a person is not judged as one, whether or not the reader says why.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("Its race is in no plugin.")]
    public void A_named_npc_not_known_to_be_a_person_is_not_judged_with_or_without_a_why(string? why)
    {
        var s = new Scene("Sv12");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.F.Master.Actor(hall, s.F.Npc("Guest", chair).Npc, new Vector3(200, 256, 0));
        var input = s.Input(Cal.Test, [s.F.Master, s.F.Plugin("Sel")]);
        input = input with { Scenes = new ViewsAnswering(input.Scenes!, (_, method, _, ask) => ask() is var said && said is IReadOnlyList<AccessCandidateUse> uses
            ? uses.Select(u => AccessActors.IsToken(u.Use.ActorOrClass) ? u : u with { Actors = u.Actors?.Select(a => a with { KnownNpc = false, NotReadWhy = why }).ToList() }).ToList() : said) };
        var named = Assert.Single(NpcAccessCheck.Run(input).Uses, u => u.Use.Target == chair.Key.ToString() && !AccessActors.IsToken(u.Use.ActorOrClass));
        Assert.Equal((AccessOutcomeKind.NotAssessed, NotAssessedCode.NpcKindUnread), (named.Outcome.Kind, named.Outcome.Reason?.Code));
    }

    /// <summary>A saved result is used only by a scan made the same way: one that looks past unmeasured head room never gets the answer of one that does not,
    /// nor the other way round, and each finds its own again.</summary>
    [Fact]
    public void Looking_past_head_room_and_not_keep_their_saved_results_apart()
    {
        var (f, _, _, _) = ChairMovedToAnotherRoom();
        using var _f = f;
        using var store = new StoreDir();
        var order = new[] { f.S.F.Master, f.Later, f.Sel };
        Ran Scan(bool past) => Go(f.S, f.S.Input(Cal.Test, order) with { PastHeadRoom = past }, order, store,
            i => AccessRunParts.Of(i, AccessCalibrationTests.TestPath("test-measured.json"), "engine-1", "reader-1"), _ => null);
        string Say(Ran r) => $"{r.Of(f.DenKey).Reused} {r.Result.Configuration!.PastHeadRoom} {r.Fresh == AccessSavedRun.Answers(r.Result)}";
        Assert.Equal(["False False True", "False True True", "True False True", "True True True"], new[] { false, true, false, true }.Select(p => Say(Scan(p))));
    }
}
