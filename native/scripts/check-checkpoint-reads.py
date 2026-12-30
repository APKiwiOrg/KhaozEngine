#!/usr/bin/env python3
"""Check that the checkpoint identity covers every file that the compiler read for its objects.

A checkpoint is restored when the identity matches, so a file that these objects read and the identity leaves out would
let a build accept the state of another one. Run it after a build. It asks Ninja's dependency log for both sides.
"""

import argparse
import re
import subprocess
from pathlib import Path

from native_source import NATIVE
from ninja_qualification import CHECKPOINT, compiled_outputs, compiler_dependencies

HEADER = "checkpoint_build.hpp"
TARGETS = ("khaoz_native_core_objects", "khaoz_native_physics_objects", "Jolt")
TARGET = re.compile(rf"(?:^|/)CMakeFiles/({'|'.join(TARGETS)})\.dir/")
# What CMake writes for the build itself. The headers that a precompiled one names have their own records.
GENERATED = re.compile(rf"{HEADER}|cmake_pch\.hxx(?:\.\w+)?")


def check_checkpoint_reads(build, native=NATIVE):
    """Return how many files the identity covers, or raise for one that it leaves out."""
    build, native = build.resolve(), native.resolve()
    headers = sorted((build / CHECKPOINT).glob(f"*/{HEADER}"))
    if len(headers) != 1:
        raise ValueError(f"{build} holds {len(headers)} checkpoint identities, expected one")
    objects = {}
    for output in compiled_outputs(build):
        if match := TARGET.search(output.replace("\\", "/")):
            objects.setdefault(match[1], set()).add(build / output)
    if missing := set(TARGETS) - objects.keys():
        raise ValueError(f"{build} compiles nothing for {', '.join(sorted(missing))}")
    covered = {path.resolve() for path in compiler_dependencies(build, {headers[0]})}
    read = {path.resolve() for path in compiler_dependencies(build, set().union(*objects.values()))}
    left_out = []
    for path in sorted(read - covered):
        # The build folder can lie in the source folder and the other way round.
        built = path.is_relative_to(build) and not (native.is_relative_to(build) and path.is_relative_to(native))
        if built and not GENERATED.fullmatch(path.name) or not built and path.is_relative_to(native.parent):
            left_out.append(str(path))
    if left_out:
        raise ValueError("The checkpoint identity leaves out what its objects read:\n" + "\n".join(left_out))
    return len(covered)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("build", type=Path, help="a finished build folder with the physics domain")
    args = parser.parse_args()
    try:
        print(f"The checkpoint identity covers its objects with {check_checkpoint_reads(args.build)} files")
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"{error}\n")


if __name__ == "__main__":
    main()
