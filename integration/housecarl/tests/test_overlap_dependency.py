"""One crossing through real plugin files, the overlap probe, sweep receipts and both readers."""
from pathlib import Path
import json
import copy
import hashlib
import shutil
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "_geometry-harness"))
import buildlayout
import test_evalreport_prediction as T

CHECK = T.OVERLAP
A, B = "OcA.esp", "OcB.esp"
PATCH, BAD = "OcMover.esp", "OcSeen.esp"


def read(path):
    return path.read_text(encoding="utf-8-sig")


def load(path):
    return json.loads(read(path))


def write(path, doc):
    path.write_text(json.dumps(doc), encoding="utf-8")


def run(root, name, program, *args, expected=(0,)):
    cmd = [str(buildlayout.program(program)), *map(str, args)]
    result = subprocess.run(cmd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                            text=True, encoding="utf-8", errors="replace", timeout=150)
    (root / (name + ".log")).write_text(str(cmd) + "\n" + result.stdout, encoding="utf-8")
    assert result.returncode in expected, (cmd, result.returncode, result.stdout[-1500:])
    return result.stdout


def fixture(root):
    run(root, "fixture", "overlapprobe", "--write-overlap-dependency-fixture", root)
    inst, game = root / "ovc", root / "game"
    (game / "Data").mkdir(parents=True)
    (inst / "overwrite").mkdir()
    profile = inst / "profiles" / "P"
    profile.mkdir(parents=True)
    names = [T.BASE, A, B]
    mods = ["Skyrim"]
    for name in names + [PATCH, BAD]:
        shutil.copyfile(inst / name, inst / "mods" / "Skyrim" / name)
    (profile / "modlist.txt").write_text("+Skyrim\n")
    (profile / "plugins.txt").write_text("".join("*" + name + "\n" for name in names))
    (profile / "loadorder.txt").write_text("\n".join(names))
    target = ["--instance", inst, "--game", game, "--profile", "P"]
    candidates = root / "candidates"
    candidates.mkdir()
    base = root / "baseline.json"
    emits, logs = {}, {}
    setups = {"00-baseline": names, "01": [T.BASE, A], "02": [T.BASE, B], "03": [T.BASE],
              "04": names + [PATCH], "05": names + [BAD], "06": names}
    for key, order in setups.items():
        order_file = (candidates if key < "04" else root) / f"candidate-{key}.json"
        write(order_file, dict(SchemaVersion=1, BaseProfile="P", Name=key, Plugins=order, Mods=mods, Changes=[]))
        out = base if key == "00-baseline" else root / (key + ".json")
        run(root, key, "overlapprobe", *target, "--order", order_file, "--emit", out,
            *([] if out == base else ["--base", base]))
        emits[key] = load(out)
        if out != base:
            logs[key] = run(root, key + "-diff", "conflictdiff", base, out)
    return emits, logs, target


def controller(root, cfg, target):
    # Use the shipped registry and its prerequisite. No fake probe command.
    targets = [dict(name=p["Name"], provider=p["Provider"], sha256=p["Sha256"],
                    footprint=dict(recordTypes={"REFR": dict(new=1, override=0, className="PlacedObject")},
                                   placed=dict(total=1, interior=1, exterior=0), masters=[T.BASE]))
               for p in cfg["Plugins"] if p["Name"] in (A, B)]
    write(root / "scope.json", dict(schemaVersion=1, probe="scopeprobe", complete=True,
                                   configuration=cfg, targets=targets, walkFailures=[], unmeasured=[]))
    directory = root / "run"
    run(root, "plan", "runcontrol", "plan", "--registry", ROOT / "data/check-registry.json",
        "--select", CHECK, "--scope", root / "scope.json",
        "--candidates", root / "candidates", "--out", directory, "--harness", buildlayout.root(), *target)
    for verb in ("run", "finalize", "bundle"):
        run(root, verb, "runcontrol", verb, "--run", directory, expected=(0, 1, 2))
    return directory


