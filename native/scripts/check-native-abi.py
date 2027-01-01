#!/usr/bin/env python3
"""Verify the engine-owned C and C# ABI and the complete linked export set."""

import argparse
import json
import os
import re
import shutil
import subprocess
import sys
from pathlib import Path, PureWindowsPath

from native_binary_identity import check_binary_identity


AREA_ENTRY = re.compile(r"([a-z][a-z0-9_]*) ([a-z][a-z0-9_]*)")
C_TARGETS = {
    "osx-arm64": "arm64-apple-macosx15.0",
    "win-x64": "x86_64-pc-windows-msvc",
    "linux-x64": "x86_64-unknown-linux-gnu",
    "linux-arm64": "aarch64-unknown-linux-gnu",
}
ENGINE_NAME = re.compile(r"khaoz_[a-z0-9_]+")
VENDOR_NAME = re.compile(
    r"(?i:\b\w*(?:jolt|jph)\w*\b|\b(?:BodyID|SubShapeID|ObjectLayer|BroadPhaseLayer|RVec3|RMat44|PhysicsSystem)\b)"
    r"|\b(?:Vk|VK_|vk|volk|Volk|Vma|VMA_|vma|MTL|CA|NS|SDL_|ma_|stbi_|ogg_|vorbis_)\w*"
    r"|(?i:\b(?:vulkan|metal|SDL3)\b)",
)
COMMENTS_OR_STRINGS = re.compile(r'/\*.*?\*/|//[^\n]*|"(?:\\.|[^"\\])*"|\'(?:\\.|[^\'\\])*\'', re.S)
C_LINE_PART = re.compile(r"""//.*|/\*.*?\*/|"[^"]*"|'[^']*'|/\*|\*/|["']""")
LOCAL_INCLUDE = re.compile(r'#include "(khaoz_[a-z0-9_]+\.h)"')
PUBLIC_DEFINE = re.compile(r"#define (KHAOZ_[A-Z0-9_]+)(?: .+)?")
VISIBILITY = re.compile(r'(?:visibility|__visibility__)\s*\(\s*"(default|hidden|protected|internal)"\s*\)')
INCLUDE_TRACE = re.compile(r"^\.+ (.+)$", re.M)
INCLUDE_GUARD = re.compile(r"KHAOZ_[A-Z0-9_]+_H")
FIXTURE_MACRO = "KHAOZ_NATIVE_FIXTURE_BUILD"
WINDOWS_IF = "#if defined(_WIN32)"
FIXTURE_IF = f"#if defined({FIXTURE_MACRO})"
LINKAGE_IF = "#ifdef __cplusplus"
FIXTURE_EXPORT_DEFINITION = "#define KHAOZ_API __declspec(dllexport)"
FIXTURE_EXPORT_BODY = (FIXTURE_EXPORT_DEFINITION, "#else", "#define KHAOZ_API", "#endif")
DLL_EXPORT_TOKEN = re.compile(r"\b(?:__)?dllexport(?:__)?\b")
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
        source,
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


def check_token_kinds(root):
    """A token opens the one table whose number it carries, so no two kinds may share a number."""
    def kinds(name, path):
        body = re.search(rf"enum class {name} : \w+ \{{(.*?)\}};", uncomment((root / path).read_text(encoding="utf-8")), re.S)
        if body is None:
            raise ValueError(f"token-kind: {path} has no enum {name}")
        for member in filter(str.strip, split_enum_members(body[1])):
            match = re.fullmatch(r"\s*(\w+)\s*=\s*(0[xX][0-9a-fA-F]+|\d+)[uUlL]*\s*", member)
            if match is None:
                raise ValueError(f"token-kind: {path}: {member.strip()} needs a number of its own")
            yield match[1], int(match[2], 0)

    physics = {number: name for name, number in kinds("HandleKind", "native/src/physics/world/handle_table.hpp")}
    owners = {}
    for name, tag in kinds("token_kind", "native/src/abi/worldstore_tokens.hpp"):
        if tag & ((1 << 36) - 1):
            raise ValueError(f"token-kind: {name} uses bits 0 to 35, which count the tokens")
        if owner := physics.get(tag >> 36 & 0xF):
            raise ValueError(f"token-kind: {name} has the number of the physics kind {owner} in bits 36 to 39")
        if (owner := owners.setdefault(tag, name)) != name:
            raise ValueError(f"token-kind: {name} and {owner} share {tag:#x}")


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


def is_export_attribute(attr, windows, headers, fixture_exports, name):
    if attr["kind"] != ("DLLExportAttr" if windows else "VisibilityAttr"):
        return False

    # Clang's JSON retains the attribute spelling range across macro expansion.
    span = attr["range"]
    begin, end = (loc.get("spellingLoc", loc) for loc in (span["begin"], span["end"]))
    file = begin.get("file")
    if file and file == end.get("file"):
        path = Path(file).resolve()
        if (source := headers.get(path)) is not None:
            offset = begin["offset"]
            spelling = source[offset:end["offset"] + end["tokLen"]]
            if windows:
                line = source.count("\n", 0, offset) + 1
                if spelling == "dllexport" and fixture_exports.get(path) == line:
                    return True
            elif match := VISIBILITY.fullmatch(uncomment(spelling)):
                return match[1] == "default"
    if windows:
        raise ValueError(f"public-dllexport: {name}: attribute must come from the core fixture definition")
    raise ValueError(f"public-visibility: {name}: cannot resolve literal visibility")


