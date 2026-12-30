#!/usr/bin/env python3
"""Require a newer native ABI version when the committed ABI surface changes."""

import argparse
import re
import subprocess
import sys


VERSION_HEADER = "native/include/khaoz/khaoz_abi_version.h"
# The number was here before it had a header of its own, and a base commit can be that old.
OLD_VERSION_HEADER = "native/include/khaoz/khaoz_core.h"
ABI_SURFACE = ("native/include", "native/exports", "native/areas.txt")
VERSION_DEFINE = re.compile(r"^#define KHAOZ_NATIVE_ABI_VERSION ([0-9]+)u$", re.MULTILINE)


def git(*args):
    result = subprocess.run(["git", *args], capture_output=True, text=True, check=False)
    if result.returncode != 0:
        raise ValueError(result.stderr.strip())
    return result.stdout


def abi_version(commit):
    header = VERSION_HEADER if git("ls-tree", "--name-only", "--full-tree", commit, "--", VERSION_HEADER) else OLD_VERSION_HEADER
    match = VERSION_DEFINE.search(git("show", f"{commit}:{header}"))
    if match is None:
        raise ValueError(f"{commit}:{header} has no valid KHAOZ_NATIVE_ABI_VERSION define")
    return int(match[1])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base", required=True, help="Base commit to compare")
    parser.add_argument("--head", default="HEAD", help="Head commit to check (default: HEAD)")
    args = parser.parse_args()

    try:
        base, head = (git("rev-parse", "--verify", "--end-of-options", f"{ref}^{{commit}}").strip()
                      for ref in (args.base, args.head))
        base_version, head_version = abi_version(base), abi_version(head)
        changed = git("diff", "--name-only", "--no-renames", "--no-relative", base, head, "--",
                      *(f":(top){path}" for path in ABI_SURFACE)).splitlines()
        if head_version < base_version or (changed and head_version == base_version):
            paths = ", ".join(changed) if changed else "none"
            print(f"KHAOZ_NATIVE_ABI_VERSION must increase (base {base_version}, head {head_version}). "
                  f"Changed surface: {paths}", file=sys.stderr)
            return 1
    except (OSError, ValueError) as error:
        print(f"Cannot check the native ABI version: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
