#!/usr/bin/env python3
"""Audit effective FP environment access in native compile commands and sources."""

import argparse
import json
import re
import shlex
from pathlib import Path, PureWindowsPath


NATIVE = Path(__file__).resolve().parent.parent
BOUNDARIES = {
    NATIVE / "src/physics/world/ordered_batch.cpp",
    NATIVE / "src/physics/world/tick_publication.cpp",
    NATIVE / "src/physics/world/worker_pool.cpp",
    NATIVE / "src/physics/world/world.cpp",
    NATIVE / "tests/test_physics_world.cpp",
}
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


def is_msvc(compiler):
    return PureWindowsPath(compiler).stem.lower() in {"cl", "clang-cl"}


def compile_arguments(entry):
    if "arguments" in entry:
        return entry["arguments"]

    command = entry["command"]
    windows = shlex.shlex(command, posix=True)
    windows.whitespace_split = True
    windows.commenters = ""
    windows.quotes = '"'
    # Preserve Windows path separators while joining quoted /FI paths to the option.
    windows.escape = ""
    compiler = next(windows, None)
    if compiler and is_msvc(compiler):
        return [compiler, *windows]
    return shlex.split(command)


def effective_fp_access(entry, header_enables_access):
    compiler, *options = compile_arguments(entry)
    msvc = is_msvc(compiler)
    enabled_by = None
    forced_environment = False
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
                path = (Path(entry["directory"]) / include.replace("\\", "/")).resolve()
                if path == ENVIRONMENT_HEADER:
                    forced_environment = True
    if forced_environment and header_enables_access:
        return str(ENVIRONMENT_HEADER)
    return enabled_by


def source_pragmas(source):
    text = source.read_text(encoding="utf-8")
    text = COMMENTS_OR_LITERALS.sub(
        lambda match: match[0] if match["fp_operator"] else re.sub(r"[^\n]", " ", match[0]), text,
    )
    return text, list(FP_PRAGMA.finditer(text))


def audit_sources(problems):
    header_enables_access = False
    for folder in ("src", "tests"):
        for source in sorted((NATIVE / folder).rglob("*")):
            if source.suffix.lower() not in SOURCE_SUFFIXES or not source.is_file():
                continue
            text, pragmas = source_pragmas(source)
            if source == ENVIRONMENT_HEADER:
                header_enables_access = bool(pragmas and (pragmas[-1][1] or "").lower() == "on")
            else:
                for pragma in pragmas:
                    line = text.count("\n", 0, pragma.start()) + 1
                    problems.append(f"{source}:{line}: FP environment pragma outside {ENVIRONMENT_HEADER.name}")
    return header_enables_access


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("compile_commands", type=Path)
    args = parser.parse_args()
    entries = json.loads(args.compile_commands.read_text(encoding="utf-8"))
    seen = set()
    problems = []
    header_enables_access = audit_sources(problems)
    for entry in entries:
        source = (Path(entry["directory"]) / entry["file"]).resolve()
        enabled_by = effective_fp_access(entry, header_enables_access)
        if source in BOUNDARIES:
            seen.add(source)
            if not enabled_by:
                problems.append(f"{source}: FP environment access is disabled")
        elif enabled_by:
            problems.append(f"{source}: unexpected FP environment access via {enabled_by}")

    problems.extend(f"{source}: missing FP boundary from compilation database" for source in sorted(BOUNDARIES - seen))
    if problems:
        parser.exit(1, "\n".join(problems) + "\n")
    print(f"Verified FP environment scope for {len(seen)} boundary files.")


if __name__ == "__main__":
    main()
