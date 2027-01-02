"""Run the steps of one part under the worktree's lock and keep a receipt of each pass."""

from concurrent.futures import ThreadPoolExecutor
import os
import re
import tempfile
import threading
import time

from .children import Children
from .gate import Gate
from .locks import part_lock
from .receipts import read_json, write_json
from .steps import StepFailed, Unfinished
from .tree import GateError

SHOWN_TESTS = 50


def result_path(run, part):
    return run / "results" / f"{part}.json"


def read_results(run, part):
    """What became of each step of a part, and whether the part came to its end. None when it never started."""
    results = read_json(result_path(run, part)) or {}
    return results.get("steps", {}), results.get("finished")


def machine(run):
    """What a step shared the machine with: its load, and the parts of this run that had not ended."""
    parts = [read_json(path) or {} for path in (run / "results").glob("*.json")]
    return {"load": round(os.getloadavg()[0]), "parts": sum(part.get("finished") is False for part in parts)}


def failure_text(step, reason, tests=()):
    """What a failed step leaves in the output of its part, which outlives the worktree and the run in it."""
    newline = "\n"
    lines = [f"native-gate: {step} failed. {reason}"]
    for test in tests[:SHOWN_TESTS]:
        lines.append(f"  {test.name}: {test.message.strip().partition(newline)[0][:200]}")
    if len(tests) > SHOWN_TESTS:
        lines.append(f"  and {len(tests) - SHOWN_TESTS} more")
    return newline.join(lines) + newline


def run_part(gate, name, part, make_step):
    """Run a part's steps and record what became of each. Returns whether all of them passed."""
    gate.heavy = part["heavy"]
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
        before = machine(gate.run)
        tests = ()
        try:
            if receipt := step.receipt():
                result.update(state="unchanged", receipt=receipt_path(gate, step), passed=receipt["passed"], head=receipt["head"],
                              data=receipt["data"])
                return
            result["why"] = gate.receipts.explain(step.name, step.inputs)
            with open(log, "a", encoding="utf-8") as file:
                file.write(f"# {step.name}: {result['why']}\n")
            data = step.perform(log)
            result.update(state="passed", data=data)
            passed.append((step, result))
        except Unfinished as error:
            result.update(state="unfinished", cold=error.cold, reason=str(error))
        except StepFailed as error:
            result["reason"], tests = str(error), error.tests
            if error.data is not None:
                result["data"] = error.data
        except GateError as error:
            result["reason"] = str(error)
        except Exception as error:  # A fault in the gate must read as a failed step, never as a missing one.
            result["reason"] = f"{type(error).__name__}: {error}"
        finally:
            result["seconds"] = round(time.monotonic() - started, 1)
            result["machine"] = [before, machine(gate.run)]
            record()
            if result["state"] == "failed" and "reason" in result:
                print(failure_text(step.name, result["reason"], tests), end="", flush=True)

    # A short path, since .NET puts sockets there.
    with (part_lock(gate.state, gate.run.name) as lock, Children(lock) as gate.children,
          tempfile.TemporaryDirectory(prefix="ke-gate-", ignore_cleanup_errors=True) as gate.temporary):
        record()
        with ThreadPoolExecutor(part["workers"]) as pool:
            list(pool.map(run, enumerate(steps, 1)))
        _write_receipts(gate, passed, make_step)
    record(finished=True)
    return all(result["state"] != "failed" for result in results.values())


def receipt_path(gate, step):
    return gate.receipts.path(step.name, step.inputs).relative_to(gate.root).as_posix()


def _write_receipts(gate, passed, make_step):
    """Keep receipts of the passed steps whose inputs are still what the step started with."""
    if not passed or not gate.receipts.enabled:
        return
    now = Gate(gate.root, gate.options, gate.run.name, refresh=False)
    now.tree.files.update((path, "moved") for path in now.tree.moved())
    if gate.built:
        now.trust_build()
    for step, result in passed:
        try:
            same = now.built == gate.built and make_step(now, step.describe()).inputs == step.inputs
        except (GateError, KeyError):
            same = False
        if not same:
            result["reason"] = "an input changed while it ran, so it has no receipt"
            continue
        gate.receipts.write(step.name, step.inputs, result["seconds"], result["log"], result["data"], gate.tree.head)
        result["receipt"] = receipt_path(gate, step)
