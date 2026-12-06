#!/usr/bin/env python3
import argparse
import json
from pathlib import Path
import subprocess
import sys
from xml.etree import ElementTree as ET


ROOT = Path(__file__).resolve().parents[1]
COMPILER_FAMILIES = ("veldrid", "silk.net.shaderc", "silk.net.spirv", "khaozengine.shaderbuild",
                     "shaderc", "spirv-cross", "spirv.cross", "glslang", "slangc")
NATIVE_COMPILERS = ("libshaderc", "libspirv-cross", "libslang-compiler", "libglslang")
SHADER_TARGETS = Path("build/KhaozEngine.Shaders.targets")
SHADER_TOOL_TESTS = Path("tools/KhaozEngine.ShaderBuild.Tests/KhaozEngine.ShaderBuild.Tests.csproj")
BUILD_ONLY = {"ReferenceOutputAssembly": "false", "PrivateAssets": "all",
              "Private": "false", "OutputItemType": "KhaozShaderBuildTool"}


def is_compiler(name):
    name = name.lower()
    return any(name == family or name.startswith(family + ".") for family in COMPILER_FAMILIES)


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
                if file.startswith(("lib/", "ref/", "runtimes/")):
                    asset = Path(file).name.lower()
                    if is_compiler(asset) or asset.startswith(NATIVE_COMPILERS):
                        yield f"{project.attrib['Path']}: {library} carries {file}"


def main():
    parser = argparse.ArgumentParser(description="Reject shader compiler dependencies in the runtime package graph.")
    parser.add_argument("--solution", type=Path, help="Also check the NuGet closure of each restored solution root.")
    args = parser.parse_args()
    offenders = list(declared_edges())
    if args.solution:
        offenders.extend(restored_packages(args.solution))
    if offenders:
        print("\n".join(offenders), file=sys.stderr)
        return 1
    print("Shader compiler package graph is clean.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
