"""Processes held by identity, for the tests that judge a stop (scripts/test_runlog.py and the module's
test_records_parallel.py; Windows only). The one owner of how a test holds a process it did not start itself.

A test learns a process's id from something the process (or its parent) wrote. `hold` opens a handle on that id at once
and binds it by creation time: a process created after the moment it was named is a different process that was given the
same number, and is never held, waited on or ended. A held handle keeps its process object, so its exit is read from the
process itself (a wait on the handle, GetProcessTimes), never from a bare process id. `survivors_at` judges the held
processes at one instant and ends any survivor through its own handle, so no stray process outlives the test.
GetProcessTimes: learn.microsoft.com/windows/win32/api/processthreadsapi/nf-processthreadsapi-getprocesstimes."""
import ctypes
import time


class Held:
    """One process held by an identity-bound handle. `named_at` (Unix seconds) is a moment by which the process existed:
    when it wrote its id, or when the test read that id. `why` says why it is not held, if it is not."""

    def __init__(self, pid, named_at, label=None):
        self.pid, self.named_at, self.label = pid, named_at, label
        self.handle, self.created, self.exited, self.why, self.bound = None, None, None, "", None

    def late(self, then=5.0):
        """What became of a process still running at the bound, from the after-watch."""
        if self.exited:
            return f"still running at the bound; exited {self.exited - self.bound:+.3f} s after it"
        return f"still alive {then:g} s after the bound (ended by the test)"


def kernel():
    from ctypes import wintypes as W
    k = ctypes.WinDLL("kernel32", use_last_error=True)
    k.OpenProcess.restype, k.OpenProcess.argtypes = W.HANDLE, [W.DWORD, W.BOOL, W.DWORD]
    k.GetProcessTimes.restype = W.BOOL
    k.GetProcessTimes.argtypes = [W.HANDLE] + [ctypes.POINTER(W.FILETIME)] * 4
    k.WaitForSingleObject.restype, k.WaitForSingleObject.argtypes = W.DWORD, [W.HANDLE, W.DWORD]
    k.TerminateProcess.restype, k.TerminateProcess.argtypes = W.BOOL, [W.HANDLE, W.UINT]
    k.CloseHandle.restype, k.CloseHandle.argtypes = W.BOOL, [W.HANDLE]
    return k, W


def times(k, W, h):
    """(creation, exit) of the process behind handle h, as Unix seconds; exit is None while it runs."""
    ft = [W.FILETIME() for _ in range(4)]
    if not k.GetProcessTimes(h, *[ctypes.byref(f) for f in ft]):
        return None, None
    unix = [((f.dwHighDateTime << 32) | f.dwLowDateTime) / 1e7 - 11644473600 for f in ft[:2]]
    return unix[0], (unix[1] if unix[1] > 0 else None)


def hold(pid, named_at, label=None):
    """Open a handle on `pid` now (SYNCHRONIZE, query, terminate), bound by creation time to the process that existed at
    `named_at`. Fail-closed, no allowance: a process created after it was named is not that process."""
    k, W = kernel()
    w = Held(pid, named_at, label)
    h = k.OpenProcess(0x00100000 | 0x1000 | 0x0001, False, pid)
    if not h:
        w.why = f"no handle (error {ctypes.get_last_error()})"
        return w
    w.handle = h
    w.created, _ = times(k, W, h)
    if w.created is None or w.created > named_at:
        w.why = f"pid {pid} was created at {w.created}, after it was named at {named_at}: not that process"
        k.CloseHandle(h)  # never watched or ended: it is another process
        w.handle = None
    return w


def survivors_at(held, deadline, then=5.0, exited_by=None):
    """Wait on every handle up to one fixed monotonic deadline; return the processes still running at it (each one's exit
    time is recorded on it). With `exited_by` (Unix seconds), a process that has exited but later than that is a survivor
    too. A survivor is then watched up to `then` seconds more, for the log only (the verdict stays the one at the
    deadline), so one still ending is told from one that stays; then any survivor is ended through its own handle, so no
    stray process outlives the test, and every handle is closed."""
    k, W = kernel()
    for w in held:
        if w.handle:
            k.WaitForSingleObject(w.handle, max(0, int((deadline - time.monotonic()) * 1000)))
    left = []
    for w in held:
        if w.handle:
            if k.WaitForSingleObject(w.handle, 0) == 0:
                _, w.exited = times(k, W, w.handle)
                # Binding can finish after the instant judged: that delay must not hide an exit that was late.
                if exited_by is not None and (w.exited is None or w.exited > exited_by):
                    left.append(w)
            else:
                left.append(w)
    at = time.time()
    after = time.monotonic() + then
    for w in left:
        w.bound = at
        if k.WaitForSingleObject(w.handle, max(0, int((after - time.monotonic()) * 1000))) == 0:
            _, w.exited = times(k, W, w.handle)
    for w in held:
        if w.handle:
            if w in left and not w.exited:
                k.TerminateProcess(w.handle, 1)
            k.CloseHandle(w.handle)  # w.handle keeps its (now closed) value: it says the process WAS held
    return left
