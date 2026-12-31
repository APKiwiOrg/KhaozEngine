#!/usr/bin/env python3
"""Check that the checkpoint identity covers every file that the compiler read for its objects.

A checkpoint is restored when the identity matches, so a file that these objects read and the identity leaves out would
let a build accept the state of another one. Run it after a build. It asks Ninja's dependency log for both sides.
"""

import argparse
import os
import re
import subprocess
from pathlib import Path

from checkpoint_commands import TARGETS, checkpoint_commands, pch_inputs
from checkpoint_includes import literal_includes
from compile_commands import compile_target
from native_source import NATIVE
from ninja_qualification import CHECKPOINT, compiled_outputs, compiler_dependency_records

HEADER = "checkpoint_build.hpp"
# Compilers search this folder by themselves, and what lies there is no part of them.
LOCAL_HEADERS = Path("/usr/local/include")
RECORDS = ("Ninja's record of what the compiler read is not complete. Check the depfile of GCC and Clang or the output of "
           "/showIncludes, and build again in an empty folder.")


def check_checkpoint_reads(build, native=NATIVE, *, tracked=None):
    """Return how many files the identity covers, or raise for one that it leaves out."""
    build, native = build.resolve(), native.resolve()
    cache = (build / "CMakeCache.txt").read_text(encoding="utf-8")
    build_type = re.search(r"^CMAKE_BUILD_TYPE:\w+=(.*)$", cache, re.M)
    configuration = build_type[1] if build_type else ""
    header = build / CHECKPOINT / configuration / HEADER
    if not header.is_file():
        raise ValueError(f"{header}: missing checkpoint identity")
    commands = checkpoint_commands(build, configuration)
    objects = {command.output: command for command in commands}
    compiled = {build / output for output in compiled_outputs(build) if compile_target({"output": output}) in TARGETS}
    if compiled != objects.keys():
        raise ValueError(f"{build}: Ninja and the compile database differ on checkpoint compile outputs")

    records = compiler_dependency_records(build, {header, *objects})
    covered = {path.resolve() for path in records.pop(header)}
    generated = {header, *pch_inputs(commands)}
    precompiled = {command.pch_header for command in commands if command.pch_header}
    read, local = set(), set()
    checkpoint = native / CHECKPOINT / "checkpoint.cpp"
    if not any(command.source == checkpoint for command in commands):
        raise ValueError(f"{checkpoint}: missing checkpoint compile command")
    for output, paths in records.items():
        command = objects[output]
        source = command.source
        # A link in the folder can lead anywhere, so its own name counts as well.
        local.update(path for path in paths if any(Path(name).is_relative_to(LOCAL_HEADERS)
                                                   for name in (os.path.abspath(path), path.resolve())))
        paths = {path.resolve() for path in paths}
        if source == checkpoint and header not in paths:
            raise ValueError(f"{source}: no read of {header} is recorded. {RECORDS}")
        if (not paths - {source} and command.reports_precompiled(precompiled)
                and (command.paths[1] or any(literal_includes(source, source.read_bytes())))):
            raise ValueError(f"{source}: no header is recorded, although it includes some. {RECORDS}")
        read.update(paths)
        read.add(source)

    left_out = [f"{path}: any compiler finds it there by itself. Remove it, or include a copy from the checkout" for path in sorted(local)]
    for path in sorted(read - generated):
        built = path.is_relative_to(build) and not (native.is_relative_to(build) and path.is_relative_to(native))
        added = tracked is not None and path.is_relative_to(native) and path.relative_to(native.parent).as_posix() not in tracked
        if built:
            left_out.append(f"{path}: the build wrote it. Commit the file, or hash it in write_checkpoint_identity.py")
        elif added:
            left_out.append(f"{path}: Git does not hold it. Commit it")
        elif path not in covered and path.is_relative_to(native.parent):
            left_out.append(f"{path}: the walk through the includes did not find it. Name its folder with -I or -isystem")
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
