using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Aspects;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace SkyWright.Patch;

/// <summary>Every head member the assets area takes.</summary>
internal interface IAssetHost : ILoadOrderHost
{
    /// <summary>An asset capture and an index capture in one <c>_gate</c> hold, so neither is from a later build than the other.</summary>
    (AssetCapture Assets, LoadOrderResolver.IndexView Index) CaptureAssetsAndIndex();

    /// <summary>The installed game runtime version, or null.</summary>
    string? InstalledGameRuntime();
}

/// <summary>The assets area: asset status, the SKSE layer, NIF, the SkyPatcher layer scan and replay, place.</summary>
internal sealed partial class AssetLayers
{
    /// <summary>Every head member this area takes, and nothing else.</summary>
    readonly IAssetHost _host;

    /// <summary>The output area, for the patch folders NIF edits and placed assets land in.</summary>
    readonly OutputLocations _output;

    internal AssetLayers(IAssetHost host, OutputLocations output)
    {
        _host = host;
        _output = output;
    }

    /// <summary>The <c>asset_status</c> path bound; production keeps the default, a test lowers its own world's.</summary>
    internal int MaxAssetPaths { get; set; } = RenderBudget.DefaultMaxAssetPaths;

    /// <summary>Resolve a batch of Data-relative asset paths through the MO2 VFS (housecarl_asset_status): which
    /// source provides each, and which copy wins. ONE <see cref="AssetResolver.Capture"/> for the batch, so every
    /// path and the build-level caveats describe a single build; a bad path is a per-path error, never a batch
    /// failure. <paramref name="under"/> is the directory/glob SELECT (<see cref="AssetGlob"/>),
    /// <paramref name="seeds"/> the FaceGen one, and <paramref name="wholeSelection"/> <see cref="AssetArtifact"/>'s never-a-window <c>to_file=</c> disposition.</summary>
    public AssetStatusData AssetStatus(
        IReadOnlyList<string> relPaths,
        IReadOnlyList<string>? under,
        int limit,
        int offset,
        IReadOnlyList<FaceGenSeed>? seeds,
        bool wholeSelection,
        bool hash = false)
    {
        var captured = _host.CaptureAssets();   // the view is pinned and handle-free, so the body runs outside the gate
        var view = captured.View; var warnings = captured.Warnings; var profileName = captured.ProfileName;
        var notes = new List<string>();
        var selected = new List<Selection>(relPaths.Count);
        foreach (var p in relPaths) selected.Add(new Selection(p ?? "", null, null, null));   // explicit paths first, in the order given, never deduped
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in relPaths)
            try { seen.Add(AssetResolver.ValidateRelPath((p ?? "").Trim())); } catch (ArgumentException) { /* a bad explicit path answers per-path below */ }

        // formids=: each NPC contributes BOTH halves of its pair, a pure transform of the FormKey, so no record is read.
        foreach (var seed in seeds ?? Array.Empty<FaceGenSeed>())
        {
            if (seed.Error is not null || seed.Key is not { } fk)
            {
                selected.Add(new Selection(seed.Token, seed.Token, null, null, seed.Error));
                continue;
            }
            var mesh = FaceGenPath.For(fk, FaceGenSlot.Mesh);
            var tint = FaceGenPath.For(fk, FaceGenSlot.Tint);
            selected.Add(new Selection(mesh, seed.Token, FaceGenSlot.Mesh, tint));
            selected.Add(new Selection(tint, seed.Token, FaceGenSlot.Tint, mesh));
            seen.Add(mesh);
            seen.Add(tint);
        }

        // The bound is on what this call RESOLVES: a window's walk runs to the end, while a whole-selection resolve stops the enumeration the moment it would cross it.
        bool wholeIsResolved = wholeSelection || limit <= 0;
        bool overBound = false;
        foreach (var raw in under ?? Array.Empty<string>())
        {
            if (overBound) break;
            var sel = (raw ?? "").Trim();
            if (sel.Length == 0) { notes.Add("under: an empty selector was skipped — pass a Data-relative directory or glob."); continue; }
            try
            {
                // One past what is left of the budget: a selector that fills it has proved the selection is over. 0 = no cap.
                int room = wholeIsResolved ? Math.Max(MaxAssetPaths - selected.Count, 0) + 1 : 0;
                var matched = AssetGlob.Select(view, sel, out var namedOneFile, room, out var stopped);
                overBound |= stopped;
                // A selector that named a FILE is said out loud too, so the sweep's own count is explained.
                if (namedOneFile)
                    notes.Add($"under '{sel}' names a file, not a directory — it was resolved as that one path.");
                // A selector that matched nothing is said out loud: silent, a typo would read as a clean sweep.
                else if (matched.Count == 0)
                    notes.Add($"under '{sel}' matched no file in the active load order — check the spelling, or nothing enabled provides that folder.");
                foreach (var m in matched) if (seen.Add(m)) selected.Add(new Selection(m, null, null, null));
            }
            catch (ArgumentException ex) { notes.Add($"under '{sel}': {ex.Message}"); }
        }
        if (overBound)
            return new AssetStatusData(Array.Empty<AssetPathResult>(), view.BsaFailures, view.RootFailures,
                                       view.ReadIncomplete,
                                       warnings, profileName, notes, selected.Count, Math.Max(offset, 0),
                                       Math.Max(limit, 0),
                                       // Dedup can leave the running count at the bound rather than past it; the walk stopping is the proof.
                                       RenderBudget.RefuseAssetPaths(new AssetPathBound(MaxAssetPaths), Math.Max(selected.Count, MaxAssetPaths + 1),
                                                                     wholeSelection, atLeast: true)!);

