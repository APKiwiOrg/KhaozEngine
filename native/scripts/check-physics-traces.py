#!/usr/bin/env python3
"""Write and compare the ordered physics recipe's per-tick digests."""

import argparse
import base64
import binascii
import json
import re
from pathlib import Path


RIDS = ("linux-arm64", "linux-x64", "osx-arm64", "win-x64")
TICKS = 96
RESTORE_TICK = 32
RESTORE_MARKER = f"restore={RESTORE_TICK}".encode("ascii")


def write_hashes(trace, destination):
    result = json.loads(trace.read_bytes())
    ticks = result["Ticks"]
    if result["RestoredTick"] != RESTORE_TICK or len(ticks) != TICKS:
        raise ValueError(f"{trace} must contain {TICKS} ticks and a restore at tick {RESTORE_TICK}.")
    lines = [RESTORE_MARKER]
    for tick, row in enumerate(ticks, 1):
        digest = base64.b64decode(row["Hash"], validate=True)
        if row["Tick"] != tick or len(digest) != 32:
            raise ValueError(f"{trace} contains an invalid digest or tick number at tick {tick}.")
        lines.append(f"{tick} {digest.hex()}".encode("ascii"))
    destination.write_bytes(b"\n".join(lines) + b"\n")


def compare_hashes(directory):
    reference = None
    for rid in RIDS:
        receipt = directory / f"{rid}.hashes"
        hashes = receipt.read_bytes()
        marker, _, body = hashes.partition(b"\n")
        *ticks, end = body.split(b"\n")
        if marker != RESTORE_MARKER:
            raise ValueError(f"{receipt} is missing the restore marker.")
        if len(ticks) != TICKS or end or any(
            re.fullmatch(rb"%d [0-9a-f]{64}" % tick, digest) is None for tick, digest in enumerate(ticks, 1)
        ):
            raise ValueError(f"{receipt} must contain {TICKS} ordered SHA-256 digests.")
        if reference is None:
            reference = hashes
        elif hashes != reference:
            raise ValueError(f"Physics trace digests for {rid} differ from {RIDS[0]}.")
    print(f"Verified {TICKS} identical ordered physics trace digests across all four RIDs.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    write = commands.add_parser("write")
    write.add_argument("trace", type=Path)
    write.add_argument("receipt", type=Path)
    compare = commands.add_parser("compare")
    compare.add_argument("directory", type=Path)
    args = parser.parse_args()
    try:
        if args.command == "write":
            write_hashes(args.trace, args.receipt)
        else:
            compare_hashes(args.directory)
    except (OSError, ValueError, TypeError, KeyError, binascii.Error) as error:
        parser.exit(1, f"Physics trace gate refused: {error}\n")


if __name__ == "__main__":
    main()
