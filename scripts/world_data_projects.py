#!/usr/bin/env python3
"""Find the test projects in a build that reach a world-data project."""

import argparse
from collections import deque
from functools import cache
import json
from pathlib import Path
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]


@cache
def document(project):
    return ET.parse(project)


def is_test(project):
    xml = document(project)
    return (
        any(item.attrib.get("Include") == "Microsoft.NET.Test.Sdk" for item in xml.iter("PackageReference"))
        or any(item.text == "true" for item in xml.iter("IsTestProject"))
    )


def world_data_projects(root):
    return {
        (root / item.attrib["Include"]).resolve()
        for item in document(ROOT / "build/WorldDataTestStage.targets").iter("KhaozWorldDataProject")
    }


def restored_test_requires_stage(assets):
    graph = json.loads(assets.read_text(encoding="utf-8"))
    directory = Path(graph["project"]["restore"]["projectPath"]).parent
    dependencies = {(directory / entry["path"]).resolve()
                    for entry in graph["libraries"].values() if entry["type"] == "project"}
    return bool(dependencies & world_data_projects(ROOT))


def test_projects(roots, root=ROOT, *, domains=None):
    if domains is None:
        domains = world_data_projects(root)

    @cache
    def references(project):
        return {
            (project.parent / item.attrib["Include"].replace("\\", "/")).resolve()
            for item in document(project).iter("ProjectReference")
            if "Include" in item.attrib
        }

    pending = deque(Path(root).resolve() for root in roots)
    reached = set()
    parents = {}
    while pending:
        project = pending.popleft()
        if project in reached:
            continue
        reached.add(project)
        for dependency in references(project):
            parents.setdefault(dependency, set()).add(project)
            pending.append(dependency)

    pending.extend(domains & reached)
    world_data = set()
    while pending:
        project = pending.popleft()
        if project in world_data:
            continue
        world_data.add(project)
        pending.extend(parents.get(project, ()))
    return sorted(project for project in world_data if is_test(project))


def build_roots(target):
    if target.is_dir():
        return [root for entry in target.iterdir()
                if entry.is_file() and entry.suffix.lower() in {".slnx", ".sln", ".csproj"}
                for root in build_roots(entry)]
    if target.suffix.lower() == ".slnx":
        return [target.parent / item.attrib["Path"].replace("\\", "/")
                for item in document(target).iter("Project") if item.attrib.get("Build") != "false"]
    if target.suffix.lower() == ".sln":
        return [target.parent / line.split('"')[5].replace("\\", "/")
                for line in target.read_text(encoding="utf-8-sig").splitlines()
                if line.startswith("Project(") and line.split('"')[5].lower().endswith(".csproj")]
    return [target]


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("target", type=Path, nargs="*")
    parser.add_argument("--restored-assets", type=Path, help="Read the project closure of a restored test project")
    parser.add_argument("--physics", action="store_true", help="Find tests that reference the Jolt adapter")
    args = parser.parse_args()
    if bool(args.target) == bool(args.restored_assets):
        parser.error("Pass build targets or a restored assets file")
    try:
        if args.restored_assets:
            print(str(restored_test_requires_stage(args.restored_assets)).lower())
        else:
            roots = (root for target in args.target for root in build_roots(target.resolve()))
            domains = {ROOT / "KhaozEngine.Physics.Jolt/KhaozEngine.Physics.Jolt.csproj"} if args.physics else None
            for test in test_projects(roots, domains=domains):
                print(test.relative_to(ROOT) if test.is_relative_to(ROOT) else test)
    except (OSError, ValueError, KeyError, ET.ParseError) as error:
        parser.error(str(error))
