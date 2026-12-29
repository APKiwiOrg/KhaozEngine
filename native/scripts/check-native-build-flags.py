#!/usr/bin/env python3
"""Verify the Release floating-point options for native domains."""

import argparse
import re
from collections import Counter
from pathlib import Path, PureWindowsPath
from typing import NamedTuple

from compile_commands import (compile_arguments, compile_source, compile_target, compiler_options,
                               read_compile_commands)
from native_fp_exceptions import SHARED_RENDER_WORLDDATA_DOMAINS, documented_fp_options
from native_separate_tests import SEPARATE_TESTS
from native_sub_builds import SUB_BUILDS


class DomainTargets(NamedTuple):
    required: frozenset[str]
    tests: frozenset[str]


CORE_MATH = "khaoz_core_math.dir"
MATRIX_INVERSE = "khaoz_native_matrix_inverse_objects.dir"
SHARED_RENDER_WORLDDATA_TARGETS = {MATRIX_INVERSE, "khaoz_yyjson.dir", "khaoz_native_json_objects.dir"}
TERRAIN_CHUNK_TESTS = "khaoz_native_terrain_chunk_tests.dir"
TILES_ALLOCATION_TESTS = "khaoz_native_tiles_allocation_tests.dir"
DOMAINS = {
    "physics": DomainTargets(
        frozenset({"Jolt.dir", "khaoz_native_physics_objects.dir"}),
        frozenset({
            "khaoz_native_physics_checkpoint_tests.dir",
            "khaoz_native_physics_dynamics_tests.dir",
            "khaoz_native_physics_world_tests.dir",
            "khaoz_native_physics_shape_tests.dir",
            "khaoz_native_physics_allocation.dir",
            "khaoz_native_physics_allocation_first_touch.dir",
        }),
    ),
    "worlddata": DomainTargets(
        frozenset({"khaoz_native_worlddata_objects.dir", CORE_MATH}),
        frozenset({
            "khaoz_native_worlddata_tests.dir",
            TERRAIN_CHUNK_TESTS,
            TILES_ALLOCATION_TESTS,
            "khaoz_native_map_seed_tests.dir",
            "khaoz_native_tiles_catalog_failure_tests.dir",
        }),
    ),
}
# The pose passes give the bits of the C# evaluator. Other files of their targets set no option of their own.
POSE_PASSES = ("pose_passes.cpp", "pose_passes_fma.cpp")
TARGET_DOMAIN = {target: domain for domain, (required, tests) in DOMAINS.items() for target in required | tests}
SHARED_TARGETS = {"khaoz_native_objects.dir", "khaoz_native_tests.dir"}
SHARED_FP_OPTIONS = ("-ffp-contract=", "-ffp-model=", "-frounding-math", "-mfpmath=", "/fp:", "-fp:")
UNSAFE_FP_OPTIONS = {
    "-Ofast", "-ffast-math", "-funsafe-math-optimizations", "-fassociative-math",
    "-ffinite-math-only", "-fno-honor-infinities", "-fno-honor-nans", "-fno-signed-zeros",
    "-freciprocal-math", "-fapprox-func",
}
DETERMINISM = "JPH_CROSS_PLATFORM_DETERMINISTIC"
HARDENING = "_LIBCPP_HARDENING_MODE"
EXTENSIVE = "_LIBCPP_HARDENING_MODE_EXTENSIVE"
UNSUPPORTED_DEFINES = re.compile(
    r"^JPH_(?:USE_(?:SSE|AVX|FMADD|LZCNT|TZCNT|F16C|DX12|VK|MTL|CPU_COMPUTE)"
    r"|DOUBLE_PRECISION|PROFILE_ENABLED|EXTERNAL_PROFILE|DEBUG_RENDERER)"
)


def preprocessor_defines(options):
    definitions = {}
    operands = iter(options)
    for option in operands:
        prefix = option[:2]
        if prefix in {"-D", "/D", "-U", "/U"}:
            name, _, value = (option[2:] or next(operands, "")).partition("=")
            if prefix.endswith("D"):
                definitions[name] = value
            else:
                definitions.pop(name, None)
    return definitions


