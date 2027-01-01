#!/usr/bin/env python3
"""Check that a source with strict floating point calculates the same with its precompiled header as without.

Clang can drop the strict mark of a function that comes out of a precompiled header. So this compiles each source that
has both, once with its header and once without, and compares every function before any optimization. It builds the
headers itself and needs a configured dev build.

Exit status: 0 when every source calculates the same, 1 for a finding or a source that could not be compared.
"""

import argparse
from concurrent.futures import ThreadPoolExecutor
from importlib import import_module
import json
import os
from pathlib import Path
import re
import shlex
import subprocess
import sys

from compile_commands import compile_arguments, compile_target, read_compile_commands
from ninja_qualification import ninja_program

dev_sources = import_module("check-native-dev-sources")
fp_scope = import_module("check-native-fp-scope")

NATIVE = dev_sources.NATIVE
BEFORE_OPTIMIZATION = ("-S", "-emit-llvm", "-Xclang", "-disable-llvm-passes", "-g0", "-o", "-")
NAME = re.compile(r'@("[^"]+"|[\w.$-]+)(?: = |\()')
ATTRIBUTES = re.compile(r"^attributes (#\d+) = \{ (.*) \}\n", re.M)
# A quoted text can hold what looks like a group of attributes.
GROUP = re.compile(r'"[^"]*"| ?#\d+')
# Comments, and the nodes with the position of inline assembly in the source, say nothing about the code.
COMMENT = re.compile(r"^;.*\n", re.M)
POSITION = re.compile(r"!srcloc (!\d+)")
STRICT = " strictfp"
FLOATING_POINT = re.compile(r"\b(?:half|bfloat|float|double|fp128|x86_fp80)\b")


class Unit:
    """A compile command with strict floating point and the precompiled header that it takes, if any."""

    def __init__(self, entry):
        self.entry = entry
        self.directory = Path(entry["directory"])
        self.source = Path(os.path.normpath(self.directory / entry["file"]))
        self.plain, self.used_pch = dev_sources.without_pch(entry)
        arguments = compile_arguments(entry, windows=False)
        self.header = self.directory / arguments[arguments.index("-include-pch") + 2] if self.used_pch else None

    @property
    def name(self):
        return str(self.source.relative_to(NATIVE)) if self.source.is_relative_to(NATIVE) else str(self.source)

    def module(self, entry):
        command = [compile_arguments(entry, windows=False)[0], *dev_sources.include_guard.own_options(entry),
                   *BEFORE_OPTIMIZATION, str(self.source)]
        result = subprocess.run(command, cwd=self.directory, capture_output=True, text=True)
        if result.returncode != 0:
            raise ValueError(result.stderr)
        return result.stdout


def strict_units(build):
    """Every source of the build with strict floating point, whichever folder or target it is in."""
    entries = read_compile_commands((build / "compile_commands.json").read_bytes())
    return [Unit(entry) for entry in entries if Path(entry["file"]).name not in dev_sources.CMAKE_PCH_HEADERS
            and fp_scope.effective_fp_access(entry, False, [])[0]]


def parts(module, kinds):
    """Map every function, value, type and other part of a module to its text, with attributes in place of their number."""
    attributes = {group: text.split() for group, text in ATTRIBUTES.findall(module)}
    positions = set(POSITION.findall(module))

    def named(match):
        if match[0].startswith('"'):
            return match[0]
        words = attributes[match[0].strip()]
        others = " ".join(word for word in words if word != STRICT.strip())
        return (f" #{kinds.setdefault(others, len(kinds))}" if others else "") + STRICT * (STRICT.strip() in words)

    rest, *functions = GROUP.sub(named, COMMENT.sub("", ATTRIBUTES.sub("", f"\n{module}"))).split("\ndefine ")
    found = {}
    for function in functions:
        end = function.index("\n}")
        found[name_of(function)] = function[:end]
        rest += function[end + 2:]
    for line in rest.splitlines():
        name = name_of(line) if line.startswith(("@", "declare ")) else line.partition(" = ")[0]
        if name not in positions:
            found[name] = found.get(name, "") + line
    return found


