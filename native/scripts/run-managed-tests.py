#!/usr/bin/env python3
"""Run registered native and physics tests against one staged shipping library."""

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
    "KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj": "managed-render-steep",
    "KhaozEngine.TileWorld.Tests/KhaozEngine.TileWorld.Tests.csproj": "managed-tileworld",
    SHOWCASE_PROJECT: "showcase-physics",
    "KhaozEngine.WorldData.Tests/KhaozEngine.WorldData.Tests.csproj": "managed-worlddata",
}
JOBS = ("build", "physics")


def managed_projects(root, job=None):
    projects = {}
    for line in (root / "native/ci/managed-tests.txt").read_text().splitlines():
        project, _, label = line.strip().partition(" ")
        if not project:
            continue
        path = PurePosixPath(project)
        if (path.is_absolute() or path.as_posix() != project or ".." in path.parts
                or path.suffix != ".csproj" or "\\" in project or ":" in project):
            raise ValueError(f"Invalid registered native test project: {project}")
        if project in projects:
            raise ValueError(f"Duplicate registered native test project: {project}")
        label = label or "build"
        if label not in JOBS:
            raise ValueError(f"Unknown job for registered native test project: {line}")
        projects[project] = label
    return [project for project, label in projects.items() if job in (None, label)]


def run_managed_tests(projects, library, fixtures=None):
    if not projects:
        return

    check_results = runpy.run_path(str(ROOT / "native/scripts/check-required-tests.py"))["check_results"]
    environment = {**os.environ, "KE_NATIVE_TESTS": "1"}
    properties = [f"-p:KhaozNativeLibPath={library.resolve()}"]
    if fixtures:
        properties.append(f"-p:KhaozNativeFixturePath={fixtures.resolve()}")
    with tempfile.TemporaryDirectory(prefix="ke-native-managed-") as directory:
        for index, project in enumerate(projects):
            results = Path(directory) / str(index)
            subprocess.run(
                ["dotnet", "test", project, "-c", "Release", "--filter", "(Category=Native|Category=NativePhysics)&VulkanFixture!=Required&GpuCandidate!=Required",
                 *properties, "--logger", "trx;LogFileName=native.trx", "--results-directory", str(results)],
                check=True, cwd=ROOT, env=environment,
            )
            suite = REQUIRED_SUITES.get(project, "managed")
            count = check_results(ET.parse(results / "native.trx").getroot(), suite)
            print(f"{project}: verified {count} passing native cases", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("library", type=Path)
    parser.add_argument("fixtures", type=Path, nargs="?")
    parser.add_argument("--job", choices=JOBS, default="build")
    args = parser.parse_args()

    try:
        projects = managed_projects(ROOT, args.job)
        if projects:
            (ROOT / "local-feed").mkdir(exist_ok=True)
        run_managed_tests(projects, args.library, args.fixtures)
    except (OSError, subprocess.CalledProcessError, ET.ParseError, KeyError, ValueError) as error:
        parser.exit(1, f"Managed native tests refused: {error}\n")


if __name__ == "__main__":
    main()
