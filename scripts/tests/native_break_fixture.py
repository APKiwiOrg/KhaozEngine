"""Build a small repository around a copy of the break runner and run it there."""

import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import threading

ROOT = Path(__file__).resolve().parents[2]
TOOLS = ("scripts/native-break.py", "scripts/native_break_clean.py", "scripts/native_break_cpp.py",
         "scripts/native_break_csharp.py", "scripts/native_break_faults.py", "scripts/native_break_guards.py",
         "scripts/native_break_objects.py", "scripts/native_break_runs.py", "scripts/native_break_work.py",
         "scripts/native_break_host.cs", "scripts/native_gate/object_store_folder.py",
         *(f"native/scripts/{name}.py" for name in
           ("check-native-dev-sources", "check-vendored-includes", "compile_commands", "native_compile_sources",
            "native_file_readers", "native_isa", "native_sub_builds", "ninja_qualification",
            "preprocess-gcc-for-cache")))
RESULT = re.compile(r"^(caught|survived|unclear|not run) \d+: (.*)$", re.M)
NAME = re.compile(r"([\w-]+)(?: \(([^)]*)\))?")


class Witness:
    """A named pipe that tells when a process has opened it to write and when the last one that did so is gone."""

    def __init__(self, path):
        os.mkfifo(path)
        self.path = path
        self.opened, self.closed = threading.Event(), threading.Event()
        threading.Thread(target=self._read, daemon=True).start()

    def _read(self):
        with self.path.open("rb") as pipe:
            self.opened.set()
            pipe.read()
            self.closed.set()


class Tree:
    """A repository in its own folder, with the lists and the work folder of the runner beside it."""

    def __init__(self, scratch, files):
        self.scratch = Path(scratch).resolve()
        self.root = self.scratch / "tree"
        self.work = self.scratch / "work"
        self.environment = {name: value for name, value in os.environ.items() if name != "BUILD_SLOT_RUN"}
        for name in TOOLS:
            files = {**files, name: (ROOT / name).read_text(encoding="utf-8")}
        for name, text in files.items():
            path = self.root / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(text, encoding="utf-8")

    def tool(self, *command):
        result = subprocess.run(command, cwd=self.root, env=self.environment, stdout=subprocess.PIPE,
                                stderr=subprocess.STDOUT, text=True)
        if result.returncode != 0:
            raise AssertionError(f"{command}: {result.stdout}")

    def write_list(self, name, faults, **defaults):
        """Write a list of faults, each a dictionary with the keys of the list, and return its path."""
        def rows(values):
            return "".join(f"{key} = {json.dumps(value)}\n" for key, value in values.items())

        path = self.scratch / f"{name}.toml"
        path.write_text(rows(defaults) + "".join(f"[[fault]]\n{rows(fault)}" for fault in faults), encoding="utf-8")
        return path

    def command(self, *arguments, work=None):
        return [sys.executable, "-B", str(self.root / "scripts/native-break.py"), *map(str, arguments),
                "--work", str(work or self.work)]

    def run(self, *arguments, work=None, **environment):
        """Return the exit status, the outcome of each fault and the output of a run."""
        result = subprocess.run(self.command(*arguments, work=work), cwd=self.root, env={**self.environment, **environment},
                                stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
        return result.returncode, self.outcomes(result.stdout), result.stdout

    @staticmethod
    def outcomes(output):
        return {name: reason or outcome for outcome, names in RESULT.findall(output) if names != "none"
                for name, reason in NAME.findall(names)}

    def state(self):
        """Return what a run may not change: every file and folder of the tree with its mode, size and time."""
        found = {}
        for path in sorted(self.root.rglob("*")):
            status = path.lstat()
            found[path.relative_to(self.root).as_posix()] = (status.st_mode, status.st_size, status.st_mtime_ns)
        return found

    def remove_work(self):
        shutil.rmtree(self.work, ignore_errors=True)
