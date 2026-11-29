#!/usr/bin/env python3
"""Verify the engine-owned C and C# ABI and the complete linked export set."""

import argparse
import json
import os
import re
import subprocess
import sys
from pathlib import Path


AREAS = ("core", "world", "shapes", "dynamics", "cloth", "checkpoint")
RIDS = ("osx-arm64", "win-x64", "linux-x64", "linux-arm64")
ENGINE_NAME = re.compile(r"khaoz_[a-z0-9_]+")
VENDOR_NAME = re.compile(
    r"\b\w*(?:jolt|jph)\w*\b|\b(?:BodyID|SubShapeID|ObjectLayer|BroadPhaseLayer|RVec3|RMat44|PhysicsSystem)\b",
    re.IGNORECASE,
)
COMMENTS_OR_STRINGS = re.compile(r'/\*.*?\*/|//[^\n]*|"(?:\\.|[^"\\])*"|\'(?:\\.|[^\'\\])*\'', re.S)
DIRECTIVE = re.compile(r"^\s*(?:#|%:|\?\?=)\s*(\w+)\b(.*)$", re.M)
INCLUDE = re.compile(r'(?:"([^"]+)"|<([^>]+)>)')
ENGINE_CONSTANT = re.compile(r"KHAOZ_[A-Z0-9_]+")
C_NAMED_DECLARATIONS = {"TypedefDecl", "RecordDecl", "EnumDecl", "EnumConstantDecl", "FunctionDecl", "VarDecl"}
CS_TYPE = re.compile(r"\b(class|struct|enum|interface|record(?:\s+(?:class|struct))?)\s+(@?[A-Za-z_]\w*)")
CS_ALIAS = re.compile(r"\b(?:using\s+(@?[A-Za-z_]\w*)\s*=|delegate\s+[\w.*]+\s+(@?[A-Za-z_]\w*)\s*\()")
CS_CONSTANT = re.compile(r"\bconst\s+[\w.]+\s+(@?[A-Za-z_]\w*)\s*=")
ENUM_BODY = re.compile(r"\benum\b\s*(?:@?[A-Za-z_]\w*\s*)?(?::\s*[\w.]+\s*)?\{([^{}]*)\}")
ENUM_MEMBER = re.compile(r"\s*(?:\[[^\]]*\]\s*)*(@?[A-Za-z_]\w*)\s*(?:=|$)")
CS_HELPER_CLASSES = {"KhaozNative", "NativeTypeNameAttribute", "NativeAnnotationAttribute"}
CS_FIXED_BUFFER = re.compile(
    r"\[InlineArray\(\d+\)\]\s+(?:\w+\s+)*struct\s+(_[A-Za-z_]\w*_e__FixedBuffer)\b"
)
CS_IMPORT = re.compile(
    r'\[DllImport\(([^\]]+)\)\]\s*(?:\[[^\]]+\]\s*)*'
    r"(?:\w+\s+)*extern\s+[\w*]+\s+(\w+)\s*\("
)


def uncomment(source):
    return COMMENTS_OR_STRINGS.sub(
        lambda match: re.sub(r"[^\n]", " ", match[0]) if match[0].startswith("/") else match[0],
        re.sub(r"(?:\\|\?\?/)[ \t]*\r?\n", "", source),
    )


def check_vendor_tokens(path, source):
    if match := VENDOR_NAME.search(source):
        raise ValueError(f"vendor-declaration: {path}: {match[0]}")


def require_engine_name(path, identifier, pattern):
    if not pattern.fullmatch(identifier.removeprefix("@")):
        raise ValueError(f"vendor-declaration: {path}: {identifier} needs an engine-owned name")


def split_enum_members(source):
    depth = 0
    start = 0
    for i, char in enumerate(source):
        if depth == 0 and char == ",":
            yield source[start:i]
            start = i + 1
        if char in "([{":
            depth += 1
        elif char in ")]}":
            depth -= 1
    yield source[start:]


def check_enum_members(path, declarations):
    for body in ENUM_BODY.findall(declarations):
        for member in split_enum_members(body):
            if not member.strip():
                continue
            match = ENUM_MEMBER.match(member)
            if match is None:
                raise ValueError(f"unrecognized ABI enum member: {path}: {member.strip()}")
            require_engine_name(path, match[1], ENGINE_CONSTANT)


def parse_clang_ast(output):
    last_file = None

    # Clang elides repeated filenames across locations, including ranges and macro locations.
    def decode_location(node):
        nonlocal last_file
        if "offset" in node and "tokLen" in node:
            last_file = node.get("file", last_file)
            if last_file is None:
                raise ValueError("Clang AST location is missing its source file")
            node["file"] = last_file
        return node

    try:
        ast = json.loads(output, object_hook=decode_location)
    except json.JSONDecodeError as error:
        raise ValueError(f"could not decode Clang AST: {error}") from error
    if not isinstance(ast, dict) or ast.get("kind") != "TranslationUnitDecl" or not isinstance(ast.get("inner"), list):
        raise ValueError("Clang AST did not contain a translation unit")
    return ast


