"""Run a test in a copy of its folder and within a time limit, and tell how it ended."""

import ctypes
import os
from pathlib import Path
import shutil
import signal
import subprocess
import sys

CONTROL_LIMIT = 180
SHORTEST_LIMIT = 60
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
            path.symlink_to(destination / target.relative_to(build))


def limit_for(seconds):
    """Return how long a test may take with a fault when it took these seconds without one."""
    return max(SHORTEST_LIMIT, 20 * seconds)


def descendants(process):
    table = subprocess.run(["ps", "-axo", "pid=,ppid="], check=True, capture_output=True, text=True).stdout
    children = {}
    for line in table.splitlines():
        child, parent = map(int, line.split())
        children.setdefault(parent, []).append(child)
    found = [process]
    for parent in found:
        found.extend(children.get(parent, []))
    return found


def end_tree(process):
    for started in descendants(process):
        try:
            os.kill(started, signal.SIGKILL)
        except ProcessLookupError:
            continue


def run_limited(command, limit, **options):
    """Run a test and return its exit status and output. The status is None when the limit ended all it had started."""
    process = subprocess.Popen(command, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                               text=True, errors="replace", **options)
    try:
        output, _ = process.communicate(timeout=limit)
        return process.returncode, output
    except subprocess.TimeoutExpired:
        end_tree(process.pid)
        output, _ = process.communicate()
        return None, output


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