def read_bundle(directory):
    bundle = directory / "bundle"
    pr = T.priorities()
    settings = dict(mode="concise", layout="normal", maxPages=8, declaredPatches=[], rowsPerGroup=3,
                    figuresPerFinding=1, page=pr["page"], reel=pr["reel"])
    complete = load(bundle / "disposition.json")["evaluation"]["complete"]
    plan = T.R.compile_plan(bundle, {"bundle": {"complete": complete}}, settings, pr, str(bundle))
    view = T.R.effective_view(plan, 3, 1, pr, "normal")
    output = T.R.render_all(plan, view, directory.parent / "render", "")
    reader = T.reader(plan)
    write(directory.parent / "reader.json", reader)
    for name in ("report.md", "report.html"):
        (directory.parent / name).write_text(output[name], encoding="utf-8")
        assert "It appears only when the evaluated mods are loaded together" in output[name]
    print("compiled", reader["prediction"]["verdict"], flush=True)
    assert reader["prediction"]["items"][0]["attribution"] == "needs-both"
    assert not reader["validation"]["hits"]
    assert T.R.Bundle(bundle).overlap_dependencies("candidate-01")
    assert not T.R.Bundle(bundle).overlap_dependencies("candidate-03")
    # Accepted evidence is local to a single, intact bundle. Never change the original.
    for bad in ("plan", "ledger", "receipt", "emit", "integrity", "omission"):
        b = T.R.Bundle(bundle)
        aid = "candidate-01"
        if bad == "plan":
            next(a for a in b.plan["arms"] if a["armId"] == aid)["requested"]["plugins"].reverse()
        elif bad == "omission":
            b.receipt_by_key[CHECK, aid, "diff"]["overlapDependencies"]["omitted"] = A
        elif bad == "ledger":
            b.ledger["entries"][f"{CHECK}__{aid}__diff"]["status"] = "failed"
        elif bad == "receipt":
            b.receipt_by_key[CHECK, aid, "arm"]["validation"]["accepted"] = False
        elif bad == "emit":
            b.by_path[b.output_emit_path(CHECK, aid, "arm")]["sha256"] = "1" * 64
        else:
            b.disposition["evaluation"]["integrity"]["ok"] = False
        assert not b.overlap_dependencies(aid), bad
        print("PASS reader rejects", bad)
    altered = directory.parent / "stale-bundle"
    shutil.copytree(bundle, altered)
    b = T.R.Bundle(altered)
    with (altered / b.output_emit_path(CHECK, aid, "arm")).open("ab") as out:
        out.write(b" ")
    assert not b.overlap_dependencies(aid)
    print("PASS stale bytes")


def mutated_emits(root, emits, check):
    # Re-pin deliberately edited baselines so each test reaches the check it names.
    def reject(name, change, *, stale=False, exits=(0,)):
        before, after = copy.deepcopy(emits["00-baseline"]), copy.deepcopy(emits["01"])
        x, y = root / (name + "-base.json"), root / (name + "-arm.json")
        change(before, after)
        write(x, before)
        if not stale:
            after["Predicates"][0]["OverlapEvidence"]["BaseSha256"] = hashlib.sha256(x.read_bytes()).hexdigest()
        write(y, after)
        log = run(root, name, "conflictdiff", x, y, expected=exits)
        check(name, "overlap dependencies" not in log and "repaired 1 -" not in log)

    def obj(d):
        return d["Conflicts"][0]["Necessary"][0]

    def proof(d):
        return d["Predicates"][0]["OverlapEvidence"]

    reject("legacy", lambda _, a: a["Predicates"][0].pop("OverlapEvidence"), stale=True)
    reject("stale", lambda b, _: b.update(GeneratedUtc="older"), stale=True)
    reject("unknown-version", lambda _, a: proof(a).update(Version=2))
    reject("wrong-setup", lambda _, a: proof(a).update(Configuration="0" * 64))
    reject("wrong-state", lambda _, a: proof(a).update(State="another"))
    reject("wrong-scope", lambda _, a: proof(a).update(Population="different"))
    reject("missing-origin", lambda b, _: obj(b).pop("PlacementOrigin"))
    reject("injection", lambda b, _: obj(b)["PlacementOrigin"].update(Plugin=A))
    reject("wrong-origin", lambda b, _: obj(b)["PlacementOrigin"].update(Sha256="1" * 64))
    reject("wrong-reference", lambda _, a: proof(a)["First"].update(Reference="000802:" + B))
    reject("duplicate", lambda _, a: a["Predicates"].append(copy.deepcopy(a["Predicates"][0])))
    reject("unknown-header", lambda _, a: a["Configuration"]["Plugins"][1].update(MastersRead=False))
    reject("unloaded-master", lambda _, a: a["Configuration"]["Plugins"][1]["Masters"].append(B))
    reject("wrong-plugin-bytes", lambda _, a: a["Configuration"]["Plugins"][1].update(Sha256="3" * 64))
    reject("retained-unreadable", lambda _, a: proof(a)["Second"].update(Reason="geometry-unavailable"))
    reject("identity", lambda _, a: a.update(State="different"), exits=(3,))
    reject("policy", lambda _, a: a.update(MeasurementPolicy="different"), exits=(3,))
    reject("coverage", lambda _, a: a["Coverage"][0]["Unjudgeable"].update(UnreadablePlugin=1))
    reject("missing-coverage", lambda _, a: a["Coverage"][0]["Unjudgeable"].pop("UnreadablePlugin"))


