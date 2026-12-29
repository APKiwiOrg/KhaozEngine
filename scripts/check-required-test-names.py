#!/usr/bin/env python3
"""Check the managed tests that receipts require: their listed names, and that no native test skips by operating system."""

import argparse
import subprocess
import sys
import xml.etree.ElementTree as ET
from collections import Counter
from pathlib import Path, PurePosixPath

from csharp_test_source import tracked
from managed_test_index import TestIndex
from native_test_skips import system_skips
from required_test_lists import DATA_FILES, input_path, required_entries


def project_sources(files):
    projects = {}
    for path, text in files.items():
        if not path.endswith(".csproj"):
            continue
        definition = ET.fromstring(text)
        test_project = definition.findtext(".//IsTestProject")
        has_test_sdk = any(package.get("Include") == "Microsoft.NET.Test.Sdk"
                           for package in definition.iter("PackageReference"))
        if test_project == "true" or (test_project != "false" and has_test_sdk):
            project = PurePosixPath(path)
            projects[str(project.parent)] = definition.findtext(".//AssemblyName") or project.stem
    for path, text in files.items():
        if path.endswith(".cs"):
            assembly = next((projects[str(parent)] for parent in PurePosixPath(path).parents if str(parent) in projects), None)
            yield assembly, path, text


def check(sources, entries):
    index = TestIndex(sources)
    counts, problems = Counter(), []
    for entry in entries:
        counts[entry.where.split(" [", 1)[0]] += 1
        try:
            if not isinstance(entry.name, str) or not entry.name.strip():
                raise ValueError("expected a nonempty managed test name")
            problem = index.problem(entry.name, entry.project, entry.mode)
        except ValueError as error:
            problem = str(error)
        if problem:
            problems.append((entry.where, entry.name, problem))
    return counts, problems


def main():
    parser = argparse.ArgumentParser(description=__doc__, epilog="A changed theory row value requires a test run to detect.")
    parser.add_argument("root", nargs="?", type=Path, default=Path(__file__).resolve().parents[1])
    parser.add_argument("--index", action="store_true", help="Read C# sources and JSON rosters from the Git index.")
    args = parser.parse_args()
    try:
        files = dict(tracked(args.root, "*.cs", "*.csproj", *DATA_FILES,
                             accept=input_path, working=not args.index))
        counts, problems = check(project_sources(files), required_entries(args.root, files))
        problems += system_skips(files)
    except (KeyError, TypeError, ValueError, OSError, ET.ParseError, subprocess.CalledProcessError) as error:
        print(f"check-required-test-names: {error}", file=sys.stderr)
        return 1
    for where, name, problem in problems:
        print(f"{where}: {name!r}: {problem}", file=sys.stderr)
    for path, count in counts.items():
        print(f"{path}: {count} names")
    print(f"Checked {counts.total()} managed test names with {len(problems)} problems.")
    return int(bool(problems))


if __name__ == "__main__":
    sys.exit(main())
