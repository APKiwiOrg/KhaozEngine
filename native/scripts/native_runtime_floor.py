"""Inspect native import closure and platform floors from native binaries."""

import os
import re
import subprocess
import sys

from native_binary_identity import check_binary_identity
from native_macho_floor import macos
from native_stage import NATIVE


def tool(*command):
    result = subprocess.run(command, capture_output=True, text=True, errors="replace",
                            env={**os.environ, "LC_ALL": "C"})
    try:
        result.check_returncode()
    except subprocess.CalledProcessError as error:
        if diagnostic := error.stderr.strip():
            raise ValueError(f"{error}\n{diagnostic}") from error
        raise
    if result.stderr:
        sys.stderr.write(result.stderr)
    return result.stdout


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
