"""Run the steps of one part under the worktree's lock and keep a receipt of each pass."""

from concurrent.futures import ThreadPoolExecutor
import contextlib
import os
import re
import shutil
import tempfile
import threading
import time

from .children import Children
from .locks import part_lock
from .receipts import read_json, write_json
from .steps import StepFailed, Unfinished
from .tree import GateError


def result_path(run, part):
    return run / "results" / f"{part}.json"


def read_results(run, part):
    """What became of each step of a part, and whether the part itself came to its end."""
    results = read_json(result_path(run, part)) or {}
    return results.get("steps", {}), results.get("finished", False)


def run_part(gate, name, part, make_step):
    """Run a part's steps and record what became of each. Returns whether all of them passed."""
    steps = [make_step(gate, description) for description in part["steps"]]
    logs = gate.run / name
    logs.mkdir(parents=True, exist_ok=True)
    results = {}
    passed = []
    writing = threading.Lock()

    def record(finished=False):
        with writing:
            write_json(result_path(gate.run, name), {"finished": finished, "steps": dict(results)})

    def run(entry):
        number, step = entry
        log = logs / f"{number:02}-{re.sub(r'[^A-Za-z0-9._-]+', '-', step.name)[-80:]}.log"
        result = results[step.name] = {"state": "failed", "log": log.relative_to(gate.root).as_posix(), "seconds": 0}
        started = time.monotonic()
        try:
            inputs = step.inputs()
            if receipt := step.receipt():
                result.update(state="unchanged", receipt=_receipt_path(gate, step, inputs), passed=receipt["passed"],
                              head=receipt["head"], data=receipt["data"])
                return
            result["why"] = gate.receipts.explain(step.name, inputs)
            with open(log, "a", encoding="utf-8") as file:
                file.write(f"# {step.name}: {result['why']}\n")
            data = step.perform(log)
            result.update(state="passed", data=data)
            passed.append((step, inputs, result))
        except Unfinished as error:
            result.update(state="unfinished", reason=str(error))
        except (StepFailed, GateError) as error:
            result["reason"] = str(error)
        except Exception as error:  # A fault in the gate must read as a failed step, never as a missing one.
            result["reason"] = f"{type(error).__name__}: {error}"
        finally:
            result["seconds"] = round(time.monotonic() - started, 1)
            record()

    with part_lock(gate.state, gate.run.name) as lock, _own_temporary_folder(), Children(lock) as gate.children:
        if part["workers"] > 1:
            with ThreadPoolExecutor(part["workers"]) as pool:
                list(pool.map(run, enumerate(steps, 1)))
        else:
            for entry in enumerate(steps, 1):
                run(entry)
        _write_receipts(gate, passed, make_step)
    record(finished=True)
    return all(result["state"] != "failed" for result in results.values())


def _receipt_path(gate, step, inputs):
    return gate.receipts.path(step.name, inputs.key).relative_to(gate.root).as_posix()


def _write_receipts(gate, passed, make_step):
    """Keep receipts of the passed steps whose inputs are still what the step started with."""
    if not passed or not gate.receipts.enabled:
        return
    moved = gate.tree.moved()
    gate.forget_outside()
    for step, inputs, result in passed:
        now = make_step(gate, step.describe())
        try:
            same = now.inputs().key == inputs.key and not any(inputs.holds(path) for path in moved)
        except GateError:
            same = False
        if not same:
            result["reason"] = "an input changed while it ran, so it has no receipt"
            continue
        data = {**result["data"], "outputs": now.stamps()}
        path = gate.receipts.write(step.name, inputs, result["seconds"], result["log"], data)
        result["receipt"] = path.relative_to(gate.root).as_posix()


@contextlib.contextmanager
def _own_temporary_folder():
    """Give the part a folder of its own. Its path stays short, since .NET puts sockets there."""
    before = os.environ.get("TMPDIR")
    folder = tempfile.mkdtemp(prefix="ke-gate-")
    os.environ["TMPDIR"] = folder
    tempfile.tempdir = None
    try:
        yield
    finally:
        if before is None:
            del os.environ["TMPDIR"]
        else:
            os.environ["TMPDIR"] = before
        tempfile.tempdir = None
        shutil.rmtree(folder, ignore_errors=True)
