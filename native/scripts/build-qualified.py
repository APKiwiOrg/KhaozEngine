#!/usr/bin/env python3
"""Build a fresh native library from committed inputs and record its qualification."""

import argparse
from importlib import import_module
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import time

from native_build_recipe import needs_pinned_llvm, read_recipe, worldmath_llvm_identity
from native_build_tools import install_worldmath_llvm
from native_isa import audit_target_flags
from native_macos_toolchain import MacToolchain
from native_object_cache import QualifiedObjectCache
from native_pdb_lines import check_pose_lines
from native_pose_object import check_pose_object
from native_separate_tests import SEPARATE_TESTS
from native_source import NATIVE, committed_files, export_snapshot, source_identity, verify_contents
from native_stage import LIBRARIES, domain_set, sha256
from native_sub_builds import POSE_PASSES, WORLDMATH
from ninja_qualification import COMPILE_EVIDENCE, shipping_compile_commands, shipping_notice_inputs

CHECK_CHECKPOINT_READS = import_module("check-checkpoint-reads").check_checkpoint_reads
PRECOMPILED_HEADERS = re.compile(r"^KHAOZ_NATIVE_PRECOMPILED_HEADERS:\w+=(?!(?:0|OFF|NO|FALSE|N)?$)", re.M | re.I)


