#!/usr/bin/env python3
"""Audit effective FP environment access in native compile commands and sources."""

import argparse
import json
import re
from pathlib import Path

from compile_commands import compile_arguments, is_msvc_driver


NATIVE = Path(__file__).resolve().parent.parent
SCOPE_HEADER = NATIVE / "src/common/fp_scope.hpp"
FP_TESTS = {NATIVE / "tests" / test for test in ("test_physics_world.cpp", "test_fp_scope.cpp")}
FP_ENVIRONMENT_WRITERS = FP_TESTS | {SCOPE_HEADER, NATIVE / "tests/fp_test_environment.hpp"}
FIRST_PARTY_INCLUDE_ROOTS = (NATIVE / "src", NATIVE / "include", NATIVE / "tests")
INCLUDES_OR_COMMENTS = re.compile(
    r'^[ \t]*#[ \t]*include[ \t]*"(?P<operand>[^"\n]+)"|/\*.*?\*/|//[^\n]*'
    r"""|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'""",
    re.MULTILINE | re.DOTALL,
)
COMPILED_SUFFIXES = {".c", ".cc", ".cpp", ".cxx"}
ENVIRONMENT_HEADER = NATIVE / "src/physics/world/fp_environment.hpp"
SOURCE_SUFFIXES = {".c", ".cc", ".cpp", ".cxx", ".h", ".hh", ".hpp", ".hxx", ".inl", ".inc", ".ipp", ".tpp"}
FP_ACCESS_NAME = r"(?:STDC[ \t]+)?fenv_access\b"
FP_PRAGMA_OPERATOR = r'\b_Pragma[ \t]*\([ \t]*"[ \t]*'
COMMENTS_OR_LITERALS = re.compile(
    rf'(?P<fp_operator>{FP_PRAGMA_OPERATOR}{FP_ACCESS_NAME}[^"\n]*")'
    r'|/\*.*?\*/|//[^\n]*|"(?:\\.|[^"\\])*"|\'(?:\\.|[^\'\\])*\'',
    re.S | re.IGNORECASE,
)
FP_PRAGMA = re.compile(
    rf"(?:^[ \t]*#[ \t]*pragma[ \t]+|{FP_PRAGMA_OPERATOR}|\b__pragma[ \t]*\([ \t]*)"
    rf"{FP_ACCESS_NAME}(?:[ \t(]+(on|off|default)\b)?",
    re.MULTILINE | re.IGNORECASE,
)
FP_ENVIRONMENT_WRITE = re.compile(
    r"\b(?:fe(?:clear|disable|enable|hold|raise|set)except|feset(?:env|exceptflag|mode|round)"
    r"|feupdateenv|_mm_setcsr)\s*\("
)


def effective_fp_access(entry, header_enables_access, problems):
    compiler, *options = compile_arguments(entry)
    msvc = is_msvc_driver(compiler)
    enabled_by = None
    forced_environment = False
    directory = Path(entry["directory"])
    include_directories = []
    index = 0
    while index < len(options):
        option = options[index]
        lowered = option.lower()
        if lowered in {"/i", "-i", "/external:i", "-external:i"}:
            index += 1
            include = options[index] if index < len(options) else ""
        elif option.startswith(("/external:I", "-external:I")):
            include = option[len("/external:I"):]
        elif option.startswith(("/I", "-I")):
            include = option[2:]
        else:
            index += 1
            continue
        index += 1
        path = Path(include.replace("\\", "/"))
        include_directories.append(path if path.is_absolute() else directory / path)

    options = iter(options)
    for option in options:
        if option == "--":
            break
        if option == "-frounding-math" or option == "-ffp-model=strict":
            enabled_by = option
        elif option == "-fno-rounding-math" or option.startswith("-ffp-model="):
            enabled_by = None
        elif msvc:
            mode = option[1:].lower() if option.startswith(("/", "-")) else ""
            if mode == "fp:strict":
                enabled_by = option
            elif mode in {"fp:precise", "fp:fast"}:
                enabled_by = None
            elif option.startswith(("/FI", "-FI")):
                include = option[3:] or next(options, "")
                operand = Path(include.replace("\\", "/"))
                if operand.is_absolute():
                    resolved = operand.resolve()
                else:
                    candidates = (directory / operand, *(path / operand for path in include_directories))
                    resolved = next((path.resolve() for path in candidates if path.is_file()), None)
                matches_environment = (
                    resolved is not None
                    and str(resolved).casefold() == str(ENVIRONMENT_HEADER.resolve()).casefold()
                )
                if matches_environment:
                    forced_environment = True
                elif operand.name.casefold() == ENVIRONMENT_HEADER.name.casefold():
                    source = (directory / entry["file"]).resolve()
                    problems.append(f"{source}: forced include {include} does not resolve to {ENVIRONMENT_HEADER.name}")
    if forced_environment and header_enables_access:
        return str(ENVIRONMENT_HEADER)
    return enabled_by


