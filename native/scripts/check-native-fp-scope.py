#!/usr/bin/env python3
"""Audit effective FP environment access in native compile commands and sources."""

import argparse
import re
from bisect import bisect_right
from collections import defaultdict, deque
from pathlib import Path

from compile_commands import (compile_arguments, compile_source, compile_target, is_msvc_driver,
                              read_audit_database)
from native_fp_exceptions import (NATIVE, SHARED_RENDER_WORLDDATA_BOUNDARIES,
                                  SHARED_RENDER_WORLDDATA_DOMAINS, documented_fp_options)
from native_separate_tests import SEPARATE_TESTS


SCOPE_HEADER = NATIVE / "src/common/fp_scope.hpp"
FP_TESTS = {NATIVE / "tests" / test for test in ("test_physics_world.cpp", "test_fp_scope.cpp")}
FP_TEST_ENVIRONMENT = NATIVE / "tests/fp_test_environment.hpp"
FP_ENVIRONMENT_WRITERS = FP_TESTS | {SCOPE_HEADER, FP_TEST_ENVIRONMENT}
GLTF_FP_HELPERS = {
    NATIVE / "src/render/gltf" / f"{name}.cpp"
    for name in ("accessor_scans", "accessor_values", "json_values", "matrix_checks", "node_checks", "primitive_checks")
}
FP_DOMAINS = {"physics", "worlddata"}
SOURCE_FOLDERS = ("include", "src", "tests")
FIRST_PARTY_INCLUDE_ROOTS = (NATIVE / "src", NATIVE / "include", NATIVE / "tests")
COMMENT = r"/\*.*?\*/|//[^\n]*"
STRING = r'"(?:\\.|[^"\\])*"'
RAW_STRING_START = r'(?<!\w)(?:u8|[uUL])?R"'
RAW_STRING_BODY = re.compile(r'(?P<delimiter>[^()\s\\]{0,16})\(.*?\)(?P=delimiter)"', re.S)
CHARACTER = r"'(?:\\.|[^'\\])*'"
PP_NUMBER = r"(?<!\w)\.?[0-9](?:[eEpP][+-]|[\w.]|'[a-zA-Z_0-9])*"
LINE_SPLICE = re.compile(r"\\[ \t\v\f]*\n")
COMPILED_SUFFIXES = {".c", ".cc", ".cpp", ".cxx"}
ENVIRONMENT_HEADER = NATIVE / "src/common/fp_environment.hpp"
SOURCE_SUFFIXES = {".c", ".cc", ".cpp", ".cxx", ".h", ".hh", ".hpp", ".hxx", ".inl", ".inc", ".ipp", ".tpp"}
FP_ACCESS_NAME = r"(?:STDC[ \t]+)?fenv_access\b"
FP_PRAGMA_OPERATOR = r'\b_Pragma[ \t]*\([ \t]*"[ \t]*'
SOURCE_TOKENS = re.compile(
    rf'^[ \t]*#[ \t]*include[ \t]*"(?P<include>[^"\n]+)"'
    rf'|(?P<fp_operator>(?i:{FP_PRAGMA_OPERATOR}{FP_ACCESS_NAME}[^"\n]*"))'
    rf'|(?P<assembly>\b(?:asm|__asm(?:__)?)\b)|{COMMENT}|(?P<raw_start>{RAW_STRING_START})'
    rf'|{STRING}|{PP_NUMBER}|{CHARACTER}',
    re.M | re.S,
)
FP_PRAGMA = re.compile(
    rf"(?:^[ \t]*(?P<directive>#)[ \t]*pragma[ \t]+|{FP_PRAGMA_OPERATOR}|\b__pragma[ \t]*\([ \t]*)"
    rf"{FP_ACCESS_NAME}(?:[ \t(]+(?P<mode>on|off|default)\b)?",
    re.MULTILINE | re.IGNORECASE,
)
# MSVC's <numeric> turns precise semantics off, which is error C3198 while fenv_access is on.
NUMERIC_INCLUDE = re.compile(r"^[ \t]*#[ \t]*include[ \t]*<numeric>", re.MULTILINE)
# Its include path is unknown to a build without the domain, so the spelling decides.
WORLDDATA_HEADERS = "khaoz/worlddata/"
FP_SCOPE_OBJECT = re.compile(
    r"(?<!~)\bFpScope(?:\s*\{\s*\}|\s*\(\s*\)|\s+(?:const\s+)?[a-zA-Z_]\w*\s*[;{=])"
)
FP_ENVIRONMENT_WRITE = re.compile(
    r"\b(?:fe(?:clear|disable|enable|hold|raise|set)except|feset(?:env|exceptflag|mode|round)"
    r"|feupdateenv|_mm_setcsr)\s*\("
)


