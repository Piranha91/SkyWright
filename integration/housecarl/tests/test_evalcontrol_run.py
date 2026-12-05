"""The AI-side evaluation's checks run end to end over SkyWright's controller suite (test_evalrun.py): the same generated
fixtures, fake probes and helpers, with the overlay planned, evaluated, finalized, bundled and verified by this module's
evalcontrol over the finished app run. These are the cases whose subject left the app's registry; each keeps the name it
had in test_evalrun.py, so the accounting finds it here by name.

`python integration/housecarl/tests/test_evalcontrol_run.py [case]` (SKYWRIGHT_CONFIG picks the build, else Release;
both SkyWright's build and this module's must be built). The oracles are the hand-derived values the app suite held for
these cases, moved unchanged into tests/fixtures/evalcontrol-run/; the record checks' cases (RECORD_CASES) are
evalrun_record_cases.py's, on the overlay.
"""
from __future__ import annotations

import hashlib
import json
import os
import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))  # the module's folder
import skywright_paths as SW  # noqa: E402  where SkyWright's checkout is
sys.path.append(str(SW.HARNESS / "tests"))  # SkyWright's own suites and fixtures the module's suites reuse
import test_evalrun as ER  # noqa: E402

ORACLES = HERE / "fixtures" / "evalcontrol-run"
EVALCONTROL = SW.tool("evalcontrol")
check, expect, load = ER.check, ER.expect, ER.load


def evalcontrol(args, cwd: Path | None = None):
    r = subprocess.run([str(EVALCONTROL)] + [str(a) for a in args], capture_output=True, text=True, encoding="utf-8",
                       errors="replace", cwd=cwd, timeout=300)
    if r.returncode != 0:
        print(r.stdout[-2000:])
        print(r.stderr[-2000:])
    return r


def overlay(run: Path) -> Path:
    """The overlay over a finished, bundled app run: planned, evaluated and finalized under run/ai. No row of the
    module's list launches a program, so no scenario reaches it."""
    ai = run / "ai"
    _overlay_steps(run, ai)
    return ai


def _overlay_steps(run: Path, ai: Path) -> None:
    for what, args in (("plan", ["plan", "--app", run, "--app-bundle", run / "bundle", "--out", ai]),
                       ("evaluate", ["evaluate", "--run", ai]), ("finalize", ["finalize", "--run", ai])):
        r = evalcontrol(args, cwd=run)
        if r.returncode != 0:
            raise RuntimeError(f"evalcontrol {what} exit {r.returncode}: {r.stderr.strip()[:300]}")


