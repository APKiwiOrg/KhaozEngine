#!/usr/bin/env python3
"""Check a branch of native work: build, native tests, managed and GPU suites, lint and script tests.

The gate compares the working tree with the commit the branch left --base at and runs the steps that change can
reach. A step whose inputs passed before is reported as unchanged with its receipt. A working run builds with the
dev preset. --final builds with the ordinary preset, which is the one that counts as evidence.
"""

import argparse
from pathlib import Path
import sys

from native_gate.gate import Options
from native_gate.planner import GROUPS
from native_gate.run import list_steps, run_gate, run_planned_part
from native_gate.tree import GateError

ROOT = Path(__file__).resolve().parents[1]


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--base", default="origin/main", help="the branch or commit this branch left, default origin/main")
    parser.add_argument("--final", action="store_true",
                        help="ordinary preset, every domain the branch touches, no receipt older than the base, tree guards")
    parser.add_argument("--domains", default="", help="only these native domains, separated by commas or semicolons")
    parser.add_argument("--skip", action="append", default=[], choices=GROUPS, help="leave out a group of steps, and say so")
    parser.add_argument("--known-failures", default="", metavar="FILE",
                        help="tests expected to fail on this machine, one 'step: test' on each line")
    parser.add_argument("--no-receipts", action="store_true", help="run every step, as a CI environment always does")
    parser.add_argument("--list", action="store_true", help="print the steps a run would take and why, and run nothing")
    parser.add_argument("--jobs", type=int, default=8, help="compile jobs of the native build")
    parser.add_argument("--part", help=argparse.SUPPRESS)
    parser.add_argument("--plan", type=Path, help=argparse.SUPPRESS)
    args = parser.parse_args()
    try:
        if args.part:
            return run_planned_part(ROOT, args.part, args.plan)
        known = str(Path(args.known_failures).resolve()) if args.known_failures else ""
        return (list_steps if args.list else run_gate)(ROOT, Options(
            base=args.base, final=args.final, domains=[name for name in args.domains.replace(",", ";").split(";") if name],
            skip=sorted(set(args.skip)), receipts=not args.no_receipts, known_failures=known, jobs=args.jobs))
    except GateError as error:
        print(f"native-gate: {error}", file=sys.stderr)
        return 2
    except KeyboardInterrupt:
        return 130


if __name__ == "__main__":
    sys.exit(main())
