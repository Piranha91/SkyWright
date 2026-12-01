"""Verify model-authored page claims against exact passages and named profile facts.

No prose interpretation, network access or provider launch occurs here. pagetext owns
text cleanup and MO2 resolution; this module checks quotations and structured claims.
"""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path
import sys

import skywright_paths as SW  # adds SkyWright's owned run-log module
from runlog import Run

LABEL = json.loads(Path(__file__).with_suffix(".json").read_text(encoding="utf-8"))["label"]
KINDS = {"order", "clash", "requirement", "patch", "asset-priority", "loot-group", "note"}


class Refusal(ValueError):
    pass


def digest(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def require(condition, why):
    if not condition:
        raise Refusal(why)


def nonempty(value):
    return isinstance(value, str) and bool(value.strip())


def prepared_pages(document):
    require(isinstance(document, dict) and document.get("schemaVersion") == 1
            and document.get("producer") == "pagetext", "pages must be a pagetext schema-1 document")
    require(isinstance(document.get("pages"), list), "pages has no page list")
    pages = {}
    for page in document["pages"]:
        require(isinstance(page, dict) and type(page.get("pageId")) is int, "a prepared page has no integer identity")
        identity = page["pageId"]
        require(identity > 0 and identity not in pages, f"page {identity} has an invalid or duplicate identity")
        require(page.get("status") in ("available", "unavailable"), f"page {identity} has no availability status")
        pages[identity] = page
        if page["status"] == "unavailable":
            require(nonempty(page.get("reason")), f"page {identity} has no unavailability reason")
            continue
        text = page.get("text")
        source = page.get("source")
        require(isinstance(source, dict) and nonempty(source.get("path")) and nonempty(source.get("sha256")),
                f"page {identity} has no full-archive provenance")
        require(digest(Path(source["path"]).read_bytes()) == source["sha256"], f"page {identity}'s source archive changed")
        require(isinstance(text, str) and digest(text.encode("utf-8")) == page.get("textSha256"),
                f"page {identity} does not match its cleaned-text hash")
        require(page.get("spanUnit") == "unicode-code-points" and isinstance(page.get("passages"), list),
                f"page {identity} has no Unicode passage index")
        end, ids = 0, set()
        for passage in page["passages"]:
            require(isinstance(passage, dict), f"page {identity} has an invalid passage")
            pid = passage.get("id")
            start, stop = passage.get("start"), passage.get("end")
            require(nonempty(pid) and pid not in ids and type(start) is int and type(stop) is int
                    and start == end and start < stop <= len(text) and text[start:stop] == passage.get("text"),
                    f"page {identity} passage {pid} does not cover its exact text once")
            ids.add(pid)
            end = stop
        require(end == len(text), f"page {identity} has uncovered cleaned text")
    require(document.get("targetPageId") in pages, "the prepared target page is missing")
    return pages


def current_facts(facts):
    """Check the factual exporter inputs, without becoming another MO2 parser."""
    if facts is None:
        return None
    require(isinstance(facts, dict) and facts.get("schemaVersion") == 1
            and isinstance(facts.get("mods"), list) and isinstance(facts.get("activePlugins"), list)
            and isinstance(facts.get("inputs"), list) and facts["inputs"]
            and isinstance(facts.get("directories"), list), "profile facts are incomplete; run pagetext with the explicit profile")
    directory_filter = facts.get("directoryFilter")
    require(isinstance(directory_filter, dict)
            and all(isinstance(directory_filter.get(key), list)
                    and all(nonempty(value) for value in directory_filter[key]) for key in ("names", "extensions")),
            "profile facts have no directory filter; prepare their facts again")
    included_names = {name.lower() for name in directory_filter["names"]}
    included_extensions = {extension.lower() for extension in directory_filter["extensions"]}
    for source in facts["inputs"]:
        require(isinstance(source, dict) and nonempty(source.get("path")), "a profile input has no path")
        path = Path(source["path"])
        actual = digest(path.read_bytes()) if path.is_file() else None
        require(actual == source.get("sha256"), f"profile input {path.name} changed; prepare its facts again")
    for source in facts["directories"]:
        require(isinstance(source, dict) and nonempty(source.get("path")) and isinstance(source.get("files"), list),
                "a profile directory has no file list")
        path = Path(source["path"])
        names = {p.name for p in path.iterdir() if p.is_file()
                 and (p.name.lower() in included_names or p.suffix.lower() in included_extensions)} if path.is_dir() else set()
        require(names == set(source["files"]), f"profile plugin directory {path.name} changed; prepare its facts again")
    return facts


def resolution(reference, page_id, facts):
    def answer(status, why, plugins=()):
        return {"status": status, "reason": why, "activePlugins": list(plugins)}
    require(isinstance(reference, dict) and len(reference) == 1, "each reference must name one plugin, Nexus id, pageMod or unresolved reason")
    key, value = next(iter(reference.items()))
    require(key in ("plugin", "nexusId", "pageMod", "unresolved"), f"unsupported reference kind {key}")
    require((key == "plugin" and nonempty(value)) or (key == "nexusId" and type(value) is int and value > 0)
            or (key == "pageMod" and value is True) or (key == "unresolved" and nonempty(value)), f"invalid {key} reference")
    if key == "unresolved":
        return answer("cannot-be-resolved", value)
    if facts is None:
        return answer("cannot-be-resolved", "complete current profile facts were not supplied")
    if not facts.get("complete"):
        warnings = "; ".join(str(warning) for warning in facts.get("warnings", []) if warning)
        return answer("cannot-be-resolved", "the supplied profile facts are incomplete: "
                      + (warnings or "the exporter marked them incomplete without a warning"))
    active = {p["name"].lower(): p["name"] for p in facts["activePlugins"]}
    if key == "plugin":
        return answer("resolved", "the exact filename is active", [active[value.lower()]]) if value.lower() in active else answer(
            "not-in-this-profile", "the named filename is not active")
    identity = page_id if key == "pageMod" else value
    mods = [m for m in facts["mods"] if m.get("nexusId") == identity]
    if not mods:
        unknown = any(not m.get("nexusId") for m in facts["mods"])
        return answer("cannot-be-resolved" if unknown else "not-in-this-profile",
                      "an enabled folder has no Nexus identity" if unknown else "no enabled folder names that Nexus id")
    plugins = list(dict.fromkeys(active[p.lower()] for m in mods for p in m["activePlugins"] if p.lower() in active))
    return answer("resolved" if plugins else "not-in-this-profile",
                  "enabled MO2 folders and active filenames confirm the Nexus id" if plugins else "the mod contributes no active plugin", plugins)


def condition_check(condition, page_id, facts):
    if condition is None:
        return {"state": "true", "text": None, "reason": "the model recorded no condition"}
    require(isinstance(condition, dict) and nonempty(condition.get("text")) and isinstance(condition.get("check"), dict),
            "a condition needs the author's condition text and a structured check")

    def decide(check):
        require(isinstance(check, dict), "a condition check must be an object")
        kind = check.get("kind")
        if kind == "unknown":
            return "unknown", "the available profile facts cannot decide this condition"
        if kind in ("all", "any"):
            terms = check.get("checks")
            require(isinstance(terms, list) and terms, "a combined condition needs checks")
            states = [decide(term)[0] for term in terms]
            decisive = "false" if kind == "all" else "true"
            result = decisive if decisive in states else "unknown" if "unknown" in states else ("true" if kind == "all" else "false")
            return result, f"{kind} of the recorded profile conditions"
        require(kind in ("plugin-active", "nexus-active", "installed-file"), f"unsupported condition kind {kind}")
        expected = check.get("value", True)
        require(type(expected) is bool, "a condition's expected value must be true or false")
        if kind == "installed-file":
            require(type(check.get("nexusId")) is int and check["nexusId"] > 0
                    and type(check.get("fileId")) is int and check["fileId"] > 0,
                    "an installed-file condition needs positive integer ids")
            mods = [m for m in (facts or {}).get("mods", []) if m.get("nexusId") == check["nexusId"]]
            if not facts or not facts.get("complete") or len(mods) != 1 or not mods[0].get("installedFileIds"):
                return "unknown", "the profile does not establish one installed-file selection"
            value = check["fileId"] in mods[0]["installedFileIds"]
        else:
            reference = {"plugin": check.get("plugin")} if kind == "plugin-active" else {"nexusId": check.get("nexusId")}
            found = resolution(reference, page_id, facts)
            if found["status"] == "cannot-be-resolved":
                return "unknown", found["reason"]
            value = found["status"] == "resolved"
        return "true" if value == expected else "false", "checked against current profile facts"

    state, reason = decide(condition["check"])
    return {"state": state, "text": condition["text"], "reason": reason}


def verify(document, claims=None, facts=None):
    pages = prepared_pages(document)
    facts = current_facts(facts)
    report = {"schemaVersion": 1, "label": LABEL, "targetPageId": document["targetPageId"],
              "readingStatus": "not-read", "model": None, "pages": [], "claims": [], "rules": [], "clashes": []}
    readings = {}
    if claims is not None:
        require(isinstance(claims, dict) and claims.get("schemaVersion") == 1 and nonempty(claims.get("model"))
                and claims.get("targetPageId") == document["targetPageId"], "claims need schema 1, a model name and the matching target page")
        require(isinstance(claims.get("readings"), list) and isinstance(claims.get("claims"), list), "claims need readings and claims lists")
        report["model"] = claims["model"]
        for reading in claims["readings"]:
            require(isinstance(reading, dict), "a page reading is not an object")
            identity = reading.get("pageId")
            require(type(identity) is int and identity in pages and identity not in readings, "a reading names a missing or duplicate page")
            page = pages[identity]
            require(page["status"] == "available" and reading.get("state") == "read"
                    and reading.get("textSha256") == page["textSha256"], f"page {identity}'s reading has unavailable or different text")
            readings[identity] = reading
    for identity, page in pages.items():
        report["pages"].append({"pageId": identity, "availability": page["status"], "reading": "read" if identity in readings else "not-read",
                                "reason": page.get("reason"), "name": page.get("name"), "url": page.get("url"),
                                "source": page.get("source"), "textSha256": page.get("textSha256"), "readDate": page.get("readDate")})
    if claims is None:
        report["note"] = "No model reading was supplied; author advice is unassessed."
        return report
    report["readingStatus"] = "read" if len(readings) == len(pages) else "incomplete"
    identifiers = set()
    for claim in claims["claims"]:
        identity = claim.get("id") if isinstance(claim, dict) else None
        try:
            require(nonempty(identity) and identity not in identifiers, "a unique claim id is required")
            identifiers.add(identity)
            pid = claim.get("pageId")
            require(type(pid) is int and pid in readings, "its page has no matching model reading")
            page = pages[pid]
            require(claim.get("textSha256") == page["textSha256"], "its cleaned-text hash does not match the page")
            require(claim.get("kind") in KINDS and nonempty(claim.get("interpretation")), "its kind or interpretation is missing")
            quotes = claim.get("quotes")
            require(isinstance(quotes, list) and quotes, "at least one verbatim quote is required")
            passages = {p["id"]: p for p in page["passages"]}
            for quote in quotes:
                require(isinstance(quote, dict), "a quote is not an object")
                passage = passages.get(quote.get("passageId"))
                start, end = quote.get("start"), quote.get("end")
                require(passage is not None and type(start) is int and type(end) is int
                        and passage["start"] <= start < end <= passage["end"]
                        and page["text"][start:end] == quote.get("quote"), "a quote is not verbatim at its stated passage and span")
            mentions = claim.get("mentions")
            require(isinstance(mentions, list), "its mentions must be a list")
            resolved = {}
            for mention in mentions:
                require(isinstance(mention, dict) and nonempty(mention.get("id")) and mention["id"] not in resolved
                        and nonempty(mention.get("asWritten")) and mention.get("confidence") in ("high", "medium", "low"),
                        "a mention needs a unique id, author's wording and confidence")
                require(any(mention["asWritten"] in q["quote"] for q in quotes), "a mention's author's wording is not in the quoted evidence")
                resolved[mention["id"]] = {**mention, **resolution(mention.get("reference"), pid, facts)}
            condition = condition_check(claim.get("condition"), pid, facts)
            statuses = [m["status"] for m in resolved.values()]
            page_resolution = None
            if claim["kind"] == "clash":
                require(mentions, "a stated clash must name the other mod or plugin")
                page_resolution = resolution({"pageMod": True}, pid, facts)
                statuses.append(page_resolution["status"])
            status = "cannot-be-resolved" if not statuses or "cannot-be-resolved" in statuses else "not-in-this-profile" if "not-in-this-profile" in statuses else "resolved"
            detail = "profile references checked" if statuses else "no profile reference was proposed"
            row = {**claim, "quoteVerified": True, "label": LABEL, "source": page.get("url"),
                   "resolution": {"status": status, "reason": detail, "mentions": list(resolved.values()), "pageMod": page_resolution}, "conditionResult": condition}
            if claim["kind"] == "order":
                order = claim.get("order")
                require(isinstance(order, list) and len(order) >= 2 and all(isinstance(k, str) and k in resolved for k in order),
                        "an ordering needs at least two of its mention ids in order")
                if status == "resolved" and any(len(resolved[k]["activePlugins"]) != 1 for k in order):
                    row["resolution"] = {**row["resolution"], "status": "cannot-be-resolved",
                                         "reason": "an ordering mention names several active plugins; name its exact filename"}
                elif status == "resolved" and condition["state"] == "true":
                    for before, after in zip(order, order[1:]):
                        a, b = resolved[before]["activePlugins"][0], resolved[after]["activePlugins"][0]
                        require(a.lower() != b.lower(), "an ordering resolves both sides to the same plugin")
                        report["rules"].append({"before": a, "after": b, "hardness": "advice", "reason": claim["interpretation"],
                            "provenance": {"source": page.get("url"), "checked": page.get("readDate"),
                                "versionScope": "the named profile facts; the model owns the interpretation",
                                "note": LABEL + ": " + " | ".join(q["quote"] for q in quotes)},
                            "$comment": [f"claim {identity}", "Only relative precedence is checked by this rule; retain any stronger qualifier in the reading report."]})
            if claim["kind"] == "clash":
                require(nonempty(claim.get("symptom")), "a stated clash needs its symptom")
                if status == "resolved" and condition["state"] == "true":
                    report["clashes"].append({"claimId": identity, "pageModId": pid, "symptom": claim["symptom"],
                        "interpretation": claim["interpretation"], "quotes": quotes, "source": page.get("url"), "label": LABEL,
                        "mentions": list(resolved.values())})
            report["claims"].append(row)
        except Refusal as ex:
            raise Refusal(f"claim {identity!r} refused: {ex}") from ex
    report["note"] = "The model's interpretation is recorded with verified quotations; code does not judge that interpretation."
    return report


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pages", required=True, type=Path)
    parser.add_argument("--claims", type=Path)
    parser.add_argument("--facts", type=Path)
    parser.add_argument("--out", required=True, type=Path)
    args = parser.parse_args(argv)
    try:
        with Run("authorreading", stage_source="counted") as run:
            run.stage("verify", total=1, unit="readings")
            pages = json.loads(args.pages.read_bytes())
            claims = json.loads(args.claims.read_bytes()) if args.claims else None
            fact_bytes = args.facts.read_bytes() if args.facts else None
            if facts_requested := (claims or {}).get("profileSha256"):
                require(fact_bytes is not None and digest(fact_bytes) == facts_requested, "the reading's profile-facts hash does not match")
            if fact_bytes is not None and claims is not None:
                require(nonempty(claims.get("profileSha256")), "the reading must bind its supplied profile facts by SHA-256")
            report = verify(pages, claims, json.loads(fact_bytes) if fact_bytes is not None else None)
            require(not args.out.exists() or not any(args.out.iterdir()), "output is not empty; choose a new evidence folder")
            args.out.mkdir(parents=True, exist_ok=True)
            target = report["targetPageId"]
            rules = {"schemaVersion": 1, "fixed": [], "rules": report["rules"],
                     "$comment": [LABEL, f"reading status: {report['readingStatus']}", report["note"]]}
            for name, doc in ((f"report-{target}.json", report), (f"rules-{target}.json", rules)):
                (args.out / name).write_text(json.dumps(doc, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
            run.advance()
            print(f"{LABEL}: {report['readingStatus']}; {len(report['claims'])} quote-verified claim(s).")
        return 0
    except (OSError, ValueError, KeyError, TypeError) as ex:
        print("REFUSED: " + str(ex).replace("\r", " ").replace("\n", " ") + "; correct the named evidence and retry.", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
