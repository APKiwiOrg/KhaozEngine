#!/usr/bin/env python3
"""Require named fixtures and a minimum number of passing CTest or TRX results."""

import argparse
from fnmatch import fnmatchcase
import xml.etree.ElementTree as ET


def outcomes(path):
    root = ET.parse(path).getroot()
    if root.tag == "testsuite":
        return [
            (test.attrib["name"], test.get("status") == "run"
             and test.find("failure") is None and test.find("skipped") is None
             and test.find("error") is None)
            for test in root.findall("testcase")
        ]
    return [(test.attrib["testName"], test.get("outcome") == "Passed")
            for test in root.findall(".//{*}UnitTestResult")]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("results")
    parser.add_argument("--minimum", type=int, default=1)
    parser.add_argument("--require", action="append", required=True)
    args = parser.parse_args()
    results = outcomes(args.results)
    passed = sum(ok for _, ok in results)
    print(f"{args.results}: {passed} passed, {len(results) - passed} failed or skipped")
    for name, ok in results:
        print(f"{'Passed' if ok else 'Failed or skipped'}: {name}")

    missing = [pattern for pattern in args.require if not any(fnmatchcase(name, pattern) for name, _ in results)]
    if missing:
        print(f"::error::Missing required tests: {', '.join(missing)}")
    return int(bool(missing) or passed < args.minimum or passed != len(results))


if __name__ == "__main__":
    raise SystemExit(main())
