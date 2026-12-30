"""Run a test in a copy of its folder and within a time limit, and tell how it ended."""

from dataclasses import dataclass
import contextlib
import ctypes
import fcntl
import os
from pathlib import Path
import shutil
import signal
import subprocess
import sys
import tempfile

LIMIT = 60
CRASHES = {signal.SIGILL, signal.SIGTRAP, signal.SIGABRT, signal.SIGFPE, signal.SIGBUS, signal.SIGSEGV,
           signal.SIGSYS}


def share(source, destination):
    """Let macOS copy a file or a folder by sharing its blocks. Return whether it did."""
    paths = os.fsencode(source), os.fsencode(destination)
    return sys.platform == "darwin" and ctypes.CDLL(None).clonefile(*paths, 0) == 0


def clone(source, destination):
    if not share(source, destination):
        shutil.copytree(source, destination, symlinks=True)


def copy_outputs(build, destination):
    """Copy a CMake build without CMake's own folders. A link into the build leads into the copy."""
    def copy(source, target):
        if not share(source, target):
            shutil.copy2(source, target)

    shutil.copytree(build, destination, symlinks=True, ignore=shutil.ignore_patterns("CMakeFiles"), copy_function=copy)
    for path in [path for path in destination.rglob("*") if path.is_symlink()]:
        target = Path(os.readlink(path))
        if target.is_absolute() and target.is_relative_to(build):
            path.unlink()
            path.symlink_to(os.path.relpath(destination / target.relative_to(build), path.parent))


@dataclass(frozen=True)
class Trial:
    ending: str
    detail: str
    reached: bool = True
    cases: tuple = ()
    failure: tuple = ()
    within_margin: bool = True
    reported: bool = False


def prove(fault, attempt):
    """Only a repeatable change of outcome on the same entry can prove a fault."""
    evidence, caught, doubts, touched = [], False, False, False

    def report(verdict):
        evidence.extend(f"{name} [not run]" for name in fault.tests[len(evidence):])
        return verdict, " / ".join(evidence)

    for test in fault.tests:
        trials, reason = [], ""
        for broken in (False, True, False, True):
            trial = attempt(test, broken)
            trials.append(trial)
            if not broken and trial.ending != "passed":
                reason = f"failed without the fault, {trial.detail}"
            elif trial.ending not in ("passed", fault.expect):
                reason = f"unexpected {trial.ending}, {trial.detail}"
            elif trial.ending in ("passed", "failure") and trial.cases != trials[0].cases:
                reason = "different test cases"
            elif broken and trial.ending == "failure" and trials[-2].reported and not trial.reported:
                reason = "missing test result"
            elif broken and trial.ending == "hang" and not trials[-2].within_margin:
                reason = "clean run took over a third of the limit"
            elif broken and trial.ending != "passed" and not (trial.reached and trials[-2].reached):
                reason = "before reaching the fault"
            if reason:
                break
        labels = [{"passed": "pass", "failure": "fail"}.get(t.ending, t.ending) for t in trials]
        labels.extend(["-"] * (4 - len(labels)))
        if not reason:
            first, second = trials[1], trials[3]
            touched |= first.reached and second.reached
            if first.ending != second.ending or first.failure != second.failure:
                reason = f"inconsistent results ({first.detail} / {second.detail})"
            elif first.ending != "passed":
                caught = True
        detail = reason or ("did not fail" if trials[1].ending == "passed" else trials[1].detail)
        evidence.append(f"{test} [{', '.join(labels)}] {detail}".rstrip())
        if reason:
            if not broken or fault.is_csharp or len(trials) == 4:
                return report("unclear")
            doubts = True
        if caught and not fault.is_csharp:
            break
    outcome = "caught" if caught else "unclear" if doubts else "survived" if touched else "not reached"
    return report(outcome)


