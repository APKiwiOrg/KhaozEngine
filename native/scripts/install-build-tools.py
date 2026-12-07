#!/usr/bin/env python3
"""Install recipe CMake and Ninja for shipping builds."""

import argparse
from pathlib import Path
import subprocess
import sys

from native_build_recipe import read_recipe
from native_build_tools import install


def main():
    recipe = read_recipe()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rid", choices=recipe["shipping"])
    parser.add_argument("destination", type=Path)
    parser.add_argument("--archive-cache", type=Path)
    parser.add_argument("--github-path", type=Path)
    args = parser.parse_args()
    try:
        tools = install(recipe, args.rid, args.destination, archive_cache=args.archive_cache)
        if args.github_path is not None:
            with args.github_path.open("a", encoding="utf-8") as stream:
                for directory in dict.fromkeys(path.parent for path in tools.values()):
                    print(directory, file=stream)
        for name, path in tools.items():
            print(f"{name}={path}")
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        sys.exit(f"Could not install native build tools: {error}")


if __name__ == "__main__":
    main()