def clang_nodes(node):
    yield node
    for child in node.get("inner", ()):
        yield from clang_nodes(child)


def c_exports(include_root, header):
    # The Windows fixture view makes export visibility and Cdecl explicit.
    clang = os.environ.get("CLANG") or "clang"
    output = tool_output(
        clang, "-x", "c", "-std=c11", "-pedantic-errors", "-ffreestanding",
        "--target=x86_64-pc-windows-msvc", "-DKHAOZ_NATIVE_FIXTURE_BUILD",
        "-fsyntax-only", "-Xclang", "-ast-dump=json", "-I", include_root, header,
    )
    exports = {}
    for decl in clang_nodes(parse_clang_ast(output)):
        kind = decl.get("kind")
        name = decl.get("name")
        if kind not in C_NAMED_DECLARATIONS or not name or decl.get("isImplicit"):
            continue
        location = decl.get("loc", {})
        file = location.get("expansionLoc", location).get("file")
        if file is None:
            continue
        path = Path(file).resolve()
        if not path.is_relative_to(include_root):
            continue

        require_engine_name(path, name, ENGINE_CONSTANT if kind == "EnumConstantDecl" else ENGINE_NAME)
        if not any(child.get("kind") == "DLLExportAttr" for child in decl.get("inner", ())):
            continue
        names = exports.setdefault(path, set())
        if kind != "FunctionDecl" or not decl["type"]["qualType"].endswith("__attribute__((cdecl))") or name in names:
            raise ValueError(f"unrecognized or duplicate C export declaration: {path}: {name}")
        names.add(name)
    return exports


def check_cs_type_names(path, source):
    declarations = COMMENTS_OR_STRINGS.sub(" ", source)
    fixed_buffers = set(CS_FIXED_BUFFER.findall(declarations))
    for kind, name in CS_TYPE.findall(declarations):
        if kind == "class" and name in CS_HELPER_CLASSES:
            continue
        if kind == "struct" and name in fixed_buffers:
            continue
        require_engine_name(path, name, ENGINE_NAME)
    for alias, delegate in CS_ALIAS.findall(declarations):
        require_engine_name(path, alias or delegate, ENGINE_NAME)
    for name in CS_CONSTANT.findall(declarations):
        require_engine_name(path, name, ENGINE_CONSTANT)
    check_enum_members(path, declarations)


def export_lists(root):
    areas = {}
    all_exports = set()
    for area in AREAS:
        path = root / "native/exports" / f"{area}.txt"
        entries = [line.strip() for line in path.read_text(encoding="utf-8").splitlines() if line.strip()]
        for name in entries:
            check_vendor_tokens(path, name)
            if not ENGINE_NAME.fullmatch(name):
                raise ValueError(f"invalid engine export: {path}: {name}")
            if name in all_exports:
                raise ValueError(f"duplicate export: {path}: {name}")
            all_exports.add(name)
        areas[area] = set(entries)
    if not areas["core"]:
        raise ValueError("empty core export list")
    return areas


def compare(label, expected, actual):
    missing = ", ".join(sorted(expected - actual))
    extra = ", ".join(sorted(actual - expected))
    if missing or extra:
        raise ValueError(f"{label}: missing [{missing}], extra [{extra}]")


def scan_headers(include_root, path, headers):
    if path in headers:
        return
    source = uncomment(path.read_text(encoding="utf-8"))
    declarations = DIRECTIVE.sub("", source)
    check_vendor_tokens(path, declarations)
    headers.add(path)
    for directive, argument in DIRECTIVE.findall(source):
        if directive not in {"include", "include_next", "import"}:
            check_vendor_tokens(path, argument)
            if directive == "define":
                require_engine_name(path, argument.split()[0].split("(")[0], ENGINE_CONSTANT)
            continue
        match = INCLUDE.fullmatch(argument.strip()) if directive == "include" else None
        if match is None:
            raise ValueError(f"unrecognized public include: {path}: {argument.strip()}")
        name = match[1] or match[2]
        if VENDOR_NAME.search(name) or "third_party" in Path(name).parts:
            raise ValueError(f"vendor-include: {path}: {name}")
        if match[2] and name in {"stddef.h", "stdint.h", "stdbool.h"}:
            continue
        for parent in (path.parent, include_root):
            candidate = (parent / name).resolve()
            if candidate.is_relative_to(include_root) and candidate.is_file():
                scan_headers(include_root, candidate, headers)
                break
        else:
            raise ValueError(f"public include escapes the ABI header tree or is missing: {path}: {name}")


