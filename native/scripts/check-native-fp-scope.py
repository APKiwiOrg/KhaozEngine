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
FP_TEST_ENVIRONMENT = NATIVE / "tests/fp_test_environment.hpp"
FP_ENVIRONMENT_WRITERS = FP_TESTS | {SCOPE_HEADER, FP_TEST_ENVIRONMENT}
FP_DOMAINS = {"physics", "worlddata"}
FIRST_PARTY_INCLUDE_ROOTS = (NATIVE / "src", NATIVE / "include", NATIVE / "tests")
COMMENT = r"/\*.*?\*/|//[^\n]*"
STRING = r'"(?:\\.|[^"\\])*"'
RAW_STRING = r'R"(?P<delimiter>[^()\s\\]{0,16})\(.*?\)(?P=delimiter)"'
CHARACTER = r"'(?:\\.|[^'\\])*'"
INCLUDES_OR_COMMENTS = re.compile(
    rf'^[ \t]*#[ \t]*include[ \t]*"(?P<operand>[^"\n]+)"|{COMMENT}|{RAW_STRING}|{STRING}|{CHARACTER}',
    re.MULTILINE | re.DOTALL,
)
COMPILED_SUFFIXES = {".c", ".cc", ".cpp", ".cxx"}
ENVIRONMENT_HEADER = NATIVE / "src/physics/world/fp_environment.hpp"
SOURCE_SUFFIXES = {".c", ".cc", ".cpp", ".cxx", ".h", ".hh", ".hpp", ".hxx", ".inl", ".inc", ".ipp", ".tpp"}
FP_ACCESS_NAME = r"(?:STDC[ \t]+)?fenv_access\b"
FP_PRAGMA_OPERATOR = r'\b_Pragma[ \t]*\([ \t]*"[ \t]*'
SOURCE_TOKENS = re.compile(
    rf'(?P<fp_operator>(?i:{FP_PRAGMA_OPERATOR}{FP_ACCESS_NAME}[^"\n]*"))'
    rf'|(?P<assembly>\b(?:asm|__asm(?:__)?)\b)|{COMMENT}|{RAW_STRING}|{STRING}|{CHARACTER}',
    re.S,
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


def scan_source(source):
    raw = source.read_text(encoding="utf-8")
    assembly = []

    def mask(match):
        if match["fp_operator"]:
            return match[0]
        if match["assembly"]:
            assembly.append(match.start())
        return re.sub(r"[^\n]", " ", match[0])

    text = SOURCE_TOKENS.sub(mask, raw)
    return raw, text, assembly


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


def source_domain(source, areas):
    folder, owner, *_ = source.relative_to(NATIVE).parts
    if source in FP_TESTS or source == FP_TEST_ENVIRONMENT:
        return "physics"
    if folder == "tests":
        owner = source.stem.removeprefix("test_").split("_", 1)[0]
    elif folder == "include":
        owner = source.stem.removeprefix("khaoz_")
    elif owner == "abi":
        owner = source.stem.removesuffix("_abi")
    return areas.get(owner, owner if owner in areas.values() else "core")


def audit_sources(problems, areas):
    header_enables_access = False
    boundaries = set()
    for folder in ("include", "src", "tests"):
        for source in sorted((NATIVE / folder).rglob("*")):
            if source.suffix.lower() not in SOURCE_SUFFIXES or not source.is_file():
                continue
            raw, text, assembly = scan_source(source)
            pragmas = list(FP_PRAGMA.finditer(text))
            if folder != "include" and source.suffix.lower() in COMPILED_SUFFIXES:
                if source in FP_TESTS or includes_scope(source, raw):
                    boundaries.add(source)
            if source == ENVIRONMENT_HEADER:
                header_enables_access = bool(pragmas and (pragmas[-1][1] or "").lower() == "on")
            else:
                for pragma in pragmas:
                    line = raw.count("\n", 0, pragma.start()) + 1
                    problems.append(f"{source}:{line}: FP environment pragma outside {ENVIRONMENT_HEADER.name}")
            if source not in FP_ENVIRONMENT_WRITERS:
                for write in FP_ENVIRONMENT_WRITE.finditer(text):
                    line = raw.count("\n", 0, write.start()) + 1
                    problems.append(f"{source}:{line}: FP environment write outside {SCOPE_HEADER.name}")
            if assembly and source != SCOPE_HEADER and source_domain(source, areas) in FP_DOMAINS:
                for offset in assembly:
                    line = raw.count("\n", 0, offset) + 1
                    problems.append(f"{source}:{line}: inline assembly outside {SCOPE_HEADER.name}")
    return header_enables_access, boundaries


def configured_boundaries(boundaries, domains, tests, areas):
    for source in boundaries:
        if not tests and source.is_relative_to(NATIVE / "tests"):
            continue
        domain = source_domain(source, areas)
        if domain == "core" or domains is None or domain in domains:
            yield source


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("compile_commands", type=Path)
    parser.add_argument("--domains", help="semicolon-separated list of configured native domains")
    parser.add_argument("--tests", action=argparse.BooleanOptionalAction, default=True,
                        help="whether the build includes native tests")
    args = parser.parse_args()
    entries = json.loads(args.compile_commands.read_text(encoding="utf-8"))
    areas = dict(line.split() for line in (NATIVE / "areas.txt").read_text(encoding="ascii").splitlines())
    seen = set()
    problems = []
    header_enables_access, boundaries = audit_sources(problems, areas)
    for entry in entries:
        source = (Path(entry["directory"]) / entry["file"]).resolve()
        enabled_by = effective_fp_access(entry, header_enables_access, problems)
        if source in boundaries:
            seen.add(source)
            if not enabled_by:
                problems.append(f"{source}: FP environment access is disabled")
        elif enabled_by:
            problems.append(f"{source}: unexpected FP environment access via {enabled_by}")

    domains = None if args.domains is None else set(args.domains.split(";"))
    missing = configured_boundaries(boundaries - seen, domains, args.tests, areas)
    problems.extend(f"{source}: missing FP boundary from compilation database" for source in sorted(missing))
    if problems:
        parser.exit(1, "\n".join(problems) + "\n")
    print(f"Verified FP environment scope for {len(seen)} boundary files.")


if __name__ == "__main__":
    main()
