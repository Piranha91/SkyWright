"""Known answers for how the module's AI-driven evaluation gets the five record checks' rows (Gate D of the record checks):
from the app scan's recordprobe receipts, never from a record capture of its own.

    python integration/housecarl/tests/test_record_checks_from_app.py

The five checks (loadability.dangling-references, loadability.missing-assets, records.contested-fields,
records.cell-attributes, records.registration-and-dialogue) are rows of SkyWright's own registry, run by recordprobe in
the app scan the module starts for a lab entry. The module opts the held ones in (evalpipeline.record_opt_ins, folded into
the measuring entry) and reads each check's rows on each arm from the app bundle (evalpipeline.record_rows), as the probe
wrote them.

    RC1  the measuring entry opts in exactly the record checks SkyWright's registry holds back (optIn), after the
         entry's own opt-ins, and nothing else changes. Wrong answer: no opt-in (the held checks never run), or an
         opt-in of a check that runs by default (runcontrol refuses the plan).
    RC2  an accepted receipt's rows are the emit's rows, every one, as written: a row with a game file on one side and
         a row whose two plugins are in one mod stay rows here. Wrong answer: the module re-judges (drops or adds rows).
    RC3  a refused receipt is not judged, with the receipt's own cause and detail. Wrong answer: its emit's 0 rows read
         as a clean arm.
    RC4  the emit's not-judged counts and set-aside counts reach the reading by reason, summed over its coverage lines,
         and its judged count beside them. Wrong answer: not-judged dropped.
    RC5  a check the app plan skipped (not opted in, or not selected) or that has no receipt is not judged, naming the
         ledger's status. Wrong answer: read as 0 rows.
    RC6  an emit whose row count is not the receipt's is not judged. Wrong answer: either count taken.
    RC7  the module's own list (evalcontrol/ai-checks.json) holds none of the five ids and no mcp-only row, so the
         overlay plans no record capture.
    RC8  a lab entry is measured as runcontrol through the bundle, the record rows read from the app bundle into
         RUN/records/records.json, then the overlay planned, evaluated, finalized, bundled and verified; no record capture
         step, no second runcontrol run. Wrong answer: an evalrecords capture between the overlay's evaluate and finalize.
"""
from __future__ import annotations

import copy
import contextlib
import importlib.util
import io
import json
import hashlib
import gzip
import sys
import tempfile
import traceback
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))  # the module's folder
import skywright_paths as SW  # noqa: E402

_spec = importlib.util.spec_from_file_location("evalpipeline_records_under_test", HERE.parent / "evalpipeline.py")
EP = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(EP)

FIVE = ("loadability.dangling-references", "loadability.missing-assets", "records.contested-fields",
        "records.cell-attributes", "records.registration-and-dialogue")
PASSED, FAILURES = [], []


def check(name, fn):
    try:
        why = fn()
        if why:
            raise AssertionError(why)
        PASSED.append(name)
        print(f"   PASS  {name}")
    except Exception as e:  # noqa: BLE001
        FAILURES.append(name)
        print(f"   FAIL  {name}: {type(e).__name__}: {e}")
        if not isinstance(e, AssertionError):
            traceback.print_exc()


def write(p: Path, doc):
    p.parent.mkdir(parents=True, exist_ok=True)
    p.write_text(json.dumps(doc, indent=1), encoding="utf-8")


def row(kind, a, b, fk, summary):
    return {"Kind": kind, "A": a, "B": b, "Summary": summary,
            "Necessary": [{"FormKey": fk, "Role": "record", "Physical": "Holds"}],
            "Alternative": [{"FormKey": f"{fk}#Placement#{a}", "Role": "field", "Label": "Placement"}]}


