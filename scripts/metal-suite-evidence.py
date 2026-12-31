#!/usr/bin/env python3
"""Stage a qualified Metal binary and validate one provider's evidence."""
import argparse
from collections import Counter
import json
from pathlib import Path

from gpu_suite_stage import check_qualification, stage_hosts
from gpu_test_library import accepted_inputs
from metal_suite_receipt import PROVIDERS, candidate_filter, receipt
from native_source import pack_source_identity
from vulkan_suite_results import census_errors

RID = "osx-arm64"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    for name in ("select", "stage"):
        command = commands.add_parser(name)
        command.add_argument("library", type=Path)
        command.add_argument("qualification", type=Path)
        if name == "stage":
            command.add_argument("--checkout", type=Path, default=Path.cwd())
    filters = commands.add_parser("filter")
    filters.add_argument("selection")
    check = commands.add_parser("check")
    check.add_argument("provider", choices=PROVIDERS)
    check.add_argument("directory", type=Path)
    check.add_argument("results", type=Path)
    check.add_argument("output", type=Path)
    check.add_argument("--discovery", type=Path, required=True)
    check.add_argument("--tier", choices=["push", "deep", "capture"], required=True)
    check.add_argument("--scope", required=True)
    check.add_argument("--qualification", type=Path)
    check.add_argument("--library", type=Path)
    args = parser.parse_args()
    if args.command == "filter":
        print(candidate_filter(args.selection))
        return 0

    def check_library():
        source = pack_source_identity()
        check_qualification(qualified, source, args.library, RID, accepted_inputs(source))

    qualified = json.loads(args.qualification.read_text()) if args.qualification else None
    if args.command in ("select", "stage"):
        check_library()
        if args.command == "select":
            print(args.library.resolve().parent)
        else:
            stage_hosts(args.library, args.checkout, RID)
        return 0

    if bool(args.qualification) != bool(args.library) or (args.provider == "candidate") != bool(args.qualification):
        parser.error("The candidate requires a qualified library and stage record")
    if qualified:
        check_library()
    result = receipt(args.provider, args.directory, args.results, args.discovery, args.tier, args.scope, qualified)
    args.output.write_text(json.dumps(result, indent=2, sort_keys=True) + "\n")
    print(f"Metal {args.provider} {args.tier}: {result['outcomes']}, expected {result['expected']}")
    print(f"Failure owners: {dict(Counter(row['owner'] for row in result['case_failures']))}")
    for problem in result["problems"]:
        print(f"::error::{problem}")
    for error in census_errors(result["census"]):
        print(error)
    return bool(result["problems"])


if __name__ == "__main__":
    raise SystemExit(main())
