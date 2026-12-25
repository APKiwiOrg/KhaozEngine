#!/usr/bin/env python3
"""Check changed C++ without the dev preset's precompiled headers and write the database clang-tidy reads.

Run it after a dev build. That build compiles C, Objective-C++ and small targets without a precompiled
header, so only units that used one are parsed again.
"""

import argparse
import json
import os
import re
import shlex
import subprocess
import sys
from concurrent.futures import ThreadPoolExecutor
from importlib import import_module
from pathlib import Path

from compile_commands import compile_arguments, read_compile_commands
from native_isa import CMAKE_PCH_HEADERS, audit_clang_pch
from ninja_qualification import ninja_tool

include_guard = import_module("check-vendored-includes")

NATIVE = Path(__file__).resolve().parents[1]
DEV_BUILD = NATIVE / "out/build/macos-arm64-dev"
LINT_DATABASE = "lint/compile_commands.json"
HEADER_SUFFIXES = {".h", ".hpp"}
COMPILED_FOLDERS = ("include", "src", "tests")
INCLUDE_LINE = re.compile(r"^[ \t]*#[ \t]*include\b.*$", re.M)
CONDITION_LINE = re.compile(r"^[ \t]*#[ \t]*(?:if|ifdef|ifndef|elif|else|endif)\b.*$", re.M)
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


def git(*arguments, check=True):
    return subprocess.run(["git", "-C", str(NATIVE), *arguments], check=check, capture_output=True, text=True)


def changed_sources(fork):
    names = git("diff", "--name-only", "--diff-filter=d", "--relative", "-z", fork, "--", *COMPILED_FOLDERS).stdout
    names += git("ls-files", "--others", "--exclude-standard", "-z", "--", *COMPILED_FOLDERS).stdout
    paths = {NATIVE / name for name in names.split("\0") if name}
    return {path for path in paths if path.suffix == ".cpp"}, {path for path in paths if path.suffix in HEADER_SUFFIXES}


def lost_an_include(header, fork):
    """Tell whether the header may hand its includers fewer headers than it did at the fork."""
    committed = git("show", f"{fork}:./{header.relative_to(NATIVE).as_posix()}", check=False)
    if committed.returncode != 0:
        return False
    before, after = committed.stdout, header.read_text(encoding="utf-8")
    return (not set(INCLUDE_LINE.findall(before)) <= set(INCLUDE_LINE.findall(after))
            or CONDITION_LINE.findall(before) != CONDITION_LINE.findall(after))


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


def syntax_command(entry, source, *options):
    return [entry["arguments"][0], *include_guard.own_options(entry), *options, "-fsyntax-only", str(source)]


def run_checks(commands, jobs):
    """Run the commands and return the output of each one that failed."""
    def run(command):
        return subprocess.run(command[1], cwd=command[0], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)

    with ThreadPoolExecutor(max_workers=jobs) as pool:
        results = list(pool.map(run, commands))
    return {index: result.stdout for index, result in enumerate(results) if result.returncode != 0}


def check_changed(build, units, base, jobs):
    fork = git("merge-base", base, "HEAD").stdout.strip()
    sources, headers = changed_sources(fork)
    for source in sorted(sources - {source for _, _, source, _ in units}):
        print(f"{source.relative_to(NATIVE)}: not compiled by {build.name}, check it on a host that does")

    precompiled = [(entry, directory, source) for entry, directory, source, used_pch in units if used_pch]
    selected = {index for index, (_, _, source) in enumerate(precompiled) if source in sources}
    if headers and precompiled:
        records = included_headers(build, headers)
        outputs = [(directory / entry["output"]).resolve() for entry, directory, _ in precompiled]
        if missing := [output for output in outputs if output not in records]:
            raise ValueError(f"{len(missing)} objects have no dependency record in {build}. Finish a dev build first")

        alone = []
        for header in sorted(headers):
            includers = [index for index, output in enumerate(outputs) if header in records[output]]
            if lost_an_include(header, fork):
                selected.update(includers)
            elif includers:
                alone.append((header, includers))
        failed = run_checks([
            (precompiled[includers[0]][1],
             syntax_command(precompiled[includers[0]][0], header, "-w", "-x", "c++-header"))
            for header, includers in alone], jobs)
        # A header may rely on what its includers read first, so only they can settle a failure.
        for index in failed:
            selected.update(alone[index][1])

    chosen = [precompiled[index] for index in sorted(selected)]
    failed = run_checks([(directory, syntax_command(entry, source)) for entry, directory, source in chosen], jobs)
    for index, output in failed.items():
        print(output, file=sys.stderr)
        print(f"FAILED {chosen[index][2].relative_to(NATIVE)}")
    print(f"{len(sources)} changed C++ files and {len(headers)} changed headers since {fork[:12]}: parsed "
          f"{len(chosen)} units without a precompiled header, {len(failed)} failed")
    return not failed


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
