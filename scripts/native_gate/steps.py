"""What every step of the gate has in common: its inputs, how it runs and when an earlier pass still stands."""

import contextlib
import functools
import math
import os
from pathlib import Path
import re
import subprocess
import sys
import time

from .shader_caches import shader_cache, user_caches
from .tools import DOTNET_ENVIRONMENT, result_environment
from .tree import digest

# A golden is only ever rewritten by hand, and a faulty platform test must not open a window on this desktop.
# No step takes the focus of the desktop. A configure with the warp switch registers a test that does.
# The gate reads Ninja's own count, which a status of the user would change.
STEP_ENVIRONMENT = {"KE_UPDATE_GOLDENS": "0", "KE_GPU_TESTS": None, "SDL_VIDEO_DRIVER": "offscreen", "KE_NATIVE_COCOA_WARP_TESTS": None,
                    "NINJA_STATUS": None, "PYTHONDONTWRITEBYTECODE": "1", **DOTNET_ENVIRONMENT}
LOOK_EVERY = 10


class StepFailed(Exception):
    """A step that ran and did not pass."""

    def __init__(self, reason, *, data=None, tests=()):
        super().__init__(reason)
        self.data = data
        self.tests = tests


class Unfinished(Exception):
    """A build that gave its slot back before it was done. Running the step again goes on with it."""

    # It has so much left that it belongs in a place for long work.
    cold = False


class Step:
    """One check with a verdict of its own. Subclasses say what decides it and how it runs."""

    kind = "test"
    estimated_seconds = None
    # A final run holds every file of this area in the key.
    area = "tree"

    def __init__(self, gate, name, **details):
        self.gate = gate
        self.name = name
        self.details = details

    def describe(self):
        return {"type": type(self).__name__, "name": self.name, "details": self.details}

    def files(self):
        """What a working run holds in the key instead."""
        return self.gate.area(self.area)

    def final_files(self):
        """What a final run holds in the key."""
        return self.gate.area(self.area)

    def tools(self):
        return []

    def environment(self):
        return {}

    def outside(self):
        """What else decides the result and is no file of the tree."""
        return None

    @functools.cached_property
    def inputs(self):
        """All that decides the result, as one digest for each kind."""
        gate, own = self.gate, self.environment()
        inherited = {name: value for name, value in result_environment().items() if name not in own and name not in STEP_ENVIRONMENT}
        parts = {
            "command": [type(self).__name__, self.details, gate.options.final], "gate scripts": gate.scripts,
            "files": self.final_files() if gate.options.final else self.files(),
            "tools": [gate.tools.system(), *self.tools()], "environment": [own, inherited], "outside": self.outside()}
        return {label: digest(value) for label, value in parts.items()}

    def receipt(self):
        """The receipt of a pass that still stands, or None."""
        return self.gate.receipts.find(self.name, self.inputs)

    def perform(self, log):
        """Run the step and return what a later step needs to know of it."""
        raise NotImplementedError

    def call(self, log, *command, environment=None, folder=None, check=True, budget=None, watch=None, draws=False):
        """Run a command into the log. A budget interrupts it after that many seconds, and a watch does when it raises."""
        command = [str(word) for word in command]
        started = time.monotonic()
        cache = shader_cache(user_caches()) if draws and self.gate.is_mac else contextlib.nullcontext({})
        with cache as selected, open(log, "ab") as output:
            variables = {**os.environ, **STEP_ENVIRONMENT, "TMPDIR": self.gate.temporary, **selected, **(environment or {})}
            variables = {name: value for name, value in variables.items() if value is not None}
            output.write(f"$ {' '.join(command)}\n".encode())
            output.flush()
            with self.gate.children.run(command, cwd=folder or self.gate.root, stdin=subprocess.DEVNULL, stdout=output,
                                        stderr=subprocess.STDOUT, env=variables) as process:
                code = self._wait(process, budget, watch)
                if code is None:
                    raise Unfinished(f"{Path(command[0]).name} goes on in the next part")
            output.write(f"exit {code} after {time.monotonic() - started:.1f}s\n".encode())
        if check and code != 0:
            raise StepFailed(f"{self._title(command)} exited with {code}")
        return code

    @staticmethod
    def _wait(process, budget, watch):
        """The exit code, or None when the time was up first."""
        end = math.inf if budget is None else time.monotonic() + budget
        while (left := end - time.monotonic()) > 0:
            pause = min(left, LOOK_EVERY if watch else math.inf)
            try:
                return process.wait(timeout=None if pause == math.inf else pause)
            except subprocess.TimeoutExpired:
                if watch:
                    watch()
        return None

    @staticmethod
    def _title(command):
        names = [Path(word).name for word in command[:4] if not word.startswith("-")]
        script = next((name for name in names[1:] if re.search(r"\.(?:py|sh)$", name)), None)
        return script or names[0]


def python(script, *arguments):
    return [sys.executable, "-B", script, *arguments]
