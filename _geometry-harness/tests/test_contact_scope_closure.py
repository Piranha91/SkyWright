"""A real giant support exposes a remote relation outside a seed's cell/OBND region.

The scoped patch proof must retain the dependent's row against ClosureMover even
though neither that small old host nor the dependent is a patch record. Compare
actual emit facts against the whole-order probe, never a scope-derived oracle.
"""
import hashlib
import json
import os
import subprocess
import sys
import tempfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import buildlayout


def run(args, env=None):
    p = subprocess.run([str(a) for a in args], env=env, capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=120)
    assert p.returncode == 0, (args, p.returncode, p.stdout[-1200:], p.stderr[-1200:])
    return p


def fixture(root, restore, base_only=False):
    root.mkdir(parents=True)
    run([buildlayout.program("overlapprobe"), "--write-contact-scope-fixture", root,
         *(["--restore-support"] if restore else []), *(["--base-only"] if base_only else [])])
    inst, game = root / "instance", root / "game"
    profile = inst / "profiles" / "P"
    profile.mkdir(parents=True); (inst / "overwrite").mkdir(); (game / "Data").mkdir(parents=True)
    names = ["ClosureBase.esm", "ClosureDependent.esp", "ClosureMover.esp", "ClosurePatch.esp"]
    if base_only:
        names.insert(2, "ClosureShape.esp")
    mods = [Path(n).stem for n in reversed(names)]
    (profile / "plugins.txt").write_text("".join("*" + n + "\n" for n in names))
    (profile / "loadorder.txt").write_text("\n".join(names))
    (profile / "modlist.txt").write_text("".join("+" + n + "\n" for n in mods))
    patch = inst / "mods" / "ClosurePatch" / names[-1]
    population = root / "population.json"
    population.write_text(json.dumps({"schema": 1, "plugins": [{"name": names[-1], "path": str(patch),
        "sha256": hashlib.sha256(patch.read_bytes()).hexdigest()}], "mods": [], "targets": [names[-1]]}))
    rows = {}
    for arm in ("before", "after"):
        order = root / (arm + ".json")
        order.write_text(json.dumps({"SchemaVersion": 1, "Name": arm, "BaseProfile": "P",
            "Plugins": names if arm == "after" else names[:-1], "Mods": mods, "Changes": []}))
        for mode in ("whole", "scoped", "parallel", "legacy"):
            emit = root / f"{arm}-{mode}.json"
            p = run([buildlayout.program("contactprobe"), "--order", order, "--instance", inst, "--profile", "P", "--game", game,
                "--emit", emit, "--threads", "2" if mode == "parallel" else "1",
                *(["--population", population] if mode != "whole" else [])],
                env=dict(os.environ, WB_CONTACT_DOMAIN="0" if mode == "legacy" else "1"))
            rows[arm, mode] = json.loads(emit.read_text(encoding="utf-8"))
            (root / f"{arm}-{mode}.log").write_text(p.stdout, encoding="utf-8")
            if mode in ("scoped", "parallel"):
                assert "0 whole spaces retained" in p.stdout, "known actual geometry must certify the local domain"
    before = rows["before", "whole"]["Conflicts"]
    after = rows["after", "whole"]["Conflicts"]
    print("whole before/after:", restore, "base-only:", base_only, len(before), len(after))
    held, floating = (after, before) if restore else (before, after)
    assert not held, held
    assert len(floating) == 1 and floating[0]["B"] == "ClosureMover.esp", floating
    for arm, whole in (("before", before), ("after", after)):
        for mode in ("scoped", "parallel"):
            assert rows[arm, mode]["Conflicts"] == whole, ("remote replacement-host dependency omitted", restore, arm, mode, whole, rows[arm, mode]["Conflicts"])
    assert rows["before" if restore else "after", "legacy"]["Conflicts"] == [], "legacy control must reproduce the missing relation"
    print("PASS full/scoped rows agree in both arms and worker counts; legacy omits the remote relation")

    # A missing changed body must not turn an uncertified region into an empty answer.
    (inst / "mods" / "ClosureBase" / "meshes" / "closure" / "giant.nif").unlink()
    for arm in ("before", "after"):
        unknown = {}
        for mode in ("whole", "scoped"):
            emit = root / f"{arm}-{mode}-missing.json"
            p = run([buildlayout.program("contactprobe"), "--order", root / (arm + ".json"),
                "--instance", inst, "--profile", "P", "--game", game, "--emit", emit, "--threads", "1",
                *(["--population", population] if mode == "scoped" else [])],
                env=dict(os.environ, WB_CONTACT_DOMAIN="1"))
            unknown[mode] = json.loads(emit.read_text(encoding="utf-8"))
            (root / f"{arm}-{mode}-missing.log").write_text(p.stdout, encoding="utf-8")
            if mode == "scoped":
                assert "1 whole spaces retained" in p.stdout, "missing body bounds must enlarge the domain"
        assert len(unknown["whole"]["Conflicts"]) == 1, unknown["whole"]["Conflicts"]
        assert unknown["scoped"]["Conflicts"] == unknown["whole"]["Conflicts"], "uncertain bounds omitted a contact question"
    print("PASS missing body bounds retain the full affected space in both arms")


def main():
    with tempfile.TemporaryDirectory(prefix="contact-closure-") as folder:
        root = Path(os.environ.get("CONTACT_SCOPE_KEEP") or folder)
        root.mkdir(parents=True, exist_ok=True)
        assert not any(root.iterdir()), "fixture destination must be empty"
        fixture(root / "remove-support", False)
        fixture(root / "restore-support", True)
        fixture(root / "changed-dependent", False, base_only=True)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
