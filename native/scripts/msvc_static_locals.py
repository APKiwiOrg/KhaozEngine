"""Tell whether two objects of cl differ only in the order in which their debug data lists static variables."""

from bisect import bisect_right
from collections import Counter, defaultdict
from itertools import pairwise
import struct

X64 = b"\x64\x86"
TIME_STAMP = (4, 4)
FILE_HEADER = struct.Struct("<HHIIIHH")
SECTION_HEADER = struct.Struct("<8s6I2HI")
RELOCATION = struct.Struct("<IIH")
SYMBOL_SIZE = 18
MANY_RELOCATIONS = 0x01000000
SECTION, SECREL = 10, 11
RELOCATED_BYTES = {SECTION: 2, SECREL: 4}
DEBUG_SYMBOLS = 0xF1
# Each names a static variable inside a function and that function, through relocations alone. Their order is the behaviour
# of the compiler: of 613 objects that cl compiled twice from the same source, 3 listed them in another one.
# https://github.com/llvm/llvm-project/blob/main/llvm/include/llvm/DebugInfo/CodeView/CodeViewSymbols.def
S_STATICLOCAL = 0x1176
RECORD_SIZE = 16
RECORD_RELOCATIONS = [(4, SECREL), (8, SECREL), (12, SECTION), (14, SECTION)]


def debug_sections(contents):
    """The data of each .debug$S section, the place of its relocations and their number."""
    _, sections, _, symbols, symbol_count, optional, _ = FILE_HEADER.unpack_from(contents)
    parts, found = [(0, FILE_HEADER.size + optional + sections * SECTION_HEADER.size)], []
    if symbols:
        strings = symbols + symbol_count * SYMBOL_SIZE
        parts.append((symbols, strings + struct.unpack_from("<I", contents, strings)[0]))
    for index in range(sections):
        header = SECTION_HEADER.unpack_from(contents, FILE_HEADER.size + optional + index * SECTION_HEADER.size)
        name, _, _, size, data, relocations, _, count, _, flags = header
        if data:
            parts.append((data, data + size))
        if flags & MANY_RELOCATIONS and count == 0xFFFF:
            # The first entry then holds the number, itself included.
            count = RELOCATION.unpack_from(contents, relocations)[0] - 1
            parts.append((relocations, relocations + RELOCATION.size))
            relocations += RELOCATION.size
        if count:
            parts.append((relocations, relocations + count * RELOCATION.size))
        if name == b".debug$S":
            found.append((contents[data:data + size], relocations, count))
    # The relocations are left out of the comparison of bytes, so nothing else may lie in them.
    parts.sort()
    if any(start > end for start, end in parts) or parts[-1][1] > len(contents) or any(
            end > start for (_, end), (start, _) in pairwise(parts)):
        raise ValueError("The parts of the object do not lie one after the other")
    return found


def static_locals(data):
    """Where each record of a static variable begins."""
    found, block = [], 4
    while block < len(data):
        kind, size = struct.unpack_from("<II", data, block)
        record, end = block + 8, block + 8 + size
        if end > len(data):
            raise ValueError("A block of the debug data is not complete")
        while kind == DEBUG_SYMBOLS and record < end:
            length, symbol = struct.unpack_from("<HH", data, record)
            if length < 2 or record + 2 + length > end or symbol == S_STATICLOCAL and 2 + length != RECORD_SIZE:
                raise ValueError("A debug record has another size")
            if symbol == S_STATICLOCAL:
                found.append(record)
            record += 2 + length
        block = (end + 3) & ~3
    return found


def without(contents, places):
    rest = bytearray(contents)
    for place, size in places:
        rest[place:place + size] = bytes(size)
    return rest


def same_records(one, other, data, place, count):
    """Whether the relocations are equal once the records of static variables are compared as a set."""
    records = static_locals(data)
    places, named = defaultdict(list), (defaultdict(list), defaultdict(list))
    for index in range(count):
        (address, symbol, kind), (other_address, other_symbol, other_kind) = (
            RELOCATION.unpack_from(contents, place + index * RELOCATION.size) for contents in (one, other))
        if (address, kind) != (other_address, other_kind):
            return False
        following = bisect_right(records, address)
        record = following - 1
        if record >= 0 and address < records[record] + RECORD_SIZE:
            places[record].append((address - records[record], kind))
            for names, name in zip(named, (symbol, other_symbol)):
                names[record].append(name)
        elif symbol != other_symbol or following < len(records) and address + RELOCATED_BYTES.get(kind, 8) > records[following]:
            return False
    if any(places[record] != RECORD_RELOCATIONS for record in range(len(records))):
        return False
    sets = [Counter((data[start:start + RECORD_SIZE], tuple(names[record])) for record, start in enumerate(records))
            for names in named]
    return sets[0] == sets[1]


def only_reordered(one, other):
    if one[:2] != X64 or other[:2] != X64:
        return False
    try:
        sections = debug_sections(one)
        tables = [TIME_STAMP, *((place, count * RELOCATION.size) for _, place, count in sections)]
        # What is left holds the headers too, so both objects have the same sections with as many relocations.
        return (without(one, tables) == without(other, tables)
                and all(same_records(one, other, *section) for section in sections))
    except (struct.error, ValueError):
        return False
