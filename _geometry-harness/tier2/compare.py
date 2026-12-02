"""tier2/compare.py: compare two tier-2 recordings of the decoupling recorder (stage 0c), or test the comparer.

usage: python compare.py A B [--allow FILE] [--map-owned-names-from HEAD]     exit 0 equal (or only allowed differences), 1 different, 2 refused
       python compare.py --self-test [RECORDING]  the comparer's own checks: on a synthetic recording, and on RECORDING
                                                 when given (a real one from record.py)

A recording (record.py) keeps raw files; this reads them, never a summary the recorder wrote. Each recording becomes a
flat map of item -> value, and the maps are compared item by item. Only these narrow, named rewrites happen first:

  created     meta.ini's created= value, after checking it is an ISO time: its digits become 0, its shape (separators,
              precision, zone) is kept; every other byte of meta.ini is compared, marker, line endings and encoding
              included.
  out-folder  the recording's own replay folder, where a reply names a path under it, becomes <out>.
  timing      render_ms values and "in N ms" in a reply become 0.
  artifact    a spilled artifact's generated file name and its manifest's "created" time.
  build-path  the build folder in replay.json's assembly and rulebook paths (the files are compared by SHA-256).
  run-clock   in run-log lines: runId, t, pid and every *Utc and *Seconds field (clocks and ids), each must be present.

Identities (the binder's identity string, the assemblies' and rulebook's hashes, the controller's package digest, each
probe's housecarl-core.dll hash) are compared like everything else; record.py has already recomputed each from the
files the run loaded (see its verify_identities). An item a later stage is expected to change goes in the allow-list
file (tier2/allow.json): {item, baseline, field?, why}. An entry applies only when recording A was made at its
`baseline` head (recording.json's head, or --baseline-head for an older recording), so it never carries over to a
comparison against a later baseline. A single-value item (a hash or identity sentence) may be allowed whole; a reply
(call.*) or run-log item only by `field`, a path inside it (a run-log line's fields without the [n] prefix), and any
other changed field still differs. Patch states and configuration identities cannot be allowed.

--map-owned-names-from HEAD is an explicit stage-3 comparison of the recorded old generated output with the new
spelling. HEAD must equal recording A's own recorded head. Only the two recorder output components, their exact
metadata comment/section and their reply paths/folder labels are mapped on A; every mapping is reported. The default
comparison stays byte-exact apart from the rules above. Plugin bytes, other metadata and configuration identities
remain strict, including when this option is used.
"""
from __future__ import annotations

import hashlib
import json
import re
import shutil
import sys
import tempfile
from datetime import datetime
from pathlib import Path

HERE = Path(__file__).resolve().parent
ALLOW = HERE / "allow.json"

CREATED = re.compile(rb"^created=([^\r\n]*)(?=\r?\n|\Z)", re.M)
RUN_CLOCK = re.compile(r"^(runId|t|pid)$|Utc$|Seconds$")


def sha(b: bytes) -> str:
    return hashlib.sha256(b).hexdigest()


def canonical_meta_ini(b: bytes) -> bytes:
    """Rule created: each created= value that is an ISO time becomes <created>; a value that is not one stays, so it differs."""
    def sub(m: re.Match) -> bytes:
        v = m.group(1).decode("utf-8", "replace").strip()
        try:
            datetime.fromisoformat(v.replace("Z", "+00:00"))
        except ValueError:
            return m.group(0)
        return b"created=" + re.sub(rb"[0-9]", b"0", m.group(1))
    return CREATED.sub(sub, b)


def canonical_reply(text: str, out: str) -> str:
    """Rules out-folder, timing and artifact, on one reply's text (as the wire or the binder gave it)."""
    for spelling in {out, out.replace("\\", "/"), out.replace("\\", "\\\\"), out.replace("\\", "\\\\\\\\")}:
        text = text.replace(spelling, "<out>")
    text = re.sub(r'((?:\\u0022|")render_ms(?:\\u0022|")\s*:\s*)\d+', r"\g<1>0", text)
    text = re.sub(r"\b\d+(\.\d+)? ms\b", "0 ms", text)
    text = re.sub(r"results[\\/]+[^\\/\"\s]+\.jsonl", "results/<artifact>.jsonl", text)
    text = re.sub(r'((?:\\u0022|")created(?:\\u0022|"):(?:\\u0022|"))\d{4}-\d\d-\d\dT[0-9:.]+Z', r"\g<1><created>", text)
    return text


