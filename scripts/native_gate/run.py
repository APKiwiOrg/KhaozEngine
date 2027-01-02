"""Plan a gate, run its parts and say what became of every step."""

from dataclasses import asdict
from datetime import datetime
from pathlib import Path
import shutil
import time

from .gate import STATE, Gate, Options
from .include_check import OPEN, RED, ask
from .jobs import choose_runner
from .locks import run_lock
from .parts import read_results, receipt_path, run_part
from .planner import Plan, Planner, make_step, native_part
from .receipts import read_json, write_json
from .steps import StepFailed
from .timings import class_file, remember
from .tree import GateError

LISTED = 12
# Seconds from which a step says what it shared the machine with.
LONG = 60
# A build that is not done after so many goes on in a heavy place, however little it seems to have left.
MOST_SLICES = 4
CUT_SHORT = "its part ended before it was done"
PASSED, FAILED, IN_PART, INCLUDES_OPEN = 0, 1, 3, 4
VERDICTS = {PASSED: "passed", FAILED: "FAILED", IN_PART: "passed in part, which is not evidence",
            INCLUDES_OPEN: "passed here with an open include check, which is not evidence"}


class Summary:
    """The verdict on every step, in the order it was planned."""

    def __init__(self, gate):
        self.gate = gate
        self.head = gate.tree.head
        self.rows = []
        self.interrupted_parts = set()
        self.plan = Plan()
        self.includes = None

    def add(self, part, step, result):
        self.rows.append({"part": part, "step": step, **result})

    def fail(self, part, step, reason):
        self.add(part, step, {"state": "failed", "seconds": 0, "log": "none", "reason": reason})

    def unchanged(self, part, step, receipt):
        self.add(part, step.name, {"state": "unchanged", "passed": receipt["passed"], "head": receipt["head"],
                                   "receipt": receipt_path(self.gate, step), "data": receipt["data"], "seconds": 0})

    @property
    def code(self):
        includes = self.includes.state if self.includes else None
        if includes == RED or not all(row["state"] in ("passed", "unchanged") for row in self.rows):
            return FAILED
        if self.plan.notes.partial:
            return IN_PART
        return INCLUDES_OPEN if includes == OPEN else PASSED

    def notes(self):
        notes = self.plan.notes
        skipped = sorted({name for row in self.rows for name in (row.get("data") or {}).get("skipped classes", ())})
        return {"known failures that did not fail": [test for row in self.rows for test in (row.get("data") or {}).get("fixed", ())],
                "selected script test classes": notes.script_classes,
                "left out of this run": notes.partial, "left to --final": notes.later,
                "left to Product CI": [*notes.hosted, *(f"{name}: all its tests were skipped here" for name in skipped)],
                "precompiled headers, which this run builds and no job of Product CI does": notes.only_here,
                "precompiled headers, which neither this run nor Product CI builds": notes.by_nobody,
                "to start by hand, one after the other because a new run on a branch cancels the last": notes.by_hand}

    def show(self, elapsed):
        gate = self.gate
        for state in ("unchanged", "passed", "failed", "not run"):
            rows = [row for row in self.rows if row["state"] == state]
            shown = rows[:LISTED] if state == "unchanged" else rows
            lines = _by_part(rows) if state == "not run" else [f"{row['step']}{self._detail(row)}" for row in shown]
            _show(state, lines, len(rows))
            if len(shown) < len(rows):
                print(f"  and {len(rows) - len(shown)} more, all in {gate.run.relative_to(gate.root)}/summary.json")
        self.show_notes()
        kind = "final" if gate.options.final else "working"
        verdict = VERDICTS[self.code]
        if tolerated := sum((row.get("data") or {}).get("known failures", 0) for row in self.rows):
            verdict += f", {tolerated} known failures"
        if self.plan.notes.by_hand and self.code != FAILED:
            verdict += ", but the change still needs a full hosted GPU run"
        if gate.options.go_on:
            verdict += f". The tests did not wait for the checks, because {gate.options.go_on}"
        print(f"\nnative-gate: {verdict}. {kind.capitalize()} run of {len(self.rows)} steps at {self.head[:12]} against "
              f"{gate.fork[:12]} on preset {gate.preset} in {elapsed:.0f}s")
        if self.includes:
            print(f"Include check: {self.includes.state}. {self.includes.text}. {self.includes.address}".rstrip())
        if self.code == INCLUDES_OPEN and gate.receipts.enabled:
            print("Run --final again once that job is green. It takes the steps that passed here from their receipts")
        if gate.options.final and self.plan.notes.by_hand:
            print("Start a hosted GPU run once Build: native-<rid> of its platform is green in the Product CI run of this commit, "
                  "because its jobs have no native build of their own. Its last job waits for the native tests of that run.")
        if not gate.options.final:
            print("A working run chooses its steps by folders and names, so it can miss a test. --final decides")

    def show_notes(self):
        for title, lines in self.notes().items():
            _show(title, lines)

    @staticmethod
    def _detail(row):
        if row["state"] == "unchanged":
            return f": passed {row['passed']} at {row['head'][:9]}, {row['receipt']}"
        detail = f": {row['seconds']:.1f}s"
        data = row.get("data") or {}
        if "tests" in data:
            skipped = f", {data['skipped']} skipped" if data.get("skipped") else ""
            detail += f", {data['tests']} tests{skipped}"
        if data.get("objects"):
            detail += f", {data['objects']}"
        if data.get("known failures"):
            detail += f", {data['known failures']} known failures"
        if row["seconds"] >= LONG and (machine := row.get("machine")):
            load, parts = (" to ".join(f"{moment[name]}" for moment in machine) for name in ("load", "parts"))
            detail += f", load {load}, {parts} parts at once"
        if row.get("reason"):
            detail += f", {row['reason']}"
        if row["state"] == "failed":
            detail += f"\n    log {row['log']}"
        return detail


