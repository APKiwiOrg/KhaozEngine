#!/usr/bin/env python3
"""Run registered native and physics parity tests against one staged shipping library."""

import argparse
import os
from pathlib import Path, PurePosixPath
import runpy
import subprocess
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[2]
LOADER_PROJECT = "KhaozEngine.Native.Tests/KhaozEngine.Native.Tests.csproj"


def managed_projects(root):
    projects = [line.strip() for line in (root / "native/ci/managed-tests.txt").read_text().splitlines() if line.strip()]
    for project in projects:
        path = PurePosixPath(project)
        if (path.is_absolute() or path.as_posix() != project or ".." in path.parts
                or path.suffix != ".csproj" or "\\" in project or ":" in project):
            raise ValueError(f"Invalid registered native test project: {project}")
    if len(set(projects)) != len(projects):
        raise ValueError("Duplicate registered native test project")
    return projects


def run_managed_tests(projects, library, fixtures):
    if not projects:
        return

    check_results = runpy.run_path(str(ROOT / "native/scripts/check-required-tests.py"))["check_results"]
    environment = {**os.environ, "KE_NATIVE_TESTS": "1"}
    with tempfile.TemporaryDirectory(prefix="ke-native-managed-") as directory:
        for index, project in enumerate(projects):
            results = Path(directory) / str(index)
            subprocess.run(
                ["dotnet", "test", project, "-c", "Release", "--filter", "(Category=Native|Category=PhysicsParity)&VulkanFixture!=Required",
                 f"-p:KhaozNativeLibPath={library.resolve()}", f"-p:KhaozNativeFixturePath={fixtures.resolve()}",
                 "--logger", "trx;LogFileName=native.trx", "--results-directory", str(results)],
                check=True, cwd=ROOT, env=environment,
            )
            suite = "loader" if project == LOADER_PROJECT else "managed"
            count = check_results(ET.parse(results / "native.trx").getroot(), suite)
            print(f"{project}: verified {count} passing native cases", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("library", type=Path)
    parser.add_argument("fixtures", type=Path)
    args = parser.parse_args()

    try:
        projects = managed_projects(ROOT)
        if projects:
            (ROOT / "local-feed").mkdir(exist_ok=True)
        run_managed_tests(projects, args.library, args.fixtures)
    except (OSError, subprocess.CalledProcessError, ET.ParseError, KeyError, ValueError) as error:
        parser.exit(1, f"Managed native tests refused: {error}\n")


if __name__ == "__main__":
    main()
