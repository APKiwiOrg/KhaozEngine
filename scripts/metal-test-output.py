#!/usr/bin/env python3
"""Compile and archive test assemblies for the hosted Mac checkout."""

import argparse
import os
from pathlib import Path
import runpy
import subprocess
import sys
import tarfile
import xml.etree.ElementTree as ET

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "native/scripts"))
from managed_test_output import test_assembly
from native_stage import LIBRARIES

MAC_WORKSPACE = Path("/Users/runner/work/KhaozEngine/KhaozEngine")
SOLUTION = Path("KhaozEngine.slnx")
CANARY = Path("KhaozEngine.Physics.Jolt.Tests/KhaozEngine.Physics.Jolt.Tests.csproj")
PORTABLE_RIDS = {"any", "base", "unix", "unix-arm64", "osx", "osx-arm64"}
NATIVE_MANAGED = "native-managed"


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
        yield test_assembly(project).parent.relative_to(Path.cwd())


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


def managed_driver():
    driver = Path(__file__).resolve().parents[1] / "native/scripts/run-managed-tests.py"
    return runpy.run_path(str(driver))


def managed_projects():
    root = Path.cwd()
    return [root / project for project in managed_driver()["managed_projects"](root)]


def list_managed_cases(projects):
    selected = managed_driver()["NATIVE_FILTER"]
    for project in projects:
        print(f"::group::Discovered native cases in {project.stem}", flush=True)
        subprocess.run(["dotnet", "vstest", str(test_assembly(project)), "/ListTests", f"/TestCaseFilter:{selected}"],
                       check=True, env={**os.environ, "KE_NATIVE_TESTS": "1"})
        print("::endgroup::", flush=True)


def checkout_tree():
    return subprocess.check_output(["git", "rev-parse", "HEAD^{tree}"])


def take_managed_output(source):
    require_workspace()
    if (source / "tree.txt").read_bytes() != checkout_tree():
        raise ValueError("The native managed test archive belongs to another checkout tree")
    assemblies = {test_assembly(project, required=False).relative_to(Path.cwd()) for project in managed_projects()}
    outputs = {assembly.parent for assembly in assemblies}
    missing = assemblies.copy()
    packed = source / f"{NATIVE_MANAGED}.tar.zst"
    packed_bytes = packed.stat().st_size
    with subprocess.Popen(["zstd", "--long=27", "-dc", packed], stdout=subprocess.PIPE) as decoder:
        with decoder.stdout, tarfile.open(fileobj=decoder.stdout, mode="r|") as bundle:
            for member in bundle:
                path = Path(member.name)
                if (path.is_absolute() or ".." in path.parts or not outputs.intersection((path, *path.parents))
                        or not (member.isfile() or member.isdir()) or path.name in LIBRARIES.values()):
                    raise ValueError(f"Unexpected entry in the native managed test archive: {member.name}")
                bundle.extract(member, filter="data")
                if member.isfile():
                    missing.discard(path)
            # tar ends at its end marker, so let zstd finish verifying the stream.
            while decoder.stdout.read(1024 * 1024):
                pass
        if decoder.wait():
            raise ValueError(f"Could not unpack {packed}")
    if missing:
        raise ValueError(f"Missing Release test output in the archive: {', '.join(map(str, sorted(missing)))}")
    print(f"Unpacked {packed_bytes} bytes of native managed test output for {len(assemblies)} projects", flush=True)


def build(plan, destination):
    require_workspace()
    tree = checkout_tree()
    destination.mkdir(parents=True, exist_ok=True)
    Path("local-feed").mkdir(exist_ok=True)
    results = Path("TestResults")
    results.mkdir(exist_ok=True)
    if plan == NATIVE_MANAGED:
        parts = {NATIVE_MANAGED: managed_projects()}
    else:
        parts = {}
        for name, shard in archives(plan).items():
            target = results / f"metal-{name}.slnx"
            shard_solution(plan, shard, target)
            parts[name] = shard_projects(target)
    target = results / ("native-managed-build.slnx" if plan == NATIVE_MANAGED else "gpu-build.slnx")
    solution = ET.Element("Solution")
    for project in sorted(set().union(*parts.values())):
        ET.SubElement(solution, "Project", Path=os.path.relpath(project, target.parent))
    ET.ElementTree(solution).write(target, encoding="unicode")
    subprocess.run(["sh", "scripts/build-release-tests.sh", target, "-p:UseAppHost=false"], check=True)
    if plan == NATIVE_MANAGED and os.environ.get("KE_LIST_PREBUILT_NATIVE_TESTS") == "true":
        list_managed_cases(parts[NATIVE_MANAGED])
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
    take = commands.add_parser("take-native-managed")
    take.add_argument("source", type=Path)
    args = parser.parse_args()
    try:
        if args.command == "workspace":
            print(MAC_WORKSPACE)
        elif args.command == "check-workspace":
            require_workspace()
        elif args.command == "solution":
            shard_solution(args.plan, args.shard, args.target)
        elif args.command == "take-native-managed":
            take_managed_output(args.source)
        else:
            build(args.plan, args.destination)
    except (OSError, ValueError, subprocess.CalledProcessError, tarfile.TarError, ET.ParseError) as error:
        parser.exit(1, f"{error}\n")


if __name__ == "__main__":
    main()
