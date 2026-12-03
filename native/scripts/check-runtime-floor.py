#!/usr/bin/env python3
"""Verify the architecture, runtime linkage and platform floor of one library."""

import argparse
import json
from pathlib import Path
import subprocess
import sys

from native_runtime_floor import inspect_runtime
from native_stage import LIBRARIES, domain_set


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rid", choices=LIBRARIES)
    parser.add_argument("library", type=Path)
    parser.add_argument("--domains", default="")
    args = parser.parse_args()
    try:
        facts = inspect_runtime(args.rid, args.library, domain_set(args.domains))
    except (OSError, ValueError, TypeError, KeyError, subprocess.CalledProcessError) as error:
        sys.exit(f"Native runtime floor refused: {error}")
    print(json.dumps(facts, sort_keys=True))


if __name__ == "__main__":
    main()
