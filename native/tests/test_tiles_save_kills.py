#!/usr/bin/env python3
"""Exercise a real writer at each I/O boundary on a hosted runner."""

import argparse
import os
from pathlib import Path
import re
import shutil
import signal
import subprocess
import sys
import tempfile


def invoke(child, *args, expect=0):
    run = subprocess.run([child, *map(str, args)], capture_output=True, text=True, timeout=45)
    if run.returncode != expect:
        raise AssertionError(f"{args}: expected exit {expect}, got {run.returncode}\n{run.stdout}{run.stderr}")
    return run.stdout


def save(child, path, scenario, baseline=None, outcome=1):
    args = ["save", path, scenario, 0, "before"]
    if baseline is not None:
        args.append(baseline)
    result = invoke(child, *args)
    actual = [line for line in result.splitlines() if line.startswith("outcome ")]
    if len(actual) != 1 or int(actual[0].split()[1]) != outcome:
        raise AssertionError(f"{scenario}: expected save outcome {outcome}\n{result}")
    return [line.split()[1:] for line in result.splitlines() if line.startswith("step ")]


def signature(child, path):
    return invoke(child, "check", path)


def copy_world(source, path):
    if source.exists():
        shutil.copytree(source, path)


def stop(child, path, scenario, ordinal, when):
    invoke(child, "save", path, scenario, ordinal, when, expect=137 if os.name == "nt" else -signal.SIGKILL)


def prove_scenario(child, root, initial, baseline, scenario):
    control = root / f"{scenario}-control"
    copy_world(initial, control)
    old = signature(child, initial)
    steps = save(child, control, scenario)
    new = signature(child, control)
    if old == new or not steps:
        raise AssertionError(f"The {scenario} control must publish a different revision using real steps")

    for ordinal, operation, folder in steps:
        for when in ("before", "after"):
            trial = root / f"{scenario}-{ordinal}-{when}"
            trial.mkdir()
            world = trial / "world"
            copy_world(initial, world)
            foreign = trial / "keep.txt"
            foreign.write_text("sentinel", encoding="utf-8")
            unlisted = world / "regions" / "r_9_0.json"
            has_regions = unlisted.parent.is_dir()
            if has_regions:
                unlisted.write_text("unlisted", encoding="utf-8")

            stop(child, world, scenario, ordinal, when)
            try:
                observed = signature(child, world)
            except AssertionError as error:
                raise AssertionError(f"{scenario} step {ordinal} {when} {operation}: world cannot load\n{error}") from error
            if observed not in (old, new):
                raise AssertionError(f"{scenario} step {ordinal} {when} {operation}: unexpected world\n{observed}")
            save(child, world, scenario, baseline if world.joinpath("world.json").exists() else None)
            if signature(child, world) != new:
                raise AssertionError(f"{scenario} step {ordinal} {when} {operation}: retry selected the wrong world")
            if foreign.read_text(encoding="utf-8") != "sentinel" or (
                has_regions and unlisted.read_text(encoding="utf-8") != "unlisted"
            ):
                raise AssertionError(f"{scenario} step {ordinal} {when} {operation}: a foreign file changed")
            print(f"CUT\t{scenario}\t{ordinal}\t{when}\t{operation}\t{folder}\t"
                  f"{'old' if observed == old else 'new'}\tnew\tkept")
            shutil.rmtree(trial)
    return control, steps


def windows_sharing(child, root, baseline):
    for scenario in ("one", "delete"):
        trip = root / f"sharing-{scenario}"
        copy_world(baseline, trip)
        normal = trip / "regions" / ("r_0_0.json" if scenario == "one" else "r_1_0.json")
        control = root / f"sharing-{scenario}-control"
        copy_world(baseline, control)
        save(child, control, scenario)
        newest = signature(child, control)
        with subprocess.Popen([child, "hold", normal], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True) as held:
            try:
                if held.stdout.readline().strip() != "held":
                    raise AssertionError(f"The {scenario} fixture did not hold the region")
                save(child, trip, scenario, outcome=2)
                if signature(child, trip) != newest:
                    raise AssertionError(f"The {scenario} sharing failure lost the committed world")
            finally:
                held.communicate("\n", timeout=15)
        if held.returncode:
            raise AssertionError(f"The {scenario} file holder failed: {held.returncode}")
        save(child, trip, scenario, baseline)
        if signature(child, trip) != newest or any((trip / "regions").glob("*.new")):
            raise AssertionError(f"The {scenario} sharing retry failed to clean up")
        if normal.exists() != (scenario == "one"):
            raise AssertionError(f"The {scenario} sharing retry left the wrong normal files")
        print(f"SHARING\t{scenario}\tcommitted-with-leftovers\tretry-clean")


