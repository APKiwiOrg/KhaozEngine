#!/usr/bin/env python3
"""Prove that tests fail on deliberate faults, without writing a fault into the tree or its build folders.

The list is a TOML file. A key above the first [[fault]] is a default for every fault:

    project = "KhaozEngine.Windowing.Tests"   # C# only, the test project, which has to be built

    [[fault]]
    name = "limit-is-lower"
    file = "KhaozEngine.Windowing/AnswerTime.cs"
    old = "Limit = 250;"                      # occurs once in the file
    new = "Limit = 249;"
    tests = ["Namespace.Class.Method"]        # one of these has to fail, tried in this order
    own-build = true                          # C++ only, for a fault about inlining, layout or contraction

C++ tests are CTest names of the dev build. C# tests are full names, or ~ and a part of a display name.
The exit status is 0 when every fault was caught, 1 when one was not, and 2 for a list or a build that cannot be
used. A run is never evidence for a gate.
"""

import argparse
from dataclasses import asdict
import fcntl
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import signal
import stat
import subprocess
import sys
import threading

import native_break_cpp as cpp
import native_break_csharp as csharp
from native_break_faults import CONTROL, ROOT, ControlFailure, Fault, Record, read_faults

# What a fault costs beside a guarded one, so that the shards get equal work.
COST = {"guard": 1, "C#": 5, "own build": 6}


def kind_of(fault):
    return "C#" if fault.is_csharp else "own build" if cpp.wants_own_build(fault) else "guard"


def split(faults, count):
    """Give each shard faults of about the same cost, the same way in every run."""
    shards, load = [[] for _ in range(count)], [0] * count
    for fault in sorted(faults, key=lambda fault: -COST[kind_of(fault)]):
        lightest = load.index(min(load))
        shards[lightest].append(fault)
        load[lightest] += COST[kind_of(fault)]
    return shards


def shard_of(text):
    match = re.fullmatch(r"([1-9]\d*)/([1-9]\d*)", text)
    if match is None or int(match[1]) > int(match[2]):
        raise argparse.ArgumentTypeError("expected I/N with I from 1 to N")
    return int(match[1]), int(match[2])


class Lock:
    """A file lock that ends with its process, however that ends."""

    def __init__(self, path, *, shared=False, wait=True):
        self.file = path.open("a")
        self.held = True
        try:
            fcntl.flock(self.file, (fcntl.LOCK_SH if shared else fcntl.LOCK_EX) | (0 if wait else fcntl.LOCK_NB))
        except BlockingIOError:
            self.held = False

    def __enter__(self):
        return self

    def __exit__(self, *_):
        self.file.close()


def private_folder(path):
    if path.resolve().is_relative_to(ROOT):
        raise ValueError(f"{path} is inside the tree")
    path.mkdir(mode=0o700, exist_ok=True)
    status = path.lstat()
    if not stat.S_ISDIR(status.st_mode) or status.st_uid != os.getuid() or status.st_mode & 0o077:
        raise ValueError(f"{path} is not a folder that only this user can use")
    return path.resolve()


def identity(faults, build):
    """Name what the shards of a list can share: the faults, their sources, this tool and the dev build."""
    state = hashlib.sha256(json.dumps([asdict(fault) for fault in faults]).encode())
    for path in sorted({fault.source for fault in faults} | set(Path(__file__).parent.glob("native?break*.py"))):
        state.update(path.read_bytes())
    log = build / ".ninja_log"
    if log.is_file():
        state.update(f"{build} {log.stat().st_mtime_ns} {log.stat().st_size}".encode())
    return state.hexdigest()[:16]


def remove_unused(work, name):
    for folder in work.iterdir():
        if folder.is_dir() and folder.name != name:
            with Lock(work / f"{folder.name}.lock", wait=False) as lock:
                if lock.held:
                    shutil.rmtree(folder)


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
        os.killpg(0, signal.SIGKILL)

    threading.Thread(target=wait, daemon=True).start()


