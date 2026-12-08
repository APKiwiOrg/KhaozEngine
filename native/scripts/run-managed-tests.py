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
SHOWCASE_PROJECT = "KhaozEngine.Showcase.Tests/KhaozEngine.Showcase.Tests.csproj"
REQUIRED_SUITES = {
    LOADER_PROJECT: "loader",
    SHOWCASE_PROJECT: "showcase-physics",
    "KhaozEngine.WorldData.Tests/KhaozEngine.WorldData.Tests.csproj": "managed-worlddata",
}


def managed_projects(root, *, physics=True):
    projects = {}
    for line in (root / "native/ci/managed-tests.txt").read_text().splitlines():
        project = line.strip()
        if not project:
            continue
        physics_only = project.endswith(" physics")
        if physics_only:
            project = project.removesuffix(" physics").rstrip()
        path = PurePosixPath(project)
        if (path.is_absolute() or path.as_posix() != project or ".." in path.parts
                or path.suffix != ".csproj" or "\\" in project or ":" in project):
            raise ValueError(f"Invalid registered native test project: {project}")
        if project in projects:
            raise ValueError(f"Duplicate registered native test project: {project}")
        projects[project] = physics_only
    return [project for project, physics_only in projects.items() if physics or not physics_only]


def run_managed_tests(projects, library, fixtures):
    if not projects:
        return

    check_results = runpy.run_path(str(ROOT / "native/scripts/check-required-tests.py"))["check_results"]
    environment = {**os.environ, "KE_NATIVE_TESTS": "1"}
    with tempfile.TemporaryDirectory(prefix="ke-native-managed-") as directory:
        for index, project in enumerate(projects):
            results = Path(directory) / str(index)
            subprocess.run(
                ["dotnet", "test", project, "-c", "Release", "--filter", "(Category=Native|Category=PhysicsParity)&VulkanFixture!=Required&GpuCandidate!=Required",
                 f"-p:KhaozNativeLibPath={library.resolve()}", f"-p:KhaozNativeFixturePath={fixtures.resolve()}",
                 "--logger", "trx;LogFileName=native.trx", "--results-directory", str(results)],
                check=True, cwd=ROOT, env=environment,
            )
            suite = REQUIRED_SUITES.get(project, "managed")
            count = check_results(ET.parse(results / "native.trx").getroot(), suite)
            print(f"{project}: verified {count} passing native cases", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("library", type=Path)
    parser.add_argument("fixtures", type=Path)
    args = parser.parse_args()

    try:
        projects = managed_projects(ROOT, physics=os.environ.get("KE_NATIVE_PHYSICS") == "1")
        if projects:
            (ROOT / "local-feed").mkdir(exist_ok=True)
        run_managed_tests(projects, args.library, args.fixtures)
    except (OSError, subprocess.CalledProcessError, ET.ParseError, KeyError, ValueError) as error:
        parser.exit(1, f"Managed native tests refused: {error}\n")


if __name__ == "__main__":
    main()
