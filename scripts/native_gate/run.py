"""Plan a gate, run its parts and say what became of every step."""

from datetime import datetime
import os
import shutil
import time

from .gate import Gate, Options
from .jobs import choose_runner
from .parts import exclusive, read_results, run_part
from .planner import Planner, make_step, native_part, needs_native_build
from .receipts import read_json, write_json
from .steps import StepFailed
from .tools import cache_folder
from .tree import GateError, Tree

MOST_SLICES = 20
LISTED = 12
CUT_SHORT = "its part ended before it was done"


class Summary:
    """The verdict on every step, in the order it was planned."""

    def __init__(self, gate):
        self.gate = gate
        self.rows = []
        self.left_out = []
        self.partial = False

    def add(self, part, step, result):
        self.rows.append({"part": part, "step": step, **result})

    @property
    def passed(self):
        return all(row["state"] in ("passed", "unchanged") for row in self.rows)

    def show(self, elapsed):
        gate = self.gate
        for state in ("unchanged", "passed", "failed", "not run"):
            rows = [row for row in self.rows if row["state"] == state]
            if not rows:
                continue
            print(f"\n{state} ({len(rows)})")
            for row in rows if state != "unchanged" else rows[:LISTED]:
                print(f"  {row['step']}{self._detail(row)}")
            if state == "unchanged" and len(rows) > LISTED:
                print(f"  and {len(rows) - LISTED} more, all in {gate.run.relative_to(gate.root)}/summary.json")
        if self.left_out:
            print(f"\nnot covered here ({len(self.left_out)})")
            for line in sorted(set(self.left_out)):
                print(f"  {line}")
        kind = "final" if gate.options.final else "working"
        verdict = "passed" if self.passed else "FAILED"
        if self.passed and self.partial:
            verdict = "passed in part"
        print(f"\nnative-gate: {verdict}, {kind} run of {len(self.rows)} steps on preset {gate.preset} "
              f"against {gate.fork[:12]} in {elapsed:.0f}s")

    @staticmethod
    def _detail(row):
        if row["state"] == "unchanged":
            return f": passed {row['passed']} at {row['head'][:9]}, {row['receipt']}"
        if row["state"] == "not run":
            return f": {row['reason']}"
        detail = f": {row['seconds']:.1f}s"
        data = row.get("data") or {}
        if "tests" in data:
            skipped = f", {data['skipped']} skipped" if data.get("skipped") else ""
            detail += f", {data['tests']} tests{skipped}"
        if data.get("note"):
            detail += f", {data['note']}"
        if data.get("known failures"):
            detail += f", {len(data['known failures'])} known failures"
        if row.get("reason"):
            detail += f", {row['reason']}"
        if row["state"] == "failed":
            detail += f"\n    log {row['log']}"
        for site in data.get("sites", ())[:5]:
            detail += f"\n    warning {site}"
        return detail


def list_steps(root, options):
    """Print what a run would do, without running it."""
    gate = Gate(root, options, "list")
    if needs_native_build(gate) and not native_part(gate).steps[0].receipt():
        print("native-build: native build")
        print("The other steps are planned from its dependency log, once it is built")
        return 0
    plan = Planner(gate).make()
    for part in plan.parts:
        print(f"{part.name} ({part.kind}{', after ' + ', '.join(part.needs) if part.needs else ''})")
        for step in part.steps:
            print(f"  {step.name}: {gate.receipts.explain(step.name, step.inputs())}")
    print(f"unchanged: {len(plan.unchanged)} steps")
    for line in sorted(set(plan.left_out)):
        print(f"not covered here: {line}")
    return 0


def run_gate(root, options):
    started = time.monotonic()
    name = f"{datetime.now():%m%d-%H%M%S}-{os.getpid()}"
    gate = Gate(root, options, name)
    with exclusive(gate.state / "locks", ["the gate"]):
        return _run(gate, options, name, started)


def _run(gate, options, name, started):
    runner = choose_runner(gate.root, gate.ci)
    summary = Summary(gate)
    files = gate.tree.files
    if not gate.changed:
        print(f"native-gate: nothing changed since {gate.fork[:12]}")
        return 0
    _drop_old_runs(gate)
    if needs_native_build(gate) and not _build_native(gate, runner, summary):
        return _finish(gate, options, summary, started)
    gate.renew_build()
    plan = Planner(gate).make()
    summary.left_out, summary.partial = plan.left_out, plan.partial
    for step, receipt in plan.unchanged:
        path = gate.receipts.path(step.name, step.inputs().key).relative_to(gate.root).as_posix()
        summary.add("", step.name, {"state": "unchanged", "passed": receipt["passed"], "head": receipt["head"],
                                    "receipt": path, "data": receipt["data"], "seconds": 0})
    if plan.parts:
        count = sum(len(part.steps) for part in plan.parts)
        print(f"native-gate: {count} steps in {len(plan.parts)} parts, {len(plan.unchanged)} steps unchanged", flush=True)
        runner.run(plan.parts, _write_plan(gate, options, name, plan.parts))
        for part in plan.parts:
            _collect(gate, part, summary)
    _judge_suites(gate, plan.suites, summary)
    if Tree(gate.root).files != files:
        summary.add("", "the working tree", {"state": "failed", "seconds": 0, "log": "none",
                                             "reason": "it changed while the gate ran, so run the gate again"})
    _remember(gate, summary)
    return _finish(gate, options, summary, started)


