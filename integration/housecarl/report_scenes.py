"""Evidence-bound capture requests; domain selection rules live in the reporting skill.

This is planning, not capture or a new detector. Requests carry the original source identity,
both participants and a declared ranking basis. Missing measurements never become zeroes.
"""
from __future__ import annotations

from copy import deepcopy
import hashlib
import json
import math
import re
from pathlib import Path

import skywright_paths  # noqa: F401  expose the shared scan reader when imported directly
import scanjson

POLICY = Path(__file__).resolve().parent / "reporting-data" / "scene-policy.json"   # reporting_data.SCENE_POLICY, read beside this file


COLOURS = ("cyan", "magenta")
#: the checks whose clashes reel_requests turns into requests besides the skill's rules: a placement split, a world state
SPLIT_CHECK, STATE_CHECK = "records.contested-fields", "state.conditional-geometry"


def capturable_checks(policy: dict) -> list:
    """Every check whose clashes a capture request can be built for: the skill's rules, the placement split and the
    world-state pair. scene-policy vignettes.captureChecks must equal it (known answer C2120)."""
    return sorted({r["checkId"] for r in policy.get("rules") or []} | {SPLIT_CHECK, STATE_CHECK})


def _read_emit(bundle: Path, source: dict, *, optional=False) -> dict | None:
    path = (bundle / source["path"]).resolve()
    if not path.is_relative_to(bundle.resolve()):
        raise ValueError("capture-source-refused: evidence path escapes its bundle")
    if optional and not path.is_file():
        return None
    raw = path.read_bytes()
    if not source.get("sha256") or hashlib.sha256(raw).hexdigest() != source["sha256"]:
        raise ValueError("capture-source-refused: evidence changed since presentation planning")
    try:
        doc = scanjson.load(path, raw)
    except (OSError, ValueError) as exc:
        raise ValueError(f"capture-source-refused: cannot read {source['path']} ({exc})") from exc
    if not isinstance(doc, dict):
        raise ValueError(f"capture-source-refused: expected an object in {source['path']}")
    return doc


def _source(presentation: dict, bundle: Path, finding_id: str | None, want) -> tuple[dict, dict] | None:
    """The finding's own evidence file that `want(path, doc)` accepts, re-hashed against the presentation's record."""
    finding = next((f for f in presentation.get("findings") or [] if f.get("id") == finding_id), None)
    evidence = {e["id"]: e for e in presentation.get("evidence") or []}
    for eid in (finding or {}).get("evidenceIds") or []:
        e = evidence.get(eid) or {}
        if e.get("kind") != "emit" or not scanjson.is_json(e.get("path", "")):
            continue
        doc = _read_emit(bundle, e, optional=True)
        if doc is not None and want(e["path"], doc):
            return {"evidenceId": eid, "path": e["path"], "sha256": e["sha256"]}, doc
    return None


