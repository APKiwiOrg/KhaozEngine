#!/usr/bin/env python3
"""Refuse an empty native loader run or any required test that did not pass."""

import argparse
import sys
import xml.etree.ElementTree as ET


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("trx")
    parser.add_argument("--minimum", type=int, required=True)
    args = parser.parse_args()
    root = ET.parse(args.trx)
    counters = root.find(".//{*}Counters").attrib
    results = root.findall(".//{*}UnitTestResult")
    if (len(results) < args.minimum or len(results) != int(counters["total"])
            or any(result.get("outcome") != "Passed" for result in results)):
        sys.exit(f"Expected at least {args.minimum} executed and passing native tests, got {counters}")
    print(f"Verified {len(results)} required native tests passed")


if __name__ == "__main__":
    main()
