#!/usr/bin/env python3
"""Reject Jolt instrumentation symbols from the native shipping build."""

import argparse
import re
import subprocess
from pathlib import Path


PROBE_TYPES = (
    "Profiler", "ProfileStartMeasurement", "ProfileEndMeasurement", "ProfileThread", "ProfileSample",
    "ProfileMeasurement", "ExternalProfileMeasurement", "DebugRenderer", "DebugRendererSimple",
    "DebugRendererRecorder", "DebugRendererPlayback",
)
ITANIUM = re.compile(r"3JPH(?:" + "|".join(f"{len(name)}{name}" for name in PROBE_TYPES) + ")")
MSVC = re.compile(r"(?:" + "|".join(PROBE_TYPES) + r")@JPH@")


def check_symbols(rid, library, archive):
    if rid == "win-x64":
        if archive is None:
            raise ValueError("The Windows probe audit requires the linked Jolt archive.")
        # The PE image has no private symbol table. Inspect the static link input before symbols are discarded.
        output = subprocess.check_output(
            ["dumpbin", "/NOLOGO", "/SYMBOLS", archive], text=True, errors="replace",
        )
        names = [line.split("|", 1)[1].split()[0] for line in output.splitlines() if "|" in line]
        pattern = MSVC
    else:
        flags = ["-Uj"] if rid == "osx-arm64" else ["--defined-only", "-j"]
        names = subprocess.check_output(["nm", *flags, library], text=True, errors="replace").splitlines()
        pattern = ITANIUM

    if not names:
        raise ValueError("The probe audit received an empty symbol table.")
    if probes := sorted({name for name in names if pattern.search(name)}):
        raise ValueError("Jolt instrumentation symbols: " + ", ".join(probes[:8]))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rid", choices=("linux-x64", "linux-arm64", "osx-arm64", "win-x64"))
    parser.add_argument("library", type=Path)
    parser.add_argument("--jolt-archive", type=Path)
    args = parser.parse_args()
    try:
        check_symbols(args.rid, args.library, args.jolt_archive)
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"Physics probe audit refused: {error}\n")
    print(f"Verified {args.rid} Jolt instrumentation symbols are absent.")


if __name__ == "__main__":
    main()