class Bundle:
    """An app bundle as runcontrol writes one, with only what the reading opens: plan.json (arms, checks), ledger.json,
    receipts/<check>__<arm>.json, manifest.json's emit rows, and each emit under evidence/outputs/."""

    def __init__(self, arms=("baseline", "candidate-01"), checks=FIVE):
        self._t = tempfile.TemporaryDirectory(prefix="hc-record-rows-")
        self.d = Path(self._t.name) / "bundle" / "evidence"
        self.arms, self.checks = list(arms), list(checks)
        self.ledger, self.evidence, self.n = {}, [], 0
        write(self.d / "plan.json", {"planId": "plan", "arms": [{"armId": a, "candidateSha256": a} for a in self.arms],
                                     "checks": [{"checkId": c, "family": c.split(".")[0]} for c in self.checks]})

    def receipt(self, cid, arm, rows=None, coverage=None, accepted=True, rejections=None, findings=None, status="completed"):
        self.n += 1
        rid = f"r{self.n:04d}"
        path = f"evidence/outputs/{cid}/{arm}.json"
        coverage = coverage if coverage is not None else [{"Population": "p", "Judged": 1}]
        outputs = []
        if rows is not None:
            write(self.d / path, {"Probe": "recordprobe", "Conflicts": rows, "Coverage": coverage,
                                  "Configuration": {"Fingerprint": arm}})
            data = (self.d / path).read_bytes()
            meta = {"sha256": hashlib.sha256(data).hexdigest(), "bytes": len(data)}
            self.evidence.append({"kind": "emit", "path": path, "checkId": cid, "armId": arm, **meta,
                                  "recordedBy": rid, "provenance": {"receiptId": rid}})
            outputs.append({"path": f"outputs/{cid}/{arm}.json", **meta})
        receipt = f"receipts/{cid}__{arm}.json"
        validation = {"accepted": accepted, "rejections": rejections or []}
        write(self.d / receipt,
              {"receiptId": rid, "checkId": cid, "armId": arm, "planId": "plan", "exitCode": 0,
               "adapter": {"exe": "recordprobe"}, "outputs": outputs, "validation": validation,
               "consumed": {"configuration": {"fingerprint": arm}, "candidateSha256": arm},
               "result": {"execution": status, "coverage": coverage, "findings": len(rows or []) if findings is None else findings}})
        data = (self.d / receipt).read_bytes()
        self.evidence.append({"kind": "receipt", "path": receipt, "sha256": hashlib.sha256(data).hexdigest(), "bytes": len(data)})
        self.ledger[f"{cid}__{arm}"] = {"checkId": cid, "armId": arm, "status": status, "receiptId": rid,
                                        "validation": validation,
                                        "receiptPath": f"receipts/{cid}__{arm}.json",
                                        "cause": (rejections or [{}])[0].get("cause") if rejections else None,
                                        "detail": (rejections or [{}])[0].get("detail") if rejections else None}

    def skipped(self, cid, arm, status):
        self.ledger[f"{cid}__{arm}"] = {"checkId": cid, "armId": arm, "status": status, "receiptId": None}

    def done(self) -> Path:
        write(self.d / "ledger.json", {"planId": "plan", "entries": self.ledger})
        write(self.d / "manifest.json", {"planId": "plan", "evidence": self.evidence})
        return self.d

    def close(self):
        self._t.cleanup()


def clean_rest(b: Bundle, skip=()):
    for cid in b.checks:
        for arm in b.arms:
            if (cid, arm) not in skip:
                b.receipt(cid, arm, rows=[], coverage=[{"Population": "p", "Judged": 1}])


def case_rc1():
    reg = json.loads((SW.DATA / "check-registry.json").read_text(encoding="utf-8"))
    held = [c["id"] for c in reg["checks"] if c["id"] in FIVE and c.get("optIn") is True]
    entry = {"schema": 1, "id": "lab-x", "evaluation": {"depth": "deep", "optIn": ["geometry.stranded-object"]}}

    class S:
        def value(self, k):
            return None
    got, said = EP.measuring_entry(copy.deepcopy(entry), S())
    want = copy.deepcopy(entry)
    want["evaluation"]["optIn"] = ["geometry.stranded-object"] + held
    if not held:
        return "SkyWright's registry holds none of the five record checks back, so this case cannot tell an opt-in from none"
    if got != want:
        return f"measuring entry {json.dumps(got)}; want {json.dumps(want)} (held in the registry: {held})"
    return None


