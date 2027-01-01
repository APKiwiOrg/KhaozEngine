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
DEFINITION = re.compile(r"^define .*", re.M)
GROUP = re.compile(r"#\d+")
# Both compiles write the same text apart from the numbers of attribute groups and metadata.
NUMBERING = re.compile(r"(?:, )?!\w+ !\d+|!\d+| ?#\d+")
STRICT_GROUP = re.compile(r"^attributes (#\d+) = \{.*\bstrictfp\b", re.M)
OPERATION = re.compile(r"  (?:%\S+ = )?(?:fadd|fsub|fmul|fdiv|frem|fneg|fcmp|fptosi|fptoui|sitofp|uitofp|fptrunc|fpext)\b"
                       r"|@llvm\.[\w.]+\.(?:v\d+)?f(?:16|32|64|80|128)\b[\w.]*\(")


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
        return Module(result.stdout)


def strict_units(build):
    """Every source of the build with strict floating point, whichever folder or target it is in."""
    entries = read_compile_commands((build / "compile_commands.json").read_bytes())
    return [Unit(entry) for entry in entries if Path(entry["file"]).name not in dev_sources.CMAKE_PCH_HEADERS
            and fp_scope.effective_fp_access(entry, False, [])[0]]


class Module:
    """What the compiler made of a source: every function and global value as text, and which functions are strict."""

    def __init__(self, text):
        strict = set(STRICT_GROUP.findall(text))
        self.strict = {name_of(line) for line in DEFINITION.findall(text) if not strict.isdisjoint(GROUP.findall(line))}
        values, *functions = NUMBERING.sub("", f"\n{text}").split("\ndefine ")
        self.functions = {name_of(function): function[:function.index("\n}")] for function in functions}
        self.texts = {name_of(line): line for line in values.splitlines() if line.startswith("@")} | self.functions

    def operations(self):
        return sum(len(OPERATION.findall(function)) for function in self.functions.values())


def name_of(text):
    return NAME.search(text)[1].strip('"')


def differences(taken, plain):
    """Name what the header changes. A function that calculates nothing may lose its strict mark."""
    found = {name: "is not the same with the header" for name in taken.texts.keys() | plain.texts.keys()
             if taken.texts.get(name) != plain.texts.get(name)}
    found |= {name: "has another strict mark with the header" for name in (taken.strict ^ plain.strict) - found.keys()
              if OPERATION.search(plain.functions[name])}
    return sorted(found.items())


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
    """Return how many operations the source has, and a finding for each function that differs."""
    try:
        taken, plain = unit.module(unit.entry), unit.module(unit.plain)
    except ValueError as error:
        return 0, [{"source": unit.name, "function": "", "problem": "does not compile", "output": str(error)}]
    differing = differences(taken, plain)
    return plain.operations(), [{"source": unit.name, "function": readable(name), "problem": problem}
                                for name, problem in differing]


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

    operations, findings = sum(count for count, _ in results), [row for _, rows in results for row in rows]
    if not operations and not findings:
        findings.append({"source": units[0].name, "function": "", "problem": "and all others show no floating point operation"})
    if args.report:
        args.report.write_text(json.dumps(findings, indent=1) + "\n", encoding="utf-8")
    for finding in findings:
        print(f"{finding['source']}: {finding['function']} {finding['problem']}\n{finding.get('output', '')}".rstrip())
    print(f"{len(strict)} compile commands with strict floating point, {len(with_header)} of them with a precompiled header")
    for unit in strict:
        if not unit.used_pch:
            print(f"  without one: {unit.name}")
    print(f"{len(units)} compared, {operations} floating point operations, {len(findings)} findings")
    return int(bool(findings))


if __name__ == "__main__":
    sys.exit(main())
