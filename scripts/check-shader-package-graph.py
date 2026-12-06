#!/usr/bin/env python3
import argparse
import json
from pathlib import Path
import re
import subprocess
import sys
from xml.etree import ElementTree as ET
from zipfile import BadZipFile, ZipFile


ROOT = Path(__file__).resolve().parents[1]
COMPILER_FAMILIES = ("veldrid", "silk.net.shaderc", "silk.net.spirv", "khaozengine.shaderbuild",
                     "shaderc", "spirv-cross", "spirv.cross", "glslang", "slangc")
NATIVE_COMPILERS = ("shaderc", "spirv-cross", "spirv_cross", "slang", "glslang", "glslangvalidator",
                    "glslc", "slangc", "veldrid-spirv")
LIBRARY_EXTENSION = re.compile(r"\.(?:dll|exe|dylib|so(?:\.\d+)*|a|lib)$")
SHADER_TARGETS = Path("build/KhaozEngine.Shaders.targets")
SHADER_TOOL_TESTS = Path("tools/KhaozEngine.ShaderBuild.Tests/KhaozEngine.ShaderBuild.Tests.csproj")
BUILD_ONLY = {"ReferenceOutputAssembly": "false", "PrivateAssets": "all",
              "Private": "false", "OutputItemType": "KhaozShaderBuildTool"}


def is_compiler(name):
    name = name.lower()
    return any(name == family or name.startswith(family + ".") for family in COMPILER_FAMILIES)


def is_compiler_payload(file):
    asset = file.replace("\\", "/").rsplit("/", 1)[-1].lower()
    if asset in ("slangc", "glslc", "glslangvalidator", "spirv-cross"):
        return True
    extension = LIBRARY_EXTENSION.search(asset)
    if not extension:
        return False
    stem = asset[:extension.start()].removeprefix("lib")
    return is_compiler(asset) or any(stem == family or stem.startswith((family + ".", family + "-", family + "_"))
                                     for family in NATIVE_COMPILERS)


def declared_edges():
    tracked = subprocess.check_output(
        ["git", "ls-files", "-z", "--", "*.csproj", "*.props", "*.targets"], cwd=ROOT)
    for path in map(Path, filter(None, tracked.decode().split("\0"))):
        if not (ROOT / path).is_file():
            continue
        for item in ET.parse(ROOT / path).iter():
            kind = item.tag.rsplit("}", 1)[-1]
            if kind not in {"Reference", "ProjectReference", "PackageReference", "PackageVersion", "GlobalPackageReference"}:
                continue
            for value in (item.get("Include", "") + ";" + item.get("Update", "")).split(";"):
                include = value.strip()
                name = include.replace("\\", "/").rsplit("/", 1)[-1].split(",", 1)[0]
                if name == "$(KhaozShaderBuildProject)" or is_compiler(name):
                    if kind == "ProjectReference" and permits_tool_project(path, item, include):
                        continue
                    yield f"{path}: {kind} {include}"


def permits_tool_project(path, item, include):
    if path == SHADER_TOOL_TESTS and include == "../KhaozEngine.ShaderBuild/KhaozEngine.ShaderBuild.csproj":
        return True
    return (path == SHADER_TARGETS and include == "$(KhaozShaderBuildProject)"
            and all(item.get(key, item.findtext(key)) == value for key, value in BUILD_ONLY.items()))


def restored_packages(solution):
    for project in ET.parse(solution).iter("Project"):
        assets = solution.parent / Path(project.attrib["Path"]).parent / "obj/project.assets.json"
        libraries = json.loads(assets.read_text())["libraries"]
        for library, record in libraries.items():
            if record["type"] != "package":
                continue
            if is_compiler(library.split("/", 1)[0]):
                yield f"{project.attrib['Path']}: restores {library}"
            for file in record.get("files", []):
                if file.startswith(("lib/", "ref/", "runtimes/")) and is_compiler_payload(file):
                    yield f"{project.attrib['Path']}: {library} carries {file}"


def packed_payloads(output):
    packages = sorted(output.glob("*.nupkg"))
    if not packages:
        yield f"{output}: no nupkg archives to check"
    for path in packages:
        try:
            with ZipFile(path) as archive:
                for asset in archive.namelist():
                    if is_compiler_payload(asset):
                        yield f"{path.name}: carries shader compiler payload {asset}"
        except (BadZipFile, OSError) as error:
            yield f"{path.name}: cannot inspect archive: {error}"


def main():
    parser = argparse.ArgumentParser(description="Reject shader compiler dependencies in the runtime package graph.")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--solution", type=Path, help="Also check the NuGet closure of each restored solution root.")
    mode.add_argument("--packed-output", type=Path, help="Check the files in the produced nupkg archives.")
    args = parser.parse_args()
    offenders = list(packed_payloads(args.packed_output) if args.packed_output else declared_edges())
    if args.solution:
        offenders.extend(restored_packages(args.solution))
    if offenders:
        print("\n".join(offenders), file=sys.stderr)
        return 1
    print("Shader compiler package payloads are clean." if args.packed_output else "Shader compiler package graph is clean.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
