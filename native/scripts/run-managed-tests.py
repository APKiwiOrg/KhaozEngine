#!/usr/bin/env python3
"""Run registered native and physics tests against one staged shipping library."""

import argparse
import os
from pathlib import Path, PurePosixPath
import runpy
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET

# scripts/ci-product-build.py loads this file with runpy, which leaves this folder off the import path.
sys.path.insert(0, str(Path(__file__).resolve().parent))
from managed_test_output import current_library_digest, stage_test_output, test_assembly
from native_stage import domain_set

ROOT = Path(__file__).resolve().parents[2]
LOADER_PROJECT = "KhaozEngine.Native.Tests/KhaozEngine.Native.Tests.csproj"
SHOWCASE_PROJECT = "KhaozEngine.Showcase.Tests/KhaozEngine.Showcase.Tests.csproj"
WORLD_PROJECT = "KhaozEngine.WorldData.Tests/KhaozEngine.WorldData.Tests.csproj"
RENDER_PROJECT = "KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj"
TILE_PHYSICS_PROJECT = "KhaozEngine.TileWorld.Physics.Tests/KhaozEngine.TileWorld.Physics.Tests.csproj"
REQUIRED_SUITES = {
    LOADER_PROJECT: "loader",
    RENDER_PROJECT: "managed-render-steep",
    "KhaozEngine.TileWorld.Tests/KhaozEngine.TileWorld.Tests.csproj": "managed-tileworld",
    TILE_PHYSICS_PROJECT: "managed-tileworld-physics",
    "KhaozEngine.Physics.Jolt.Tests/KhaozEngine.Physics.Jolt.Tests.csproj": "managed-physics-jolt",
    SHOWCASE_PROJECT: "showcase-physics",
    WORLD_PROJECT: "managed-worlddata",
}
# Only a Windows host collects these cases, so only there can their absence be a failure.
WINDOWS_SUITES = {RENDER_PROJECT: "managed-render-windows"}
NATIVE_FILTER = "(Category=Native|Category=NativePhysics)&VulkanFixture!=Required&GpuCandidate!=Required"
WINDOWS_RENDER_FILTER = f"({NATIVE_FILTER})|WindowsVulkan=Required"
# The console logger drops the output of a passing test.
VULKAN_ADAPTER_LINE = "Vulkan adapter: "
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


def run_managed_tests(projects, library, fixtures=None, *, job="build", windows=sys.platform == "win32", kept=None,
                      prebuilt_domains=None):
    if job == "physics" and (projects.count(TILE_PHYSICS_PROJECT) != 1
                             or REQUIRED_SUITES.get(TILE_PHYSICS_PROJECT) != "managed-tileworld-physics"):
        raise ValueError("The physics job requires the registered tile physics project and suite")
    cache = (fixtures or library) / "CMakeCache.txt"
    if job == "build" and (fixtures or cache.exists()):
        entries = [line.partition("=")[2] for line in cache.read_text(encoding="utf-8").splitlines()
                   if line.startswith("KHAOZ_NATIVE_DOMAINS:STRING=")]
        if len(entries) != 1:
            raise ValueError("Expected the fixture build's KHAOZ_NATIVE_DOMAINS cache entry")
        if "worlddata" in domain_set(entries[0]) and (
                projects.count(WORLD_PROJECT) != 1 or REQUIRED_SUITES.get(WORLD_PROJECT) != "managed-worlddata"):
            raise ValueError("Worlddata requires the registered WorldData project and suite")
    if not projects:
        return

    check_results = runpy.run_path(str(ROOT / "native/scripts/check-required-tests.py"))["check_results"]
    suites = REQUIRED_SUITES | (WINDOWS_SUITES if windows else {})
    environment = {**os.environ, "KE_NATIVE_TESTS": "1"}
    properties = [f"-p:KhaozNativeLibPath={library.resolve()}"]
    if fixtures:
        properties.append(f"-p:KhaozNativeFixturePath={fixtures.resolve()}")
    digest = current_library_digest(library.resolve(), prebuilt_domains) if prebuilt_domains is not None else None
    with tempfile.TemporaryDirectory(prefix="ke-native-managed-") as directory:
        for index, project in enumerate(projects):
            results = (kept / job if kept else Path(directory)) / str(index)
            result_path = results / "native.trx"
            selected = WINDOWS_RENDER_FILTER if windows and project == RENDER_PROJECT else NATIVE_FILTER
            if digest is None:
                command = ["dotnet", "test", project, "-c", "Release", "--filter", selected,
                           *properties, "--logger", "trx;LogFileName=native.trx", "--results-directory", str(results)]
            else:
                assembly = test_assembly(ROOT / project)
                stage_test_output(project, assembly, properties, job, digest, root=ROOT, environment=environment)
                result_path.unlink(missing_ok=True)
                command = ["dotnet", "vstest", str(assembly), f"/TestCaseFilter:{selected}",
                           "/Logger:trx;LogFileName=native.trx", f"/ResultsDirectory:{results}"]
            subprocess.run(command, check=True, cwd=ROOT, env=environment)
            suite = suites.get(project, "managed")
            report = ET.parse(result_path).getroot()
            count = check_results(report, suite)
            print(f"{project}: verified {count} passing native cases", flush=True)
            for output in report.iterfind(".//{*}UnitTestResult/{*}Output/{*}StdOut"):
                for line in (output.text or "").splitlines():
                    if line.startswith(VULKAN_ADAPTER_LINE):
                        print(line, flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("library", type=Path)
    parser.add_argument("fixtures", type=Path, nargs="?")
    parser.add_argument("--job", choices=JOBS, default="build")
    parser.add_argument("--results", type=Path, help="Keep the TRX files in this folder")
    args = parser.parse_args()

    try:
        projects = managed_projects(ROOT, args.job)
        if projects:
            (ROOT / "local-feed").mkdir(exist_ok=True)
        run_managed_tests(projects, args.library, args.fixtures, job=args.job, kept=args.results,
                          prebuilt_domains=os.environ.get("KE_NATIVE_MANAGED_PREBUILT_DOMAINS"))
    except (OSError, subprocess.CalledProcessError, ET.ParseError, KeyError, ValueError) as error:
        parser.exit(1, f"Managed native tests refused: {error}\n")


if __name__ == "__main__":
    main()
