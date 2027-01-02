"""Run parts as separate jobs through build-slot where it is installed, and one after another anywhere else."""

import os
import shutil
import subprocess
import sys

from .receipts import write_json

SCRIPT = "scripts/native-gate.py"
# A machine runs one full suite of the engine at a time, whichever worktree starts it.
FULL_SUITE = {"exclusive": "full-suite:APKiwiOrg/KhaozEngine", "heavyWork": True}
SUITES = ("managed-", "gpu-")


def part_command(plan, part):
    return [sys.executable, "-B", SCRIPT, "--part", part, "--plan", str(plan)]


def job(parts, plan):
    """The job file: one entry for each part, with its kind and the parts it waits for. Checks alone are no full suite."""
    entries = {}
    for part in parts:
        # A later run reads the receipts of a part, and those know the headers and projects a step read.
        entry = {"kind": part.kind, "run": part_command(plan, part.name), "cache": False}
        if part.needs:
            entry["needs"] = part.needs
        if part.heavy:
            entry["heavy"] = True
        # The name tells who reads the queue that this one is long by nature.
        entries[f"{part.name} cold" if part.heavy else part.name] = entry
    group = FULL_SUITE if any(part.name.startswith(SUITES) for part in parts) else {}
    return {"name": "native-gate", "failFast": False, **group, "parts": entries}


class InOrder:
    """Runs every part itself, in the order of the plan. A part whose need failed does not run."""

    def __init__(self, root, stdout=None):
        self.root = root
        self.stdout = stdout

    def start(self, part, plan):
        return subprocess.run(part_command(plan, part.name), cwd=self.root, stdout=self.stdout).returncode

    def run(self, parts, plan):
        failed = set()
        for part in parts:
            if failed.intersection(part.needs):
                failed.add(part.name)
                continue
            print(f"native-gate: {part.name} started", file=self.stdout, flush=True)
            if self.start(part, plan) != 0:
                failed.add(part.name)


class Job:
    """Gives each part a slot of its own kind. Parts that do not wait for each other run side by side."""

    def __init__(self, root, program, stdout=None):
        self.root = root
        self.program = program
        self.stdout = stdout

    def run(self, parts, plan):
        file = plan.with_name("job.json")
        write_json(file, job(parts, plan))
        subprocess.run([self.program, "job", "--file", str(file)], cwd=self.root, stdout=self.stdout)


def choose_runner(root, ci, *, stdout=None):
    """A command that holds a slot must not wait for another one."""
    program = None if ci or os.environ.get("BUILD_SLOT_HELD") else shutil.which("build-slot")
    return Job(root, program, stdout) if program else InOrder(root, stdout)
