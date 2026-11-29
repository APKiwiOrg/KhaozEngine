#!/usr/bin/env python3
"""Verify the Release compiler options for the Jolt spike."""

import argparse
import ctypes
import hashlib
import json
import os
import re
import subprocess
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


def verify_cost_binary(flags, expected_flags, database_hash, compiled_database_hash):
    if not flags & 16:
        raise ValueError("The staged library is not a Release cost build.")
    if flags != expected_flags:
        raise ValueError("The staged library flags differ from the audited compiler options.")
    if database_hash != compiled_database_hash:
        raise ValueError("The staged library was built with a different compilation database.")


def compiled_identity(image, export, length):
    read = getattr(image, export)
    read.argtypes = (ctypes.POINTER(ctypes.c_uint8), ctypes.c_uint32)
    read.restype = ctypes.c_uint32
    result = (ctypes.c_uint8 * length)()
    if read(result, length) != length:
        raise ValueError(f"The staged library lacks {export} provenance.")
    return bytes(result).decode("ascii")


def write_cost_audit(args, entries, database):
    if args.rid not in {"osx-arm64", "linux-x64"}:
        raise ValueError("A cost build audit requires the matching arm64 macOS or x64 Linux host.")
    arm = args.rid == "osx-arm64"
    for entry in entries:
        options = compiler_options(entry, args.rid)
        definitions = preprocessor_defines(options)
        if ("NDEBUG" not in definitions or {"_DEBUG", "JPH_DEBUG"} & definitions.keys()
                or "-O0" in options):
            raise ValueError(f"{entry['file']}: expected Release compilation.")
        if "khaoz_native_objects.dir/" in entry.get("output", ""):
            if definitions.get("KHAOZ_COST_PROBES") != ("1" if args.probes == "on" else "0"):
                raise ValueError(f"{entry['file']}: unexpected attribution probe mode.")
        if arm:
            if not any(option == "-arch" and options[i + 1:i + 2] == ["arm64"]
                       for i, option in enumerate(options)):
                raise ValueError(f"{entry['file']}: expected the arm64 target.")
        elif "-march=x86-64" not in options or "-msse2" not in options or any(
                option.startswith(("-mavx", "-msse3", "-mssse3", "-msse4", "-mfma", "-mcpu="))
                or option.startswith("-march=") and option != "-march=x86-64" for option in options):
            raise ValueError(f"{entry['file']}: expected the SSE2 floor.")

    image = ctypes.CDLL(str(args.artifact.resolve()))
    flags = image.khaoz_physics_cost_flags
    flags.argtypes = ()
    flags.restype = ctypes.c_uint32
    expected = (1 if args.determinism == "on" else 0) | 2 | (8 if arm else 4) | 16
    expected |= 32 if args.probes == "on" else 0
    database_hash = hashlib.sha256(database).hexdigest()
    compiled_hash = compiled_identity(image, "khaoz_physics_cost_database", 64)
    verify_cost_binary(flags(), expected, database_hash, compiled_hash)

    repo = Path(__file__).resolve().parents[2]
    if subprocess.run(["git", "-C", repo, "diff", "--quiet", "HEAD", "--"], check=False).returncode != 0:
        raise ValueError("The cost build checkout has tracked changes.")
    sha = subprocess.check_output(["git", "-C", repo, "rev-parse", "HEAD"], text=True).strip()
    if compiled_identity(image, "khaoz_physics_cost_source", 40) != sha:
        raise ValueError("The staged library was built for a different checkout.")

    runner = {key: os.environ[name] for key, name in (("run", "GITHUB_RUN_ID"), ("attempt", "GITHUB_RUN_ATTEMPT"),
                                                     ("job", "GITHUB_JOB"), ("name", "RUNNER_NAME"))}
    if not all(runner.values()):
        raise ValueError("The build audit requires the complete runner identity.")
    result = {
        "sha": sha,
        "rid": args.rid,
        "artifactHash": hashlib.sha256(args.artifact.read_bytes()).hexdigest(),
        "compileCommandsHash": database_hash,
        "determinism": args.determinism,
        "instructionSet": "NEON" if arm else "SSE2",
        "floatingPoint": "precise/no-contraction",
        "runner": runner,
        "instrumented": args.probes == "on",
    }
    args.receipt.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rid", choices=("linux-x64", "linux-arm64", "osx-arm64", "win-x64"))
    parser.add_argument("compile_commands", type=Path)
    parser.add_argument("--determinism", choices=("on", "off"), default="on")
    parser.add_argument("--probes", choices=("on", "off"), default="on")
    parser.add_argument("--artifact", type=Path)
    parser.add_argument("--receipt", type=Path)
    args = parser.parse_args()
    if bool(args.artifact) != bool(args.receipt):
        parser.error("--artifact and --receipt must be supplied together")
    try:
        database = args.compile_commands.read_bytes()
        entries = read_compile_commands(database)
        counts, defines = audit_release_fp(args.rid, entries, deterministic=args.determinism == "on")
        compiler, = (args.compile_commands.parent / "CMakeFiles").glob("*/CMakeCXXCompiler.cmake")
        for line in compiler.read_text(encoding="utf-8").splitlines():
            if re.match(r"set\(CMAKE_CXX_COMPILER(?:_ID|_VERSION)? ", line):
                print(line)
        if args.artifact:
            write_cost_audit(args, entries, database)
    except (AttributeError, KeyError, TypeError, ValueError, OSError, subprocess.CalledProcessError) as exc:
        parser.exit(1, f"{args.compile_commands}: {exc}\n")

    print(f"{len(entries)} compile commands with contraction off")
    print(f"{DETERMINISM} {args.determinism}: " + ", ".join(f"{target} ({count})" for target, count in sorted(counts.items())))
    print(f"Compile defines: {' '.join(sorted(defines))}")


if __name__ == "__main__":
    main()