def canonical_runlog_line(line: str) -> str:
    """Rule run-clock: clock and id fields are replaced, after checking they are present; everything else stays."""
    doc = json.loads(line)

    def walk(v):
        if isinstance(v, dict):
            return {k: ("<clock>" if RUN_CLOCK.search(k) else walk(x)) for k, x in v.items()}
        if isinstance(v, list):
            return [walk(x) for x in v]
        return v
    for k in ("runId",):
        if k not in doc:
            raise Refused(f"a run-log line has no {k}, so it is not a run-log record; record again with this build.")
    return json.dumps(walk(doc), sort_keys=True, ensure_ascii=False)


class Refused(Exception):
    pass


# These are the recorder's two generated outputs, not a general legacy-output compatibility rule.
OWNED_OUTPUT_NAMES = (("trial/houseCARL - WbT2Trial", "trial/SkyWright - WbT2Trial"),
                      ("output/houseCARL - WbT2", "output/SkyWright - WbT2"))


def owned_output_key(key: str) -> str:
    for old, new in OWNED_OUTPUT_NAMES:
        if key.startswith(old + "/"):
            return new + key[len(old):]
    return key


def owned_output_meta(value: bytes) -> bytes:
    return value.replace(b"comments=Generated by houseCARL - load-order patch\r\n",
                         b"comments=Generated by SkyWright - load-order patch\r\n").replace(
                             b"\r\n[houseCARL]\r\n", b"\r\n[SkyWright]\r\n")


def owned_output_reply(value: str) -> str:
    for old, new in OWNED_OUTPUT_NAMES:
        for sep in ("/", "\\", "\\\\", "\\\\\\\\"):
            before, after = "<out>" + sep + old.replace("/", sep), "<out>" + sep + new.replace("/", sep)
            value = re.sub(re.escape(before) + r"(?=[/\\]|$)", lambda _: after, value, flags=re.M)
        old_name, new_name = old.split("/")[-1], new.split("/")[-1]
        value = re.sub(r"(?m)^(mod folder: )" + re.escape(old_name) + r"(?=  |$)",
                       lambda m: m.group(1) + new_name, value)
    return value


