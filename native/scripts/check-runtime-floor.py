#!/usr/bin/env python3
"""Audit a staged library's architecture, target flags, linked runtimes and OS floor."""

import argparse
import hashlib
import os
import re
import subprocess
from pathlib import Path

from compile_commands import compiler_options, read_compile_commands

LINUX_MACHINES = {
    "linux-x64": ("Advanced Micro Devices X86-64", "ld-linux-x86-64.so.2"),
    "linux-arm64": ("AArch64", "ld-linux-aarch64.so.1"),
}
LINUX_SYSTEM = {"libc.so.6", "libm.so.6", "libpthread.so.0", "libdl.so.2", "librt.so.1"}
MAC_SYSTEM = {"/usr/lib/libc++.1.dylib", "/usr/lib/libSystem.B.dylib"}
WINDOWS_SYSTEM = {"kernel32.dll"}
ISA_FLOORS = {
    "linux-x64": "SSE2",
    "win-x64": "SSE2",
    "linux-arm64": "ARMv8-A with NEON",
    "osx-arm64": "Apple arm64",
}
TARGET_SELECTORS = {"-arch", "-march", "-mcpu", "-target-cpu", "-target-feature"}
X64_EXTENSIONS = re.compile(r"^(?:sse[34]|ssse|avx|fma|bmi|f16c|lzcnt|popcnt|aes|pclmul|sha|adx|rdrnd|rdseed)")


def target_flags(options):
    arguments = iter(option for option in options if option != "-Xclang")
    for option in arguments:
        key, separator, value = option.partition("=")
        if key in TARGET_SELECTORS:
            yield key, value if separator else next(arguments, "")
        elif option.casefold().startswith(("/arch:", "-arch:")):
            yield "/arch", option.split(":", 1)[1]
        elif option.startswith(("-m", "+")):
            yield "", option


def target_flag_supported(rid, key, value):
    value = value.casefold()
    if not value:
        return False
    if rid.endswith("-x64"):
        if key in {"-march", "-mcpu", "-target-cpu"}:
            return value == "x86-64"
        if key == "/arch":
            return value == "sse2"
        if key == "-arch":
            return value == "x86_64"
        feature = value[2:] if value.startswith("-m") else value.removeprefix("+")
        return not X64_EXTENSIONS.match(feature)

    if key in {"-march", "-mcpu", "-target-cpu"}:
        name, *features = value.split("+")
        baseline = {"armv8-a"} if key == "-march" else {"generic", "armv8-a"}
        if rid == "osx-arm64" and key != "-march":
            baseline.add("apple-m1")
        return name in baseline and all(arm_feature_supported(feature) for feature in features)
    if key in {"-arch", "/arch"}:
        return key == "-arch" and value in {"aarch64", "arm64"}
    if value.startswith("+"):
        return arm_feature_supported(value[1:])
    return True


def arm_feature_supported(feature):
    return feature in {"neon", "simd", "fp", "fp-armv8"} or feature.startswith("no")


def audit_target_flags(rid, entries):
    require(entries, "expected a nonempty compilation database")
    for entry in entries:
        flags = list(target_flags(compiler_options(entry, rid)))
        for key, value in flags:
            flag = f"{key}={value}" if key else value
            require(target_flag_supported(rid, key, value),
                    f"{entry['file']}: {flag} exceeds the {ISA_FLOORS[rid]} target floor")
        if rid in LINUX_MACHINES:
            require(any(key in {"-march", "-mcpu", "-target-cpu"} for key, _ in flags),
                    f"{entry['file']}: expected an explicit Linux baseline architecture")


def require(condition, text):
    if not condition:
        raise ValueError(text)