def case_rc2():
    b = Bundle()
    try:
        rows = [row("LOST-EDIT", "A.esp", "B.esp", "000801:Skyrim.esm", "A.esp changed ..."),
                row("LOST-EDIT", "Skyrim.esm", "B.esp", "000802:Skyrim.esm", "a game file's row"),
                row("LOST-EDIT", "A.esp", "A2.esp", "000803:Skyrim.esm", "two plugins of one mod")]
        b.receipt("records.contested-fields", "candidate-01", rows=rows, coverage=[{"Population": "p", "Judged": 3}])
        clean_rest(b, skip={("records.contested-fields", "candidate-01")})
        got = EP.record_rows(b.done())["records.contested-fields"]["candidate-01"]
        if got.get("judged") is not True or got.get("rows") != rows:
            return f"the emit's 3 rows as written; got judged {got.get('judged')} and {len(got.get('rows') or [])} row(s): {json.dumps(got.get('rows'))[:300]}"
        return None
    finally:
        b.close()


def case_rc3():
    b = Bundle()
    try:
        rej = [{"cause": "extraction-failed", "detail": "population 'p' judged 0 with 0 unjudgeable: zero findings here is zero assessed subjects"}]
        b.receipt("records.cell-attributes", "baseline", rows=[], accepted=False, rejections=rej, status="rejected(extraction-failed)")
        clean_rest(b, skip={("records.cell-attributes", "baseline")})
        got = EP.record_rows(b.done())["records.cell-attributes"]["baseline"]
        why = str(got.get("why") or "")
        if got.get("judged") is not False or "extraction-failed" not in why or "zero assessed subjects" not in why or "rows" in got:
            return f"a refused receipt is not judged with its cause and detail; got {json.dumps(got)[:300]}"
        return None
    finally:
        b.close()


def case_rc4():
    b = Bundle()
    try:
        cov = [{"Population": "versions", "Judged": 405, "Unjudgeable": {"a read houseCARL marks incomplete": 11},
                "SetAside": {"one of the two is the game's own file": 2319}},
               {"Population": "native", "Judged": 325, "Unjudgeable": {"a read houseCARL marks incomplete": 2, "unreadable scripts": 3},
                "SetAside": {"one of the two is the game's own file": 1}}]
        b.receipt("records.registration-and-dialogue", "candidate-01", rows=[], coverage=cov)
        clean_rest(b, skip={("records.registration-and-dialogue", "candidate-01")})
        got = EP.record_rows(b.done())["records.registration-and-dialogue"]["candidate-01"]
        want_nj = {"a read houseCARL marks incomplete": 13, "unreadable scripts": 3}
        want_sa = {"one of the two is the game's own file": 2320}
        if got.get("judged") is not True or got.get("notJudged") != want_nj or got.get("setAside") != want_sa \
                or got.get("judgedCount") != 730 or got.get("coverage") != cov:
            return (f"not judged {want_nj}, set aside {want_sa}, judged 730 and the coverage as written; got "
                    f"{json.dumps({k: got.get(k) for k in ('judged', 'notJudged', 'setAside', 'judgedCount')})}")
        return None
    finally:
        b.close()


def case_rc5():
    b = Bundle()
    try:
        b.skipped("loadability.missing-assets", "baseline", "not-opted-in")
        clean_rest(b, skip={("loadability.missing-assets", "baseline"), ("loadability.dangling-references", "baseline")})
        got = EP.record_rows(b.done())
        sk, none = got["loadability.missing-assets"]["baseline"], got["loadability.dangling-references"]["baseline"]
        bad = [f"{n}: {json.dumps(x)[:200]}" for n, x in (("skipped", sk), ("no receipt", none))
               if x.get("judged") is not False or "rows" in x]
        if bad or "not-opted-in" not in str(sk.get("why")):
            return "a skipped check and a check with no receipt are not judged, the skip named; got " + "; ".join(bad or [str(sk.get("why"))])
        return None
    finally:
        b.close()