def case_10(tmp):
    """The media half of the app suite's case 10 (D8): supplied pictures are evidence only when their fingerprint is one
    an accepted receipt of the app scan measured on that arm, and the item names its provenance."""
    case = "case-10-discovery-media"
    o = load(ORACLES / f"{case}.json")
    run = tmp / case
    ER.do_plan(run, case)
    _, _, _, scen = ER.case_paths(case)
    ER.evalrun(["run", "--run", run], scen)
    ER.evalrun(["finalize", "--run", run], scen)
    ER.evalrun(["bundle", "--run", run], scen)
    # one media item whose fingerprint matches an accepted receipt, one that matches nothing
    fp = None
    cand_arm = None
    for r in sorted((run / "receipts").glob("*.json")):
        d = load(r)
        if not ((d.get("validation") or {}).get("accepted")):
            continue
        got = (((d.get("consumed") or {}).get("configuration") or {}).get("fingerprint"))
        if d.get("armId") == "baseline" and d.get("part") in (None, "arm"):
            fp = fp or got
        elif d.get("armId") != "baseline":
            cand_arm = cand_arm or d.get("armId")
    media_dir = run / "supplied"
    media_dir.mkdir(parents=True, exist_ok=True)
    for n in ("matched-shot.png", "old-shot.png", "wrong-arm-shot.png", "unsourced-shot.png"):
        (media_dir / n).write_bytes(b"\x89PNG\r\n\x1a\n" + n.encode())
    mediajson = run / "media.json"
    # media item schema 2 (bundle standard §8): kind, a described subject, state, the fingerprint and where
    # it came from, provenance. The first item's fingerprint is an accepted baseline receipt's; the second's
    # matches nothing.
    subject = {"checkId": "geometry.navmesh-ownership", "armId": "baseline",
               "description": "the contested navmesh cell from the fixture's suggested camera"}
    mediajson.write_text(json.dumps([
        {"path": str(media_dir / "matched-shot.png"), "mediaKind": "native-screenshot", "subject": subject,
         "state": "baseline", "configurationFingerprint": fp, "fingerprintSource": "asserted",
         "provenance": {"tool": "devbench", "capturedUtc": "2026-09-11T00:00:00Z"}},
        {"path": str(media_dir / "old-shot.png"), "mediaKind": "native-screenshot", "subject": subject,
         "state": "baseline", "configurationFingerprint": "deadbeef" * 8, "fingerprintSource": "asserted",
         "provenance": {"tool": "devbench", "capturedUtc": "2026-05-01T00:00:00Z"}},
        # A-3's trap: a baseline-order picture declared for the CANDIDATE arm with the baseline fingerprint.
        # The candidate's reverse part consumed the baseline order, so its receipt carries this fingerprint;
        # the comparison set is the arm's OWN configuration, so this is a mismatch, not evidence.
        {"path": str(media_dir / "wrong-arm-shot.png"), "mediaKind": "native-screenshot",
         "subject": {**subject, "armId": cand_arm or "candidate-01"},
         "state": "baseline", "configurationFingerprint": fp, "fingerprintSource": "asserted",
         "provenance": {"tool": "devbench", "capturedUtc": "2026-09-11T00:00:00Z"}},
        # a matching item that names no provenance: refused by that field, never accepted with provenance null
        {"path": str(media_dir / "unsourced-shot.png"), "mediaKind": "native-screenshot", "subject": subject,
         "state": "baseline", "configurationFingerprint": fp, "fingerprintSource": "asserted"},
    ], indent=1), encoding="utf-8")
    ai = overlay(run)
    # moved from the app suite's case 10 (9D-2): the discovery block is the overlay's; the trim plans no qualification,
    # so no candidate row. No patch search is made in an evaluation, and the block says so: an empty candidate list
    # beside an empty not-searched list would read as "no patch exists"
    block = ER.field(load(ai / "disposition.json") or {}, "discovery", default={})
    expect(block.get("candidates"), [], f"{case}: discovery.candidates is empty (no qualification ran)")
    expect(block.get("sourcesSearched"), [], f"{case}: the block names no patch source as searched")
    check(any("SkySteward" in str(s) for s in block.get("sourcesNotSearched") or []),
          f"{case}: the block says the instance, the installers and the downloads were not searched, and who searches them")
    plan_rows = [c.get("checkId") for c in (load(ai / "plan.json") or {}).get("checks") or []]
    expect([c for c in plan_rows if str(c).startswith("patch.")], [], f"{case}: a new overlay plan has no patch-discovery row")
    aib = ai / "bundle"
    evalcontrol(["bundle", "--run", ai, "--out", aib, "--media", mediajson], cwd=run)
    man = load(aib / "manifest.json") or {}
    unassessed = json.dumps(man.get("unassessedMedia", []))
    for n in o["disposition"]["unassessedMediaIncludes"]:
        check(n in unassessed, f"{case}: {n} is unassessedMedia, not evidence (D8)")
    for n in o["disposition"]["unassessedMediaExcludes"]:
        check(n not in unassessed, f"{case}: {n} is NOT unassessed (its fingerprint matched) (D8)")
    for n, reason in (o["disposition"].get("unassessedMediaReasons") or {}).items():
        rows = [u for u in man.get("unassessedMedia", []) if n in str(u.get("path"))]
        expect(rows[0].get("reason") if rows else None, reason,
               f"{case}: {n} is unassessed by ONE closed reason (D8, media item schema 2)")
    ev = json.dumps(man.get("evidence", []))
    check(o["disposition"]["mediaEvidenceStrength"] in ev,
          f"{case}: the matching media is evidence with strength supplied-media (D8)")
    rows = [e for e in man.get("evidence", []) if e.get("kind") == "media"]
    row = rows[0] if rows else {}
    digest = hashlib.sha256((media_dir / "matched-shot.png").read_bytes()).hexdigest()
    expect(row.get("path"), f"media/{digest[:12]}-matched-shot.png",
           f"{case}: the accepted media is copied to media/<sha256[:12]>-<basename> (D8)")
    for k in o["disposition"].get("mediaRowCarries") or []:
        check(k in row, f"{case}: the media row carries {k} (D8, media item schema 2)")
    check((aib / row.get("path", "missing")).exists(), f"{case}: the media copy is on disk (D8)")
    # new with the move: the overlay bundle verifies together with the app bundle it is bound to
    v = evalcontrol(["verify", aib], cwd=run)
    expect(v.returncode, 0, f"{case}: evalcontrol verify accepts the overlay with its media and the app bundle")


