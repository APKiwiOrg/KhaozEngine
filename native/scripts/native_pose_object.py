#!/usr/bin/env python3
"""Check what the Windows object of pose_passes_fma.cpp, which is built for AVX2, shows the linker."""

import argparse
import re
import subprocess
from pathlib import Path

ENTRY_POINTS = ("sample_fast", "composite_fast", "blend_fast", "compose_fast")
# Constants whose name is their value, so every copy the linker could keep holds the same bytes.
CONSTANTS = ("__real@", "__xmm@", "__ymm@")
# What the object may take from elsewhere. Code from elsewhere is built for the SSE2 floor.
UNDEFINED = {
    "cr_sinf": "the slow path of a sine, CORE-MATH",
    "cr_acosf": "the slow path of an arc cosine, CORE-MATH",
    "?to_matrix_by_products@animation@render@khaoz@@": "the matrix of a nonfinite pose, from pose_math.cpp",
    "memcpy": "copies of poses, the C runtime",
    "memmove": "copies of poses, the C runtime",
    "_fltused": "marks an object that uses floating point, the C runtime",
    "__security_cookie": "stack protection of the slow sine's arrays",
    "__security_check_cookie": "stack protection of the slow sine's arrays",
}
SYMBOL = re.compile(r"^\[\s*\d+\]\(sec\s+(-?\d+)\)\(fl 0x[0-9a-fA-F]+\)\(ty\s+[0-9a-fA-F]+\)"
                    r"\(scl\s+(\d+)\)\s+\(nx \d+\)\s+0x([0-9a-fA-F]+)\s+(\S+)")
EXTERNAL, WEAK_EXTERNAL = 2, 105


def entry_point(name):
    return next((point for point in ENTRY_POINTS if name.startswith(f"?{point}@passes@animation@render@khaoz@@")), None)


def allowed_undefined(name):
    return name in UNDEFINED or any(key.startswith("?") and name.startswith(key) for key in UNDEFINED)


def symbol_violations(listing):
    """Read an llvm-objdump --syms listing of the object. Static symbols stay inside it and are not checked."""
    found = dict.fromkeys(ENTRY_POINTS, 0)
    violations = []
    symbols = 0
    for line in listing.splitlines():
        match = SYMBOL.match(line)
        if not match:
            continue
        symbols += 1
        section, storage, value, name = int(match[1]), int(match[2]), int(match[3], 16), match[4]
        if name.startswith(".CRT$"):
            violations.append(f"{name}: code that runs when the library loads, before the processor was asked")
        if storage == WEAK_EXTERNAL:
            violations.append(f"{name}: a weak external symbol")
        if storage != EXTERNAL:
            continue
        if section == 0 and value == 0:
            if not allowed_undefined(name):
                violations.append(f"{name}: an undefined symbol outside the allowed list")
        elif point := entry_point(name):
            found[point] += 1
        elif not name.startswith(CONSTANTS):
            violations.append(f"{name}: a public definition beside the entry points")
    if not symbols:
        violations.append("the listing holds no symbol")
    violations.extend(f"{point}: defined {count} times, expected once" for point, count in found.items() if count != 1)
    return violations


def check_pose_object(object_path, objdump):
    listing = subprocess.check_output([str(objdump), "--syms", str(object_path)], text=True)
    if violations := symbol_violations(listing):
        raise ValueError(f"{Path(object_path).name} is not safe to build for AVX2:\n  " + "\n  ".join(violations))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("object", type=Path)
    parser.add_argument("objdump", type=Path)
    args = parser.parse_args()
    try:
        check_pose_object(args.object, args.objdump)
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"{error}\n")
    print(f"{args.object.name} shows the linker its entry points and allowed names only.")


if __name__ == "__main__":
    main()
