#!/usr/bin/env python3
"""Validate a complete native stage or assemble it from hosted RID parts."""

import argparse
from pathlib import Path
import shutil
import subprocess
import sys

from native_stage import LIBRARIES, domain_set, source_identity, validate, write_inventory


def merge(parts, stage, domains, source):
    entries = {}
    for rid in LIBRARIES:
        part = parts / f"khaoz-native-stage-{rid}"
        entries.update(validate(part, domains, {rid}, source, require_current_commit=True))
        for folder in ("lib", "symbols"):
            shutil.copytree(part / folder / rid, stage / folder / rid)
    write_inventory(stage, entries)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("stage", type=Path)
    parser.add_argument("--domains", default="")
    parser.add_argument("--merge-parts", type=Path)
    args = parser.parse_args()
    try:
        source = source_identity()
        domains = domain_set(args.domains)
        if args.merge_parts:
            args.stage.mkdir(parents=True)
            merge(args.merge_parts, args.stage, domains, source)
        validate(args.stage, domains, set(LIBRARIES), source)
    except (OSError, ValueError, TypeError, KeyError, subprocess.CalledProcessError) as error:
        sys.exit(f"Native stage refused: {error}")
    print(f"Verified four-RID native stage: {args.stage}")


if __name__ == "__main__":
    main()