def build_qualified(rid, preset, build, domains, native=NATIVE, *, cmake="cmake", ninja=None, archive_cache=None,
                    library_only=False, without_tests=(), objects=None, compile_all=False, ccache=None):
    started = time.monotonic()
    if objects is None and (compile_all or ccache is not None):
        raise ValueError("--compile-all and --ccache require --objects")
    source = source_identity(native)
    if rid == "win-x64" and (os.environ.get("CL") or os.environ.get("_CL_")):
        raise ValueError("MSVC environment options are absent from the Ninja compile commands")
    build = build.resolve()
    build.mkdir(parents=True)
    snapshot = export_snapshot(native, source["commit"], build / "source")
    tracked = committed_files(native, source["commit"])
    verify_contents(snapshot.parent, tracked)
    configure = [cmake, "--preset", preset, "-B", str(build), f"-DKHAOZ_NATIVE_DOMAINS={';'.join(domains)}",
                 "-DCMAKE_SUPPRESS_REGENERATION=ON", f"-DPython3_EXECUTABLE:FILEPATH={Path(sys.executable).as_posix()}"]
    configure += [f"-DKHAOZ_NATIVE_{domain.upper()}_TESTS=OFF" for domain in without_tests]
    if ninja is not None:
        configure.append(f"-DCMAKE_MAKE_PROGRAM:FILEPATH={ninja.as_posix()}")
    pinned_llvm = needs_pinned_llvm(rid, domains)
    pose_passes = rid == "win-x64" and "render" in domains
    sub_builds = [sub_build for sub_build, selected in ((WORLDMATH, pinned_llvm), (POSE_PASSES, pose_passes)) if selected]
    clang_cl = None
    if pinned_llvm:
        target = read_recipe(snapshot)["shipping"][rid]
        llvm = target["build_tools"]["clang-cl"]
        clang_cl, builtins = install_worldmath_llvm(llvm, build / "llvm-toolchain", archive_cache)
        configure.extend([f"-DKHAOZ_NATIVE_CORE_MATH_CLANG_CL:FILEPATH={clang_cl.as_posix()}",
                          f"-DKHAOZ_NATIVE_CORE_MATH_BUILTINS:FILEPATH={builtins.as_posix()}"])
    mac_toolchain = MacToolchain(require_sdk=objects is not None) if rid == "osx-arm64" else None
    cache = None
    environment = {key: value for key, value in os.environ.items() if key != "CCC_OVERRIDE_OPTIONS"} if mac_toolchain else None
    if objects is not None:
        cache = QualifiedObjectCache(build, snapshot, rid, objects, ccache=ccache, compile_all=compile_all,
                                     mac_toolchain=mac_toolchain)
        configure.extend(cache.configure())
        environment = cache.environment
    audit = {"launcher": cache.setting, "require_launcher": mac_toolchain is not None} if cache else {}
    subprocess.run(configure, cwd=snapshot, env=environment, check=True)
    settings = (build / "CMakeCache.txt").read_text(encoding="utf-8")
    if cache and (toolchain := mac_toolchain or cache.msvc):
        toolchain.verify_compilers(settings)
    if PRECOMPILED_HEADERS.search(settings):
        raise ValueError(f"Preset {preset} builds with precompiled headers, which can hide a missing include")
    commands = shipping_compile_commands(build, sub_builds=sub_builds, **audit)
    for command in commands:
        translation_unit = (Path(command["directory"]) / command["file"]).resolve()
        if not translation_unit.is_relative_to(build):
            raise ValueError(f"Native compile source is outside the qualified build: {translation_unit}")
    flags = audit_target_flags(rid, commands, clang_cl=clang_cl)
    target_only = ["--target", "khaoz_native"] if library_only else []
    # One failed run then shows the errors of every source.
    subprocess.run([cmake, "--build", str(build), *target_only, "--", "-k", "0"], cwd=snapshot, env=environment, check=True)
    reused_objects, cache_misses = cache.object_counts() if cache else (0, 0)
    verify_contents(snapshot.parent, tracked)
    if shipping_compile_commands(build, sub_builds=sub_builds, **audit) != commands:
        raise ValueError("Ninja's native compile commands changed during the build")
    if "physics" in domains:
        CHECK_CHECKPOINT_READS(build, snapshot, tracked=tracked)
    pose_object = None
    if pose_passes:
        # The sub-build compiles that one file, which shipping_compile_commands has made sure of.
        compiled = next(entry for entry in commands if Path(entry["directory"]).name == POSE_PASSES.directory)
        pose_object = Path(compiled["directory"]) / compiled["output"]
        check_pose_object(pose_object, clang_cl.with_name("llvm-objdump.exe"))
        check_pose_lines(build / LIBRARIES[rid])
    database = build / COMPILE_EVIDENCE
    database.write_text(json.dumps(commands, indent=2) + "\n", encoding="utf-8")
    receipt = {
        "rid": rid, "preset": preset, "source": source, "domains": domains, "target_flags": flags,
        "reused_objects": reused_objects, "cache_misses": cache_misses,
        "compile_database_sha256": sha256(database),
        "build_library_sha256": sha256(build / LIBRARIES[rid]),
        "notice_inputs": shipping_notice_inputs(build, snapshot, commands),
    }
    if mac_toolchain:
        receipt["mac_toolchain"] = mac_toolchain.record
    if cache and cache.msvc:
        receipt["msvc_toolchain"] = cache.msvc.digest
    if pinned_llvm:
        receipt["worldmath_llvm"] = worldmath_llvm_identity(rid, domains, target)
    if pose_object is not None:
        receipt["pose_object"] = {"path": pose_object.resolve().relative_to(build).as_posix(),
                                  "sha256": sha256(pose_object)}
    (build / "qualified-build.json").write_text(json.dumps(receipt, indent=2) + "\n", encoding="utf-8")
    if mac_toolchain and (summary := os.environ.get("GITHUB_STEP_SUMMARY")):
        outputs = {row.split("\t")[3] for row in (build / ".ninja_log").read_text().splitlines()[1:]}
        total = sum(path.endswith((".o", ".pch")) for path in outputs)
        with open(summary, "a", encoding="utf-8") as stream:
            print(f"Mac build reused {reused_objects:,} of {total:,} objects in {(time.monotonic() - started) / 60:.2f} minutes.",
                  file=stream)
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
    parser.add_argument("--objects", type=Path, help="Cache compiled objects")
    parser.add_argument("--compile-all", action="store_true", help="Populate the object cache without reusing objects")
    parser.add_argument("--ccache", type=Path, help="Use this installed recipe ccache instead of searching PATH")
    parser.add_argument("--library-only", action="store_true", help="Leave the native test programs unbuilt")
    parser.add_argument("--without-tests", action="append", default=[], choices=SEPARATE_TESTS,
                        help="Leave out the native tests of this domain, because another job runs them")
    args = parser.parse_args()
    try:
        build_qualified(args.rid, args.preset, args.build, domain_set(args.domains),
                        cmake=args.cmake, ninja=args.ninja, archive_cache=args.archive_cache,
                        library_only=args.library_only, without_tests=args.without_tests,
                        objects=args.objects, compile_all=args.compile_all, ccache=args.ccache)
    except (OSError, ValueError, TypeError, KeyError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"Native build refused: {error}\n")


if __name__ == "__main__":
    main()