def _by_part(rows):
    steps = {}
    for row in rows:
        steps.setdefault((row["part"], row["reason"]), []).append(row["step"])
    return [f"{reason}: {', '.join(names)}" for (_, reason), names in steps.items()]


def _show(title, lines, count=None):
    if lines:
        print(f"\n{title} ({count or len(lines)})")
        for line in lines:
            print(f"  {line}")


def _open(root, options, name):
    """The state of a run, or an error when it could give no verdict."""
    gate = Gate(root, options, name)
    if options.final and (dirty := sorted(gate.tree.changed_since("HEAD"))):
        more = f" and {len(dirty) - LISTED} more" if len(dirty) > LISTED else ""
        raise GateError(f"A final run is evidence about a commit, and HEAD does not hold {', '.join(dirty[:LISTED])}{more}")
    if not gate.changed:
        raise GateError(f"{options.base} already holds this tree, so there is nothing to check. Name the commit you left with --base")
    return gate


def list_steps(root, options):
    """Print what a run would do, without running it."""
    with run_lock(Path(root) / STATE, "list"):
        gate = _open(root, options, "list")
        summary = Summary(gate)
        plan = _plan(gate, lambda: native_part(gate).steps[0].receipt())
        if plan is None:
            print("native-build: native build\nThe other steps are planned from its dependency log, once it is built")
            return PASSED
        summary.plan = plan
        for part in plan.parts:
            print(f"{part.name} ({part.kind}, about {part.seconds:.0f}s{', after ' + ', '.join(part.needs) if part.needs else ''})")
            for step in part.steps:
                print(f"  {step.name}: {gate.receipts.explain(step.name, step.inputs)}")
        print(f"{sum(len(part.steps) for part in plan.parts)} steps in {len(plan.parts)} parts, about "
              f"{sum(part.seconds for part in plan.parts):.0f}s, and {len(plan.unchanged)} steps unchanged")
        summary.show_notes()
    return PASSED


def run_gate(root, options):
    started = time.monotonic()
    name = f"{datetime.now():%m%d-%H%M%S-%f}"
    with run_lock(Path(root) / STATE, name):
        gate = _open(root, options, name)
        _drop_old_runs(gate)
        summary = Summary(gate)
        print(f"native-gate: {summary.head[:12]} against {gate.fork[:12]}. That commit stays the base of this run, "
              f"also when {options.base} moves on", flush=True)
        _run(gate, choose_runner(gate.root, gate.ci), summary)
        if summary.plan.notes.include_check:
            summary.includes = ask(gate.rid, summary.head, gate.tree.git("rev-parse", f"{summary.head}:native").decode().strip())
        write_json(gate.run / "summary.json", {
            "code": summary.code, "options": vars(options), "base": gate.fork, "head": summary.head, "steps": summary.rows,
            "include check": asdict(summary.includes) if summary.includes else None, **summary.notes()})
        summary.show(time.monotonic() - started)
        return summary.code


def _plan(gate, build):
    """Plan a run. Build first when the steps depend on it, and return None when that did not pass."""
    planner = Planner(gate)
    if planner.needs_build:
        if not build():
            return None
        gate.trust_build()
    return planner.make()


def _run(gate, runner, summary):
    plan = _plan(gate, lambda: _build_native(gate, runner, summary))
    if plan is None:
        return
    summary.plan = plan
    for step, receipt in plan.unchanged:
        summary.unchanged("", step, receipt)
    if plan.parts:
        count = sum(len(part.steps) for part in plan.parts)
        print(f"native-gate: {count} steps in {len(plan.parts)} parts, {len(plan.unchanged)} steps unchanged", flush=True)
        runner.run(plan.parts, _write_plan(gate, plan.parts))
        for part in plan.parts:
            _collect(gate, part, summary)
    _judge_suites(gate, plan.suites, summary)
    if moved := sorted(gate.tree.moved()):
        summary.fail("", "the working tree", f"{', '.join(moved[:3])} changed while the gate ran, so run it again")
    if gate.tree.commit("HEAD") != summary.head:
        summary.fail("", "HEAD", "it moved while the gate ran, so run it again")
    if gate.built and gate.build_folder.stamps() != gate.built:
        summary.fail("", "the native build folder", "something else built in it while the gate ran, so run it again")
    _remember(gate, summary)


