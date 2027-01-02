#!/usr/bin/env python3
"""Refuse a program of a macOS build that holds the path of a checkout.

An object can come from a store that other checkouts filled. A path in it would lead a program to the files of the
checkout that compiled it, and a test would pass on those.
"""

import argparse
import mmap
import os
from pathlib import Path
import re
import struct
import subprocess

NATIVE = Path(__file__).resolve().parents[1]
MAGIC = b"\xcf\xfa\xed\xfe"
SEGMENT = 0x19
# The linker lists the objects of this folder there, and no program reads it.
LINK_DATA = b"__LINKEDIT"
SHOWN = 200


def programs(build):
    """Every program and library that a build linked."""
    for folder, folders, names in os.walk(build):
        folders[:] = [name for name in folders if name != "CMakeFiles"]
        for name in names:
            path = Path(folder, name)
            if not path.is_symlink() and (name.endswith(".dylib") or os.access(path, os.X_OK)):
                with open(path, "rb") as file:
                    if file.read(4) == MAGIC:
                        yield path


def loaded(data):
    """What a process has in its memory of a program: the sections of each segment but the link data."""
    count, = struct.unpack_from("<I", data, 16)
    offset = 32
    for _ in range(count):
        command, size = struct.unpack_from("<II", data, offset)
        if command == SEGMENT and data[offset + 8:offset + 24].rstrip(b"\0") != LINK_DATA:
            sections, = struct.unpack_from("<I", data, offset + 64)
            for index in range(sections):
                length, start = struct.unpack_from("<QI", data, offset + 72 + 80 * index + 40)
                if start:
                    yield start, start + length
        offset += size


def checkouts(native):
    """The folders that no program may name: the checkouts of this repository and the home folder."""
    listed = subprocess.run(["git", "worktree", "list", "--porcelain"], cwd=native, check=True, capture_output=True, text=True).stdout
    roots = {line.removeprefix("worktree ") for line in listed.splitlines() if line.startswith("worktree ")}
    return sorted({f"{folder.rstrip('/')}/".encode() for root in (*roots, str(native.parent), str(Path.home()))
                   for folder in (root, os.path.realpath(root))})


def named(path, folders):
    """The first path of a checkout that the program holds, or None."""
    with open(path, "rb") as file, mmap.mmap(file.fileno(), 0, access=mmap.ACCESS_READ) as data:
        for start, end in loaded(data):
            for folder in folders:
                if (found := data.find(folder, start, end)) >= 0:
                    return data[found:min(end, found + SHOWN)].partition(b"\0")[0].decode("utf-8", "replace")
    return None


def defined(build, native):
    """The definitions that name this checkout. In a program they can name another one, which may be gone by now."""
    commands = (build / "compile_commands.json").read_text(encoding="utf-8")
    return sorted(set(re.findall(rf'-D[^\s"\\]*[\s"\\]*{re.escape(str(native.parent))}/[^\s"\\]*', commands)))


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--build", type=Path, required=True)
    args = parser.parse_args()
    found, folders = sorted(programs(args.build)), checkouts(NATIVE)
    if not found:
        parser.exit(1, f"{args.build} has no program to look at, so this check says nothing\n")
    definitions = defined(args.build, NATIVE)
    for definition in definitions:
        print(f"a command has {definition}. Give the code that path when it runs")
    wrong = [(path, name) for path in found if (name := named(path, folders))]
    for path, name in wrong:
        print(f"{path.relative_to(args.build)} holds {name}. Give the code that path when it runs")
    print(f"{len(found)} programs looked at, {len(wrong)} with the path of a checkout")
    return 1 if wrong or definitions else 0


if __name__ == "__main__":
    raise SystemExit(main())
