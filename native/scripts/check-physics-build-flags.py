#!/usr/bin/env python3
"""Verify the Release compiler options for the Jolt spike."""

import argparse
import re
from collections import Counter
from pathlib import Path

from compile_commands import compiler_options, read_compile_commands

JOLT_TARGETS = {"Jolt.dir", "khaoz_native_objects.dir"}
DETERMINISM = "JPH_CROSS_PLATFORM_DETERMINISTIC"
HARDENING = "_LIBCPP_HARDENING_MODE"
EXTENSIVE = "_LIBCPP_HARDENING_MODE_EXTENSIVE"
UNSUPPORTED_DEFINES = re.compile(
    r"^(?:JPH_USE_(?:SSE|AVX|FMADD|LZCNT|TZCNT|F16C)|JPH_DOUBLE_PRECISION)"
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


def audit_release_fp(rid, entries, deterministic=True):
    counts = Counter()
    expected_targets = JOLT_TARGETS.copy()
    wrong_definitions = {}
    compile_defines = set()
    for entry in entries:
        source = entry["file"]
        options = compiler_options(entry, rid)
        definitions = preprocessor_defines(options)
        verify_release_options(rid, source, options, definitions)

        output = entry.get("output", "").replace("\\", "/")
        target = re.search(r"(?:^|/)CMakeFiles/([^/]+\.dir)/", output)
        if target is None:
            raise ValueError(f"{source}: missing CMake target in compile output")
        name = target[1]
        counts[name] += 1
        if DETERMINISM in definitions or any("/third_party/jolt/" in flag.replace("\\", "/") for flag in options):
            expected_targets.add(name)
        if (DETERMINISM in definitions) != deterministic:
            wrong_definitions.setdefault(name, source)
        compile_defines.update(
            f"{name}={value}" if value else name
            for name, value in definitions.items()
            if name.startswith(("JPH_", "_LIBCPP_", "_GLIBCXX_"))
        )

    if missing := JOLT_TARGETS - counts.keys():
        raise ValueError(f"compilation database is missing targets: {', '.join(sorted(missing))}")
    for target in sorted(expected_targets):
        if source := wrong_definitions.get(target):
            problem = "missing" if deterministic else "unexpected"
            raise ValueError(f"{source}: {problem} {DETERMINISM} in {target}")
    return {target: counts[target] for target in expected_targets}, compile_defines


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rid", choices=("linux-x64", "linux-arm64", "osx-arm64", "win-x64"))
    parser.add_argument("compile_commands", type=Path)
    parser.add_argument("--determinism", choices=("on", "off"), default="on")
    args = parser.parse_args()
    try:
        entries = read_compile_commands(args.compile_commands.read_bytes())
        counts, defines = audit_release_fp(args.rid, entries, deterministic=args.determinism == "on")
        compiler, = (args.compile_commands.parent / "CMakeFiles").glob("*/CMakeCXXCompiler.cmake")
        for line in compiler.read_text(encoding="utf-8").splitlines():
            if re.match(r"set\(CMAKE_CXX_COMPILER(?:_ID|_VERSION)? ", line):
                print(line)
    except (KeyError, TypeError, ValueError, OSError) as exc:
        parser.exit(1, f"{args.compile_commands}: {exc}\n")

    print(f"{len(entries)} compile commands with contraction off")
    print(f"{DETERMINISM} {args.determinism}: " + ", ".join(f"{target} ({count})" for target, count in sorted(counts.items())))
    print(f"Compile defines: {' '.join(sorted(defines))}")


if __name__ == "__main__":
    main()