def c1933(tmp):
    """Ice Blade (the module's C1933, with its report-stage half in test_alpha_card_capture.py): the overlay's plan takes
    every pinned input from the app bundle's copies, never the originals, and an app plan pinning an input the overlay
    does not know is refused in one sentence. Wrong answers: the overlay plan names the app plan's scope path; an
    unknown pinned input is carried on unchecked."""
    case = "case-01-geometry-and-quest"
    run = tmp / "c1933"
    ER.full_run(run, case)
    ai = overlay(run)
    plan = load(ai / "plan.json") or {}
    scope = Path(((plan.get("scope") or {}).get("path")) or "")
    reg = Path(((plan.get("registry") or {}).get("path")) or "")
    check(scope.is_file() and scope.resolve().is_relative_to((run / "bundle").resolve()),
          "C1933: the overlay plan's scope is the app bundle's copy")
    check(reg.is_file() and reg.resolve().is_relative_to(ai.resolve()) and reg.name == "ai-checks.json",
          "C1933: the overlay plan's registry is its own list copy")
    # an app plan that pins an input the overlay does not know: the app run and its bundle carry the same plan
    pinned = tmp / "c1933-pinned"
    import shutil
    shutil.copytree(run, pinned, ignore=shutil.ignore_patterns("ai"))
    app_plan = load(pinned / "plan.json")
    app_plan["population"] = {"path": str(tmp / "gone" / "population.json"), "sha256": "0" * 64}
    body = json.dumps(app_plan, indent=1).encode("utf-8")
    for f in (pinned / "plan.json", pinned / "bundle" / "plan.json"):
        f.write_bytes(body)
    (pinned / "plan.sha256").write_text(hashlib.sha256(body).hexdigest(), encoding="utf-8")
    r = evalcontrol(["plan", "--app", pinned, "--app-bundle", pinned / "bundle", "--out", pinned / "ai"], cwd=pinned)
    said = (r.stderr + r.stdout).strip()
    expect(r.returncode, 2, "C1933: an app plan pinning an input the overlay does not know is refused (exit)")
    check("population" in said and said.count("\n") == 0,
          "C1933: the refusal is one sentence naming the input")
    if "population" not in said:
        print("    said: " + said[:300])


def plan_oracles(tmp):
    """The plan oracles the app suite held for the media row (cases 01 and 04, D1 / A-1 and D3 / A-2): planned over the
    app plan of each case, the overlay's runtime.supplied-observations applies (`always`) and is planned. Case 02's
    `skipped-user` for this row does not carry over: the overlay takes no --select, so an AI-side row is never skipped
    by the app's selection (raised for the reviewer, not homed here)."""
    oracle = {"applicability": "yes", "status": "planned"}
    for case, extra in (("case-01-geometry-and-quest", None),
                        ("case-04-blocked-and-budget", ["--max-candidates", "1", "--exclude",
                                                        "geometry.placement-contact=not-relevant-to-this-review"])):
        run = tmp / f"oracle-{case}"
        ER.full_run(run, case, plan_extra=extra)
        plan = load(overlay(run) / "plan.json") or {}
        ER.assert_plan(plan, {"plan": {"checks": {"runtime.supplied-observations": oracle}}}, case)