        var total = selected.Count;
        var start = wholeSelection ? 0 : Math.Min(Math.Max(offset, 0), total);
        var window = wholeSelection
            ? selected
            : selected.Skip(start).Take(limit > 0 ? limit : int.MaxValue).ToList();

        // The declared cost, stated before a path is resolved: past the bound the call says what it would have spent.
        int toResolve = window.Count(s => s.Error is null)
                      + (window.Count > 0 && window[^1].PairPath is { } lastPair
                         && (window.Count < 2 || !string.Equals(lastPair, window[^2].Path, StringComparison.OrdinalIgnoreCase))
                         ? 1 : 0);
        if (RenderBudget.RefuseAssetPaths(new AssetPathBound(MaxAssetPaths), toResolve, wholeSelection) is { } tooBig)
            return new AssetStatusData(Array.Empty<AssetPathResult>(), view.BsaFailures, view.RootFailures,
                                       view.ReadIncomplete,
                                       warnings, profileName, notes, total, Math.Max(offset, 0),
                                       Math.Max(limit, 0), tooBig);

        // A TWO-ENTRY lookaside, not a call-scoped memo: a pair's halves are adjacent, so one row of history gives the identical dedup at O(1) retention.
        string? seenA = null, seenB = null;
        AssetHit? seenAHit = null, seenBHit = null;
        AssetHit Resolve(string p)
        {
            if (seenA is not null && string.Equals(p, seenA, StringComparison.OrdinalIgnoreCase)) return seenAHit!;
            if (seenB is not null && string.Equals(p, seenB, StringComparison.OrdinalIgnoreCase)) return seenBHit!;
            return view.Resolve(p);
        }