def items(rec: Path, mapped: list[str] | None = None) -> dict[str, str]:
    """A recording as item -> canonical value."""
    rec = Path(rec)
    if not (rec / "recording.json").is_file():
        raise Refused(f"{rec} has no recording.json, so it is not a tier-2 recording; give a folder record.py wrote.")
    meta = json.loads((rec / "recording.json").read_text(encoding="utf-8"))
    if not meta["inputs"]["unchangedAfter"] or not meta["identitiesRecomputed"]["ok"]:
        raise Refused(f"{rec} failed its own checks (inputs unchanged after: {meta['inputs']['unchangedAfter']}, identities "
                      f"recomputed: {meta['identitiesRecomputed']['ok']}), so it is not compared; record again on an unchanged lab.")
    out: dict[str, str] = {}
    replay = rec / "raw" / "replay"
    out_folder = meta["replayFolder"]
    r = json.loads((replay / "replay.json").read_text(encoding="utf-8"))
    out["binder.identity"] = r["binder"]["identity"]
    for a in r["binder"]["assemblies"]:
        out[f"binder.assembly.{Path(a['path']).name}"] = a["sha256"]
    out["corpus.sha256"] = r["corpus"]["sha256"]
    for i, c in enumerate(r["calls"]):
        if c.get("state"):
            keys = {key: owned_output_key(key) if mapped is not None else key for key in c["files"]}
            if len(set(keys.values())) != len(keys):
                raise Refused("the owned-name mapping would merge two state paths; compare without that mapping.")
            out[f"state.{c['name']}.files"] = " ".join(sorted(keys.values()))
            if mapped is not None and any(k != v for k, v in keys.items()):
                mapped.append(f"state.{c['name']}.files: recorder output components houseCARL -> SkyWright")
            for key in sorted(c["files"]):
                output_key = keys[key]
                p = replay / "states" / c["name"] / key
                if not p.is_file():
                    out[f"state.{c['name']}.{output_key}"] = "(missing)"
                    continue
                b = p.read_bytes()
                if mapped is not None and key != output_key and p.name.lower() == "meta.ini":
                    renamed = owned_output_meta(b)
                    if renamed != b:
                        mapped.append(f"state.{c['name']}.{output_key}: exact generated comment and section houseCARL -> SkyWright")
                    b = renamed
                out[f"state.{c['name']}.{output_key}"] = sha(canonical_meta_ini(b) if p.name.lower() == "meta.ini" else b)
            continue
        p = replay / c["file"]
        item = f"call.{i:02d}.{c['name']}"
        if not p.is_file():
            out[item] = "(missing)"
            continue
        text = canonical_reply(p.read_text(encoding="utf-8"), out_folder)
        if mapped is not None and c["tool"] in ("housecarl_apply", "housecarl_remove", "housecarl_records"):
            renamed = owned_output_reply(text)
            if renamed != text:
                mapped.append(item + ": recorder output path/folder label houseCARL -> SkyWright")
            text = renamed
        out[item] = f"{c['via']} {c['tool']} " + sha(text.encode("utf-8"))
    for ident in r["identities"]:
        n = ident["name"]
        out[f"identity.{n}.source"] = ident["source"]
        out[f"identity.{n}.refused"] = str(ident["refused"])
        out[f"identity.{n}.fingerprint"] = ident.get("fingerprint", ident.get("reason", ""))
        out[f"identity.{n}.plugins"] = sha(json.dumps([[p["name"], p["path"], p["sha256"]] for p in ident.get("plugins", [])]).encode())
        out[f"identity.{n}.providers"] = " | ".join(ident.get("providers", []))
    runlog = rec / "raw" / "runlog"
    events = sorted((runlog / "events").glob("*.jsonl")) if (runlog / "events").is_dir() else []
    out["runlog.event-files"] = str(len(events))
    for n, e in enumerate(events):
        lines = [x for x in e.read_text(encoding="utf-8").splitlines() if x.strip()]
        out[f"runlog.events.{n}"] = sha("\n".join(canonical_runlog_line(x) for x in lines).encode())
    hist = runlog / "history.jsonl"
    lines = [x for x in hist.read_text(encoding="utf-8").splitlines() if x.strip()] if hist.is_file() else []
    out["runlog.history"] = sha("\n".join(canonical_runlog_line(x) for x in lines).encode()) if lines else "(none)"
    ident = json.loads((rec / "raw" / "identity-runcontrol.json").read_text(encoding="utf-8"))
    out["controller.package"] = ident.get("digest") or sha(json.dumps(ident, sort_keys=True).encode())
    for name, h in sorted(meta.get("coreDllSha256", []).items()):
        out[f"coreDllSha256.{name}"] = h
    out["inputs.verified"] = str(meta["inputs"]["verified"]) + " " + meta["inputs"]["manifestSha256"]
    out["inputs.after"] = str(meta["inputs"]["unchangedAfter"])
    out["identities.recomputed"] = str(meta["identitiesRecomputed"]["ok"])
    return out


# Items that are one value (a hash or an identity sentence) may be allowed whole; a reply or run-log item may be allowed
# only field by field; patch states and configuration identities are never allowed.
WHOLE_ITEMS = ("binder.identity", "binder.assembly.", "corpus.sha256", "controller.package", "coreDllSha256.")
FIELD_ITEMS = ("call.", "runlog.")


