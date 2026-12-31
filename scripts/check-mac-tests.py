#!/usr/bin/env python3
"""Fails when a shipped project has code for macOS and no test in a landing's Metal shards covers it."""
from fnmatch import fnmatch
from pathlib import Path, PurePosixPath
import re
import runpy
import sys
import xml.etree.ElementTree as ET

PLANNER = runpy.run_path(str(Path(__file__).with_name("gpu-test-shards.py")))
GPU_SEGMENTS = runpy.run_path(str(Path(__file__).with_name("ci_product_pr_routes.py")))["GPU_SEGMENTS"]
MAC_TEST_WORDS, MAC_TEST = PLANNER["MAC_TEST"]
# Code that only macOS runs: a question for the system, or a library or a folder that only macOS has.
MAC_WORDS = ("OperatingSystem.IsMacOS", "OSPlatform.OSX", 'SupportedOSPlatform("macos', '.dylib"', '"/System/Library')
MAC_CODE = re.compile("^(?![ \\t]*//).*(?:" + "|".join(map(re.escape, MAC_WORDS)) + ")", re.M)
# A landing runs Render.Tests whole. It covers the macOS code of these projects.
RENDER_COVERS = ("KhaozEngine.Gpu", "KhaozEngine.Gpu.Metal", "KhaozEngine.Gpu.Vulkan", "KhaozEngine.Render2D",
                 "KhaozEngine.Render3D")


def shipped_projects(solution):
    paths = [project.attrib["Path"] for project in ET.parse(solution).iter("Project")]
    return {str(PurePosixPath(path).parent) for path in paths
            if "<IsPackable>false</IsPackable>" not in (solution.parent / path).read_text(encoding="utf-8")}


def metal_inputs(scope):
    """The patterns of the files whose change starts the Metal jobs of a landing."""
    rules = (line.partition(":") for line in scope.read_text(encoding="utf-8").splitlines() if not line.startswith("#"))
    return [pattern for name, _, patterns in rules if name in GPU_SEGMENTS | {"full"} for pattern in patterns.split()]


def main(solution="KhaozEngine.slnx"):
    solution = Path(solution).resolve()
    tests = {str(PurePosixPath(path).parent) for path in PLANNER["solution_test_projects"](solution).values()}
    shipped = shipped_projects(solution) - tests
    covered, faults, mac_files = set(RENDER_COVERS), [], []
    for name, text in PLANNER["sources_naming"](solution.parent, *MAC_TEST_WORDS, *MAC_WORDS):
        project = PLANNER["folder_of"](name, tests | shipped)
        if project in tests:
            covers = set(MAC_TEST.findall(text))
            covered |= covers
            faults += [f"{name} covers {other}, which is no shipped project of {solution.name}"
                       for other in sorted(covers - shipped)]
        elif project in shipped and MAC_CODE.search(text):
            mac_files.append((project, name))
    faults += [f"{name} has code for macOS, and a landing runs no test of it on its Mac. Give the test class that covers it "
               f'[Trait("MacLanding", "{project}")]' for project, name in mac_files if project not in covered]
    inputs = metal_inputs(solution.parent / ".github/ci-scope.txt")
    faults += [f"A change of {project} alone starts no Metal job, so its test for macOS would not run in that landing. "
               "Add the project to a GPU segment of .github/ci-scope.txt, or take the trait off when only a test asks for macOS"
               for project in sorted(covered & shipped) if not any(fnmatch(f"{project}/File.cs", rule) for rule in inputs)]
    for fault in faults:
        print(f"::error title=Mac tests of a landing::{fault}")
    print(f"{len(mac_files)} shipped files have code for macOS. The tests of a landing's Mac cover {len(covered)} projects.")
    return bool(faults)


if __name__ == "__main__":
    sys.exit(main(*sys.argv[1:]))
