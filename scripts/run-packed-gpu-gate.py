#!/usr/bin/env python3
"""Collect Gate 3 locally without sending owner receipts to GitHub."""

import argparse
from collections import defaultdict
import json
import os
from pathlib import Path
import subprocess
import tempfile

from packed_gpu_gate import Hosted, collect, required_rows
from packed_gpu_gate_host import Run
from packed_gpu_gate_physical import Physical
from native_source import source_identity


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    routes = sorted({row.route for row in required_rows()})
    for route in routes:
        parser.add_argument("--" + route, dest=route, type=int, metavar="RUN")
    sizes = parser.add_mutually_exclusive_group()
    sizes.add_argument("--before", type=Path, help="Previous full desktop size report")
    sizes.add_argument("--new-package", action="store_true", help="Measure the first addition of Native")
    parser.add_argument("--physical", type=Path, help="Private observation index")
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    os.umask(0o077)
    root = Path(__file__).resolve().parents[1]
    os.chdir(root)
    branch = subprocess.check_output(["git", "branch", "--show-current"], text=True).strip()
    if not branch or subprocess.check_output(["git", "status", "--porcelain", "--untracked-files=all"]):
        parser.error("Run from a clean qualification branch")
    output = args.output.resolve()
    if output.is_relative_to(root):
        parser.error("Keep the manifest outside the checkout")
    source = source_identity()
    runs = {}
    errors = {}
    for route in routes:
        number = vars(args)[route]
        if number is not None:
            try:
                runs[route] = Run.fetch(number, source, branch)
            except (OSError, RuntimeError, subprocess.CalledProcessError, ValueError, KeyError) as error:
                errors[route] = f"Run {number} metadata unavailable ({type(error).__name__})"
    with tempfile.TemporaryDirectory(prefix="gate3-") as scratch:
        inspect = Hosted(Path(scratch).resolve(), source, branch, args.before, args.new_package)
        result = collect(source, branch, runs, inspect, Physical(args.physical.resolve() if args.physical else None))
    if errors or source_identity() != source:
        result["outcome"] = "refused"
        result["gaps"].update(errors or {"checkout": "SOURCE_CHANGED"})
    temporary = output.with_suffix(".partial")
    with temporary.open("x", encoding="utf-8") as stream:
        json.dump(result, stream, indent=2, sort_keys=True, allow_nan=False)
        stream.write("\n")
    temporary.replace(output)
    print(f"Gate 3 {result['outcome']} at {source['commit']}. {len(result['required'])} required rows.")
    groups = defaultdict(list)
    for key, reason in sorted(result["gaps"].items()):
        groups[reason].append(key)
    for reason, keys in groups.items():
        print(f"{reason} ({len(keys)}): {', '.join(keys)}")
    return 0 if result["outcome"] == "passed" else 22


if __name__ == "__main__":
    raise SystemExit(main())
