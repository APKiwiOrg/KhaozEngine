#!/usr/bin/env python3
"""Build a fresh native library from committed inputs and record its qualification."""

import argparse
import json
import os
from pathlib import Path
import re
import subprocess

from native_build_recipe import read_recipe, worldmath_llvm_identity
from native_build_tools import install_worldmath_llvm
from native_isa import audit_target_flags
from native_source import NATIVE, committed_files, export_snapshot, source_identity, verify_contents
from native_stage import LIBRARIES, domain_set, sha256
from ninja_qualification import COMPILE_EVIDENCE, shipping_compile_commands, shipping_notice_inputs

PRECOMPILED_HEADERS = re.compile(r"^KHAOZ_NATIVE_PRECOMPILED_HEADERS:\w+=(?!(?:0|OFF|NO|FALSE|N)?$)", re.M | re.I)


def build_qualified(rid, preset, build, domains, native=NATIVE, *, cmake="cmake", ninja=None, archive_cache=None):
    source = source_identity(native)
    if rid == "win-x64" and (os.environ.get("CL") or os.environ.get("_CL_")):
        raise ValueError("MSVC environment options are absent from the Ninja compile commands")
    build = build.resolve()
    build.mkdir(parents=True)
    snapshot = export_snapshot(native, source["commit"], build / "source")
    tracked = committed_files(native, source["commit"])
    verify_contents(snapshot.parent, tracked)
    configure = [cmake, "--preset", preset, "-B", str(build), f"-DKHAOZ_NATIVE_DOMAINS={';'.join(domains)}",
                 "-DCMAKE_SUPPRESS_REGENERATION=ON"]
    if ninja is not None:
        configure.append(f"-DCMAKE_MAKE_PROGRAM:FILEPATH={ninja.as_posix()}")
    worldmath_subbuild = rid == "win-x64" and "worlddata" in domains
    clang_cl = None
    if worldmath_subbuild:
        target = read_recipe(snapshot)["shipping"][rid]
        llvm = target["build_tools"]["clang-cl"]
        clang_cl, builtins = install_worldmath_llvm(llvm, build / "llvm-toolchain", archive_cache)
        configure.extend([f"-DKHAOZ_NATIVE_CORE_MATH_CLANG_CL:FILEPATH={clang_cl.as_posix()}",
                          f"-DKHAOZ_NATIVE_CORE_MATH_BUILTINS:FILEPATH={builtins.as_posix()}"])
    subprocess.run(configure, cwd=snapshot, check=True)
    if PRECOMPILED_HEADERS.search((build / "CMakeCache.txt").read_text(encoding="utf-8")):
        raise ValueError(f"Preset {preset} builds with precompiled headers, which can hide a missing include")
    commands = shipping_compile_commands(build, worldmath_subbuild=worldmath_subbuild)
    for command in commands:
        translation_unit = (Path(command["directory"]) / command["file"]).resolve()
        if not translation_unit.is_relative_to(build):
            raise ValueError(f"Native compile source is outside the qualified build: {translation_unit}")
    flags = audit_target_flags(rid, commands, worldmath_clang=clang_cl)
    subprocess.run([cmake, "--build", str(build)], cwd=snapshot, check=True)
    verify_contents(snapshot.parent, tracked)
    if shipping_compile_commands(build, worldmath_subbuild=worldmath_subbuild) != commands:
        raise ValueError("Ninja's native compile commands changed during the build")
    database = build / COMPILE_EVIDENCE
    database.write_text(json.dumps(commands, indent=2) + "\n", encoding="utf-8")
    receipt = {
        "rid": rid, "preset": preset, "source": source, "domains": domains, "target_flags": flags,
        "compile_database_sha256": sha256(database),
        "build_library_sha256": sha256(build / LIBRARIES[rid]),
        "notice_inputs": shipping_notice_inputs(build, snapshot, commands),
    }
    if worldmath_subbuild:
        receipt["worldmath_llvm"] = worldmath_llvm_identity(rid, domains, target)
    (build / "qualified-build.json").write_text(json.dumps(receipt, indent=2) + "\n", encoding="utf-8")
    print(f"Qualified {rid} across {len(commands)} shipping compile commands with {receipt['compile_database_sha256']}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rid", choices=LIBRARIES)
    parser.add_argument("preset")
    parser.add_argument("build", type=Path)
    parser.add_argument("--domains", default="")
    parser.add_argument("--cmake", default="cmake")
    parser.add_argument("--ninja", type=Path)
    parser.add_argument("--archive-cache", type=Path)
    args = parser.parse_args()
    try:
        build_qualified(args.rid, args.preset, args.build, domain_set(args.domains),
                        cmake=args.cmake, ninja=args.ninja, archive_cache=args.archive_cache)
    except (OSError, ValueError, TypeError, KeyError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"Native build refused: {error}\n")


if __name__ == "__main__":
    main()
