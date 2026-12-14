"""Score matched motionprobe trials without changing production defaults.

Choose on training families alone. A held-out failure rejects the selected
candidate, without searching the holdout for a replacement.
"""
from collections import Counter, defaultdict
import argparse
import json
import math
from pathlib import Path
from statistics import median
import sys


def key(setting):
    return setting["search"], setting["delta"], setting["budget"]


def summarize(rows):
    header, *body, footer = rows
    if (header["kind"] != "plan" or header.get("validate") or
            footer["kind"] != "end" or footer["errors"] or header["repeats"] < 1):
        raise ValueError("A complete error-free timed run is required")
    subjects, families = {}, {}
    settings = {key(s): s for s in header["settings"]}
    trials = defaultdict(dict)
    if len(settings) != len(header["settings"]) or not settings:
        raise ValueError("Invalid or duplicate settings")
    for row in body:
        name = row["id"]
        if row["kind"] == "subject":
            if name in subjects or row["split"] not in {"train", "holdout"}:
                raise ValueError(f"Invalid subject {name}")
            if families.setdefault(row["family"], row["split"]) != row["split"]:
                raise ValueError("Training/holdout family leakage")
            targets = {t["id"]: t for t in row["targets"]}
            if not targets or len(targets) != len(row["targets"]):
                raise ValueError("Invalid target list")
            subjects[name] = row["split"], targets
        elif row["kind"] == "trial":
            k = key(row["setting"])
            i = row["repeat"]
            if (name not in subjects or k not in settings or not 0 <= i < header["repeats"] or
                    i in trials[k, name] or row["ms"] < 0 or not math.isfinite(row["ms"])):
                raise ValueError(f"Invalid trial {name} {k} {i}")
            actual = {r["id"] for r in row["results"]}
            if actual != set(subjects[name][1]) or len(actual) != len(row["results"]):
                raise ValueError(f"Unmatched targets in {name}")
            trials[k, name][i] = row
        else:
            raise ValueError(f"Unexpected row {row['kind']}")
    if len(subjects) != header["subjects"] or sum(len(t) for _, t in subjects.values()) != header["cases"]:
        raise ValueError("Missing cases")
    if any(len(trials[k, name]) != header["repeats"] for k in settings for name in subjects):
        raise ValueError("Incomplete grid")

    # Screening only eliminates a measurement at a separated pose. It must
    # preserve the ordinary adaptive search path and every witness measurement.
    def payloads(row):
        return {r["id"]: {k: v for k, v in r["answer"].items() if k != "stats"} for r in row["results"]}

    checked = 0
    for k in settings:
        adaptive = ("adaptive", k[1], k[2])
        if k[0] != "screened" or adaptive not in settings:
            continue
        for name in subjects:
            for i, trial in trials[k, name].items():
                if payloads(trial) != payloads(trials[adaptive, name][i]):
                    raise ValueError(f"Screening changed an adaptive result for {name} at budget {k[2]}, repeat {i}")
                checked += len(trial["results"])

    def score(k, split):
        counts = Counter()
        issues, unlabelled = [], []
        total = 0
        allocations = 0
        times = [0.] * header["repeats"]
        for name, (group, targets) in subjects.items():
            if group != split:
                continue
            observations = defaultdict(set)
            runs = trials[k, name]
            total += median(r["ms"] for r in runs.values())
            allocations += median(r["allocated"] for r in runs.values())
            for i, row in runs.items():
                times[i] += row["ms"]
                for result in row["results"]:
                    answer = result["answer"]
                    decision = answer["decision"]
                    observations[result["id"]].add(decision)
                    counts["hits"] += int(result["hit"])
                    if not result["hit"]:
                        stats = answer.get("stats") or {}
                        counts["endpointClears"] += stats.get("endpointClears", 0)
                        counts["eligibleIntervals"] += stats.get("eligibleIntervals", 0)
                        counts["fallbackClips"] += stats.get("fallbackClips", 0)
                        counts["screenedPoses"] += stats.get("screenedPoses", 0)
            for target, expected in targets.items():
                known = expected.get("expected")
                actual = observations[target]
                decision = next(iter(actual)) if len(actual) == 1 else "inconsistent"
                counts["cases"] += 1
                counts[decision] += 1
                item = dict(subject=name, target=target, expected=known, observed=sorted(actual))
                if known not in ("witness", "never"):
                    unlabelled.append(item)
                    continue
                counts["labelled"] += 1
                counts["positive" if known == "witness" else "negative"] += 1
                if decision != known:
                    if decision == "never":
                        counts["missed"] += 1
                    elif decision == "witness":
                        counts["falseAlarm"] += 1
                    else:
                        counts["lostDecision"] += 1
                    issues.append(item)
        return dict(ms=total, repeatMs=times, allocated=allocations, counts=dict(counts),
                    passed=bool(counts["positive"] and counts["negative"] and not issues),
                    regressions=issues, unlabelled=unlabelled)

    scores = [dict(setting=s, train=score(k, "train"), holdout=score(k, "holdout")) for k, s in settings.items()]
    # The first disk-backed pass may be cold or partially warm. Never choose a
    # geometry configuration based on cache-hit latency.
    eligible = [r for r in scores if r["train"]["passed"] and not header["disk"]]
    fastest = min(eligible, key=lambda r: r["train"]["ms"], default=None)
    coarse = {}
    for method in ("sampled", "adaptive", "bisection", "screened"):
        passing = [r for r in eligible if r["setting"]["search"] == method]
        if passing:
            choice = min(passing, key=lambda r: (-r["setting"]["delta"], r["setting"]["budget"]))
            coarse[method] = dict(setting=choice["setting"], holdoutPassed=choice["holdout"]["passed"])
    # Door controls and placed assets can have opposite speed rankings. Compare
    # the frozen candidate to the predeclared baseline on each split. Preserve
    # coverage improvements in the report even if they cost additional time.
    reference = next((s for s in scores if key(s["setting"]) == ("sampled", .5, 4096)), None)
    speed = None
    if reference and fastest:
        speed = {split: dict(candidateMs=fastest[split]["ms"], baselineMs=reference[split]["ms"],
                             passed=fastest[split]["ms"] <= reference[split]["ms"])
                 for split in ("train", "holdout")}
    accurate = bool(fastest and fastest["holdout"]["passed"])
    accepted = accurate and speed is not None and all(v["passed"] for v in speed.values())
    return dict(plan=header, cache=footer.get("cache"), scores=scores, coarsestOnTraining=coarse,
                fastestOnTraining=fastest["setting"] if fastest else None,
                holdoutPassed=accurate, speedCheck=speed, screenedComparisons=checked,
                selected=fastest["setting"] if accepted else None)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("log", type=Path)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "scripts"))
    from runlog import Run
    with Run("motion-tune") as run:
        run.feature("input_bytes", args.log.stat().st_size, "bytes")
        score_log(args)


def score_log(args):
    result = summarize([json.loads(s) for s in args.log.read_text(encoding="utf-8-sig").splitlines()])
    with args.out.open("x", encoding="utf-8") as f:
        json.dump(result, f, indent=2, allow_nan=False)
        f.write("\n")
    print("method       delta  budget   train ms  held ms  train errors  held errors   cache hits")
    for score in result["scores"]:
        method, delta, budget = key(score["setting"])
        a, b = score["train"], score["holdout"]
        hits = a["counts"].get("hits", 0) + b["counts"].get("hits", 0)
        print(f"{method:12} {delta:5}  {budget:6}  {a['ms']:9.2f} {b['ms']:8.2f}"
              f" {len(a['regressions']):13} {len(b['regressions']):12} {hits:12}")
    print("Training choice", result["fastestOnTraining"])
    print("Passed holdout accuracy", result["holdoutPassed"])
    print("Speed against sampled 0.5 / 4096", result["speedCheck"])
    print("Selected", result["selected"])
    print("Coarsest observed on training", result["coarsestOnTraining"])


if __name__ == "__main__":
    main()
