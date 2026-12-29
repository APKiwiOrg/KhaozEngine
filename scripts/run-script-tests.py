#!/usr/bin/env python3
"""Run the Product CI tooling fixtures or those reached by a worktree change."""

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

from script_test_reach import MANIFEST, select


TESTS = "scripts/tests"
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
    parser.add_argument("--all", action="store_true", help="run the whole manifest")
    parser.add_argument("--base", default="origin/main", help="base ref for change selection")
    parser.add_argument("--jobs", type=int, default=4, help="maximum simultaneous tests (default: 4)")
    args = parser.parse_args()
    if args.jobs < 1:
        parser.error("--jobs must be positive")
    root = Path(__file__).resolve().parents[1]
    started = time.monotonic()
    try:
        tests = load_tests(root)
        names = [test.path for test in tests]
        selected = set(names) if args.all else select(root, names, args.base)
        omitted = [name for name in names if name not in selected]
        if omitted:
            print("Omitted: " + ", ".join(omitted), flush=True)
        if not selected:
            print("No script tests reached.")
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
