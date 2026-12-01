#!/usr/bin/env python3
"""Install exact CMake and Ninja executables from the native build recipe."""

import argparse
import hashlib
from pathlib import Path
import shutil
import stat
import subprocess
import sys
import tarfile
from tempfile import TemporaryDirectory
from urllib.parse import urlsplit
from urllib.request import urlopen
from zipfile import ZipFile

from native_build_recipe import read_recipe


def download(url, archive):
    for attempt in range(4):
        try:
            with urlopen(url, timeout=45) as source, archive.open("wb") as output:
                shutil.copyfileobj(source, output)
            return
        except OSError:
            if attempt == 3:
                raise


def install_tool(specification, destination):
    url = specification["url"]
    filename = Path(urlsplit(url).path).name
    with TemporaryDirectory() as scratch:
        archive = Path(scratch) / filename
        download(url, archive)
        with archive.open("rb") as stream:
            digest = hashlib.file_digest(stream, "sha256").hexdigest()
        if digest != specification["sha256"]:
            raise ValueError(f"SHA-256 mismatch for {filename}")
        if filename.endswith(".zip"):
            with ZipFile(archive) as zip_archive:
                zip_archive.extractall(destination)
        else:
            with tarfile.open(archive, "r:gz") as tar_archive:
                tar_archive.extractall(destination, filter="data")
    return destination / specification["bin"]


def command(directory, name, extension):
    program = directory / (name + extension)
    if extension == "":
        program.chmod(program.stat().st_mode | stat.S_IXUSR)
    return program


def install(recipe, rid, destination):
    target = recipe["shipping"][rid]
    specifications = target["build_tools"]
    toolchain = target["toolchain"]
    extension = ".exe" if rid == "win-x64" else ""
    destination = destination.absolute()
    destination.mkdir(parents=True)
    cmake_bin = install_tool(specifications["cmake"], destination / "cmake")
    ninja_bin = install_tool(specifications["ninja"], destination / "ninja")
    tools = {"cmake": command(cmake_bin, "cmake", extension), "ctest": command(cmake_bin, "ctest", extension),
             "ninja": command(ninja_bin, "ninja", extension)}
    expected = {"cmake": f"cmake version {toolchain['cmake_version']}",
                "ctest": f"ctest version {toolchain['cmake_version']}", "ninja": toolchain["generator_version"]}
    for name, path in tools.items():
        version, _, _ = subprocess.check_output([path, "--version"], text=True).partition("\n")
        if version != expected[name]:
            raise ValueError(f"{path} reported {version}, expected {expected[name]}")
    return tools


def main():
    recipe = read_recipe()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rid", choices=recipe["shipping"])
    parser.add_argument("destination", type=Path)
    parser.add_argument("--github-path", type=Path)
    args = parser.parse_args()
    try:
        tools = install(recipe, args.rid, args.destination)
        if args.github_path is not None:
            with args.github_path.open("a", encoding="utf-8") as stream:
                for directory in dict.fromkeys(path.parent for path in tools.values()):
                    print(directory, file=stream)
        for name, path in tools.items():
            print(f"{name}={path}")
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        sys.exit(f"Could not install native build tools: {error}")


if __name__ == "__main__":
    main()