def case_rc6():
    b = Bundle()
    try:
        b.receipt("records.contested-fields", "baseline", rows=[row("LOST-EDIT", "A.esp", "B.esp", "000801:Skyrim.esm", "x")], findings=2)
        clean_rest(b, skip={("records.contested-fields", "baseline")})
        got = EP.record_rows(b.done())["records.contested-fields"]["baseline"]
        if got.get("judged") is not False or "rows" in got:
            return f"an emit of 1 row under a receipt that counted 2 is not judged; got {json.dumps(got)[:300]}"
        return None
    finally:
        b.close()


def case_rc7():
    lst = json.loads((SW.MODULE / "evalcontrol" / "ai-checks.json").read_text(encoding="utf-8"))
    ids = [c["id"] for c in lst["checks"]]
    mcp = [c["id"] for c in lst["checks"] if (c.get("adapter") or {}).get("kind") == "mcp-only"]
    left = [i for i in FIVE if i in ids]
    if tuple(lst["requiredAppChecks"]) != FIVE:
        return "The five checks must remain required on every evaluated arm"
    if left or mcp:
        return f"the module's list still holds {left} and mcp-only rows {mcp}"
    return None


def case_rc8():
    with tempfile.TemporaryDirectory(prefix="hc-record-measure-") as t:
        root = Path(t)
        b = Bundle()
        try:
            clean_rest(b)
            src = b.done()
            run = root / "run"
            import shutil
            shutil.copytree(src, run / "bundle" / "evidence")
            (root / "entry.json").write_text(json.dumps({"schema": 1, "id": "m", "subject": {"plugin": "S.esp", "mod": "MS"},
                                                         "source": {"instance": "S:/src", "profile": "P"},
                                                         "lab": {"instance": "L:/lab", "game": "G:/game"}}), encoding="utf-8")
            (root / "machine.json").write_text("{}", encoding="utf-8")
            ctx = EP.Context(root / "entry.json", root / "machine.json", run)
            order = []

            def child(ctx_, ledger_dir, op, argv, **kw):
                order.append("capture" if op == "records-capture" else op)
                return {"exitCode": 0}
            saved = EP.child, EP.capture_records if hasattr(EP, "capture_records") else None
            EP.child = child
            if hasattr(EP, "capture_records"):
                EP.capture_records = lambda *a: order.append("capture") or ({}, [])
            try:
                with contextlib.redirect_stdout(io.StringIO()):
                    EP.measure(ctx, "bundle")
            finally:
                EP.child = saved[0]
                if saved[1] is not None:
                    EP.capture_records = saved[1]
            rec = run / "records" / "records.json"
            doc = json.loads(rec.read_text(encoding="utf-8")) if rec.is_file() else {}
            want = ["runcontrol-through-bundle", "overlay-plan", "overlay-evaluate", "overlay-finalize", "overlay-bundle", "overlay-verify"]
            if order != want:
                return f"steps {order}; want {want}"
            if sorted((doc.get("checks") or {})) != sorted(FIVE):
                return f"RUN/records/records.json holds the checks {sorted(doc.get('checks') or {})}; want the five"
            return None
        finally:
            b.close()