RECORD_IDS = ("loadability.dangling-references", "records.cell-attributes")
RECORD_EXTRAS = {"case-02-select-three-probes": ["--select", "navownprobe,overlapprobe,contactprobe"],
                 "case-04-blocked-and-budget": ["--max-candidates", "1", "--exclude",
                                                "geometry.placement-contact=not-relevant-to-this-review"]}


def record_oracles(tmp):
    """The oracles the app suite held for its trim's two record rows (fixtures/evalrun/expected, before 9B; rules 1-3 of
    work/rerecord_evalrun_oracles_9b.py took them out), under the same labels, on the overlay over each case's app run:
    plan (cases 01, 02, 04: applicability yes, status mcp-only; the overlay takes no --select, and an mcp-only row is
    planned mcp-only under the app's --select as before), ledger (case 01's baseline: execution mcp-only) and missing
    (every case whose oracle listed them: required and never completable without an import). Each case's app run is
    test_evalrun's full_run with that case's plan arguments (cases 08 and 10 included: their own flows after the plan
    do not touch the overlay's rows)."""
    plan_oracle = {"applicability": "yes", "status": "mcp-only"}
    for case in ("case-01-geometry-and-quest", "case-02-select-three-probes", "case-03-null-and-extraction",
                 "case-04-blocked-and-budget", "case-05-rejections", "case-06-attribution", "case-07-combined-regression",
                 "case-08-interrupt-resume", "case-10-discovery-media"):
        run = tmp / f"records-{case}"
        ER.full_run(run, case, plan_extra=RECORD_EXTRAS.get(case))
        ai = overlay(run)
        if case in ("case-01-geometry-and-quest", "case-02-select-three-probes", "case-04-blocked-and-budget"):
            ER.assert_plan(load(ai / "plan.json") or {}, {"plan": {"checks": {i: plan_oracle for i in RECORD_IDS}}}, case)
        if case == "case-01-geometry-and-quest":
            ER.assert_ledger(load(ai / "ledger.json") or {},
                             {"ledger": {f"{i}__baseline": {"execution": "mcp-only", "detector": None, "rejection": None}
                                         for i in RECORD_IDS}}, case)
        ER.assert_disposition(load(ai / "disposition.json") or {}, {"disposition": {"missingIncludes": list(RECORD_IDS)}}, case)


ADVICE = "patch.author-advice"


def advice_oracles(tmp):
    """SkyWright plans no author-reading row: reading a mod's pages is SkySteward's work, reported beside an evaluation."""
    for case in ("case-01-geometry-and-quest", "case-02-select-three-probes", "case-04-blocked-and-budget"):
        run = tmp / f"advice-{case}"
        ER.full_run(run, case, plan_extra=RECORD_EXTRAS.get(case))
        ai = overlay(run)
        planned = [c.get("checkId") or c.get("id") for c in (load(ai / "plan.json") or {}).get("checks") or []]
        assert planned and ADVICE not in planned, f"{case}: the overlay plan still holds {ADVICE} (or holds no check at all): {planned}"
        entries = (load(ai / "ledger.json") or {}).get("entries") or {}
        assert not any(str(k).startswith(ADVICE) for k in entries), f"{case}: the overlay ledger still accounts {ADVICE}: {sorted(entries)}"


