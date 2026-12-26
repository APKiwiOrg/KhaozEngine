#!/usr/bin/env python3
"""Check a branch of native work: build, native tests, managed and GPU suites, lint and script tests.

The gate compares the working tree with the commit the branch left --base at and runs the steps that change can
reach. A step whose inputs passed before is reported as unchanged with its receipt. A working run builds with the
dev preset. --final checks a commit with the ordinary preset, and only that counts as evidence.

It exits with 0 when all steps passed, 1 when one failed, 2 when it could not run and 3 when it left steps out.
"""

import argparse
import os
from pathlib import Path
import signal
import sys

from native_gate.gate import Options
from native_gate.planner import GROUPS
from native_gate.run import list_steps, run_gate, run_planned_part
from native_gate.tree import GateError

ROOT = Path(__file__).resolve().parents[1]


def names(text):
    return sorted(set(filter(None, text.replace(";", ",").split(","))))


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--base", default="origin/main", help="the branch or commit this branch left, default origin/main")
    parser.add_argument("--final", action="store_true",
                        help="ordinary preset, no uncommitted file, no receipt older than the base, every reader of a header, "
                             "tree guards")
    parser.add_argument("--domains", type=names, default=[], help="only these native domains, separated by commas")
    parser.add_argument("--skip", type=names, default=[], metavar="GROUPS",
                        help=f"leave out groups of steps, and say so: {', '.join(GROUPS)}")
    parser.add_argument("--known-failures", default="", metavar="FILE",
                        help="tests expected to fail on this machine, one 'step: test => text of the failure' on each line")
    parser.add_argument("--no-receipts", action="store_true", help="run every step, as a CI environment always does")
    parser.add_argument("--list", action="store_true", help="print the steps a run would take and why, and run nothing")
    parser.add_argument("--jobs", type=int, default=8, help="compile jobs of the native build")
    parser.add_argument("--part", help=argparse.SUPPRESS)
    parser.add_argument("--plan", type=Path, help=argparse.SUPPRESS)
    args = parser.parse_args()
    if unknown := set(args.skip) - set(GROUPS):
        parser.error(f"no group {', '.join(sorted(unknown))} to skip. There are {', '.join(GROUPS)}")
    try:
        if args.part:
            # Its keeper ends what it started, so an interrupted part has nothing left to do.
            signal.signal(signal.SIGINT, lambda *_: os._exit(130))
            return run_planned_part(ROOT, args.part, args.plan)
        known = str(Path(args.known_failures).resolve()) if args.known_failures else ""
        return (list_steps if args.list else run_gate)(ROOT, Options(
            base=args.base, final=args.final, domains=args.domains, skip=args.skip, receipts=not args.no_receipts,
            known_failures=known, jobs=args.jobs))
    except GateError as error:
        print(f"native-gate: {error}", file=sys.stderr)
        return 2
    except KeyboardInterrupt:
        return 130


if __name__ == "__main__":
    sys.exit(main())
