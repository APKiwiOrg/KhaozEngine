#!/usr/bin/env python3
"""Check changed C++ without the dev preset's precompiled headers and write the database clang-tidy reads.

Run it after a dev build. That build compiles C, Objective-C++ and small targets without a precompiled
header, so only units that used one are parsed again. A changed file that neither compiled fails the check.
"""

import argparse
import json
import os
import re
import shlex
import shutil
import subprocess
import sys
import tempfile
from concurrent.futures import ThreadPoolExecutor
from importlib import import_module
from pathlib import Path

from compile_commands import compile_arguments, read_compile_commands
from native_isa import CMAKE_PCH_HEADERS, audit_clang_pch
from ninja_qualification import ninja_program, ninja_tool

include_guard = import_module("check-vendored-includes")

NATIVE = Path(__file__).resolve().parents[1]
DEV_BUILD = NATIVE / "out/build/macos-arm64-dev"
LINT_DATABASE = "lint/compile_commands.json"
SOURCE_SUFFIXES = {".c", ".cpp", ".m", ".mm"}
HEADER_SUFFIXES = {".h", ".hpp"}
FOREIGN_FOLDERS = (":(exclude)cmake", ":(exclude)third_party")
DEPENDENCY_RECORD = re.compile(r"(\S.*): #deps \d+, deps mtime \d+ \((?:VALID|STALE)\)")


def without_pch(entry):
    """Return the entry without CMake's Clang precompiled header options and whether it had any."""
    kept = []
    used_pch = False
    operands = iter(compile_arguments(entry, windows=False))
    for argument in operands:
        if argument == "-Xclang":
            audit_clang_pch(entry, operands)
            used_pch = True
        elif argument != "-Winvalid-pch":
            kept.append(argument)
    plain = {key: value for key, value in entry.items() if key != "command"}
    return {**plain, "arguments": kept}, used_pch


def first_party_units(build):
    entries = read_compile_commands((build / "compile_commands.json").read_bytes())
    for entry, directory, source in include_guard.first_party_entries(entries, build, NATIVE / "third_party"):
        if source.name not in CMAKE_PCH_HEADERS:
            plain, used_pch = without_pch(entry)
            yield plain, directory, source, used_pch


def write_lint_database(build, units):
    sdk = []
    if sys.platform == "darwin":
        # Apple's compiler finds the SDK by itself and LLVM's clang-tidy does not.
        sdk = ["-isysroot", subprocess.check_output(["xcrun", "--show-sdk-path"], text=True).strip()]
    entries = {}
    for entry, _, source, _ in units:
        compiler, *options = entry["arguments"]
        named_sdk = [] if "-isysroot" in options else sdk
        entries.setdefault(source, {**entry, "arguments": [compiler, *named_sdk, *options]})
    database = build / LINT_DATABASE
    database.parent.mkdir(exist_ok=True)
    database.write_text(json.dumps(list(entries.values()), indent=1) + "\n", encoding="utf-8")
    return database, len(entries)


def git(*arguments):
    return subprocess.run(["git", "-C", str(NATIVE), *arguments], check=True, capture_output=True, text=True).stdout


def changed_files(fork):
    names = git("diff", "--name-only", "--diff-filter=d", "--relative", "-z", fork, "--", ".", *FOREIGN_FOLDERS)
    names += git("ls-files", "--others", "--exclude-standard", "-z", "--", ".", *FOREIGN_FOLDERS)
    paths = {NATIVE / name for name in names.split("\0") if name}
    return ({path for path in paths if path.suffix in SOURCE_SUFFIXES},
            {path for path in paths if path.suffix in HEADER_SUFFIXES})


def object_path(entry, directory):
    return (directory / entry["output"]).resolve()