def case_803(tmp):
    """The report's discovery block on a joined bundle. The overlay's finalize writes it (an app disposition holds
    none), and evalreport's Bundle._join must carry it. The wrong answer it rejects: the joined bundle keeps the app's
    side, which has no block, and the report silently states nothing found. A new plan has no author-advice row (reading
    a mod's pages is SkySteward's work), so the block's advice list is empty; an earlier bundle's advice rows are read
    by the same join."""
    import importlib.util
    case = "case-803-report-reads-overlay-advice"
    run = tmp / case
    ER.full_run(run, "case-01-geometry-and-quest")
    ai = overlay(run)
    aib = ai / "bundle"
    r = evalcontrol(["bundle", "--run", ai, "--out", aib], cwd=run)
    expect(r.returncode, 0, f"{case}: premise - the overlay bundles")
    block = (load(ai / "disposition.json") or {}).get("discovery")
    check(isinstance(block, dict) and len(block) > 1, f"{case}: premise - the overlay's disposition carries a discovery block: {sorted(block or {})}")
    expect((block or {}).get("advice"), [], f"{case}: a new plan has no author-advice row, so the block's advice list is empty")
    spec = importlib.util.spec_from_file_location("evalreport_case_803", SW.MODULE / "evalreport.py")
    er = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(er)
    app = run / "bundle"
    er.AI_BUNDLES[str(app.resolve())] = aib.resolve()
    joined = er.Bundle(app)
    check(joined.overlay is not None, f"{case}: premise - the app bundle is read joined with its overlay")
    expect(joined.disposition.get("discovery"), block, f"{case}: the joined bundle's discovery block is the overlay's", "discovery block")
    er.AI_BUNDLES.clear()
    # since 9D-2 an app disposition holds no discovery block at all (the overlay's finalize writes it): no block, no advice
    alone = er.Bundle(app).disposition.get("discovery")
    check(not alone, f"{case}: the app bundle read alone holds no discovery block (the premise of the overlay read): {alone}")


def earlier_patch_row(tmp):
    """A list an earlier SkyWright shipped had rows that ran a patch-finding probe of this module. No row launches a
    program now. Planned from a list that still carries one (fixtures/evalcontrol-run/earlier-patch-row.json), the row
    is recorded by its kind and never launched, and evaluate accounts it unassessed in a sentence that says who searches
    for patches. The wrong answers it rejects: a launch of a program that is not there, or a row settled or dropped,
    which a reader takes as "no patch found"."""
    case = "earlier-patch-row"
    cid = "patch.discovery-installed"
    run = tmp / case
    ER.full_run(run, "case-01-geometry-and-quest")
    earlier = load(ORACLES / f"{case}.json")
    listed = load(EVALCONTROL.parent / "ai-checks.json")
    check(cid not in [c.get("id") for c in listed["checks"]], f"{case}: premise - the shipped list has no {cid} row")
    listed["families"].append(earlier["family"])
    listed["checks"].append({**earlier["check"], "appPrerequisites": []})
    list_file = tmp / f"{case}-list.json"
    list_file.write_text(json.dumps(listed, indent=1), encoding="utf-8")
    ai = run / "ai"
    r = evalcontrol(["plan", "--app", run, "--app-bundle", run / "bundle", "--out", ai, "--list", list_file], cwd=run)
    expect(r.returncode, 0, f"{case}: a list with the earlier row is planned")
    plan = load(ai / "plan.json") or {}
    row = next((c for c in plan.get("checks") or [] if c.get("checkId") == cid), {})
    statuses = sorted({a.get("status") for a in row.get("arms") or []})
    expect(statuses, ["patchfind"], f"{case}: the plan records the row by its kind on every arm, never as a row to launch")
    expect(sorted(((plan.get("toolIdentity") or {}).get("programs") or {})), ["controller"],
           f"{case}: the plan freezes no probe for it")
    expect(evalcontrol(["evaluate", "--run", ai], cwd=run).returncode, 0, f"{case}: the overlay evaluates")
    entries = [e for e in ((load(ai / "ledger.json") or {}).get("entries") or {}).values() if e.get("checkId") == cid]
    check(bool(entries) and len(entries) == len(row.get("arms") or []), f"{case}: every arm of the row is accounted ({len(entries)})")
    expect(sorted({e.get("status") for e in entries}), ["blocked(no-patch-search)"], f"{case}: accounted unassessed, never completed")
    notes = [((load(p) or {}).get("result") or {}).get("note") or "" for p in sorted((ai / "receipts").glob(f"{cid}__*.json"))]
    check(bool(notes) and all("SkySteward" in n and "unassessed" in n for n in notes),
          f"{case}: each receipt says patch discovery is unassessed here and who searches ({notes[:1]})")