def source_pragmas(source):
    raw = source.read_text(encoding="utf-8")
    text = COMMENTS_OR_LITERALS.sub(
        lambda match: match[0] if match["fp_operator"] else re.sub(r"[^\n]", " ", match[0]), raw,
    )
    return raw, text, list(FP_PRAGMA.finditer(text))


def includes_scope(source, contents):
    for match in INCLUDES_OR_COMMENTS.finditer(contents):
        if operand := match["operand"]:
            for parent in (source.parent, *FIRST_PARTY_INCLUDE_ROOTS):
                resolved = (parent / operand).resolve()
                if resolved.is_file():
                    if resolved == SCOPE_HEADER:
                        return True
                    break
    return False


def audit_sources(problems):
    header_enables_access = False
    boundaries = set()
    for folder in ("include", "src", "tests"):
        for source in sorted((NATIVE / folder).rglob("*")):
            if source.suffix.lower() not in SOURCE_SUFFIXES or not source.is_file():
                continue
            raw, text, pragmas = source_pragmas(source)
            if folder != "include" and source.suffix.lower() in COMPILED_SUFFIXES:
                if source in FP_TESTS or includes_scope(source, raw):
                    boundaries.add(source)
            if source == ENVIRONMENT_HEADER:
                header_enables_access = bool(pragmas and (pragmas[-1][1] or "").lower() == "on")
            else:
                for pragma in pragmas:
                    line = text.count("\n", 0, pragma.start()) + 1
                    problems.append(f"{source}:{line}: FP environment pragma outside {ENVIRONMENT_HEADER.name}")
            if source not in FP_ENVIRONMENT_WRITERS:
                for write in FP_ENVIRONMENT_WRITE.finditer(text):
                    line = text.count("\n", 0, write.start()) + 1
                    problems.append(f"{source}:{line}: FP environment write outside {SCOPE_HEADER.name}")
    return header_enables_access, boundaries


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("compile_commands", type=Path)
    args = parser.parse_args()
    entries = json.loads(args.compile_commands.read_text(encoding="utf-8"))
    seen = set()
    problems = []
    header_enables_access, boundaries = audit_sources(problems)
    for entry in entries:
        source = (Path(entry["directory"]) / entry["file"]).resolve()
        enabled_by = effective_fp_access(entry, header_enables_access, problems)
        if source in boundaries:
            seen.add(source)
            if not enabled_by:
                problems.append(f"{source}: FP environment access is disabled")
        elif enabled_by:
            problems.append(f"{source}: unexpected FP environment access via {enabled_by}")

    problems.extend(f"{source}: missing FP boundary from compilation database" for source in sorted(boundaries - seen))
    if problems:
        parser.exit(1, "\n".join(problems) + "\n")
    print(f"Verified FP environment scope for {len(seen)} boundary files.")


if __name__ == "__main__":
    main()