def include_directories(options, directory):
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
        yield path if path.is_absolute() else directory / path


def first_party_include_roots(entries):
    """The fixed roots, then every directory below the audited folders that a compile command searches."""
    roots = dict.fromkeys(FIRST_PARTY_INCLUDE_ROOTS)
    searched = dict.fromkeys(path for entry in entries
                             for path in include_directories(compile_arguments(entry)[1:], Path(entry["directory"])))
    for path in searched:
        resolved = path.resolve()
        if any(resolved.is_relative_to(NATIVE / folder) for folder in SOURCE_FOLDERS):
            roots[resolved] = None
    return tuple(roots)


def effective_fp_access(entry, header_enables_access, problems):
    compiler, *options = compile_arguments(entry)
    msvc = is_msvc_driver(compiler)
    enabled_by = None
    forced_environment = False
    directory = Path(entry["directory"])
    searched = list(include_directories(options, directory))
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
                    candidates = (directory / operand, *(path / operand for path in searched))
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
        enabled_by = str(ENVIRONMENT_HEADER)
    return enabled_by, msvc


class SplicedSource:
    def __init__(self, physical):
        self.physical = physical
        self.logical_splices = []
        self.physical_splice_ends = []
        self.removed_lengths = [0]
        chunks = []
        cursor = 0
        for splice in LINE_SPLICE.finditer(physical):
            chunks.append(physical[cursor:splice.start()])
            self.logical_splices.append(splice.start() - self.removed_lengths[-1])
            self.physical_splice_ends.append(splice.end())
            self.removed_lengths.append(self.removed_lengths[-1] + len(splice[0]))
            cursor = splice.end()
        chunks.append(physical[cursor:])
        self.logical = "".join(chunks)

    def physical_offset(self, logical_offset):
        return logical_offset + self.removed_lengths[bisect_right(self.logical_splices, logical_offset)]

    def physical_line(self, logical_offset):
        return self.physical.count("\n", 0, self.physical_offset(logical_offset)) + 1

    def tokens(self):
        end = 0
        while match := SOURCE_TOKENS.search(self.logical, end):
            end = match.end()
            if match["raw_start"]:
                # [lex.pptoken] uses the physical spelling inside raw string quotes.
                body_start = self.physical_offset(end - 1) + 1
                if body := RAW_STRING_BODY.match(self.physical, body_start):
                    removed = self.removed_lengths[bisect_right(self.physical_splice_ends, body.end())]
                    end = body.end() - removed
            yield match, end


def scan_source(contents):
    assembly = []
    includes = []
    masked = []
    cursor = 0
    for match, end in contents.tokens():
        masked.append(contents.logical[cursor:match.start()])
        token = contents.logical[match.start():end]
        masked.append(token if match["fp_operator"] else re.sub(r"[^\n]", " ", token))
        if match["assembly"]:
            assembly.append(match.start())
        if match["include"]:
            includes.append(match["include"])
        cursor = end
    masked.append(contents.logical[cursor:])
    return "".join(masked), assembly, includes


def quoted_headers(source, operands, include_roots):
    for operand in operands:
        for parent in (source.parent, *include_roots):
            resolved = (parent / operand).resolve()
            if resolved.is_file():
                yield resolved
                break


def dependents(includers, direct):
    users = {source: source for source in direct}
    pending = deque(users)
    while pending:
        header = pending.popleft()
        for source in includers[header]:
            if source not in users:
                users[source] = users[header]
                pending.append(source)
    return users


def source_domain(source, areas):
    folder, owner, *_ = source.relative_to(NATIVE).parts
    if source in FP_TESTS or source == FP_TEST_ENVIRONMENT:
        return "physics"
    if folder == "tests":
        owner = source.stem.removeprefix("test_").removeprefix("measure_").split("_", 1)[0]
    elif folder == "include":
        owner = source.stem.removeprefix("khaoz_")
    elif owner == "abi":
        owner = source.stem.removesuffix("_abi")
        if owner not in areas and source.name.endswith("_abi.cpp"):
            matches = (area for area in areas if owner.startswith(area + "_") and len(owner) > len(area) + 1)
            owner = max(matches, key=len, default=owner)
    return areas.get(owner, owner if owner in areas.values() else "core")


