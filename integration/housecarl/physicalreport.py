"""Evidence projection after bundle verification. Never infer a tested pair from an aggregate."""
from collections import Counter, defaultdict

import recordreporting

CHECKS = {"geometry.object-overlap": "Object overlap", "geometry.placement-contact": "Support",
          "geometry.fixture-empty-space": "Empty space", "geometry.stranded-object": "Distance from NPC walking ground",
          "geometry.load-door": "Doors", "environment.lighting": "Lighting", "environment.occlusion": "Occlusion"}


def context(row):
    return recordreporting.context_only("LOST-EDIT", row.get("recordType"), row.get("field"), row.get("paths"))


def setup(emit):
    cfg = emit.get("Configuration") or {}
    plugins = tuple((str(p.get("Name") or "").lower(), p.get("Sha256")) for p in cfg.get("Plugins") or [])
    if not plugins or not all(name and digest for name, digest in plugins) or not cfg.get("State"):
        return None
    return cfg["State"], plugins


def attach(groups, sources):
    """Only a verified, same-arm reference with the same ordered plugin hashes and winning party."""
    index = defaultdict(list)
    for group, order in sources:
        if not order or group.get("part") not in (None, "arm"):
            continue
        c = group["counts"]
        plugins = dict(order[1])
        if not all(str(c.get(side)).lower() in plugins for side in ("A", "B")):
            continue
        for row in group["contextRows"]:
            if row.get("formKey") and row.get("field") and row.get("values"):
                key = group["armId"], order, row["formKey"].lower(), c["B"].lower()
                index[key].append(dict(row, earlier=c["A"], winner=c["B"]))
    for group, order in groups:
        if not order or group.get("part") not in (None, "arm"):
            continue
        for row in group["rows"]:
            history = [edit for fk in {row.get("formKey"), *(row.get("other") or [])} if fk
                       for plugin in {group["counts"]["A"], group["counts"]["B"]} if plugin
                       for edit in index.get((group["armId"], order, fk.lower(), plugin.lower()), [])]
            if history:
                row["placementHistory"] = sorted(history, key=lambda x: (x["formKey"], x["field"], x["earlier"]))


def reading(predicate):
    """Translate historical absence messages on input. Modern probes emit Unmeasured directly.
    The three literals are saved wire values. Reports can run without the desktop, and the desktop
    reads saved files without this compiler. Keep DifferentialRows.Reading in sync. Preserve other
    measured Gone results, including separation with uncertain cause.
    """
    state = predicate.get("Physical")
    detail = str(predicate.get("Detail") or "")
    if state == "Gone" and detail in (
            "no stranded row under this order", "no row for this door under this order",
            "the class no longer holds under this order"):
        return "Unmeasured", "legacy-absence"
    return state, detail


def measurements(emit):
    # Restrict these to the primary measurement, not a different setup's reverse comparison.
    for p in emit.get("Predicates") or []:
        state, detail = reading(p)
        yield dict(FormKey=p.get("FormKey"), Other=p.get("Other"), Physical=state, Detail=detail)
    for c in emit.get("Conflicts") or []:
        for n in c.get("Necessary") or []:
            if n.get("Physical"):
                yield dict(FormKey=n.get("FormKey"), Other=[a.get("FormKey") for a in c.get("Alternative") or []],
                           Physical=n["Physical"], Detail=n.get("PhysicalDetail"))


