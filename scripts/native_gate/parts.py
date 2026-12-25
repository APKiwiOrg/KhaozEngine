"""Run the steps of one part under its folder locks and keep a receipt of each pass."""

from concurrent.futures import ThreadPoolExecutor
import contextlib
import fcntl
import os
import re
import shutil
import signal
import tempfile
import threading
import time

from .children import Children
from .gate import Gate
from .receipts import read_json, write_json
from .steps import StepFailed, Unfinished
from .tree import GateError, Tree, digest


@contextlib.contextmanager
def exclusive(folder, names):
    """Hold a lock for each name, and refuse to wait for one that another run of the gate holds."""
    folder.mkdir(parents=True, exist_ok=True)
    held = []
    try:
        for name in names:
            file = open(folder / f"{digest(name)[:24]}.lock", "a+", encoding="utf-8")
            held.append(file)
            try:
                fcntl.flock(file, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except BlockingIOError:
                raise GateError(f"Another run of the gate writes {name} in this worktree. Wait for it to end") from None
        yield held
    finally:
        for file in held:
            file.close()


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
            log.write_text(f"# {step.name}: {result['why']}\n", encoding="utf-8")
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

    # The threads of a part would go on with their next steps after an interrupt.
    signal.signal(signal.SIGINT, lambda *_: os._exit(130))
    with exclusive(gate.state / "locks", part["writes"]) as locks, _own_temporary_folder(), Children(locks) as gate.children:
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
    moved = Tree(gate.root).files != gate.tree.files
    current = Gate(gate.root, gate.options, gate.run.name) if moved else gate
    for step, inputs, result in passed:
        now = make_step(current, step.describe())
        try:
            before, after = inputs.key, now.inputs().key
        except GateError as error:
            before, after = inputs.key, str(error)
        if before != after:
            result["reason"] = "an input changed while it ran, so it has no receipt"
            continue
        data = {**result["data"], "outputs": now.stamps()}
        path = gate.receipts.write(step.name, now.inputs(), result["seconds"], result["log"], data)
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