def precise_fp_without_contraction(options):
    model = "precise"
    contraction = None
    for option in options:
        if option in UNSAFE_FP_OPTIONS:
            return False
        if option.startswith("-ffp-model="):
            model = option.split("=", 1)[1]
            contraction = "off" if model == "strict" else None
        elif option.startswith("-ffp-contract="):
            contraction = option.split("=", 1)[1]
    return model in {"precise", "strict"} and contraction == "off"


def verify_release_options(rid, source, options, definitions, clang_cl=False):
    if rid == "win-x64":
        msvc = {option[1:].lower() for option in options if option.startswith(("/", "-"))}
        clang_options = [option[7:] if option[:7].lower() == "/clang:" else option for option in options]
        # Contraction is Clang's to switch off, and every /fp: of clang-cl sets it again.
        if clang_cl:
            precise = (precise_fp_without_contraction(clang_options)
                       and not any(option.startswith("fp:") for option in msvc))
        else:
            precise = bool({"fp:precise", "fp:strict"} & msvc) and not UNSAFE_FP_OPTIONS.intersection(clang_options)
        if {"fp:contract", "fp:fast"} & msvc or not precise:
            raise ValueError(f"{source}: expected precise or strict MSVC FP with contraction off")
        if "mt" not in msvc or {"md", "mdd", "mtd"} & msvc:
            raise ValueError(f"{source}: expected the static Release MSVC runtime")
    else:
        if not precise_fp_without_contraction(options):
            raise ValueError(f"{source}: expected precise FP with contraction off")
        if rid == "osx-arm64" and definitions.get(HARDENING) != EXTENSIVE:
            raise ValueError(f"{source}: expected extensive libc++ hardening")


def verify_vptr_scope(source, options, target, includes_jolt):
    consumer = includes_jolt and target != "Jolt.dir" and TARGET_DOMAIN.get(target) == "physics"
    sanitizer_enabled = False
    vptr_enabled = False
    vptr_excluded = False
    for option in options:
        flag, _, kinds = option.partition("=")
        kinds = set(kinds.split(","))
        if flag == "-fsanitize":
            sanitizer_enabled = True
            if {"undefined", "vptr"} & kinds:
                vptr_enabled = True
        elif flag == "-fno-sanitize" and {"all", "undefined", "vptr"} & kinds:
            if not consumer or option != "-fno-sanitize=vptr":
                raise ValueError(f"{source}: only Jolt consumers may use the vptr-only sanitizer exception")
            vptr_enabled = False
            vptr_excluded = True
    if consumer and vptr_enabled:
        raise ValueError(f"{source}: Jolt consumers require -fno-sanitize=vptr")
    if vptr_excluded and not sanitizer_enabled:
        raise ValueError(f"{source}: the Jolt vptr exception requires a sanitizer build")


def verify_shared_fp_scope(rid, entry, target, options, definitions):
    allowed = documented_fp_options(target, compile_source(entry), msvc=rid == "win-x64")
    if any(define.startswith("JPH_") for define in definitions) or any(
            option.lower().startswith(SHARED_FP_OPTIONS) and option not in allowed for option in options):
        raise ValueError(f"{entry['file']}: domain FP options leaked into a shared translation unit")


def pose_pass(source):
    parts = PureWindowsPath(source).parts
    return parts[-1] if parts[-4:-1] == ("src", "render", "animation") and parts[-1] in POSE_PASSES else None


def sub_build_compiler(rid, entry):
    """Whether clang-cl compiles this entry, which only a listed sub-build may."""
    if rid != "win-x64":
        return False
    driver = PureWindowsPath(compile_arguments(entry, windows=True)[0]).stem.casefold()
    if driver != "clang-cl":
        return False
    if PureWindowsPath(entry.get("directory", "")).name not in SUB_BUILDS:
        raise ValueError(f"{entry['file']}: clang-cl outside a listed sub-build")
    return True