def case_rc9():
    # Rebind the bytes after each deliberate identity fault. A digest failure must not mask a bad join.
    cid = "records.cell-attributes"
    for damage in ("gzip", "changed", "wrong arm", "stale", "refused", "duplicate", "coverage", "candidate", "path"):
        b = Bundle(arms=["baseline"], checks=[cid])
        try:
            b.receipt(cid, "baseline", rows=[])
            e, r = b.evidence
            path, rp = b.d / e["path"], b.d / r["path"]
            rc = json.loads(rp.read_bytes())
            if damage == "gzip":
                path = Path(str(path) + ".gz")
                path.write_bytes(gzip.compress((b.d / e["path"]).read_bytes()))
                e["path"] += ".gz"
                rc["outputs"][0]["path"] += ".gz"
                for x in [rc["outputs"][0], e]:
                    x.update(bytes=path.stat().st_size, sha256=hashlib.sha256(path.read_bytes()).hexdigest())
            elif damage == "changed":
                path.write_bytes(path.read_bytes() + b" ")
            elif damage == "wrong arm":
                rc["armId"] = "other"
            elif damage == "stale":
                rc["consumed"]["configuration"]["fingerprint"] = "different"
            elif damage == "refused":
                rc["validation"]["accepted"] = False
            elif damage == "duplicate":
                b.evidence.append(dict(e))
            elif damage == "coverage":
                rc["result"]["coverage"] = []
            elif damage == "candidate":
                rc["consumed"]["candidateSha256"] = "other"
            elif damage == "path":
                e["path"] = "../other.json"
            write(rp, rc)
            r.update(bytes=rp.stat().st_size, sha256=hashlib.sha256(rp.read_bytes()).hexdigest())
            got = EP.record_rows(b.done())[cid]["baseline"]
            if got["judged"] != (damage == "gzip"):
                return f"{damage} gave {got}"
        finally:
            b.close()


def case_rc10():
    import evalreport as report
    cid, arm = "records.cell-attributes", "baseline"
    key = f"{cid}__{arm}"
    with tempfile.TemporaryDirectory() as tmp:
        app, ai = Path(tmp) / "app", Path(tmp) / "overlay"
        for folder, rid in ((app, "scan"), (ai, "old")):
            pair = {"checkId": cid, "armId": arm}
            write(folder / "plan.json", {"checks": [pair]})
            write(folder / "ledger.json", {"entries": {key: dict(pair, status="completed", receiptId=rid,
                                                                  validation={"accepted": True})}})
            write(folder / "disposition.json", {"evaluation": {"findings": [dict(pair, findings=1, source=rid)]}})
            write(folder / "manifest.json", {"evidence": [{"kind": "receipt", "path": "receipt.json"},
                                                           {"kind": "emit", "recordedBy": rid, "path": "out.json"}]})
            write(folder / "receipt.json", dict(pair, receiptId=rid))
        report.AI_BUNDLES[str(app.resolve())] = ai
        try:
            for winner in ("scan", "old"):
                if winner == "old":
                    write(app / "ledger.json", {"entries": {key: dict(pair, status="not-opted-in")}})
                    write(app / "disposition.json", {"evaluation": {"missing": [pair]}})
                b = report.Bundle(app)
                ev = b.disposition["evaluation"]
                if ([r["source"] for r in ev["findings"]] != [winner] or ev["missing"] or
                        b.receipt_by_key[(cid, arm, None)]["receiptId"] != winner or len(b.plan["checks"]) != 1 or
                        len(b.evidence) != 4):
                    return f"Failed to select {winner} exactly once and keep both sets of evidence"
            write(app / "ledger.json", {"entries": {key: dict(pair, status="rejected(extraction-failed)",
                                                               cause="extraction-failed", detail="zero assessed subjects")}})
            write(app / "disposition.json", {"evaluation": {}})
            write(ai / "ledger.json", {"entries": {key: dict(pair, status="blocked", cause="import missing")}})
            write(ai / "disposition.json", {"evaluation": {"missing": [dict(pair, status="blocked")]}})
            b = report.Bundle(app)
            if b.ledger["entries"][key].get("cause") != "extraction-failed":
                return "An incomplete overlay replaced the app's refusal"
            missing, = b.disposition["evaluation"]["missing"]
            if "zero assessed subjects" not in missing["cause"] or "import missing" not in missing["cause"]:
                return "Both incomplete sources must remain visible in one reason"
        finally:
            report.AI_BUNDLES.pop(str(app.resolve()))


