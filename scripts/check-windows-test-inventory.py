#!/usr/bin/env python3
"""Check that every managed test project has Windows coverage or a documented exception."""

from pathlib import Path
import runpy
import sys
from xml.etree.ElementTree import ParseError


def main():
    planner = runpy.run_path(str(Path(__file__).with_name('ci-product-build.py')))
    try:
        repository = planner['read_repository']()
        planner['audit_rules'](repository.manifest, repository.graph, False)
    except (KeyError, OSError, TypeError, ValueError, ParseError) as error:
        print(error, file=sys.stderr)
        return 1
    return 0


if __name__ == '__main__':
    sys.exit(main())