def c_declarations(include_root, umbrella, public_headers, fixture_exports, rid, target):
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
        if not any(is_export_attribute(child, windows, public_headers, fixture_exports, name)
                   for child in decl.get("inner", ())):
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


def read_areas(root):
    path = root / "native/areas.txt"
    areas = {}
    for line in path.read_text(encoding="ascii").splitlines():
        match = AREA_ENTRY.fullmatch(line)
        if not match:
            raise ValueError(f"invalid native area manifest entry: {path}: {line}")
        area, domain = match.groups()
        if area in areas or (area == "core") != (domain == "core"):
            raise ValueError(f"invalid native area ownership: {path}: {line}")
        areas[area] = domain
    if "core" not in areas:
        raise ValueError(f"no core area: {path}")
    return areas


def export_lists(root, manifest):
    areas = {}
    all_exports = set()
    for area in manifest:
        path = root / "native/exports" / f"{area}.txt"
        entries = path.read_text(encoding="ascii").splitlines()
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


def read_public_header(path):
    data = path.read_bytes()
    if invalid := re.search(rb"[^\n\x20-\x7e]", data):
        raise ValueError(f"public-header-byte: {path}: offset={invalid.start()} byte=0x{invalid[0][0]:02x}")
    return data.decode("ascii")


def declaration_text(line, location):
    def code_part(match):
        token = match[0]
        if token in {"/*", "*/", "'", '"'}:
            raise ValueError(f"public-header-line: {location}")
        return " " if token.startswith("/") else token

    return C_LINE_PART.sub(code_part, line).strip()


def public_lines(path, contents):
    for number, raw in enumerate(contents.split("\n"), 1):
        line = raw.strip(" \t")
        location = f"{path}:{number}"
        if pragma := re.search(r"\b(?:_Pragma|__pragma)\b", line):
            raise ValueError(f"public-header-line: {location}: {pragma[0]}")
        if any(token in line for token in ("\\", "??", "%:")) or "#" in line[1:]:
            raise ValueError(f"public-header-line: {location}")
        if line.startswith("#"):
            if any(marker in line for marker in ("//", "/*", "*/")):
                raise ValueError(f"public-header-line: {location}")
        else:
            line = declaration_text(line, location)
        if line:
            yield number, line


def validate_public_header(include_root, path, contents):
    lines = list(public_lines(path, contents))
    guard = None
    if len(lines) >= 2:
        directive, _, macro = lines[0][1].partition(" ")
        if directive == "#ifndef" and INCLUDE_GUARD.fullmatch(macro) and lines[1][1] == f"#define {macro}":
            guard = macro

    stack = []
    fixture_export_line = None
    for index, (number, line) in enumerate(lines):
        failure = f"public-header-line: {path}:{number}: {line}"
        if DLL_EXPORT_TOKEN.search(line) and number != fixture_export_line:
            raise ValueError(f"public-dllexport: {path}:{number}: export outside the core fixture definition")
        if not line.startswith("#"):
            check_vendor_tokens(path, line)
        elif line == FIXTURE_IF:
            body = tuple(text for _, text in lines[index + 1:index + 5])
            if (path != include_root / "khaoz/khaoz_core.h" or fixture_export_line is not None
                    or not stack or lines[stack[-1][1]][1] != WINDOWS_IF or body != FIXTURE_EXPORT_BODY):
                raise ValueError(f"public-dllexport: {path}:{number}: invalid core fixture definition")
            fixture_export_line = lines[index + 1][0]
            stack.append((line, index))
        elif (index == 0 and guard is not None) or line in {WINDOWS_IF, LINKAGE_IF}:
            stack.append((line, index))
        elif line in {"#else", "#endif"} and stack:
            opening, start = stack.pop()
            if opening == LINKAGE_IF:
                body = " ".join(text for _, text in lines[start + 1:index])
                if line != "#endif" or not re.fullmatch(r'extern\s+"C"\s*\{|\}', body):
                    raise ValueError(failure)
            elif opening.startswith("#ifndef ") and (line != "#endif" or index != len(lines) - 1):
                raise ValueError(failure)
            if line == "#else":
                stack.append((opening, index))
        elif definition := PUBLIC_DEFINE.fullmatch(line):
            name = definition[1]
            if name == FIXTURE_MACRO or (INCLUDE_GUARD.fullmatch(name) and (name != guard or index != 1)):
                raise ValueError(failure)
            check_vendor_tokens(path, line)
        elif line == "#include <stdint.h>":
            continue
        elif line.startswith("#include ") and VENDOR_NAME.search(line):
            raise ValueError(f"vendor-include: {path}:{number}: {line}")
        elif include := LOCAL_INCLUDE.fullmatch(line):
            candidates = (directory / include[1] for directory in (path.parent, include_root))
            target = next((candidate for candidate in candidates if candidate.is_file()), None)
            if target is None or not target.resolve().is_relative_to(include_root):
                raise ValueError(failure)
        else:
            raise ValueError(failure)
    if stack:
        raise ValueError(f"public-header-line: {path}: unterminated {stack[-1][0]}")
    return guard, fixture_export_line


def check_c_assertions(include_root, target, checks):
    clang = os.environ.get("CLANG") or "clang"
    subprocess.run(
        [clang, "-x", "c", "-std=c11", "-pedantic-errors", "-ffreestanding", f"--target={target}",
         "-fsyntax-only", "-I", include_root, "-"],
        input="\n".join(checks) + "\n", check=True, capture_output=True, text=True,
    )


