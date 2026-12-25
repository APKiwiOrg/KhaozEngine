"""Identities of compiled objects and linked products that a change of debug information alone leaves as they were."""

import functools
import hashlib
import os
import re
import struct

from .receipts import read_json, write_json
from .tree import GateError, digest, is_compiled

MACHO_64 = 0xfeedfacf
OBJECT = 1
LC_SYMTAB, LC_SEGMENT, LC_DATA_IN_CODE, LC_OPTIMIZATION_HINT, LC_BUILD_VERSION = 0x2, 0x19, 0x29, 0x2e, 0x32
SECTION = struct.Struct("<16s16sQQIIIIIIII")
SYMBOL = struct.Struct("<IBBHQ")
ZERO_FILL = {1, 12, 18}
# physics/checkpoint/CMakeLists.txt gives every configuration a random tag, so that no two builds share checkpoints.
CHECKPOINT_BUILD = re.compile(rb"[0-9a-f]{32}:[A-Z][a-z]+ [A-Z][a-z]{2} [ \d]\d \d{4} \d\d:\d\d:\d\d")
STATEMENT = re.compile(r"^build ((?:[^:$\n]|\$.)+): (\S+)([^\n]*)\n((?:  [^\n]*\n)*)", re.M)


def stamp(path):
    """What stat knows of a file, for files too many or too far away to read."""
    try:
        info = os.stat(path)
    except OSError:
        return None
    return [info.st_size, info.st_mtime_ns, info.st_ino]


def object_identity(path):
    """Hash the code, data, symbols and relocations of an object. Any other format counts by its bytes."""
    with open(path, "rb") as file:
        data = file.read()
    if len(data) < 32 or struct.unpack_from("<I", data)[0] != MACHO_64 or struct.unpack_from("<I", data, 12)[0] != OBJECT:
        return hashlib.sha256(data).hexdigest()
    sections, tables, symbols = [], [], None
    position = 32
    for _ in range(struct.unpack_from("<I", data, 16)[0]):
        command, size = struct.unpack_from("<II", data, position)
        if command == LC_SEGMENT:
            count = struct.unpack_from("<I", data, position + 64)[0]
            sections += [SECTION.unpack_from(data, position + 72 + number * SECTION.size) for number in range(count)]
        elif command == LC_SYMTAB:
            symbols = struct.unpack_from("<IIII", data, position + 8)
        elif command in (LC_DATA_IN_CODE, LC_OPTIMIZATION_HINT):
            start, length = struct.unpack_from("<II", data, position + 8)
            tables.append(data[start:start + length])
        elif command == LC_BUILD_VERSION:
            tables.append(data[position:position + size])
        position += size

    identity = hashlib.sha256(repr(tables).encode())
    for name, segment, _, size, offset, align, relocations, count, flags, *reserved in sections:
        if segment.startswith(b"__DWARF"):
            continue
        identity.update(repr((name, segment, size, align, flags, reserved)).encode())
        if flags & 0xff not in ZERO_FILL:
            identity.update(CHECKPOINT_BUILD.sub(b"", data[offset:offset + size]))
        identity.update(data[relocations:relocations + 8 * count])
    if symbols:
        start, count, names, _ = symbols
        for number in range(count):
            name, kind, section, description, value = SYMBOL.unpack_from(data, start + number * SYMBOL.size)
            if kind & 0xe0:
                continue
            # Debug sections stand between the others, so only the place within a section is the symbol's own.
            if kind & 0x0e == 0x0e and section:
                value -= sections[section - 1][2]
            text = data[names + name:data.index(b"\0", names + name)]
            identity.update(repr((text, kind, section, description, value)).encode())
    return identity.hexdigest()


class Products:
    """The identity of each linked product, from what the linker reads. Apple's linker orders stubs anew on every run."""

    def __init__(self, folder, cache):
        self.folder = folder
        self._cache = cache
        self._known = read_json(cache) or {}
        self._seen = {}

    @functools.cached_property
    def _statements(self):
        text = (self.folder / "build.ninja").read_text(encoding="utf-8")
        statements = {}
        for outputs, rule, inputs, variables in STATEMENT.findall(text):
            for output in _paths(outputs.partition(" | ")[0]):
                statements[output] = (rule, _paths(inputs.partition("||")[0].replace(" | ", " ")), variables)
        return statements

    @functools.lru_cache(maxsize=None)
    def identity(self, path):
        rule, inputs, variables = self._statements.get(path, ("", [], ""))
        if rule and "_COMPILER__" not in rule and rule != "CUSTOM_COMMAND":
            parts = [self.identity(name) for name in inputs if not is_compiled(name) and not name.endswith((".pch", ".hxx"))]
            return digest([rule, variables, parts])
        full = self.folder / path
        now = stamp(full)
        if now is None:
            if rule == "phony" or full.is_dir():
                return digest(path)
            raise GateError(f"{full} is missing. Finish the native build first")
        entry = self._known.get(path)
        if not entry or entry[0] != now:
            entry = [now, object_identity(full) if not full.is_dir() else digest(path)]
        self._seen[path] = entry
        return entry[1]

    def identities(self, paths):
        toolchain = self.folder / "stage-toolchain.txt"
        tools = toolchain.read_text(encoding="utf-8") if toolchain.exists() else ""
        found = {path: digest([tools, self.identity(path)]) for path in paths}
        if self._seen != self._known:
            write_json(self._cache, self._seen)
        return found


def _paths(text):
    """Split ninja's path list, in which a dollar escapes the next character."""
    return [re.sub(r"\$(.)", r"\1", path) for path in re.findall(r"(?:[^ $]|\$.)+", text)]