def audit_release_fp(rid, entries, domains=None):
    counts = Counter()
    found = set()
    passes = set()
    for entry in entries:
        source = entry["file"]
        options = compiler_options(entry, rid)
        definitions = preprocessor_defines(options)
        name = compile_target(entry)
        if name is None:
            raise ValueError(f"{source}: missing CMake target in compile output")
        includes_jolt = DETERMINISM in definitions
        clang_cl = sub_build_compiler(rid, entry)
        verify_vptr_scope(source, options, name, includes_jolt)
        if name in SHARED_RENDER_WORLDDATA_TARGETS:
            verify_release_options(rid, source, options, definitions, clang_cl)
            counts[name] += 1
            continue
        if file := pose_pass(source):
            verify_release_options(rid, source, options, definitions, clang_cl)
            counts[name] += 1
            passes.add(file)
            continue
        domain = TARGET_DOMAIN.get(name)
        if domain is None:
            if name in SHARED_TARGETS:
                verify_shared_fp_scope(rid, entry, name, options, definitions)
            continue

        if domain == "physics":
            if not includes_jolt:
                raise ValueError(f"{source}: missing {DETERMINISM} in {name}")
            for define in definitions:
                if UNSUPPORTED_DEFINES.match(define):
                    raise ValueError(f"{source}: unexpected compile definition {define}")
        verify_release_options(rid, source, options, definitions, clang_cl)
        counts[name] += 1
        found.add(domain)

    if domains is None:
        if counts.keys() & SHARED_RENDER_WORLDDATA_TARGETS:
            found.add("render")
        selected = found or {"physics"}
    else:
        selected = set(domains)
    required = {target for domain in selected & DOMAINS.keys() for target in DOMAINS[domain].required}
    if selected & SHARED_RENDER_WORLDDATA_DOMAINS:
        required.update(SHARED_RENDER_WORLDDATA_TARGETS)
    if counts[MATRIX_INVERSE] > 1:
        raise ValueError("the shared matrix inverse must be compiled once")
    if missing := required - counts.keys():
        raise ValueError(f"compilation database is missing targets: {', '.join(sorted(missing))}")
    if "render" in (domains or ()) and (missing := set(POSE_PASSES) - passes):
        raise ValueError(f"compilation database is missing render sources: {', '.join(sorted(missing))}")
    return counts


def audit_release_test_fp(rid, entries, domains):
    test_targets = {"khaoz_native_tests.dir"} | {target for domain in DOMAINS.values() for target in domain.tests}
    tests = [entry for entry in entries if compile_target(entry) in test_targets]
    counts = audit_release_fp(rid, tests, ())
    if "worlddata" in domains:
        for target in (TERRAIN_CHUNK_TESTS, TILES_ALLOCATION_TESTS):
            if target not in counts:
                raise ValueError(f"full compilation database is missing test target: {target}")
    return counts


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rid", choices=("linux-x64", "linux-arm64", "osx-arm64", "win-x64"))
    parser.add_argument("compile_commands", type=Path)
    parser.add_argument("--domains", help="semicolon-separated list of configured native domains")
    parser.add_argument("--test-compile-commands", type=Path,
                        help="full build compilation database for a separate test target audit")
    parser.add_argument("--without-tests", action="append", default=[], choices=SEPARATE_TESTS,
                        help="domain whose tests another job builds")
    args = parser.parse_args()
    database = args.compile_commands
    try:
        entries = read_compile_commands(database.read_bytes())
        domains = None if args.domains is None else args.domains.split(";")
        counts = audit_release_fp(args.rid, entries, domains)
        if args.test_compile_commands is not None:
            database = args.test_compile_commands
            test_entries = read_compile_commands(database.read_bytes())
            test_domains = {TARGET_DOMAIN[target] for target in counts if target in TARGET_DOMAIN}
            if domains is not None:
                test_domains = domains
            counts.update(audit_release_test_fp(args.rid, test_entries, set(test_domains) - set(args.without_tests)))
    except (KeyError, TypeError, ValueError, OSError) as exc:
        parser.exit(1, f"{database}: {exc}\n")
    targets = ", ".join(f"{target} ({count})" for target, count in sorted(counts.items()))
    print(f"Verified native FP options for {targets}." if targets else "No native FP targets selected.")


if __name__ == "__main__":
    main()