def case_rc11():
    import evalreport
    from types import SimpleNamespace
    field = "0138CB:Skyrim.esm#WaterHeight#Lux.esp"
    water = {"Field": "WaterHeight", "Alternative": [{"FormKey": field}]}
    with tempfile.TemporaryDirectory() as tmp:
        for app, previous in (([water], []), ([], [water])):
            for coverage in ([], [{"Judged": 1}], [{"Judged": 0, "Unjudgeable": {"refused": 1}}],
                             [{"Judged": 1, "Unjudgeable": {"incomplete": 1}}]):
                emit = {"Conflicts": app, "PreviousProviderWater": {"FieldKeys": [field], "Rows": previous,
                                                                    "Coverage": coverage}}
                b = SimpleNamespace(dir=Path(tmp), _emits={})
                write(b.dir / "emit.json", emit)
                if evalreport.Bundle.emit(b, "emit.json") != emit:
                    return "The evaluation must read the app result even in a bundle with an old comparison"


def case_rc13():
    import recordrows as rr
    base, patch, lux, cotn = "Skyrim.esm", "USSEP.esp", "Lux.esp", "COTN - Morthal.esp"
    masters = {base.lower(): [], patch.lower(): [base], lux.lower(): [base], cotn.lower(): [patch]}
    providers = [base, patch, lux, cotn]
    vals = [0, -2147483648, -2147483648, 0]
    result = rr.attribute(providers, vals, 2, masters)
    if not result["own"] or result["owner"] != 2 or result["sameAs"] != [1]:
        return "C1797 Lux owns its change independently of USSEP"
    carried = rr.attribute(providers, vals, 3, masters)
    if carried["own"] or carried["owner"] != 0 or carried["inherits"] != 0:
        return "COTN carries Skyrim's value through a transitive master even though USSEP differs"
    if rr.own_change(providers, vals[:3] + [17], 3, [base, patch]) != (True, 1):
        return "A value unlike every master is owned"
    if rr.own_change(providers, vals, 2, []) != (True, None):
        return "A non-master cannot supply the original"


def case_rc15():
    import evalreport
    def row(i, winner="262144"):
        return {"field": "MajorFlags", "formKey": str(i), "values": {"lost": "0", "winner": winner}}
    f = {"id": "F-514", "rowsTotal": 32, "counts": {"groupKind": "LOST-EDIT", "findingsInPart": 38},
         "allRows": [row(i) for i in range(30)] + [row(30, "1024"), row(31, "263168")], "plain": "original"}
    f.update(kind="finding", armId="baseline", checkId="records.cell-attributes")
    candidate = dict(f, id="F-518", armId="candidate-03")
    decisions = [dict(findingId=f["id"], kind="LOST-EDIT", checkId=f["checkId"], A="A", B="B",
                      formKey=str(i), field="MajorFlags", admission="alreadyPresent") for i in range(32)]
    admitted = [dict(e, admission="admitted") if i >= 30 else e for i, e in enumerate(decisions)]
    recorded = "32 recorded rows \u00b7 30 compression differences"
    for reader, note in (
            ({}, recorded),
            ({"prediction": {"record": []}}, recorded),
            ({"prediction": {"record": decisions}}, "0 clashes \u00b7 2 other differences \u00b7 30 compression differences"),
            ({"prediction": {"record": admitted}}, "2 clashes \u00b7 30 compression differences")):
        plan = {"reader": reader, "settings": {"mode": "exhaustive"}, "scope": {"arms": []},
                "findings": [f, candidate]}
        original = copy.deepcopy(plan)
        baseline, other = evalreport.effective_view(plan, 3, 2, {})["findings"]
        if plan != original or baseline["counts"] != f["counts"]:
            return "The summary changed the recorded evidence"
        if baseline["plain"] != note or baseline["readerPlain"] != note:
            return f"Expected {note}, got {baseline['plain']}"
        if other["plain"] != recorded or other["readerPlain"] != recorded:
            return "An identical pair on another setup cannot borrow the baseline's admission decisions"
    for g in [dict(f, rowsTotal=33), dict(f, rowsTotal=3, allRows=[row(0, x) for x in (None, "0", "unknown")])]:
        if evalreport.explain_recorded_flags(g, None) != g:
            return "Incomplete groups, unreadable flags and identical flags cannot prove a compression difference"


