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
# A job file holds no more.
MOST_PARTS = 100


def part_command(plan, part):
    return [sys.executable, "-B", SCRIPT, "--part", part, "--plan", str(plan)]


def job(parts, plan):
    """The job file: one entry for each part, with its kind and the parts it waits for. Checks alone are no full suite."""
    entries = {}
    for part in parts:
        # A later run reads the receipts of a part, and those know the headers and projects a step read.
        entry = {"kind": part.kind, "run": part_command(plan, part.name), "cache": False}
        # What an earlier job ran has ended, and a test checks for itself that its build passed.
        if needs := [other.name for other in parts if other.name in part.needs]:
            entry["needs"] = needs
        entries[part.name] = entry
    return {"name": "native-gate", "failFast": False, **(FULL_SUITE if has_suites(parts) else {}), "parts": entries}


def has_suites(parts):
    return any(part.name.startswith(SUITES) for part in parts)


class InOrder:
    """Runs every part itself, in the order of the plan. A part whose need failed does not run."""

    def __init__(self, root):
        self.root = root

    def start(self, part, plan):
        return subprocess.run([*self.prefix(part), *part_command(plan, part.name)], cwd=self.root).returncode

    def prefix(self, part):
        return []

    def run(self, parts, plan):
        failed = set()
        for part in parts:
            if failed.intersection(part.needs):
                failed.add(part.name)
                continue
            print(f"native-gate: {part.name} started", flush=True)
            if self.start(part, plan) != 0:
                failed.add(part.name)


class Slots(InOrder):
    """Runs one part at a time, each in a slot of its own kind."""

    def __init__(self, root, program):
        super().__init__(root)
        self.program = program

    def prefix(self, part):
        return [self.program, "--kind", part.kind, "--label", f"native-gate: {part.name}", "--"]


class Job(Slots):
    """Runs the parts that do not wait for each other side by side, and then those that run alone."""

    def run(self, parts, plan):
        together = [part for part in parts if not part.alone]
        jobs = [together[start:start + MOST_PARTS] for start in range(0, len(together), MOST_PARTS)]
        for number, members in enumerate(jobs + [[part] for part in parts if part.alone], 1):
            if len(members) == 1 and not has_suites(members):
                super().run(members, plan)
                continue
            file = plan.with_name(f"job-{number}.json")
            write_json(file, job(members, plan))
            subprocess.run([self.program, "job", "--file", str(file)], cwd=self.root)


def choose_runner(root, ci):
    program = None if ci else shutil.which("build-slot")
    if program is None:
        return InOrder(root)
    # A command that holds a slot must not wait for another one, but each part is still timed under its kind.
    return Slots(root, program) if os.environ.get("BUILD_SLOT_HELD") else Job(root, program)
