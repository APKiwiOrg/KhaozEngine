"""Run parts as separate jobs through build-slot where it is installed, and one after another anywhere else."""

import os
import shutil
import subprocess
import sys

from .receipts import write_json

SCRIPT = "scripts/native-gate.py"


def part_command(plan, part):
    return [sys.executable, "-B", SCRIPT, "--part", part, "--plan", str(plan)]


def job(parts, plan):
    """The job file: one entry for each part, with its kind and the parts it waits for."""
    entries = {}
    for part in parts:
        # A later run reads the receipts of a part, and those know the headers and projects a step read.
        entry = {"kind": part.kind, "run": part_command(plan, part.name), "cache": False}
        if part.needs:
            entry["needs"] = part.needs
        entries[part.name] = entry
    return {"name": "native-gate", "failFast": False, "parts": entries}


class InOrder:
    """Runs every part itself, in the order of the plan. A part whose need failed does not run."""

    def __init__(self, root, prefix=None):
        self.root = root
        self.prefix = prefix or (lambda part: [])

    def run(self, parts, plan):
        failed = set()
        for part in parts:
            if failed.intersection(part.needs):
                failed.add(part.name)
                continue
            print(f"native-gate: {part.name} started", flush=True)
            if subprocess.run([*self.prefix(part), *part_command(plan, part.name)], cwd=self.root).returncode != 0:
                failed.add(part.name)


class Slots(InOrder):
    """Runs one part at a time, each in a slot of its own kind."""

    def __init__(self, root, program):
        super().__init__(root, lambda part: [program, "--kind", part.kind, "--label", f"native-gate: {part.name}", "--"])


class Job(Slots):
    """Runs the parts that do not wait for each other side by side."""

    def __init__(self, root, program):
        super().__init__(root, program)
        self.program = program

    def run(self, parts, plan):
        if len(parts) == 1:
            super().run(parts, plan)
            return
        file = plan.with_name("job.json")
        write_json(file, job(parts, plan))
        if subprocess.run([self.program, "job", "--check", "--file", str(file)], cwd=self.root,
                          stdout=subprocess.DEVNULL).returncode != 0:
            super().run(parts, plan)
            return
        subprocess.run([self.program, "job", "--file", str(file)], cwd=self.root)


def choose_runner(root, ci):
    program = None if ci else shutil.which("build-slot")
    if program is None:
        return InOrder(root)
    # A command that holds a slot must not wait for another one, but each part is still timed under its kind.
    return Slots(root, program) if os.environ.get("BUILD_SLOT_HELD") else Job(root, program)
