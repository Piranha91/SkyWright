using System.Collections.Concurrent;
using System.Reflection;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace SkyWright.Core;

/// <summary>The load-order integrity sweep (the errors family on housecarl_check): for each plugin in scope it walks
/// every record's FormLinks and reports dangling references, missing masters, and parse failures per record and per
/// plugin. What it claims and what it does not — the scope boundary, the exemptions, the budget phases and the
/// baseline split — is in docs/architecture/check-families.md.</summary>
public static class ErrorCheck
{
    /// <summary>The BASELINE plugin set — Mutagen's own <c>Implicits.BaseMasters</c> for Skyrim SE, in the library's
    /// own order, matched by filename. Never a hand-kept list, and not the same set as houseCARL's "implicit" group.</summary>
    static readonly string[] BaseMasterNames =
        Mutagen.Bethesda.Plugins.Implicits.Get(Mutagen.Bethesda.GameRelease.SkyrimSE).BaseMasters
            .Select(m => m.FileName.String).ToArray();

    static readonly HashSet<string> BaseMasterSet = new(BaseMasterNames, StringComparer.OrdinalIgnoreCase);

    /// <summary>The names Mutagen gives a placed arm's base link, tried in order; the C1754 test holds every placed type to one.</summary>
    internal static readonly IReadOnlyList<string> ArmBaseLinkNames = new[] { "Base", "Hazard", "Projectile" };

    static readonly ConcurrentDictionary<Type, PropertyInfo?> ArmBaseProp = new();

    /// <summary>The property a placed type's base link is read from, or null when it carries none of the names.</summary>
    internal static string? ArmBaseLinkOf(Type placedType) => ArmBasePropOf(placedType)?.Name;

    // Read by reflection: each arm declares its own link, so there is no shared interface to read it from.
    static PropertyInfo? ArmBasePropOf(Type t) => ArmBaseProp.GetOrAdd(t, static t =>
    {
        foreach (var n in ArmBaseLinkNames)
            if (t.GetProperty(n, BindingFlags.Public | BindingFlags.Instance) is { } p && typeof(IFormLinkGetter).IsAssignableFrom(p.PropertyType))
                return p;
        return null;
    });

    /// <summary>A placed record's base, whatever its arm names the link; null when it has none or the link is unset.</summary>
    static FormKey? BaseOf(IPlacedGetter placed) =>
        ArmBasePropOf(placed.GetType())?.GetValue(placed) is IFormLinkGetter { FormKeyNullable: { IsNull: false } k } ? k : null;

    /// <summary>The base-game masters, in Mutagen's order — for a render that has to NAME what it counted as
    /// baseline.</summary>
    public static IReadOnlyList<string> BaseMasters => BaseMasterNames;

    /// <summary>Is this plugin filename one of <see cref="BaseMasters"/>?</summary>
    public static bool IsBaseMaster(string pluginName) => BaseMasterSet.Contains(pluginName);

    /// <summary>Sweep <paramref name="scope"/> (plugin filenames; null or empty = the whole active order minus excluded
    /// plugins) under one capture. <paramref name="limit"/> caps the dangling refs COLLECTED, never the totals, and a
    /// bad or excluded scope name fails loud. The narrowing knobs: <paramref name="offOrder"/> sweeps plugin FILES not
    /// in the active order, <paramref name="recordScope"/> which records the walk visits, <paramref name="classes"/>
    /// which error classes are looked for, <paramref name="countsOnly"/> returns histograms not listings.</summary>
    public static ErrorCheckResult Run(LoadOrderResolver resolver, IReadOnlyList<string>? scope, int limit,
                                       IReadOnlyList<(string Name, string Path)>? offOrder = null,
                                       SweepScope? recordScope = null,
                                       ErrorFindingClass classes = ErrorFindingClass.All, bool countsOnly = false,
                                       SweepExclusion.Resolved? exclude = null)
        => Run(resolver, resolver.Capture(), scope, limit, offOrder, recordScope, classes, countsOnly, exclude);