def _copy_pair(tmp: Path, bundle: Path, tag: str) -> tuple[Path, Path]:
    """A copy of an overlay bundle and of the app bundle it is bound to, the copy's binding pointed at the app copy."""
    import shutil
    man = load(bundle / "manifest.json") or {}
    app = (bundle / man["overlay"]["appBundleFromBundle"]).resolve()
    ov, app2 = tmp / f"{tag}-overlay", tmp / f"{tag}-app"
    shutil.copytree(bundle, ov)
    shutil.copytree(app, app2)
    for f in ("verify.json", "verify-app.json"):
        (ov / f).unlink(missing_ok=True)
    man["overlay"]["appBundleFromBundle"] = os.path.relpath(app2, ov).replace("\\", "/")
    (ov / "manifest.json").write_text(json.dumps(man, indent=1), encoding="utf-8")
    return ov, app2


def _verify(ov: Path, cwd: Path) -> tuple[int, dict]:
    r = subprocess.run([str(EVALCONTROL), "verify", str(ov)], capture_output=True, text=True, encoding="utf-8",
                       errors="replace", cwd=cwd, timeout=300)
    return r.returncode, load(ov / "verify.json") or {}


def _kinds(v: dict) -> list:
    return sorted({d.get("kind") for d in ((v.get("bundle") or {}).get("defects") or [])})


def _rehash(ov: Path, rel: str) -> None:
    """The manifest's row for rel made to hash the edited file, so only this module's judgement can catch the edit."""
    man = load(ov / "manifest.json")
    data = (ov / rel).read_bytes()
    rows = [e for e in man.get("evidence") or [] if e.get("path") == rel]
    check(len(rows) == 1, f"{rel} is one evidence row of the overlay's manifest")
    for e in rows:
        e["sha256"], e["bytes"] = hashlib.sha256(data).hexdigest(), len(data)
    (ov / "manifest.json").write_text(json.dumps(man, indent=1), encoding="utf-8")


