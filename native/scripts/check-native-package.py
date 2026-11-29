#!/usr/bin/env python3
"""Compare the nupkg against its validated stage and report its size."""

import argparse
import hashlib
from pathlib import Path
import sys
import xml.etree.ElementTree as ET
from zipfile import ZipFile

from native_notices import NOTICE_FILE
from native_stage import LIBRARIES, read_inventory


def check(package, stage, version):
    entries = read_inventory(stage)
    with ZipFile(package) as archive:
        native = {f"runtimes/{rid}/native/{library}": rid for rid, library in LIBRARIES.items()}
        actual = [name for name in archive.namelist() if name.startswith("runtimes/")]
        if sorted(actual) != sorted(native):
            raise ValueError(f"Unexpected native package assets: {actual}")

        managed = "lib/net10.0/KhaozEngine.Native.dll"
        nuspec = ET.fromstring(archive.read("KhaozEngine.Native.nuspec"))
        if (nuspec.findtext("./{*}metadata/{*}id") != "KhaozEngine.Native"
                or nuspec.findtext("./{*}metadata/{*}version") != version
                or nuspec.findtext("./{*}metadata/{*}readme") != "README.md"
                or nuspec.findall(".//{*}dependency")
                or managed not in archive.namelist()
                or "README.md" not in archive.namelist()):
            raise ValueError("The nuspec or managed payload does not match KhaozEngine.Native")
        if any(name.endswith((".pdb", ".debug")) or ".dSYM/" in name for name in archive.namelist()):
            raise ValueError("Debug symbols belong in the stage artifact")
        notices = [name for name in archive.namelist() if name.rsplit("/", 1)[-1] == NOTICE_FILE]
        if (notices != [NOTICE_FILE] or archive.read(NOTICE_FILE) != (stage / NOTICE_FILE).read_bytes()
                or "buildTransitive/KhaozEngine.Native.targets" not in archive.namelist()):
            raise ValueError("The package does not carry the staged notices and publish target")
        print("### KhaozEngine.Native")
        print()
        print(f"- Compressed package: {package.stat().st_size:,} bytes")
        print(f"- Extracted NuGet package contents: {sum(item.file_size for item in archive.infolist()):,} bytes")
        print(f"- Managed interop: {archive.getinfo(managed).file_size:,} bytes")
        print()
        print("| RID | Native bytes | Managed and native runtime bytes |")
        print("| --- | ---: | ---: |")
        for path, rid in native.items():
            data = archive.read(path)
            asset = entries[rid]["library"]
            if len(data) != asset["size"] or hashlib.sha256(data).hexdigest() != asset["sha256"]:
                raise ValueError(f"Packaged {rid} binary does not match the stage inventory")
            print(f"| {rid} | {len(data):,} | {len(data) + archive.getinfo(managed).file_size:,} |")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("package", type=Path)
    parser.add_argument("stage", type=Path)
    parser.add_argument("version")
    args = parser.parse_args()
    try:
        check(args.package, args.stage, args.version)
    except (OSError, ValueError, KeyError) as error:
        sys.exit(f"Native package refused: {error}")


if __name__ == "__main__":
    main()
