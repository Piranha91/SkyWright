"""Run the eight retained-data checks with pinned inputs and isolated outputs (see README.md)."""
from __future__ import annotations

import argparse
from collections import Counter
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import xml.etree.ElementTree as ET


INPUTS = {
    "WB_READER_OUTPUTS": "dir", "WB_RESULTS": "dir", "WB_RESULTS_EXPECT": "file",
    "WB_WORLD_INSTANCE": "dir", "WB_WORLD_PROFILE": "name", "WB_WORLD_GAME": "dir",
    "WB_WORLD_INPUTS_EXPECT": "file",
}
CASES = {"WorkbenchTests.RealOutputReaderTests": 5, "WorkbenchTests.RealResultsTests": 2,
         "WorkbenchTests.WorldIndexRealRunTests": 1}


def sha(path: Path) -> str:
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def read_json(path: Path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def write_json(path: Path, value):
    path.write_text(json.dumps(value, indent=2) + "\n", encoding="utf-8")


def verify(pins):
    for pin in pins:
        path = Path(pin["path"])
        if not path.is_absolute() or not path.is_file():
            raise ValueError(f"input file is missing or not absolute: {path}; restore it before running")
        if sha(path) != pin["sha256"]:
            raise ValueError(f"input changed: {path}; restore the pinned data or review a new dataset")


def preflight(manifest: Path, assembly: Path, output: Path):
    config = read_json(manifest)
    if config.get("schema") != 1:
        raise ValueError("the manifest needs schema 1")
    env = config.get("environment", {})
    if set(env) != set(INPUTS):
        raise ValueError(f"environment must contain exactly: {', '.join(INPUTS)}")
    protected = [manifest.resolve(), assembly.resolve().parent]
    for key, kind in INPUTS.items():
        value = env[key]
        if not isinstance(value, str) or not value.strip():
            raise ValueError(f"{key} needs a nonempty value")
        if kind == "name":
            if value in (".", "..") or any(c in value for c in "/\\:"):
                raise ValueError(f"{key} must be a profile name")
            continue
        path = Path(value)
        if not path.is_absolute() or not (path.is_dir() if kind == "dir" else path.is_file()):
            raise ValueError(f"{key} is missing or not an absolute {kind}: {value}")
        protected.append(path.resolve())
    if not assembly.is_file():
        raise ValueError(f"test assembly is missing: {assembly}; build this checkout first")
    pins = config.get("pins", [])
    if not isinstance(pins, list) or not pins:
        raise ValueError("pins must list the retained input files and their SHA-256 hashes")
    paths = [Path(p["path"]).resolve() for p in pins]
    if len(paths) != len(set(paths)):
        raise ValueError("pins contains duplicate paths")
    required = [Path(env[k]).resolve() for k in INPUTS if INPUTS[k] == "file"]
    required.append((Path(env["WB_RESULTS"]) / "SCORING-RECEIPT.txt").resolve())
    if any(p not in paths for p in required):
        raise ValueError("pin both expectation files and the scoring receipt")
    for key in ("WB_READER_OUTPUTS", "WB_RESULTS", "WB_WORLD_INSTANCE"):
        if not any(p.is_relative_to(Path(env[key]).resolve()) for p in paths):
            raise ValueError(f"pins has no files from {key}")
    world = read_json(Path(env["WB_WORLD_INPUTS_EXPECT"]))
    if not world.get("plugins"):
        raise ValueError("world expectation needs an ordered, nonempty plugins list")
    # Resolution belongs to Mo2LoadOrder in the C# test. Here we only verify the supplied bytes.
    all_pins = pins + world["plugins"]
    verify(all_pins)
    protected.extend(Path(p["path"]).resolve() for p in all_pins)
    out = output.resolve()
    if output.exists() or any(out == p or out.is_relative_to(p) or p.is_relative_to(out) for p in protected):
        raise ValueError("output must be a new folder separate from the inputs and build")
    return env, all_pins


def check_trx(path: Path):
    root = ET.parse(path).getroot()
    ns = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
    definitions = {t.attrib["id"]: t.find("t:TestMethod", ns).attrib["className"].split(",")[0]
                   for t in root.findall("t:TestDefinitions/t:UnitTest", ns)}
    results = root.findall("t:Results/t:UnitTestResult", ns)
    counts = Counter(definitions.get(t.attrib["testId"], "unknown") for t in results)
    if counts != CASES or any(t.attrib.get("outcome") != "Passed" for t in results):
        raise ValueError(f"expected all eight real-data cases to pass without skips; observed {dict(counts)}; inspect {path}")
    counters = root.find("t:ResultSummary/t:Counters", ns)
    if counters is None or any(counters.get(k) != "8" for k in ("total", "executed", "passed")):
        raise ValueError(f"the test counters do not confirm eight executed passes; inspect {path}")
    return dict(counts)


def run(manifest: Path, assembly: Path, output: Path, timeout: int = 600):
    manifest, assembly, output = manifest.resolve(), assembly.resolve(), output.resolve()
    values, pins = preflight(manifest, assembly, output)
    identity = {"manifest": {"path": str(manifest), "sha256": sha(manifest)},
                "assembly": {"path": str(assembly), "sha256": sha(assembly)}}
    output.mkdir(parents=True)
    write_json(output / "inputs.json", {"environment": values, "pins": pins, **identity})
    env = {k: v for k, v in os.environ.items()
           if not k.upper().startswith(("WB_", "SKYWRIGHT_", "HOUSECARL_"))}
    env.update(values)
    for name, folder in (("TEMP", "temp"), ("TMP", "temp"),
                         ("SKYWRIGHT_RUNLOG_DIR", "run-store"), ("HOUSECARL_RUNLOG_DIR", "legacy-run-store")):
        path = output / folder
        path.mkdir(exist_ok=True)
        env[name] = str(path)
    env["SKYWRIGHT_SESSION_ID"] = "real-data-" + output.name
    env["WB_RESULTS_REPORT"] = str(output / "results-report.json")
    env["WB_WORLD_REPORT"] = str(output / "world-report.txt")
    env["WB_WORLD_INPUTS_REPORT"] = str(output / "world-inputs.json")
    trx = output / "real-data.trx"
    command = ["dotnet", "test", str(assembly), "--filter", "tier=real-run",
               "--logger", f"trx;LogFileName={trx}", "--results-directory", str(output)]
    write_json(output / "invocation.json", {"command": command, "timeoutSeconds": timeout})
    result = {"passed": False}
    try:
        with (output / "test.log").open("w", encoding="utf-8") as log:
            process = subprocess.Popen(command, env=env, cwd=output, stdout=log, stderr=subprocess.STDOUT)
            try:
                code = process.wait(timeout=timeout)
            except subprocess.TimeoutExpired:
                # Only the child tree this runner started; never an unrelated dotnet/testhost process.
                if os.name == "nt":
                    subprocess.run(["taskkill", "/PID", str(process.pid), "/T", "/F"], capture_output=True)
                else:
                    process.kill()
                process.wait(timeout=30)
                raise ValueError(f"real-data checks exceeded {timeout} seconds; inspect {output / 'test.log'}")
        if code:
            raise ValueError(f"real-data checks exited {code}; inspect {output / 'test.log'}")
        result["cases"] = check_trx(trx)
        verify(pins + list(identity.values()))
        result["passed"] = True
    except (OSError, ValueError, KeyError, ET.ParseError) as error:
        result["error"] = str(error)
        raise
    finally:
        write_json(output / "result.json", result)
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--manifest", required=True, type=Path)
    parser.add_argument("--assembly", required=True, type=Path)
    parser.add_argument("--out", required=True, type=Path)
    parser.add_argument("--timeout-seconds", type=int, default=600)
    args = parser.parse_args()
    if args.timeout_seconds <= 0:
        parser.error("timeout must be positive")
    try:
        result = run(args.manifest, args.assembly, args.out, args.timeout_seconds)
    except (OSError, ValueError, KeyError, ET.ParseError) as error:
        print(str(error), file=sys.stderr)
        return 1
    print(json.dumps(result))
    return 0


if __name__ == "__main__":
    sys.exit(main())