def unfinished_work(build, outputs):
    """Return what CMake or Ninja would still do for the outputs, which is empty after a finished build."""
    manifest = build / "build.ninja"
    query = ninja_tool(build, "query", manifest.name).decode("utf-8").partition("  outputs:")[0]
    inputs = [build / name for name in re.findall(r"^    (?:\|\|? )?(.+)$", query, re.M)]
    configured = manifest.stat().st_mtime
    if changed := [str(path) for path in inputs if path.is_file() and path.stat().st_mtime > configured]:
        return "CMake has to run again after a change to " + ", ".join(changed)
    with tempfile.TemporaryDirectory() as folder:
        # Under its own name the manifest is an output of CMake, and a glob that CMake verifies ends the dry run there.
        shutil.copy(manifest, folder)
        plan = subprocess.run([ninja_program(build), "-n", "-f", f"{folder}/{manifest.name}", *map(str, outputs)],
                              cwd=build, check=True, capture_output=True, text=True).stdout
    return "" if plan.strip().endswith("ninja: no work to do.") else plan


def included_headers(build, headers):
    """Map every recorded object to the given headers it read."""
    names = {header.name for header in headers}
    records = {}
    current = set()
    for line in ninja_tool(build, "deps").decode("utf-8").splitlines():
        if record := DEPENDENCY_RECORD.fullmatch(line):
            current = records.setdefault((build / record[1]).resolve(), set())
        elif line.startswith("    ") and os.path.basename(line) in names:
            path = Path(os.path.normpath(build / line[4:]))
            if path in headers:
                current.add(path)
    return records


def failed_parses(units, jobs):
    """Parse the units and return the sources that failed with what the compiler said."""
    def parse(unit):
        entry, directory, source = unit
        command = [entry["arguments"][0], *include_guard.own_options(entry), "-fsyntax-only", str(source)]
        return subprocess.run(command, cwd=directory, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)

    with ThreadPoolExecutor(max_workers=jobs) as pool:
        results = zip(units, pool.map(parse, units))
        return [(source, result.stdout) for (_, _, source), result in results if result.returncode != 0]


def check_changed(build, units, base, jobs):
    fork = git("merge-base", base, "HEAD").strip()
    sources, headers = changed_files(fork)
    unchecked = sources | headers
    parsed, failed = [], []
    outputs = [object_path(entry, directory).relative_to(build) for entry, directory, _, _ in units]
    if unchecked and (plan := unfinished_work(build, outputs)):
        print(f"{plan}\n{build} is not up to date with the tree. Finish a dev build first", file=sys.stderr)
    elif unchecked:
        records = included_headers(build, headers)
        for entry, directory, source, used_pch in units:
            # An object without a record may have read any header.
            read = records.get(object_path(entry, directory), headers) | ({source} & sources)
            unchecked -= read
            if read and used_pch:
                parsed.append((entry, directory, source))
        failed = failed_parses(parsed, jobs)

    for source, output in failed:
        print(output, file=sys.stderr)
        print(f"FAILED {source.relative_to(NATIVE)}")
    for path in sorted(unchecked):
        print(f"UNCHECKED {path.relative_to(NATIVE)}")
    print(f"{len(sources)} changed sources and {len(headers)} changed headers since {fork[:12]}: parsed {len(parsed)} "
          f"units without a precompiled header, {len(failed)} failed, {len(unchecked)} changed files not checked")
    return not failed and not unchecked


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--build", type=Path, default=DEV_BUILD, help="configured build folder")
    parser.add_argument("--base", default="origin/main", help="compare with the merge base of this ref")
    parser.add_argument("--jobs", type=int, default=8)
    parser.add_argument("--database-only", action="store_true", help=f"only write {LINT_DATABASE} in the build folder")
    args = parser.parse_args()
    try:
        build = args.build.resolve()
        units = list(first_party_units(build))
        database, count = write_lint_database(build, units)
        print(f"{database}: {count} files")
        return 0 if args.database_only or check_changed(build, units, args.base, args.jobs) else 1
    except subprocess.CalledProcessError as error:
        print(f"{shlex.join(map(str, error.cmd))}: {error.stderr or error}", file=sys.stderr)
    except (OSError, KeyError, TypeError, ValueError) as error:
        print(error, file=sys.stderr)
    return 1


if __name__ == "__main__":
    sys.exit(main())