def check_platform_reasons(include_root, target):
    check_c_assertions(include_root, target, [
        '#include "khaoz/khaoz_platform.h"',
        '_Static_assert(KHAOZ_PLATFORM_REASON_WINDOW_LEASED == 11, "platform-reason-window-leased");',
    ])


def check_gpu_call_layouts(include_root, target):
    layouts = {
        "khaoz_gpu_device_desc_v2": (64, {"legacy": 0, "frames_in_flight": 56, "reserved": 60}),
        "khaoz_gpu_dynamic_offset_refusal": (24, {
            "ring_base": 0,
            "range_offset": 8,
            "caller_offset": 12,
            "range_bytes": 16,
            "segment_stride": 20,
        }),
        "khaoz_gpu_refusal": (112, {"dynamic_offset": 80, "device_name": 104}),
        "khaoz_gpu_trace_arm_desc": (32, {"size": 0, "version": 4, "has_arm": 8, "take_arm": 16, "context": 24}),
        "khaoz_gpu_device_diagnostic_desc": (80, {
            "size": 0,
            "version": 4,
            "legacy": 8,
            "backend": 64,
            "diagnostic_features": 68,
            "frames_in_flight": 72,
        }),
        "khaoz_gpu_borrowed_window_desc": (32, {
            "size": 0, "version": 4, "kind": 8, "reserved": 12, "window": 16, "display_or_module": 24,
        }),
        "khaoz_gpu_device_windowed_desc": (136, {
            "size": 0, "version": 4, "width": 8, "height": 12, "flags": 16, "reserved": 20, "window": 24, "startup": 56,
        }),
        "khaoz_gpu_presentation_snapshot": (80, {
            "size": 0, "version": 4, "framebuffer": 8, "generation": 16, "sequence": 24, "acquisitions": 32,
            "image_submissions": 40, "presents": 48, "width": 56, "height": 60, "format": 64, "flags": 68,
            "driver_result": 72, "reserved": 76,
        }),
        "khaoz_gpu_presentation_snapshot_v2": (176, {
            "legacy": 0, "present_attempts": 80, "present_result": 88, "graphics_queue_family": 92,
            "present_queue_family": 96, "driver_id": 100, "api_version": 104, "present_mode": 108, "driver_uuid": 112,
            "instance_api_version": 128, "instance_features": 132, "device_features": 136,
            "supported_mode_count": 140, "supported_modes": 144,
        }),
        "khaoz_gpu_presentation_config": (28, {
            "size": 0, "version": 4, "fields": 8, "width": 12, "height": 16, "vsync": 20, "capture": 24,
        }),
        "khaoz_gpu_timestamp_pool_desc": (12, {
            "size": 0,
            "version": 4,
            "capacity": 8,
        }),
        "khaoz_gpu_timestamp_command_desc": (24, {
            "size": 0,
            "version": 4,
            "pool": 8,
            "operation": 16,
            "value": 20,
        }),
        "khaoz_gpu_timestamp_resolve_desc": (32, {
            "size": 0,
            "version": 4,
            "fence": 8,
            "ticks": 16,
            "tick_capacity": 24,
        }),
        "khaoz_gpu_timestamp_resolve_result": (24, {
            "size": 0,
            "version": 4,
            "status": 8,
            "written_ticks": 12,
            "period_bits": 16,
        }),
        "khaoz_gpu_diagnostic_read_desc": (48, {
            "size": 0,
            "version": 4,
            "kind": 8,
            "byte_capacity": 12,
            "bytes": 16,
            "max_executables": 24,
            "max_statistics_per_executable": 28,
            "max_total_statistics": 32,
            "max_text_utf8_bytes": 36,
            "max_compiler_flags_utf8_bytes": 40,
            "max_enumeration_attempts": 44,
        }),
        "khaoz_gpu_diagnostic_read_result": (24, {
            "size": 0,
            "version": 4,
            "status": 8,
            "reason": 12,
            "written_bytes": 16,
            "required_bytes": 20,
        }),
        "khaoz_gpu_attachment_sample_counts": (16, {"color": 0, "sampled_color": 4, "depth": 8, "sampled_depth": 12}),
        "khaoz_gpu_device_counters": (80, {
            "size": 0, "version": 4, "frames_begun": 8, "drain_count": 16, "drain_ns": 24,
            "backpressure_stall_count": 32, "backpressure_stall_ns": 40, "off_timeline_deferred": 48,
            "off_timeline_outstanding": 56, "acquire_wait_count": 64, "acquire_wait_ns": 72,
        }),
        "khaoz_gpu_device_info_v3": (864, {
            "size": 0, "version": 4, "legacy": 8, "max_fragment_storage_buffers": 316,
            "max_storage_buffer_range_bytes": 320, "features": 324, "sample_count_mask": 328,
            "timestamp_valid_bits": 332, "timestamp_period_bits": 336, "diagnostics_available": 344,
            "storage_texture_formats": 348, "attachment_samples": 352,
        }),
        "khaoz_gpu_device_info_v4": (880, {
            "size": 0, "version": 4, "backend": 8, "reserved": 12, "capabilities": 16,
        }),
        "khaoz_gpu_framebuffer_info": (276, {
            "size": 0, "version": 4, "color_count": 8, "color_formats": 12, "depth_format": 268, "sample_count": 272,
        }),
        "khaoz_gpu_texture_resolve_desc": (32, {
            "size": 0, "version": 4, "source": 8, "destination": 16, "preserve_source": 24,
        }),
        "khaoz_gpu_compiler_read_counts": (32, {
            "size": 0, "version": 4, "flags": 8, "executable_count": 12, "total_statistics": 16,
            "refused_executable_index": 24, "refused_count": 28,
        }),
        "khaoz_gpu_device_diagnostic_info": (32, {
            "size": 0, "version": 4, "driver_version": 8, "capture_flags": 12, "adapter_id": 16,
        }),
        "khaoz_gpu_pipeline_cache_info": (56, {
            "size": 0, "version": 4, "vendor_id": 8, "device_id": 12, "driver_version": 16, "reserved": 20,
            "cache_uuid": 24, "required_bytes": 40, "written_bytes": 48,
        }),
        "khaoz_gpu_device_loss": (536, {
            "size": 0, "version": 4, "lost": 8, "driver_result": 12, "driver_call": 16, "detail": 24,
        }),
        "khaoz_gpu_device_memory": (64, {
            "size": 0, "version": 4, "buffer_payload_bytes": 8, "texture_payload_bytes": 16,
            "staging_capacity_bytes": 24, "peak_payload_bytes": 32, "resource_count": 40, "committed_bytes": 48,
            "architecture": 56, "live_allocation_count": 60,
        }),
        "khaoz_gpu_pipeline_witness_desc": (24, {
            "size": 0, "version": 4, "json": 8, "json_bytes": 16,
        }),
    }
    checks = [
        '#include "khaoz/khaoz_gpu.h"',
        '_Static_assert(KHAOZ_GPU_REASON_BACKEND_UNAVAILABLE == 118, "gpu-backend-unavailable-reason");',
        '_Static_assert(KHAOZ_GPU_REASON_DIAGNOSTIC_BUDGET == 119, "gpu-diagnostic-budget-reason");',
        '_Static_assert(KHAOZ_GPU_DIAGNOSTIC_MAX_BYTES == 1048576u, "gpu-diagnostic-byte-limit");',
        '_Static_assert(KHAOZ_GPU_REASON_TEXTURE_FORMAT_USAGE == 120, "gpu-texture-format-usage-reason");',
        '_Static_assert(KHAOZ_GPU_REASON_MULTISAMPLED_TRANSFER_IMAGE == 121, "gpu-multisampled-transfer-image-reason");',
        '_Static_assert(KHAOZ_GPU_ALLOCATION_COUNT_UNKNOWN == 0xffffffffu, "gpu-allocation-count-unknown");',
        '_Static_assert(KHAOZ_GPU_WINDOW_WIN32 == 1, "gpu-window-win32");',
        '_Static_assert(KHAOZ_GPU_WINDOW_XLIB == 2, "gpu-window-xlib");',
        '_Static_assert(KHAOZ_GPU_WINDOW_WAYLAND == 3, "gpu-window-wayland");',
        '_Static_assert(KHAOZ_GPU_WINDOW_COCOA == 4, "gpu-window-cocoa");',
        '_Static_assert(KHAOZ_GPU_WINDOW_PLATFORM == 5, "gpu-window-platform");',
        '_Static_assert(sizeof(khaoz_gpu_adapter) == 48, "gpu-adapter-size");',
        '_Static_assert(__builtin_offsetof(khaoz_gpu_adapter, window_reason) == 40, "gpu-adapter-window-reason");',
        '_Static_assert(__builtin_offsetof(khaoz_gpu_adapter, api_version) == 44, "gpu-adapter-api-version");',
        '_Static_assert(KHAOZ_GPU_WINDOW_ADMISSION_ONLY == 4, "gpu-window-admission-only");',
        '_Static_assert(KHAOZ_GPU_WINDOW_ADAPTER_SWAPCHAIN == 1, "gpu-window-adapter-swapchain");',
        '_Static_assert(KHAOZ_GPU_WINDOW_ADAPTER_PRESENT_QUEUE == 2, "gpu-window-adapter-present-queue");',
        '_Static_assert(KHAOZ_GPU_WINDOW_ADAPTER_SURFACE_PROFILE == 4, "gpu-window-adapter-surface-profile");',
        '_Static_assert(KHAOZ_GPU_WINDOW_ADAPTER_PRESENT_COMPLETION == 8, "gpu-window-adapter-present-completion");',
        '_Static_assert(KHAOZ_GPU_WINDOW_DEVICE_KHR_PRESENT_FENCE == 16, "gpu-window-device-khr-present-fence");',
        '_Static_assert(KHAOZ_GPU_WINDOW_DEVICE_EXT_PRESENT_FENCE == 32, "gpu-window-device-ext-present-fence");',
        '_Static_assert(KHAOZ_GPU_WINDOW_DEVICE_PRESENT_QUEUE_IDLE == 64, "gpu-window-device-present-queue-idle");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_ADAPTERS_REJECTED == 137, "gpu-reason-window-adapters-rejected");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_SELECTION_DECLINED == 138, "gpu-reason-window-selection-declined");',
        '_Static_assert(KHAOZ_GPU_PRESENTATION_VSYNC == 1, "gpu-presentation-vsync");',
        '_Static_assert(KHAOZ_GPU_PRESENTATION_DRAWABLE == 2, "gpu-presentation-drawable");',
        '_Static_assert(KHAOZ_GPU_PRESENTATION_CAPTURE_SUPPORTED == 4, "gpu-presentation-capture-supported");',
        '_Static_assert(KHAOZ_GPU_PRESENTATION_CAPTURE_ENABLED == 8, "gpu-presentation-capture-enabled");',
        '_Static_assert(KHAOZ_GPU_PRESENTATION_RECREATE_PENDING == 16, "gpu-presentation-recreate-pending");',
        '_Static_assert(KHAOZ_GPU_PRESENTATION_SURFACE_LOST == 32, "gpu-presentation-surface-lost");',
        '_Static_assert(KHAOZ_GPU_PRESENTATION_CAPTURE_REQUESTED == 64, "gpu-presentation-capture-requested");',
        '_Static_assert(KHAOZ_GPU_PRESENTATION_FIELD_EXTENT == 1, "gpu-presentation-field-extent");',
        '_Static_assert(KHAOZ_GPU_PRESENTATION_FIELD_VSYNC == 2, "gpu-presentation-field-vsync");',
        '_Static_assert(KHAOZ_GPU_PRESENTATION_FIELD_CAPTURE == 4, "gpu-presentation-field-capture");',
        '_Static_assert(_Generic(((khaoz_gpu_presentation_config*)0)->capture, uint32_t: 1, default: 0), '
        '"gpu-presentation-config-capture-type");',
        '_Static_assert(_Generic(((khaoz_gpu_presentation_snapshot*)0)->driver_result, int32_t: 1, default: 0), '
        '"gpu-presentation-driver-result-signed");',
        '_Static_assert(_Generic(((khaoz_gpu_presentation_snapshot_v2*)0)->present_result, '
        'int32_t: 1, default: 0), "gpu-presentation-result-signed");',
        '_Static_assert(_Generic(&((khaoz_gpu_presentation_snapshot_v2*)0)->driver_uuid, '
        'uint8_t(*)[16]: 1, default: 0), "gpu-presentation-driver-uuid-type");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_FRAME_UNAVAILABLE == 139, "gpu-reason-window-frame-unavailable");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_FRAME_STALE == 140, "gpu-reason-window-frame-stale");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_FRAMEBUFFER_OWNED == 141, "gpu-reason-window-framebuffer-owned");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY == 142, "gpu-reason-window-queue-busy");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_PRESENT_COMPLETION == 143, "gpu-reason-window-present-completion");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE == 144, "gpu-reason-window-close-inconclusive");',
        '_Static_assert(KHAOZ_GPU_REASON_SWAPCHAIN_NOT_COPYABLE == 145, "gpu-reason-swapchain-not-copyable");',
        '_Static_assert(KHAOZ_GPU_REASON_SWAPCHAIN_NOT_BOUND == 146, "gpu-reason-swapchain-not-bound");',
        '_Static_assert(KHAOZ_GPU_REASON_SWAPCHAIN_COPY_SHAPE == 147, "gpu-reason-swapchain-copy-shape");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_COCOA_VIEW_MISSING == 148, "gpu-reason-window-cocoa-view-missing");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_COCOA_LAYER_UNAVAILABLE == 149, "gpu-reason-window-cocoa-layer-unavailable");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_COCOA_PRESENTATION_IN_USE == 150, "gpu-reason-window-cocoa-presentation-in-use");',
        '_Static_assert(_Generic(&khaoz_gpu_device_drain_for_close, '
        'khaoz_status(KHAOZ_CALL *)(khaoz_gpu_handle, uint64_t, khaoz_gpu_refusal*): 1, default: 0), '
        '"gpu-close-drain-signature");',
        '_Static_assert(_Generic(((khaoz_gpu_trace_arm_desc*)0)->has_arm, '
        'uint32_t(KHAOZ_CALL *)(void*): 1, default: 0), "gpu-trace-arm-observation-signature");',
        '_Static_assert(_Generic(((khaoz_gpu_trace_arm_desc*)0)->take_arm, '
        'const char*(KHAOZ_CALL *)(void*): 1, default: 0), "gpu-trace-arm-claim-signature");',
        '_Static_assert(_Generic(&khaoz_gpu_device_frame_boundary_with_trace, '
        'khaoz_status(KHAOZ_CALL *)(khaoz_gpu_handle, const khaoz_gpu_trace_arm_desc*, khaoz_gpu_refusal*): 1, default: 0), '
        '"gpu-frame-boundary-trace-signature");',
        '_Static_assert(KHAOZ_GPU_WINDOW_VSYNC == 1, "gpu-window-vsync");',
        '_Static_assert(KHAOZ_GPU_WINDOW_DRAWABLE_AVAILABLE == 2, "gpu-window-drawable-available");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_KIND == 125, "gpu-reason-window-kind");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_HANDLES == 126, "gpu-reason-window-handles");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_KIND_UNSUPPORTED == 127, "gpu-reason-window-kind-unsupported");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_THREAD == 128, "gpu-reason-window-thread");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_PRESENTATION_UNAVAILABLE == 129, "gpu-reason-window-presentation-unavailable");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_COCOA_UNAVAILABLE == 130, "gpu-reason-window-cocoa-unavailable");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_SURFACE_UNAVAILABLE == 131, "gpu-reason-window-surface-unavailable");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_PLATFORM_LEASE_UNAVAILABLE == 132, "gpu-reason-window-platform-lease-unavailable");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_INSTANCE_EXTENSION == 133, "gpu-reason-window-instance-extension");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_SWAPCHAIN_EXTENSION == 134, "gpu-reason-window-swapchain-extension");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_PRESENT_QUEUE == 135, "gpu-reason-window-present-queue");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_SURFACE_PROFILE == 136, "gpu-reason-window-surface-profile");',
        '_Static_assert(_Generic(&khaoz_gpu_device_frame_boundary, '
        'khaoz_status(KHAOZ_CALL*)(uint64_t, khaoz_gpu_refusal*): 1, default: 0), '
        '"gpu-frame-boundary-signature");',
        '_Static_assert(_Generic(&khaoz_gpu_device_read_counters, '
        'khaoz_status(KHAOZ_CALL*)(uint64_t, khaoz_gpu_device_counters*, khaoz_gpu_refusal*): 1, default: 0), '
        '"gpu-device-read-counters-signature");',
        '_Static_assert(_Generic(&khaoz_gpu_device_describe_v3, '
        'khaoz_status(KHAOZ_CALL*)(uint64_t, khaoz_gpu_device_info_v3*, khaoz_gpu_refusal*): 1, default: 0), '
        '"gpu-describe-v3-signature");',
        '_Static_assert(_Generic(&khaoz_gpu_device_describe_v4, '
        'khaoz_status(KHAOZ_CALL*)(uint64_t, khaoz_gpu_device_info_v4*, khaoz_gpu_refusal*): 1, default: 0), '
        '"gpu-describe-v4-signature");',
        '_Static_assert(_Generic(((khaoz_gpu_device_info_v4*)0)->backend, uint32_t: 1, default: 0), '
        '"gpu-describe-v4-backend-type");',
        '_Static_assert(KHAOZ_GPU_BACKEND_VULKAN == 0, "gpu-describe-v4-vulkan");',
        '_Static_assert(KHAOZ_GPU_BACKEND_METAL == 1, "gpu-describe-v4-metal");',
        '_Static_assert(_Generic(&khaoz_gpu_framebuffer_describe, '
        'khaoz_status(KHAOZ_CALL*)(uint64_t, uint64_t, khaoz_gpu_framebuffer_info*, khaoz_gpu_refusal*): 1, default: 0), '
        '"gpu-framebuffer-describe-signature");',
        '_Static_assert(_Generic(&khaoz_gpu_commands_resolve_texture, '
        'khaoz_status(KHAOZ_CALL*)(uint64_t, uint64_t, const khaoz_gpu_texture_resolve_desc*, khaoz_gpu_refusal*): '
        '1, default: 0), "gpu-resolve-signature");',
        '_Static_assert(_Generic(&khaoz_gpu_device_create_v2, '
        'khaoz_status(KHAOZ_CALL*)(const khaoz_gpu_device_diagnostic_desc*, uint64_t*, khaoz_gpu_refusal*): 1, default: 0), '
        '"gpu-device_create_v2-signature");',
        '_Static_assert(_Generic(&khaoz_gpu_device_create_windowed, '
        'khaoz_status(KHAOZ_CALL*)(const khaoz_gpu_device_windowed_desc*, uint64_t*, khaoz_gpu_refusal*): 1, '
        'default: 0), "gpu-device-create-windowed-signature");',
        '_Static_assert(_Generic(&khaoz_gpu_device_read_presentation, '
        'khaoz_status(KHAOZ_CALL*)(uint64_t, khaoz_gpu_presentation_snapshot*, khaoz_gpu_refusal*): 1, '
        'default: 0), "gpu-device-read-presentation-signature");',
        '_Static_assert(_Generic(&khaoz_gpu_device_configure_presentation, '
        'khaoz_status(KHAOZ_CALL*)(uint64_t, const khaoz_gpu_presentation_config*, khaoz_gpu_refusal*): 1, '
        'default: 0), "gpu-device-configure-presentation-signature");',
        '_Static_assert(_Generic(&khaoz_gpu_commands_copy_swapchain_color, '
        'khaoz_status(KHAOZ_CALL*)(uint64_t, uint64_t, uint64_t, khaoz_gpu_refusal*): 1, '
        'default: 0), "gpu-commands-copy-swapchain-signature");',
        '_Static_assert(_Generic(&khaoz_gpu_timestamp_pool_create, '
        'khaoz_status(KHAOZ_CALL*)(uint64_t, const khaoz_gpu_timestamp_pool_desc*, uint64_t*, khaoz_gpu_refusal*): 1, default: 0), '
        '"gpu-timestamp_pool_create-signature");',
        '_Static_assert(_Generic(&khaoz_gpu_commands_timestamps, '
        'khaoz_status(KHAOZ_CALL*)(uint64_t, uint64_t, const khaoz_gpu_timestamp_command_desc*, khaoz_gpu_refusal*): 1, default: 0), '
        '"gpu-commands_timestamps-signature");',
        '_Static_assert(_Generic(&khaoz_gpu_timestamp_try_resolve, '
        'khaoz_status(KHAOZ_CALL*)(uint64_t, uint64_t, const khaoz_gpu_timestamp_resolve_desc*, khaoz_gpu_timestamp_resolve_result*, khaoz_gpu_refusal*): 1, default: 0), '
        '"gpu-timestamp_try_resolve-signature");',
        '_Static_assert(_Generic(&khaoz_gpu_pipeline_read_diagnostics, '
        'khaoz_status(KHAOZ_CALL*)(uint64_t, uint64_t, const khaoz_gpu_diagnostic_read_desc*, khaoz_gpu_diagnostic_read_result*, khaoz_gpu_refusal*): 1, default: 0), '
        '"gpu-pipeline_read_diagnostics-signature");',
        '_Static_assert(_Generic(&khaoz_gpu_pipeline_read_budgeted_diagnostics, '
        'khaoz_status(KHAOZ_CALL*)(uint64_t, uint64_t, const khaoz_gpu_diagnostic_read_desc*, '
        'khaoz_gpu_diagnostic_read_result*, khaoz_gpu_compiler_read_counts*, khaoz_gpu_refusal*): 1, default: 0), '
        '"gpu-pipeline_read_budgeted_diagnostics-signature");',
        '_Static_assert(_Generic(&khaoz_gpu_device_describe_diagnostics, '
        'khaoz_status(KHAOZ_CALL*)(uint64_t, khaoz_gpu_device_diagnostic_info*, khaoz_gpu_refusal*): 1, default: 0), '
        '"gpu-device_describe_diagnostics-signature");',
        '_Static_assert(KHAOZ_GPU_REASON_PIPELINE_CACHE_SEED == 151, "gpu-reason-pipeline-cache-seed");',
        '_Static_assert(_Generic(&khaoz_gpu_device_seed_pipeline_cache, '
        'khaoz_status(KHAOZ_CALL*)(uint64_t, const uint8_t*, uint64_t, khaoz_gpu_refusal*): 1, default: 0), '
        '"gpu-device_seed_pipeline_cache-signature");',
        '_Static_assert(_Generic(&khaoz_gpu_device_read_pipeline_cache, '
        'khaoz_status(KHAOZ_CALL*)(uint64_t, uint8_t*, uint64_t, khaoz_gpu_pipeline_cache_info*, '
        'khaoz_gpu_refusal*): 1, default: 0), "gpu-device_read_pipeline_cache-signature");',
        '_Static_assert(KHAOZ_GPU_REASON_WINDOW_SURFACE_LOST == 152, "gpu-reason-window-surface-lost");',
        '_Static_assert(KHAOZ_GPU_REASON_VALIDATION_LAYER_MISSING == 153, "gpu-reason-validation-layer-missing");',
        '_Static_assert(_Generic(&khaoz_gpu_device_read_loss, '
        'khaoz_status(KHAOZ_CALL*)(uint64_t, khaoz_gpu_device_loss*, khaoz_gpu_refusal*): 1, default: 0), '
        '"gpu-device_read_loss-signature");',
        '_Static_assert(KHAOZ_GPU_MEMORY_UNIFIED == 1 && KHAOZ_GPU_MEMORY_DISCRETE == 2, "gpu-memory-architecture");',
        '_Static_assert(_Generic(&khaoz_gpu_device_read_memory, '
        'khaoz_status(KHAOZ_CALL*)(uint64_t, khaoz_gpu_device_memory*, khaoz_gpu_refusal*): 1, default: 0), '
        '"gpu-device_read_memory-signature");',
        '_Static_assert(_Generic(&khaoz_gpu_graphics_pipeline_create_v2, '
        'khaoz_status(KHAOZ_CALL*)(uint64_t, const khaoz_gpu_graphics_pipeline_desc*, '
        'const khaoz_gpu_pipeline_witness_desc*, uint64_t*, khaoz_gpu_refusal*): 1, default: 0), '
        '"gpu-graphics_pipeline_create_v2-signature");',
    ]
    for record, (size, offsets) in layouts.items():
        checks.append(f'_Static_assert(sizeof({record}) == {size}, "gpu-refusal-layout: {record} size");')
        for member, offset in offsets.items():
            checks.append(f'_Static_assert(__builtin_offsetof({record}, {member}) == {offset}, '
                          f'"gpu-refusal-layout: {record}.{member} offset");')
    for identifier, value in {
        "KHAOZ_GPU_PIPELINE_LIMIT_STAGE_STORAGE_IMAGES": 10,
        "KHAOZ_GPU_PIPELINE_LIMIT_LAYOUT_STORAGE_IMAGES": 11,
    }.items():
        checks.append(f'_Static_assert({identifier} == {value}, "gpu-refusal-identifier: {identifier}");')
    check_c_assertions(include_root, target, checks)


