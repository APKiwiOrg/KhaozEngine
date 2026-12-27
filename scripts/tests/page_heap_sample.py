"""Write a dump as Windows leaves it, with the records of two page heap blocks and a secret in the block's memory."""

from pathlib import Path
import struct
import sys

SECRET = b"6574616c"
HEAP, STACKS = 0x1C4292B1000, 0x1C429100000
IN_USE = {"record": HEAP + 0x1068, "address": 0x1C4299DBFB0, "size": 72, "region": 0x1C4299DB000, "region_size": 0x2000,
          "flags": 0x20, "calls": (0x7FFFB6B49F2E, 0x7FF7B8261D43)}
RELEASED = {"record": HEAP + 0x10D0, "address": 0x25D875CBFB0, "size": 72, "region": 0x25D875CB000, "region_size": 0x2000,
            "flags": 0x04, "calls": (0x7FFFB6B4A1B3, 0x7FF7B8261DA3)}


def record(block, stack):
    return struct.pack("<32xQQQIIQ24xQ", block["address"], block["region"], block["region_size"], block["flags"], 0, block["size"], stack)


def dump(blocks):
    """The bytes of a full dump. Every piece of memory stands at its own address."""
    # The newest stack can end where the committed memory ends.
    heap, stacks = bytearray(0x3000), bytearray(0x200 * (len(blocks) - 1) + 16 + 8 * len(blocks[-1]["calls"]))
    for index, block in enumerate(blocks):
        place = 0x200 * index
        struct.pack_into(f"<14xH{len(block['calls'])}Q", stacks, place, len(block["calls"]), *block["calls"])
        at = block["record"] - HEAP
        heap[at:at + 104] = record(block, STACKS + place + block.get("stack_shift", 0))
    memory = [(STACKS, stacks), (HEAP, heap), (IN_USE["region"], SECRET * 512)]
    head = struct.pack("<4sIII16x", b"MDMP", 0xA793, 1, 32) + struct.pack("<III4x", 9, 0, 48)
    listed = b"".join(struct.pack("<QQ", start, len(content)) for start, content in memory)
    start = len(head) + 16 + len(listed)
    return head + struct.pack("<QQ", len(memory), start) + listed + b"".join(bytes(content) for _, content in memory)


if __name__ == "__main__":
    Path(sys.argv[1]).write_bytes(dump([IN_USE, RELEASED]))