def parse_allow(doc: dict) -> list[dict]:
    """The allow-list's entries, each {item, baseline, field?, why}: an entry applies only when the comparison's
    baseline (recording A) was recorded at that head, and a field entry lets only that field of the item differ."""
    entries = []
    for e in doc.get("allowed", []):
        item = e.get("item", "")
        if not e.get("baseline"):
            raise Refused(f"the allow entry for {item} names no baseline head, so it would also hide later stages' changes; add the head of the baseline it applies to.")
        if e.get("field"):
            if not item.startswith(FIELD_ITEMS):
                raise Refused(f"the allow entry for {item} names a field, but only a reply (call.*) or run-log item has fields; allow it whole if it is a single value, or not at all.")
        elif not item.startswith(WHOLE_ITEMS):
            raise Refused(f"the allow entry for {item} allows a whole item that is not a single value; name the field inside it that may differ.")
        entries.append(dict(e))
    return entries


def load_allow(path: Path) -> list[dict]:
    if not path.is_file():
        raise Refused(f"the allow-list {path} does not exist; give the stage's allow-list file.")
    return parse_allow(json.loads(path.read_text(encoding="utf-8")))


def baseline_head_of(rec: Path) -> str | None:
    """The head recording A was made at, as record.py writes it (recordings older than that name none)."""
    return json.loads((Path(rec) / "recording.json").read_text(encoding="utf-8")).get("head")


def _flat(v, pre=""):
    if isinstance(v, dict):
        for k, x in v.items():
            yield from _flat(x, f"{pre}.{k}" if pre else k)
    elif isinstance(v, list):
        for i, x in enumerate(v):
            yield from _flat(x, f"{pre}[{i}]")
    else:
        yield pre, v


def item_fields(rec: Path, item: str) -> dict[str, object]:
    """A reply or run-log item as field path -> value, read from the same canonical text items() hashes. A run-log
    item's lines are a list, so its paths start [n]."""
    rec = Path(rec)
    if item.startswith("runlog."):
        runlog = rec / "raw" / "runlog"
        if item == "runlog.history":
            f = runlog / "history.jsonl"
        else:
            f = sorted((runlog / "events").glob("*.jsonl"))[int(item.rsplit(".", 1)[1])]
        lines = [x for x in f.read_text(encoding="utf-8").splitlines() if x.strip()] if f.is_file() else []
        return dict(_flat([json.loads(canonical_runlog_line(x)) for x in lines]))
    meta = json.loads((rec / "recording.json").read_text(encoding="utf-8"))
    replay = rec / "raw" / "replay"
    calls = json.loads((replay / "replay.json").read_text(encoding="utf-8"))["calls"]
    c = calls[int(item.split(".")[1])]
    text = canonical_reply((replay / c["file"]).read_text(encoding="utf-8"), meta["replayFolder"])
    try:
        return dict(_flat(json.loads(text)))
    except json.JSONDecodeError:
        return {"(text)": text}


def field_of(path: str) -> str:
    """A field path as an allow entry names it: a run-log line's [n]. prefix dropped."""
    return re.sub(r"^\[\d+\]\.", "", path)


def compare(a: Path, b: Path, allow: list[dict], baseline_head: str | None = None,
            owned_name_baseline: str | None = None) -> tuple[list[str], list[str]]:
    """(differences, allowed differences), one line each. Only entries scoped to A's head (or baseline_head) apply."""
    mapped = [] if owned_name_baseline is not None else None
    if owned_name_baseline is not None and baseline_head_of(a) != owned_name_baseline:
        raise Refused("the owned-name mapping does not match recording A's recorded head; name that exact baseline head.")
    ia, ib = items(a, mapped), items(b)
    head = baseline_head or baseline_head_of(a)
    active = [e for e in allow if head is not None and e["baseline"] == head]
    diff, allowed = [], list(mapped or [])
    for k in sorted(set(ia) | set(ib)):
        va, vb = ia.get(k, "(absent)"), ib.get(k, "(absent)")
        if va == vb:
            continue
        line = f"{k}: {va} -> {vb}"
        whole = [e for e in active if e["item"] == k and not e.get("field")]
        fields = {e["field"]: e["why"] for e in active if e["item"] == k and e.get("field")}
        if whole:
            allowed.append(line + f"  (allowed: {whole[0]['why']})")
        elif fields and k in ia and k in ib:
            fa, fb = item_fields(a, k), item_fields(b, k)
            changed = sorted({field_of(p) for p in set(fa) | set(fb) if fa.get(p, "(absent)") != fb.get(p, "(absent)")})
            outside = [f for f in changed if f not in fields]
            if changed and not outside:
                allowed.append(line + "  (allowed fields " + ", ".join(changed) + ": " + "; ".join(fields[f] for f in changed) + ")")
            else:
                diff.append(line + "  (fields outside the allow-list: " + (", ".join(outside) or "none found") + ")")
        else:
            diff.append(line)
    return diff, allowed