def reel_requests(presentation: dict, bundle: Path, policy: dict) -> tuple[list[dict], list[dict]]:
    """The reel's placement splits and world-state vignettes as capture requests: what to show from the chapter, what
    binds it from its finding's own evidence (a placement: the record import's result.json and its configuration; a
    world state: the stateprobe emit's conflict whose Kind the chapter names)."""
    out, limits = [], []
    reel = presentation.get("reel") or {}
    for ch in reel.get("chapters") or []:
        c = ch.get("clash") or {}
        if ch.get("kind") == "split":
            got = _source(presentation, bundle, c.get("findingId"),
                          lambda path, doc: path.removesuffix(".gz").endswith("result.json") and bool((doc.get("configuration") or {}).get("fingerprint")))
            if got is None:
                limits.append({"findingId": c.get("findingId"), "reason": "The placement's record import names no configuration."})
                continue
            source, doc = got
            fk = c.get("formKey")
            marks = [m for m in c.get("alsoMarked") or [] if isinstance(m, dict) and m.get("formKey")]
            # a removal the split frames is marked too (Missives r3 reel review, finding 4): a new mark is a new request
            identity = json.dumps(["placement-split", c.get("armId"), fk, source["sha256"]]
                                  + ([sorted(m["formKey"] for m in marks)] if marks else []), separators=(",", ":"))
            out.append({"id": "capture-" + hashlib.sha256(identity.encode()).hexdigest()[:12],
                        "requestType": "placement-split", "checkId": c.get("checkId") or SPLIT_CHECK,
                        "armId": c.get("armId"), "findingIds": [c.get("findingId")], "newProblem": False,
                        "location": None, "recordKeys": [fk], "plugins": list(c.get("pair") or []),
                        "state": doc.get("state") or "baseline",
                        "configurationFingerprint": doc["configuration"]["fingerprint"], "source": source,
                        "highlights": [{"formKey": fk, "color": COLOURS[0]}], "actor": bool(c.get("actor")),
                        "marks": marks,
                        "placements": c.get("placements"), "cells": c.get("cells"), "labels": c.get("labels"),
                        "camera": deepcopy(policy.get("camera") or {}),
                        "sequence": {"states": ["left", "right"],
                                     "setups": {"left": c.get("withoutArmId"), "right": c.get("armId")}},
                        "vignette": {"chapterId": ch.get("id"), "withoutArmId": c.get("withoutArmId"), "states": ["left", "right"]},
                        "selection": {"eligible": 1, "selected": 1, "omitted": 0, "unranked": 1,
                                      "rule": "the reel plan's split selection"},
                        "status": "needs-capture-and-visual-review"})
        elif ch.get("kind") == "vignette" and c.get("type") == "state" and c.get("state"):
            def match(path, doc):
                return doc.get("Probe") in (None, "stateprobe") and any(
                    x.get("Kind") == c.get("kind") or str(x.get("Kind", "")).startswith(f"STATE-") and f"@{c['state']}@" in str(x.get("Kind"))
                    for x in doc.get("Conflicts") or [])
            got = _source(presentation, bundle, c.get("findingId"), match)
            if got is None:
                limits.append({"findingId": c.get("findingId"), "reason": "The world-state clash's stateprobe emit was not found."})
                continue
            source, doc = got
            conflict = next(x for x in doc.get("Conflicts") or []
                            if (x.get("Kind") == c.get("kind") or f"@{c['state']}@" in str(x.get("Kind")))
                            and any(_fold(n.get("FormKey")) == _fold(c.get("formKey")) for n in x.get("Necessary") or []))
            pair = [c.get("formKey"), *(c.get("other") or [])][:2]
            marks = [fk for fk in pair if fk in (c.get("highlight") or pair)]
            identity = json.dumps(["state-pair", c.get("armId"), pair, c.get("state"), source["sha256"]], separators=(",", ":"))
            label = ((conflict.get("Necessary") or [{}])[0]).get("Label")
            rule = next((r for r in policy.get("rules") or [] if r.get("checkId") == "geometry.object-overlap"), {})
            out.append({"id": "capture-" + hashlib.sha256(identity.encode()).hexdigest()[:12],
                        "requestType": "state-pair", "checkId": STATE_CHECK, "armId": c.get("armId"),
                        "findingIds": [c.get("findingId")], "newProblem": False, "location": label,
                        "recordKeys": pair, "plugins": [conflict.get("A"), conflict.get("B")],
                        "state": c.get("state"), "kind": conflict.get("Kind"),
                        "configurationFingerprint": (doc.get("Configuration") or {}).get("Fingerprint"), "source": source,
                        "highlights": [{"formKey": fk, "color": COLOURS[pair.index(fk)]} for fk in marks],
                        "pointParticipants": [{"formKey": fk, "color": COLOURS[i]} for i, fk in enumerate(pair)],
                        # one marked participant: the other is landscape-scale, so the camera rings the marked one
                        "focus": marks[0] if len(marks) == 1 else None,
                        "camera": deepcopy({**(policy.get("camera") or {}), **(rule.get("camera") or {})}),
                        "sequence": {**deepcopy(rule.get("sequence") or {}), "states": list((policy.get("vignettes") or {}).get("sequence") or []),
                                     "setups": {"without": c.get("withoutArmId"), "with": c.get("armId"), "highlight": c.get("armId")}},
                        "vignette": {"chapterId": ch.get("id"), "withoutArmId": c.get("withoutArmId"),
                                     "states": [f.get("state") for f in ch.get("frames") or []]},
                        "selection": {"eligible": 1, "selected": 1, "omitted": 0, "unranked": 1,
                                      "rule": "the reel plan's world-state selection"},
                        "status": "needs-capture-and-visual-review"})
    return out, limits


def _fold(name):
    """A plugin name, or a form key (which carries one), compared as Skyrim compares it: without case."""
    return name.casefold() if isinstance(name, str) else name


def _distinct_plugins(names) -> list:
    """Each plugin once, in first-seen order and first-seen spelling, compared without case."""
    seen, out = set(), []
    for n in names:
        if _fold(n) not in seen:
            seen.add(_fold(n))
            out.append(n)
    return out


