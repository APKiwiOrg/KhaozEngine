#!/usr/bin/env python3
"""Write an inventory from the staged files and the CMake build that produced them."""

import argparse
import json
from pathlib import Path
import re
import subprocess
import sys

from native_stage import (ISA, LIBRARIES, abi_version, describe_asset, domain_set, library_path,
                          source_identity, validate, write_inventory)


def target_flags(build, rid):
    commands = json.loads((build / "compile_commands.json").read_text(encoding="utf-8"))
    options = [set(re.findall(r"(?:^|\s)((?:-march=|-mtune=|-mcpu=|/arch:)\S+|-arch \S+)(?=\s|$)",
                             entry["command"]))
               for entry in commands if "CMakeFiles/khaoz_native_objects.dir" in entry["command"].replace("\\", "/")]
    isa, flag = ISA[rid]
    expected = {flag, "-arch arm64"} if rid == "osx-arm64" else {flag}
    if not options or any(flags != expected for flags in options):
        raise ValueError(f"{rid} requires target flags {sorted(expected)}, got {options}")
    return isa, sorted(expected)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("build", type=Path)
    parser.add_argument("rid", choices=LIBRARIES)
    parser.add_argument("stage", type=Path)
    parser.add_argument("image")
    parser.add_argument("floor", help="runtime facts JSON from check-runtime-floor.py")
    args = parser.parse_args()
    try:
        cache = (args.build / "CMakeCache.txt").read_text(encoding="utf-8")
        domains = domain_set(re.search(r"^KHAOZ_NATIVE_DOMAINS:STRING=(.*)$", cache, re.M)[1])
        toolchain = dict(line.split("=", 1) for line in
                         (args.build / "stage-toolchain.txt").read_text(encoding="utf-8").splitlines())
        isa, flags = target_flags(args.build, args.rid)
        library = describe_asset(args.stage, library_path(args.rid))
        symbols = [describe_asset(args.stage, path.relative_to(args.stage).as_posix())
                   for path in sorted((args.stage / "symbols" / args.rid).rglob("*")) if path.is_file()]
        commit, tree, native_inputs = (args.build / "stage-source.txt").read_text(encoding="utf-8").splitlines()
        source = {"commit": commit, "tree": tree, "native_inputs": native_inputs}
        entry = {"library": library, "symbols": symbols, "abi": abi_version(), "source": source, "domains": domains,
                 "runtime": {**json.loads(args.floor), "isa": isa},
                 "toolchain": {**toolchain, "image": args.image, "target_flags": flags}}
        write_inventory(args.stage, {args.rid: entry})
        validate(args.stage, domains, {args.rid}, source_identity())
    except (OSError, ValueError, TypeError, KeyError, subprocess.CalledProcessError) as error:
        sys.exit(f"Could not inventory {args.rid} stage: {error}")


if __name__ == "__main__":
    main()
