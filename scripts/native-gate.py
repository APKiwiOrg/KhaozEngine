#!/usr/bin/env python3
"""Check a branch of native work: build, native tests, managed and GPU suites, lint and guards.

The gate compares the working tree with the commit the branch left --base at and builds with the dev preset where the
host has one. A working run takes the steps that the change seems to reach. --final checks a commit and takes all that
Product CI cannot show. Only that counts as evidence, together with a green Product CI.

The precompiled headers of the dev preset hide a missing include. A final run with them asks Product CI once for the job
that compiles the same commit without them, and never waits for it. Run it again when the job was not done.

It exits with 0 when all steps passed, 1 when one failed or that job did, 2 when it could not run, 3 when it left steps
out and 4 when only the answer of that job is missing.
"""

import argparse
import os
from pathlib import Path
import signal
import sys

from native_gate.gate import Options
from native_gate.object_store import empty_store, store_root
from native_gate.planner import GROUPS
from native_gate.run import list_steps, run_gate, run_planned_part
from native_gate.tree import GateError

ROOT = Path(__file__).resolve().parents[1]


def names(text):
    return sorted(set(filter(None, text.replace(";", ",").split(","))))


def empty():
    size = empty_store()
    if size is None:
        raise GateError("A build uses the object store now. Run this again when it is done")
    print(f"native-gate: removed {size / 1024 ** 3:.1f} GiB from {store_root()}")
    return 0


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--base", default="origin/main", help="the branch or commit this branch left, default origin/main")
    parser.add_argument("--final", action="store_true",
                        help="the evidence for a merge, on a tree without uncommitted files")
    parser.add_argument("--skip", type=names, default=[], metavar="GROUPS",
                        help=f"leave out groups of steps, and say so: {', '.join(GROUPS)}")
    parser.add_argument("--go-on", default="", metavar="REASON",
                        help="start the tests even when a check, a guard or lint fails, and keep the reason with the verdict")
    parser.add_argument("--no-receipts", action="store_true", help="run every step, as a CI environment always does")
    parser.add_argument("--list", action="store_true", help="print the steps a run would take and why, and run nothing")
    parser.add_argument("--jobs", type=int, default=8, help="compile jobs of the native build")
    parser.add_argument("--no-object-store", action="store_true", help="compile every object here and take none from the store")
    parser.add_argument("--empty-object-store", action="store_true", help="remove all objects of the store and run nothing")
    parser.add_argument("--part", help=argparse.SUPPRESS)
    parser.add_argument("--plan", type=Path, help=argparse.SUPPRESS)
    args = parser.parse_args()
    if unknown := set(args.skip) - set(GROUPS):
        parser.error(f"no group {', '.join(sorted(unknown))} to skip. There are {', '.join(GROUPS)}")
    try:
        if args.empty_object_store:
            return empty()
        if args.part:
            # Its keeper ends what it started, so an interrupted part has nothing left to do.
            signal.signal(signal.SIGINT, lambda *_: os._exit(130))
            return run_planned_part(ROOT, args.part, args.plan)
        return (list_steps if args.list else run_gate)(ROOT, Options(
            base=args.base, final=args.final, skip=args.skip, receipts=not args.no_receipts, jobs=args.jobs,
            go_on=args.go_on, object_store=not args.no_object_store))
    except GateError as error:
        print(f"native-gate: {error}", file=sys.stderr)
        return 2
    except KeyboardInterrupt:
        return 130


if __name__ == "__main__":
    sys.exit(main())
