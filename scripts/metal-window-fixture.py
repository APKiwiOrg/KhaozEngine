#!/usr/bin/env python3
"""Fetch the window fixture of the build that made this job's native stage, or say that the job has to build one."""

import argparse
import json
from pathlib import Path
import shutil
import subprocess
import sys
from zipfile import BadZipFile

sys.path.insert(0, str(Path(__file__).resolve().parent))
from stage_fixture_artifact import RESOLVER, build_uploads, fetch_upload, origin

RID = "osx-arm64"
ARTIFACT = "metal-cocoa-test-fixture"
LIBRARIES = {"libkhaoz_native.dylib", "libkhaoz_gpu_window_fixture.dylib"}
UNAVAILABLE = (*RESOLVER["INVALID_INVENTORY"], BadZipFile, subprocess.CalledProcessError,
               RESOLVER["GitHubTransientFailure"])


def fetch(run, attempt, destination):
    job, rows = build_uploads(run, attempt, RID)
    artifact = fetch_upload(job, rows, ARTIFACT, destination, LIBRARIES)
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
        fetch(*origin(json.loads(Path(args.receipt).read_text()), args.library / "../..", RID), args.destination)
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
