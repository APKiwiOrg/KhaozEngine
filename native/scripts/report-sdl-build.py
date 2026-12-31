#!/usr/bin/env python3
"""Audit SDL compile flags and list vendor inputs for redistribution review."""

import argparse
import json
from pathlib import Path

from compile_commands import read_compile_commands
from native_compile_sources import is_sdl_target_output
from native_isa import ISA, audit_target_flags
from ninja_qualification import COMPILE_RULE, ninja_tool


def audit_sdl(build, rid):
    rules = [rule for rule in ninja_tool(build, "rules").decode("utf-8").splitlines() if COMPILE_RULE.match(rule)]
    if not rules:
        raise ValueError("Expected Ninja compiler rules")
    entries = read_compile_commands(ninja_tool(build, "compdb", "-x", *rules).decode("utf-8"))
    sdl_commands = [entry for entry in entries if is_sdl_target_output(build, Path(entry["directory"]), entry)]
    flags = audit_target_flags(rid, sdl_commands)
    print(f"Audited {len(sdl_commands)} SDL compile commands at the {ISA[rid]} floor: {' '.join(flags)}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("build", type=Path)
    parser.add_argument("--rid", choices=ISA)
    args = parser.parse_args()
    build = args.build.resolve()
    if args.rid:
        audit_sdl(build, args.rid)
    vendor = Path(__file__).resolve().parents[1] / "third_party" / "sdl3"
    generated = build / "src" / "platform" / "sdl"
    entries = json.loads((build / "compile_commands.json").read_text(encoding="utf-8"))
    sources = {(Path(entry["directory"]) / entry["file"]).resolve() for entry in entries}
    if any(path.name == "SDL_evdev_kbd.c" for path in sources):
        raise SystemExit("SDL's console keyboard implementation must not compile")
    vendor_sources = {path.relative_to(vendor).as_posix() for path in sources if path.is_relative_to(vendor)}
    if not vendor_sources:
        raise SystemExit("The compile database contains no SDL sources")
    generated_sources = {path.relative_to(generated).as_posix() for path in sources if path.is_relative_to(generated)}
    print("SDL compiled sources")
    for path in sorted(vendor_sources):
        print(path)
    for path in sorted(generated_sources):
        print(f"generated/{path}")

    # The log names the same few thousand files once per object, about a million lines in a full build.
    dependencies = set(ninja_tool(build, "deps").decode("utf-8").splitlines())
    included = set()
    for line in dependencies:
        if not line.startswith("    "):
            continue
        path = (build / line.strip()).resolve()
        if path.is_relative_to(vendor) and path not in sources:
            included.add(path.relative_to(vendor).as_posix())
    print("SDL included vendor files")
    for path in sorted(included):
        print(path)


if __name__ == "__main__":
    main()
