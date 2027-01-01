"""The scene-capture manifest carries the marker rule its candidates were selected under (M4b, review RM4-1).

    python _geometry-harness/tests/test_scene_manifest_policy.py [case-NAME]

overlapprobe's scene capture takes its candidates from OverlapIndex.SurfaceCandidates, whose marker rule changed in M4
(the base's Is-Marker flag decides, never "marker" in its editor ID). overlap_attribution.py refuses to compare two
setups whose manifests' policyVersion differ, so a capture made under the old rule must not carry the same
policyVersion as one made under the new rule.

case-capture drives the REAL overlapprobe built in this checkout over a temporary MO2 instance (one plugin: one
interior cell named by --scene-cell, holding one reference to a static with no model) and reads the manifest it writes. case-compare is a
CONTROL: it feeds overlap_attribution.attribute two setups that differ only in that policyVersion text (the text
before and after the marker rule) and asserts its literal refusal; it is green before and after the fix, because the
comparison already refuses any difference. A missing exe is a FAILURE, never a skip.
"""
from __future__ import annotations

import json
import shutil
import struct
import subprocess
import sys
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.append(str(HERE.parent))
sys.path.append(str(HERE))
import buildlayout  # noqa: E402  where the build put each program
from test_plan_view_mesh_gaps import clean_env, make_instance, candidate, record, sub, zstr  # noqa: E402
from test_overlap_attribution_contract import _setup, _record, _pair, _attribute  # noqa: E402

EXE = buildlayout.program("overlapprobe")
# The surface measurement identity at the default tolerance, as NifOverlapGeometry.SurfaceMeasurementIdentity(1e-5)
# writes it, without and with the marker rule (OverlapIndex.MarkerRulePolicy).
WITHOUT_MARKER_RULE = "NiflySharp-1.1.0+houseCARL-render-reader-v3|nif-render-triangles-v2-closed-pose|actual_triangle_mesh_v2|tolerance=1E-05"
WITH_MARKER_RULE = WITHOUT_MARKER_RULE + "+marker-flag-decides-v1"
CELL = 0x800

FAILURES: list[str] = []


def check(ok, label):
    print(("  PASS  " if ok else "  FAIL  ") + label)
    if not ok:
        FAILURES.append(label)


def grup(label: int, group_type: int, body: bytes) -> bytes:
    return b"GRUP" + struct.pack("<IiiHHI", 24 + len(body), label, group_type, 0, 0, 0) + body


def cell_plugin(path: Path) -> None:
    """A plugin with no masters: one STAT with no model (0x801) and one interior cell (0x800) holding one reference
    to it (0x802) at the origin. No mesh is named, so the scene's asset preflight has nothing to find."""
    stat = record(b"STAT", 0x801, sub(b"EDID", zstr("MbFixtureStat")) + sub(b"OBND", struct.pack("<6h", -8, -8, -8, 8, 8, 8)))
    refr = record(b"REFR", 0x802, sub(b"NAME", struct.pack("<I", 0x801)) + sub(b"DATA", struct.pack("<6f", 0, 0, 0, 0, 0, 0)))
    cell = record(b"CELL", CELL, sub(b"EDID", zstr("MbFixtureCell")) + sub(b"DATA", b"\x01\x00"))
    children = grup(CELL, 6, grup(CELL, 9, refr))
    block = grup(0, 2, grup(0, 3, cell + children))
    cells = b"GRUP" + struct.pack("<I", 24 + len(block)) + b"CELL" + struct.pack("<iHHI", 0, 0, 0, 0) + block
    stats = b"GRUP" + struct.pack("<I", 24 + len(stat)) + b"STAT" + struct.pack("<iHHI", 0, 0, 0, 0) + stat
    hedr = sub(b"HEDR", struct.pack("<fiI", 1.7, 3, 0x803))
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(record(b"TES4", 0, hedr) + stats + cells)


def case_capture(root: Path):
    """A manifest written by the scene-capture path names the marker rule in its policyVersion."""
    inst, game = make_instance(root, ["+Variant"], ["Variant.esp"])
    cell_plugin(inst / "mods" / "Variant" / "Variant.esp")
    c = candidate(root / "c", "marker-rule", ["Variant.esp"], ["Variant"])
    manifest = root / "scene.json"
    r = subprocess.run([str(EXE), "--instance", str(inst), "--game", str(game), "--profile", "P", "--order", str(c),
                        "--scene-id", "m4b", "--scene-role", "combined", "--geometry-manifest", str(manifest),
                        "--candidate-plugin", "Variant.esp", "--scene-cell", f"{CELL:06X}:Variant.esp"],
                       capture_output=True, text=True, encoding="utf-8", errors="replace", env=clean_env(), timeout=300)
    doc = json.loads(manifest.read_text(encoding="utf-8")) if manifest.exists() else {}
    check(r.returncode == 0 and manifest.exists(),
          f"capture: the scene capture writes its manifest (exit {r.returncode}) {r.stderr.strip()[-400:]!r}")
    check(doc.get("policyVersion") == WITH_MARKER_RULE,
          f"capture: policyVersion is {WITH_MARKER_RULE!r} (got {doc.get('policyVersion')!r})")


def case_compare(root: Path):
    """CONTROL: a pair whose two manifests differ only by the marker rule is refused, with the comparison's sentence."""
    a, b = "000001:FixtureA.esp", "000002:FixtureB.esp"
    p = _pair(a, b)
    before = _setup("source", [_record(a, "a"), _record(b, "b")], [p])
    after = _setup("combined", [_record(a, "a"), _record(b, "b")], [p])
    before["policyVersion"] = WITHOUT_MARKER_RULE
    after["policyVersion"] = WITH_MARKER_RULE
    row = _attribute({"source": before, "combined": after}, ["source"])["pairs"][0]
    cmp = row["attribution"]["comparisons"][0]
    check(row["attribution"]["status"] == "unresolved",
          f"compare: the pair is unresolved (got {row['attribution']['status']!r})")
    check(cmp["reason"] == "reader/predicate/tolerance/limit identities do not match",
          f"compare: the reason is the identity refusal (got {cmp['reason']!r})")


CASES = {"case-capture": case_capture, "case-compare": case_compare}


def main() -> int:
    want = sys.argv[1] if len(sys.argv) > 1 else ""
    if not EXE.exists():
        print(f"  FAIL  overlapprobe is not built at {EXE}; build it (powershell -File scripts\\build.ps1). Not a skip.")
        return 1
    tmp = Path(tempfile.mkdtemp(prefix="sw-scene-manifest-policy-"))
    ran = 0
    try:
        for name, fn in CASES.items():
            if want and not name.startswith(want):
                continue
            ran += 1
            print(f"\n=== {name} ===")
            try:
                fn(tmp / name)
            except Exception as ex:
                check(False, f"{name}: raised {type(ex).__name__}: {ex}")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)
    if not ran:
        print(f"  FAIL  no case matches {want!r}")
        return 2
    if FAILURES:
        print(f"\n{len(FAILURES)} FAILED")
        return 1
    print("\nall checks passed")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
