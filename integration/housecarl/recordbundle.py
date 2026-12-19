"""App record receipts and the evaluation view of their rows."""
from __future__ import annotations

import hashlib
import json
from pathlib import Path

import skywright_paths  # puts the harness and scripts on sys.path
import scanjson
from evalbase import Refusal

#: the record checks the AI-driven evaluation reads from the app scan: rows of SkyWright's registry, run by recordprobe
RECORD_CHECKS = tuple(json.loads((skywright_paths.MODULE / "evalcontrol" / "ai-checks.json").read_bytes())["requiredAppChecks"])


def _not_judged(why: str) -> dict:
    return {"judged": False, "why": why}


def _rejection_words(rejections) -> str:
    parts = []
    for r in rejections or []:
        if isinstance(r, dict):
            parts.append(": ".join(str(r[k]) for k in ("cause", "detail") if r.get(k)))
        else:
            parts.append(str(r))
    return "; ".join(p for p in parts if p) or "no cause recorded"


def _evidence(bundle: Path, entry: dict):
    path = (bundle / entry["path"]).resolve()
    if not path.is_relative_to(bundle.resolve()) or not scanjson.is_json(path):
        raise ValueError("invalid evidence path")
    data = path.read_bytes()
    if entry.get("bytes") != len(data) or entry.get("sha256") != hashlib.sha256(data).hexdigest():
        raise ValueError(f"{path.name} no longer matches the manifest")
    return scanjson.load(path, data)


def record_rows(bundle: Path) -> dict:
    """Read a verified app bundle. Keep unassessed arms distinct from completed checks with zero rows."""
    bundle = Path(bundle)
    try:
        plan, ledger, manifest = (scanjson.load(bundle / name) for name in ("plan.json", "ledger.json", "manifest.json"))
        if not plan.get("planId") or not plan["planId"] == ledger["planId"] == manifest["planId"]:
            raise ValueError("the bundle and ledger do not name this plan")
        arms = {a["armId"]: a for a in plan["arms"]}
        if not arms or len(arms) != len(plan["arms"]):
            raise ValueError("missing or repeated arm")
        planned = {c["checkId"] for c in plan["checks"]}
        files = {}
        emits = {}
        for e in manifest["evidence"]:
            if e.get("kind") == "receipt":
                files.setdefault(e["path"], []).append(e)
            elif e.get("kind") == "emit" and e.get("checkId") in RECORD_CHECKS:
                emits.setdefault(e.get("recordedBy"), []).append(e)
        entries = ledger["entries"]
    except (OSError, ValueError, TypeError, KeyError, AttributeError) as ex:
        raise Refusal(f"Cannot read record evidence at {bundle}. Verify the app bundle. {ex}") from ex
    out = {}
    for cid in RECORD_CHECKS:
        out[cid] = {}
        for arm, a in arms.items():
            try:
                reading = _record_arm(bundle, cid, arm, entries.get(f"{cid}__{arm}"), files, emits,
                                      cid in planned, plan["planId"], a.get("candidateSha256"))
            except (OSError, ValueError, TypeError, KeyError, AttributeError) as ex:
                reading = _not_judged(f"Cannot credit {cid} on {arm}. Verify the app bundle. {ex}")
            out[cid][arm] = reading
    return out


def _record_arm(bundle, cid, arm, led, files, emits, planned, plan_id, candidate):
    if not planned:
        return _not_judged(f"The app plan does not include {cid}.")
    status = (led or {}).get("status")
    if status != "completed":
        said = " ".join(str(led[k]) for k in ("cause", "detail", "nextAction") if (led or {}).get(k))
        return _not_judged(f"{cid} on {arm} has ledger status {status or 'absent'}. {said}".strip())
    receipt, = files[led["receiptPath"]]
    rc = _evidence(bundle, receipt)
    rid = led["receiptId"]
    if not rid or rc["receiptId"] != rid or rc["planId"] != plan_id or any(
            (x["checkId"], x["armId"], x.get("part")) != (cid, arm, None) for x in (rc, led)):
        raise ValueError("receipt does not belong to this check and arm")
    if rc["validation"].get("accepted") is not True or led["validation"].get("accepted") is not True:
        return _not_judged(f"{cid} on {arm} was refused. {_rejection_words(rc['validation'].get('rejections'))}")
    result = rc["result"]
    if result["execution"] != "completed" or rc["adapter"]["exe"] != "recordprobe" or rc["exitCode"] != 0:
        raise ValueError("no completed recordprobe run")
    e, = emits[rid]
    if (e["checkId"], e["armId"], e["provenance"]["receiptId"]) != (cid, arm, rid):
        raise ValueError("emit and receipt disagree")
    output, = (x for x in rc["outputs"] if "evidence/" + x["path"] == e["path"])
    if any(output[k] != e[k] for k in ("bytes", "sha256")):
        raise ValueError("receipt and manifest name different output bytes")
    emit = _evidence(bundle, e)
    fingerprint = rc["consumed"]["configuration"]["fingerprint"]
    if not fingerprint or emit["Probe"] != "recordprobe" or emit["Configuration"]["Fingerprint"] != fingerprint or (
            candidate and rc["consumed"]["candidateSha256"] != candidate):
        raise ValueError("different configuration or candidate")
    rows, counted = emit["Conflicts"], result["findings"]
    if not isinstance(rows, list) or type(counted) is not int or counted != len(rows):
        raise ValueError("receipt and emit disagree on the row count")
    coverage = emit["Coverage"]
    if not isinstance(coverage, list) or not coverage or coverage != result["coverage"]:
        raise ValueError("missing or inconsistent coverage")
    not_judged, set_aside, judged = {}, {}, 0
    for line in coverage:
        judged += line["Judged"]
        for key, counts in (("Unjudgeable", not_judged), ("SetAside", set_aside)):
            for k, n in (line.get(key) or {}).items():
                counts[k] = counts.get(k, 0) + n
    reading = {"judged": True, "rows": rows, "coverage": coverage, "judgedCount": judged, "notJudged": not_judged,
               "setAside": set_aside, "emit": e["path"], "receipt": rid, "configuration": fingerprint}
    return reading
