#!/usr/bin/env python3
"""Verify the Release compiler options for native physics."""

import argparse
import re
from collections import Counter
from pathlib import Path

from compile_commands import compiler_options, read_compile_commands

PHYSICS_TARGETS = {"Jolt.dir", "khaoz_native_physics_objects.dir"}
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


def verify_release_options(rid, source, options, definitions):
    if rid == "win-x64":
        msvc = {option[1:].lower() for option in options if option.startswith(("/", "-"))}
        if {"fp:contract", "fp:fast"} & msvc or not {"fp:precise", "fp:strict"} & msvc:
            raise ValueError(f"{source}: expected precise or strict MSVC FP with contraction off")
        if "mt" not in msvc or {"md", "mdd", "mtd"} & msvc:
            raise ValueError(f"{source}: expected the static Release MSVC runtime")
    else:
        if "-ffp-contract=off" not in options or any(
            option in {"-ffast-math", "-Ofast"}
            or (option.startswith("-ffp-contract=") and option != "-ffp-contract=off")
            for option in options
        ):
            raise ValueError(f"{source}: expected precise FP with contraction off")
        if rid == "osx-arm64" and definitions.get(HARDENING) != EXTENSIVE:
            raise ValueError(f"{source}: expected extensive libc++ hardening")
    for name in definitions:
        if UNSUPPORTED_DEFINES.match(name):
            raise ValueError(f"{source}: unexpected compile definition {name}")


def audit_release_fp(rid, entries):
    counts = Counter()
    for entry in entries:
        source = entry["file"]
        options = compiler_options(entry, rid)
        definitions = preprocessor_defines(options)
        output = entry.get("output", "").replace("\\", "/")
        target = re.search(r"(?:^|/)CMakeFiles/([^/]+[.]dir)/", output)
        if target is None:
            raise ValueError(f"{source}: missing CMake target in compile output")
        name = target[1]
        physics = name in PHYSICS_TARGETS or Path(source).name == "test_physics_world.cpp"
        if not physics:
            if name == "khaoz_native_objects.dir" and (
                    DETERMINISM in definitions or any(
                        option.startswith(("-ffp-contract=", "-frounding-math", "/fp:", "-fp:")) for option in options)):
                raise ValueError(f"{source}: physics options leaked into a shared translation unit")
            continue

        if DETERMINISM not in definitions:
            raise ValueError(f"{source}: missing {DETERMINISM} in {name}")
        verify_release_options(rid, source, options, definitions)
        counts[name] += 1

    if missing := PHYSICS_TARGETS - counts.keys():
        raise ValueError(f"compilation database is missing targets: {', '.join(sorted(missing))}")
    return counts


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rid", choices=("linux-x64", "linux-arm64", "osx-arm64", "win-x64"))
    parser.add_argument("compile_commands", type=Path)
    args = parser.parse_args()
    try:
        entries = read_compile_commands(args.compile_commands.read_bytes())
        counts = audit_release_fp(args.rid, entries)
    except (KeyError, TypeError, ValueError, OSError) as exc:
        parser.exit(1, f"{args.compile_commands}: {exc}\n")
    print("Verified native physics options for " + ", ".join(
        f"{target} ({count})" for target, count in sorted(counts.items())))


if __name__ == "__main__":
    main()