def _finish(gate, options, summary, started):
    write_json(gate.run / "summary.json", {"passed": summary.passed, "options": options.record(), "base": gate.fork,
                                           "steps": summary.rows, "left out": summary.left_out})
    summary.show(time.monotonic() - started)
    return 0 if summary.passed else 1


def _build_native(gate, runner, summary):
    """Build first, since the dependency log and the library decide what the other steps have to do."""
    part = native_part(gate)
    step, = part.steps
    if receipt := step.receipt():
        path = gate.receipts.path(step.name, step.inputs().key).relative_to(gate.root).as_posix()
        summary.add(part.name, step.name, {"state": "unchanged", "passed": receipt["passed"], "head": receipt["head"],
                                           "receipt": path, "data": receipt["data"], "seconds": 0})
        return True
    plan = _write_plan(gate, gate.options, gate.run.name, [part])
    seconds = 0
    for _ in range(MOST_SLICES):
        (gate.run / "results" / f"{part.name}.json").unlink(missing_ok=True)
        runner.run([part], plan)
        results, finished = read_results(gate.run, part.name)
        result = results.get(step.name)
        seconds += result["seconds"] if result else 0
        if not result or result["state"] != "unfinished":
            break
    if result and not finished:
        result = {**result, "state": "failed", "reason": CUT_SHORT}
    elif result and result["state"] == "unfinished":
        result = {**result, "state": "failed"}
    summary.add(part.name, step.name, {**result, "seconds": seconds} if result else _missing(part))
    return summary.passed


def _write_plan(gate, options, name, parts):
    path = gate.run / "plan.json"
    write_json(path, {"options": options.record(), "run": name, "base": gate.fork,
                      "parts": {part.name: part.describe() for part in parts}})
    return path


def _missing(part):
    return {"state": "not run", "seconds": 0, "log": "none",
            "reason": f"{part.name} did not run" + (f", it needs {', '.join(part.needs)}" if part.needs else "")}


def _collect(gate, part, summary):
    results, finished = read_results(gate.run, part.name)
    for step in part.steps:
        summary.add(part.name, step.name, results.get(step.name) or _missing(part))
    if results and not finished:
        summary.add(part.name, f"{part.name} as a whole", {"state": "failed", "seconds": 0, "log": "none", "reason": CUT_SHORT})


def _judge_suites(gate, suites, summary):
    """Hold a suite that ran in several parts against its roster once all parts are in."""
    rows = {row["step"]: row for row in summary.rows}
    for name, suite in suites.items():
        members = [rows.get(step) for step in suite["steps"]]
        if not all(member and member["state"] in ("passed", "unchanged") for member in members):
            continue
        cases = [case for member in members for case in member["data"]["cases"]]
        try:
            gate.rosters.judge(suite["suite"], cases)
            result = {"state": "passed", "seconds": 0, "data": {"tests": len(cases)}}
        except StepFailed as error:
            result = {"state": "failed", "seconds": 0, "reason": str(error), "log": "none"}
        summary.add("", f"{name} roster", result)


def _remember(gate, summary):
    """Keep step times and class times, which shape the parts of the next run and never a verdict."""
    if not gate.receipts.enabled:
        return
    timings, classes = {}, {}
    for row in summary.rows:
        if row["state"] == "passed":
            timings[row["step"]] = row["seconds"]
            for name, seconds in (row.get("data") or {}).get("classes", {}).items():
                suite = row["step"].rstrip("0123456789").strip()
                classes.setdefault(suite, {})[name] = seconds
    measured = {"timings.json": timings, **{f"classes/{suite.replace(' ', '-')}.json": found for suite, found in classes.items()}}
    for folder in (gate.state, cache_folder()):
        for name, found in measured.items():
            write_json(folder / name, {**(read_json(folder / name) or {}), **found})


def _drop_old_runs(gate, kept=10):
    runs = gate.state / "runs"
    if runs.is_dir():
        for old in sorted(runs.iterdir(), key=lambda path: path.stat().st_mtime, reverse=True)[kept:]:
            shutil.rmtree(old, ignore_errors=True)


def run_planned_part(root, name, plan_path):
    """Run one part of a written plan, as its own process."""
    plan = read_json(plan_path)
    if not plan or name not in plan["parts"]:
        raise GateError(f"{plan_path} has no part {name}")
    gate = Gate(root, Options(**plan["options"]), plan["run"])
    if gate.fork != plan["base"]:
        raise GateError(f"The base moved from {plan['base'][:12]} to {gate.fork[:12]}. Run the gate again")
    return 0 if run_part(gate, name, plan["parts"][name], make_step) else 1