def overlay_verify(tmp):
    """Gate A finding A6 (T4/T6): what `evalcontrol verify` checks of an overlay and the app bundle it is bound to, each
    on a copy of one recorded overlay (one record import credited): an overlay over another app bundle is refused by its
    binding; an edited import receipt, and a receipt that says a patch-finding probe wrote it (the kind an earlier
    SkyWright's rows had) for a row not planned for one, are faults this module finds (runcontrol's hashes made to
    pass); a media item stating no app
    fingerprint is unassessed; aiEvaluation is decided here and evalreport adopts it, never recomputing it."""
    import evalrun_record_cases as RC
    case = "overlay-verify"
    bundle, plan, cid, arm, _ = RC.recorded_bundle(tmp, case)
    code, v = _verify(*_copy_pair(tmp, bundle, f"{case}-as-made")[:1], tmp)
    expect(code, 0, f"{case}: the copied pair verifies as made")
    parts = (v.get("aiEvaluation") or {}).get("parts") or {}
    expect((v.get("aiEvaluation") or {}).get("complete"),
           all(parts.get(k) is True for k in ("appBundle", "appEvaluation", "overlayBundle", "overlayEvaluation")),
           f"{case}: aiEvaluation.complete is the conjunction of its four parts")
    expect((v.get("evaluation") or {}).get("complete"), (v.get("aiEvaluation") or {}).get("complete"),
           f"{case}: the pair's evaluation.complete is aiEvaluation.complete")

    # an overlay bound to another app bundle: the app copy's manifest is not the one the overlay was planned over
    ov, app2 = _copy_pair(tmp, bundle, f"{case}-foreign")
    m = load(app2 / "manifest.json")
    m["note"] = "another app bundle"
    (app2 / "manifest.json").write_text(json.dumps(m, indent=1), encoding="utf-8")
    code, v = _verify(ov, tmp)
    check(code != 0 and "binding-app-manifest" in _kinds(v),
          f"{case}: an overlay over another app bundle is refused by its binding (exit {code}, defects {_kinds(v)})")
    expect((v.get("aiEvaluation") or {}).get("complete"), False, f"{case}: a foreign overlay's aiEvaluation is not complete")

    # an edited import receipt: its import document no longer hashes as the receipt records it (each edit below also
    # leaves the disposition older than its receipt: runcontrol's disposition-stale, beside this module's fault)
    ov, _ = _copy_pair(tmp, bundle, f"{case}-import")
    rel = f"receipts/{cid}__{arm['armId']}.json"
    rc = load(ov / rel)
    rc["imported"]["sourceSha256"] = "0" * 64
    (ov / rel).write_text(json.dumps(rc, indent=1), encoding="utf-8")
    _rehash(ov, rel)
    code, v = _verify(ov, tmp)
    check(code != 0 and _kinds(v) == ["disposition-stale", "import-source-changed"],
          f"{case}: an edited import receipt is the module's fault import-source-changed (exit {code}, defects {_kinds(v)})")

    # a receipt that says a patch-finding probe wrote it, the kind an earlier SkyWright's rows had (no row launches a
    # program now): the overlay plan planned no such row for it
    ov, _ = _copy_pair(tmp, bundle, f"{case}-unplanned")
    rc = load(ov / rel)
    rc["adapter"] = {"kind": "patchfind", "exe": "patchfind"}
    (ov / rel).write_text(json.dumps(rc, indent=1), encoding="utf-8")
    _rehash(ov, rel)
    code, v = _verify(ov, tmp)
    check(code != 0 and "receipt-not-planned" in _kinds(v),
          f"{case}: a probe receipt for a row not planned for it is receipt-not-planned (exit {code}, defects {_kinds(v)})")

    # in an overlay every row is this module's: a receipt of a kind neither SkyWright nor this module writes is a fault
    ov, _ = _copy_pair(tmp, bundle, f"{case}-foreign-row")
    rc = load(ov / rel)
    rc["adapter"]["kind"] = "patchprobe"
    (ov / rel).write_text(json.dumps(rc, indent=1), encoding="utf-8")
    _rehash(ov, rel)
    code, v = _verify(ov, tmp)
    check(code != 0 and "evidence-kind-unknown" in _kinds(v),
          f"{case}: a foreign row in an overlay is a fault (exit {code}, defects {_kinds(v)})")

    # a media item that states no app fingerprint: unassessed, never evidence
    run = tmp / f"{case}-run" / "ai"     # recorded_bundle's overlay run (to_overlay)
    shot = tmp / f"{case}-shot.png"
    shot.write_bytes(b"\x89PNG\r\n\x1a\nno-fingerprint")
    media = tmp / f"{case}-media.json"
    media.write_text(json.dumps([{"path": str(shot), "mediaKind": "native-screenshot", "state": "baseline",
                                  "subject": {"checkId": cid, "armId": arm["armId"], "description": "a shot"},
                                  "provenance": {"tool": "devbench", "capturedUtc": "2026-09-11T00:00:00Z"}}]), encoding="utf-8")
    mb = tmp / f"{case}-media-bundle"
    r = evalcontrol(["bundle", "--run", run, "--out", mb, "--media", media], cwd=tmp)
    expect(r.returncode, 0, f"{case}: the overlay bundles with the media file")
    mman = load(mb / "manifest.json") or {}
    check([u.get("path") for u in mman.get("unassessedMedia") or [] if shot.name in str(u.get("path"))] != []
          and not [e for e in mman.get("evidence") or [] if e.get("kind") == "media"],
          f"{case}: a media item with no app fingerprint is unassessed, not evidence")

    # the overlay launches no program of its own, so its plan freezes the controller's identity and no other
    ov_programs = ((load(run / "plan.json") or {}).get("toolIdentity") or {}).get("programs") or {}
    expect(sorted(ov_programs), ["controller"], f"{case}: the overlay plan freezes the controller alone")

    # aiEvaluation has one owner: evalreport takes the pair's completeness from verify, never recomputing it
    sys.path.insert(0, str(HERE.parent))
    import evalreport
    man = load(bundle / "manifest.json") or {}
    app = (bundle / man["overlay"]["appBundleFromBundle"]).resolve()
    evalreport.AI_BUNDLES[str(app)] = bundle
    try:
        view = evalreport.Bundle(app)
        expect((view.disposition.get("evaluation") or {}).get("complete"), None,
               f"{case}: the joined view states no completeness of its own")
        view.adopt_verdict({"evaluation": {"complete": True, "claim": "findings"},
                            "aiEvaluation": {"complete": True, "parts": {"appEvaluation": False}}})
        expect(view.disposition["evaluation"].get("complete"), True,
               f"{case}: evalreport says the completeness verify stated, whatever the parts")
    finally:
        evalreport.AI_BUNDLES.pop(str(app), None)


