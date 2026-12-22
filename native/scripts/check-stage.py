#!/usr/bin/env python3
"""Validate a complete native stage or assemble it from hosted RID parts."""

import argparse
from pathlib import Path
import shutil
import subprocess
import sys

from native_notices import MissingVendorNotice, NOTICE_FILE, render_notices
from native_source import NATIVE, pack_source_identity
from native_stage import LIBRARIES, StageRefusal, domain_set, validate, write_inventory


def merge(parts, stage, domains, source, native=NATIVE):
    expected = {f"khaoz-native-stage-{rid}": rid for rid in LIBRARIES}
    actual = {path.name for path in parts.iterdir()}
    if actual != set(expected):
        missing, extra = sorted(set(expected) - actual), sorted(actual - set(expected))
        raise StageRefusal("PART_SET", f"Native stage parts differ: missing {missing}, extra {extra}",
                           missing=missing, extra=extra)
    entries = {}
    for name, rid in expected.items():
        part = parts / name
        if part.is_symlink() or not part.is_dir():
            raise ValueError(f"Expected a stage part directory: {part}")
        entries.update(validate(part, domains, {rid}, source, require_current_commit=True, native=native))
    notices = render_notices(native, domains, entries)
    stage.mkdir(parents=True)
    for name, rid in expected.items():
        part = parts / name
        for folder in ("lib", "symbols"):
            shutil.copytree(part / folder / rid, stage / folder / rid)
    write_inventory(stage, entries)
    (stage / NOTICE_FILE).write_bytes(notices)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("stage", type=Path)
    parser.add_argument("--domains", default="")
    parser.add_argument("--merge-parts", type=Path)
    args = parser.parse_args()
    try:
        source = pack_source_identity()
        domains = domain_set(args.domains)
        if args.merge_parts:
            merge(args.merge_parts, args.stage, domains, source)
        validate(args.stage, domains, set(LIBRARIES), source)
    except StageRefusal as error:
        sys.exit(f"Native stage refused [{error.reason}]: {error}")
    except MissingVendorNotice as error:
        sys.exit(f"Native stage refused [KHAOZ_STAGE_MISSING_VENDOR_NOTICE]: {error}")
    except (OSError, ValueError, TypeError, KeyError, subprocess.CalledProcessError) as error:
        sys.exit(f"Native stage refused: {error}")
    print(f"Verified four-RID native stage: {args.stage}")


if __name__ == "__main__":
    main()
