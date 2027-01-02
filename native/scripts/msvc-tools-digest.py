#!/usr/bin/env python3
"""Say the digest of the Visual C++ tools that names their object store, or why no build can use one."""

import argparse
from pathlib import Path
import sys
from tempfile import TemporaryDirectory

from native_object_cache import QualifiedObjectCache
from native_source import NATIVE


def tools_digest(ccache):
    if not ccache:
        raise ValueError("The installed build tools hold no ccache")
    with TemporaryDirectory() as temporary:
        folder = Path(temporary)
        return QualifiedObjectCache(folder / "build", NATIVE, "win-x64", folder / "objects", ccache=ccache,
                                    compile_all=False).msvc.digest


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ccache", required=True)
    args = parser.parse_args()
    try:
        print(tools_digest(args.ccache))
    except Exception as error:  # Any doubt about the tools compiles everything.
        sys.exit(f"{type(error).__name__}: {error}")


if __name__ == "__main__":
    main()
