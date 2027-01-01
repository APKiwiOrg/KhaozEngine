#!/usr/bin/env python3
"""Run clang-tidy with our configuration, our own rules and a local header, and take the same arguments."""

import os
from pathlib import Path
import re
import subprocess
import sys

from lint_header import header_arguments

CONFIGURATION = Path(__file__).resolve().parents[1] / ".clang-tidy"
# clang-tidy still calls this switch experimental, and without it leaves our own rules out in silence.
OWN_RULES = "--experimental-custom-checks"
# A final gate lints with this option, because the header also brings names and macros that a source does not include.
WITHOUT_HEADER = "--without-header"
# To the rule a constructor is noexcept as well when the compiler found that out for a plain "= default".
WRITTEN = b"[custom-noexcept-takes-memory]"
DIAGNOSTIC = re.compile(rb"(?:(?P<file>\S.*?):(?P<line>\d+):(?P<column>\d+): )?(?:error|warning): ")
# A number stands here because of the quotes that part its digits.
NO_CODE = re.compile(r'''//[^\n]*|/\*.*?\*/|R"([^(\s]*)\(.*?\)\1"|\b\d[\w.']*|'(?:\\.|[^'\\])*'|"(?:\\.|[^"\\])*"''', re.S)
STEP = re.compile(r"\bnoexcept\b|[][(){};]")
UNCONDITIONAL = re.compile(r"noexcept(?:\s*\(\s*true\s*\)|(?!\s*\())")


def says_noexcept(source, line, column):
    """Tell whether the function or lambda that starts there is written noexcept, without a condition, and yes in doubt."""
    start = sum(map(len, source.splitlines(keepends=True)[:line - 1])) + column - 1
    # clang counts bytes, and this encoding reads every one of them.
    text = NO_CODE.sub(" ", source[start:].decode("latin-1"))
    # Below zero the start lies between the brackets of a macro.
    depth = 0
    for step in STEP.finditer(text):
        if depth <= 0 and step[0] == "noexcept":
            return bool(UNCONDITIONAL.match(text, step.start()))
        if depth <= 0 and step[0] in "{;":
            return False
        depth += {"(": 1, "[": 1, "{": 1, ")": -1, "]": -1, "}": -1}.get(step[0], 0)
    return True


def report(output):
    """Print what clang-tidy found, without the functions that are not written noexcept, and count the others of that rule."""
    shown, found = True, 0
    for row in output.splitlines(keepends=True):
        if hit := DIAGNOSTIC.match(row):
            written = row.rstrip().endswith(WRITTEN)
            shown = not written or says_noexcept(Path(os.fsdecode(hit["file"])).read_bytes(), int(hit["line"]), int(hit["column"]))
            found += written and shown
        if shown:
            sys.stdout.buffer.write(row)
    return found


def main():
    tidy = os.environ.get("CLANG_TIDY", "clang-tidy")
    arguments = [word for word in sys.argv[1:] if word != WITHOUT_HEADER]
    header = [] if WITHOUT_HEADER in sys.argv else header_arguments(arguments, tidy)
    command = [tidy, OWN_RULES, "-quiet", f"--config-file={CONFIGURATION}", *header, *arguments]
    result = subprocess.run(command, stdout=subprocess.PIPE)
    found = report(result.stdout)
    return result.returncode or int(found > 0)


if __name__ == "__main__":
    sys.exit(main())
