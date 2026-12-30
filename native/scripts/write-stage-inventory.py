#!/usr/bin/env python3
"""Write an inventory from the staged files and the CMake build that produced them."""

import argparse
import json
from pathlib import Path
import re
import subprocess
import sys

from native_isa import ISA
from native_source import source_identity
from native_stage import (LIBRARIES, abi_version, describe_asset, domain_set, library_path,
                          validate, write_inventory)
from qualified_build import verify_build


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
        source = source_identity()
        snapshot = args.build / "source/native"
        receipt = verify_build(args.build, args.rid, domains, source)
        audited = {key: receipt[key] for key in ("target_flags", "compile_database_sha256", "build_library_sha256")}
        if "worldmath_llvm" in receipt:
            audited["worldmath_llvm"] = receipt["worldmath_llvm"]
        library = describe_asset(args.stage, library_path(args.rid))
        symbols = [describe_asset(args.stage, path.relative_to(args.stage).as_posix())
                   for path in sorted((args.stage / "symbols" / args.rid).rglob("*")) if path.is_file()]
        entry = {"library": library, "symbols": symbols, "abi": abi_version(snapshot), "source": source, "domains": domains,
                 "notice_inputs": receipt["notice_inputs"], "reused_objects": receipt["reused_objects"],
                 "runtime": {**json.loads(args.floor), "isa": ISA[args.rid]},
                 "toolchain": {**toolchain, **audited, "image": args.image}}
        write_inventory(args.stage, {args.rid: entry})
        validate(args.stage, domains, {args.rid}, source, native=snapshot)
    except (OSError, ValueError, TypeError, KeyError, subprocess.CalledProcessError) as error:
        sys.exit(f"Could not inventory {args.rid} stage: {error}")


if __name__ == "__main__":
    main()
