#!/usr/bin/env python3
"""Install exact shipping build tools from the native build recipe."""

import argparse
import hashlib
from pathlib import Path
import re
import shutil
import stat
import subprocess
import sys
import tarfile
from tempfile import TemporaryDirectory
from time import sleep
from urllib.error import HTTPError
from urllib.parse import urlsplit
from urllib.request import urlopen
from zipfile import ZipFile

from native_build_recipe import read_recipe


def download(url, archive):
    retry_delays = (5, 15, 45)
    attempts = len(retry_delays) + 1
    for attempt in range(1, attempts + 1):
        source_url = url
        try:
            with urlopen(url, timeout=45) as source, archive.open("wb") as output:
                source_url = source.geturl()
                shutil.copyfileobj(source, output)
            return
        except OSError as error:
            if isinstance(error, HTTPError):
                host = urlsplit(error.url).hostname
                failure = f"HTTP {error.code}"
                error.close()
            else:
                host = urlsplit(source_url).hostname
                failure = type(error).__name__
            print(f"Download attempt {attempt}/{attempts} from {host} failed ({failure})", file=sys.stderr)
            if attempt == attempts:
                raise
            sleep(retry_delays[attempt - 1])


def extract_verified_archive(archive, expected, destination):
    with archive.open("rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest() != expected:
            return False
        stream.seek(0)
        if archive.suffix == ".zip":
            with ZipFile(stream) as zip_archive:
                zip_archive.extractall(destination)
        else:
            with tarfile.open(fileobj=stream, mode="r:*") as tar_archive:
                tar_archive.extractall(destination, filter="data")
    return True


def install_tool(specification, destination, archive_cache):
    url = specification["url"]
    filename = Path(urlsplit(url).path).name
    expected = specification["sha256"]
    bin_directory = destination / specification["bin"]
    cached = archive_cache / filename if archive_cache is not None else None
    if cached is not None and cached.is_file() and extract_verified_archive(cached, expected, destination):
        return bin_directory
    with TemporaryDirectory(dir=archive_cache) as scratch:
        archive = Path(scratch) / filename
        download(url, archive)
        if not extract_verified_archive(archive, expected, destination):
            raise ValueError(f"SHA-256 mismatch for {filename}")
        if cached is not None:
            archive.replace(cached)
    return bin_directory


def command(directory, name, extension):
    program = directory / (name + extension)
    if extension == "":
        program.chmod(program.stat().st_mode | stat.S_IXUSR)
    return program


def install(recipe, rid, destination, *, archive_cache=None):
    target = recipe["shipping"][rid]
    specifications = target["build_tools"]
    toolchain = target["toolchain"]
    extension = ".exe" if rid == "win-x64" else ""
    destination = destination.absolute()
    destination.mkdir(parents=True)
    if archive_cache is not None:
        archive_cache.mkdir(parents=True, exist_ok=True)
    cmake_bin = install_tool(specifications["cmake"], destination / "cmake", archive_cache)
    ninja_bin = install_tool(specifications["ninja"], destination / "ninja", archive_cache)
    tools = {"cmake": command(cmake_bin, "cmake", extension), "ctest": command(cmake_bin, "ctest", extension),
             "ninja": command(ninja_bin, "ninja", extension)}
    expected = {"cmake": f"cmake version {toolchain['cmake_version']}",
                "ctest": f"ctest version {toolchain['cmake_version']}", "ninja": toolchain["generator_version"]}
    for name, path in tools.items():
        version, _, _ = subprocess.check_output([path, "--version"], text=True).partition("\n")
        if version != expected[name]:
            raise ValueError(f"{path} reported {version}, expected {expected[name]}")
    if "clang-cl" in specifications:
        specification = specifications["clang-cl"]
        clang_bin = install_tool(specification, destination / "llvm", archive_cache)
        clang = command(clang_bin, "clang-cl", extension)
        version = subprocess.check_output([clang, "--version"], text=True).splitlines()[0]
        release = re.escape(specification["version"])
        if not re.fullmatch(rf"clang version {release}(?: \(.*\))?", version):
            raise ValueError(f"{clang} reported {version}, expected clang version {specification['version']}")
        tools["clang-cl"] = clang
    return tools


def main():
    recipe = read_recipe()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rid", choices=recipe["shipping"])
    parser.add_argument("destination", type=Path)
    parser.add_argument("--archive-cache", type=Path)
    parser.add_argument("--github-path", type=Path)
    args = parser.parse_args()
    try:
        tools = install(recipe, args.rid, args.destination, archive_cache=args.archive_cache)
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
