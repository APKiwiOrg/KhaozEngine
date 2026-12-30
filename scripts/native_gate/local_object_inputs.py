#!/usr/bin/env python3
"""Stand in for the preprocessor output that ccache compares. ccache runs this as CCACHE_PREFIX_CPP."""

import hashlib
import os
from pathlib import Path
import re
import subprocess
import sys

# Variables the compiler reads that change an object without changing its command.
ENVIRONMENT = re.compile(r"(?:CCC|CLANG)_.*|CPATH|(?:C|CPLUS|OBJC|OBJCPLUS)_INCLUDE_PATH|SDKROOT|DEVELOPER_DIR|TOOLCHAINS"
                         r"|COMPILER_PATH|GCC_EXEC_PREFIX|MACOSX_DEPLOYMENT_TARGET|SOURCE_DATE_EPOCH|ZERO_AR_DATE|RC_DEBUG_OPTIONS")


def _compared(arguments, root):
    """The arguments without what differs between two worktrees or two runs for the same object."""
    words = iter(arguments)
    for word in words:
        if word == "-o":
            next(words, None)
        elif word.startswith("-ffile-prefix-map=") and root:
            yield word.replace(f"{root}/", "<root>/")
        else:
            yield word


def main(arguments):
    # An older ccache names a file for the output, a newer one reads it from stdout.
    output = Path(arguments[arguments.index("-o") + 1]) if "-o" in arguments else None
    # One pass of Clang gives every file it read as written, comments and unexpanded macros included.
    result = subprocess.run([*arguments, "-frewrite-includes"], stdout=subprocess.PIPE, check=True)
    text = output.read_bytes() if output else result.stdout
    # This one is the time of a file in one worktree, so ccache gives up and compiles without storing.
    if b"__TIMESTAMP__" in text:
        raise SystemExit("an object that uses __TIMESTAMP__ is not cached")
    digest = hashlib.sha256()
    for word in _compared(arguments, os.environ.get("KHAOZ_OBJECT_ROOT")):
        digest.update(os.fsencode(word) + b"\0")
    for name, value in sorted(os.environ.items()):
        if ENVIRONMENT.fullmatch(name):
            digest.update(os.fsencode(f"{name}={value}") + b"\0")
    digest.update(hashlib.sha256(text).digest())
    evidence = digest.hexdigest().encode("ascii") + b"\n"
    if output:
        output.write_bytes(evidence)
    else:
        sys.stdout.buffer.write(evidence)


if __name__ == "__main__":
    main(sys.argv[1:])
