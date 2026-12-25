"""Run a test in a copy of its folder and within a time limit."""

import ctypes
import os
import shutil
import signal
import subprocess
import sys

CONTROL_LIMIT = 180
SHORTEST_LIMIT = 60


def clone(source, destination):
    """Copy a folder without CMake's objects, or share all its blocks where macOS can."""
    if sys.platform == "darwin" and ctypes.CDLL(None).clonefile(os.fsencode(source), os.fsencode(destination), 0) == 0:
        return
    shutil.copytree(source, destination, symlinks=True, ignore=shutil.ignore_patterns("CMakeFiles"))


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


def last_lines(text, count=12):
    return "\n".join(line[:300] for line in text.strip().splitlines()[-count:])


def first_error(output):
    lines = output.strip().splitlines()
    return next((line for line in lines if "error" in line), lines[-1] if lines else "no message")[:300]
