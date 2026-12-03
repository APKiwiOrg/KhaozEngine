"""Inspect the load-command table of a shipping arm64 Mach-O dylib."""

import mmap
from pathlib import Path
import struct

from native_binary_identity import macho_identity

HEADER_SIZE = 32
LOAD_HEADER = struct.Struct("<II")
DYLIB_COMMAND_SIZE = 24
BUILD_COMMAND_SIZE = 24
BUILD_TOOL_SIZE = 8
LC_REQ_DYLD = 0x80000000

LC_LOAD_DYLIB = 0x0C
LC_ID_DYLIB = 0x0D
LC_LOAD_WEAK_DYLIB = 0x18 | LC_REQ_DYLD
LC_REEXPORT_DYLIB = 0x1F | LC_REQ_DYLD
LC_LAZY_LOAD_DYLIB = 0x20
LC_LOAD_UPWARD_DYLIB = 0x23 | LC_REQ_DYLD
LC_BUILD_VERSION = 0x32

DYLIB_LOADS = {LC_LOAD_DYLIB, LC_LOAD_WEAK_DYLIB, LC_REEXPORT_DYLIB,
               LC_LAZY_LOAD_DYLIB, LC_LOAD_UPWARD_DYLIB}
METADATA_COMMANDS = {
    0x02,  # LC_SYMTAB
    0x0B,  # LC_DYSYMTAB
    0x19,  # LC_SEGMENT_64
    0x1B,  # LC_UUID
    0x1D,  # LC_CODE_SIGNATURE
    0x1E,  # LC_SEGMENT_SPLIT_INFO
    0x22, 0x22 | LC_REQ_DYLD,  # LC_DYLD_INFO and LC_DYLD_INFO_ONLY
    0x26,  # LC_FUNCTION_STARTS
    0x29,  # LC_DATA_IN_CODE
    0x2A,  # LC_SOURCE_VERSION
    0x2B,  # LC_DYLIB_CODE_SIGN_DRS
    0x33 | LC_REQ_DYLD,  # LC_DYLD_EXPORTS_TRIE
    0x34 | LC_REQ_DYLD,  # LC_DYLD_CHAINED_FIXUPS
}


def commands(image):
    if macho_identity(image[:HEADER_SIZE]) != "osx-arm64":
        raise ValueError("Expected a little-endian arm64 Mach-O dylib")

    count, table_size = struct.unpack_from("<II", image, 16)
    cursor = HEADER_SIZE
    table_end = cursor + table_size
    if table_end > len(image) or count > table_size // LOAD_HEADER.size:
        raise ValueError("Invalid Mach-O load-command table bounds")

    for _ in range(count):
        if table_end - cursor < LOAD_HEADER.size:
            raise ValueError("Incomplete Mach-O load-command header")
        command, size = LOAD_HEADER.unpack_from(image, cursor)
        if size < LOAD_HEADER.size or size % 8 != 0 or size > table_end - cursor:
            raise ValueError(f"Invalid Mach-O load-command size for {command:#x}")
        yield command, cursor, size
        cursor += size
    if cursor != table_end:
        raise ValueError("The Mach-O load-command count and table size disagree")


def dylib_name(image, start, size):
    if size < DYLIB_COMMAND_SIZE:
        raise ValueError("Incomplete Mach-O dylib command")
    offset, = struct.unpack_from("<I", image, start + LOAD_HEADER.size)
    if not DYLIB_COMMAND_SIZE <= offset < size:
        raise ValueError("Invalid Mach-O dylib name offset")
    name_start = start + offset
    name_end = image.find(b"\0", name_start, start + size)
    if name_end <= name_start:
        raise ValueError("The Mach-O dylib name or terminator lies outside its command")
    return image[name_start:name_end].decode("utf-8")


def build_version(image, start, size):
    if size < BUILD_COMMAND_SIZE:
        raise ValueError("Incomplete Mach-O build-version command")
    platform, minimum, _, tool_count = struct.unpack_from("<4I", image, start + LOAD_HEADER.size)
    if size != BUILD_COMMAND_SIZE + tool_count * BUILD_TOOL_SIZE:
        raise ValueError("The Mach-O build-version command size does not match its tool table")
    return platform, minimum


def macos(library):
    dependencies = []
    builds = []
    with Path(library).open("rb") as stream, mmap.mmap(stream.fileno(), 0, access=mmap.ACCESS_READ) as image:
        for command, start, size in commands(image):
            if command in DYLIB_LOADS or command == LC_ID_DYLIB:
                name = dylib_name(image, start, size)
                if command in DYLIB_LOADS:
                    dependencies.append(name)
            elif command == LC_BUILD_VERSION:
                builds.append(build_version(image, start, size))
            elif command not in METADATA_COMMANDS:
                raise ValueError(f"Unexpected Mach-O load command: {command:#x}")

    if builds != [(1, 15 << 16)]:
        raise ValueError(f"Expected one macOS 15.0 build-version command, got {builds}")
    required = {"/usr/lib/libc++.1.dylib", "/usr/lib/libSystem.B.dylib"}
    if not required <= set(dependencies) or any(
            not dependency.startswith(("/usr/lib/", "/System/")) for dependency in dependencies):
        raise ValueError(f"Expected system libc++, libSystem and system dependencies, got {dependencies}")
    return {"dependencies": dependencies, "minimum_os": "15.0"}
