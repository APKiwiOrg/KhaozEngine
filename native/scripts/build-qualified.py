#!/usr/bin/env python3
"""Build a fresh native library from committed inputs and record its qualification."""

import argparse
import json
import os
from pathlib import Path
import subprocess

from native_isa import audit_target_flags
from compile_commands import read_compile_commands
from native_stage import LIBRARIES, NATIVE, domain_set, sha256, source_identity


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rid", choices=LIBRARIES)
    parser.add_argument("preset")
    parser.add_argument("build", type=Path)
    parser.add_argument("--domains", default="")
    args = parser.parse_args()
    try:
        source = source_identity()
        domains = domain_set(args.domains)
        if args.rid == "win-x64" and (os.environ.get("CL") or os.environ.get("_CL_")):
            raise ValueError("MSVC environment options are absent from the compilation database")
        build = args.build.resolve()
        build.mkdir(parents=True)
        subprocess.run(["cmake", "--preset", args.preset, "-B", str(build),
                        f"-DKHAOZ_NATIVE_DOMAINS={';'.join(domains)}"], cwd=NATIVE, check=True)
        database = build / "compile_commands.json"
        before = sha256(database)
        flags = audit_target_flags(args.rid, read_compile_commands(database.read_bytes()))
        if source_identity() != source:
            raise ValueError("Native provenance changed during configure")
        subprocess.run(["cmake", "--build", str(build)], cwd=NATIVE, check=True)
        if source_identity() != source or sha256(database) != before:
            raise ValueError("Native inputs or compile database changed during the build")
        receipt = {
            "rid": args.rid, "source": source, "domains": domains, "target_flags": flags,
            "compile_database_sha256": before,
            "build_library_sha256": sha256(build / LIBRARIES[args.rid]),
        }
        (build / "qualified-build.json").write_text(json.dumps(receipt, indent=2) + "\n", encoding="utf-8")
        print(f"Qualified {args.rid} with {receipt['compile_database_sha256']}")
    except (OSError, ValueError, TypeError, KeyError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"Native build refused: {error}\n")


if __name__ == "__main__":
    main()
