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
C_TARGETS = {
    "osx-arm64": "arm64-apple-macosx15.0",
    "win-x64": "x86_64-pc-windows-msvc",
    "linux-x64": "x86_64-unknown-linux-gnu",
    "linux-arm64": "aarch64-unknown-linux-gnu",
}
ENGINE_NAME = re.compile(r"khaoz_[a-z0-9_]+")
VENDOR_NAME = re.compile(
    r"\b\w*(?:jolt|jph)\w*\b|\b(?:BodyID|SubShapeID|ObjectLayer|BroadPhaseLayer|RVec3|RMat44|PhysicsSystem)\b",
    re.IGNORECASE,
)
COMMENTS_OR_STRINGS = re.compile(r'/\*.*?\*/|//[^\n]*|"(?:\\.|[^"\\])*"|\'(?:\\.|[^\'\\])*\'', re.S)
DIRECTIVE = re.compile(r"^[ \t\v\f]*(?:#|%:)[ \t\v\f]*(\w+)\b(.*)$", re.M)
TRIGRAPHS = dict(zip("=/'()!<>-", "#\\^[]|{}~"))
C_TOKENS = re.compile(r"""//[^\n]*|/\*.*?(?:\*/|\Z)|"(?:\\[^\n]|[^"\\\n])*"?|'(?:\\[^\n]|[^'\\\n])*'?""", re.S)
VISIBILITY = re.compile(r'(?:visibility|__visibility__)\s*\(\s*"(default|hidden|protected|internal)"\s*\)')
INCLUDE = re.compile(r'(?:"([^"]+)"|<([^>]+)>)')
INCLUDE_TRACE = re.compile(r"^\.+ (.+)$", re.M)
INCLUDE_GUARD = re.compile(r"KHAOZ_[A-Z0-9_]+_H")
PRESENCE_TEST = re.compile(r"!?\s*defined(?:\s*\(\s*(\w+)\s*\)|\s+(\w+))")
FIXTURE_MACRO = "KHAOZ_NATIVE_FIXTURE_BUILD"
CONDITIONAL_MACROS = {"_WIN32", "__cplusplus", FIXTURE_MACRO}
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


def expand_trigraphs(source):
    return re.sub(r"\?\?([=/'()!<>-])", lambda m: TRIGRAPHS[m[1]], source)


def public_c_tokens(source):
    # C11 splices physical lines before replacing each comment with one space.
    source = re.sub(r"\\[ \t\v\f]*\n", "", source)
    return C_TOKENS.sub(lambda m: " " if m[0].startswith("/") else m[0], source)


def is_export_attribute(attr, windows, headers, name):
    if windows:
        return attr["kind"] == "DLLExportAttr"
    if attr["kind"] != "VisibilityAttr":
        return False

    # Clang's JSON omits the visibility value but retains the attribute's spelling range.
    span = attr["range"]
    begin, end = (loc.get("spellingLoc", loc) for loc in (span["begin"], span["end"]))
    file = begin.get("file")
    if file and file == end.get("file") and (source := headers.get(Path(file).resolve())) is not None:
        spelling = source[begin["offset"]:end["offset"] + end["tokLen"]]
        if match := VISIBILITY.fullmatch(public_c_tokens(expand_trigraphs(spelling))):
            return match[1] == "default"
    raise ValueError(f"public-visibility: {name}: cannot resolve literal visibility")


def c_declarations(include_root, umbrella, public_headers, rid, target):
    clang = os.environ.get("CLANG") or "clang"
    windows = rid == "win-x64"
    fixture = [f"-D{FIXTURE_MACRO}"] if windows else []
    result = subprocess.run(
        [clang, "-x", "c", "-std=c11", "-pedantic-errors", "-ffreestanding", f"--target={target}", *fixture,
         "-fsyntax-only", "-fno-color-diagnostics", "-H", "-Xclang", "-ast-dump=json", "-I", include_root, umbrella],
        check=True, capture_output=True, text=True, errors="replace",
    )
    # This parse's include trace also records headers with no declarations in the JSON AST.
    visited = {umbrella}
    visited.update(Path(file).resolve() for file in INCLUDE_TRACE.findall(result.stderr))
    missing = ", ".join(str(path.relative_to(include_root)) for path in sorted(public_headers.keys() - visited))
    if missing:
        raise ValueError(f"{rid}: missing public headers from the Clang parse: {missing}")

    declarations = set()
    exports = {}
    for decl in clang_nodes(parse_clang_ast(result.stdout)):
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

        declarations.add((path, kind, name))
        if not any(is_export_attribute(child, windows, public_headers, name) for child in decl.get("inner", ())):
            continue
        names = exports.setdefault(path, set())
        if (kind != "FunctionDecl" or name in names
                or (windows and not decl["type"]["qualType"].endswith("__attribute__((cdecl))"))):
            raise ValueError(f"{rid}: unrecognized or duplicate C export declaration: {path}: {name}")
        names.add(name)
    return declarations, exports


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


def opening_macro(directive, argument):
    if directive == "if":
        match = PRESENCE_TEST.fullmatch(argument)
        return (match[1] or match[2]) if match else None
    return argument