def capture_requests(presentation: dict, bundle: Path, policy_path: Path = POLICY) -> dict:
    policy_bytes = policy_path.read_bytes()
    policy = json.loads(policy_bytes)
    evidence = {e["id"]: e for e in presentation.get("evidence") or []}
    documents, candidates, limits = {}, {}, []
    groups = {}
    for finding in presentation.get("findings") or []:
        if finding.get("kind") not in ("finding", "regression") or finding.get("part") == "reverse" or finding.get("readerRelevant") is False:
            continue
        forms = {_fold(r.get("formKey")) for r in finding.get("allRows") or []}
        for rule in policy["rules"]:
            if finding.get("checkId") != rule["checkId"]:
                continue
            for eid in finding.get("evidenceIds") or []:
                source = evidence.get(eid, {})
                if source.get("kind") != "emit" or source.get("part") != "arm" or source.get("armId") != finding.get("armId"):
                    continue
                if eid not in documents:
                    documents[eid] = _read_emit(bundle, source)
                doc = documents[eid]
                if doc.get("Probe") != rule["probe"]:
                    continue
                if not (doc.get("Configuration") or {}).get("Fingerprint"):
                    limits.append({"findingId": finding["id"], "reason": "The source does not identify the measured configuration."})
                    continue
                order = [p.get("Name", "").casefold() for p in (doc.get("Configuration") or {}).get("Plugins") or []]
                for conflict in doc.get("Conflicts") or []:
                    if conflict.get("Kind") != rule["conflictKind"]:
                        continue
                    counts = finding.get("counts") or {}
                    # plugin names are case-insensitive: a re-scored evaluation's counts and the probe's own output may
                    # spell one plugin two ways (Ice Blade, round 2 rerun, C1898)
                    if not rule.get("corroborationKinds") and counts.get("A") and (
                            _fold(counts["A"]), _fold(counts.get("B"))) != (_fold(conflict.get("A")), _fold(conflict.get("B"))):
                        continue
                    for record in conflict.get("Necessary") or []:
                        physical = rule["physical"] if isinstance(rule["physical"], list) else [rule["physical"]]
                        if _fold(record.get("FormKey")) not in forms or record.get("Physical") not in physical:
                            continue
                        corroboration = []
                        if rule.get("corroborationKinds"):
                            # The outer finding must be the measured problem, not the historical overwrite.
                            bound_groups = (counts.get("groups") or []) if finding.get("kind") == "regression" else [
                                {"kind": counts.get("groupKind"), "A": counts.get("A"), "B": counts.get("B")}]
                            bound_keys = {(g.get("kind"), _fold(g.get("A")), _fold(g.get("B"))) for g in bound_groups}
                            for support in doc.get("Conflicts") or []:
                                if support.get("Kind") not in rule["corroborationKinds"] or (
                                        support.get("Kind"), _fold(support.get("A")), _fold(support.get("B"))) not in bound_keys:
                                    continue
                                for witness in support.get("Necessary") or []:
                                    if _fold(witness.get("FormKey")) == _fold(record["FormKey"]) and witness.get("Physical") == "Holds":
                                        corroboration.append({"kind": support["Kind"], "formKey": witness["FormKey"],
                                            "otherRecordKeys": [r["FormKey"] for r in support.get("Alternative") or []],
                                            "plugins": [support.get("A"), support.get("B")],
                                            "detail": witness.get("PhysicalDetail"), "evidenceId": eid})
                            if not corroboration:
                                continue
                        key = (finding.get("armId"), rule["requestType"], conflict["A"], conflict["B"])
                        refs = [record["FormKey"]]
                        refs += sorted({key for c in corroboration for key in c["otherRecordKeys"] if key not in refs})
                        highlights = []
                        if rule.get("highlights"):
                            if len(conflict.get("Necessary") or []) != 1 or len(conflict.get("Alternative") or []) != 1:
                                limits.append({"findingId": finding["id"], "reason": "The evidence does not identify one unambiguous object pair."})
                                continue
                            refs += [conflict["Alternative"][0]["FormKey"]]
                            highlights = [{"formKey": conflict[x["recordSet"]][0]["FormKey"], "color": x["color"]} for x in rule["highlights"]]
                        views = []
                        if rule.get("views"):
                            earlier, later = conflict["A"].casefold(), conflict["B"].casefold()
                            if earlier not in order or later not in order or order.index(earlier) >= order.index(later):
                                limits.append({"findingId": finding["id"], "reason": "The recorded order does not establish the requested navmesh-version direction."})
                                continue
                            views = [{"role": v["role"], "navPlugin": conflict[v["pluginField"]], "navColor": v["navColor"], "formKey": refs[0]} for v in rule["views"]]
                        pattern = rule.get("metricPattern")
                        match = re.search(pattern, record.get("PhysicalDetail") or "") if pattern else None
                        values = {field: float(match[field].replace(",", "")) for field in rule["metricFields"]} if match else {}
                        rank = math.prod(values.values()) if values else None
                        if rank is not None and (not math.isfinite(rank) or rank < 0):
                            rank, values = None, {}
                        identity = json.dumps([key, refs, source["sha256"]], separators=(",", ":"))
                        rid = "capture-" + hashlib.sha256(identity.encode()).hexdigest()[:12]
                        if rid in candidates:
                            candidates[rid]["findingIds"] = sorted(set(candidates[rid]["findingIds"] + [finding["id"]]))
                            candidates[rid]["newProblem"] |= finding["kind"] == "regression"
                            continue
                        row = {"id": rid, "requestType": rule["requestType"], "checkId": rule["checkId"],
                               "armId": finding["armId"], "findingIds": [finding["id"]], "newProblem": finding["kind"] == "regression",
                               "location": record.get("Label"), "recordKeys": refs,
                               "plugins": _distinct_plugins([conflict["A"], conflict["B"]] +
                                   [name for c in corroboration for name in c["plugins"] if name]), "state": doc.get("State"),
                               "configurationFingerprint": (doc.get("Configuration") or {}).get("Fingerprint"),
                               "source": {"evidenceId": eid, "path": source["path"], "sha256": source["sha256"]},
                               "ranking": {"value": rank, "measurements": values, "basis": rule["metricLabel"], "limit": rule["metricLimit"]},
                               "views": views, "highlights": highlights, "corroboration": corroboration,
                               "explanation": rule["explanation"],
                               "camera": deepcopy({**policy["camera"], **rule.get("camera", {})}),
                               "sequence": deepcopy(rule.get("sequence", {})),
                               "review": deepcopy(rule.get("review", {})),
                               "status": "needs-capture-and-visual-review"}
                        candidates[rid] = row
                        groups.setdefault(key, []).append(rid)
    requests = []
    reel = presentation.get("reel") if isinstance(presentation.get("reel"), dict) else {}
    if reel.get("status") == "planned":
        # the vignette reel decides what is pictured: exactly its vignettes, one request each, with the setup the
        # "without" frame is rendered from (skill data: the overlap rule's sequence.setups)
        # a candidate is a vignette's request only when its record keys are that clash's own pair: the same first key
        # and every partner (reel_plan.result_about's rule), case folded. Matching the first key alone gave one
        # vignette every pair that shares it (Helgi: 18 requests for one COTN static, round 2 rerun, C1935)
        # a navmesh vignette takes the navmesh comparison whose source is the chapter's linking navmesh and whose
        # targets hold the chapter's; one source linking into several targets is one request (item 24's camera frames
        # every broken crossing of the source)
        wanted = {}
        for ch in reel.get("chapters") or []:
            c = ch.get("clash") or {}
            if ch.get("kind") == "vignette" and c.get("type") in (None, "overlap", "contact", "navmesh"):
                kind = "navmesh-version-comparison" if c.get("type") == "navmesh" else "overlap-pair"
                wanted.setdefault((c.get("armId"), _fold(c.get("formKey")), kind), []).append(
                    (frozenset(_fold(o) for o in c.get("other") or []), ch))
        for row in sorted(candidates.values(), key=lambda r: r["id"]):
            keys = {_fold(k) for k in row["recordKeys"][1:]}
            kind = "navmesh-version-comparison" if row["requestType"] == "navmesh-version-comparison" else "overlap-pair"
            ch = next((ch_ for others, ch_ in wanted.get((row["armId"], _fold(row["recordKeys"][0]), kind), [])
                       if others <= keys), None)
            if ch is None:
                continue
            row["vignette"] = {"chapterId": ch.get("id"), "withoutArmId": (ch.get("clash") or {}).get("withoutArmId"),
                               "states": [f.get("state") for f in ch.get("frames") or []]}
            row["selection"] = {"eligible": 1, "selected": 1, "omitted": 0, "unranked": int(row["ranking"]["value"] is None),
                                "rule": "the reel plan's vignette selection"}
            requests.append(row)
        more, more_limits = reel_requests(presentation, bundle, policy)
        requests += more
        limits += more_limits
        return {"policySha256": hashlib.sha256(policy_bytes).hexdigest(), "requests": requests, "limitations": limits,
                "note": "One request per vignette of the reel plan. A camera and frames are measurements; a request is not media."}
    for key in sorted(groups):
        group = sorted((candidates[rid] for rid in groups[key]), key=lambda r: (not r["newProblem"], r["ranking"]["value"] is None,
                        -(r["ranking"]["value"] or 0), r["id"]))
        selected = group[:policy["examplesPerPair"]]
        for row in selected:
            row["selection"] = {"eligible": len(group), "selected": len(selected), "omitted": len(group)-len(selected),
                                "unranked": sum(r["ranking"]["value"] is None for r in group)}
        requests.extend(selected)
    return {"policySha256": hashlib.sha256(policy_bytes).hexdigest(), "requests": requests,
            "limitations": limits, "note": "A ranked example is a capture request, not qualified media or a severity verdict. Complete capture and visual review before binding it to a scene."}
