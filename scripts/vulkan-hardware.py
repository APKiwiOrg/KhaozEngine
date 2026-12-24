#!/usr/bin/env python3
"""Prepare, run and judge the C++ Vulkan tests on a machine with a real NVIDIA driver."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import sys
import urllib.request

sys.path.insert(0, str(Path(__file__).resolve().parent))
from vulkan_hardware_plan import (GRID_SHA256, GRID_URL, HARDWARE, OTHER_MODES, REHEARSAL, STAGES, SYSTEMS,
                                  AdmissionRefusal, admit, matrix_row, on_a_branch)

ROOT = Path(__file__).resolve().parents[1]
INPUTS = (*OTHER_MODES, "TESTED_REF", "CPP_VULKAN_PRODUCT_RUN", "CPP_VULKAN_SYSTEMS", "WORKFLOW_EVENT",
          "WORKFLOW_REF", "WORKFLOW_RUN_ATTEMPT")


def admission():
    try:
        systems = admit({name: os.environ.get(name, "") for name in INPUTS}, lambda commit: on_a_branch(commit, ROOT))
    except AdmissionRefusal as refusal:
        print(f"::error::{refusal.reason}: {refusal}", file=sys.stderr)
        return 1
    print(f"systems={json.dumps(systems)}")
    rows = [matrix_row(name, os.environ["WORKFLOW_RUN_ID"], os.environ["WORKFLOW_RUN_ATTEMPT"]) for name in systems]
    print(f"matrix={json.dumps({'include': rows})}")
    return 0


def check_driver():
    """Download the driver on a free runner, so a changed or missing file never costs a paid minute."""
    digest = hashlib.sha256()
    with urllib.request.urlopen(GRID_URL, timeout=60) as response:
        while block := response.read(1 << 20):
            digest.update(block)
    if digest.hexdigest() != GRID_SHA256:
        print(f"::error::The NVIDIA driver at {GRID_URL} has SHA-256 {digest.hexdigest()}, not {GRID_SHA256}")
        return 1
    print(f"The NVIDIA driver download has the pinned SHA-256 {GRID_SHA256}")
    return 0


def prepare(args):
    import subprocess
    from vulkan_hardware_bundle import build

    golden = subprocess.check_output([sys.executable, "-B", "scripts/vulkan-headless-evidence.py", "golden-filter"],
                                     cwd=ROOT, text=True).strip()
    print(f"sha256={build(args, golden)}")
    return 0


def judge(args):
    from vulkan_hardware_verdict import verdict

    record, text = verdict(args.evidence, args.kind, args.systems, ROOT)
    args.output.write_text(json.dumps(record, indent=2, sort_keys=True) + "\n", encoding="utf-8")
    print(text)
    if summary := os.environ.get("GITHUB_STEP_SUMMARY"):
        with Path(summary).open("a", encoding="utf-8") as stream:
            stream.write(text + "\n")
    return int(not record["good"])


def on_machine(args):
    from vulkan_hardware_host import Bundle
    from vulkan_hardware_run import begin, stage

    bundle = Bundle(ROOT.parent)
    if args.command == "begin":
        return begin(bundle, args.kind, args.minutes, args.since, args.fences)
    return stage(bundle, args.command, args.only)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("admit", help="Check the dispatch inputs and print the paid matrix")
    commands.add_parser("driver", help="Check the NVIDIA driver download the paid Windows machine will make")
    bundle = commands.add_parser("bundle", help="Pack the tests and print the archive digest")
    bundle.add_argument("--system", choices=SYSTEMS, required=True)
    for name in ("library", "qualification", "native-build", "audit", "layer-manifest", "layer-library", "window", "archive"):
        bundle.add_argument(f"--{name}", type=Path, required=True)
    bundle.add_argument("--loader", type=Path, help="Vulkan loader to use in place of the machine's own, for Linux")
    bundle.add_argument("--c-runtime", type=Path, help="Folder with the Visual C++ runtime, for Windows")
    start = commands.add_parser("begin", help="Start the clock on the machine and check the unpacked files")
    start.add_argument("kind", choices=(HARDWARE, REHEARSAL))
    start.add_argument("--minutes", type=int, required=True, help="Minute after which no test goes on")
    start.add_argument("--since", type=float, help="When the job began, in seconds since 1970. Now by default")
    start.add_argument("--fences", action="store_true", help="Each loader and the driver here offer present fences")
    for name in STAGES:
        step = commands.add_parser(name)
        step.add_argument("--only", default="", help="Run only this group of the step, for a short rehearsal")
    result = commands.add_parser("verdict", help="Judge the uploaded evidence")
    result.add_argument("kind", choices=(HARDWARE, REHEARSAL))
    result.add_argument("systems", type=json.loads, help="JSON list of the systems that had to run")
    result.add_argument("evidence", type=Path)
    result.add_argument("output", type=Path)
    args = parser.parse_args()
    # Test names hold signs that the Windows code page lacks, and a print must not end a stage.
    for stream in (sys.stdout, sys.stderr):
        stream.reconfigure(encoding="utf-8", errors="replace")
    if args.command == "admit":
        return admission()
    if args.command == "driver":
        return check_driver()
    if args.command == "bundle":
        return prepare(args)
    return judge(args) if args.command == "verdict" else on_machine(args)


if __name__ == "__main__":
    raise SystemExit(main())
