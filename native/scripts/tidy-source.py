#!/usr/bin/env python3
"""Run clang-tidy with our configuration and our own rules, and take the same arguments."""

import os
from pathlib import Path
import re
import subprocess
import sys

CONFIGURATION = Path(__file__).resolve().parents[1] / ".clang-tidy"
# clang-tidy still calls this switch experimental, and without it leaves our own rules out in silence.
OWN_RULES = "--experimental-custom-checks"
# To the rule a constructor is noexcept as well when the compiler found that out for a plain "= default".
WRITTEN = b"[custom-noexcept-takes-memory]"
DIAGNOSTIC = re.compile(rb"(?:(?P<file>\S.*?):(?P<line>\d+):(?P<column>\d+): )?(?:error|warning): ")
# A number stands here because of the quotes that part its digits.
NO_CODE = re.compile(r'''//[^\n]*|/\*.*?\*/|R"([^(\s]*)\(.*?\)\1"|\b\d[\w.']*|'(?:\\.|[^'\\])*'|"(?:\\.|[^"\\])*"''', re.S)
UNCONDITIONAL = re.compile(r"\bnoexcept\b(?!\s*\(\s*(?!true\s*\)))")


def says_noexcept(source, line, column):
    """Tell whether the function that starts there is written noexcept, without a condition."""
    start = sum(map(len, source.splitlines(keepends=True)[:line - 1])) + column - 1
    # clang counts bytes, and this encoding reads every one of them.
    text = NO_CODE.sub(" ", source[start:].decode("latin-1"))
    # A lambda starts at its specifiers.
    if text.startswith("noexcept"):
        return bool(UNCONDITIONAL.match(text))
    call = re.compile(r"operator\s*\(\s*\)").search(text, 0, text.index("(") + 1 + len("operator ( )"))
    end, depth = text.index("(", call.end() if call else 0), 0
    while True:
        depth += {"(": 1, ")": -1}.get(text[end], 0)
        end += 1
        if depth == 0:
            break
    return bool(UNCONDITIONAL.search(re.split(r"[;{=]|(?<!:):(?!:)", text[end:], maxsplit=1)[0]))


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
    command = [os.environ.get("CLANG_TIDY", "clang-tidy"), OWN_RULES, "-quiet", f"--config-file={CONFIGURATION}", *sys.argv[1:]]
    result = subprocess.run(command, stdout=subprocess.PIPE)
    found = report(result.stdout)
    return result.returncode or int(found > 0)


if __name__ == "__main__":
    sys.exit(main())
