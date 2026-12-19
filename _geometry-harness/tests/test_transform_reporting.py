"""Put actual meshes and plugins through both physical executables, independent of record attribution."""
import json
import subprocess
import sys
import tempfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import buildlayout


def run(name, *args):
    p = subprocess.run([buildlayout.program(name), *args], capture_output=True, text=True, errors="replace", timeout=120)
    assert p.returncode == 0, (name, p.stdout[-1000:], p.stderr[-1000:])


def check(root, older=False):
    run("overlapprobe", "--write-transform-fixture", root, *(["older-master"] if older else []))
    inst, game = root / "instance", root / "game"
    profile = inst / "profiles/P"
    for folder in (profile, inst / "overwrite", game / "Data"):
        folder.mkdir(parents=True)
    names = ["Skyrim.esm", "Inn.esp", "Later.esp"]
    if older:
        names.insert(1, "Near.esm")
    mods = [Path(n).stem for n in reversed(names)]
    (profile / "plugins.txt").write_text("".join("*" + n + "\n" for n in names))
    (profile / "loadorder.txt").write_text("\n".join(names))
    (profile / "modlist.txt").write_text("".join("+" + n + "\n" for n in mods))

    def measure(probe, arm, plugins):
        order, emit = root / "order.json", root / f"{probe}-{arm}.json"
        order.write_text(json.dumps(dict(SchemaVersion=1, Name=arm, BaseProfile="P", Plugins=plugins, Mods=mods, Changes=[])))
        run(probe, "--instance", inst, "--game", game, "--profile", "P", "--order", order, "--emit", emit)
        doc = json.loads(emit.read_bytes())
        pairs = [sorted([c["Necessary"][0]["FormKey"][:6], c["Alternative"][0]["FormKey"][:6]]) for c in doc["Conflicts"]]
        print(probe, arm, sorted(pairs), [(x["Population"], x["Judged"]) for x in doc["Coverage"]])
        return sorted(pairs)

    overlap = measure("overlapprobe", "with", names)
    contact = measure("contactprobe", "with", names)
    assert overlap == [["000820", "000830"], ["000820", "000831"], ["000821", "000832"], ["000822", "000833"]], overlap
    assert contact == [["000824", "000835"], ["000825", "000836"]], contact
    if older:
        return
    for probe in ("overlapprobe", "contactprobe"):
        assert not measure(probe, "without", names[:-1])

    # Ask explicitly for a verdict. Absence from Conflicts could also mean no geometry.
    request = json.loads((root / "overlapprobe-with.json").read_bytes())
    control = json.loads(json.dumps(request["Conflicts"][0]))
    control["Necessary"][0].update(FormKey="000823:Skyrim.esm", Physical="Unmeasured", PhysicalDetail="test request")
    control["Alternative"][0]["FormKey"] = "000834:Inn.esp"
    control["Summary"] = "Named test pair for predicate remeasurement"
    request["Conflicts"].append(control)
    base = root / "request.json"
    base.write_text(json.dumps(request))
    order = root / "order.json"
    order.write_text(json.dumps(dict(SchemaVersion=1, Name="with", BaseProfile="P", Plugins=names, Mods=mods, Changes=[])))
    for missing in (False, True):
        if missing:
            (inst / "mods/Skyrim/meshes/test/Box.nif").rename(root / "held.nif")
        emit = root / f"measured-{missing}.json"
        run("overlapprobe", "--instance", inst, "--game", game, "--profile", "P", "--order", order,
            "--emit", emit, "--base", base)
        results = {p["FormKey"][:6] + "/" + p["Other"][:6]: p["Physical"]
                   for p in json.loads(emit.read_bytes())["Predicates"]}
        print("missing geometry", missing, results)
        assert results == {a + "/" + b: "Unmeasured" if missing else "Gone" if a == "000823" else "Holds"
                           for a, b in overlap + [["000823", "000834"]]}


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as temp:
        check(Path(temp))
        check(Path(temp) / "older", older=True)
    print("PASS position, rotation, scale, unchanged partners and two lost supports")