def trace_barriers(child, root, baseline):
    world = root / "trace-world"
    copy_world(baseline, world)
    path = root / "save.strace"
    command = ["strace", "-f", "-yy", "-s", "256", "-o", path, "-e",
               "trace=fsync,fdatasync,rename,renameat,renameat2,unlinkat", child, "save", world, "one", "0", "before"]
    result = subprocess.run(command, capture_output=True, text=True, timeout=45, check=True)
    if "outcome 1 0" not in result.stdout.splitlines():
        raise AssertionError(f"The traced save did not finish\n{result.stdout}{result.stderr}")
    lines = path.read_text(encoding="utf-8").splitlines()

    def after(index, label, pattern):
        for line_index, line in enumerate(lines[index + 1:], index + 1):
            if re.search(pattern, line) and re.search(r"=\s*0\s*$", line):
                print(f"TRACE\t{label}\t{line}")
                return line_index
        raise AssertionError(f"Missing {label} in the save syscall sequence\n" + "\n".join(lines))

    staged_bytes = after(-1, "region payload flush", r"fsync\(\d+<[^>]+/regions/[^>]+\.tmp>")
    staged_name = after(staged_bytes, "stage rename", r'rename.*\.new"')
    published = after(staged_name, "manifest replacement", r'rename.*"world\.json"')
    stage_barrier = after(staged_name, "stage directory flush", r"fsync\(\d+<[^>]+/trace-world/regions>")
    if stage_barrier >= published:
        raise AssertionError("The manifest was replaced before the stage directory flush")
    manifest_bytes = after(stage_barrier, "manifest payload flush", r"fsync\(\d+<[^>]+/trace-world/world\.json\.[^>]+\.tmp>")
    if manifest_bytes >= published:
        raise AssertionError("The manifest was replaced before its payload flush")
    file_barrier = after(published, "published manifest flush", r"fsync\(\d+<[^>]+/trace-world/world\.json>")
    root_barrier = after(file_barrier, "publication directory flush", r"fsync\(\d+<[^>]+/trace-world>")
    promoted = after(root_barrier, "region promotion", r'rename.*\.new".*"r_0_0\.json"')
    after(promoted, "cleanup directory flush", r"fsync\(\d+<[^>]+/trace-world/regions>")


def apple_barriers(child, root, baseline):
    world = root / "macos-trace-world"
    copy_world(baseline, world)
    result = subprocess.run([child, "save", world, "one", "0", "before"], capture_output=True, text=True,
                            timeout=45, check=True)
    if "outcome 1 0" not in result.stdout.splitlines():
        raise AssertionError(f"The traced macOS save did not finish\n{result.stdout}{result.stderr}")
    events = []
    for line in result.stderr.splitlines():
        if line.startswith("FULLSYNC "):
            _, status, path = line.split(" ", maxsplit=2)
            events.append((int(status), path))
            print(f"TRACE\tF_FULLFSYNC\t{status}\t{path}")
    if not any(status == 0 and path.endswith("/macos-trace-world/world.json") for status, path in events):
        raise AssertionError("The published macOS manifest never completed F_FULLFSYNC")
    if not any(path.endswith("/macos-trace-world") for _, path in events):
        raise AssertionError("The macOS save did not ask for F_FULLFSYNC on its world directory")


def main():
    if os.environ.get("KE_SAVE_KILLS") != "1" or os.environ.get("GITHUB_ACTIONS") != "true":
        print("Hosted save process stops are disabled")
        return 77
    parser = argparse.ArgumentParser()
    parser.add_argument("child", type=Path)
    parser.add_argument("--only", choices=("delete", "trace"))
    args = parser.parse_args()
    child = args.child.resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix="tile-save-stops-") as directory:
        root = Path(directory).resolve()
        baseline = root / "baseline"
        save(child, baseline, "seed")
        if args.only == "trace":
            trace_barriers(child, root, baseline)
        elif args.only == "delete":
            prove_scenario(child, root, baseline, baseline, "delete")
        else:
            prove_scenario(child, root, root / "absent", None, "first")
            _, steps = prove_scenario(child, root, baseline, baseline, "one")
            prove_scenario(child, root, baseline, baseline, "delete")
            interrupted = root / "interrupted"
            copy_world(baseline, interrupted)
            published = [ordinal for ordinal, operation, _ in steps if operation == "replace_manifest"]
            if len(published) != 1:
                raise AssertionError("The single-region control must publish exactly one manifest")
            stop(child, interrupted, "one", published[0], "after")
            prove_scenario(child, root, interrupted, baseline, "retry")
            if os.name == "nt":
                windows_sharing(child, root, baseline)
            if os.environ.get("KE_SAVE_STRACE") == "1":
                trace_barriers(child, root, baseline)
            if os.environ.get("KE_SAVE_APPLE_TRACE") == "1":
                apple_barriers(child, root, baseline)
    return 0


if __name__ == "__main__":
    sys.exit(main())