    /// <summary>The view-threaded body: a caller that already captured hands that view in, so the membership gate, the
    /// sweep and the epoch stamp all name ONE build.</summary>
    public static ErrorCheckResult Run(LoadOrderResolver resolver, LoadOrderResolver.IndexView view,
                                       IReadOnlyList<string>? scope, int limit,
                                       IReadOnlyList<(string Name, string Path)>? offOrder = null,
                                       SweepScope? recordScope = null,
                                       ErrorFindingClass classes = ErrorFindingClass.All, bool countsOnly = false,
                                       SweepExclusion.Resolved? exclude = null)
    {
        bool wantDangling = classes.HasFlag(ErrorFindingClass.Dangling);
        bool wantMasters = classes.HasFlag(ErrorFindingClass.MissingMasters);
        bool wantInjected = classes.HasFlag(ErrorFindingClass.Injected);
        bool walkRecords = wantDangling || wantInjected;
        // The injected class's SOURCE tally, for its baseline split, like the dangling one.
        var injectedBySource = wantInjected ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) : null;
        int excludedFromScope = 0;
        // counts_only=: the dangling-by-target-plugin tally, over every dangling ref in scope, never limit-capped.
        // Built only when the walk that fills it runs, so null means "not computed", never "empty".
        var histogram = countsOnly && wantDangling ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) : null;
        // The SOURCE axis, tallied on every sweep the walk runs on, and uncapped by limit= like the totals it decomposes.
        var bySource = wantDangling ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) : null;
        // Which plugins the link walk actually EXAMINED a record in, under the scope in force — not which it opened.
        var examined = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // --- resolve the plugin set to scan. A bad or excluded explicit scope name fails loud, never a silent skip. ---
        List<string> targets;
        if (scope is { Count: > 0 })
        {
            targets = new List<string>(scope.Count);
            foreach (var name in scope)
            {
                // Membership refusals are decided against THIS view and stamped with its epoch.
                if (!view.ContainsPlugin(name))
                    return ErrorCheckResult.Fail($"plugin not in the load order: {name}.{view.AbsenceClause(name)}")
                           with { Epoch = view.Epoch };
                if (view.ExcludedPlugins.TryGetValue(name, out var why))
                    return ErrorCheckResult.Fail(
                        $"plugin '{name}' was excluded from this session because it could not be parsed ({why}) — fix or remove it upstream; it cannot be checked.")
                           with { Epoch = view.Epoch };
                targets.Add(name);
            }
        }
        else if (offOrder is { Count: > 0 })
        {
            targets = new List<string>();   // the caller's explicit scope resolved ENTIRELY off-order — don't widen to the whole order
        }
        else
        {
            targets = new List<string>();
            foreach (var n in resolver.PluginNames)
                if (!view.ExcludedPlugins.ContainsKey(n)) targets.Add(n);
        }

        // The exclusion axis, applied to the SWEEP rather than to the listing, and run whenever the caller passed one
        // even where it expands to nothing.
        if (exclude is not null)
        {
            // Case-insensitive explicitly: plugin filenames are matched that way everywhere else in this sweep.
            var drop = new HashSet<string>(exclude.Names, StringComparer.OrdinalIgnoreCase);
            // Only the names the CALLER TYPED are held against the scope; a group member that is not here is ordinary.
            var inScope = new HashSet<string>(targets, StringComparer.OrdinalIgnoreCase);
            foreach (var name in offOrder ?? Array.Empty<(string Name, string Path)>()) inScope.Add(name.Name);
            foreach (var name in exclude.TypedNames)
                if (!inScope.Contains(name))
                    return ErrorCheckResult.Fail(
                        $"exclude= names '{name}', which is not in the scope this sweep would cover.{view.AbsenceClause(name)} " +
                        "Nothing was swept — an exclusion that matches nothing would return the findings you asked to leave out.")
                           with { Epoch = view.Epoch };

            int targetsBefore = targets.Count;
            int offBefore = offOrder?.Count ?? 0;
            // The whole scope this sweep would have covered, captured before either filter runs — the off-order count
            // included, because a plugins= resolving entirely off-order leaves targets deliberately empty.
            int scopeBefore = targetsBefore + offBefore;
            targets.RemoveAll(drop.Contains);
            excludedFromScope = targetsBefore - targets.Count;
            if (offOrder is { Count: > 0 })
            {
                offOrder = offOrder.Where(o => !drop.Contains(o.Name)).ToList();
                excludedFromScope += offBefore - offOrder.Count;
            }
            if (targets.Count == 0 && (offOrder is null || offOrder.Count == 0))
                return ErrorCheckResult.Fail(
                    $"exclude= removed every plugin this sweep would have covered ({scopeBefore} in scope, all excluded) — " +
                    "there is nothing left to check. Narrow exclude=, or widen plugins=.")
                       with { Epoch = view.Epoch };
        }

        // The subset claim is qualified under a record scope whenever the plugin-level master count is also in play.
        var filterNote = SweepFindings.FilterNote(
            recordScope is null ? null
                : wantMasters
                    ? "the dangling / unscannable counts below are for THIS narrowed scope; the missing-master count is "
                      + "PLUGIN-level (read off the master table) and is NOT narrowed by it."
                    : SweepFindings.ScopedCountsClaim,
            recordScope?.Label, SweepFindings.Describe(classes),
            // Stated whenever the caller PASSED an exclusion, zero included.
            exclude is not null ? $"exclude= left out {excludedFromScope} plugin(s)" : null);

        var reports = new List<PluginErrors>();
        int totalDangling = 0, totalMissing = 0, totalUnscannable = 0, engineSupplied = 0, totalInjected = 0;
        int danglingBudget = limit, injectedBudget = limit;
        // Off-order files' own keys, for an injected check whose master is another off-order file of this call.
        var offOrderPaths = offOrder?.ToDictionary(o => o.Name, o => o.Path, StringComparer.OrdinalIgnoreCase);
        var offOrderOwnKeys = new Dictionary<string, HashSet<FormKey>>(StringComparer.OrdinalIgnoreCase);

        // The master whose FormID space this record sits in when that master is loaded but does not define it, else null.
        string? InjectedMaster(string plugin, FormKey fk)
        {
            var master = fk.ModKey.FileName.String;
            if (master.Equals(plugin, StringComparison.OrdinalIgnoreCase) || EngineImplicit.IsImplicit(fk)) return null;
            if (view.ContainsPlugin(master)) return view.Touches(fk, master) ? null : master;
            if (offOrderPaths is not null && offOrderPaths.TryGetValue(master, out var mPath))
            {
                if (!offOrderOwnKeys.TryGetValue(master, out var own))
                    offOrderOwnKeys[master] = own = OwnKeys(mPath);
                return own.Contains(fk) ? null : master;
            }
            return null;   // a master absent from the order: the missing-master finding, not this one
        }

        // The order's large-reference lists, read on the first reference with a missing base.
        WorldspaceLargeReferences? largeRefs = null;

        // The worldspace a reference stands in, from the order's containment index: FormKey.Null for an interior cell,
        // null when the index does not know the reference's cell.
        FormKey? WorldspaceOf(FormKey reference) =>
            view.ParentOf(reference) is { } cell ? view.ParentOf(cell) ?? FormKey.Null : null;

        // Record one injected record: counted always, listed while the budget lasts and the call lists.
        void NoteInjected(string plugin, FormKey fk, IMajorRecordGetter body, string master, List<InjectedRecord> into,
                          Func<FormKey, bool>? definedHere = null, Func<FormKey, string?>? listedHere = null)
        {
            totalInjected++;
            Bump(injectedBySource, plugin);
            if (countsOnly || injectedBudget <= 0) return;
            var missing = MissingBase(body, definedHere);
            string? list = missing is null ? null
                         : listedHere is not null ? listedHere(fk)
                         : (largeRefs ??= WorldspaceLargeReferences.InOrder(view)).ListedBy(fk, WorldspaceOf(fk));
            into.Add(new InjectedRecord(fk, RecordNaming.StripOverlay(body.GetType().Name), body.EditorID, master,
                                        FirstCarrier(view, fk, plugin), missing, list));
            injectedBudget--;
        }

        // A placed reference's base when no plugin in reach defines it, else null. What the game then does depends on
        // whether a large-reference list names it (InjectedSentences.Row).
        FormKey? MissingBase(IMajorRecordGetter body, Func<FormKey, bool>? definedHere)
        {
            if (body is not IPlacedGetter placed || BaseOf(placed) is not { } b) return null;
            if (view.ResolveWinner(b) is not null || EngineImplicit.IsImplicit(b) || definedHere?.Invoke(b) == true) return null;
            return b;
        }

        // The per-plugin sweep, called in two phases below so the vanilla baseline cannot consume limit= before any
        // mod plugin is reached. What each plugin FINDS never depends on limit=; only what gets LISTED.
        void SweepActivePlugin(string plugin)
        {
            string? scanError = null;

            // Missing masters, read independently of the record walk so a walk fault still reports the master state.
            var missingMasters = new List<string>();
            if (wantMasters)
            {
                try
                {
                    foreach (var m in view.DeclaredMasters(plugin))
                        if (!view.ContainsPlugin(m)) missingMasters.Add(m);
                }
                catch (Exception ex) { scanError = $"could not read the master list: {ex.GetType().Name}: {ex.Message}"; }
                missingMasters.Sort(StringComparer.OrdinalIgnoreCase);
            }

            var dangling = new List<DanglingRef>();
            var injected = new List<InjectedRecord>();
            int unscannable = 0;
            var unscannableSamples = new List<string>();

            // findings= excluded 'dangling' and 'injected' ⇒ the per-record walk is skipped wholesale, and the render must
            // then print the dangling and unscannable lines as "not checked" rather than 0.
            try
            {
                foreach (var (fk, _, body, _) in walkRecords
                             ? view.RecordsIn(new[] { plugin }, recordScope?.Types)
                             : Enumerable.Empty<(FormKey, int, IMajorRecordGetter, string)>())
                {
                    // Per-record fault isolation: one record Mutagen cannot parse is excluded and accounted.
                    try
                    {
                        // Record scope tested before the deleted-record rule and the link walk.
                        if (recordScope is not null && !recordScope.Matches(fk, body)) continue;
                        examined.Add(plugin);
                        // Injected is a fact of the record's identity, so it is tested before the deleted-record rule.
                        if (wantInjected && InjectedMaster(plugin, fk) is { } im) NoteInjected(plugin, fk, body, im, injected);
                        if (!wantDangling) continue;
                        // A DELETED record links to nothing — the shared rule, excluded before the walk.
                        if (DeletedRecordRule.HasNoLiveBody(body)) continue;
                        if (body is not IFormLinkContainerGetter flc) continue;
                        Dictionary<FormKey, int>? ownerVarExempt = null;   // built lazily on this record's first otherwise-dangling link (see UntypedOwnerVariableData)
                        Dictionary<FormKey, Queue<string>>? paths = null;  // the field paths of this record's dangling targets, built on first listing
                        foreach (var link in flc.EnumerateFormLinks())
                        {
                            var target = link.FormKey;
                            if (target.IsNull) continue;            // a null FormLink is a legal optional — not an error (see the class-doc boundary)
                            if (view.ResolveWinner(target) is not null) continue;   // resolves → fine
                            if (EngineImplicit.IsImplicit(target)) { engineSupplied++; continue; }   // engine-supplied (NullTextureSet, PlayerRef, ...): no plugin defines them, but they are real, never dangling; counted so the skip shows
                            ownerVarExempt ??= UntypedOwnerVariableData(body);      // an UntypedOwner's VariableData word is a RequiredRank int (esp. -1 → FFFFFFFF), not a reference
                            if (ownerVarExempt.TryGetValue(target, out int rank) && rank > 0) { ownerVarExempt[target] = rank - 1; continue; }
                            totalDangling++;
                            Bump(bySource, plugin);                                                   // the SOURCE axis, on every mode
                            if (histogram is not null) { BumpTarget(histogram, target); continue; }   // counts_only=: tally, list nothing
                            if (danglingBudget > 0)
                            {
                                dangling.Add(new DanglingRef(fk, RecordNaming.StripOverlay(body.GetType().Name), body.EditorID, target,
                                                             NextPath(body, target, ref paths)));
                                danglingBudget--;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        unscannable++;
                        if (unscannableSamples.Count < 3) unscannableSamples.Add($"{FormIdToken.Of(fk)} — {ex.GetType().Name}: {ex.Message}");
                    }
                }
            }
            // The plugin enumeration itself faulting is NAMED per-plugin and the sweep continues.
            catch (Exception ex)
            {
                scanError = (scanError is null ? "" : scanError + "; ")
                          + $"record enumeration aborted partway: {ex.GetType().Name}: {ex.Message}";
            }

            totalMissing += missingMasters.Count;
            totalUnscannable += unscannable;

            var mismatches = Mismatches(plugin, view.PluginPath(plugin), injected, view);

            // counts_only=: the reports list carries the honesty layer only — a plugin whose records could not be read.
            if (countsOnly)
            {
                if (unscannable > 0 || scanError is not null)
                    reports.Add(new PluginErrors(plugin, Array.Empty<DanglingRef>(), Array.Empty<string>(),
                                                 unscannable, unscannableSamples, scanError));
            }
            else if (dangling.Count > 0 || injected.Count > 0 || missingMasters.Count > 0 || unscannable > 0 || scanError is not null)
                reports.Add(new PluginErrors(plugin, dangling, missingMasters, unscannable, unscannableSamples, scanError)
                            { InjectedRecords = injected, BuildMismatchList = mismatches });
        }

        // Phase 1 — every plugin that is NOT a base-game master, in load order.
        foreach (var plugin in targets)
            if (!IsBaseMaster(plugin)) SweepActivePlugin(plugin);

        // --- off-order files (the pre-enable verify lane): the file's OWN overlay, links resolved against the active
        //     order PLUS the file's own records. Same fault-isolation contract as the active loop.
        var offOrderScanned = new List<string>();
        if (offOrder is { Count: > 0 })
        {
            foreach (var (name, path) in offOrder)
            {
                offOrderScanned.Add(name);
                string? scanError = null;
                var missingMasters = new List<string>();
                var dangling = new List<DanglingRef>();
                var injected = new List<InjectedRecord>();
                int unscannable = 0;
                var unscannableSamples = new List<string>();
                HashSet<FormKey>? ownOff = null;   // this file's own keys, read only when an injected reference's base needs them
                WorldspaceLargeReferences? ownLarge = null;      // the order's lists plus this file's own, read the same way
                Dictionary<FormKey, FormKey>? ownWorlds = null;   // this file's references to their worldspace (Null: interior)

                ISkyrimModGetter? ov = null;
                try
                {
                    ov = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE, PluginTextEncoding.ReadFor(path));

                    if (wantMasters)
                    {
                        foreach (var m in ov.ModHeader.MasterReferences)
                            if (!view.ContainsPlugin(m.Master.FileName)) missingMasters.Add(m.Master.FileName);
                        missingMasters.Sort(StringComparer.OrdinalIgnoreCase);
                    }

                    // Pass 1 — the file's OWN FormKeys, so a link into a record this same file defines does not read as
                    // dangling. Deliberately NOT record-scoped: scoping this set would manufacture dangling refs.
                    var selfKeys = new HashSet<FormKey>();
                    if (wantDangling)
                    {
                        try { foreach (var r in ov.EnumerateMajorRecords()) selfKeys.Add(r.FormKey); }
                        catch (Exception ex) { scanError = $"record enumeration aborted partway: {ex.GetType().Name}: {ex.Message}"; }
                    }

                    // Pass 2 — the link walk, per-record fault isolation (the active loop's exact contract).
                    try
                    {
                        foreach (var rec in walkRecords ? SweepScope.RecordsFrom(ov, recordScope) : Enumerable.Empty<IMajorRecordGetter>())
                        {
                            try
                            {
                                if (recordScope is not null && !recordScope.Matches(rec.FormKey, rec)) continue;
                                examined.Add(name);
                                if (wantInjected && InjectedMaster(name, rec.FormKey) is { } im)
                                    NoteInjected(name, rec.FormKey, rec, im, injected,
                                                 b => selfKeys.Contains(b) || (ownOff ??= OwnKeys(path)).Contains(b),
                                                 r => (ownLarge ??= WorldspaceLargeReferences.InOrder(view).With(ov))
                                                          .ListedBy(r, (ownWorlds ??= WorldspaceLargeReferences.WorldOfRefs(ov))
                                                              .TryGetValue(r, out var w) ? w : WorldspaceOf(r)));
                                if (!wantDangling) continue;
                                if (DeletedRecordRule.HasNoLiveBody(rec)) continue;   // same rule as the active pass above
                                if (rec is not IFormLinkContainerGetter flc) continue;
                                Dictionary<FormKey, int>? ownerVarExempt = null;   // see UntypedOwnerVariableData
                                Dictionary<FormKey, Queue<string>>? paths = null;  // see NextPath
                                foreach (var link in flc.EnumerateFormLinks())
                                {
                                    var target = link.FormKey;
                                    if (target.IsNull) continue;
                                    if (view.ResolveWinner(target) is not null) continue;
                                    if (selfKeys.Contains(target)) continue;            // defined by this very file
                                    if (EngineImplicit.IsImplicit(target)) { engineSupplied++; continue; }
                                    ownerVarExempt ??= UntypedOwnerVariableData(rec);   // RequiredRank int mis-exposed as a FormLink
                                    if (ownerVarExempt.TryGetValue(target, out int rank) && rank > 0) { ownerVarExempt[target] = rank - 1; continue; }
                                    totalDangling++;
                                    Bump(bySource, name);                                                     // the SOURCE axis, keyed by the off-order FILE (which can itself be a base master — see BaseMastersSwept below)
                                    if (histogram is not null) { BumpTarget(histogram, target); continue; }   // counts_only=
                                    if (danglingBudget > 0)
                                    {
                                        dangling.Add(new DanglingRef(rec.FormKey, RecordNaming.StripOverlay(rec.GetType().Name), rec.EditorID, target,
                                                                     NextPath(rec, target, ref paths)));
                                        danglingBudget--;
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                unscannable++;
                                if (unscannableSamples.Count < 3) unscannableSamples.Add($"{FormIdToken.Of(rec.FormKey)} — {ex.GetType().Name}: {ex.Message}");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        scanError = (scanError is null ? "" : scanError + "; ")
                                  + $"record enumeration aborted partway: {ex.GetType().Name}: {ex.Message}";
                    }
                }
                catch (Exception ex)
                {
                    scanError = $"could not open '{path}' as a Skyrim plugin: {ex.GetType().Name}: {ex.Message}";
                }
                finally { (ov as IDisposable)?.Dispose(); }

                totalMissing += missingMasters.Count;
                totalUnscannable += unscannable;
                var mismatches = Mismatches(name, path, injected, view, offOrderPaths);

                if (countsOnly)                                   // the honesty layer only — see the active loop above
                {
                    if (unscannable > 0 || scanError is not null)
                        reports.Add(new PluginErrors(name, Array.Empty<DanglingRef>(), Array.Empty<string>(),
                                                     unscannable, unscannableSamples, scanError));
                }
                else if (dangling.Count > 0 || injected.Count > 0 || missingMasters.Count > 0 || unscannable > 0 || scanError is not null)
                    reports.Add(new PluginErrors(name, dangling, missingMasters, unscannable, unscannableSamples, scanError)
                                { InjectedRecords = injected, BuildMismatchList = mismatches });
            }
        }

        // Phase 2 — the base-game masters LAST, on what the rest of the order left.
        foreach (var plugin in targets)
            if (IsBaseMaster(plugin)) SweepActivePlugin(plugin);

        // Reports are BUILT in budget-phase order but READ in load order.
        if (reports.Count > 1 && targets.Any(IsBaseMaster))
        {
            var position = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < targets.Count; i++) position[targets[i]] = i;
            for (int i = 0; i < offOrderScanned.Count; i++) position[offOrderScanned[i]] = targets.Count + i;
            reports = reports.OrderBy(p => position.TryGetValue(p.Plugin, out var i) ? i : int.MaxValue).ToList();
        }

        // The baseline split, derived from the ONE source tally, so "is this plugin baseline" is asked in one place.
        int baselineDangling = bySource is null ? 0 : bySource.Where(kv => IsBaseMaster(kv.Key)).Sum(kv => kv.Value);
        int baselineInjected = injectedBySource is null ? 0 : injectedBySource.Where(kv => IsBaseMaster(kv.Key)).Sum(kv => kv.Value);
        // WHICH base masters this sweep actually looked at — the swept SUBSET, built from `examined` so it covers the
        // active and off-order lanes alike. In Mutagen's own order, so the render is stable across sweeps.
        var baseSwept = BaseMasterNames.Where(examined.Contains).ToList();
        // Whether the sweep had any NON-base plugin in scope at all — stated by the layer that resolved the targets,
        // because PluginsScanned and the swept-base count measure different things and diverge.
        bool nonBaseInScope = targets.Any(t => !IsBaseMaster(t));

        // What the budget dropped, by plugin, is deliberately NOT computed here: CheckAccounting subtracts against
        // what the RESPONSE emitted, which covers the listing budget and max_chars at once.

        return new ErrorCheckResult(reports, targets.Count + offOrderScanned.Count, totalDangling, totalMissing,
                                    totalUnscannable, view.ExcludedPlugins, null, offOrderScanned,
                                    filterNote, classes, histogram is null ? null : SweepFindings.Histogram(histogram),
                                    countsOnly, view.Epoch,
                                    bySource is null ? null : SweepFindings.Histogram(bySource),
                                    baselineDangling, baseSwept, nonBaseInScope, limit,
                                    recordScope?.TypeScopeLabel, engineSupplied, totalInjected, baselineInjected);
    }

    /// <summary>Bump the <c>counts_only=</c> dangling histogram for one broken target, keyed by the PLUGIN the target
    /// form lives in — the diagnostic the per-source-plugin grouping never gave.</summary>
    static void BumpTarget(Dictionary<string, int> acc, FormKey target)
        => Bump(acc, target.ModKey.FileName.String);

    /// <summary>Bump one plugin-keyed tally; a null accumulator means that axis is not being collected, so the call is
    /// a no-op rather than the caller's problem at every bump site.</summary>
    static void Bump(Dictionary<string, int>? acc, string key)
    {
        if (acc is null) return;
        acc[key] = acc.TryGetValue(key, out var c) ? c + 1 : 1;
    }

    /// <summary>The earliest plugin in the order, other than <paramref name="plugin"/>, that carries <paramref name="fk"/>:
    /// the copy the game creates the injected record from (xEdit's model), or null when this plugin comes first.</summary>
    static string? FirstCarrier(LoadOrderResolver.IndexView view, FormKey fk, string plugin)
    {
        var touching = view.TouchingPlugins(fk);
        if (touching is null || touching.Count == 0) return null;
        int mine = view.OrderIndexOf(plugin);
        var first = touching.OrderBy(view.OrderIndexOf).First();
        if (first.Equals(plugin, StringComparison.OrdinalIgnoreCase)) return null;
        return mine >= 0 && view.OrderIndexOf(first) > mine ? null : first;   // only an EARLIER carrier is the one created
    }

    /// <summary>The FormKeys a plugin file defines itself.</summary>
    static HashSet<FormKey> OwnKeys(string path)
    {
        var keys = new HashSet<FormKey>();
        try
        {
            using var ov = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
            foreach (var r in ov.EnumerateMajorRecords()) if (r.FormKey.ModKey == ov.ModKey) keys.Add(r.FormKey);
        }
        catch { /* unreadable: no keys, so every record into it reads injected; the file's own sweep names the fault */ }
        return keys;
    }

    /// <summary>The build mismatches the descriptions show for the masters a plugin's injected records sit in. Read only
    /// for a plugin with listed injected records.</summary>
    static IReadOnlyList<MasterBuildMismatch> Mismatches(string plugin, string? pluginPath, List<InjectedRecord> injected,
                                                         LoadOrderResolver.IndexView view,
                                                         IReadOnlyDictionary<string, string>? offOrderPaths = null)
    {
        if (injected.Count == 0) return Array.Empty<MasterBuildMismatch>();
        var desc = MasterBuild.DescriptionOf(pluginPath);
        var list = new List<MasterBuildMismatch>();
        foreach (var master in injected.Select(i => i.Master).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var mPath = view.PluginPath(master) ?? (offOrderPaths is not null && offOrderPaths.TryGetValue(master, out var op) ? op : null);
            if (MasterBuild.Compare(desc, master, MasterBuild.DescriptionOf(mPath)) is { } mm) list.Add(mm);
        }
        return list;
    }

    /// <summary>The field path of the next listed dangling link to <paramref name="target"/> in <paramref name="body"/>.
    /// Every occurrence of one target is dangling alike, so the k-th listed row takes the k-th path the property walk
    /// found, less the UntypedOwner VariableData words the sweep exempts. Null when the walk found fewer paths than
    /// rows: the renders then say the path was not found, never guess one.</summary>
    static string? NextPath(IMajorRecordGetter body, FormKey target, ref Dictionary<FormKey, Queue<string>>? memo)
    {
        memo ??= new Dictionary<FormKey, Queue<string>>();
        if (!memo.TryGetValue(target, out var queue))
        {
            List<string> found;
            try { found = FormLinkPaths.Locate(body, target).ToList(); }
            catch { found = new List<string>(); }
            if (UntypedOwnerVariableData(body).TryGetValue(target, out int exempt))
                for (int k = 0; k < exempt; k++)
                {
                    int at = found.FindIndex(p => p.EndsWith(".VariableData", StringComparison.Ordinal));
                    if (at >= 0) found.RemoveAt(at);
                }
            memo[target] = queue = new Queue<string>(found);
        }
        return queue.Count > 0 ? queue.Dequeue() : null;
    }

    /// <summary>Every FormKey carried in an <see cref="IUntypedOwnerGetter.VariableData"/> slot in
    /// <paramref name="body"/>, as a multiset — the FormKeys the dangling sweep must NOT flag, because that second
    /// COED word is a RequiredRank int Mutagen exposes as a FormLink. Only that word is dropped; the owner form itself
    /// is still checked. Contract in docs/architecture/check-families.md.</summary>
    static Dictionary<FormKey, int> UntypedOwnerVariableData(IMajorRecordGetter body)
    {
        var acc = new Dictionary<FormKey, int>();
        void Add(IExtraDataGetter? ed)
        {
            if (ed?.Owner is not IUntypedOwnerGetter uo) return;
            var vk = uo.VariableData.FormKey;
            if (vk.IsNull) return;                                     // a null second word is a legal optional anyway (never flagged)
            acc[vk] = acc.TryGetValue(vk, out var c) ? c + 1 : 1;
        }
        switch (body)
        {
            case IContainerGetter cont:    if (cont.Items   is { } items)   foreach (var it in items) Add(it.Data);      break;
            case ILeveledItemGetter lvli:  if (lvli.Entries is { } liEnts)  foreach (var e in liEnts) Add(e.ExtraData);  break;
            case ILeveledNpcGetter lvln:   if (lvln.Entries is { } lnEnts)  foreach (var e in lnEnts) Add(e.ExtraData);  break;
            case ILeveledSpellGetter lvsp: if (lvsp.Entries is { } lsEnts)  foreach (var e in lsEnts) Add(e.ExtraData);  break;
        }
        return acc;
    }
}

/// <summary>One broken reference: the SOURCE record (FormKey, catalog type, editorid), the TARGET FormKey no active
/// plugin defines, and the field <paramref name="Path"/> the link sits in, in the read grammar (null when the property
/// walk did not find it).</summary>
public sealed record DanglingRef(FormKey Source, string SourceType, string? SourceEditorId, FormKey Target, string? Path = null);

/// <summary>Every error found in one plugin: its dangling references (capped across the sweep), the masters it declares
/// that are not present in the active order, the count and samples of records that could not be scanned, and a
/// <paramref name="ScanError"/> if the plugin's own enumeration faulted.
/// <paramref name="InstalledButInactiveMasters"/> is the subset of <paramref name="MissingMasters"/> whose file IS
/// somewhere in the MO2 install; <b>null means NOT CLASSIFIED</b>, never "none of them".</summary>
public sealed record PluginErrors(
    string Plugin,
    IReadOnlyList<DanglingRef> Dangling,
    IReadOnlyList<string> MissingMasters,
    int UnscannableRecords,
    IReadOnlyList<string> UnscannableSamples,
    string? ScanError,
    IReadOnlyList<string>? InstalledButInactiveMasters = null)
{
    /// <summary>Records carrying a master's FormID that the loaded master does not define (the injected class).</summary>
    public IReadOnlyList<InjectedRecord>? InjectedRecords { get; init; }
    /// <summary>The injected records, never null.</summary>
    public IReadOnlyList<InjectedRecord> Injected => InjectedRecords ?? Array.Empty<InjectedRecord>();
    /// <summary>Masters whose loaded build the descriptions say differs from the one this plugin names.</summary>
    public IReadOnlyList<MasterBuildMismatch>? BuildMismatchList { get; init; }
    /// <summary>The build mismatches, never null.</summary>
    public IReadOnlyList<MasterBuildMismatch> BuildMismatches => BuildMismatchList ?? Array.Empty<MasterBuildMismatch>();
}

/// <summary>The result of <see cref="ErrorCheck.Run"/>: the per-plugin reports (only plugins WITH findings), the sweep
/// totals, the plugins the index build excluded as unparseable, and — on a scope error — a recoverable
/// <see cref="Error"/> with no reports. What each field may and may not be read as, including the null-means-not-
/// computed rule on both histograms and the swept-baseline subset, is in
/// docs/architecture/check-families.md.</summary>
public sealed record ErrorCheckResult(
    IReadOnlyList<PluginErrors> Reports,
    int PluginsScanned,
    int TotalDangling,
    int TotalMissingMasters,
    int TotalUnscannableRecords,
    IReadOnlyDictionary<string, string> ExcludedPlugins,
    string? Error,
    IReadOnlyList<string>? OffOrderScanned = null,
    string? FilterNote = null,
    ErrorFindingClass Classes = ErrorFindingClass.All,
    IReadOnlyList<SweepCount>? Histogram = null,
    bool CountsOnly = false,
    string? Epoch = null,   // the swept INDEXED build's fingerprint. Stamped on success and on refusals decided against a captured build (membership/locate); null on parse-level refusals that consulted none. OffOrderScanned files are located OUTSIDE the index — their content is not under this fingerprint, so the renders qualify the stamp when any were swept
    IReadOnlyList<SweepCount>? DanglingBySource = null,
    int BaselineDangling = 0,
    IReadOnlyList<string>? BaseMastersSwept = null,
    bool NonBaseInScope = false,
    int Limit = 0,   // the listing budget this sweep was GIVEN. Carried so the response can name the knob it is telling the caller to raise without being passed it a second time — a render-side copy defaults, and a default that disagrees with the sweep puts a wrong number in front of the caller
    string? TypeScopeLabel = null,   // the scope's types, spelled with the arms any entry expanded to, when it covered MORE than one; null otherwise. There is ONE listing for the whole scope, filled plugin by plugin and type by type inside each, so a short listing can be missing any of those types entirely, and the response says so rather than letting the narrowing line read as "the rest are clean"
    int EngineSuppliedLinks = 0,
    int TotalInjected = 0,     // records carrying a master's FormID that the loaded master does not define; uncapped like the other totals
    int BaselineInjected = 0)  // the part of TotalInjected the base-game masters carry (the DLC inject on purpose)   // links the walk met to forms the engine supplies (EngineImplicit): real, not errors, counted so the skip is visible

{
    public bool Success => Error is null;
    public static ErrorCheckResult Fail(string error) =>
        new(Array.Empty<PluginErrors>(), 0, 0, 0, 0,
            new Dictionary<string, string>(), error);
}