def run_phase(kind, path):
    """Do one half of a run in a process of its own."""
    end_with_parent()
    plan = json.loads(path.read_text(encoding="utf-8"))
    run, state, jobs = path.parent, path.parent / "state.json", plan["jobs"]
    faults, mine = ([Fault(**{**row, "tests": tuple(row["tests"])}) for row in plan[key]] for key in ("faults", "mine"))
    native, managed = ([fault for fault in mine if fault.is_csharp is wanted] for wanted in (False, True))
    record = Record(run / "results.jsonl")
    try:
        build = cpp.DevBuild(Path(plan["build"])) if native else None
        if kind == "build":
            built = {"C++": {}, "C#": {}}
            if native:
                every = [fault for fault in faults if not fault.is_csharp]
                with Lock(run.parent / "guarded.lock"):
                    built["C++"] = cpp.build_faults(build, run.parent, run, every, native, jobs, record)
            built["C#"] = csharp.build_faults(run, managed, jobs, record)
            state.write_text(json.dumps(built), encoding="utf-8")
        else:
            built = json.loads(state.read_text(encoding="utf-8"))
            if native:
                cpp.run_faults(build, run, native, built["C++"], jobs, record)
            csharp.run_faults(run, managed, built["C#"], jobs, record)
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


def run_shard(faults, mine, build, work, jobs):
    """Build and run the shard. Return its results and the exit status of the last half that ran."""
    name = identity(faults, build)
    with Lock(work / f"{name}.lock", shared=True):
        remove_unused(work, name)
        run = work / name / f"run-{os.getpid()}"
        shutil.rmtree(run, ignore_errors=True)
        run.mkdir(parents=True)
        plan = run / "plan.json"
        plan.write_text(json.dumps({"build": str(build), "jobs": jobs, "faults": [asdict(fault) for fault in faults],
                                    "mine": [asdict(fault) for fault in mine]}), encoding="utf-8")
        status = 1
        try:
            for kind in ("build", "break"):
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
        shutil.rmtree(run, ignore_errors=True)
        return results, status


def summarize(mine, results):
    """Name each fault under its outcome and return whether every one was caught."""
    outcomes = {"caught": [], "survived": [], "not run": []}
    for fault in mine:
        outcome, _ = results.get(fault.name, ("no result", ""))
        if outcome in outcomes:
            outcomes[outcome].append(fault.name)
        else:
            outcomes["not run"].append(f"{fault.name} ({outcome})")
    print()
    for outcome, names in outcomes.items():
        print(f"{outcome} {len(names)}: {', '.join(names) or 'none'}")
    return len(outcomes["caught"]) == len(mine)


def stop(*_):
    raise KeyboardInterrupt


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("faults", type=Path, help="the TOML list")
    parser.add_argument("--shard", type=shard_of, default=(1, 1), metavar="I/N", help="run the I-th of N equal parts")
    parser.add_argument("--list", action="store_true", help="only name the faults of each of the N parts")
    parser.add_argument("--build", type=Path, default=cpp.DEV_BUILD, help="finished dev build, which is only read")
    parser.add_argument("--work", type=Path, help="folder for the faulted sources and builds, not in the tree")
    parser.add_argument("--jobs", type=int, default=4, help="compilers or tests at a time")
    args = parser.parse_args()
    signal.signal(signal.SIGTERM, stop)
    try:
        faults = read_faults(args.faults)
        index, count = args.shard
        if count > len(faults):
            raise ValueError(f"the list has {len(faults)} faults, too few for {count} shards")
        shards = split(faults, count)
        if args.list:
            for number, shard in enumerate(shards, 1):
                print(f"shard {number}/{count}: " + ", ".join(f"{fault.name} ({kind_of(fault)})" for fault in shard))
            return 0
        key = hashlib.sha256(str(ROOT).encode()).hexdigest()[:12]
        work = private_folder(args.work or Path(f"/tmp/khaozengine-native-faults-{key}"))
        mine = shards[index - 1]
        results, status = run_shard(faults, mine, args.build.resolve(), work, args.jobs)
        caught = summarize(mine, results)
        return 2 if status == 2 else 0 if caught and status == 0 else 1
    except (OSError, ValueError) as error:
        print(error, file=sys.stderr)
        return 2


if __name__ == "__main__":
    if sys.argv[1:2] == ["--phase"]:
        sys.exit(run_phase(sys.argv[2], Path(sys.argv[3])))
    sys.exit(main())
