"""Inspect native import closure and platform floors with each host's binary tools."""

import os
import re
import subprocess

from native_binary_identity import check_binary_identity
from native_stage import NATIVE


def tool(*command):
    return subprocess.check_output(command, text=True, errors="replace", env={**os.environ, "LC_ALL": "C"})


def linux(rid, library):
    dynamic = tool("readelf", "-dW", library)
    if re.search(r"\((?:RPATH|RUNPATH|FILTER|AUXILIARY|AUDIT|DEPAUDIT)\)", dynamic):
        raise ValueError("Unexpected ELF dynamic search or load directive")
    dependencies = re.findall(r"\(NEEDED\).*?\[([^\]]+)\]", dynamic)
    if len(dependencies) != dynamic.count("(NEEDED)"):
        raise ValueError("Could not read every ELF dependency")
    if "libc.so.6" not in dependencies:
        raise ValueError("Expected an ELF libc.so.6 dependency")
    if any(re.match(r"lib(?:stdc\+\+|gcc_s)\.so(?:\.|$)", name) for name in dependencies):
        raise ValueError(f"Unexpected dynamic C++ runtime import: {dependencies}")
    versions = tool("readelf", "-VW", library)
    needs = versions.partition("Version needs section")[2]
    names = re.findall(r"\bName:\s+(GLIBC_\S+)", needs)
    if not names or any(not re.fullmatch(r"GLIBC_\d+(?:\.\d+)+", name) for name in names):
        raise ValueError(f"Unexpected glibc symbol versions: {names}")
    newest = max(tuple(map(int, name.removeprefix("GLIBC_").split("."))) for name in names)
    if newest > (2, 28):
        raise ValueError(f"glibc {'.'.join(map(str, newest))} exceeds the 2.28 ceiling")
    notes = tool("readelf", "-nW", library)
    isa = re.findall(r"\bx86 ISA needed:\s*(.+)$", notes, re.M)
    if isa and (rid != "linux-x64" or isa != ["x86-64-baseline"]):
        raise ValueError(f"Unexpected required ELF ISA: {isa}")
    return {"dependencies": dependencies, "highest_glibc": ".".join(map(str, newest))}


def load_field(load, name, pattern):
    values = re.findall(rf"^[ \t]*{name}[ \t]+({pattern})[ \t]*$", load, re.M)
    if len(values) != 1:
        raise ValueError(f"Expected one Mach-O {name} field")
    return values[0]


def macos(library):
    loads = re.split(r"^Load command \d+[ \t]*$", tool("otool", "-l", library), flags=re.M)[1:]
    dependencies = []
    builds = []
    dylib_loads = {"LC_LOAD_DYLIB", "LC_LOAD_WEAK_DYLIB", "LC_REEXPORT_DYLIB",
                   "LC_LOAD_UPWARD_DYLIB", "LC_LAZY_LOAD_DYLIB"}
    for load in loads:
        command = load_field(load, "cmd", r"LC_[A-Z0-9_]+")
        if command in dylib_loads | {"LC_ID_DYLIB"}:
            fields = re.findall(r"^[ \t]*name[ \t]+(.+?) \(offset (\d+)\)[ \t]*$", load, re.M)
            size = int(load_field(load, "cmdsize", r"\d+"))
            if len(fields) != 1 or not 24 <= int(fields[0][1]) < size:
                raise ValueError(f"Invalid Mach-O dylib name: {command}")
            if command in dylib_loads:
                dependencies.append(fields[0][0])
        elif command == "LC_BUILD_VERSION":
            builds.append((load_field(load, "platform", r"\S+"), load_field(load, "minos", r"\S+")))
        elif "DYLIB" in command or command in {"LC_RPATH", "LC_LOAD_DYLINKER", "LC_DYLD_ENVIRONMENT"}:
            raise ValueError(f"Unexpected Mach-O dynamic search or load command: {command}")
    if len(builds) != 1 or builds[0][0].lower() not in {"1", "macos"} or builds[0][1] != "15.0":
        raise ValueError(f"Expected a macOS 15.0 build version, got {builds}")
    required = {"/usr/lib/libc++.1.dylib", "/usr/lib/libSystem.B.dylib"}
    if not required <= set(dependencies) or any(
            not dependency.startswith(("/usr/lib/", "/System/")) for dependency in dependencies):
        raise ValueError(f"Expected system libc++, libSystem and system dependencies, got {dependencies}")
    return {"dependencies": dependencies, "minimum_os": builds[0][1]}


def windows(library):
    imports = tool("dumpbin", "/NOLOGO", "/DEPENDENTS", library)
    dependencies = [name.lower() for name in re.findall(r"^\s+([^\s]+\.dll)\s*$", imports, re.I | re.M)]
    if any(re.match(r"^(?:msvcp|msvcr|vcruntime|ucrtbase|api-ms-win-crt)", name) for name in dependencies):
        raise ValueError(f"Unexpected dynamic CRT import: {dependencies}")
    return {"dependencies": dependencies}


def inspect_runtime(rid, library, domains):
    check_binary_identity(rid, library)
    if rid.startswith("linux-"):
        facts = linux(rid, library)
    elif rid == "osx-arm64":
        facts = macos(library)
    else:
        facts = windows(library)

    allowlist = NATIVE / "ci/runtime-floor" / rid
    allowed = set()
    for domain in ["core", *domains]:
        path = allowlist / f"{domain}.txt"
        if path.exists() or domain == "core":
            allowed.update(line for line in path.read_text(encoding="utf-8").splitlines()
                           if line and not line.startswith("#"))
    dependencies = set(facts["dependencies"])
    if not dependencies or dependencies - allowed:
        raise ValueError(f"{rid} has unexpected runtime imports: {sorted(dependencies - allowed)}")
    return {**facts, "dependencies": sorted(dependencies)}