def case_rc14():
    import evalreport
    with tempfile.TemporaryDirectory() as tmp:
        app, ai = Path(tmp) / "app", Path(tmp) / "ai"
        for path in (app, ai):
            write(path / "manifest.json", {"evidence": []})
        evalreport.AI_BUNDLES[str(app.resolve())] = ai
        try:
            view = evalreport.Bundle(app)
            gaps = [dict(checkId=cid, armId=arm, part=None, source="required-app-check",
                         cause=cause, status=status, required=True)
                    for cid, arm, status, cause in [
                        (FIVE[2], "candidate-02", "rejected(extraction-failed)", "extraction-failed. zero assessed subjects"),
                        (FIVE[3], "candidate-02", "skipped-user", "skipped-user"),
                        (FIVE[2], "candidate-01", "absent", "no accepted receipt")]]
            verdict = {"evaluation": {"complete": False, "claim": "incomplete", "missing": gaps}}
            view.adopt_verdict(verdict)
            view.adopt_verdict(verdict)
            ev = view.disposition["evaluation"]
            if ev["complete"] or ev["missing"] != gaps or ev["completedNullChecks"]:
                return "Each refused or missing arm must reach the report exactly once with its reason"
            if [evalreport.record_gap_detail(g) for g in ev["missing"]] != [
                    "the check assessed no records", "skipped-user", "no accepted receipt"]:
                return "The reader must see the reason on the affected setup"
        finally:
            evalreport.AI_BUNDLES.pop(str(app.resolve()))


def case_rc12():
    from types import SimpleNamespace
    with tempfile.TemporaryDirectory() as t:
        ctx = SimpleNamespace(out=Path(t))
        write(ctx.out / "ai/plan.json", {"checks": [{"checkId": FIVE[0]}]})
        old = ctx.out / "records/records.json"
        write(old, {"imports": ["preserve"]})
        before = old.read_bytes()
        try:
            EP.measure(ctx, "bundle")
        except EP.Refusal as ex:
            if "legacy" in str(ex) and before == old.read_bytes():
                return None
        return "a new measurement must leave legacy imports and their index intact"


def case_rc16():
    import recordreporting as policy
    for typ, field, expected in [("PlacedObject", "Scale", True), ("REFR", "Rotation.Z", True),
                                 ("ACHR", "DATA.Position", True), ("Static", "Scale", False),
                                 (None, "Placement.Rotation", True), (None, "XSCL", True),
                                 ("PlacedObject", "Primitive", False), ("Light", "Position", False)]:
        row = dict(Kind="LOST-EDIT", Type=typ, Summary="Scale", Alternative=[dict(Role="field", FormKey="x#" + field + "#a")])
        assert policy.is_context(row, {}) is expected
        assert not policy.is_context(dict(row, Kind="MISSING-ASSET"), {})
        assert not policy.is_context(row, {"Paths": [field, "Base"]})


def case_rc17():
    import physicalreport as report
    config = dict(State="baseline", Plugins=[dict(Name=x, Sha256=x * 10) for x in ("a", "b")])
    order = report.setup(dict(Configuration=config))
    counts = dict(A="a", B="b")
    rows = [dict(formKey="k", field=f, values=dict(lost="1", winner="2")) for f in ("Placement", "Scale")]
    history = dict(armId="base", counts=counts, contextRows=rows)
    for arm, part, key, winner, cfg, match in [
            ("base", "arm", "K", "B", order, True), ("base", "arm", "other", "B", order, False),
            ("other", "arm", "K", "B", order, False), ("base", "reverse", "K", "B", order, False),
            ("base", "arm", "K", "C", order, False), ("base", "arm", "K", "B", None, False),
            ("base", "arm", "K", "B", ("baseline", tuple(reversed(order[1]))), False)]:
        group = dict(armId=arm, part=part, counts=dict(A="p", B=winner), rows=[dict(formKey=key, other=["partner"])])
        report.attach([(group, cfg)], [(history, order)])
        assert len(group["rows"]) == 1
        assert len(group["rows"][0].get("placementHistory", [])) == (2 if match else 0)


