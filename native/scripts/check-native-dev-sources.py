#!/usr/bin/env python3
"""Check changed files without the dev preset's precompiled headers and write the database clang-tidy reads.

Run it after a dev build. That build compiles C, Objective-C++ and small targets without a precompiled
header, so only units that used one are parsed again. A changed path passes when everything that reads it was
parsed or compiled that way. Every other one is named, and the ordinary build decides about it.

Exit status: 0 for no finding, 1 for a unit that failed or a path that was not checked, 3 when the only paths
left are read by too many units to parse here.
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
from native_file_readers import FileReaders
from ninja_qualification import checkpoint_hashes, ninja_program, ninja_tool

include_guard = import_module("check-vendored-includes")

NATIVE = Path(__file__).resolve().parents[1]
DEV_BUILD = NATIVE / "out/build/macos-arm64-dev"
LINT_DATABASE = "lint/compile_commands.json"
# No native build reads these. test_native_dev_sources.py looks for them in the build files.
NEVER_READ = ("*.md", "*.cs", "*.csproj", "scripts/test_*.py")
# When one of these is gone and no file names it any longer, nothing can read it.
READ_BY_NAME = {".c", ".cpp", ".m", ".mm", ".h", ".hpp", ".inc", ".inl"}
# At load 70 a run took 127 s with 51 units and 156 s with 92, so this many stay within two minutes there.
MOST_UNITS = 40
TOO_MANY = 3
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
            plain, _ = without_pch(entry)
            yield plain, directory, source


def write_lint_database(build, units):
    sdk = []
    if sys.platform == "darwin":
        # Apple's compiler finds the SDK by itself and LLVM's clang-tidy does not.
        sdk = ["-isysroot", subprocess.check_output(["xcrun", "--show-sdk-path"], text=True).strip()]
    entries = {}
    for entry, _, source in units:
        compiler, *options = entry["arguments"]
        named_sdk = [] if "-isysroot" in options else sdk
        entries.setdefault(source, {**entry, "arguments": [compiler, *named_sdk, *options]})
    database = build / LINT_DATABASE
    database.parent.mkdir(exist_ok=True)
    database.write_text(json.dumps(list(entries.values()), indent=1) + "\n", encoding="utf-8")
    return database, len(entries)


def git(*arguments):
    return subprocess.run(["git", "-C", str(NATIVE), *arguments], check=True, capture_output=True, text=True).stdout


def changed_paths(root, fork, places):
    """Return every path in these places that differs from the fork, deleted and untracked ones too."""
    names = git("diff", "--name-only", "--no-renames", "-z", fork, "--", *places)
    names += git("ls-files", "--others", "--exclude-standard", "--full-name", "-z", "--", *places)
    return {root / name for name in names.split("\0") if name}


def never_read(path):
    return any(path.match(str(NATIVE / pattern) if "/" in pattern else pattern) for pattern in NEVER_READ)


def object_path(entry, directory):
    return (directory / entry["output"]).resolve()


def manifest_inputs(build):
    """Return the files that decided what CMake wrote."""
    query = ninja_tool(build, "query", "build.ninja").decode("utf-8").partition("  outputs:")[0]
    return [build / name for name in re.findall(r"^    (?:\|\|? )?(.+)$", query, re.M)]


def unfinished_work(build, outputs):
    """Return what CMake or Ninja would still do for the outputs, which is empty after a finished build."""
    manifest = build / "build.ninja"
    configured = manifest.stat().st_mtime
    if changed := [str(path) for path in manifest_inputs(build)
                   if path.is_file() and path.stat().st_mtime > configured]:
        return "CMake has to run again after a change to " + ", ".join(changed)
    with tempfile.TemporaryDirectory() as folder:
        # Under its own name the manifest is an output of CMake, and a glob that CMake verifies ends the dry run there.
        shutil.copy(manifest, folder)
        plan = subprocess.run([ninja_program(build), "-n", "-f", f"{folder}/{manifest.name}", *map(str, outputs)],
                              cwd=build, check=True, capture_output=True, text=True).stdout
    return "" if plan.strip().endswith("ninja: no work to do.") else plan


def files_read(build, wanted):
    """Map every recorded object to the files it read that are wanted."""
    known = {}
    records = {}
    current = set()
    for line in ninja_tool(build, "deps").decode("utf-8").splitlines():
        if record := DEPENDENCY_RECORD.fullmatch(line):
            current = records.setdefault((build / record[1]).resolve(), set())
        elif line.startswith("    "):
            if line not in known:
                path = Path(os.path.normpath(build / line[4:]))
                known[line] = path if wanted(path) else None
            if known[line]:
                current.add(known[line])
    return records


def included_headers(build, headers):
    """Map every recorded object to the given headers it read."""
    return files_read(build, headers.__contains__)


class Unit:
    """One compile command, whether it used a precompiled header, and the files of the repository that it read."""

    def __init__(self, entry, records):
        self.entry, self.used_pch = without_pch(entry)
        self.directory = Path(entry["directory"])
        self.source = Path(os.path.normpath(self.directory / entry["file"]))
        self.object = object_path(entry, self.directory)
        # An object without a record may have read anything.
        self.files = records.get(self.object)

    def reads(self, path):
        return path == self.source or self.files is None or path in self.files


def failed_parses(units, jobs):
    """Parse the units and return the sources that failed with what the compiler said."""
    def parse(unit):
        command = [unit.entry["arguments"][0], *include_guard.own_options(unit.entry), "-fsyntax-only",
                   str(unit.source)]
        return subprocess.run(command, cwd=unit.directory, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)

    with ThreadPoolExecutor(max_workers=jobs) as pool:
        results = zip(units, pool.map(parse, units))
        return [(unit.source, result.stdout) for unit, result in results if result.returncode != 0]


class Changes:
    """The changed paths that a native build can read, and what a build has shown about each."""

    def __init__(self, build, base):
        self.build = build
        self.root = Path(git("rev-parse", "--show-toplevel").strip()).resolve()
        self.fork = git("merge-base", base, "HEAD").strip()
        records = files_read(build, lambda path: path.is_relative_to(self.root))
        entries = read_compile_commands((build / "compile_commands.json").read_bytes())
        self.units = [Unit(entry, records) for entry in entries
                      if Path(entry["file"]).name not in CMAKE_PCH_HEADERS]
        self.objects = {unit.object for unit in self.units}
        # A hash of a whole file includes nothing.
        self.hashes = {path.resolve() for path in checkpoint_hashes(build)}
        self.manifest = set(manifest_inputs(build))
        self.commands = (build / "build.ninja").read_text(encoding="utf-8")
        read = self.inputs()
        elsewhere = [str(path) for path in read if not path.is_relative_to(NATIVE)]
        changed = changed_paths(self.root, self.fork, [str(NATIVE), *elsewhere])
        names = "".join(f"{path.relative_to(self.root)}\0" for path in read)
        ignored = subprocess.run(["git", "-C", self.root, "check-ignore", "--stdin", "-z"], input=names,
                                 capture_output=True, text=True)
        if ignored.returncode not in (0, 1):
            raise ValueError(ignored.stderr)
        self.ignored = {self.root / name for name in ignored.stdout.split("\0") if name}
        self.paths = sorted(self.ignored | {path for path in changed if not never_read(path)})
        vendored = NATIVE / "third_party"
        places = [str(NATIVE.relative_to(self.root)) or "."]
        if not any(path.is_relative_to(vendored) for path in self.paths):
            places.append(f":(exclude){vendored.relative_to(self.root)}")
        self.readers = FileReaders(self.root, places, set(self.paths), self.manifest) if self.paths else None

    def inputs(self):
        """Return the repository inputs, excluding generated files in this build."""
        named = re.findall(re.escape(f"{self.root}/") + r"[^\s:|$\"']+", self.commands)
        read = self.manifest.union(map(Path, named), *(unit.files or () for unit in self.units))
        return {path for path in read if path.is_relative_to(self.root) and not path.is_relative_to(self.build)
                and path.is_file()}

    def shorter(self, paths, most=8):
        names = sorted(str(path.relative_to(self.root)) for path in paths)
        return ", ".join(names[:most]) + (f" and {len(names) - most} more" if len(names) > most else "")

    def outputs(self, path):
        """Return what Ninja makes from the path itself, beside the objects of the units."""
        if str(path) not in self.commands:
            return set()
        made = ninja_tool(self.build, "query", str(path)).decode("utf-8").partition("  outputs:\n")[2].split()
        return {name for name in made if (self.build / name).resolve() not in self.objects | self.hashes}

    def judge(self, path):
        """Return the units that have to parse for this path, and why that does not show enough."""
        if path in self.ignored:
            return [], "the build reads an ignored file missing from a clean checkout"
        if path in self.manifest:
            return self.units, ""
        named_by = self.readers.all_of(path)
        if path.exists():
            units = [unit for unit in self.units if unit.reads(path)]
            covered = set().union(*(unit.files or () for unit in units), (unit.source for unit in units))
        else:
            units = [unit for unit in self.units if any(map(unit.reads, named_by))]
            covered = set().union(*(unit.files or () for unit in self.units), (unit.source for unit in self.units))
            if not named_by and path.suffix in READ_BY_NAME:
                return [], ""
        if outside := {reader for reader in named_by - covered if not never_read(reader)}:
            return units, f"also read by {self.shorter(outside)}, which this build does not compile with it"
        if outputs := self.outputs(path):
            return units, f"also goes into {', '.join(sorted(outputs))}"
        return units, "" if units else "nothing that this build compiles reads it"


def check_changed(build, base, most_units, jobs):
    changes = Changes(build, base)
    if not changes.paths:
        print(f"no changed path since {changes.fork[:12]} that a native build reads")
        return 0
    if plan := unfinished_work(build, [unit.object.relative_to(build) for unit in changes.units]):
        print(f"{plan}\n{build} is not up to date with the tree. Finish a dev build first", file=sys.stderr)
    judged = {path: ([], "the dev build is not finished") if plan else changes.judge(path) for path in changes.paths}
    unchecked = {path: reason for path, (_, reason) in judged.items() if reason}
    parsed, too_many = set(), {}
    needed = {path: {unit for unit in units if unit.used_pch} for path, (units, _) in judged.items()}
    for path, units in sorted(needed.items(), key=lambda need: len(need[1])):
        if len(parsed | units) > most_units:
            too_many[path] = len(units)
        else:
            parsed |= units
    failed = failed_parses(sorted(parsed, key=lambda unit: str(unit.object)), jobs)

    for source, output in failed:
        print(output, file=sys.stderr)
        print(f"FAILED {source.relative_to(changes.root)}")
    for path, reason in unchecked.items():
        print(f"UNCHECKED {path.relative_to(changes.root)}: {reason}")
    for path, count in too_many.items():
        print(f"TOO MANY {path.relative_to(changes.root)}: {count} units read it")
    print(f"{len(changes.paths)} changed paths since {changes.fork[:12]}: parsed {len(parsed)} units without a "
          f"precompiled header, {len(failed)} failed, {len(unchecked)} paths not checked and {len(too_many)} read by "
          f"too many units, with at most {most_units} parsed in all")
    if too_many or unchecked:
        print("The ordinary build decides about these paths")
    return 1 if failed or unchecked else TOO_MANY if too_many else 0


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--build", type=Path, default=DEV_BUILD, help="configured build folder")
    parser.add_argument("--base", default="origin/main", help="compare with the merge base of this ref")
    parser.add_argument("--jobs", type=int, default=8)
    parser.add_argument("--most-units", type=int, default=MOST_UNITS, help="leave out the paths that need more")
    parser.add_argument("--database-only", action="store_true", help=f"only write {LINT_DATABASE} in the build folder")
    args = parser.parse_args()
    try:
        build = args.build.resolve()
        units = list(first_party_units(build))
        database, count = write_lint_database(build, units)
        print(f"{database}: {count} files")
        return 0 if args.database_only else check_changed(build, args.base, args.most_units, args.jobs)
    except subprocess.CalledProcessError as error:
        print(f"{shlex.join(map(str, error.cmd))}: {error.stderr or error}", file=sys.stderr)
    except (OSError, KeyError, TypeError, ValueError) as error:
        print(error, file=sys.stderr)
    return 1


if __name__ == "__main__":
    sys.exit(main())