# ---- self-tests --------------------------------------------------------------------------------------------------------

META = (b"[General]\r\ngameName=skyrimse\r\nmodid=0\r\nversion=1.0\r\ncategory=0\r\ncomments=Generated by houseCARL - load-order patch\r\n\r\n"
        b"[houseCARL]\r\ngenerated=true\r\nplugin=WbT2.esp\r\ncreated=2026-11-30T10:00:00.0000000Z\r\n\r\n[installedFiles]\r\nsize=0\r\n")


def synthetic(root: Path) -> Path:
    """A minimal recording with every kind of item the comparer reads."""
    replay = root / "raw" / "replay"
    out = str(replay)
    (replay / "calls").mkdir(parents=True)
    (replay / "calls" / "01-check.txt").write_text('{"result":{"content":[{"text":"{\\u0022dangling\\u0022: 0, \\u0022render_ms\\u0022: 12}"}]}}', encoding="utf-8")
    (replay / "calls" / "02-apply.txt").write_text(f"reply:\nwrote WbT2.esp (new patch; 331 bytes)\nmod folder: {out}\\output\\houseCARL - WbT2", encoding="utf-8")
    st = replay / "states" / "commit" / "output" / "houseCARL - WbT2"
    st.mkdir(parents=True)
    (st / "WbT2.esp").write_bytes(b"TES4" + bytes(range(64)))
    (st / "meta.ini").write_bytes(META)
    files = {f"output/houseCARL - WbT2/{n}": {"sha256": sha((st / n).read_bytes()), "bytes": (st / n).stat().st_size} for n in ("WbT2.esp", "meta.ini")}
    (replay / "replay.json").write_text(json.dumps({
        "schema": 1, "binder": {"identity": "in-process houseCARL 0123", "assemblies": [{"path": "X:/b/housecarl-mcp.dll", "sha256": "aa"}]},
        "corpus": {"path": "X:/b/Data/corpus.json", "sha256": "cc"},
        "calls": [{"name": "check", "via": "wire", "tool": "housecarl_check", "file": "calls/01-check.txt"},
                  {"name": "apply", "via": "binder", "tool": "housecarl_apply", "file": "calls/02-apply.txt"},
                  {"name": "commit", "state": True, "files": files}],
        "identities": [{"name": "lab", "source": "profile:P", "refused": False, "fingerprint": "ff", "plugins": [{"name": "A.esm", "path": "X:/A.esm", "sha256": "11"}], "providers": ["data:Data"]}],
    }), encoding="utf-8")
    (root / "raw" / "runlog" / "events").mkdir(parents=True)
    (root / "raw" / "runlog" / "events" / "runcontrol-1.jsonl").write_text(json.dumps({"runId": "r1", "seq": 0, "t": "2026", "kind": "start", "wallSeconds": 0.1}) + "\n", encoding="utf-8")
    (root / "raw" / "runlog" / "history.jsonl").write_text(json.dumps({"runId": "r1", "op": "runcontrol", "startedUtc": "x", "outcome": "Ok"}) + "\n", encoding="utf-8")
    (root / "raw" / "identity-runcontrol.json").write_text(json.dumps({"digest": "folder:dd"}), encoding="utf-8")
    (root / "recording.json").write_text(json.dumps({"schema": 1, "replayFolder": out, "coreDllSha256": {"overlapprobe": "ee"},
                                                     "inputs": {"verified": True, "manifestSha256": "mm", "unchangedAfter": True},
                                                     "identitiesRecomputed": {"ok": True}}), encoding="utf-8")
    return root


