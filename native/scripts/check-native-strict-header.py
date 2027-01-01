#!/usr/bin/env python3
"""Check that a precompiled header changes no floating point operation in a source with strict floating point.

Clang can drop the strict mark of a function that comes out of a precompiled header. So this compiles each source that
has both, once with its header and once without, and compares what every function calculates before any optimization. It
builds the headers itself and needs a configured dev build.

Exit status: 0 when every source calculates the same, 1 for a finding or a source that could not be compared.
"""

import argparse
from collections import Counter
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
FUNCTION = re.compile(r'define .*?@("[^"]+"|[\w.$-]+)\(')
STRICT_GROUP = re.compile(r"^attributes (#\d+) = \{.*\bstrictfp\b", re.M)
OPERATION = re.compile(r"  (?:%\S+ = )?(fadd|fsub|fmul|fdiv|frem|fneg|fcmp|fptosi|fptoui|sitofp|uitofp|fptrunc|fpext)\b"
                       r"|@(llvm\.[\w.]+\.(?:v\d+)?f(?:16|32|64|80|128)\b[\w.]*)\(")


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

    def calculations(self, entry):
        command = [compile_arguments(entry, windows=False)[0], *dev_sources.include_guard.own_options(entry),
                   *BEFORE_OPTIMIZATION, str(self.source)]
        result = subprocess.run(command, cwd=self.directory, capture_output=True, text=True)
        if result.returncode != 0:
            raise ValueError(result.stderr)
        return calculations(result.stdout)


def strict_units(build):
    """Every source of the build with strict floating point, whichever folder or target it is in."""
    entries = read_compile_commands((build / "compile_commands.json").read_bytes())
    return [Unit(entry) for entry in entries if Path(entry["file"]).name not in dev_sources.CMAKE_PCH_HEADERS
            and fp_scope.effective_fp_access(entry, False, [])[0]]


def calculations(module):
    """Map each function that calculates to its strict mark and how often it has each operation."""
    strict = set(STRICT_GROUP.findall(module))
    found = {}
    name = None
    for line in module.splitlines():
        if line.startswith("define "):
            name, marked = FUNCTION.match(line)[1].strip('"'), not strict.isdisjoint(re.findall(r"#\d+", line))
        elif line == "}":
            name = None
        elif name and (operation := OPERATION.search(line)):
            found.setdefault(name, (marked, Counter()))[1][operation[1] or operation[2]] += 1
    return found


def build_headers(build, units):
    """Build the headers and every generated file that the sources read."""
    targets = {str(unit.header.relative_to(build)) for unit in units}
    targets |= {f"cmake_object_order_depends_target_{compile_target(unit.entry).removesuffix('.dir')}" for unit in units}
    subprocess.run([ninja_program(build), *sorted(targets)], cwd=build, check=True)


def readable(names):
    demangled = subprocess.run(["c++filt", "-n"], input="\n".join(names), capture_output=True, text=True, check=True)
    return demangled.stdout.splitlines()


def compare(unit):
    """Return how many operations the source has, and a finding for each function that differs."""
    try:
        taken, plain = unit.calculations(unit.entry), unit.calculations(unit.plain)
    except ValueError as error:
        return 0, [{"source": unit.name, "function": "", "problem": "does not compile", "output": str(error)}]
    differing = sorted(name for name in taken.keys() | plain.keys() if taken.get(name) != plain.get(name))
    findings = [{"source": unit.name, "function": function, "problem":
                 "loses its strict mark" if plain.get(name, (False,))[0] and not taken.get(name, (False,))[0] else
                 "calculates something else"} for name, function in zip(differing, readable(differing))]
    return sum(sum(operations.values()) for _, operations in plain.values()), findings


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
    if args.report:
        args.report.write_text(json.dumps(findings, indent=1) + "\n", encoding="utf-8")
    for finding in findings:
        print(f"{finding['source']}: {finding['function']} {finding['problem']}\n{finding.get('output', '')}".rstrip())
    print(f"{len(strict)} compile commands with strict floating point, {len(with_header)} of them with a precompiled header")
    for unit in strict:
        if not unit.used_pch:
            print(f"  without one: {unit.name}")
    print(f"{len(units)} compared, {operations} floating point operations, {len(findings)} findings")
    if not operations:
        print("The compiler's output showed no operation, so nothing was compared", file=sys.stderr)
    return int(bool(findings) or not operations)


if __name__ == "__main__":
    sys.exit(main())