def _build_native(gate, runner, summary, *, target=None):
    """Build first, since the dependency log and the library decide what the other steps have to do."""
    part = native_part(gate)
    step, = part.steps
    if receipt := step.receipt():
        summary.unchanged(part.name, step, receipt)
        return True
    if target:
        part = native_part(gate, target)
    seconds, cold = 0, False
    for number in range(1, MOST_SLICES + 2):
        part.heavy = cold or number > MOST_SLICES
        (gate.run / "results" / f"{part.name}.json").unlink(missing_ok=True)
        runner.run([part], _write_plan(gate, [part], receipts=target is None))
        result = read_results(gate.run, part.name)[0].get(step.name) or _missing(part)
        seconds += result["seconds"]
        if result["state"] != "unfinished":
            break
        cold = result["cold"]
    _collect(gate, part, summary)
    summary.rows[0]["seconds"] = seconds
    return summary.code == PASSED


def _write_plan(gate, parts, *, receipts=True):
    path = gate.run / "plan.json"
    # The branch or commit named by --base can move on while the parts run.
    options = {**vars(gate.options), "base": gate.fork, "receipts": receipts and gate.options.receipts}
    write_json(path, {"options": options, "run": gate.run.name, "head": gate.tree.head, "built": gate.built,
                      "parts": {part.name: part.describe() for part in parts}})
    return path


def _missing(part, summary=None):
    states = {(row["part"], row["state"]) for row in summary.rows} if summary else set()
    waited = next((names for state in ("failed", "not run") if (names := [name for name in part.needs if (name, state) in states])), [])
    return {"state": "not run", "seconds": 0, "log": "none",
            "reason": f"{part.name} did not run" + (f", because {', '.join(waited)} did not pass" if waited else "")}


def _collect(gate, part, summary):
    results, finished = read_results(gate.run, part.name)
    missing = _missing(part, summary)
    for step in part.steps:
        result = results.get(step.name) or missing
        summary.add(part.name, step.name, {**result, "state": "failed"} if result["state"] == "unfinished" else result)
    if finished is False:
        summary.interrupted_parts.add(part.name)
        summary.fail(part.name, f"{part.name} as a whole", CUT_SHORT)


def _judge_suites(gate, suites, summary):
    """Check what ran in several parts as a whole: that it had tests, and those its roster names."""
    rows = {row["step"]: row for row in summary.rows}
    for name, suite in suites.items():
        members = [rows.get(step) for step in suite["steps"]]
        if not all(member and member["state"] in ("passed", "unchanged") for member in members):
            continue
        if not any(member["data"]["tests"] for member in members):
            summary.fail("", f"{name} parts", "no test ran in any of them")
        if not suite["expected"]:
            continue
        cases = [case for member in members for case in member["data"]["cases"]]
        try:
            fixed = gate.rosters.judge(suite["expected"], cases)
            summary.add("", f"{name} roster", {"state": "passed", "seconds": 0, "data": {"tests": len(cases), "fixed": fixed}})
        except StepFailed as error:
            summary.fail("", f"{name} roster", str(error))


def _remember(gate, summary):
    """Keep step times and class times, which shape the parts of the next run and never a verdict."""
    if not gate.receipts.enabled:
        return
    samples = {"timings.json": {}}
    for row in summary.rows:
        if row["part"] in summary.interrupted_parts:
            continue
        if row["state"] == "passed":
            samples["timings.json"][row["step"]] = row["seconds"]
        if row["state"] not in ("passed", "failed"):
            continue
        data = row.get("data") or {}
        if classes := data.get("classes"):
            suite = data.get("timing group", row["step"].rstrip(" 0123456789"))
            samples.setdefault(f"classes/{class_file(suite)}", {}).update(classes)
    remember(samples)


def _drop_old_runs(gate, kept=10):
    runs = gate.state / "runs"
    if runs.is_dir():
        for old in sorted(runs.iterdir(), key=lambda path: path.stat().st_mtime, reverse=True)[kept:]:
            shutil.rmtree(old, ignore_errors=True)


def run_planned_part(root, name, plan_path):
    """Run one part of a written plan, as its own process, on the tree that the run started with."""
    plan = read_json(plan_path)
    if not plan or name not in plan["parts"]:
        raise GateError(f"{plan_path} has no part {name}")
    gate = Gate(root, Options(**plan["options"]), plan["run"], refresh=False)
    gate.tree.head = plan["head"]
    if plan["built"]:
        gate.trust_build(plan["built"])
    return PASSED if run_part(gate, name, plan["parts"][name], make_step) else FAILED
