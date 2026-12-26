"""What every step of the gate has in common: its inputs, how it runs and when an earlier pass still stands."""

import os
from pathlib import Path
import re
import subprocess
import sys
import time

from .binaries import stamp
from .receipts import Inputs
from .tools import DOTNET_ENVIRONMENT, result_environment

# A golden is only ever rewritten by hand, and a faulty platform test must not open a window on this desktop.
STEP_ENVIRONMENT = {"KE_UPDATE_GOLDENS": "0", "SDL_VIDEO_DRIVER": "offscreen", "PYTHONDONTWRITEBYTECODE": "1", **DOTNET_ENVIRONMENT}


class StepFailed(Exception):
    """A step that ran and did not pass."""


class Unfinished(Exception):
    """A build that gave its slot back before it was done. Running the step again goes on with it."""


class Step:
    """One check with a verdict of its own. Subclasses say what it reads and how it runs."""

    kind = "test"

    def __init__(self, gate, name, **details):
        self.gate = gate
        self.name = name
        self.details = details
        self._inputs = None

    def describe(self):
        return {"type": type(self).__name__, "name": self.name, "details": self.details}

    def inputs(self):
        """What this step reads, as it was when it was first asked."""
        if self._inputs is None:
            self._inputs = self.read()
        return self._inputs

    def read(self):
        raise NotImplementedError

    def reads(self, path):
        """Tell whether a changed or removed path can change the result."""
        return self.inputs().holds(path)

    def perform(self, log):
        """Run the step and return what a later step needs to know of it."""
        raise NotImplementedError

    def outputs(self):
        """Files the step leaves for others. A receipt counts only while they are as the pass left them."""
        return []

    def base_inputs(self, *tools, environment=None):
        gate = self.gate
        inputs = Inputs().files("gate scripts", gate.scripts)
        inputs.value("command", [type(self).__name__, self.details, environment or {}])
        inputs.value("environment", {name: value for name, value in result_environment().items()
                                     if name not in (environment or {}) and name not in STEP_ENVIRONMENT})
        return inputs.value("tools", [gate.tools.system(), *tools])

    def receipt(self):
        """The receipt of a pass that still stands, or None."""
        receipt = self.gate.receipts.find(self.name, self.inputs())
        if receipt and receipt["data"].get("outputs", {}) == self.stamps():
            return receipt
        return None

    def stamps(self):
        return {str(path): stamp(self.gate.root / path) for path in self.outputs()}

    def call(self, log, *command, environment=None, folder=None, check=True, budget=None):
        """Run a command into the log. With a budget it is interrupted after that many seconds."""
        command = [str(word) for word in command]
        started = time.monotonic()
        variables = {**os.environ, **STEP_ENVIRONMENT, **(environment or {})}
        variables = {name: value for name, value in variables.items() if value is not None}
        with open(log, "ab") as output:
            output.write(f"$ {' '.join(command)}\n".encode())
            output.flush()
            with self.gate.children.run(command, cwd=folder or self.gate.root, stdin=subprocess.DEVNULL, stdout=output,
                                        stderr=subprocess.STDOUT, env=variables) as process:
                try:
                    code = process.wait(timeout=budget)
                except subprocess.TimeoutExpired:
                    raise Unfinished(f"{Path(command[0]).name} goes on in the next part") from None
            output.write(f"exit {code} after {time.monotonic() - started:.1f}s\n".encode())
        if check and code != 0:
            raise StepFailed(f"{self._title(command)} exited with {code}")
        return code

    @staticmethod
    def _title(command):
        names = [Path(word).name for word in command[:4] if not word.startswith("-")]
        script = next((name for name in names[1:] if re.search(r"\.(?:py|sh)$", name)), None)
        return script or names[0]


def python(script, *arguments):
    return [sys.executable, "-B", script, *arguments]
