"""Prepare a portable motionprobe trial plan from local assets and contactprobe reports.

Only relative mesh names, placement data, content hashes, and reference decisions are
retained. Pose validation and trial generation do not require an active game.
"""
import argparse
import hashlib
import json
from pathlib import Path
import sys

# Nearby variants stay in the same family, including both door variants.
CONTROLS = [
    ("solitude", "train", r"Architecture\Solitude\Doors\SSingleDoorInt01R.nif"),
    ("dwemer", "train", r"Dungeons\Dwemer\Partitions\DwePtnDoor01.nif"),
    ("imperial", "holdout", r"Dungeons\Imperial\Jail\ImpJailDoor01.nif"),
    ("cage", "holdout", r"Clutter\Common\MetalCageDoor01.nif"),
]


def controls(root):
    for family, split, path in CONTROLS:
        mesh = "meshes/" + path.replace("\\", "/")
        yield dict(id=Path(mesh).stem, mesh=mesh, family=family, split=split,
                   sha256=hashlib.sha256((root / mesh).read_bytes()).hexdigest(),
                   targets=[dict(id="middle", control="interior", fraction=.375, half=1.0),
                            dict(id="brief", control="interior", fraction=.371, half=.2),
                            dict(id="near", control="outside", gap=.1),
                            dict(id="far", control="outside", gap=64)])


def rows(path):
    document = json.loads(path.read_text(encoding="utf-8-sig"))
    return document["records"]


def decisions(paths):
    answers = {}
    for path in paths:
        for row in rows(path):
            surface = next((g for g in row["geometries"] if g["geometry"] == "render"), {})
            motion = surface.get("motion") or {}
            verdict = motion.get("decision")
            if verdict not in ("witness", "never"):
                continue
            key = row["a"], row["b"]
            if key in answers and answers[key]["expected"] != verdict:
                raise ValueError(f"Conflicting historical answers for {key}")
            answers[key] = dict(expected=verdict, evidence=f"historic geometry in {path.name}")
    return answers


def placed(review, surfaces, family):
    def asset(geometry):
        pose = {k: geometry["pose"][k] for k in ("pos", "rot", "scale")}
        return dict(mesh=geometry["relativePath"], sha256=geometry["contentSha256"], pose=pose)

    labels = decisions(surfaces)
    groups = {}
    for row in rows(review):
        a, b = row["a"], row["b"]
        mover = asset(row["geometryA"])
        group = groups.setdefault(a, dict(id=a, family=family, split="holdout", **mover, targets=[]))
        if any(group[k] != value for k, value in mover.items()):
            raise ValueError(f"Inconsistent placement or asset for {a}")
        label = labels.get((a, b), {"evidence": "unresolved or refused in historical geometry"})
        group["targets"].append(dict(id=b, **asset(row["geometryB"]), **label))
    return list(groups.values())


def grid():
    # Delta tunes sampled regions. The other searches refine to a decision or a
    # budget limit, so repeating them at different delta targets would be redundant.
    for delta in (16, 8, 4, 2, 1, .5, .25):
        yield dict(search="sampled", delta=delta, budget=4096)
    for method in ("adaptive", "bisection", "screened"):
        for budget in (16, 64, 256, 1024, 4096):
            yield dict(search=method, delta=.5, budget=budget)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--controls", type=Path, help="Loose Data root for the door controls")
    parser.add_argument("--review", type=Path, help="Historical contactprobe --json report, moving member A")
    parser.add_argument("--surface", type=Path, action="append", default=[], help="Matching --surface report")
    parser.add_argument("--family", default="banners")
    parser.add_argument("--repeats", type=int, default=3)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "scripts"))
    from runlog import Run
    with Run("motion-trial-plan") as run:
        subjects = list(controls(args.controls)) if args.controls else []
        if args.review:
            subjects += placed(args.review, args.surface, args.family)
        if not subjects or args.repeats < 1:
            parser.error("Provide --controls or --review, and at least one repeat")
        run.feature("placements", len(subjects), "placements")
        plan = dict(subjects=subjects, settings=list(grid()), repeats=args.repeats)
        with args.out.open("x", encoding="utf-8") as f:
            json.dump(plan, f, indent=2)
            f.write("\n")


if __name__ == "__main__":
    main()
