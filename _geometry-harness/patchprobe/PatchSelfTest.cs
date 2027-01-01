using System.Diagnostics;
using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

/// <summary>patchprobe run as a child over a written MO2 instance: what it calls covered, how it counts an alternative
/// fix, which copy of a patch it says is loaded, and that a clash file it cannot read fails the run.</summary>
static class PatchSelfTest
{
    static readonly ModKey A = ModKey.FromNameAndExtension("PpA.esm"), B = ModKey.FromNameAndExtension("PpB.esm");
    static readonly FormKey Ra = new(A, 0x800), Ra2 = new(A, 0x801), Rb = new(B, 0x800);

    public static int Run() => ProbeSelfTest.Run("patchprobe", "coverage verdicts and the copy the game loads", Body);

    static void Body(ProbeSelfTest t)
    {
        string inst = Path.Combine(t.Root, "inst"), game = Path.Combine(t.Root, "game"), prof = Path.Combine(inst, "profiles", "P");
        string data = Path.Combine(game, "Data"), over = Path.Combine(inst, "overwrite"), pool = Path.Combine(t.Root, "pool");
        string Mod(string name) => Path.Combine(inst, "mods", name);
        foreach (var d in new[] { prof, data, over, pool, Mod("High"), Mod("Low"), Mod("Off") }) Directory.CreateDirectory(d);

        static SkyrimMod Master(ModKey k)
        {
            var m = new SkyrimMod(k, SkyrimRelease.SkyrimSE);
            m.Statics.Add(new Static(new FormKey(k, 0x800), SkyrimRelease.SkyrimSE) { EditorID = k.Name + "1" });
            m.Statics.Add(new Static(new FormKey(k, 0x801), SkyrimRelease.SkyrimSE) { EditorID = k.Name + "2" });
            return m;
        }
        var masters = new[] { Master(A), Master(B) };
        foreach (var m in masters) m.BeginWrite.ToPath(Path.Combine(data, m.ModKey.FileName)).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();

        // A patch overrides the records given; a record of its own pointing at neither would not make both files masters,
        // so each patch always overrides one record of A (Ra2, never a broken one) and B's second.
        void Patch(string folder, string name, params FormKey[] broken)
        {
            var p = new SkyrimMod(ModKey.FromNameAndExtension(name), SkyrimRelease.SkyrimSE);
            foreach (var k in broken.Concat(new[] { Ra2, new FormKey(B, 0x801) }).Distinct())
                p.Statics.Add(new Static(k, SkyrimRelease.SkyrimSE) { EditorID = "patched" });
            p.BeginWrite.ToPath(Path.Combine(folder, name)).WithLoadOrder(masters).Write();
        }
        void Profile(params string[] active)
        {
            var names = new[] { "PpA.esm", "PpB.esm" }.Concat(active).ToArray();
            File.WriteAllLines(Path.Combine(prof, "plugins.txt"), names.Select(n => "*" + n));
            File.WriteAllLines(Path.Combine(prof, "loadorder.txt"), names);
        }
        File.WriteAllLines(Path.Combine(prof, "modlist.txt"), new[] { "+High", "+Low", "-Off" });
        File.WriteAllText(Path.Combine(inst, "ModOrganizer.ini"), $"[General]\ngameName=Skyrim Special Edition\nselected_profile=@ByteArray(P)\ngamePath=@ByteArray({game.Replace("\\", "\\\\")})\n");

        string Emit(string name, FormKey[] need, params FormKey[] alt)
        {
            string path = Path.Combine(t.Root, name + ".json");
            static ConflictRecord[] Rs(FormKey[] ks) => ks.Select(k => new ConflictRecord(k.ToString(), "STAT", "")).ToArray();
            ConflictIo.Write(path, new ConflictFile("patchprobe-self-test", inst, "2000-01-01T00:00:00Z",
                new[] { new Conflict("test", "PpA.esm", "PpB.esm", "a written clash", Rs(need), alt.Length == 0 ? null : Rs(alt)) }));
            return path;
        }
        (int Exit, string Out, string Err) Ask(params string[] files)
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var f in files) { psi.ArgumentList.Add("--verify"); psi.ArgumentList.Add(f); }
            psi.ArgumentList.Add("--roots"); psi.ArgumentList.Add(inst);
            foreach (var v in new[] { "SKYWRIGHT_MO2_INSTANCE", "SKYWRIGHT_DOWNLOAD_POOL" }) psi.Environment.Remove(SkyWright.RunLog.RenamedEnvironment.Names[v]);
            psi.Environment["SKYWRIGHT_MO2_INSTANCE"] = inst;
            psi.Environment["SKYWRIGHT_DOWNLOAD_POOL"] = pool;
            psi.Environment["SKYWRIGHT_RUNLOG_DIR"] = Path.Combine(t.Root, "runlog");
            using var p = Process.Start(psi)!;
            var so = p.StandardOutput.ReadToEndAsync(); var se = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(60_000)) { p.Kill(true); throw new TimeoutException("the patchprobe child did not finish in 60 s"); }
            return (p.ExitCode, so.Result, se.Result);
        }
        static int Tally(string text, string label) => text.Split('\n').Where(l => l.TrimStart().StartsWith(label, StringComparison.Ordinal))
            .Select(l => int.Parse(l[(l.LastIndexOf(':') + 1)..].Split("<-")[0].Trim())).DefaultIfEmpty(-1).First();
        static string Row(string text, string what) => text.Split('\n').FirstOrDefault(l => l.TrimStart().StartsWith("[") && l.Contains(what, StringComparison.Ordinal))?.Trim() ?? "no row";

        // ---- verdicts: one patch in an enabled mod, not ticked
        Patch(Mod("High"), "Fix.esp", Ra);
        Profile();
        var full = Ask(Emit("need", new[] { Ra }));
        t.Check("control: a patch overriding the one broken record is CONFIRMED", full.Exit == 0 && Tally(full.Out, "CONFIRMED") == 1, $"exit {full.Exit}, {Tally(full.Out, "CONFIRMED")} confirmed {full.Err.Trim()}");
        t.Check("control: it is offered as a differential candidate", full.Out.Contains("DIFFERENTIAL CANDIDATES"), Row(full.Out, "Fix.esp"));
        var none = Ask(Emit("none", Array.Empty<FormKey>()));
        t.Check("P1: a clash that names no broken record confirms nothing", Tally(none.Out, "CONFIRMED") == 0 && Tally(none.Out, "conflict names no record") == 1 && !none.Out.Contains("0 of 0"),
            $"{Tally(none.Out, "CONFIRMED")} confirmed, {Tally(none.Out, "conflict names no record")} with no record");
        var alt = Ask(Emit("alt", new[] { Rb }, Ra));
        t.Check("P2: a patch touching only an alternative fix's record counts as ALTERNATIVE", Tally(alt.Out, "ALTERNATIVE") == 1 && Tally(alt.Out, "UNRELATED") == 0,
            $"{Tally(alt.Out, "ALTERNATIVE")} alternative, {Tally(alt.Out, "UNRELATED")} unrelated");
        var un = Ask(Emit("unrelated", new[] { Rb }));
        t.Check("P2 control: a patch touching none counts as UNRELATED", Tally(un.Out, "ALTERNATIVE") == 0 && Tally(un.Out, "UNRELATED") == 1, $"{Tally(un.Out, "UNRELATED")} unrelated");

        // ---- a clash file that cannot be read
        string torn = Path.Combine(t.Root, "torn.json");
        File.WriteAllText(torn, "{ \"Probe\": ");
        var bad = Ask(torn, Path.Combine(t.Root, "need.json"));
        t.Check("P3: an unreadable clash file fails the run, and the readable one is still verified", bad.Exit == 1 && bad.Err.Contains("torn.json") && Tally(bad.Out, "CONFIRMED") == 1, $"exit {bad.Exit}: {bad.Err.Trim()}");
        var gone = Ask(Path.Combine(t.Root, "absent.json"));
        t.Check("P3: a missing clash file fails the run", gone.Exit == 1 && gone.Err.Contains("absent.json"), $"exit {gone.Exit}");

        // ---- which copy is loaded: the game's Data, a switched-off mod, two enabled mods by priority, overwrite
        Profile("Fix.esp");
        string need = Path.Combine(t.Root, "need.json");
        t.Check("P4 control: the only copy, ticked, is the active one", Row(Ask(need).Out, "Fix.esp").StartsWith("[Active") , Row(Ask(need).Out, "Fix.esp"));
        File.Move(Path.Combine(Mod("High"), "Fix.esp"), Path.Combine(Mod("Off"), "Fix.esp"));
        // the loaded copy is an empty patch that masters neither file, so only the switched-off one is a candidate
        new SkyrimMod(ModKey.FromNameAndExtension("Fix.esp"), SkyrimRelease.SkyrimSE).BeginWrite.ToPath(Path.Combine(Mod("Low"), "Fix.esp")).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();
        var off = Ask(need);
        t.Check("P4: a switched-off mod's copy is not the active one, though the name is ticked", Row(off.Out, "Fix.esp").StartsWith("[Installed") && Row(off.Out, "Fix.esp").Contains("not loaded") && Tally(off.Out, "best candidate is ALREADY ACTIVE") != 1,
            Row(off.Out, "Fix.esp"));
        t.Check("P4: a copy that ticking cannot load is no differential candidate", !off.Out.Contains("DIFFERENTIAL CANDIDATES"), "the name is already active");
        foreach (var (folder, label) in new[] { (data, "game Data"), (Mod("Low"), "Low"), (Mod("High"), "High"), (over, "overwrite") })
        {
            if (folder == data) File.Delete(Path.Combine(Mod("Low"), "Fix.esp"));
            Patch(folder, "Fix.esp", Ra);
            string row = Row(Ask(need).Out, "Fix.esp");
            t.Check($"P4: with a copy added in {label}, that copy is the active one", row.StartsWith("[Active") && row.Contains(label + "]"), row);
        }
    }
}