def descendants(process):
    listing = subprocess.Popen(["ps", "-axo", "pid=,ppid="], stdout=subprocess.PIPE, text=True)
    table, _ = listing.communicate()
    if listing.returncode:
        raise subprocess.CalledProcessError(listing.returncode, listing.args)
    children = {}
    for line in table.splitlines():
        child, parent = map(int, line.split())
        if child != listing.pid:
            children.setdefault(parent, []).append(child)
    found = [process]
    for parent in found:
        found.extend(children.get(parent, []))
    return found


def end_tree(process):
    """End a process and all it started, each stopped first, so that none can answer the end of a child."""
    stopped = []
    try:
        while running := [started for started in descendants(process) if started not in stopped]:
            for started in running:
                stopped.append(started)
                if started != os.getpid():
                    send(started, signal.SIGSTOP)
    finally:
        for started in reversed(stopped or [process]):
            send(started, signal.SIGKILL)


def send(process, number):
    # A process of another user refuses the signal, and the rest of the tree has to end all the same.
    with contextlib.suppress(ProcessLookupError, PermissionError):
        os.kill(process, number)


def close_writers(output):
    """A detached child can inherit the open file and its lock even after the process group ends."""
    try:
        fcntl.flock(output, fcntl.LOCK_EX | fcntl.LOCK_NB)
        return
    except BlockingIOError:
        pass
    if sys.platform == "linux":
        writers = (int(path.parts[2]) for path in Path("/proc").glob("[0-9]*/fd/[12]")
                   if os.path.realpath(path) == output.name)
    else:
        # PROC_UID_ONLY limits the search to this user and the private output identifies the test.
        lookup = ctypes.CDLL("libproc.dylib").proc_listpidspath
        pids = (ctypes.c_int * 4096)()
        count = lookup(4, os.getuid(), os.fsencode(output.name), 0, pids, ctypes.sizeof(pids))
        if count < 0:
            raise OSError("cannot identify the processes holding the test output")
        writers = pids[:count // ctypes.sizeof(ctypes.c_int)]
    for pid in set(writers) - {os.getpid()}:
        try:
            os.kill(pid, signal.SIGKILL)
        except ProcessLookupError:
            pass


def expired(*_):
    raise TimeoutError


def run_limited(command, limit, **options):
    """Wait for the command itself, even if a descendant still holds its output open."""
    with tempfile.NamedTemporaryFile() as output:
        with open(output.name, "wb") as writer:
            fcntl.flock(writer, fcntl.LOCK_EX)
            process = subprocess.Popen(command, stdin=subprocess.DEVNULL, stdout=writer, stderr=subprocess.STDOUT,
                                       process_group=0, **options)
        # A timed Popen.wait polls with up to 50 ms of delay per short invocation.
        previous = signal.signal(signal.SIGALRM, expired)
        try:
            signal.setitimer(signal.ITIMER_REAL, limit)
            try:
                status = process.wait()
            finally:
                signal.setitimer(signal.ITIMER_REAL, 0)
        except TimeoutError:
            status = None
            end_tree(process.pid)
            process.wait()
        finally:
            signal.signal(signal.SIGALRM, previous)
            try:
                os.killpg(process.pid, signal.SIGKILL)
            except (ProcessLookupError, PermissionError):
                # A group can disappear or lose its signalable members after the timeout cleanup.
                if process.returncode is None:
                    raise
            process.wait()
            close_writers(output)
        return status, output.read().decode(errors="replace")


def ending_of(status, limit):
    """Return passed, failure, crash or hang, or lost for an end that says nothing about the test, and its detail."""
    if status is None:
        return "hang", f"no end in {limit:.0f} s"
    # A shell reports a signal as 128 and its number, and 126 or 127 for a program that did not start.
    number = -status if status < 0 else max(status - 128, 0)
    if status in (126, 127) or number:
        known = number in set(signal.Signals)
        return "crash" if number in CRASHES else "lost", signal.Signals(number).name if known else f"exit {status}"
    return "failure" if status else "passed", f"exit {status}"


def last_lines(text, count=12):
    return "\n".join(line[:300] for line in text.strip().splitlines()[-count:])


def first_error(output):
    lines = output.strip().splitlines()
    return next((line for line in lines if "error" in line), lines[-1] if lines else "no message")[:300]
