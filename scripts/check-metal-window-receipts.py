#!/usr/bin/env python3
"""Check the four physical Cocoa captures of one window host, outside Gate 3."""

import argparse
from pathlib import Path

from packed_gpu_assets import sha256
from packed_gpu_gate_physical import cocoa_captures
from packed_gpu_window import WINDOW_HOSTS
from native_stage import abi_version


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", choices=WINDOW_HOSTS, required=True, help="The window host every receipt must name")
    parser.add_argument("--receipts", type=Path, required=True, help="The directory passed to MetalWindowSmoke")
    parser.add_argument("--library", type=Path, required=True, help="The verified libkhaoz_native.dylib the smoke loaded")
    parser.add_argument("--commit", required=True, help="The commit MetalWindowSmoke was built from")
    args = parser.parse_args()
    library = dict(rid="osx-arm64", sha256=sha256(args.library), abi=abi_version())
    results = cocoa_captures(args.receipts, library, args.commit, args.host)
    for name, result in results.items():
        print(f"{name} host={args.host} {result['outcome']} {result.get('gap', '')}".rstrip())
    return int(any(result["outcome"] == "refused" for result in results.values()))


if __name__ == "__main__":
    raise SystemExit(main())
