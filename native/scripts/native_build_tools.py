"""Install recipe tools only after checking their release archive hashes."""

import hashlib
from http.client import HTTPException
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
        # A body that breaks off is an HTTPException and no OSError.
        except (OSError, HTTPException) as error:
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
        verify_version(path, expected[name])
    if "ccache" in specifications:
        try:
            tools["ccache"] = install_ccache(specifications["ccache"], destination / "ccache", archive_cache, extension)
        except (OSError, HTTPException, ValueError, subprocess.CalledProcessError) as error:
            # A Windows build goes on without it. The others compile through it, also when they reuse nothing.
            if rid != "win-x64":
                raise
            print(f"::warning::ccache could not be installed: {error}", file=sys.stderr)
    return tools


def install_ccache(specification, destination, archive_cache, extension):
    program = command(install_tool(specification, destination, archive_cache), "ccache", extension)
    verify_version(program, f"ccache version {specification['version']}")
    return program


def verify_version(path, expected):
    version, _, _ = subprocess.check_output([path, "--version"], text=True).partition("\n")
    if version != expected:
        raise ValueError(f"{path} reported {version}, expected {expected}")


def install_worldmath_llvm(specification, destination, archive_cache=None):
    destination.mkdir()
    if archive_cache is not None:
        archive_cache.mkdir(parents=True, exist_ok=True)
    clang_bin = install_tool(specification, destination, archive_cache)
    clang = command(clang_bin, "clang-cl", ".exe")
    builtins = clang_bin.parent / specification["builtins"]
    if any(not path.is_file() or not path.resolve().is_relative_to(destination.resolve())
           for path in (clang, builtins)):
        raise ValueError("The verified LLVM installation is missing clang-cl or its static builtins")
    version, _, _ = subprocess.check_output([clang, "--version"], text=True).partition("\n")
    release = re.escape(specification["version"])
    if not re.fullmatch(rf"clang version {release}(?: \(.*\))?", version):
        raise ValueError(f"{clang} reported {version}, expected clang version {specification['version']}")
    return clang, builtins
