#!/usr/bin/env python3
"""Run the script tests of Product CI, or only those that name a file this branch changed."""

import argparse
from collections import deque
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass
import os
from pathlib import Path
import re
import shlex
import subprocess
import tempfile
import time


TESTS = "scripts/tests"
MANIFEST = f"{TESTS}/tooling-tests.txt"
RUN_ELSEWHERE = {
    "desktop-feed.test.py": "pack-local-feed.test.sh",
    "gpu-shard-build.test.sh": "gpu-test-shards.test.sh",
    "metal-suite-evidence.test.py": "gpu-test-shards.test.sh",
    "native-renderer-leg.test.py": "gpu-test-shards.test.sh",
    "vulkan-suite-evidence.test.py": "gpu-test-shards.test.sh and Vulkan headless qualification",
    "check-water-kernel-trx.test.py": "Linux x64 water",
    "regenerate-water-prism-census.test.py": "Linux x64 water",
    "water-prism-census-build.test.py": "Linux x64 water",
    "package-retention.test.py": "Legacy CI convention checks",
    "packed-gpu-golden-provenance.test.py": "Windows packed Vulkan goldens",
    "packed-gpu-showcase-provenance.test.py": "Windows packed showcase",
    "packed-gpu-win32.test.ps1": "Packed GPU cell on Windows",
    "windows-vulkan-drivers.test.ps1": "Cross-platform GPU on Windows",
    "vulkan-suite-census.test.sh": "On demand with prebuilt Release render and catalog test assemblies",
}
INTERPRETERS = {"sh": ".sh", "python3": ".py", "pwsh": ".ps1"}
ASSIGNMENT = re.compile(r"([A-Za-z_][A-Za-z_0-9]*)=(.*)")
WORD = re.compile(r"[\w.-]+")


@dataclass(frozen=True)
class Test:
    path: str
    command: list[str]
    environment: dict[str, str]
    alone: bool


def parse_test(line):
    command = shlex.split(line, comments=True)
    environment = {}
    while command and (assignment := ASSIGNMENT.fullmatch(command[0])):
        key, value = assignment.groups()
        environment[key] = value
        command.pop(0)
    if not command or command[0] not in INTERPRETERS:
        raise ValueError("expected a sh, python3 or pwsh command")
    interpreter = command[0]
    script_at = 1
    if interpreter == "python3" and command[1:2] == ["-B"]:
        script_at = 2
    if interpreter == "pwsh":
        if command[1:3] != ["-NoProfile", "-File"]:
            raise ValueError("expected pwsh -NoProfile -File")
        script_at = 3
    path = next(iter(command[script_at:script_at + 1]), "")
    extension = re.escape(INTERPRETERS[interpreter])
    if not re.fullmatch(rf"{TESTS}/[\w.-]+\.test{extension}", path, re.ASCII):
        raise ValueError("expected a test file in scripts/tests for the chosen interpreter")
    return Test(path, command, environment, line.endswith(" # serial"))


def load_tests(root):
    tests = {}
    for number, line in enumerate((root / MANIFEST).read_text(encoding="utf-8").splitlines(), 1):
        line = line.strip()
        if not line or line.startswith("#"):
            continue
        try:
            test = parse_test(line)
            file = root / test.path
            if not file.is_file() or not file.resolve().is_relative_to(root):
                raise ValueError(f"missing test file: {test.path}")
            if test.path in tests:
                raise ValueError(f"duplicate test: {test.path}")
        except ValueError as error:
            raise ValueError(f"{MANIFEST}:{number}: {error}") from error
        tests[test.path] = test
    if not tests:
        raise ValueError(f"{MANIFEST} is empty")
    unlisted = sorted(path.name for path in (root / TESTS).glob("*.test.*")
                      if path.name not in RUN_ELSEWHERE and f"{TESTS}/{path.name}" not in tests)
    if unlisted:
        raise ValueError(f"{MANIFEST} is missing tests: {', '.join(unlisted)}")
    return list(tests.values())


def git_paths(root, *args):
    result = subprocess.run(["git", *args, "-z"], cwd=root, capture_output=True)
    if result.returncode:
        raise ValueError(os.fsdecode(result.stderr).strip() or f"git {args[0]} failed")
    return {os.fsdecode(name) for name in result.stdout.split(b"\0") if name}