        var results = new List<AssetPathResult>(window.Count);
        foreach (var sel in window)
        {
            var p = (sel.Path ?? "").Trim();
            if (sel.Error is not null) { results.Add(new AssetPathResult(p, null, sel.Error, null, sel.FormId)); continue; }
            try
            {
                var hit = Resolve(p);
                // Only on ABSENT, and only VERIFIED prefixes: a path taken off a record is stored relative to its root folder.
                var suggest = hit.Exists ? Array.Empty<string>()
                                         : AssetPathHint.VerifiedPrefixes(view, p, AssetPathHint.AssetRoots);
                var pair = sel.PairPath is null ? null : Resolve(sel.PairPath);
                var row = new AssetPathResult(p, hit, null, suggest, sel.FormId, sel.Slot, sel.PairPath, pair);
                results.Add(hash && hit.Exists ? WithHash(row, view.ResolveForPlacement(p)) : row);
                seenA = p; seenAHit = hit;
                seenB = sel.PairPath; seenBHit = pair;
            }
            catch (ArgumentException ex) { results.Add(new AssetPathResult(p, null, ex.Message, null, sel.FormId)); }   // bad path → per-path note, never a batch failure
        }
        // Root failures are read AFTER the reads that fill them; warnings and profile name are the capture's, pinned with the view.
        return new AssetStatusData(results, view.BsaFailures, view.RootFailures, view.ReadIncomplete,
                                   warnings, profileName,
                                   notes, total, Math.Max(offset, 0),    // the offset ASKED for, so a past-the-end page can say so
                                   Math.Max(limit, 0));                  // the limit ASKED for, so the next-page advice repeats it
    }

    /// <summary>The winning copy's content hash: the loose file's bytes or the archive entry's, read by the shared winner read.</summary>
    static AssetPathResult WithHash(AssetPathResult row, PlacementResolution place)
    {
        if (place.Sources.Count == 0) return row with { WinnerHashNote = "the winning copy could not be located to read" };
        var (bytes, error) = AssetResolver.ReadPlacementSource(place.Sources[0]);
        if (bytes is null) return row with { WinnerHashNote = error ?? "the winning copy could not be read" };
        return row with { WinnerSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant() };
    }

    /// <summary>One entry of an <c>asset_status</c> selection: the path, and on a <c>formids=</c> row the NPC, the slot and the other half's path. <c>Error</c> answers as its own row.</summary>
    readonly record struct Selection(string Path, string? FormId, FaceGenSlot? Slot, string? PairPath, string? Error = null);

    /// <summary>A form-scope string to getter Types, or null when it names neither a type nor a link-interface group; see <see cref="TypeLookup.ResolveScope"/>.</summary>
    internal IReadOnlyList<Type>? ResolveFormScope(string type) => _host.Types.ResolveScope(type);

    /// <summary>The provider record for a CHOSEN source, carrying the off-order provenance only the copy actually read can have.</summary>
    static NifProvider NifProviderFor(PlacementSource s)
        => new(s.ProviderName, KindLabel(s.Kind), s.OffOrder, s.OwnerEnabled);

    /// <summary>Answer <c>source_provider=</c> for the NIF surface through the ONE source policy every asset caller
    /// rides, or hand back the refusal sentence. Shared by nif_inspect and nif_set, which have drifted once before.</summary>
    static (PlacementSource? Source, string? Error, bool Absent) NifPick(AssetResolver.AssetView view, PlacementResolution place, string rel, string sourceProvider)
    {
        // Parse, not Named: the refusal's tail teaches the '*winner' pole, so this surface has to take it.
        var choice = AssetSourceChoice.Parse(sourceProvider);
        var pick = AssetSourceSelection.Select(place, choice, n => view.TryResolveOffOrderProvider(n, rel));
        if (pick.Verdict == AssetSourceVerdict.Selected) return (pick.Source, null, false);
        // The winner pole over an empty universe is the ABSENT case, not a named miss, and Absent travels with it.
        if (choice.Pole != AssetSourcePole.Named)
            return (null, "ABSENT — no active mod or BSA provides '" + rel + "', so there is no winner to read."
                        + (AssetPathHint.MeshHint(view, rel) is { } wh ? " " + wh : ""), true);
        // A named miss is NOT an absence — it says which mod and carries its own inline caveat instead.
        return (null, WriteSentences.PlaceSourceNamedAbsent(
            sourceProvider, rel, pick.ProviderNames,
            pick.OffOrderReason, pick.OffOrderUnreadableName, pick.OffOrderUnreadableCause,
            AssetPathHint.MeshHint(view, rel), place.ReadIncomplete), false);
    }

    /// <summary>Render an <see cref="AssetKind"/> as the tool-facing label. An explicit switch, so a new kind renders its real name instead of being mislabelled.</summary>
    static string KindLabel(AssetKind k) => k switch { AssetKind.Bsa => "BSA", AssetKind.Loose => "loose", var other => other.ToString() };

    // ---- NIF layer: whitelisted writes into a mesh (housecarl_nif_set) ----

    /// <summary>Apply the whitelisted write ops to a mesh: resolve to the winning copy (or
    /// <paramref name="sourceProvider"/>'s), read the bytes in process, hand them to <see cref="NifService.Set"/>,
    /// which verifies or refuses loudly, then place the verified bytes. Two lanes, mirroring the record writes: a
    /// loose override in a SkyWright folder, or IN-PLACE behind the same consent handshake with no backup. Serialized
    /// on the write gate, and "wrote it" is never "it wins" (docs/architecture/assets.md).</summary>
    public NifSetResult NifSet(string relPath, IReadOnlyList<NifSetOp> ops, string? sourceProvider, string? patchName, string? into, bool inPlace, bool acknowledge)
    {
        var rel = (relPath ?? "").Trim();
        if (rel.Length == 0) return NifSetResult.Fail("no mesh path given. Pass a Data-relative path, e.g. 'meshes\\armor\\iron\\cuirass_1.nif'.");
        if (ops is null || ops.Count == 0) return NifSetResult.Fail("no write op given — pass at least one op (e.g. set_flags, rename_shape).");
        if (inPlace && !string.IsNullOrWhiteSpace(into))
            return NifSetResult.Fail("in_place and into are mutually exclusive — in_place overwrites the winning file where it sits; into= names a NEW SkyWright folder.");

        // Lock order is the write gate, then the capture's hold; contract in docs/architecture/load-order-service.md.
        lock (_host.WriteGate)
        {
            AssetCapture captured;
            try { captured = _host.CaptureAssets(); }
            catch (Exception ex) { return NifSetResult.Fail($"could not resolve the asset layer (the MO2 instance may not be readable): {ex.Message}"); }

            // Every answer built off the view carries the roots it could not read, so no refusal arm has to remember them.
            return NifSetOn(captured.View, captured.Warnings, captured.ProfileName, rel, ops, sourceProvider, patchName, into, inPlace, acknowledge)
                   with { RootFailures = captured.View.RootFailures };
        }
    }

    /// <summary>nif_set once the asset view is captured: resolve, pick, apply, verify and write. Caller holds the write gate.</summary>
    NifSetResult NifSetOn(AssetResolver.AssetView view, IReadOnlyList<string> warnings, string profileName, string rel,
                          IReadOnlyList<NifSetOp> ops, string? sourceProvider, string? patchName, string? into,
                          bool inPlace, bool acknowledge)
    {
        PlacementResolution place;
        try { place = view.ResolveForPlacement(rel); }
        catch (ArgumentException ex) { return NifSetResult.Fail($"invalid path — {ex.Message}"); }

        var providers = place.Sources.Select(s => new NifProvider(s.ProviderName, KindLabel(s.Kind))).ToList();
        // An ABSENT over a build that did not fully read may merely be unscanned; nif_inspect hedges its own per mesh.
        string HedgedAbsent(string absent)
            => place.ReadIncomplete ? absent + " " + WriteSentences.PlaceSourceScanIncomplete : absent;

        // Pick the copy to read/edit: the VFS winner, or source_provider='s, answered ahead of the ABSENT return.
        PlacementSource chosen;
        if (!string.IsNullOrWhiteSpace(sourceProvider))
        {
            var pick = NifPick(view, place, rel, sourceProvider!.Trim());
            if (pick.Error is not null)
                return NifSetResult.Fail(pick.Absent ? HedgedAbsent(pick.Error) : pick.Error, providers, profileName);
            chosen = pick.Source!;
        }
        else
        {
            if (place.Sources.Count == 0)
            {
                var hint = AssetPathHint.MeshHint(view, rel);   // same verified re-resolve as nif_inspect's ABSENT
                return NifSetResult.Fail(HedgedAbsent(
                    $"ABSENT — no active mod or BSA provides '{rel}', so there is no copy to edit." + (hint is null ? "" : " " + hint)),
                    providers, profileName);
            }
            chosen = place.Sources[0];
        }

        var (bytes, readErr) = AssetResolver.ReadPlacementSource(chosen);
        if (bytes is null) return NifSetResult.Fail(readErr ?? "could not read the resolved mesh bytes.", providers, profileName);

        // ---- apply and verify (pure; nothing is written unless this returns verified bytes) ----
        var outcome = NifService.Set(bytes, ops);
        if (outcome.Error is not null) return NifSetResult.Fail(outcome.Error, providers, profileName);
        var editedBytes = outcome.WrittenBytes!;
        var report = outcome.Report!;
        var chosenProv = NifProviderFor(chosen);
        // Whether the edited copy is the VFS winner or a source_provider=-named loser. Drives the "is it live" wording.
        bool editedIsWinner = place.Sources.Count > 0 && ReferenceEquals(chosen, place.Sources[0]);

        // ---- IN-PLACE lane ----
        if (inPlace)
        {
            // The lane overwrites the WINNING file with no backup, and its handshake is written about that file — so a copy the game is not loading is declined.
            if (chosen.OffOrder)
                return NifSetResult.Fail(
                    $"in-place edits the copy the game loads, but '{chosen.ProviderName}' supplied one it does not "
                    + "(see the provenance note on a read). Drop in_place to write the edited mesh into a new SkyWright "
                    + "folder instead (the default lane).", providers, profileName);
            if (chosen.Kind != AssetKind.Loose || string.IsNullOrEmpty(chosen.LooseFilePath))
                return NifSetResult.Fail(
                    $"in-place needs a LOOSE copy to overwrite, but '{rel}' resolves to {chosen.ProviderName} ({KindLabel(chosen.Kind)}). " +
                    "Drop in_place to write a loose winning override into a new SkyWright folder instead (the default lane).", providers, profileName);
            var targetPath = chosen.LooseFilePath!;
            var meshName = Path.GetFileName(targetPath);

            // The acknowledgement is recorded only once the overwrite has landed and verified, so neither the pre-flight nor a failed write spends the caller's one-time confirmation.
            bool already = _host.InPlaceConsent.IsAcknowledged(targetPath);
            if (!already && !acknowledge)
                return NifSetResult.NeedsAck(NifInPlaceHandshakeText(meshName, targetPath), chosenProv, providers, profileName);
            bool owesConsent = !already && acknowledge;

            if (InPlaceConsent.ParentUnwritable(targetPath, out var why)) return NifSetResult.Fail(why, providers, profileName);
            try { AtomicFile.WriteAllBytes(targetPath, editedBytes); }
            catch (Exception ex) { return NifSetResult.Fail($"could not overwrite '{targetPath}' in place: {ex.Message}. Nothing was written.", providers, profileName); }
            long sz; try { sz = new FileInfo(targetPath).Length; } catch { sz = -1; }
            if (sz != editedBytes.Length)
                return NifSetResult.Fail($"wrote '{meshName}' but its on-disk size ({sz}) does not match the {editedBytes.Length} verified byte(s) — verify before relying on it.", providers, profileName);

            var ackNote = _host.InPlaceConsent.Persist(owesConsent, targetPath, "edit", subject: "file");
            return NifSetResult.OkInPlace(rel, chosenProv, providers, place.Ambiguous, editedIsWinner, report, targetPath,
                MergeWarnings(report.Warnings, warnings, ackNote), profileName);
        }

        // ---- DEFAULT (new-folder) lane ----
        OutputLocations.RiderFolder rf;
        try { rf = _output.ResolvePatchModFolder(patchName, into, "SkyWright_NifEdit", new OutputLocations.RiderNaming("patch", Noun: "edited mesh")); }
        catch (InvalidOperationException ex) { return NifSetResult.Fail(ex.Message, providers, profileName); }

        var dest = Path.Combine(rf.OutputDir, rel);
        try { Directory.CreateDirectory(Path.GetDirectoryName(dest)!); AtomicFile.WriteAllBytes(dest, editedBytes); }
        catch (Exception ex)
        {
            var residue = OutputLocations.RemoveOrNameRiderResidue(rf);
            return NifSetResult.Fail($"could not write '{rel}' into the patch folder: {ex.Message}"
                + (residue is null ? "" : $" The freshly created mod folder was left at '{residue}'."), providers, profileName);
        }
        long size; try { size = new FileInfo(dest).Length; } catch { size = -1; }
        if (size != editedBytes.Length)
        {
            OutputLocations.RemoveOrNameRiderResidue(rf);
            return NifSetResult.Fail($"wrote '{rel}' but its on-disk size ({size}) does not match the {editedBytes.Length} verified byte(s) — verify before relying on it.", providers, profileName);
        }

        string? winner = providers.Count > 0 ? providers[0].Text : null;
        // MO2's overwrite folder is the TOP loose root, so no mod folder out-ranks it and no left-pane sort reaches it.
        var winSrc = place.Sources.Count > 0 ? place.Sources[0] : null;
        bool winnerIsOverwrite = winSrc is { Kind: AssetKind.Loose }
            && string.Equals(winSrc.ProviderName, AssetResolver.OverwriteLayerName, StringComparison.OrdinalIgnoreCase);
        // The folder just written into is already the winner — an into= re-edit. Sorting it above itself is not an instruction.
        bool winnerIsDestination = winSrc is not null
            && string.Equals(winSrc.ProviderName, Path.GetFileName(rf.ModFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
                             StringComparison.OrdinalIgnoreCase);
        // A BSA or the game's Data folder loses to any enabled mod's loose copy, at any priority.
        bool winnerLosesOnEnable = winSrc is not null && !winnerIsDestination
            && (winSrc.Kind == AssetKind.Bsa
                || string.Equals(winSrc.ProviderName, AssetResolver.DataLayerName, StringComparison.OrdinalIgnoreCase));
        return NifSetResult.OkNewFolder(rel, chosenProv, providers, place.Ambiguous, report, rf.ModFolder, rf.CreatedFresh, winner, MergeWarnings(report.Warnings, warnings, null), profileName)
            with { WinnerIsOverwrite = winnerIsOverwrite, WinnerIsDestination = winnerIsDestination,
                   WinnerLosesOnEnable = winnerLosesOnEnable };
    }

    /// <summary>Merge the write report's notes with the asset-layer warnings and an optional extra, so a disclosure cannot vanish by riding the other lane's list.</summary>
    static IReadOnlyList<string> MergeWarnings(IReadOnlyList<string> reportWarnings, IReadOnlyList<string> assetWarnings, string? extra)
    {
        var list = new List<string>(reportWarnings.Count + assetWarnings.Count + 1);
        list.AddRange(reportWarnings);
        list.AddRange(assetWarnings);
        if (extra is not null) list.Add(extra);
        return list;
    }

    /// <summary>The mesh-specific in-place consent prompt: it shares its lead with the plugin handshake and diverges after it, because a mesh write is a whole-file re-serialization.</summary>
    string NifInPlaceHandshakeText(string meshName, string path) =>
        InPlaceConsent.HandshakeLead(meshName, path, "mesh", "overwrites") +
        "  • The written mesh is a WHOLE-FILE re-serialization through NiflySharp's canonical writer (the way NifSkope / BodySlide rewrite a mesh on save), NOT a byte-surgical patch — then VERIFIED (only the value you edited changed; it reloads as a valid SE mesh).\n" +
        "  • It still refuses if the mesh can't be parsed or isn't a Skyrim SE stream.\n" +
        "  • The default lane (a NEW mod folder, originals untouched) stays the recommended way — this is the explicit opt-in.\n" +
        "Re-call the SAME edit with acknowledge=true to proceed.";

    // ---- place assets so the correct copies win the VFS (housecarl_place) ----

    /// <summary>Place one or more assets into a SkyWright-owned MO2 mod folder so the correct copy can win the VFS:
    /// resolve each request's providers (auto-resolving only a sole provider), read the bytes in process, and write
    /// them crash-atomically. Originals untouched; "wrote it" is not "it wins" (docs/architecture/assets.md).</summary>
    public PlaceOutcome PlaceAssets(IReadOnlyList<PlaceRequest> requests, string? patchName, string? into)
    {
        if (requests is null || requests.Count == 0) return PlaceOutcome.Fail("no assets to place.");

        lock (_host.WriteGate)                                             // one placement batch at a time: resolve, stage, commit
        {
            // Precondition: the write gate is held for the WHOLE method, which straddles two gate holds. Do not call PlaceOne or capture assets outside that hold.
            OutputLocations.RiderFolder rf;
            try { rf = _output.ResolvePatchModFolder(patchName, into, "SkyWright_Assets", new OutputLocations.RiderNaming("patch", Noun: "placed files")); }   // neutral default stem; a caller with a better name passes patch
            catch (InvalidOperationException ex) { return PlaceOutcome.Fail(ex.Message); }

            // One asset build for the whole batch, captured rather than live, so no two placements describe two builds.
            AssetCapture captured;
            try { captured = _host.CaptureAssets(); }
            catch (Exception ex)
            {
                var residue = OutputLocations.RemoveOrNameRiderResidue(rf);              // nothing placed yet → a fresh folder is an orphan
                return PlaceOutcome.Fail($"could not resolve the asset layer (the MO2 instance may not be readable): {ex.Message}"
                    + (residue is null ? "" : $" The freshly created mod folder was left at '{residue}'."));
            }

            var view = captured.View;
            var results = new List<PlaceResult>(requests.Count);
            int placed = 0;
            foreach (var req in requests)
            {
                var r = PlaceOne(req, view, captured.ModsRootOrNull, rf.OutputDir);
                results.Add(r);
                if (r.Placed) placed++;
            }

            // Nothing placed into a fresh folder means an orphan to remove; a reused into= folder is never touched.
            string? leftover = placed == 0 ? OutputLocations.RemoveOrNameRiderResidue(rf) : null;
            // Taken AFTER the rows, because the view names a root only once a lookup has asked about it.
            return new PlaceOutcome(results, placed > 0 ? rf.ModFolder : null, captured.Warnings, leftover, null)
                { FreshFolder = rf.CreatedFresh, RootFailures = view.RootFailures };
        }
    }

    /// <summary>The refusal for a <c>source=</c> that reaches into MO2's mods tree, or null. An archive-plus-entry pair
    /// is judged on the archive's path and keeps its entry in the remedy, as a both-slots member keeps the archive.</summary>
    static string? RawModsSourceRefusal(string source, bool bothSlots, string? modsRoot)
    {
        var v = source.Trim().Trim('"');
        int pipe = v.IndexOf('|');
        if (ModsPathAddress.Split(pipe >= 0 ? v.Substring(0, pipe) : v, modsRoot) is not { } hit) return null;
        var remedy = bothSlots
            ? $"Address that archive instead with source_provider='{Path.GetFileName(hit.RelPath ?? v)}' and no source= — a BSA filename is a provider name, and each FaceGen slot then derives its own entry from that archive."
            : ModsPathAddress.Address(hit.ModFolder, hit.RelPath is null || pipe < 0 ? hit.RelPath : hit.RelPath + v.Substring(pipe),
                                      "source", "source_provider");
        return ModsPathAddress.Refusal("", v, remedy);
    }

    /// <summary>Place one asset: validate the destination rel-path, get the source bytes, and write them atomically
    /// under <paramref name="outDir"/>. Reports the CURRENT winner, because the placed file does not win until enabled.
    /// <paramref name="modsRoot"/> is from the same capture as <paramref name="view"/>.</summary>
    PlaceResult PlaceOne(PlaceRequest req, AssetResolver.AssetView view, string? modsRoot, string outDir)
    {
        string rel;
        try { rel = AssetResolver.ValidateRelPath(req.AssetPath); }
        catch (ArgumentException ex) { return PlaceResult.Fail(req.AssetPath, ex.Message); }

        var res = view.ResolveForPlacement(rel);                         // rel already validated — won't throw
        var winnerSrc = res.Sources.Count > 0 ? res.Sources[0] : null;
        var winner = winnerSrc is null ? null : DescribeSource(winnerSrc);
        bool winnerIsOverwrite = winnerSrc is { Kind: AssetKind.Loose }
            && string.Equals(winnerSrc.ProviderName, AssetResolver.OverwriteLayerName, StringComparison.OrdinalIgnoreCase);
        // The destination folder is ALREADY the winner — a re-place. Sorting it above itself is not an instruction.
        bool winnerIsDestination = winnerSrc is not null
            && string.Equals(winnerSrc.ProviderName, Path.GetFileName(outDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
                             StringComparison.OrdinalIgnoreCase);
        // The other end of the root list: a placed loose copy beats a BSA or Data on enable, at any mod priority.
        bool winnerLosesOnEnable = winnerSrc is not null && !winnerIsDestination
            && (winnerSrc.Kind == AssetKind.Bsa
                || string.Equals(winnerSrc.ProviderName, AssetResolver.DataLayerName, StringComparison.OrdinalIgnoreCase));

        // ---- source bytes: three shapes reach here — an on-disk file named exactly, a Data-relative path resolved
        //      through the VFS under a pole, and no source at all, which is that same lane aimed at the destination ----
        byte[] bytes; string sourceDesc;
        // The mod folder an off-order read was served from, typed rather than baked into sourceDesc.
        string? offOrderProvider = null;
        bool offOrderOwnerEnabled = false;                 // WHICH off-order reason — an unticked mod, or a ticked mod's unloaded archive
        // One normalization point for source=, ahead of the classification and every consumer, or a quoted Data-relative source classifies one way and is read another.
        var explicitSrc = NormalizeSourceArg(req.Source);
        var providerSel = req.SourceProvider?.Trim();
        if (!string.IsNullOrEmpty(explicitSrc) && !IsVfsSource(explicitSrc!))
        {
            // A raw path into the mods tree reads past the VFS, judged on the ARCHIVE's own path for a pair source.
            if (RawModsSourceRefusal(explicitSrc!, req.BothSlots, modsRoot) is { } rawErr)
                return PlaceResult.Fail(rel, rawErr, winner);
            // An on-disk source already IS one exact copy, so a pole cannot apply to it — said, never dropped.
            if (!string.IsNullOrEmpty(providerSel))
                return PlaceResult.Fail(rel, WriteSentences.PlaceSourceProviderNeedsRelPath, winner);
            var (b, desc, err) = ReadExplicitSource(explicitSrc!, rel);
            if (err is not null) return PlaceResult.Fail(rel, err, winner);
            bytes = b!; sourceDesc = desc!;
        }
        else
        {
            // The SOURCE path: the Data-relative one the caller named, else the destination (the original lane).
            bool sourceNamed = !string.IsNullOrEmpty(explicitSrc);
            string srcRel = rel;
            if (sourceNamed)
            {
                try { srcRel = AssetResolver.ValidateRelPath(explicitSrc!); }
                catch (ArgumentException ex) { return PlaceResult.Fail(rel, $"source '{explicitSrc}': {ex.Message}", winner); }
            }
            var srcRes = sourceNamed ? view.ResolveForPlacement(srcRel) : res;
            // The off-order lane goes through the one source policy rather than being spelled here.
            var choice = AssetSourceChoice.Parse(providerSel);
            var pick = AssetSourceSelection.Select(srcRes, choice,
                                                   n => view.TryResolveOffOrderProvider(n, srcRel));

            // Both named-provider misses render as one refusal. Gated on the POLE, not on a passed string: '*winner' parses to the winner pole.
            if (choice.Pole == AssetSourcePole.Named
                && pick.Verdict is AssetSourceVerdict.NamedAbsent or AssetSourceVerdict.NoProvider)
                return PlaceResult.Fail(rel, WriteSentences.PlaceSourceNamedAbsent(
                    providerSel!, srcRel, pick.ProviderNames,
                    pick.OffOrderReason, pick.OffOrderUnreadableName, pick.OffOrderUnreadableCause,
                    // The root-prefix hint, verified before it is offered, like every other site that shows it.
                    AssetPathHint.AssetRootHint(view, srcRel),
                    // srcRes, not res: the caveat has to describe the scan that answered for the SOURCE path.
                    srcRes.ReadIncomplete), winner);
            if (pick.Verdict == AssetSourceVerdict.Ambiguous)
                return PlaceResult.Fail(rel, WriteSentences.PlaceSourceAmbiguous(srcRel, pick.ProviderNames), winner);
            if (pick.Verdict == AssetSourceVerdict.NoProvider && sourceNamed)
                return PlaceResult.Fail(rel,
                    $"nothing in the active load order provides the source '{srcRel}'."
                    + (AssetPathHint.AssetRootHint(view, srcRel) is { } srcHint ? " " + srcHint : "")
                    + (srcRes.ReadIncomplete ? " " + WriteSentences.PlaceSourceScanIncomplete : "")
                    // The other dead end: a Data-relative source= with no source_provider=, given the same route out.
                    + " " + WriteSentences.PlaceSourceNameReachesUnticked,
                    winner);
            if (pick.Verdict == AssetSourceVerdict.NoProvider)
            {
                // A path off a record is relative to its root folder, so passing it verbatim is the normal way here. Not offered on the explicit-source= arm.
                var hint = AssetPathHint.AssetRootHint(view, rel);
                // Order is load-bearing: the hint names a destination, not a source, so it must not trail an imperative about sources.
                return PlaceResult.Fail(rel,
                    $"nothing in the active load order provides '{rel}', so there is no copy to auto-place."
                    + (hint is null ? "" : " " + hint)
                    + " Pass source= the copy to place — a Data-relative path (resolved through the VFS, with"
                    + " source_provider= to name which mod's copy), a full loose path, '<archive.bsa>|<entry>', or a '.bsa' path."
                    // The commonest way here is that the only copy lives in a mod MO2 does not load, and naming a mod reaches it.
                    + " " + WriteSentences.PlaceSourceNameReachesUnticked
                    + (res.ReadIncomplete ? " " + WriteSentences.PlaceSourceScanIncomplete : ""),
                    winner);
            }
            var (b, desc, err) = ReadResolvedSource(pick.Source!);
            if (err is not null) return PlaceResult.Fail(rel, err, winner);
            bytes = b!;
            if (pick.Source!.OffOrder) { offOrderProvider = pick.Source.ProviderName; offOrderOwnerEnabled = pick.Source.OwnerEnabled; }
            // A source read from a different path than the destination is a RENAME and the render has to say so; keyed on the paths differing, not on a source being named.
            sourceDesc = sourceNamed && !SameAssetPath(srcRel, rel) ? $"{srcRel} — {desc}" : desc!;
        }

        // ---- crash-atomic place under the owned folder (originals untouched; same-volume staging done in the core) ----
        var dest = Path.Combine(outDir, rel);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            AtomicFile.WriteAllBytes(dest, bytes);
        }
        catch (Exception ex) { return PlaceResult.Fail(rel, $"could not write '{rel}' into the patch folder: {ex.Message}", winner); }

        // ---- integrity: truncation / short-write detection, not a content hash — the swap is atomic ----
        long size; try { size = new FileInfo(dest).Length; } catch { size = -1; }
        if (size != bytes.Length)
            return PlaceResult.Fail(rel,
                $"wrote '{rel}' but its on-disk size ({size}) does not match the {bytes.Length} source byte(s) — verify before relying on it.", winner);
        return new PlaceResult(rel, true, bytes.Length, sourceDesc, winner, null)
            { SourceOffOrderProvider = offOrderProvider, SourceOffOrderOwnerEnabled = offOrderOwnerEnabled,
              WinnerIsOverwrite = winnerIsOverwrite, WinnerIsDestination = winnerIsDestination,
              WinnerLosesOnEnable = winnerLosesOnEnable };
    }

    /// <summary>Read an ON-DISK source= the caller named exactly: an archive-plus-entry pair, a '.bsa' path (the entry
    /// is the destination rel-path), or a fully-qualified loose path. A Data-relative source never reaches here.</summary>
    static (byte[]? bytes, string? desc, string? error) ReadExplicitSource(string source, string destRel)
    {
        // The whole-string trim happened in NormalizeSourceArg; the per-part trims stay, because each side of a pair can carry its own quotes.
        int bar = source.IndexOf('|');
        if (bar >= 0)
            return ReadBsaEntry(source[..bar].Trim().Trim('"'), source[(bar + 1)..].Trim().Trim('"'));
        if (source.EndsWith(".bsa", StringComparison.OrdinalIgnoreCase))
            return ReadBsaEntry(source, destRel);                        // .bsa with no explicit entry → entry := the destination path
        string path;
        try { path = Path.GetFullPath(source); }
        catch (Exception ex) { return (null, null, $"source '{source}' is not a usable path: {ex.Message}"); }
        if (!File.Exists(path)) return (null, null, $"source file not found: '{path}'.");
        try { return (File.ReadAllBytes(path), $"loose file {path}", null); }
        catch (Exception ex) { return (null, null, $"could not read source file '{path}': {ex.Message}"); }
    }

    /// <summary>Read the bytes of an AUTO-resolved provider: loose off disk, or a BSA's single entry natively.</summary>
    static (byte[]? bytes, string? desc, string? error) ReadResolvedSource(PlacementSource s)
    {
        if (s.Kind == AssetKind.Loose)
        {
            var p = s.LooseFilePath!;
            if (!File.Exists(p)) return (null, null, $"the resolved loose source '{p}' is no longer on disk.");
            try { return (File.ReadAllBytes(p), $"loose file {p} (from {s.ProviderName})", null); }
            catch (Exception ex) { return (null, null, $"could not read resolved source '{p}': {ex.Message}"); }
        }
        return ReadBsaEntry(s.ArchivePath!, s.EntryPath);
    }

    /// <summary>Read one entry out of a BSA natively, with named errors for a missing archive, a missing entry, or an unreadable archive.</summary>
    static (byte[]? bytes, string? desc, string? error) ReadBsaEntry(string archive, string entry)
    {
        string ap;
        try { ap = Path.GetFullPath(archive.Trim('"')); }
        catch (Exception ex) { return (null, null, $"source archive '{archive}' is not a usable path: {ex.Message}"); }
        if (!File.Exists(ap)) return (null, null, $"source archive not found: '{ap}'.");
        try
        {
            var b = AssetResolver.TryReadArchiveEntry(ap, entry);
            if (b is null) return (null, null, $"entry '{entry}' not found inside archive '{Path.GetFileName(ap)}'.");
            return (b, $"{Path.GetFileName(ap)}|{entry}", null);
        }
        catch (Exception ex) { return (null, null, $"could not read archive '{Path.GetFileName(ap)}': {ex.Message}"); }
    }

    /// <summary>A human label for the current winner (the sort target). "ModX (loose)" / "Y.bsa (BSA)".</summary>
    static string DescribeSource(PlacementSource s) => $"{s.ProviderName} ({(s.Kind == AssetKind.Bsa ? "BSA" : "loose")})";

    /// <summary>Do two Data-relative paths name the SAME asset, by the key the VFS resolves on? Both are already validated, so the remaining axis is CASE.</summary>
    static bool SameAssetPath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>The ONE normalization of a caller's source= — trim, then strip surrounding quotes — applied ahead of the routing decision and every consumer.</summary>
    static string? NormalizeSourceArg(string? source)
    {
        var s = source?.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        s = s.Trim('"').Trim();
        return string.IsNullOrEmpty(s) ? null : s;
    }

    /// <summary>Whether a <c>source=</c> is one a provider pole can apply to: nothing named, or a Data-relative path.
    /// False for an on-disk file, so a CALL-LEVEL pole must not be attached to such a member at all.</summary>
    internal static bool SourceTakesAProvider(string? source)
    {
        var s = NormalizeSourceArg(source);
        return string.IsNullOrEmpty(s) || IsVfsSource(s!);
    }

    /// <summary>Does this source= name a copy through the VFS rather than one exact file on disk? Fully qualified, not
    /// merely rooted, and the qualified test runs BEFORE the extension test, since a mod may ship a .bsa as an asset.</summary>
    static bool IsVfsSource(string source)
    {
        if (source.IndexOf('|') >= 0) return false;                      // '<archive.bsa>|<entry>' — an entry, not a path
        if (!Path.IsPathFullyQualified(source)) return true;             // Data-relative ⇒ the VFS answers, whatever it ends in
        return false;                                                    // a volume or UNC path ⇒ one exact file (or archive) on disk
    }

}