def audit_sources(problems, areas, include_roots):
    header_enables_access = False
    boundaries = set()
    includers = defaultdict(list)
    numeric_headers = []
    worlddata_readers = []
    for folder in SOURCE_FOLDERS:
        for source in sorted((NATIVE / folder).rglob("*")):
            if source.suffix.lower() not in SOURCE_SUFFIXES or not source.is_file():
                continue
            contents = SplicedSource(source.read_text(encoding="utf-8-sig"))
            text, assembly, includes = scan_source(contents)
            pragmas = list(FP_PRAGMA.finditer(text))
            headers = set(quoted_headers(source, includes, include_roots))
            for header in headers:
                includers[header].append(source)
            if NUMERIC_INCLUDE.search(text):
                numeric_headers.append(source)
            if any(header.startswith(WORLDDATA_HEADERS) for header in includes):
                worlddata_readers.append(source)
            if folder != "include" and source.suffix.lower() in COMPILED_SUFFIXES:
                direct_scope_include = SCOPE_HEADER in headers
                if source in FP_TESTS or source in GLTF_FP_HELPERS or direct_scope_include:
                    boundaries.add(source)
                if not direct_scope_include and (scope := FP_SCOPE_OBJECT.search(text)):
                    line = contents.physical_line(scope.start())
                    problems.append(f"{source}:{line}: FpScope object requires a direct include of common/fp_scope.hpp")
            if source == ENVIRONMENT_HEADER:
                header_enables_access = bool(pragmas and (pragmas[-1]["mode"] or "").lower() == "on")
            else:
                for pragma in pragmas:
                    start = pragma.start("directive") if pragma["directive"] else pragma.start()
                    line = contents.physical_line(start)
                    problems.append(f"{source}:{line}: FP environment pragma outside {ENVIRONMENT_HEADER.name}")
            if source not in FP_ENVIRONMENT_WRITERS:
                for write in FP_ENVIRONMENT_WRITE.finditer(text):
                    line = contents.physical_line(write.start())
                    problems.append(f"{source}:{line}: FP environment write outside {SCOPE_HEADER.name}")
            if assembly and source != SCOPE_HEADER and source_domain(source, areas) in FP_DOMAINS:
                for offset in assembly:
                    line = contents.physical_line(offset)
                    problems.append(f"{source}:{line}: inline assembly outside {SCOPE_HEADER.name}")
    return (header_enables_access, boundaries, dependents(includers, numeric_headers),
            dependents(includers, worlddata_readers))


def configured_boundaries(boundaries, worlddata_readers, domains, tests, areas, without_tests=()):
    for source in boundaries:
        if domains is not None and "worlddata" not in domains and source in worlddata_readers:
            continue
        domain = source_domain(source, areas)
        if source.is_relative_to(NATIVE / "tests") and (not tests or domain in without_tests):
            continue
        enabled = SHARED_RENDER_WORLDDATA_DOMAINS if source in SHARED_RENDER_WORLDDATA_BOUNDARIES else {domain}
        if "core" in enabled or domains is None or enabled.intersection(domains):
            yield source


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("compile_commands", type=Path)
    parser.add_argument("--domains", help="semicolon-separated list of configured native domains")
    parser.add_argument("--tests", action=argparse.BooleanOptionalAction, default=True,
                        help="whether the build includes native tests")
    parser.add_argument("--without-tests", action="append", default=[], choices=SEPARATE_TESTS,
                        help="domain whose tests another job builds")
    args = parser.parse_args()
    try:
        entries = read_audit_database(args.compile_commands)
    except (OSError, ValueError, TypeError, KeyError) as error:
        parser.exit(1, f"{args.compile_commands}: {error}\n")
    areas = dict(line.split() for line in (NATIVE / "areas.txt").read_text(encoding="ascii").splitlines())
    seen = set()
    problems = []
    header_enables_access, boundaries, numeric_users, worlddata_readers = audit_sources(
        problems, areas, first_party_include_roots(entries))
    for entry in entries:
        source = compile_source(entry)
        enabled_by, msvc = effective_fp_access(entry, header_enables_access, problems)
        if enabled_by and source in numeric_users:
            origin = numeric_users[source]
            via = "" if origin == source else f" via {origin}"
            problems.append(f"{source}: <numeric>{via} does not compile with FP environment access on MSVC")
        if source in boundaries:
            seen.add(source)
            if not enabled_by:
                problems.append(f"{source}: FP environment access is disabled")
        elif enabled_by and enabled_by not in documented_fp_options(compile_target(entry), source, msvc=msvc):
            problems.append(f"{source}: unexpected FP environment access via {enabled_by}")

    domains = None if args.domains is None else set(args.domains.split(";"))
    missing = configured_boundaries(boundaries - seen, worlddata_readers, domains, args.tests, areas,
                                    args.without_tests)
    problems.extend(f"{source}: missing FP boundary from compilation database" for source in sorted(missing))
    if problems:
        parser.exit(1, "\n".join(problems) + "\n")
    print(f"Verified FP environment scope for {len(seen)} boundary files.")


if __name__ == "__main__":
    main()
