#!/usr/bin/env python3
"""Fetch the window fixture of the build that made this job's native stage, or say that the job has to build one."""

import argparse
import json
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
from zipfile import BadZipFile

RESOLVER = runpy.run_path(str(Path(__file__).with_name("resolve-native-stage.py")))
RID = "osx-arm64"
ARTIFACT = "metal-cocoa-test-fixture"
LIBRARIES = {"libkhaoz_native.dylib", "libkhaoz_gpu_window_fixture.dylib"}
UNAVAILABLE = (*RESOLVER["INVALID_INVENTORY"], BadZipFile, subprocess.CalledProcessError,
               RESOLVER["GitHubTransientFailure"])


def origin(receipt, stage):
    """The run and attempt that built the stage. A library run can pass one on, and its inventory then names the builder."""
    entry = RESOLVER["read_inventory"](stage)[RID]
    if entry["library"]["sha256"] != receipt["sha256"]:
        raise ValueError("the stage of this job differs from its receipt")
    built = entry.get("taken_over") or receipt["producer"]
    return built["run"], built["attempt"]


def fetch(run, attempt, destination):
    """Take the pair by the upload that the log of its build names, as the stage itself is taken."""
    info = RESOLVER["github_object"](f"actions/runs/{run}/attempts/{attempt}")
    if info.get("path") != f".github/workflows/{RESOLVER['WORKFLOW']}" or not RESOLVER["same_repository"](info):
        raise ValueError(f"run {run} is no Product CI run of this repository")
    jobs = RESOLVER["jobs_in_attempt"](run, attempt, info["head_sha"])
    job = RESOLVER["producer"](filter(RESOLVER["successful_job"], jobs), f"Build: native-{RID}")
    artifact = RESOLVER["logged_upload"](job, RESOLVER["rows_for_job"](job), ARTIFACT)
    RESOLVER["download_verified"](artifact, destination)
    if found := {path.name for path in destination.iterdir()} ^ LIBRARIES:
        raise ValueError(f"artifact {artifact[0]} differs from the pair in {', '.join(sorted(found))}")
    print(f"Metal window fixture of run {run}, attempt {attempt}, artifact {artifact[0]}", file=sys.stderr)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("receipt", help="Receipt of the native stage, empty for a stage without one")
    parser.add_argument("library", type=Path, help="Library folder of that stage")
    parser.add_argument("destination", type=Path)
    args = parser.parse_args()
    try:
        if not args.receipt:
            raise ValueError("this run records no producer of its native stage")
        fetch(*origin(json.loads(Path(args.receipt).read_text()), args.library / "../.."), args.destination)
        print("found=true")
    except UNAVAILABLE as error:
        if isinstance(error, OSError) and error.errno in RESOLVER["LOCAL_FAULTS"]:
            raise
        shutil.rmtree(args.destination, ignore_errors=True)
        reason = " ".join(str(error).split())
        print(f"::notice title=Metal window fixture::This job builds the pair itself, because {reason}", file=sys.stderr)
        print("found=false")


if __name__ == "__main__":
    main()
