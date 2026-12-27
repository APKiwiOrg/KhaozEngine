"""Find the heap block an address belongs to in the full dump of a Windows process that ran with page heap.

`!heap -p -a` of the debugger is meant for this, but prints nothing since version 10.0.22621.
https://github.com/microsoft/WinDbg-Feedback/issues/99
"""

from array import array
from bisect import bisect_right
import json
from pathlib import Path
import struct
import sys
from typing import NamedTuple

PAGE = 4096
MEMORY_64_LIST = 9
# The layouts of _DPH_HEAP_BLOCK and _RTL_STACK_TRACE_ENTRY in the public symbols of ntdll, in words from pVirtualBlock.
NODE, USER, REGION_SIZE, FLAGS, SIZE, STACK = -5, -1, 1, 2, 3, 7
KNOWN_FLAGS, RELEASED, IN_USE = 0x3F, 0x04, 0x20
STACK_ENTRY = struct.Struct("<14xH")
MOST_CALLS = 32


class Block(NamedTuple):
    record: int
    address: int
    size: int
    region: int
    region_size: int
    released: bool
    stack: int
    calls: tuple = ()


class Dump:
    """The memory in a minidump that was written with all of it."""

    def __init__(self, content):
        self.content, self.ranges = content, []
        signature, _, streams, directory = struct.unpack_from("<4sIII", content)
        if signature != b"MDMP":
            raise ValueError("this is no minidump")
        for index in range(streams):
            kind, _, place = struct.unpack_from("<III", content, directory + 12 * index)
            if kind == MEMORY_64_LIST:
                count, offset = struct.unpack_from("<QQ", content, place)
                for start, size in struct.iter_unpack("<QQ", content[place + 16:place + 16 + 16 * count]):
                    self.ranges.append((start, size, offset))
                    offset += size
        self.ranges.sort()

    def read(self, address, size):
        index = bisect_right(self.ranges, (address, 1 << 64, 0)) - 1
        if index < 0:
            return b""
        start, length, offset = self.ranges[index]
        return self.content[offset + address - start:offset + min(length, address - start + size)]

    def words(self):
        for start, size, offset in self.ranges:
            words = array("Q")
            words.frombytes(self.content[offset:offset + size - size % 8])
            yield start, words


def calls(dump, entry):
    """The return addresses that page heap kept for its last work on a block."""
    head = dump.read(entry, STACK_ENTRY.size)
    depth = STACK_ENTRY.unpack(head)[0] if len(head) == STACK_ENTRY.size else 0
    addresses = dump.read(entry + STACK_ENTRY.size, 8 * depth) if depth <= MOST_CALLS else b""
    whole = len(addresses) // 8
    return struct.unpack(f"<{whole}Q", addresses[:8 * whole])


def blocks(dump):
    """Every block of the page heap that is in use, or was released and not handed out again."""
    for start, words in dump.words():
        for at in range(-NODE, len(words) - STACK):
            region = words[at]
            if not region or region % PAGE:
                continue
            user, region_size, flags, size = words[at + USER], words[at + REGION_SIZE], words[at + FLAGS] & 0xFFFFFFFF, words[at + SIZE]
            if (not region_size or region_size % PAGE or flags & ~KNOWN_FLAGS or not flags & (RELEASED | IN_USE)
                    or not region <= user <= user + size <= region + region_size):
                continue
            yield Block(start + 8 * (at + NODE), user, size, region, region_size, not flags & IN_USE, words[at + STACK])


def find(dump, address):
    """The block of an address, and how many blocks page heap knew. The address may also be that of a block's record."""
    known = list(blocks(dump))
    held = [block._replace(calls=calls(dump, block.stack)) for block in known
            if address == block.record or block.region <= address < block.region + block.region_size]
    return max(held, key=lambda block: bool(block.calls), default=None), len(known)


def main():
    try:
        dump, address = Dump(Path(sys.argv[1]).read_bytes()), int(sys.argv[2], 16)
        block, known = find(dump, address)
    except (ValueError, struct.error) as error:
        sys.exit(f"The dump could not be read: {error}")
    print(json.dumps({"known": known, "mapped": bool(dump.read(address, 1)), "block": block and {
        "address": f"{block.address:016x}", "size": block.size, "released": block.released,
        "calls": [f"{call:x}" for call in block.calls]}}))


if __name__ == "__main__":
    main()
