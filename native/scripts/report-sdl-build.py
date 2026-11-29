#!/usr/bin/env python3
"""List SDL's compiled sources and included vendor files for redistribution review."""

import json
from pathlib import Path
import subprocess
import sys


def main():
    build = Path(sys.argv[1]).resolve()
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

    dependencies = subprocess.check_output(["ninja", "-C", str(build), "-t", "deps"], text=True)
    included = set()
    for line in dependencies.splitlines():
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