def check_public_conditionals(path, source, directives):
    guard = None
    if len(directives) >= 2:
        opening, definition = directives[:2]
        macro = opening[2].strip()
        if (opening[1] == "ifndef" and INCLUDE_GUARD.fullmatch(macro)
                and definition[1] == "define" and definition[2].strip() == macro
                and not source[:opening.start()].strip() and not source[opening.end():definition.start()].strip()):
            guard = macro

    stack = []
    for i, match in enumerate(directives):
        directive, argument = match[1], match[2].strip()
        if directive in {"if", "ifdef", "ifndef"}:
            macro = opening_macro(directive, argument)
            if macro not in CONDITIONAL_MACROS and not (i == 0 and guard is not None and macro == guard):
                raise ValueError(f"public-conditional: {path}: unsupported #{directive} {argument}")
            stack.append((macro, match.end()))
        elif directive in {"elif", "elifdef", "elifndef"}:
            raise ValueError(f"public-conditional: {path}: unsupported #{directive} {argument}")
        elif directive in {"else", "endif"} and stack:
            macro, start = stack.pop()
            body = source[start:match.start()].strip()
            if macro == "__cplusplus" and (directive != "endif" or not re.fullmatch(r'extern\s+"C"\s*\{|\}', body)):
                raise ValueError(f"public-conditional: {path}: __cplusplus may only wrap C linkage")
            if macro == FIXTURE_MACRO and not re.fullmatch(
                r"(?:#|%:)\s*define\s+KHAOZ_API(?:\s+__declspec\s*\(\s*dllexport\s*\))?", body
            ):
                raise ValueError(f"public-conditional: {path}: {FIXTURE_MACRO} may only select export decoration")
            if macro == guard and (directive != "endif" or source[match.end():].strip()):
                raise ValueError(f"public-conditional: {path}: the include guard must wrap the entire header")
            if directive == "else":
                stack.append((macro, match.end()))
    return guard


def read_public_header(path):
    data = path.read_bytes()
    if invalid := re.search(rb"[^\t\n\v\f\x20-\x7e]", data):
        raise ValueError(f"public-header-byte: {path}: offset={invalid.start()} byte=0x{invalid[0][0]:02x}")
    return data.decode("ascii")


def validate_public_header(include_root, path, contents):
    source = public_c_tokens(contents)
    check_vendor_tokens(path, DIRECTIVE.sub("", source))
    directives = list(DIRECTIVE.finditer(source))
    guard = check_public_conditionals(path, source, directives)
    for i, match in enumerate(directives):
        directive, argument = match[1], match[2].strip()
        if directive not in {"include", "include_next", "import"}:
            check_vendor_tokens(path, argument)
            if directive in {"define", "undef"}:
                names = argument.partition("(")[0].split()
                if not names:
                    raise ValueError(f"public-conditional: {path}: missing macro name in #{directive}")
                name = names[0]
                if name in CONDITIONAL_MACROS:
                    raise ValueError(f"public-conditional: {path}: cannot change {name}")
                if INCLUDE_GUARD.fullmatch(name) and not (i == 1 and name == guard and directive == "define"):
                    raise ValueError(f"public-conditional: {path}: {name} must be defined by its own include guard")
                if directive == "define":
                    require_engine_name(path, name, ENGINE_CONSTANT)
            continue

        include = INCLUDE.fullmatch(argument) if directive == "include" else None
        if include is None:
            raise ValueError(f"unrecognized public include: {path}: {argument}")
        name = include[1] or include[2]
        if VENDOR_NAME.search(name) or "third_party" in Path(name).parts:
            raise ValueError(f"vendor-include: {path}: {name}")
        if include[2] and name in {"stddef.h", "stdint.h", "stdbool.h"}:
            continue
        parents = (path.parent, include_root) if include[1] else (include_root,)
        for parent in parents:
            candidate = (parent / name).resolve()
            if candidate.is_relative_to(include_root) and candidate.is_file():
                break
        else:
            raise ValueError(f"public include escapes the ABI header tree or is missing: {path}: {name}")
    return guard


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
    area_headers = {include_root / "khaoz" / f"khaoz_{area}.h" for area in AREAS}
    public_headers = {path for path in include_root.rglob("*") if path.is_file()} | area_headers | {umbrella}
    headers = {path: read_public_header(path) for path in sorted(public_headers)}
    guards = {}
    for header, contents in headers.items():
        # Clang's MSVC target leaves C11 trigraphs untranslated.
        for spelling in dict.fromkeys((expand_trigraphs(contents), contents)):
            guard = validate_public_header(include_root, header, spelling)
            if guard is not None and guards.setdefault(guard, header) != header:
                raise ValueError(f"public-conditional: {header}: {guard} is also used by {guards[guard]}")

    declarations = set()
    target_exports = {}
    for rid, target in C_TARGETS.items():
        target_declarations, target_exports[rid] = c_declarations(include_root, umbrella, headers, rid, target)
        declarations.update(target_declarations)
    for path, kind, name in sorted(declarations):
        require_engine_name(path, name, ENGINE_CONSTANT if kind == "EnumConstantDecl" else ENGINE_NAME)

    for rid, declared_exports in target_exports.items():
        for area, expected in exports.items():
            header = include_root / "khaoz" / f"khaoz_{area}.h"
            compare(f"{rid} {area} C declarations", expected, declared_exports.get(header, set()))
        for header in sorted(declared_exports.keys() - area_headers):
            compare(f"{rid} exports outside the ABI areas in {header}", set(), declared_exports[header])

    for area, expected in exports.items():
        managed = interop / f"KhaozNative.{area.capitalize()}.g.cs"
        compare(f"{area} generated imports", expected, generated_exports(managed))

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
            if rid not in C_TARGETS:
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
