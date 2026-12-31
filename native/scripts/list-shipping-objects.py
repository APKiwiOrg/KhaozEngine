#!/usr/bin/env python3
"""Write the SHA-256 and path of each object that a qualified build compiled for the shipping library."""

import argparse
from concurrent.futures import ThreadPoolExecutor
import json
import os
from pathlib import Path
import time

from native_stage import sha256
from ninja_qualification import COMPILE_EVIDENCE


def shipping_objects(build):
    """Map the path inside the build to the object."""
    objects = {}
    for entry in json.loads((build / COMPILE_EVIDENCE).read_text(encoding="utf-8")):
        path = Path(os.path.normpath(Path(entry["directory"]) / entry["output"]))
        objects[path.relative_to(build).as_posix()] = path
    if not objects:
        raise ValueError("The qualified build names no shipping object")
    return objects


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("build", type=Path)
    parser.add_argument("destination", type=Path)
    args = parser.parse_args()
    started = time.monotonic()
    objects = shipping_objects(args.build.resolve())
    with ThreadPoolExecutor() as pool:
        lines = [f"{digest}  {name}\n" for name, digest in sorted(zip(objects, pool.map(sha256, objects.values())))]
    args.destination.write_text("".join(lines), encoding="utf-8", newline="\n")
    print(f"Listed {len(lines)} shipping objects in {time.monotonic() - started:.1f} s")


if __name__ == "__main__":
    main()
