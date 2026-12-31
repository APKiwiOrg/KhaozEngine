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
WRITTEN = "custom-noexcept-takes-memory"
DIAGNOSTIC = re.compile(r"(?P<file>.+?):(?P<line>\d+):(?P<column>\d+): (?:error|warning): .*\[(?P<check>[\w.-]+)[^\]]*\]$")
COMMENT = re.compile(r"//[^\n]*|/\*.*?\*/", re.S)
UNCONDITIONAL = re.compile(r"\bnoexcept\b(?!\s*\(\s*(?!true\s*\)))")


def says_noexcept(text, line, column):
    """Tell whether the function that starts there is written noexcept, without a condition."""
    start = sum(map(len, text.splitlines(keepends=True)[:line - 1])) + column - 1
    text = COMMENT.sub(lambda comment: " " * len(comment[0]), text)
    # A lambda starts at its specifiers.
    if text.startswith("noexcept", start):
        return bool(UNCONDITIONAL.match(text, start))
    call = re.compile(r"operator\s*\(\s*\)").search(text, start, text.index("(", start) + 1 + len("operator ( )"))
    end, depth = text.index("(", call.end() if call else start), 0
    while True:
        depth += {"(": 1, ")": -1}.get(text[end], 0)
        end += 1
        if depth == 0:
            break
    return bool(UNCONDITIONAL.search(re.split(r"[;{=]|(?<!:):(?!:)", text[end:], maxsplit=1)[0]))


def report(output):
    """Print what clang-tidy found, without the functions that are not written noexcept, and count the others of that rule."""
    shown, found = True, 0
    for row in output.splitlines():
        if hit := DIAGNOSTIC.match(row):
            shown = hit["check"] != WRITTEN
            if not shown and says_noexcept(Path(hit["file"]).read_text(encoding="utf-8"), int(hit["line"]), int(hit["column"])):
                shown, found = True, found + 1
        if shown:
            print(row)
    return found


def main():
    command = [os.environ.get("CLANG_TIDY", "clang-tidy"), OWN_RULES, "-quiet", f"--config-file={CONFIGURATION}", *sys.argv[1:]]
    result = subprocess.run(command, stdout=subprocess.PIPE, encoding="utf-8")
    found = report(result.stdout)
    return result.returncode or int(found > 0)


if __name__ == "__main__":
    sys.exit(main())