def mutate_history(rec: Path, n: int) -> list[str]:
    """Change the first n plain string fields (not clocks or ids) of the first run-log history line; their names."""
    hist = rec / "raw" / "runlog" / "history.jsonl"
    lines = hist.read_text(encoding="utf-8").splitlines()
    doc = json.loads(lines[0])
    keys = sorted(k for k, v in doc.items() if isinstance(v, str) and not RUN_CLOCK.search(k))[:n]
    for k in keys:
        doc[k] = doc[k] + "-changed"
    lines[0] = json.dumps(doc)
    hist.write_text("\n".join(lines) + "\n", encoding="utf-8")
    return keys


def self_test(real: Path | None) -> int:
    failures = []

    def check(name: str, cond: bool):
        print(("ok    " if cond else "FAIL  ") + name)
        if not cond:
            failures.append(name)

    with tempfile.TemporaryDirectory() as t:
        t = Path(t)
        cases = [("synthetic", synthetic(t / "syn"))]
        if real is not None:
            cases.append(("real " + str(real), Path(real)))
        for label, base in cases:
            def copy(tag: str) -> Path:
                dst = t / f"{label.split()[0]}-{tag}"
                shutil.copytree(base, dst)
                return dst

            def state_file(rec: Path, suffix: str) -> Path:
                hits = sorted((rec / "raw" / "replay" / "states").rglob(f"*{suffix}"))
                return hits[-1]
            same = copy("same")
            check(f"{label}: a copy compares equal", compare(base, same, []) == ([], []))
            # the created= rule: another creation time is not a difference, a creation value that is not a time is
            moved = copy("created")
            m = state_file(moved, "meta.ini")
            m.write_bytes(re.sub(rb"created=[^\r\n]*", b"created=2031-01-02T03:04:05.0000000Z", m.read_bytes()))
            check(f"{label}: another created= time compares equal", compare(base, moved, []) == ([], []))
            m.write_bytes(re.sub(rb"created=[^\r\n]*", b"created=2031-01-02T03:04:05Z", m.read_bytes()))
            check(f"{label}: a created= time in another shape differs", len(compare(base, moved, [])[0]) == 1)
            m.write_bytes(re.sub(rb"created=[^\r\n]*", b"created=yesterday", m.read_bytes()))
            check(f"{label}: a created= value that is not a time differs", len(compare(base, moved, [])[0]) == 1)
            # one changed patch byte
            byte = copy("byte")
            e = state_file(byte, ".esp")
            b = bytearray(e.read_bytes()); b[-1] ^= 0x01; e.write_bytes(bytes(b))
            d = compare(base, byte, [])[0]
            check(f"{label}: one changed patch byte trips it ({len(d)} difference)", len(d) == 1 and ".esp" in d[0])
            # a changed ownership marker
            marker = copy("marker")
            m = state_file(marker, "meta.ini")
            raw = m.read_bytes()
            marker_name = b"[SkyWright]" if b"[SkyWright]" in raw else b"[houseCARL]"
            m.write_bytes(raw.replace(marker_name, b"[changed-owner]"))
            d = compare(base, marker, [])[0]
            check(f"{label}: a changed marker trips it", len(d) == 1 and "meta.ini" in d[0])
            # line endings are bytes too
            crlf = copy("crlf")
            m = state_file(crlf, "meta.ini")
            m.write_bytes(m.read_bytes().replace(b"\r\n", b"\n"))
            check(f"{label}: changed line endings trip it", len(compare(base, crlf, [])[0]) == 1)
            # a changed verdict: the check's answer
            verdict = copy("verdict")
            calls = sorted((verdict / "raw" / "replay" / "calls").glob("*check*.txt"))
            c = calls[0]
            text = c.read_text(encoding="utf-8")
            changed = re.sub(r"(dangling(?:\\u0022|\")?\s*:\s*)(\d+)", lambda x: x.group(1) + str(int(x.group(2)) + 1), text, count=1)
            c.write_text(changed, encoding="utf-8")
            d = compare(base, verdict, [])[0]
            check(f"{label}: a changed verdict trips it", changed != text and len(d) == 1 and "check" in d[0])
            # a timing is not a difference
            timing = copy("timing")
            c = sorted((timing / "raw" / "replay" / "calls").glob("*check*.txt"))[0]
            c.write_text(re.sub(r"(render_ms(?:\\u0022|\")?\s*:\s*)\d+", r"\g<1>98765", c.read_text(encoding="utf-8")), encoding="utf-8")
            check(f"{label}: another render_ms compares equal", compare(base, timing, []) == ([], []))
            # a missing file
            missing = copy("missing")
            state_file(missing, ".esp").unlink()
            d = compare(base, missing, [])[0]
            check(f"{label}: a missing file trips it", len(d) == 1 and "(missing)" in d[0])
            # a recording whose own checks failed is refused, not compared
            bad = copy("bad")
            rj = bad / "recording.json"
            doc = json.loads(rj.read_text(encoding="utf-8")); doc["inputs"]["unchangedAfter"] = False
            rj.write_text(json.dumps(doc), encoding="utf-8")
            try:
                compare(base, bad, [])
                check(f"{label}: a recording that failed its own checks is refused", False)
            except Refused:
                check(f"{label}: a recording that failed its own checks is refused", True)
            # an identity changed in the recording trips it
            ident = copy("identity")
            rj = ident / "raw" / "replay" / "replay.json"
            doc = json.loads(rj.read_text(encoding="utf-8")); doc["binder"]["assemblies"][0]["sha256"] = "0" * 64
            rj.write_text(json.dumps(doc), encoding="utf-8")
            check(f"{label}: a changed assembly hash trips it", len(compare(base, ident, [])[0]) == 1)
            # the allow-list: entries are scoped to one baseline head; a reply or run-log item is allowed by field only
            H = "selftest-base"
            asm = compare(base, ident, [])[0][0].split(":")[0]
            d, a = compare(base, ident, parse_allow({"allowed": [{"item": asm, "baseline": H, "why": "test"}]}), H)
            check(f"{label}: an allowed difference is reported as allowed", d == [] and len(a) == 1)
            d, a = compare(base, ident, parse_allow({"allowed": [{"item": asm, "baseline": "another-base", "why": "test"}]}), H)
            check(f"{label}: an entry scoped to another baseline is ignored", len(d) == 1 and a == [])
            try:
                parse_allow({"allowed": [{"item": asm, "why": "test"}]})
                check(f"{label}: an entry with no baseline is refused", False)
            except Refused as r:
                check(f"{label}: an entry with no baseline is refused", "baseline" in str(r) and "\n" not in str(r))
            one, two = copy("hist1"), copy("hist2")
            keys = mutate_history(one, 1)
            mutate_history(two, 2)
            field = [{"item": "runlog.history", "baseline": H, "field": keys[0], "why": "test"}]
            d, a = compare(base, one, parse_allow({"allowed": field}), H)
            check(f"{label}: a field-level entry allows its one differing field ({keys[0]})", d == [] and len(a) == 1)
            d, a = compare(base, two, parse_allow({"allowed": field}), H)
            check(f"{label}: a second differing field inside a field-level item still trips", len(d) == 1 and a == [])
            try:
                parse_allow({"allowed": [{"item": "runlog.history", "baseline": H, "why": "test"}]})
                check(f"{label}: a whole-item entry for an item that is not a single value is refused", False)
            except Refused:
                check(f"{label}: a whole-item entry for an item that is not a single value is refused", True)
        # One stage-3 map scenario, plus controls under that same explicit map.
        old = synthetic(t / "owned-old")
        j = old / "recording.json"
        doc = json.loads(j.read_text()); doc["head"] = "stage3-base"; j.write_text(json.dumps(doc))
        new = t / "owned-new"; shutil.copytree(old, new)
        replay = new / "raw/replay"
        j = replay / "replay.json"; doc = json.loads(j.read_text())
        for c in doc["calls"]:
            if c.get("state"):
                files = {}
                for key, info in c["files"].items():
                    source = replay / "states" / c["name"] / key
                    target = replay / "states" / c["name"] / owned_output_key(key)
                    target.parent.mkdir(parents=True, exist_ok=True)
                    value = source.read_bytes()
                    target.write_bytes(owned_output_meta(value) if source.name == "meta.ini" else value)
                    files[owned_output_key(key)] = info
                    source.unlink()
                c["files"] = files
            else:
                f = replay / c["file"]
                text = canonical_reply(f.read_text(), str(old / "raw/replay"))
                f.write_text(owned_output_reply(text))
        j.write_text(json.dumps(doc))
        def mapped_compare():
            return compare(old, new, [], owned_name_baseline="stage3-base")
        check("owned names: default comparison remains strict", bool(compare(old, new, [])[0]))
        d, named = mapped_compare()
        check("owned names: exact scoped changes compare with named receipts", not d and len(named) >= 3)
        try:
            compare(old, new, [], owned_name_baseline="wrong-head")
            check("owned names: a wrong baseline is refused", False)
        except Refused:
            check("owned names: a wrong baseline is refused", True)
        esp = next((replay / "states").rglob("*.esp"))
        meta = next((replay / "states").rglob("meta.ini"))
        reply = replay / "calls/02-apply.txt"
        for label, f, change in (
            ("patch byte", esp, lambda b: b[:-1] + bytes([b[-1] ^ 1])),
            ("other metadata", meta, lambda b: b.replace(b"size=0", b"size=1")),
            ("marker", meta, lambda b: b.replace(b"[SkyWright]", b"[foreign]")),
            ("line endings", meta, lambda b: b.replace(b"\r\n", b"\n")),
            ("reply bytes", reply, lambda b: b + b"unexpected")):
            raw = f.read_bytes()
            try:
                f.write_bytes(change(raw))
                check("owned names: changed " + label + " still trips", bool(mapped_compare()[0]))
            finally:
                f.write_bytes(raw)
    print(f"{len(failures)} failure(s)")
    return 1 if failures else 0


