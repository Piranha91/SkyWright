"""Codex Q31: the pair's order is not called free when a header it rests on was not read (C2750-C2753).

    python tests/test_order_headers.py [--harness DIR]

bundleenrich.pair_headers and order_choice, which the module's order-variant enrichment (recordenrich), its report's
load-order fact (evalreport) and the order-geometry enrichment answer with, on a made-up bundle whose emit records the
header facts. runcontrol's order step runs the same cases (SelfTestOrderHeaders.cs, `runcontrol --names-self-test`).

    C2750  A.esp's header recorded as not read
    C2751  a master in A.esp's chain, M.esp, recorded as not read
    C2752  an older record: A.esp with no masters, no flags and no read mark
    C2753  control: every header read, or an older record showing a read header, is still free
    C2754  Q39: an older record in A.esp's chain, M.esp with no masters, no flags and no read mark
    C2755  Q39: A.esp lists M.esp, M.esp lists B.esp, every header read: not called free
    C2756  Q39: A.esp lists M.esp, M.esp lists N.esp, N.esp lists B.esp, every header read: not called free
    C2757  Q39 control: A.esp lists M.esp, M.esp lists N.esp, which reaches no B.esp, every header read: still free

Exit 0: every case passed; 1: a case failed.
"""
from __future__ import annotations

import argparse
import json
import sys
import tempfile
from pathlib import Path

ap = argparse.ArgumentParser()
ap.add_argument("--harness", default=str(Path(__file__).resolve().parents[1]))
a = ap.parse_args()
sys.path.insert(0, str(Path(a.harness).resolve()))
import bundleenrich  # noqa: E402

failed = 0
PAIR = ["A.esp", "B.esp"]
PLAN = {"targets": [{"name": "A.esp"}, {"name": "B.esp"}],
        "arms": [{"armId": "c1", "requested": {"plugins": [{"name": "M.esp", "sha256": "mm"}, {"name": "A.esp", "sha256": "aa"},
                                                           {"name": "B.esp", "sha256": "bb"}, {"name": "N.esp", "sha256": "nn"}]}}]}


def check(name: str, ok: bool, detail: str) -> None:
    global failed
    print(("ok   " if ok else "FAIL ") + name + ("" if ok else f": {detail}"))
    failed += 0 if ok else 1


def row(name, sha, masters, read, flag=False):
    r = {"Name": name, "Sha256": sha, "Masters": masters, "MasterFlag": flag, "LightFlag": False}
    if read is not None:
        r["MastersRead"] = read
    return r


def choice(*rows):
    with tempfile.TemporaryDirectory() as t:
        d = Path(t)
        (d / "evidence").mkdir()
        manifest = {"plan": "plan.json", "evidence": [{"kind": "emit", "path": "evidence/e.json", "armId": "c1"}]}
        (d / "manifest.json").write_text(json.dumps(manifest), encoding="utf-8")
        (d / "plan.json").write_text(json.dumps(PLAN), encoding="utf-8")
        (d / "evidence" / "e.json").write_text(json.dumps({"Configuration": {"Plugins": list(rows)}}), encoding="utf-8")
        return bundleenrich.order_choice(PAIR, bundleenrich.pair_headers(d, manifest, PLAN, PAIR))


def unread(ch, plugin, want):
    """RO1-2: the sentence, word for word."""
    return ch.get("forced") is None and ch.get("missing") == [want] and ch.get("unread") == plugin


def could_not_read(plugin):
    """A header the scan recorded as not read: scanning again alone does not help."""
    return (f"the header of {plugin} could not be read, so SkyWright cannot tell whether the order of A.esp and B.esp is "
            f"a choice; check that {plugin} is a plugin and readable, then scan again")


ch = choice(row("M.esp", "mm", [], True), row("A.esp", "aa", [], False), row("B.esp", "bb", [], True))
check("C2750 A.esp's header recorded as not read: not called free", unread(ch, "A.esp", could_not_read("A.esp")), f"{ch}")
ch = choice(row("M.esp", "mm", [], False), row("A.esp", "aa", ["M.esp"], True), row("B.esp", "bb", [], True))
check("C2751 a master in the chain, M.esp, recorded as not read: not called free", unread(ch, "M.esp", could_not_read("M.esp")),
      f"{ch}")
ch = choice(row("M.esp", "mm", [], None, flag=True), row("A.esp", "aa", [], None), row("B.esp", "bb", ["M.esp"], None))
check("C2752 an older record, A.esp with no masters, no flags and no read mark: not called free",
      unread(ch, "A.esp", "this scan did not record whether the header of A.esp was read, so SkyWright cannot tell whether "
                          "the order of A.esp and B.esp is a choice; scan again to settle it"), f"{ch}")
free = [choice(row("M.esp", "mm", [], True), row("A.esp", "aa", ["M.esp"], True), row("B.esp", "bb", [], True)),
        choice(row("M.esp", "mm", [], None, flag=True), row("A.esp", "aa", ["M.esp"], None), row("B.esp", "bb", ["M.esp"], None))]
want_free = {"pair": PAIR, "forced": False, "rule": "free (both non-master)", "loadsFirst": None, "missing": []}
check("C2753 control: every header read, or an older record showing a read header, is still free",
      all(c == want_free for c in free), f"{free}")
# Codex Q39: A lists M, M's older record shows nothing (no list, no flag, no mark) and no file is at hand: M may itself
# require B, so the pair is judged by the same rule as a pair record and the order is not called free
ch = choice(row("M.esp", "mm", [], None), row("A.esp", "aa", ["M.esp"], True), row("B.esp", "bb", [], True))
check("C2754 an older record in the chain, M.esp with no masters, no flags and no read mark: not called free",
      unread(ch, "M.esp", "this scan did not record whether the header of M.esp was read, so SkyWright cannot tell "
                          "whether the order of A.esp and B.esp is a choice; scan again to settle it"), f"{ch}")
# Codex Q39: one of the pair requires the other through a master; the rule reads only the pair's direct lists, so the
# order is not called free: the answer is unknown, naming the master the order may be forced through
through_m = {"pair": PAIR, "forced": None, "rule": None, "loadsFirst": None,
             "missing": ["A.esp lists M.esp as a master, which needs B.esp, so the order may be forced through M.esp"]}
ch = choice(row("M.esp", "mm", ["B.esp"], True), row("A.esp", "aa", ["M.esp"], True), row("B.esp", "bb", [], True))
check("C2755 A.esp lists M.esp, M.esp lists B.esp, every header read: not called free", ch == through_m, f"{ch}")
ch = choice(row("M.esp", "mm", ["N.esp"], True), row("A.esp", "aa", ["M.esp"], True), row("B.esp", "bb", [], True),
            row("N.esp", "nn", ["B.esp"], True))
check("C2756 A.esp lists M.esp, M.esp lists N.esp, N.esp lists B.esp, every header read: not called free",
      ch == through_m, f"{ch}")
ch = choice(row("M.esp", "mm", ["N.esp"], True), row("A.esp", "aa", ["M.esp"], True), row("B.esp", "bb", [], True),
            row("N.esp", "nn", [], True))
check("C2757 control: A.esp lists M.esp, M.esp lists N.esp, which reaches no B.esp, every header read: still free",
      ch == want_free, f"{ch}")

print(f"{'all passed' if not failed else f'{failed} failed'}")
sys.exit(1 if failed else 0)