def name_of(text):
    return NAME.search(text)[1].strip('"')


def differences(taken, plain):
    """Name what differs, functions first. Only a part without a floating point value may have another strict mark."""
    found = {}
    for name in taken.keys() | plain.keys():
        with_header, without = taken.get(name, ""), plain.get(name, "")
        if with_header.replace(STRICT, "") != without.replace(STRICT, ""):
            found[name] = "is not the same with the header"
        elif with_header != without and FLOATING_POINT.search(without):
            found[name] = "has another strict mark with the header"
    return sorted(found.items(), key=lambda item: (item[0][:1] in "!%$", item[0]))


def run_ninja(build, *targets):
    subprocess.run([ninja_program(build), *targets], cwd=build, check=True)


def build_headers(build, units):
    """Build the headers and every generated file that the sources read."""
    targets = {str(unit.header.relative_to(build)) for unit in units}
    targets |= {f"cmake_object_order_depends_target_{compile_target(unit.entry).removesuffix('.dir')}" for unit in units}
    run_ninja(build, *sorted(targets))


def readable(name):
    return subprocess.run(["c++filt", "-n", name], capture_output=True, text=True, check=True).stdout.strip()


def compare(unit):
    """Return how many parts of the source have a floating point value, and a finding for each part that differs."""
    try:
        modules = unit.module(unit.entry), unit.module(unit.plain)
    except ValueError as error:
        return 0, [{"source": unit.name, "function": "", "problem": "does not compile", "output": str(error)}]
    kinds = {}
    taken, plain = (parts(module, kinds) for module in modules)
    return (sum(bool(FLOATING_POINT.search(part)) for part in plain.values()),
            [{"source": unit.name, "function": readable(name), "problem": problem} for name, problem in differences(taken, plain)])


def chosen(units, sources):
    wanted = {(Path.cwd() / source).resolve() for source in sources}
    if missing := wanted - {unit.source.resolve() for unit in units}:
        raise ValueError("Without strict floating point or without a precompiled header: "
                         + ", ".join(map(str, sorted(missing))))
    return [unit for unit in units if not wanted or unit.source.resolve() in wanted]


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("sources", nargs="*", type=Path, help="compare only these, every one when none is named")
    parser.add_argument("--build", type=Path, default=dev_sources.DEV_BUILD, help="configured build folder")
    parser.add_argument("--jobs", type=int, default=4)
    parser.add_argument("--report", type=Path, help="write the findings there as JSON")
    args = parser.parse_args()
    try:
        build = args.build.resolve()
        # An edit of a build file counts only after CMake wrote the compile commands again.
        run_ninja(build, "build.ninja")
        strict = strict_units(build)
        with_header = [unit for unit in strict if unit.used_pch]
        units = chosen(with_header, args.sources)
        if not units:
            raise ValueError("No source with strict floating point takes a precompiled header")
        build_headers(build, units)
        with ThreadPoolExecutor(max_workers=args.jobs) as pool:
            results = list(pool.map(compare, units))
    except subprocess.CalledProcessError as error:
        print(f"{shlex.join(map(str, error.cmd))}: {error.stderr or error}", file=sys.stderr)
        return 1
    except (OSError, KeyError, TypeError, ValueError) as error:
        print(error, file=sys.stderr)
        return 1

    calculating, findings = sum(count for count, _ in results), [row for _, rows in results for row in rows]
    if not calculating and not findings:
        findings.append({"source": units[0].name, "function": "", "problem": "and all others show no floating point value"})
    if args.report:
        args.report.write_text(json.dumps(findings, indent=1) + "\n", encoding="utf-8")
    for finding in findings:
        print(f"{finding['source']}: {finding['function']} {finding['problem']}\n{finding.get('output', '')}".rstrip())
    print(f"{len(strict)} compile commands with strict floating point, {len(with_header)} of them with a precompiled header")
    for unit in strict:
        if not unit.used_pch:
            print(f"  without one: {unit.name}")
    print(f"{len(units)} compared, {calculating} functions and constants with floating point, {len(findings)} findings")
    return int(bool(findings))


if __name__ == "__main__":
    sys.exit(main())