def coverage(bundle):
    result = []
    for check in bundle.plan.get("checks") or []:
        cid = check["checkId"]
        if cid not in CHECKS:
            continue
        for arm in check.get("arms") or []:
            if not isinstance(arm, dict):
                continue
            aid = arm["armId"]
            rc = (bundle.receipt_by_key.get((cid, aid, "arm")) or bundle.receipt_by_key.get((cid, aid, None)) or {})
            res = rc.get("result") or {}
            validity = rc.get("validation") or {}
            code = res.get("execution") or arm.get("status") or check.get("status")
            lines = res.get("coverage") or []
            missing, excluded = Counter(), Counter()
            judged = {}
            for line in lines:
                if not isinstance(line, dict):
                    continue
                for target, key in [(missing, "Unjudgeable"), (excluded, "SetAside")]:
                    target.update({k: n for k, n in (line.get(key) or {}).items() if isinstance(n, int) and n > 0})
                if isinstance(line.get("Judged"), int):
                    judged[line.get("Population") or "unknown"] = line["Judged"]
            why = [str(r.get("detail") or r.get("cause")) for r in validity.get("rejections") or [] if isinstance(r, dict)]
            subjects = []
            if code == "completed" and validity.get("accepted") and not why:
                path = bundle.output_emit_path(cid, aid, rc.get("part"))
                if path:
                    emit = bundle.emit(path)
                    if isinstance(emit, dict):
                        subjects = list(measurements(emit))
            if code in ("skipped-user", "not-opted-in", "held-back"):
                status = "skipped"
            elif code == "not-applicable":
                status = "out of scope"
            elif why or str(code).startswith(("rejected", "blocked")) or (code == "completed" and validity.get("accepted") is False):
                status = "refused"
            elif code != "completed" or not validity.get("accepted"):
                status = "incomplete" if code in ("failed", "aborted", "interrupted") else "unknown"
            elif missing or any(p["Physical"] == "Unmeasured" for p in subjects):
                status = "incomplete"
            elif any(n > 0 for k, n in judged.items() if k not in ("plugins", "population scope")):
                status = "measured"
            else:
                status = "out of scope" if excluded else "unknown"
            description = " / ".join(why) or res.get("note") or str(code or "no receipt")
            if code == "completed" and status != "refused":
                description = {"incomplete": "Some subjects could not be judged", "unknown": "No judged population recorded",
                               "measured": "Counts apply only to the listed populations",
                               "out of scope": "No eligible subject recorded"}[status]
            result.append(dict(checkId=cid, armId=aid, check=CHECKS[cid], status=status, judged=judged,
                               required=bool(check.get("required")) and status not in ("skipped", "out of scope"),
                               reason=description, subjects=subjects,
                               unjudgeable=dict(missing), excluded=dict(excluded), receipt=rc.get("receiptId")))
    return result


def reason_words(words, code, check_id=None):
    """Use reader wording for probe reasons. Preserve the original keys in the evidence index."""
    code = str(code or "").strip()
    if check_id == "state.conditional-geometry":
        # Counts inside the saved reason are shapes in one model. The report counts changes.
        pose = "unsupported live pose" in code
        partial = any(why in code for why in ("unreadable vertices", "incomplete triangles", "decode no vertices"))
        if pose or partial:
            key = "state-position-partial" if pose and partial else "state-position" if pose else "state-partial"
            return (words.get("unjudgeableWords") or {}).get(key) or code
    if code in ("", "unjudgeable") and (words.get("unjudgeableByCheck") or {}).get(check_id):
        return words["unjudgeableByCheck"][check_id]
    return (words.get("unjudgeableWords") or {}).get(code) or (
        code if " " in code else words["unjudgeableUnnamed"])


def summary(lines, words):
    groups = defaultdict(list)
    for line in lines:
        status = line["status"]
        if status == "measured":
            continue
        why = line["reason"]
        if status == "skipped":
            why = "outside the selected checks" if "--select" in why else "not requested"
        groups[status, why].append(line)
    result = []
    for (status, why), items in groups.items():
        counts = Counter(x["check"] for x in items)
        labels = ", ".join(f"{key} × {n}" for key, n in sorted(counts.items()))
        causes = sorted({reason_words(words, key, x["checkId"]) for x in items for key in x["unjudgeable"]})
        result.append(f"{len(items)} {status} ({labels}) — {why}" + (f" ({', '.join(causes)})" if causes else ""))
    return result


def archived(plan):
    if "recordContext" in plan:
        return False
    return any((f.get("counts") or {}).get("groupKind") == "LOST-EDIT" and
               (not f.get("allRows") or any(context(r) for r in f["allRows"]))
               for f in plan["findings"])