def generated_exports(path):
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


def candidate_gpu_exports(path):
    source = uncomment(path.read_text(encoding="utf-8"))
    initializer = re.search(r"\bRequired\s*=\s*\[([^\]]*)\]\s*;", source)
    if initializer is None:
        raise ValueError(f"missing candidate GPU preflight list: {path}")
    entries = [entry.strip() for entry in initializer[1].strip().removesuffix(",").split(",")]
    names = set()
    for entry in entries:
        symbol = re.fullmatch(r"nameof\(\s*(khaoz_gpu_[a-z0-9_]+)\s*\)", entry)
        if symbol is None or symbol[1] in names:
            raise ValueError(f"unrecognized or duplicate candidate GPU preflight entry: {path}: {entry}")
        names.add(symbol[1])
    return names


def source_check(root, exports):
    include_root = (root / "native/include").resolve()
    interop = root / "native/managed"
    umbrella = include_root / "khaoz/khaoz_native.h"
    area_headers = {include_root / "khaoz" / f"khaoz_{area}.h" for area in exports}
    public_headers = {path for path in include_root.rglob("*") if path.is_file()} | area_headers | {umbrella}
    headers = {path: read_public_header(path) for path in sorted(public_headers)}
    guards = {}
    fixture_exports = {}
    for header, contents in headers.items():
        guard, fixture_export_line = validate_public_header(include_root, header, contents)
        if fixture_export_line is not None:
            fixture_exports[header] = fixture_export_line
        if guard is not None and guards.setdefault(guard, header) != header:
            raise ValueError(f"public-conditional: {header}: {guard} is also used by {guards[guard]}")

    declarations = set()
    target_exports = {}
    for rid, target in C_TARGETS.items():
        target_declarations, target_exports[rid] = c_declarations(include_root, umbrella, headers, fixture_exports, rid, target)
        declarations.update(target_declarations)
        if "gpu" in exports:
            check_gpu_call_layouts(include_root, target)
        if "platform" in exports:
            check_platform_reasons(include_root, target)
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

    if "worldstore" in exports:
        check_token_kinds(root)

    if "gpu" in exports:
        preflight = interop / "NativeGpuApi.cs"
        compare("candidate GPU preflight", exports["gpu"], candidate_gpu_exports(preflight))

    area_bindings = {interop / f"KhaozNative.{area.capitalize()}.g.cs" for area in exports}
    for managed in interop.rglob("*.g.cs"):
        if managed not in area_bindings:
            compare(f"imports outside the ABI areas in {managed}", set(), generated_exports(managed))


