#!/usr/bin/env python3
"""Prove that tests fail on deliberate faults, without writing a fault into the tree or its build folders.

The list is a TOML file. A key above the first [[fault]] is a default for every fault:

    project = "KhaozEngine.Windowing.Tests"   # C# only, the test project, which has to be built

    [[fault]]
    name = "limit-is-lower"
    file = "KhaozEngine.Windowing/AnswerTime.cs"
    old = "Limit = 250;"                      # occurs once in the file
    new = "Limit = 249;"
    tests = ["Namespace.Class.Method"]        # tried in order, one must fail
    own-build = true                          # C++ only, for a fault about inlining, layout or contraction
    expect = "hang"                           # or "crash", when that is what the tests are there for

C++ tests are CTest names of the dev build. C# tests are full names, or ~ and a part of a display name.

A catch requires pass, fail, pass, fail in clean, fault, clean, fault order for the same entry. A dash marks
a skipped step. The exit status is 0 if all faults were caught, 1 otherwise, and 2 for an unusable list,
build or changed tree. A run is never evidence for a gate.
"""

import argparse
from dataclasses import asdict
import hashlib
import json
import os
from pathlib import Path
import signal
import subprocess
import sys
import threading

import native_break_cpp as cpp
import native_break_csharp as csharp
from native_break_faults import CONTROL, ROOT, ControlFailure, Fault, Record, read_faults
from native_break_runs import end_tree
from native_break_work import contents, private_folder, run_folder
from native_gate.object_store_folder import held

def kind_of(fault):
    return "C#" if fault.is_csharp else "own build" if cpp.wants_own_build(fault) else "guard"


def phase_command(kind, plan):
    command = [sys.executable, "-B", __file__, "--phase", kind, str(plan)]
    # A job of build-slot learns from this how long each part took.
    return ["build-slot", "--kind", kind, "--", *command] if os.environ.get("BUILD_SLOT_RUN") else command


def end_with_parent():
    """End this process and all it has started when the run that holds the other end of its input ends or is killed."""
    if os.getpgrp() != os.getpid():
        os.setpgid(0, 0)

    def wait():
        os.read(0, 1)
        end_tree(os.getpid())

    threading.Thread(target=wait, daemon=True).start()


def run_phase(kind, path):
    """Do one half of a run in a process of its own."""
    end_with_parent()
    plan = json.loads(path.read_text(encoding="utf-8"))
    run, state, jobs = path.parent, path.parent / "state.json", plan["jobs"]
    faults = [Fault(**row) for row in plan["faults"]]
    native, managed = ([fault for fault in faults if fault.is_csharp is wanted] for wanted in (False, True))
    record = Record(run / "results.jsonl")
    try:
        if kind == "build":
            built = {"C++": {}, "C#": {}}
            if native:
                folder = Path(plan["build"])
                with held(folder):
                    built["C++"] = cpp.build_faults(cpp.DevBuild(folder), run, native, jobs, record)
            built["C#"] = csharp.build_faults(run, managed, jobs, record)
            state.write_text(json.dumps(built), encoding="utf-8")
        else:
            built = json.loads(state.read_text(encoding="utf-8"))
            if native:
                cpp.run_faults(run, native, built["C++"], record)
            csharp.run_faults(run, managed, built["C#"], record)
    except ControlFailure as failure:
        record.add(CONTROL, "failed", str(failure))
        return 1
    except subprocess.CalledProcessError as error:
        print(f"{error}\n{error.stdout or ''}{error.stderr or ''}", file=sys.stderr)
        return 1
    except ValueError as error:
        print(error, file=sys.stderr)
        return 2
    return 0


def tree_state(build):
    files = contents(ROOT)
    if build.is_dir() and not build.is_relative_to(ROOT):
        files.update(contents(build))
    return files


def execute(faults, build, work, jobs):
    with run_folder(work) as run:
        plan = run / "plan.json"
        plan.write_text(json.dumps({"build": str(build), "jobs": jobs, "faults": list(map(asdict, faults))}),
                        encoding="utf-8")
        status, before = 1, None
        try:
            for kind in ("build", "break"):
                if kind == "break":
                    before = tree_state(build)
                child = subprocess.Popen(phase_command(kind, plan), stdin=subprocess.PIPE)
                try:
                    status = child.wait()
                finally:
                    child.stdin.close()
                    child.wait()
                if status != 0:
                    break
        except KeyboardInterrupt:
            status = 1
        results = Record(run / "results.jsonl").read()
        if before is not None:
            after = tree_state(build)
            changed = [p for p in before.keys() | after.keys() if before.get(p) != after.get(p)]
            if changed:
                path = min(changed, key=lambda p: (p.is_dir(), str(p)))
                print(f"Tree changed during tests: {path}. Results invalid.", file=sys.stderr)
                return {name: ("unclear", str(path)) for name in results}, 2
        return results, status


def summarize(faults, results):
    """Name each fault under its outcome and return whether every one was caught."""
    outcomes = {"caught": [], "survived": [], "unclear": [], "not run": []}
    for fault in faults:
        outcome, _ = results.get(fault.name, ("no result", ""))
        if outcome in outcomes:
            outcomes[outcome].append(fault.name)
        else:
            outcomes["not run"].append(f"{fault.name} ({outcome})")
    print()
    for outcome, names in outcomes.items():
        print(f"{outcome} {len(names)}: {', '.join(names) or 'none'}")
    return len(outcomes["caught"]) == len(faults)


def stop(*_):
    raise KeyboardInterrupt


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("faults", type=Path, help="the TOML list")
    parser.add_argument("--list", action="store_true", help="only name the faults and their build types")
    parser.add_argument("--build", type=Path, default=cpp.DEV_BUILD, help="finished dev build, which is only read")
    parser.add_argument("--work", type=Path, help="folder for the faulted sources and builds, not in the tree")
    parser.add_argument("--jobs", type=int, default=8, help="compilers at a time")
    args = parser.parse_args()
    signal.signal(signal.SIGTERM, stop)
    try:
        faults = read_faults(args.faults)
        if not faults or args.jobs < 1:
            raise ValueError("give at least one fault and one compiler")
        if args.list:
            for fault in faults:
                print(f"{fault.name} ({kind_of(fault)})")
            return 0
        key = hashlib.sha256(str(ROOT).encode()).hexdigest()[:12]
        work = private_folder(args.work or Path(f"/tmp/khaozengine-native-faults-{key}"))
        results, status = execute(faults, args.build.resolve(), work, args.jobs)
        caught = summarize(faults, results)
        return 2 if status == 2 else 0 if caught and status == 0 else 1
    except (OSError, ValueError) as error:
        print(error, file=sys.stderr)
        return 2


if __name__ == "__main__":
    if sys.argv[1:2] == ["--phase"]:
        sys.exit(run_phase(sys.argv[2], Path(sys.argv[3])))
    sys.exit(main())