def old_combined(tmp):
    """An older SkyWright's combined bundle (no overlay; its AI-side rows were made and accepted by the evalrun of its
    day): evalcontrol verify says its one sentence and states no AI-side evaluation; runcontrol verify-bundle lists the
    retired-kind rows as not checked, with their count, and says nothing judges them now."""
    import shutil
    case = "old-combined"
    b = tmp / case
    shutil.copytree(SW.HARNESS / "tests" / "fixtures" / "old-bundles" / "lab-record-rows", b)
    r = evalcontrol(["verify", b], cwd=tmp)
    expect((r.returncode, r.stderr.strip()), (2, "REFUSED: this bundle was made before the AI-side rows left SkyWright's check "
           "registry: its imported and AI-side rows were checked by the runcontrol that made it (its receipts name that "
           "controller's digest), and runcontrol verify-bundle still hashes them; there is no overlay to verify, so verify it "
           "with runcontrol verify-bundle."), f"{case}: evalcontrol verify says its one sentence")
    check(not (b / "verify.json").exists(), f"{case}: evalcontrol verify writes no verify.json, so no aiEvaluation.complete")
    rv = subprocess.run([str(ER.RUNCONTROL), "verify-bundle", str(b)], capture_output=True, text=True,
                        encoding="utf-8", errors="replace", timeout=300)
    v = load(b / "verify.json") or {}
    rows = (v.get("bundle") or {}).get("notChecked") or []
    said = [ln for ln in rv.stdout.splitlines() if "does not check" in ln]
    check(rv.returncode == 0 and len(rows) == 3 and len(said) == 1 and said[0].startswith("verify: 3 evidence row(s)")
          and "with no overlay are judged by nothing now" in said[0],
          f"{case}: runcontrol lists the 3 retired-kind rows as not checked, nothing judging them (exit {rv.returncode}, {said})")
    check("aiEvaluation" not in v, f"{case}: runcontrol's verify.json states no AI-side evaluation")


CASES = {"overlay-verify": overlay_verify, "old-combined": old_combined, "case-10": case_10, "earlier-patch-row": earlier_patch_row, "C1933": c1933, "plan-oracles": plan_oracles, "record-oracles": record_oracles,
         "case-803": case_803, "advice-oracles": advice_oracles}


# ------------------------------------------------------------------ the record checks (9B)
# The app suite's cases about importing a record check's evidence (17, 42, 43, 44, 65, and case 18's import half) and
# about the rows derived from an import (61, 800) moved here with the record checks (evalrun_record_cases.py), on the
# AI-side overlay; they run under their names over the app suite's engine.
RECORD_CASES = ["case-17", "case-18", "case-42", "case-43", "case-44", "case-61", "case-65", "case-800", "case-802"]


def run_record_cases(argv) -> int:
    import evalrun_record_cases as RC
    # a second ER.main in this process makes its own temporary folder: the conflictdiff the first one built is gone
    # with its folder, so this run's conflictdiff is chosen again
    ER.DIFF_SOURCE = None
    return ER.main({k: getattr(RC, "case_" + k.split("-")[1]) for k in RECORD_CASES}, argv)


if __name__ == "__main__":
    os.environ.setdefault("PYTHONIOENCODING", "utf-8")
    if not EVALCONTROL.is_file():
        print(f"  FAIL  evalcontrol is not built at {EVALCONTROL}: {SW.why_no_build() or 'build the module (scripts/build.ps1)'}")
        raise SystemExit(1)
    argv = sys.argv[1:]
    want = argv[0] if argv else ""
    def wanted(keys):
        return not want or any(k.startswith(want) or want.startswith(k) for k in keys)
    rc = 0 if wanted(RECORD_CASES) and not wanted(CASES) else ER.main(CASES, argv)
    if wanted(RECORD_CASES):
        rc = max(rc, run_record_cases(argv))
    raise SystemExit(rc)
