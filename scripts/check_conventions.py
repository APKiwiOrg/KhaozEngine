#!/usr/bin/env python3
"""Run every convention check of the repository side by side, and show each red one with its output."""

from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import subprocess
import sys
import time

ROOT = Path(__file__).resolve().parents[1]
PYTHON = (sys.executable, "-B")
# The one list of these checks. Product CI runs this file, and the native gate makes a step of each entry.
CHECKS = {
    # Both ratchets pass without their baseline, so a lost file would disarm them without notice.
    "prose baseline": ("test", "-f", ".prose-baseline"),
    "file size baseline": ("test", "-f", ".filesize-baseline"),
    **{name: ("sh", f"scripts/check-{name}.sh", "--tree") for name in (
        "dashes", "prose", "home-paths", "file-size", "agent-instructions", "scratch", "fp-control-tests")},
    "managed renderer tests": (*PYTHON, "scripts/check-managed-renderer-tests.py"),
    "vulkan skips": (*PYTHON, "scripts/check-vulkan-skips.py"),
    "required test names": (*PYTHON, "scripts/check-required-test-names.py"),
    "mac tests of a landing": (*PYTHON, "scripts/check-mac-tests.py"),
    "Windows test inventory": (*PYTHON, "scripts/ci-product-build.py", "false", "[]", "--audit-inventory"),
    "doc versions": ("bash", "scripts/check-doc-versions.sh"),
}


def run(name):
    started = time.monotonic()
    result = subprocess.run(CHECKS[name], cwd=ROOT, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    return result.returncode, result.stdout.decode("utf-8", "replace").strip(), time.monotonic() - started


def main():
    with ThreadPoolExecutor(len(CHECKS)) as pool:
        results = dict(zip(CHECKS, pool.map(run, CHECKS)))
    red = [name for name, (code, _, _) in results.items() if code != 0]
    for name, (_, _, seconds) in results.items():
        if name not in red:
            print(f"ok   {name} ({seconds:.1f}s)")
    for name in red:
        code, output, seconds = results[name]
        print(f"\nRED  {name} ({seconds:.1f}s): {' '.join(CHECKS[name])} exited with {code}\n{output}")
    print(f"\n{len(red)} of {len(CHECKS)} convention checks are red{': ' + ', '.join(red) if red else ''}")
    return 1 if red else 0


if __name__ == "__main__":
    sys.exit(main())