def generated_exports(path):
    if not path.is_file():
        return set()
    source = uncomment(path.read_text(encoding="utf-8"))
    check_vendor_tokens(path, source)
    check_cs_type_names(path, source)
    imports = CS_IMPORT.findall(source)
    names = {name for _, name in imports}
    if len(imports) != len(names) or len(imports) != len(re.findall(r"\bextern\b", source)):
        raise ValueError(f"unrecognized or duplicate managed import: {path}")
    for options, name in imports:
        if not re.fullmatch(r'"khaoz_native",\s*CallingConvention\s*=\s*CallingConvention\.Cdecl,\s*ExactSpelling\s*=\s*true', options):
            raise ValueError(f"unexpected library or calling convention: {path}: {name}")
    return names


def source_check(root, exports):
    include_root = (root / "native/include").resolve()
    interop = root / "KhaozEngine.Physics.Jolt/Interop"
    umbrella = include_root / "khaoz/khaoz_native.h"
    headers = set()
    scan_headers(include_root, umbrella, headers)
    area_headers = {include_root / "khaoz" / f"khaoz_{area}.h" for area in AREAS}
    missing_headers = ", ".join(header.name for header in sorted(area_headers - headers))
    if missing_headers:
        raise ValueError(f"areas missing from khaoz_native.h: {missing_headers}")

    translation_units = [umbrella]
    for header in sorted(include_root.rglob("*.h")):
        if header not in headers:
            scan_headers(include_root, header, headers)
            translation_units.append(header)

    declared_exports = {}
    for header in translation_units:
        for path, names in c_exports(include_root, header).items():
            declared_exports.setdefault(path, set()).update(names)

    for area, expected in exports.items():
        header = include_root / "khaoz" / f"khaoz_{area}.h"
        compare(f"{area} C declarations", expected, declared_exports.get(header, set()))
        managed = interop / f"KhaozNative.{area.capitalize()}.g.cs"
        compare(f"{area} generated imports", expected, generated_exports(managed))

    for header in sorted(declared_exports.keys() - area_headers):
        compare(f"exports outside the ABI areas in {header}", set(), declared_exports[header])

    area_bindings = {interop / f"KhaozNative.{area.capitalize()}.g.cs" for area in AREAS}
    for managed in interop.glob("*.g.cs"):
        if managed not in area_bindings:
            compare(f"imports outside the ABI areas in {managed}", set(), generated_exports(managed))


def tool_output(*command):
    return subprocess.run(command, check=True, capture_output=True, text=True, errors="replace").stdout


def binary_exports(rid, library):
    if rid.startswith("osx-"):
        names = tool_output("nm", "-gUj", library).split()
        return {name.removeprefix("_") for name in names}
    if rid.startswith("linux-"):
        lines = tool_output("nm", "-D", "--defined-only", "--format=posix", library).splitlines()
        return {line.split()[0] for line in lines if line.strip()}

    output = tool_output("dumpbin", "/NOLOGO", "/EXPORTS", library)
    table = re.split(r"(?m)^\s*ordinal\s+hint\s+RVA\s+name\s*$", output, maxsplit=1)
    if len(table) != 2:
        raise ValueError(f"could not read the PE export table: {library}")
    exports = set()
    for line in table[1].splitlines():
        if line.strip() == "Summary":
            break
        columns = line.split()
        if not columns or not columns[0].isdigit():
            continue
        if len(columns) < 4 or columns[3] == "[NONAME]":
            raise ValueError(f"unexpected ordinal-only PE export: {line.strip()}")
        if len(columns) > 4 and columns[4] == "=":
            raise ValueError(f"unexpected forwarded PE export: {line.strip()}")
        exports.add(columns[3])
    return exports


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[2], help=argparse.SUPPRESS)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--source", action="store_true")
    mode.add_argument("--binary", nargs=2, metavar=("RID", "LIBRARY"))
    args = parser.parse_args()
    try:
        exports = export_lists(args.root)
        if args.source:
            source_check(args.root, exports)
            print("Verified native headers, generated imports and export lists.")
        else:
            rid, library = args.binary
            if rid not in RIDS:
                raise ValueError(f"unsupported RID: {rid}")
            compare(f"{rid} linked exports", set().union(*exports.values()), binary_exports(rid, library))
            print(f"Verified {rid} linked exports.")
    except subprocess.CalledProcessError as error:
        print(f"check-physics-abi: {error}: {error.stderr.strip()}", file=sys.stderr)
        return 1
    except (OSError, ValueError) as error:
        print(f"check-physics-abi: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