def case_rc18():
    from types import SimpleNamespace
    import evalreport
    import physicalreport as report
    cid = "geometry.object-overlap"
    arms, receipts = [], {}
    for arm, code, accepted, coverage in [
            ("unknown", "completed", True, []), ("skipped", "skipped-user", False, []),
            ("refused", "completed", False, []), ("out of scope", "not-applicable", False, []),
            ("incomplete", "completed", True, [dict(Judged=3, Unjudgeable=dict(NoGeometry=2))]),
            ("measured", "completed", True, [dict(Population="candidate refs", Judged=3)])]:
        arms.append(dict(armId=arm))
        receipts[cid, arm, None] = dict(result=dict(execution=code, coverage=coverage),
                                         validation=dict(accepted=accepted))
    bundle = SimpleNamespace(plan=dict(checks=[dict(checkId=cid, required=True, arms=arms)]),
                             receipt_by_key=receipts, output_emit_path=lambda *args: None)
    lines = report.coverage(bundle)
    assert len(lines) == 6 and all(x["armId"] == x["status"] for x in lines)
    assert {x["status"] for x in lines if x["required"]} == {"unknown", "measured", "refused", "incomplete"}
    summary = report.summary(lines, evalreport.load_priorities()["reader"]["prediction"])
    assert any("no geometry to measure" in s for s in summary)
    assert all("NoGeometry" not in s for s in summary)
    reach = "geometry.stranded-object"
    bundle.plan["checks"][0]["checkId"] = reach
    bundle.receipt_by_key = {(reach, arm, part): rc for (_, arm, part), rc in receipts.items()}
    reach_lines = report.coverage(bundle)
    assert {x["check"] for x in reach_lines} == {"Distance from NPC walking ground"}
    assert all(x["armId"] == x["status"] for x in reach_lines)
    assert any("Distance from NPC walking ground" in s for s in
               report.summary(reach_lines, evalreport.load_priorities()["reader"]["prediction"]))
    assert next(x for x in lines if x["status"] == "incomplete")["unjudgeable"] == {"NoGeometry": 2}


def main() -> int:
    check("RC1 the measuring entry opts in the record checks SkyWright's registry holds back", case_rc1)
    check("RC2 an accepted receipt's rows are the emit's rows, as written", case_rc2)
    check("RC3 a refused receipt is not judged, with its cause", case_rc3)
    check("RC4 the emit's not-judged and set-aside counts reach the reading", case_rc4)
    check("RC5 a skipped check or a missing receipt is not judged", case_rc5)
    check("RC6 an emit whose row count is not the receipt's is not judged", case_rc6)
    check("RC7 the module's list holds none of the five record checks and no mcp-only row", case_rc7)
    check("RC8 a lab entry is measured with the record rows read from the app bundle and no record capture", case_rc8)
    check("RC9 credit gzip and reject damaged, stale, refused or ambiguous evidence", case_rc9)
    check("RC10 one source per arm with both evidence files retained", case_rc10)
    check("RC11 archived comparisons cannot add or drop app rows", case_rc11)
    check("RC12 protect the old imports before remeasurement", case_rc12)
    check("RC13 any supplying master match carries, including C1797", case_rc13)
    check("RC14 verified per-arm gaps keep their reasons in the report", case_rc14)
    check("RC15 distinguish unassessed findings from zero admitted clashes", case_rc15)
    check("RC16 structured placement history including older field identities", case_rc16)
    check("RC17 same verified setup, reference and plugin without merging partners", case_rc17)
    check("RC18 a completed empty receipt cannot establish physical coverage", case_rc18)
    print(f"\nrecord checks from the app: {len(PASSED)} passed, {len(FAILURES)} failed")
    return 1 if FAILURES else 0


if __name__ == "__main__":
    sys.exit(main())