def main(argv: list[str]) -> int:
    import argparse
    ap = argparse.ArgumentParser(prog="compare.py", description="Compare two tier-2 recordings, or test the comparer.")
    ap.add_argument("recordings", nargs="*", type=Path, help="the two recordings A and B")
    ap.add_argument("--allow", type=Path, default=ALLOW, help="the allow-list file (default tier2/allow.json)")
    ap.add_argument("--baseline-head", help="the head baseline A was recorded at, for a recording that does not name it")
    ap.add_argument("--map-owned-names-from", metavar="HEAD", help="map only recorder output names from A at this exact recorded head")
    ap.add_argument("--self-test", nargs="?", const="", metavar="RECORDING", help="the comparer's own checks, synthetic and on RECORDING when given")
    a = ap.parse_args(argv)
    if a.self_test is not None:
        return self_test(Path(a.self_test) if a.self_test else None)
    if len(a.recordings) != 2:
        print("compare.py needs two recordings, A and B (or --self-test).", file=sys.stderr)
        return 2
    try:
        allow = load_allow(a.allow)
        head = a.baseline_head or baseline_head_of(a.recordings[0])
        if head is None and allow:
            raise Refused(f"{a.recordings[0]} does not name the head it was recorded at, so no allow entry can be matched to it; pass --baseline-head.")
        diff, allowed = compare(a.recordings[0], a.recordings[1], allow, head, a.map_owned_names_from)
    except Refused as r:
        print(str(r), file=sys.stderr)
        return 2
    for line in allowed:
        print("allowed  " + line)
    for line in diff:
        print("DIFFERS  " + line)
    ignored = sum(1 for e in allow if e["baseline"] != head)
    print(f"{len(diff)} difference(s), {len(allowed)} allowed (baseline {head}; {ignored} allow entr{'y' if ignored == 1 else 'ies'} for other baselines ignored)")
    return 1 if diff else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
