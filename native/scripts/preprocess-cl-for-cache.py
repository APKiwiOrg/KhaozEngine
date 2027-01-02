#!/usr/bin/env python3
"""Add raw source and header evidence to what ccache 4.14 compares for MSVC."""

import hashlib
import os
import re
import subprocess
import sys

LINE_MARKER = re.compile(rb'#(?:line)? [0-9]+ "([^"\r\n]+)"')


def file_digests(text):
    """Each file that the line markers name, with its digest. An object holds a checksum of it, comments included."""
    names = dict.fromkeys(os.fsdecode(name.replace(rb"\\", b"\\")) for name in LINE_MARKER.findall(text))
    found = []
    for name in names:
        try:
            with open(name, "rb") as stream:
                found.append((name, hashlib.file_digest(stream, "sha256").digest()))
        except OSError:
            # A marker without a folder can stand for the command line.
            if os.path.dirname(name):
                raise
    if not found:
        raise ValueError("The preprocessor names no source file")
    return found


def main(arguments):
    result = subprocess.run(arguments, stdout=subprocess.PIPE)
    if result.returncode:
        return result.returncode
    digest = hashlib.sha256()
    for argument in arguments:
        digest.update(os.fsencode(argument) + b"\0")
    digest.update(hashlib.sha256(result.stdout).digest())
    for name, content in file_digests(result.stdout):
        digest.update(os.fsencode(name) + b"\0" + content)
    sys.stdout.buffer.write(result.stdout + b"\n" + digest.hexdigest().encode("ascii") + b"\n")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