def tool_output(*command):
    return subprocess.run(command, check=True, capture_output=True, text=True, errors="replace").stdout


def dumpbin_path():
    if program := shutil.which("dumpbin"):
        return program
    if os.name == "nt":
        installer = Path(os.environ["ProgramFiles(x86)"]) / "Microsoft Visual Studio/Installer/vswhere.exe"
        pattern = str(PureWindowsPath("VC/Tools/MSVC/**/bin/Hostx64/x64/dumpbin.exe"))
        paths = tool_output(installer, "-latest", "-products", "*", "-requires",
                            "Microsoft.VisualStudio.Component.VC.Tools.x86.x64", "-find", pattern).splitlines()
        if paths:
            return paths[0]
    return "dumpbin"


def binary_exports(rid, library):
    if rid.startswith("osx-"):
        names = tool_output("nm", "-gUj", library).split()
        return {name.removeprefix("_") for name in names}
    if rid.startswith("linux-"):
        lines = tool_output("nm", "-D", "--defined-only", "--format=posix", library).splitlines()
        return {line.split()[0] for line in lines if line.strip()}

    output = tool_output(dumpbin_path(), "/NOLOGO", "/EXPORTS", library)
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
        if "[NONAME]" in columns:
            raise ValueError(f"unexpected ordinal-only PE export: {line.strip()}")
        if "(forwarded to " in line or (len(columns) > 3 and columns[3] == "="):
            raise ValueError(f"unexpected forwarded PE export: {line.strip()}")
        # DUMPBIN can append an equals annotation for a direct export with debug symbols.
        direct = re.fullmatch(r"\s*[0-9]+\s+[0-9A-Fa-f]+\s+[0-9A-Fa-f]{8}\s+([^\s=]+)(?:\s+=\s+.+)?\s*", line)
        if direct is None:
            raise ValueError(f"unrecognized PE export: {line.strip()}")
        exports.add(direct[1])
    return exports


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[2], help=argparse.SUPPRESS)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--source", action="store_true")
    mode.add_argument("--list-domains", action="store_true", help="Print the optional build domains from areas.txt")
    mode.add_argument("--binary", nargs=2, metavar=("RID", "LIBRARY"))
    parser.add_argument("--domains", default="", help="CMake's semicolon-separated KHAOZ_NATIVE_DOMAINS for --binary")
    parser.add_argument("--require-domains", action="store_true",
                        help="Require the selected domains in the binary and allow exports from other domains")
    args = parser.parse_args()
    if args.require_domains and (not args.binary or not args.domains):
        parser.error("--require-domains needs --binary and --domains")
    if not args.binary and args.domains:
        parser.error("--domains requires --binary")
    try:
        manifest = read_areas(args.root)
        optional_domains = set(manifest.values()) - {"core"}
        if args.list_domains:
            print(";".join(sorted(optional_domains)))
            return 0
        exports = export_lists(args.root, manifest)
        if args.source:
            source_check(args.root, exports)
            print("Verified native headers, generated imports and export lists.")
        else:
            rid, library = args.binary
            if rid not in C_TARGETS:
                raise ValueError(f"unsupported RID: {rid}")
            domains = set(args.domains.split(";")) if args.domains else set()
            if unknown := domains - optional_domains:
                raise ValueError(f"unknown optional native domains: {', '.join(sorted(unknown))}")
            expected = set().union(*(exports[area] for area, domain in manifest.items()
                                     if domain == "core" or domain in domains
                                     or (area == "worldmath" and "render" in domains)))
            if args.require_domains:
                check_binary_identity(rid, Path(library))
            actual = binary_exports(rid, library)
            compare(f"{rid} linked exports", expected, actual & expected if args.require_domains else actual)
            print(f"Verified {rid} linked exports.")
    except subprocess.CalledProcessError as error:
        print(f"check-native-abi: {error}: {error.stderr.strip()}", file=sys.stderr)
        return 1
    except (OSError, ValueError, KeyError) as error:
        print(f"check-native-abi: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
