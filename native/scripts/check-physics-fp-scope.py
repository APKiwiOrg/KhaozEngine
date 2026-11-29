#!/usr/bin/env python3
"""Audit the FP environment options in the native CMake compilation database."""

import argparse
import json
import re
from pathlib import Path


NATIVE = Path(__file__).resolve().parent.parent
BOUNDARIES = {
    NATIVE / "src/physics/world/ordered_batch.cpp",
    NATIVE / "src/physics/world/tick_publication.cpp",
    NATIVE / "src/physics/world/worker_pool.cpp",
    NATIVE / "src/physics/world/world.cpp",
    NATIVE / "tests/test_physics_world.cpp",
}
ENVIRONMENT_FLAGS = re.compile(
    r"(?:^|\s)(-frounding-math|-ffp-model=strict|[/-]fp:strict|"
    r"-ffp-exception-behavior=strict)(?=\s|$)",
    re.IGNORECASE,
)
PRECISE_MSVC = re.compile(r"(?:^|\s)[/-]fp:precise(?=\s|$)", re.IGNORECASE)
ENVIRONMENT_HEADER = "fp_environment.hpp"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("compile_commands", type=Path)
    args = parser.parse_args()
    entries = json.loads(args.compile_commands.read_text(encoding="utf-8"))
    seen = set()
    problems = []
    for entry in entries:
        source = (Path(entry["directory"]) / entry["file"]).resolve()
        command = " ".join(entry["arguments"]) if "arguments" in entry else entry["command"]
        flags = {flag.lower() for flag in ENVIRONMENT_FLAGS.findall(command)}
        if ENVIRONMENT_HEADER in command:
            flags.add(ENVIRONMENT_HEADER)

        if source in BOUNDARIES:
            seen.add(source)
            expected = ENVIRONMENT_HEADER if PRECISE_MSVC.search(command) else "-frounding-math"
            if flags != {expected}:
                problems.append(f"{source}: expected only {expected}, found {', '.join(sorted(flags)) or 'none'}")
        elif flags:
            problems.append(f"{source}: unexpected FP environment access via {', '.join(sorted(flags))}")

    problems.extend(f"{source}: missing FP boundary from compilation database" for source in sorted(BOUNDARIES - seen))
    if problems:
        parser.exit(1, "\n".join(problems) + "\n")
    print(f"Verified FP environment scope for {len(seen)} boundary files.")


if __name__ == "__main__":
    main()