def changed_files(root, base):
    return (git_paths(root, "diff", "--name-only", "--no-renames", "--merge-base", base)
            | git_paths(root, "ls-files", "--others", "--exclude-standard"))


def words_of(root, tests):
    """The words of each test, with those of the helpers beside it that it names."""
    words = {path.name: set(WORD.findall(path.read_text(encoding="utf-8", errors="replace")))
             for path in (root / TESTS).iterdir() if path.is_file() and path.name != Path(MANIFEST).name}
    helpers = {name: {name, name.removesuffix(".py")} for name in words if ".test." not in name}
    for test in tests:
        seen, pending = set(), [Path(test.path).name]
        while pending:
            seen.add(name := pending.pop())
            pending += [helper for helper, names in helpers.items() if helper not in seen and names & words[name]]
        yield test, seen.union(*(words[name] for name in seen))


def select(root, tests, base):
    """The tests that name a changed file, and the changed files that no test names."""
    names = {}
    for path in changed_files(root, base):
        file = Path(path)
        names[path] = {file.name, file.name.removesuffix(".py")}
        # A test takes in a package below scripts/ by the name of its folder.
        if file.parts[0] == "scripts" and file.parts[1] != "tests":
            names[path].update(file.parts[1:-1])
    selected, named = set(), set()
    for test, words in words_of(root, tests):
        hits = {path for path, own in names.items() if own & words}
        named |= hits
        if hits:
            selected.add(test.path)
    return selected, sorted(names.keys() - named)


def run_test(root, test):
    started = time.monotonic()
    with tempfile.TemporaryFile(mode="w+t", encoding="utf-8", errors="replace") as output:
        try:
            process = subprocess.run(test.command, cwd=root, stdin=subprocess.DEVNULL,
                                     stdout=output, stderr=subprocess.STDOUT,
                                     env={**os.environ, "PYTHONDONTWRITEBYTECODE": "1", **test.environment})
        except OSError as error:
            return test.path, None, time.monotonic() - started, [str(error)]
        tail = []
        if process.returncode:
            output.seek(0)
            tail = deque(output, maxlen=40)
        return test.path, process.returncode, time.monotonic() - started, tail


def batches(tests):
    parallel = []
    for test in tests:
        if test.alone:
            if parallel:
                yield parallel
                parallel = []
            yield [test]
        else:
            parallel.append(test)
    if parallel:
        yield parallel


def run_tests(root, tests, jobs):
    with ThreadPoolExecutor(max_workers=jobs) as pool:
        for batch in batches(tests):
            yield from pool.map(lambda test: run_test(root, test), batch)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--all", action="store_true", help="run every test, as Product CI does")
    parser.add_argument("--base", default="origin/main", help="the branch this one left, default origin/main")
    parser.add_argument("--jobs", type=int, default=4, help="maximum simultaneous tests (default: 4)")
    args = parser.parse_args()
    if args.jobs < 1:
        parser.error("--jobs must be positive")
    root = Path(__file__).resolve().parents[1]
    started = time.monotonic()
    try:
        tests = load_tests(root)
        selected, unnamed = ({test.path for test in tests}, []) if args.all else select(root, tests, args.base)
        if unnamed:
            print("No script test names: " + ", ".join(unnamed), flush=True)
        for test in tests:
            missing = [] if args.all else [word for word in test.command if word.startswith("obj/") and not (root / word).exists()]
            if missing and test.path in selected:
                print(f"{test.path} needs {', '.join(missing)}, which Product CI checks out", flush=True)
                selected.remove(test.path)
        if omitted := [test.path for test in tests if test.path not in selected]:
            print("Left to Product CI: " + ", ".join(omitted), flush=True)
        failed = unable = 0
        for name, code, seconds, tail in run_tests(root, (test for test in tests if test.path in selected), args.jobs):
            status = "could not run" if code is None else f"exit {code}"
            print(f"{name}: {status}, {seconds:.2f}s", flush=True)
            if tail:
                print("".join(tail).rstrip(), flush=True)
            failed += code not in (0, None)
            unable += code is None
    except (OSError, ValueError) as error:
        parser.exit(2, f"Cannot run script tests: {error}\n")
    print(f"Total: {len(selected)} selected, {failed} failed, {unable} unable to run, "
          f"{len(omitted)} omitted, {time.monotonic() - started:.2f}s", flush=True)
    return 2 if unable else int(bool(failed))


if __name__ == "__main__":
    raise SystemExit(main())
