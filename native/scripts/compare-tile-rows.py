#!/usr/bin/env python3
"""Name the first step, row and field where the channel rows of the two TileWorld trace drivers differ.

Run both drivers with KETT_ROWS set to one folder, then pass that folder."""

import argparse
import re
import struct
from itertools import zip_longest
from pathlib import Path

SIDES = ("managed", "native")
TABLE = re.compile(r"(?P<step>\d+)-(?P<table>[a-z]+)\.(?P<side>managed|native)\.tsv")


def find_tables(folder):
    """Map each step and table to the file of each side, in the order of the steps."""
    tables = {}
    for path in folder.iterdir():
        if match := TABLE.fullmatch(path.name):
            tables.setdefault((int(match["step"]), match["table"]), {})[match["side"]] = path
    return dict(sorted(tables.items()))


def spelled(value):
    if not value.startswith("0x"):
        return value
    return f"{value} ({struct.unpack('>f', bytes.fromhex(value[2:]))[0]!r})"


def first_difference(files):
    """Return the row number, its place and what differs there, or nothing when every row agrees."""
    with files["managed"].open(encoding="ascii") as managed, files["native"].open(encoding="ascii") as native:
        header, other = managed.readline(), native.readline()
        if header != other:
            return 0, "", f"managed columns {header.split()}, native columns {other.split()}"
        columns = header.rstrip("\n").split("\t")
        for number, pair in enumerate(zip_longest(managed, native), 1):
            if pair[0] == pair[1]:
                continue
            rows = [dict(zip(columns, line.rstrip("\n").split("\t"))) if line else None for line in pair]
            row = rows[0] or rows[1]
            place = " ".join(f"{name} {row[name]}" for name in ("answer", "x", "z", "ordinal") if name in row)
            if None in rows:
                return number, place, f"only the {'managed' if rows[0] else 'native'} side has this row"
            field = next(name for name in columns if rows[0].get(name) != rows[1].get(name))
            return number, place, f"{field}: " + ", ".join(
                f"{side} {spelled(values.get(field, 'nothing'))}" for side, values in zip(SIDES, rows))
    return None


def has_rows(path):
    with path.open(encoding="ascii") as lines:
        return len(list(zip(range(2), lines))) == 2


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    tables = find_tables(parser.parse_args().folder)
    if not tables:
        parser.error("the folder holds no channel rows")
    for (step, table), files in tables.items():
        if len(files) == len(SIDES) and (found := first_difference(files)):
            number, place, difference = found
            parser.exit(1, f"step {step}, {table} row {number} ({place}), {difference}\n")
    # A native driver stops at its first difference in any family, so a missing table is the weaker message. It also
    # writes no file for a table without rows, where the managed side leaves only the header.
    for (step, table), files in tables.items():
        if len(files) != len(SIDES) and has_rows(*files.values()):
            parser.exit(1, f"step {step}, {table}: only the {next(iter(files))} side wrote its rows\n")
    print(f"All rows of {len({step for step, _ in tables})} steps agree.")


if __name__ == "__main__":
    main()
