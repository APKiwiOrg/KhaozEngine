"""Run a test in a copy of its folder and within a time limit, and tell how it ended."""

from contextlib import contextmanager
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


@contextmanager
def fresh(run, source):
    """Recreate the same paths for each invocation, even for tests that remember their current directory."""
    scratch = run / "test"
    scratch.mkdir()
    try:
        folder = scratch / "build"
        clone(source, folder)
        home, temporary = scratch / "home", scratch / "tmp"
        home.mkdir()
        temporary.mkdir()
        environment = dict(os.environ, HOME=str(home), USERPROFILE=str(home), DOTNET_CLI_HOME=str(home),
                           XDG_CACHE_HOME=str(home / ".cache"), XDG_CONFIG_HOME=str(home / ".config"),
                           XDG_DATA_HOME=str(home / ".local/share"), TMPDIR=str(temporary), TEMP=str(temporary),
                           TMP=str(temporary), PWD=str(folder))
        yield scratch, folder, environment
    finally:
        shutil.rmtree(scratch)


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
    for started in reversed(descendants(process)):
        try:
            os.kill(started, signal.SIGKILL)
        except ProcessLookupError:
            continue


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


def run_limited(command, limit, **options):
    """Wait for the command itself, even if a descendant still holds its output open."""
    with tempfile.NamedTemporaryFile() as output:
        with open(output.name, "wb") as writer:
            fcntl.flock(writer, fcntl.LOCK_EX)
            process = subprocess.Popen(command, stdin=subprocess.DEVNULL, stdout=writer, stderr=subprocess.STDOUT,
                                       process_group=0, **options)
        try:
            status = process.wait(timeout=limit)
        except subprocess.TimeoutExpired:
            status = None
            end_tree(process.pid)
            process.wait()
        finally:
            try:
                os.killpg(process.pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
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
