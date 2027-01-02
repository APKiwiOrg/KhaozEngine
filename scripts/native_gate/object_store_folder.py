"""Use a build folder whose objects come from the object store of the native gate.

A precompiled header of such a folder only refers to what the store holds. After somebody emptied the store no compile
could read it, so the headers are compiled once more beside the build, which puts that back and leaves the folder alone.
"""

from concurrent.futures import ThreadPoolExecutor
import contextlib
import fcntl
import json
from pathlib import Path
import shlex
import subprocess
import sys
import tempfile

# scripts/native_gate/object_store.cmake writes the first one, and the gate the second one.
LAUNCHER_RECORD = "khaoz-object-launcher.txt"
FILL_RECORD = "khaoz-object-fill.txt"
HEADER = "cmake_pch."


def launcher(folder):
    """What starts each compile of a build folder that takes objects from the store, or nothing."""
    record = folder / LAUNCHER_RECORD
    return record.read_text(encoding="utf-8").splitlines() if record.is_file() else []


@contextlib.contextmanager
def lock(root, kind, wait=False):
    """Builds share the store, and who empties it needs it alone. A build waits, and who empties it gets None or waits as well."""
    root.mkdir(parents=True, exist_ok=True)
    with open(root / "lock", "a+", encoding="utf-8") as file:
        try:
            fcntl.flock(file, kind if wait or kind == fcntl.LOCK_SH else kind | fcntl.LOCK_NB)
        except BlockingIOError:
            file = None
        yield file


def filled(objects):
    """What tells one filling of the store from the next. The file system gives the number of a folder only once."""
    return str(objects.stat().st_ino) if objects.exists() else ""


def emptied(folder):
    """Whether the store is another one than the one that holds the headers of this build."""
    record, start = folder / FILL_RECORD, launcher(folder)
    return bool(start) and (not record.is_file() or record.read_text(encoding="utf-8") != filled(Path(start[1])))


def fill(folder):
    """Compile every precompiled header of the build into the store and return their number."""
    start = launcher(folder)
    entries = json.loads((folder / "compile_commands.json").read_text(encoding="utf-8"))
    headers = [entry for entry in entries if Path(entry["file"]).name.startswith(HEADER)]
    with tempfile.TemporaryDirectory() as beside, ThreadPoolExecutor(8) as pool:
        def compile(numbered):
            number, entry = numbered
            words = shlex.split(entry["command"])
            output = words.index("-o") + 1
            if not (Path(entry["directory"]) / words[output]).exists():
                return False
            words[output] = f"{beside}/{number}.pch"
            # A header that does not compile any more is the build's to report.
            return subprocess.run([*start, *words], cwd=entry["directory"], stdout=subprocess.DEVNULL,
                                  stderr=subprocess.DEVNULL).returncode == 0

        return sum(pool.map(compile, enumerate(headers)))


@contextlib.contextmanager
def held(folder):
    """Keep the store of this build folder from being emptied, and its headers in it. Nothing to do for a plain build."""
    start = launcher(folder)
    if not start:
        yield
        return
    with lock(Path(start[1]).parents[1], fcntl.LOCK_SH):
        if emptied(folder):
            fill(folder)
        yield


def main():
    folder = Path(sys.argv[1]).resolve()
    with lock(Path(launcher(folder)[1]).parents[1], fcntl.LOCK_SH):
        count = fill(folder)
        (folder / FILL_RECORD).write_text(filled(Path(launcher(folder)[1])), encoding="utf-8")
    print(f"{count} precompiled headers put back into the object store, which is another one than at the last build")


if __name__ == "__main__":
    main()
