"""Run under a machine hold. Every cache phase runs in a new process.

The caller supplies local assets and a new output folder. Each phase is kept
even on a later failure. No installed files are touched.
"""
import argparse
import json
import os
from pathlib import Path
import subprocess
import sys
import time

from motion_tune import summarize

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "scripts"))
from runlog import Run, no_window


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def write(path, value):
    with path.open("x", encoding="utf-8") as stream:
        json.dump(value, stream, indent=2, allow_nan=False)
        stream.write("\n")


def invoke(args, phase, verb, target, disk=None):
    ext = ".jsonl" if verb == "compare" else ".json"
    output = args.out / (phase + ext)
    command = [args.probe, "--loose-root", args.loose_root]
    for archive in args.archive:
        command.extend(["--archive", archive])
    if disk is not None:
        command.extend(["--motion-cache", disk])
    else:
        command.append("--no-motion-cache")
    command.extend([verb, target, "--out", output])
    print("Starting", phase, target, flush=True)
    env = {**os.environ, "SKYWRIGHT_SESSION_ID": args.run.record["sessionId"] or args.run.run_id}
    start = time.perf_counter()
    code = subprocess.run(command, env=env, creationflags=no_window()).returncode
    seconds = time.perf_counter() - start
    with (args.out / "processes.jsonl").open("a", encoding="utf-8") as log:
        print(json.dumps(dict(phase=phase, target=str(target), seconds=seconds, exit=code)), file=log)
    if code != 0:
        raise RuntimeError(f"{phase} exited {code}, inspect {output}")
    args.run.advance()
    print(f"Finished {phase} in {seconds:.3f} s including startup and archive indexing", flush=True)
    return output


def contact(args):
    def run(name, target, disk=None):
        log = invoke(args, name, "compare", target, disk)
        rows = [json.loads(s) for s in log.read_text(encoding="utf-8-sig").splitlines()]
        summary = summarize(rows)
        write(args.out / f"{name}-scores.json", summary)
        return rows, summary

    rows, report = run("grid", args.plan)
    print("Fastest training setting", report["fastestOnTraining"], "holdout accuracy", report["holdoutPassed"],
          "selected after speed checks", report["selected"], flush=True)
    # Compare baseline and the frozen training choice, even if the holdout rejected
    # that choice. Cache correctness is independent of geometric accuracy.
    plan = read(args.plan)
    baseline = dict(search="sampled", delta=.5, budget=4096)
    settings = [baseline] if baseline in plan["settings"] else [plan["settings"][0]]
    choice = report["fastestOnTraining"]
    if choice and choice not in settings:
        settings.append(choice)
    plan.update(settings=settings, repeats=1, warmup=False)
    subset = args.out / "cache-plan.json"
    write(subset, plan)
    cache = args.out / "cache"
    cold, cold_report = run("cold", subset, cache)
    warm, warm_report = run("warm", subset, cache)

    def answers(data):
        return {(row["id"], result["id"], json.dumps(row["setting"], sort_keys=True)): result["answer"]
                for row in data if row["kind"] == "trial" and row["setting"] in settings and row["repeat"] == 0
                for result in row["results"]}

    reference = answers(rows)
    if answers(cold) != reference or answers(warm) != reference:
        raise RuntimeError("Contact answer changed across cache phases")
    completed = sum(a["decision"] in ("witness", "never") for a in reference.values())
    if (cold_report["cache"]["errors"] or warm_report["cache"]["errors"] or
            warm_report["cache"]["hits"] != completed or warm_report["cache"]["writes"]):
        raise RuntimeError("Some complete answers failed to round-trip through the cache")
    print("Identical uncached, cold and warm decisions and witness measurements.",
          warm_report["cache"], flush=True)


def reach(args):
    cache = args.out / "cache"
    results = []
    for n, mesh in enumerate(args.mesh):
        phases = {}
        for phase in ("uncached", "cold", "warm"):
            path = invoke(args, f"{n:02d}-{phase}", "reach", mesh, None if phase == "uncached" else cache)
            phases[phase] = read(path)
        if not phases["uncached"]["region"] == phases["cold"]["region"] == phases["warm"]["region"]:
            raise RuntimeError(f"Reach changed for {mesh}")
        cold = phases["cold"]["cache"]
        warm = phases["warm"]["cache"]
        # The reach verb writes .NET record property names. The separate compare
        # log uses web JSON naming for those same counters.
        if (cold["Errors"] or warm["Errors"] or cold["Hits"] or not cold["Writes"] or
                cold["Misses"] != cold["Writes"] or warm["Hits"] != cold["Writes"] or warm["Misses"] or warm["Writes"]):
            raise RuntimeError(f"Reach cache was incomplete for {mesh}")
        result = dict(mesh=mesh, milliseconds={k: v["milliseconds"] for k, v in phases.items()},
                      writes=cold["Writes"], hits=warm["Hits"], status=phases["warm"]["region"]["Status"])
        print(result, flush=True)
        results.append(result)
    write(args.out / "reach-scores.json", results)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--probe", required=True, type=Path)
    parser.add_argument("--out", required=True, type=Path)
    parser.add_argument("--loose-root", required=True, type=Path)
    parser.add_argument("--archive", type=Path, action="append", default=[])
    group = parser.add_mutually_exclusive_group(required=True)
    group.add_argument("--plan", type=Path)
    group.add_argument("--mesh", action="append")
    args = parser.parse_args()
    args.out.mkdir(parents=True, exist_ok=False)
    os.environ.setdefault("SKYWRIGHT_RUNLOG_DIR", str(args.out / "runlog"))
    mode = "contact" if args.plan else "reach"
    phases = 3 if args.plan else 3 * len(args.mesh)
    with Run("motion-trials", mode=mode, stage_source="counted", heartbeat=True) as run:
        run.stage(mode, total=phases, unit="processes")
        args.run = run
        if args.plan:
            contact(args)
        else:
            reach(args)


if __name__ == "__main__":
    main()