def patch_reader_cases(root, check):
    """#37 G1/G2. Re-read the same pair in each setup. Cause and patch effect are independent."""
    a, b, base = T.MOD_A, T.MOD_B, T.BASE
    patch1, patch2 = "FirstFix.esp", "SecondFix.esp"
    order = [base, a, b]
    row = T.row("OVERLAP", a, b, "000801:" + base, other="000802:" + base)
    masters = {patch1: [base, a, b], patch2: [base, a, b]}

    def render(label, variants, predicates, targets, patches=(), listed=()):
        arms = [T.arm("baseline", order, kind="baseline")] + [T.arm(k, v) for k, v in variants.items()]
        results = {(CHECK, k): [row] if k in listed or k == "baseline" else [] for k in ["baseline", *variants]}
        ps = {(CHECK, k): [T.overlap_measurement(row, v)] if v else []
              for k, v in predicates.items() if v != "missing"}
        plan, md, html = T.compile_and_render(arms, results, targets, patches=patches, predicates=ps, masters=masters)
        reader = T.reader(plan)
        write(root / (label + ".json"), reader)
        for ext, doc in (("md", md), ("html", html)):
            (root / (label + "." + ext)).write_text(doc, encoding="utf-8")
        return reader["prediction"], reader["validation"], (md, html)

    both = {"only-a": [base, a], "only-b": [base, b], "neither": [base],
            "patched": [*order, patch1, patch2], "first": [*order, patch1], "second": [*order, patch2]}
    for value, expected in (("Unmeasured", "unknown"), ("missing", "unknown"), (None, "unknown"),
                            ("Holds", "left"), ("listed", "left"), ("Gone", "hits")):
        label = "alone-" + str(value)
        ps = dict.fromkeys(both, "Gone")
        ps["first"] = "missing" if value == "listed" else value
        ps["second"] = "Holds"
        pred, val, docs = render(label, both, ps, [a, b], [patch1, patch2], ["first"] if value == "listed" else [])
        def tally(p):
            return val["alone"][p]["byItem"][0]
        check(label + " first", tally(patch1) == dict(hits=int(expected == "hits"),
                                                      left=int(expected == "left"), unknown=int(expected == "unknown")))
        check(label + " second and joint", tally(patch2) == dict(hits=0, left=1, unknown=0) and val["hits"] == 1)
        advice = next(s for s in pred["whatToDo"] if patch1 in s)
        check(label + " advice", all(advice in doc for doc in docs) and ("Use " + patch1 in advice) == (expected == "hits")
              and ("could not be measured" in advice) == (expected == "unknown"))

    # The joint result cannot tell which patch fixed the pair.
    joint = {k: v for k, v in both.items() if k != "first"}
    pred, val, docs = render("joint-only", joint, dict.fromkeys(joint, "Gone"), [a, b], [patch1, patch2])
    check("joint measurement stays joint", val["hits"] == 1 and all("Use " + patch1 not in doc for doc in docs))

    # Evaluating one target also removed its companion. There is no proof of which caused the original clash.
    for state, result in (("Gone", "resolved"), ("Holds", "left"), ("Unmeasured", "cannot-tell"),
                          ("missing", "cannot-tell"), (None, "cannot-tell")):
        label = "uncertain-" + str(state)
        pred, val, docs = render(label, {"neither": [base], "patched": [*order, patch1]},
                                 {"patched": state}, [a], [patch1])
        item, = pred["record"]
        check(label + " uncertainty", item["attribution"] == "uncertain-origin" and not pred["verdictCounts"]
              and not item.get("comparisonMeasured") and all("This clash was absent" not in doc for doc in docs))
        check(label + " credit", item.get("withPatch") == result and val["hits"] == int(state == "Gone")
              and val["open"] == int(state == "Holds") and val["byItem"][0]["cannotTell"] == int(result == "cannot-tell"))
        phrase = {"resolved": "resolved 1", "left": "left 1", "cannot-tell": "cannot tell 1"}[result]
        check(label + " outcomes", any(phrase in line for line in pred["withPatchLines"])
              and all(phrase in doc and "The cause remains uncertain" in doc and "Use " + patch1 not in doc
                      for doc in docs))

    # Same plugins, two different reasons for uncertainty. Each item must tally its own row exactly once.
    second = T.row("OVERLAP", a, b, "000823:" + base, other="000824:" + base)
    arms = [T.arm("baseline", order, kind="baseline"), T.arm("neither", [base]),
            T.arm("patched", [*order, patch1])]
    ps = {(CHECK, "neither"): [T.overlap_measurement(row, "Gone"), T.overlap_measurement(second, "Unmeasured")],
          (CHECK, "patched"): [T.overlap_measurement(row, "Holds"), T.overlap_measurement(second, "Gone")]}
    rs = {(CHECK, "baseline"): [row, second], (CHECK, "neither"): [], (CHECK, "patched"): []}
    plan, md, html = T.compile_and_render(arms, rs, [a], patches=[patch1], predicates=ps, masters=masters)
    val = T.reader(plan)["validation"]
    check("independent reasons", val["hits"] == val["open"] == 1 and
          sorted((x["hits"], x["open"]) for x in val["byItem"]) == [(0, 1), (1, 0)])
    check("no recommendation from uncertain repairs", all("Use " + patch1 not in doc for doc in (md, html)))

    row = T.row("OVERLAP", base, b, "000811:" + base, other="000812:" + base)
    for state in ("missing", "Unmeasured", "Gone"):
        label = "partner-" + state
        pred, _, docs = render(label, {"only-b": [base, b], "only-a": [base, a]}, {"only-a": state},
                               [a], listed=["only-b"])
        check(label, pred["record"][0]["admission"] == ("partnerAlone" if state == "Gone" else "alreadyPresent"))


