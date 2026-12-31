#!/usr/bin/env python3
"""Compile and archive the managed output shared by the stock Metal shards."""

import argparse
import os
from pathlib import Path
import runpy
import subprocess
import xml.etree.ElementTree as ET

MAC_WORKSPACE = Path("/Users/runner/work/KhaozEngine/KhaozEngine")
SOLUTION = Path("KhaozEngine.slnx")
CANARY = Path("KhaozEngine.Physics.Jolt.Tests/KhaozEngine.Physics.Jolt.Tests.csproj")
OUTPUT = Path("bin/Release/net10.0")
PORTABLE_RIDS = {"any", "base", "unix", "unix-arm64", "osx", "osx-arm64"}


def require_workspace():
    if Path.cwd() != MAC_WORKSPACE:
        raise ValueError(f"Metal test output requires the checkout at {MAC_WORKSPACE}, got {Path.cwd()}")


def planner():
    return runpy.run_path(str(Path(__file__).with_name("gpu-test-shards.py")))


def archives(plan):
    """The archives of a plan and one shard that uses each. The render shards share one."""
    return {"render" if shard.startswith("render-") else shard: shard for shard in reversed(planner()["shards"](plan))}


def shard_solution(plan, shard, target):
    # Every shard runs the Jolt canary, which can be a test root of one of them.
    planner()["cmd_build_solution"]([plan, shard, SOLUTION, target])
    if (Path.cwd() / CANARY).resolve() not in shard_projects(target):
        solution = ET.parse(target)
        ET.SubElement(solution.getroot(), "Project", Path=os.path.relpath(CANARY, target.parent))
        solution.write(target, encoding="unicode")


def shard_projects(target):
    return [(target.parent / item.attrib["Path"]).resolve() for item in ET.parse(target).iter("Project")]


def output_directories(projects):
    for project in projects:
        directory = project.parent / OUTPUT
        override = ET.parse(project).findtext(".//AssemblyName")
        if not (directory / f"{override or project.stem}.dll").is_file():
            raise ValueError(f"Missing Release test output for {project}")
        yield directory.relative_to(Path.cwd())


def archive(archive_path, projects):
    directories = list(output_directories(projects))
    exclude = {str(rid.relative_to(Path.cwd())) for directory in directories
               for rid in (Path.cwd() / directory / "runtimes").glob("*") if rid.name not in PORTABLE_RIDS}
    with subprocess.Popen(["tar", "-cf", "-", *(f"--exclude={entry}" for entry in sorted(exclude)),
                           *directories], stdout=subprocess.PIPE) as tar:
        assert tar.stdout is not None
        compressed = subprocess.run(["zstd", "-T2", "--long=27", "-o", archive_path], stdin=tar.stdout)
        tar.stdout.close()
        if tar.wait() or compressed.returncode:
            raise ValueError(f"Could not archive {archive_path}")


def build(plan, destination):
    require_workspace()
    tree = subprocess.check_output(["git", "rev-parse", "HEAD^{tree}"])
    destination.mkdir(parents=True, exist_ok=True)
    Path("local-feed").mkdir(exist_ok=True)
    results = Path("TestResults")
    results.mkdir(exist_ok=True)
    parts = {}
    for name, shard in archives(plan).items():
        target = results / f"metal-{name}.slnx"
        shard_solution(plan, shard, target)
        parts[name] = shard_projects(target)
    target = results / "gpu-build.slnx"
    solution = ET.Element("Solution")
    for project in sorted(set().union(*parts.values())):
        ET.SubElement(solution, "Project", Path=os.path.relpath(project, target.parent))
    ET.ElementTree(solution).write(target, encoding="unicode")
    subprocess.run(["sh", "scripts/build-release-tests.sh", target, "-p:UseAppHost=false"], check=True)
    for name, projects in parts.items():
        archive(destination / f"{name}.tar.zst", projects)
    (destination / "tree.txt").write_bytes(tree)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("workspace")
    commands.add_parser("check-workspace")
    prepare = commands.add_parser("solution")
    prepare.add_argument("plan")
    prepare.add_argument("shard")
    prepare.add_argument("target", type=Path)
    pack = commands.add_parser("build")
    pack.add_argument("plan")
    pack.add_argument("destination", type=Path)
    args = parser.parse_args()
    try:
        if args.command == "workspace":
            print(MAC_WORKSPACE)
        elif args.command == "check-workspace":
            require_workspace()
        elif args.command == "solution":
            shard_solution(args.plan, args.shard, args.target)
        else:
            build(args.plan, args.destination)
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"{error}\n")


if __name__ == "__main__":
    main()
