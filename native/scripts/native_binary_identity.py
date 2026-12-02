"""Read the native library type and machine from PE, ELF and Mach-O headers."""

import struct


def elf_identity(header):
    if len(header) < 64 or not header.startswith(b"\x7fELF\x02\x01\x01"):
        return None
    kind, machine = struct.unpack_from("<HH", header, 16)
    if kind == 3:
        return {62: "linux-x64", 183: "linux-arm64"}.get(machine)
    return None


def macho_identity(header):
    if len(header) < 32:
        return None
    magic, machine, subtype, kind = struct.unpack_from("<IIII", header)
    if (magic, machine, subtype & 0x00ffffff, kind) == (0xfeedfacf, 0x0100000c, 0, 6):
        return "osx-arm64"
    return None


def pe_identity(stream, dos):
    if len(dos) < 64 or not dos.startswith(b"MZ"):
        return None
    offset, = struct.unpack_from("<I", dos, 60)
    if offset < len(dos):
        return None
    stream.seek(offset)
    pe = stream.read(26)
    if len(pe) != 26 or not pe.startswith(b"PE\x00\x00"):
        return None
    machine, = struct.unpack_from("<H", pe, 4)
    optional_size, flags, magic = struct.unpack_from("<HHH", pe, 20)
    if machine == 0x8664 and optional_size >= 2 and flags & 0x2000 and magic == 0x020b:
        return "win-x64"
    return None


def check_binary_identity(rid, path):
    with path.open("rb") as stream:
        header = stream.read(64)
        actual = elf_identity(header) or macho_identity(header) or pe_identity(stream, header)
    if actual != rid:
        raise ValueError(f"Expected a {rid} native library at {path}, found {actual or 'an unrecognized binary'}")
