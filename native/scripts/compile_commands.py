"""Read CMake compilation databases and tokenize compiler invocations."""

import json
import os
import re
import shlex
from pathlib import Path, PureWindowsPath


def read_compile_commands(contents):
    entries = json.loads(contents)
    if not isinstance(entries, list) or not entries:
        raise ValueError("expected a nonempty compilation database")
    return entries


def compile_source(entry):
    return (Path(entry.get("directory", "")) / entry["file"]).resolve()


def compile_target(entry):
    output = entry.get("output", "").replace("\\", "/")
    target = re.search(r"(?:^|/)CMakeFiles/([^/]+[.]dir)/", output)
    return target[1] if target else None


def is_msvc_driver(compiler):
    return PureWindowsPath(compiler).stem.casefold() in {"cl", "clang-cl"}


def windows_tokens(command):
    # Preserve Windows path separators while joining quoted operands to their options.
    tokens = shlex.shlex(command, posix=True)
    tokens.whitespace_split = True
    tokens.commenters = ""
    tokens.quotes = '"'
    tokens.escape = ""
    return tokens


def compile_arguments(entry, *, windows=None):
    if "arguments" in entry:
        arguments = entry["arguments"]
    elif windows is False:
        arguments = shlex.split(entry["command"])
    else:
        tokens = windows_tokens(entry["command"])
        compiler = next(tokens, None)
        if compiler and (windows or is_msvc_driver(compiler)):
            arguments = [compiler, *tokens]
        else:
            arguments = shlex.split(entry["command"])

    if (not isinstance(arguments, list) or not arguments or not arguments[0]
            or not all(isinstance(argument, str) for argument in arguments)):
        raise ValueError(f"{entry['file']}: missing compiler invocation")
    return arguments


def compiler_options(entry, rid):
    source = entry["file"]
    arguments = compile_arguments(entry, windows=rid == "win-x64")
    options = arguments[1:]
    if not options or any(option.startswith("@") for option in options):
        raise ValueError(f"{source}: expected expanded compiler options")
    if "--" in options:
        separator = options.index("--")
        if rid == "win-x64":
            directory = PureWindowsPath(entry.get("directory", ""))
            clang_cl = PureWindowsPath(arguments[0]).stem.casefold() == "clang-cl"
            if (not clang_cl or separator != len(options) - 2
                    or directory / options[-1] != directory / source):
                raise ValueError(f"{source}: unexpected option terminator for MSVC")
        options = options[:separator]
    return options


def same_path(path):
    """One spelling for a path. CMake writes forward slashes into its cache and backslashes into Ninja's commands."""
    return os.path.normcase(os.path.normpath(path))


def check_target_namespace(entry, arguments):
    """Refuse a compile whose object would hold something that is not in the key of ccache."""
    setting, _, folder = arguments[0].partition("=")
    output = same_path(Path(entry["directory"]) / entry["output"])
    if setting != "namespace" or not output.startswith(os.path.join(same_path(folder), "")):
        raise ValueError(f"{entry['file']}: {arguments[0]} does not name the folder of {entry['output']}")
    options = [f"/{argument[1:]}" if argument.startswith("-") else argument for argument in arguments[2:]]
    target = Path(folder).stem
    program_databases = {same_path(folder), same_path(Path(folder) / f"{target}.pdb")}
    for option in options:
        if option.startswith("/Fd") and same_path(Path(entry["directory"]) / option[3:]) not in program_databases:
            raise ValueError(f"{entry['file']}: ccache does not see that {option} is outside the folder of its target")
    # ccache passes a compile with a precompiled header on and stores nothing.
    if "/MP" in options and not any(option.startswith(("/Yc", "/Yu")) for option in options):
        raise ValueError(f"{entry['file']}: ccache does not see /MP, which the object records")


def unlaunch_compile_commands(build, entries, *, launcher=None, configured_ccache=False, require_launcher=False):
    cache = (build / "CMakeCache.txt").read_text(encoding="utf-8")
    settings = re.findall(r"^CMAKE_(?:C|CXX|OBJC|OBJCXX|ASM)_COMPILER(_LAUNCHER)?:\w+=(.+)$", cache, re.M)
    compilers = {same_path(value) for suffix, value in settings if not suffix}
    configured = {value for suffix, value in settings if suffix}
    allowed = {str(launcher)} if launcher else set()
    if configured_ccache:
        allowed = {value for value in configured if Path(value.partition(";")[0]).name in ("ccache", "ccache.exe")}
    if configured - allowed:
        raise ValueError("Native compiler launcher does not match the allowed ccache")
    programs = {same_path(program): bool(namespace) for program, _, namespace in
                (value.partition(";") for value in configured)}
    normalized = []
    for entry in entries:
        arguments = compile_arguments(entry, windows=os.name == "nt")
        program = same_path(arguments[0])
        if not require_launcher and program in compilers:
            normalized.append(entry)
            continue
        command = arguments[1:]
        if programs.get(program) and len(command) > 1:
            check_target_namespace(entry, command)
            command = command[1:]
        if program not in programs or not command or same_path(command[0]) not in compilers:
            raise ValueError(f"{entry['file']}: unexpected compiler or launcher {arguments[0]}")
        normalized.append({**{key: value for key, value in entry.items() if key != "command"}, "arguments": command})
    return normalized


def read_audit_database(path):
    entries = read_compile_commands(path.read_bytes())
    if path.name == "compile_commands.json" and (path.parent / "CMakeCache.txt").is_file():
        return unlaunch_compile_commands(path.parent, entries, configured_ccache=True)
    return entries
