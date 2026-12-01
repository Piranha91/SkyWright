"""Where SkyWright's checkout is, seen from the houseCARL integration module (integration/housecarl/).

The module uses SkyWright; SkyWright never reads the module. This is the one place the module says where the checkout
and its tool folders are: importing it puts SkyWright's Python tools (_geometry-harness/) and its run log (scripts/)
on sys.path after the module's own folder, so `import buildlayout`, `import toolidentity` and `from runlog import Run`
work from every script and suite here. SkyWright's built programs are then found as everywhere else, through
buildlayout.

The module's own built programs (lookprobe, winrt-tts, houseCARL's server) are in its build, bin/<Configuration>/, named
by the marker housecarl-integration-layout.json that Directory.Build.props writes; tool() and program() read it, so no
script here spells a path into that build. The configuration is the one buildlayout picks (SKYWRIGHT_CONFIG, else
Release).
"""
from __future__ import annotations

import json
import sys
from pathlib import Path

import os

MODULE = Path(__file__).resolve().parent
CHECKOUT = MODULE.parent.parent
HARNESS = CHECKOUT / "_geometry-harness"
SCRIPTS = CHECKOUT / "scripts"
DATA = CHECKOUT / "data"
HOUSECARL = CHECKOUT / "external" / "houseCARL"

for _p in (MODULE, SCRIPTS, HARNESS):
    if str(_p) not in sys.path:
        sys.path.insert(0, str(_p))

LAYOUT_MARKER = "housecarl-integration-layout.json"


def build_root(config: str | None = None) -> Path:
    """The module's build folder for a configuration (bin/<Configuration>/)."""
    import buildlayout
    return MODULE / "bin" / buildlayout.configuration(config)


def why_no_build(config: str | None = None) -> str | None:
    """One sentence when the module has no usable build of a configuration, else None."""
    marker = build_root(config) / LAYOUT_MARKER
    if not marker.is_file():
        return f"the houseCARL integration module is not built at {marker.parent}; build it (scripts/build.ps1)."
    try:
        json.loads(marker.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return f"the marker {marker} cannot be read; build the module again (scripts/build.ps1)."
    return None


def _place(name: str, config: str | None) -> Path:
    base = build_root(config)
    if why_no_build(config):
        return base / "(no houseCARL integration build here)" / f"{name}.exe"
    spec = json.loads((base / LAYOUT_MARKER).read_text(encoding="utf-8"))
    template = spec["tool"] if name in spec["tools"] else spec["program"]
    return base / template.replace("{name}", name)


def tool(name: str, config: str | None = None) -> Path:
    """A tool of the module's build (winrt-tts, housecarl-mcp); without a build, a path whose folder says so."""
    return _place(name, config)


def program(name: str, config: str | None = None) -> Path:
    """A probe of the module's build (lookprobe); without a build, a path whose folder says so."""
    return _place(name, config)


def reference_dir(config: str | None = None) -> Path:
    """The paired SkyWright build's generated record schema, located by its marker."""
    import buildlayout
    try:
        return buildlayout.piece("reference", config)
    except KeyError:
        return buildlayout.root(config) / "no-reference-in-this-build-run-scripts-build.ps1"


def server(config: str | None = None) -> Path:
    """houseCARL's server program in the module's build (Tools/housecarl-mcp/, its rulebook corpus.json beside it)."""
    return tool("housecarl-mcp", config)


def reader_command(explicit: str | None = None, *, legacy_env: str | None = None) -> str:
    """An explicit record reader, the existing environment override, or SkyWright's owned read-only reader."""
    if explicit:
        return explicit
    for name in (legacy_env, "HOUSECARL_RECORD_READER_CMD"):
        if name and (command := os.environ.get(name)):
            print(f"WARNING: {name} selects a different record reader; unset it to use SkyWright's read-only reader.", file=sys.stderr)
            return command
    import buildlayout
    argv = [str(buildlayout.program("runcontrol")), "record-reader"]
    return command_line(argv)


def command_line(argv: list[str]) -> str:
    """A command string for the module's existing Session interface."""
    import shlex
    import subprocess
    return subprocess.list2cmdline(argv) if os.name == "nt" else shlex.join(argv)


def housecarl_launch(explicit: str | None = None, *, client_config=None, working_dir=None) -> dict:
    """An explicit provider command, else the app's installed houseCARL launch; never the record-reader override.

    Resolves the descriptor only. The operation asking for houseCARL decides whether to start it.
    """
    if explicit:
        return {"cmd": explicit, "env": {}, "from": "explicit command"}
    import buildlayout
    import subprocess
    # Capture this descriptor for launching, never echo its environment values into the tool's report.
    argv = [str(buildlayout.program("runcontrol")), "housecarl-launch", "--include-env"]
    if client_config is not None:
        argv += ["--client-config", str(client_config)]
    if working_dir is not None:
        argv += ["--working-dir", str(working_dir)]
    try:
        result = subprocess.run(argv, capture_output=True, text=True, encoding="utf-8", timeout=20)
        if result.returncode:
            cause = " ".join(result.stderr.splitlines()).strip().removeprefix("REFUSED: ")
            raise ValueError(cause or "the installed houseCARL launch could not be read; set WB_HOUSECARL_LAUNCH and retry.")
        try:
            launch = json.loads(result.stdout)
            executable, arguments, env, source = (launch[k] for k in ("command", "args", "env", "from"))
            if (not isinstance(executable, str) or not executable.strip()
                    or not isinstance(arguments, list) or not all(isinstance(a, str) for a in arguments)
                    or not isinstance(env, dict) or not all(isinstance(k, str) and (v is None or isinstance(v, str)) for k, v in env.items())
                    or not isinstance(source, str)):
                raise ValueError("invalid launch descriptor shape")
            command = [executable, *arguments]
        except (ValueError, KeyError, TypeError) as ex:
            raise ValueError("the installed houseCARL launch descriptor is malformed; check the client launch JSON or WB_HOUSECARL_LAUNCH and retry.") from ex
        return {"cmd": command_line(command), "argv": command, "env": env, "from": source}
    except (OSError, subprocess.TimeoutExpired) as ex:
        cause = " ".join(str(ex).splitlines())
        raise ValueError(f"the installed houseCARL launch is unavailable ({cause}); build SkyWright (scripts/build.ps1) and set WB_HOUSECARL_LAUNCH, then retry.") from ex


RUN_LOG = "SKYWRIGHT_RUNLOG_DIR"


def set_run_log(folder) -> str | None:
    """Point houseCARL's run log at FOLDER for a block of a test or tool; returns what was there, for restore_run_log.
    A block that removed the setting instead would send every later program to the user's shared run history."""
    before = os.environ.get(RUN_LOG)
    os.environ[RUN_LOG] = str(folder)
    return before


def restore_run_log(before: str | None) -> None:
    """Put the run log back as set_run_log found it: the caller's folder, or unset."""
    if before is None:
        os.environ.pop(RUN_LOG, None)
    else:
        os.environ[RUN_LOG] = before
