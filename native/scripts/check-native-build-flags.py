#!/usr/bin/env python3
"""Verify the Release floating-point options for native domains."""

import argparse
import re
from collections import Counter
from pathlib import Path, PurePosixPath
from typing import NamedTuple

from compile_commands import compiler_options, read_compile_commands


class DomainTargets(NamedTuple):
    required: frozenset[str]
    tests: frozenset[str]


CORE_MATH = "khaoz_core_math.dir"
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
        frozenset({"khaoz_native_worlddata_objects.dir", CORE_MATH, "khaoz_yyjson.dir"}),
        frozenset({"khaoz_native_worlddata_tests.dir"}),
    ),
}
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


def verify_release_options(rid, source, options, definitions, target):
    if rid == "win-x64":
        msvc = {option[1:].lower() for option in options if option.startswith(("/", "-"))}
        clang_options = [option[7:] if option[:7].lower() == "/clang:" else option for option in options]
        if target == CORE_MATH:
            precise = precise_fp_without_contraction(clang_options)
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


def verify_shared_fp_scope(rid, source, target, options, definitions):
    path = PurePosixPath(source.replace("\\", "/"))
    allowed = ()
    if target == "khaoz_native_objects.dir" and path.parts[-3:] == ("src", "image", "jpeg_thumbnail.cpp"):
        allowed = ("/fp:strict", "-fp:strict") if rid == "win-x64" else ("-ffp-contract=off",)
    if any(define.startswith("JPH_") for define in definitions) or any(
            option.startswith(SHARED_FP_OPTIONS) and option not in allowed for option in options):
        raise ValueError(f"{source}: domain FP options leaked into a shared translation unit")


def audit_release_fp(rid, entries, domains=None):
    counts = Counter()
    found = set()
    for entry in entries:
        source = entry["file"]
        options = compiler_options(entry, rid)
        definitions = preprocessor_defines(options)
        output = entry.get("output", "").replace("\\", "/")
        target = re.search(r"(?:^|/)CMakeFiles/([^/]+[.]dir)/", output)
        if target is None:
            raise ValueError(f"{source}: missing CMake target in compile output")
        name = target[1]
        includes_jolt = DETERMINISM in definitions
        verify_vptr_scope(source, options, name, includes_jolt)
        domain = TARGET_DOMAIN.get(name)
        if domain is None:
            if name in SHARED_TARGETS:
                verify_shared_fp_scope(rid, source, name, options, definitions)
            continue

        if domain == "physics":
            if not includes_jolt:
                raise ValueError(f"{source}: missing {DETERMINISM} in {name}")
            for define in definitions:
                if UNSUPPORTED_DEFINES.match(define):
                    raise ValueError(f"{source}: unexpected compile definition {define}")
        verify_release_options(rid, source, options, definitions, name)
        counts[name] += 1
        found.add(domain)

    selected = (found or {"physics"}) if domains is None else set(domains)
    required = {target for domain in selected & DOMAINS.keys() for target in DOMAINS[domain].required}
    if missing := required - counts.keys():
        raise ValueError(f"compilation database is missing targets: {', '.join(sorted(missing))}")
    return counts


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rid", choices=("linux-x64", "linux-arm64", "osx-arm64", "win-x64"))
    parser.add_argument("compile_commands", type=Path)
    parser.add_argument("--domains", help="semicolon-separated list of configured native domains")
    args = parser.parse_args()
    try:
        entries = read_compile_commands(args.compile_commands.read_bytes())
        domains = None if args.domains is None else args.domains.split(";")
        counts = audit_release_fp(args.rid, entries, domains)
    except (KeyError, TypeError, ValueError, OSError) as exc:
        parser.exit(1, f"{args.compile_commands}: {exc}\n")
    targets = ", ".join(f"{target} ({count})" for target, count in sorted(counts.items()))
    print(f"Verified native FP options for {targets}." if targets else "No native FP targets selected.")


if __name__ == "__main__":
    main()