def audit_linux(rid, metadata):
    machine, loader = LINUX_MACHINES[rid]
    require(re.findall(r"^\s*Machine:\s*(.+)$", metadata, re.M) == [machine]
            and re.search(r"^\s*Class:\s*ELF64$", metadata, re.M)
            and re.search(r"^\s*Type:\s*DYN\b", metadata, re.M),
            f"expected ELF64 shared library for {machine}")
    deps = set(re.findall(r"\(NEEDED\)\s+Shared library: \[([^\]]+)\]", metadata))
    require("libc.so.6" in deps and deps <= LINUX_SYSTEM | {loader},
            f"unexpected Linux dependencies: {', '.join(sorted(deps))}")

    glibc = re.findall(r"\bName: GLIBC_(\S+)", metadata)
    require(glibc and all(re.fullmatch(r"\d+\.\d+(?:\.\d+)?", version) for version in glibc),
            f"missing or unsupported glibc version requirements: {', '.join(glibc)}")
    newest = max(glibc, key=lambda version: tuple(map(int, version.split("."))))
    require(tuple(map(int, newest.split("."))) <= (2, 28, 0), f"glibc {newest} exceeds 2.28")

    isa = re.findall(r"\bx86 ISA needed:\s*(.+)$", metadata, re.M)
    require(not isa or (rid == "linux-x64" and isa == ["x86-64-baseline"]),
            f"unexpected required ISA: {', '.join(isa)}")
    note = f", GNU ISA note: {isa[0]}" if isa else ""
    return f"{machine} ELF64, glibc {newest}, dependencies: {', '.join(sorted(deps))}{note}"


def audit_macos(header, loads):
    architectures = re.findall(r"^\s*MH_MAGIC_64\s+(\S+)\s+(\S+)\s+\S+\s+(\S+)", header, re.M)
    require(architectures == [("ARM64", "ALL", "DYLIB")], f"expected a thin ARM64 dylib: {architectures}")
    commands = re.split(r"^\s*cmd\s+", loads, flags=re.M)[1:]
    targets = [part for part in commands if part.startswith("LC_BUILD_VERSION\n")]
    require(len(targets) == 1 and re.search(r"^\s*platform\s+(?:1|MACOS)$", targets[0], re.M)
            and re.search(r"^\s*minos\s+15\.0(?:\.0)?$", targets[0], re.M),
            "expected macOS 15.0 deployment metadata")
    deps = set()
    for part in commands:
        command = part.splitlines()[0]
        if command.endswith("_DYLIB") and command != "LC_ID_DYLIB":
            name = re.search(r"^\s*name\s+(.+?)\s+\(offset \d+\)", part, re.M)
            require(name is not None, f"missing dependency name for {command}")
            deps.add(name[1])
    require(deps == MAC_SYSTEM, f"unexpected macOS dependencies: {', '.join(sorted(deps))}")
    return f"ARM64 dylib, macOS 15.0, dependencies: {', '.join(sorted(deps))}"


def audit_windows(header, imports):
    machines = re.findall(r"^\s*([\dA-F]+) machine \(.+\)$", header, re.I | re.M)
    require(machines == ["8664"] and re.search(r"^\s*DLL$", header, re.M)
            and re.search(r"^\s*20B magic # \(PE32\+\)$", header, re.I | re.M),
            f"expected an x64 PE32+ DLL: {machines}")
    deps = {match.lower() for match in re.findall(r"^\s*(\S+\.dll)\s*$", imports, re.I | re.M)}
    require(deps == WINDOWS_SYSTEM, f"unexpected Windows dependencies: {', '.join(sorted(deps))}")
    return f"x64 PE32+ DLL, dependencies: {', '.join(sorted(deps))}"


def command(*args):
    return subprocess.check_output(args, text=True, env={**os.environ, "LC_ALL": "C"})


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rid", choices=ISA_FLOORS)
    parser.add_argument("library", type=Path)
    parser.add_argument("compile_commands", type=Path)
    args = parser.parse_args()
    lib = args.library.resolve()
    try:
        database = args.compile_commands.read_bytes()
        entries = read_compile_commands(database)
        audit_target_flags(args.rid, entries)
        if args.rid in LINUX_MACHINES:
            result = audit_linux(args.rid, command("readelf", "-hdVnW", lib))
        elif args.rid == "osx-arm64":
            result = audit_macos(command("otool", "-hv", lib), command("otool", "-l", lib))
        else:
            result = audit_windows(command("dumpbin", "/NOLOGO", "/HEADERS", lib),
                                   command("dumpbin", "/NOLOGO", "/DEPENDENTS", lib))
        library_hash = hashlib.sha256(lib.read_bytes()).hexdigest()
    except (KeyError, TypeError, OSError, ValueError, subprocess.CalledProcessError) as exc:
        parser.exit(1, f"{args.rid} {lib}: {exc}\n")
    print(f"{args.rid} {lib}: {result}")
    print(f"Verified the {ISA_FLOORS[args.rid]} target floor across {len(entries)} compile commands")
    print(f"Library SHA-256 {library_hash} | Compile database SHA-256 {hashlib.sha256(database).hexdigest()}")


if __name__ == "__main__":
    main()
