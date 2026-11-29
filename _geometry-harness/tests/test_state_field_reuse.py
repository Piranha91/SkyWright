"""Real stateprobe: share a route field, preserve every named state's rows/coverage.

Three states bring the same barrier into RW. Extra flips act in other cells, so
RW's geometry is identical while the arriving questions still have three labels.
Uses the existing physical plugin/NIF fixture and actual CLI, no fake field owner.
"""
import json
import os
import re
import sys
import tempfile
from pathlib import Path

from test_state_marker_box_and_actors import Lab, PROBES, exe, run


def main():
    with tempfile.TemporaryDirectory() as folder:
        root = Path(folder)
        lab = Lab(root, prepare_only=True)
        states = ["MxSwRW", "MxSwRW,MxSwAC", "MxSwRW,MxSwAO"]
        states_args = [x for s in states for x in ("--state", s)]
        results = {}
        for name, reuse, workers in (("legacy", "0", 1), ("shared", "1", 1), ("parallel", "1", 2)):
            rows, emit = root / f"{name}.rows.json", root / f"{name}.emit.json"
            env = dict(os.environ, WB_STATE_FIELD_REUSE=reuse)
            child = run([exe(PROBES, "stateprobe"), *lab.tail, *states_args,
                         "--threads", str(workers),
                         "--json", rows, "--emit", emit], env=env)
            assert child.returncode == 0, (name, child.stdout[-2500:], child.stderr)
            (root / f"{name}.log").write_text(child.stdout + child.stderr, encoding="utf-8")
            facts = json.loads(rows.read_text(encoding="utf-8"))
            for volatile in ("generated", "elapsedSeconds", "actorSeconds"):
                facts.pop(volatile)
            for state in facts["perState"]:
                state.pop("ms")
            report = json.loads(emit.read_text(encoding="utf-8"))
            fields = re.search(r"([\d,]+) \(cell, state\) fields built", child.stdout)
            assert fields, child.stdout[-3000:]
            results[name] = (facts, report["Conflicts"], report["Coverage"], int(fields[1].replace(",", "")))
        for name in ("shared", "parallel"):
            assert results[name][:3] == results["legacy"][:3], f"{name}: findings, state questions or coverage changed"
            assert results[name][3] == 3, f"{name}: equivalent RW fields rebuilt; total {results[name][3]}"
        assert results["legacy"][3] == 5, results["legacy"][3]
        rows = results["shared"][0]["rows"]
        assert {r["state"] for r in rows} == set(states), rows
        assert all(any(r["state"] == s and r["route"] for r in rows) for s in states), rows
        print("PASS state-field actual CLI: 5 -> 3 fields (RW 3 -> 1); exact rows and coverage; all 3 labels; workers 1/2")
        if os.environ.get("HC_STATE_FIELD_DUMP"):
            import shutil
            shutil.copytree(root, Path(os.environ["HC_STATE_FIELD_DUMP"]), dirs_exist_ok=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
