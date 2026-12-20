#!/usr/bin/env python3
"""Inventory a packed publish pair or collect the qualified desktop size report."""

import argparse
import json
from pathlib import Path
import sys
from xml.etree.ElementTree import ParseError
from zipfile import BadZipFile

from packed_gpu_assets import CellRefusal, LIBRARIES, read_json
from packed_gpu_sizes import collect, publish_pair


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    modes = parser.add_subparsers(dest="command", required=True)
    publish = modes.add_parser("publish", help="Measure both successful headless cells on their runner")
    publish.add_argument("--rid", choices=LIBRARIES, required=True)
    publish.add_argument("--cells", type=Path, required=True)
    report = modes.add_parser("report", help="Join the publish inventories to the producer's feed")
    report.add_argument("--rows", type=Path, required=True)
    report.add_argument("--local-rid", choices=LIBRARIES, help="Only for a local single-RID publish proof")
    baseline = report.add_mutually_exclusive_group()
    baseline.add_argument("--before", type=Path, help="Prior report with matching coverage")
    baseline.add_argument("--new-package", action="store_true", help="The baseline has no Native package")
    for command in (publish, report):
        command.add_argument("--feed", type=Path, required=True)
        command.add_argument("--manifest-sha256", required=True)
        command.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    try:
        feed = args.feed.resolve()
        if args.command == "publish":
            result = publish_pair(feed, args.manifest_sha256, args.rid, args.cells.resolve())
        else:
            options = {"before": read_json(args.before)} if args.before is not None else {}
            result = collect(feed, args.manifest_sha256, args.rows.resolve(), local_rid=args.local_rid,
                             new_package=args.new_package, **options)
        with args.output.open("x", encoding="utf-8") as output:
            json.dump(result, output, indent=2, sort_keys=True)
            output.write("\n")
        return 0
    except CellRefusal as error:
        record = error.record()
    except (OSError, ValueError, KeyError, AttributeError, TypeError, ParseError, BadZipFile) as error:
        record = {"reason": "SIZE_INPUT", "identifiers": {"detail": str(error)}}
    print(json.dumps(record, sort_keys=True), file=sys.stderr)
    return 22


if __name__ == "__main__":
    sys.exit(main())
