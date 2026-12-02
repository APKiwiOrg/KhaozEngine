"""Require canonical relative names before inspecting or extracting native archives."""

import ntpath
from urllib.parse import unquote


def canonical_entries(archive):
    entries = archive.infolist()
    for entry in entries:
        name = entry.orig_filename
        parts = name.removesuffix("/").split("/")
        windows_trims_name = name.endswith((" ", ".")) or any(
            part.endswith(".") and not part.endswith("..") for part in parts)
        if (windows_trims_name or entry.filename != name or unquote(name) != name or "\\" in name
                or ntpath.splitdrive(name)[0] or any(part in {"", ".", ".."} for part in parts)):
            raise ValueError(f"Noncanonical archive entry path: {name!r}")
    return entries
