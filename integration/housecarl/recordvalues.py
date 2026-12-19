"""Ask the paired engine about explicit leaf pairs. Never use a nearby value as a cache key."""
import atexit
import functools
import json
import subprocess
import threading

import skywright_paths as SW
from runlog import no_window

_reader = None
_lock = threading.Lock()


@atexit.register
def _close():
    if _reader is not None:
        try:
            _reader.stdin.close()
            _reader.wait(timeout=3)
        except (OSError, subprocess.TimeoutExpired):
            _reader.kill()
            _reader.wait()
        _reader.stdout.close()


@functools.lru_cache(maxsize=16384)
def equal_value(rtype, path, a, b):
    """Use the same RecordFieldScope as MasterDelta. A failed query must stop the reader."""
    global _reader
    if a == b:
        return True
    with _lock:
        if _reader is None:
            _reader = subprocess.Popen([SW.tool("evalcontrol"), "record-values"], stdin=subprocess.PIPE,
                                       stdout=subprocess.PIPE, encoding="utf-8", creationflags=no_window())
        _reader.stdin.write(json.dumps([rtype or "", path, a, b]) + "\n")
        _reader.stdin.flush()
        answer = _reader.stdout.readline().strip()
        if answer not in ("true", "false"):
            raise RuntimeError("SkyWright could not compare record values. Rebuild the paired tools and try again.")
        return answer == "true"
