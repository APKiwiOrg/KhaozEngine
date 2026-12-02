#!/usr/bin/env python3
"""Exercise the vendor-include guard with first-party code in SDL's binary directory."""

import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile


def compile_entry(build, source, includes):
    output = build / "CMakeFiles" / "first_party.dir" / f"{source.name}.o"
    return {
        "directory": str(build),
        "file": str(source),
        "output": str(output),
        "arguments": [os.environ.get("CC", "cc"), *includes, "-o", str(output), "-c", str(source)],
    }


def main():
    native = Path(__file__).resolve().parents[1]
    guard = native / "scripts" / "check-vendored-includes.py"
    vendor_headers = native / "third_party" / "sdl3" / "include"
    with tempfile.TemporaryDirectory() as temporary:
        build = Path(temporary)
        usual = build / "ordinary.c"
        usual.write_text("int ordinary(void) { return 1; }\n")
        candidate = build / "src" / "platform" / "sdl" / "first_party.c"
        candidate.parent.mkdir(parents=True)
        candidate.write_text("#include <SDL3/SDL_assert.h>\nint candidate(void) { return 1; }\n")
        commands = build / "compile_commands.json"
        baseline = compile_entry(build, usual, [])
        for include_option, result in (("-isystem", 0), ("-I", 1)):
            commands.write_text(json.dumps([baseline, compile_entry(build, candidate, [include_option, str(vendor_headers)])]))
            check = subprocess.run([sys.executable, str(guard), "-p", str(build)])
            if check.returncode != result:
                raise SystemExit(f"First-party SDL include with {include_option}: expected {result}, got {check.returncode}")


if __name__ == "__main__":
    main()
