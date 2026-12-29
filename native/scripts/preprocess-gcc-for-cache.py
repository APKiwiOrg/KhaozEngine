#!/usr/bin/env python3
"""Add raw source and header evidence to ccache 4.14's preprocessor output."""

import hashlib
import os
from pathlib import Path
import re
import subprocess
import sys
from tempfile import TemporaryDirectory

DEPENDENCY_TOKEN = re.compile(rb"(?:\\[ #\\]|\$\$|[^ \\#$\t\r\n])+|[ \t\r\n]+")


def dependencies(path):
    rule = path.read_bytes().replace(b"\\\n", b" ")
    target, separator, prerequisites = rule.partition(b":")
    tokens = DEPENDENCY_TOKEN.findall(prerequisites)
    if not separator or target != b"khaoz_inputs" or b"".join(tokens) != prerequisites:
        raise ValueError("GCC dependency output contains an unsupported Make rule")
    paths = [Path(os.fsdecode(re.sub(rb"\\([ #\\])", rb"\1", token).replace(b"$$", b"$")))
             for token in tokens if not token.isspace()]
    if not paths:
        raise ValueError("GCC returned no source dependencies")
    return paths


def main(arguments):
    with TemporaryDirectory() as temporary:
        depfile = Path(temporary) / "inputs.d"
        # GCC -MD includes system headers as well as first-party inputs in the same preprocessing pass.
        result = subprocess.run([*arguments, "-MD", "-MF", str(depfile), "-MT", "khaoz_inputs"],
                                stdout=subprocess.PIPE, check=True)
        digest = hashlib.sha256()
        for argument in arguments:
            digest.update(os.fsencode(argument) + b"\0")
        digest.update(hashlib.sha256(result.stdout).digest())
        for path in dependencies(depfile):
            digest.update(os.fsencode(path) + b"\0")
            with path.open("rb") as stream:
                digest.update(hashlib.file_digest(stream, "sha256").digest())
        sys.stdout.buffer.write(result.stdout + b"\n" + digest.hexdigest().encode("ascii") + b"\n")


if __name__ == "__main__":
    main(sys.argv[1:])