def exercise(root):
    emits, logs, target = fixture(root)
    failures = []

    def check(label, ok):
        print("PASS" if ok else "FAIL", label, flush=True)
        if not ok:
            failures.append(label)

    baseline = emits["00-baseline"]
    row, = baseline["Conflicts"]
    check("crossing", row["Necessary"][0]["Physical"] == "Holds")
    for key, state in (("01", "Unmeasured"), ("02", "Unmeasured"), ("03", "Unmeasured"),
                       ("04", "Gone"), ("05", "Unmeasured"), ("06", "Holds")):
        pred, = emits[key]["Predicates"]
        check("physical " + key, pred["Physical"] == state)
        check("only actual patch repairs " + key, ("repaired 1 -" in logs[key]) == (key == "04"))
    for key in ("01", "02"):
        check("producer reasons " + key, "OverlapEvidence" in emits[key]["Predicates"][0])
        check("comparison dependency " + key, "overlap dependencies" in logs[key])
    check("no dependency credit for other setups", all("overlap dependencies" not in logs[k]
                                                       for k in ("03", "04", "05", "06")))
    check("mesh reason", "geometry-unavailable" in json.dumps(emits["05"]["Predicates"]))
    results = {(CHECK, arm["armId"]): [] for arm in T.four_arms()}
    results[CHECK, "baseline"] = [T.row("OVERLAP", T.MOD_A, T.MOD_B, "000901:" + T.MOD_B, other="000901:" + T.MOD_A)]
    pred = dict(Kind="OVERLAP", A=T.MOD_A, B=T.MOD_B, FormKey="000901:" + T.MOD_B,
                Other="000901:" + T.MOD_A, Physical="Unmeasured", Detail="a ref is not placed in this order")
    for label in ("legacy", "mesh", "no predicate", "no receipt"):
        if label == "mesh":
            pred["Detail"] = "a ref's strict decoded render geometry is unavailable"
        if label == "no receipt":
            pred["OverlapEvidence"] = emits["01"]["Predicates"][0]["OverlapEvidence"]
        ps = {} if label == "no predicate" else {(CHECK, "plus-a"): [pred]}
        plan, md, html = T.compile_and_render(T.four_arms(), results, [T.MOD_A, T.MOD_B], predicates=ps)
        check(label + " remains unknown", T.reader(plan)["prediction"]["items"][0]["attribution"] == "uncertain-origin")
        check(label + " no credit", not T.reader(plan)["validation"]["hits"])
        check(label + " no both claim", all("only when the evaluated mods are loaded together" not in text
                                           for text in (md, html)))

    # One isolated measured comparison can admit the pair, but it cannot answer the other mod's question.
    row = results[CHECK, "baseline"][0]
    ps = {(CHECK, "plus-a"): [pred], (CHECK, "plus-b"): [T.overlap_measurement(row, "Gone")]}
    plan, _, _ = T.compile_and_render(T.four_arms(), results, [T.MOD_A, T.MOD_B], predicates=ps)
    check("one answer is insufficient", T.reader(plan)["prediction"]["items"][0]["attribution"] == "not-separable")

    # Even a declared patch must actually measure a repair. A missing list or unverified reason never suffices.
    for value in (None, "Unmeasured", "Gone", "Holds"):
        pair = T.row("OVERLAP", T.MOD_A, T.MOD_B, "000901:" + T.BASE, other="000902:" + T.BASE)
        patch = T.arm("with-patch", [T.BASE, T.OTHER, T.MOD_A, T.MOD_B, T.PATCH])
        rs = {**results, (CHECK, "baseline"): [pair], (CHECK, "with-patch"): []}
        ps = {(CHECK, arm): [T.overlap_measurement(pair, "Gone")] for arm in ("plus-a", "plus-b", "dependency-only")}
        if value:
            ps[CHECK, "with-patch"] = [T.overlap_measurement(pair, value)]
        plan, _, _ = T.compile_and_render(T.four_arms() + [patch], rs, [T.MOD_A, T.MOD_B],
                                         patches=[T.PATCH], predicates=ps)
        check("patch " + str(value), T.reader(plan)["validation"]["hits"] == int(value == "Gone"))
    patch_reader_cases(root, check)
    directory = controller(root, baseline["Configuration"], target)
    diffs = [load(p) for p in (directory / "receipts").glob("*__diff.json")]
    check("three real diff receipts", len(diffs) == 3)
    check("two exact dependencies", sum(bool(d.get("overlapDependencies")) for d in diffs) == 2)
    check("geometry remains unassessed", all(d["result"]["detector"] == "inconclusive" for d in diffs))
    check("status distinguishes omission from unmeasured", read(directory / "STATUS.md").count("1 pair depends on") == 2)
    mutated_emits(root, emits, check)
    read_bundle(directory)
    assert not failures, failures


if __name__ == "__main__":
    if len(sys.argv) == 2:
        location = Path(sys.argv[1])
        location.mkdir()
        exercise(location)
    else:
        with tempfile.TemporaryDirectory() as tmp:
            exercise(Path(tmp))
