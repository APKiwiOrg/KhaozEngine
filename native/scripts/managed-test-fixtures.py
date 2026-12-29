#!/usr/bin/env python3
"""Transfer the native build inputs of the registered managed tests."""

import argparse
from pathlib import Path
import tarfile

from native_stage import LIBRARIES

FIXTURES = (
    "khaoz_native_abi_layout_fixture",
    "khaoz_native_audio_fixture",
    "khaoz_native_diagnostics_fixture",
    "khaoz_native_missing_abi_fixture",
    "khaoz_native_missing_export_fixture",
    "khaoz_native_platform_fixture",
    "khaoz_native_platform_partial_fixture",
    "khaoz_native_stale_abi_fixture",
    "khaoz_native_world_partial_fixture",
)


def fixture_names(rid):
    prefix, _, suffix = LIBRARIES[rid].partition("khaoz_native")
    executable_suffix = ".exe" if rid.startswith("win-") else ""
    return ("CMakeCache.txt", *(f"{prefix}{stem}{suffix}" for stem in FIXTURES),
            f"khaoz_native_tiles_ordinal_fixture{executable_suffix}")


def pack(rid, folder, archive):
    names = fixture_names(rid)
    for name in names:
        path = folder / name
        if not path.is_file() or path.is_symlink():
            raise ValueError(f"Expected a regular managed test fixture: {path}")
    with tarfile.open(archive, "w") as bundle:
        for name in names:
            bundle.add(folder / name, arcname=name)


def unpack(rid, folder, archive):
    with tarfile.open(archive, "r:") as bundle:
        members = bundle.getmembers()
        if sorted(member.name for member in members) != sorted(fixture_names(rid)) or not all(
                member.isfile() for member in members):
            raise ValueError(f"Unexpected managed test fixtures in {archive}")
        folder.mkdir()
        bundle.extractall(folder, members, filter="data")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("operation", choices=("pack", "unpack"))
    parser.add_argument("rid", choices=LIBRARIES)
    parser.add_argument("folder", type=Path)
    parser.add_argument("archive", type=Path)
    args = parser.parse_args()
    try:
        operation = pack if args.operation == "pack" else unpack
        operation(args.rid, args.folder, args.archive)
    except (OSError, ValueError, tarfile.TarError) as error:
        parser.exit(1, f"Managed native fixtures refused: {error}\n")


if __name__ == "__main__":
    main()
