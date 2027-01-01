"""Read and classify the executed compile operations in Ninja's shipping closure."""

import hashlib
import os
import re
import shlex
import subprocess
from pathlib import Path

from compile_commands import read_compile_commands, unlaunch_compile_commands, windows_tokens

COMPILE_RULE = re.compile(r"(?:C|CXX|OBJC|OBJCXX|ASM)_COMPILER__")
LINK_RULE = re.compile(r"(?:C|CXX|OBJC|OBJCXX|ASM)_(?:STATIC|SHARED|MODULE)_LIBRARY_LINKER__")
COMPILE_EVIDENCE = "qualified-compile-commands.json"
REMOVED_PROTOCOL_ATTRIBUTES = re.compile(rb'[ \t]*(?:frozen|deprecated-since)="[^"]*"')
CHECKPOINT = "src/physics/checkpoint"


def is_protocol_copy(copy, vendored):
    return copy.is_file() and copy.read_bytes() == REMOVED_PROTOCOL_ATTRIBUTES.sub(b"", vendored.read_bytes())


def wayland_generation_commands(build):
    cache = (build / "CMakeCache.txt").read_text(encoding="utf-8")
    if "WAYLAND_SCANNER:FILEPATH=/usr/bin/wayland-scanner" not in cache.splitlines():
        return set()

    sdl_build = build / "src/platform/sdl"
    protocols = build / "source/native/third_party/sdl3/wayland-protocols"
    command = ("cd", str(sdl_build), "&&", "/usr/bin/wayland-scanner")
    generated = sdl_build / "wayland-generated-protocols"
    copies = sdl_build / "wayland-protocols"
    return {
        (*command, "--strict", mode, str(copies / xml.name), str(generated / f"{xml.stem}-{suffix}"))
        for xml in protocols.glob("*.xml") if is_protocol_copy(copies / xml.name, xml)
        for mode, suffix in (("client-header", "client-protocol.h"), ("private-code", "protocol.c"))
    }


def checkpoint_identity_command(build, depfile):
    """The command that writes the checkpoint identity. CMake names its last file by a hash of the dependency file."""
    cache = (build / "CMakeCache.txt").read_text(encoding="utf-8")
    known = dict(re.findall(r"^(CMAKE_(?:BUILD_TYPE|COMMAND|CXX_COMPILER)|_Python3_EXECUTABLE):\w+=(.*)$", cache, re.M))
    native, folder = build / "source/native", build / CHECKPOINT
    output = folder / known["CMAKE_BUILD_TYPE"]
    named = hashlib.sha256(Path(depfile).as_posix().encode("utf-8")).hexdigest()
    return ("cd", *(["/D"] if os.name == "nt" else []), str(folder), "&&", known["CMAKE_COMMAND"],
            f"-DROOT={native.as_posix()}", f"-DBUILD={build.as_posix()}", f"-DCOMPILER={known['CMAKE_CXX_COMPILER']}",
            f"-DFOLDER={output.as_posix()}", f"-DCONFIGURATION={known['CMAKE_BUILD_TYPE']}", "-DMULTI_CONFIG=OFF",
            f"-DPYTHON={known['_Python3_EXECUTABLE']}",
            "-P", (native / CHECKPOINT / "write_identity.cmake").as_posix(), "&&", known["CMAKE_COMMAND"],
            "-E", "cmake_transform_depfile", "Ninja", "gccdepfile", str(native), str(native / CHECKPOINT), str(build),
            str(folder), str(output / "checkpoint_build.d"), str(build / f"CMakeFiles/d/{named}.d"))


def writes_checkpoint_identity(build, words):
    if len(words) < 2 or not (build / CHECKPOINT).is_dir():
        return False
    return same_spelling(words) == same_spelling(checkpoint_identity_command(build, words[-2]))


def command_words(command):
    """The words of a command of Ninja, on Windows without the shell around it."""
    if os.name != "nt":
        return tuple(shlex.split(command))
    shell = re.fullmatch(r'(?i)"?(?:[^"]*[\\/])?cmd\.exe"? /C "([^\r\n]+)"', command)
    return tuple(windows_tokens(shell[1])) if shell else ()


def same_spelling(words):
    """Windows takes either slash and any case, and CMake writes both slashes into one command."""
    return tuple(map(os.path.normcase, words))


def ninja_program(build):
    cache = (build / "CMakeCache.txt").read_text(encoding="utf-8")
    return re.search(r"^CMAKE_MAKE_PROGRAM:FILEPATH=(.+)$", cache, re.M)[1]


def ninja_tool(build, name, *args):
    return subprocess.check_output([ninja_program(build), "-t", name, *args], cwd=build)


def sub_build_command(build, sub_build):
    command = ninja_tool(build, "commands", sub_build.archive).decode("utf-8").strip()
    tokens = command_words(command)
    prefix = ("cd", "/D") if os.name == "nt" else ("cd",)
    invocation = ("-C", sub_build.directory, sub_build.target)
    if (len(tokens) != len(prefix) + 6 or tokens[:len(prefix)] != prefix
            or Path(tokens[len(prefix)]).resolve() != build.resolve()
            or tokens[-5] != "&&"
            or Path(tokens[-4]).resolve() != Path(ninja_program(build)).resolve()
            or tokens[-3:] != invocation):
        raise ValueError(f"Unexpected command for the {sub_build.target} archive: {command}")
    return command


def shipping_compile_commands(build, *, sub_builds=(), launcher=None, require_launcher=False):
    nested = {}
    for sub_build in sub_builds:
        command = sub_build_command(build, sub_build)
        commands = target_compile_commands(build / sub_build.directory, sub_build.target)
        inputs = {(Path(entry["directory"]) / entry["file"]).resolve() for entry in commands}
        retained = {path.resolve() for path in (build / "source/native").glob(sub_build.sources)}
        if len(commands) != len(inputs) or inputs != retained:
            raise ValueError(f"The {sub_build.target} archive must compile exactly {sub_build.sources}")
        nested[command] = commands
    return target_compile_commands(build, "khaoz_native", nested=nested, launcher=launcher,
                                   require_launcher=require_launcher)


def compiled_outputs(build):
    """Every object and precompiled header that Ninja compiles in this folder."""
    rules = [rule for rule in ninja_tool(build, "rules").decode("utf-8").splitlines() if COMPILE_RULE.match(rule)]
    return [entry["output"] for entry in read_compile_commands(ninja_tool(build, "compdb", *rules))]


def target_compile_commands(build, target, *, nested=None, launcher=None, require_launcher=False):
    def tool(name, *args):
        return ninja_tool(build, name, *args)

    rules = tool("rules").decode("utf-8").splitlines()
    compile_rules = [rule for rule in rules if COMPILE_RULE.match(rule)]
    link_rules = [rule for rule in rules if LINK_RULE.match(rule)]
    if not compile_rules or not link_rules:
        raise ValueError("Expected Ninja compiler and library linker rules")
    compile_by_command = {entry["command"]: entry["output"] for entry in
                          read_compile_commands(tool("compdb", *compile_rules))}
    link_commands = {entry["command"] for entry in read_compile_commands(tool("compdb", *link_rules))}
    raw = read_compile_commands(tool("compdb", "-x", *compile_rules))
    expanded = {entry["output"]: entry for entry in
                unlaunch_compile_commands(build, raw, launcher=launcher, require_launcher=require_launcher)}
    build_rules = (build / "build.ninja").read_text(encoding="utf-8")
    hooks = re.findall(r"^\s+(?:PRE_LINK|POST_BUILD) = (.+)$", build_rules, re.M)
    if set(hooks) - {":", "cd ."}:
        raise ValueError("Qualified Ninja builds cannot hide commands in pre-link or post-build hooks")

    allowed_generation = wayland_generation_commands(build)
    selected = []
    nested = dict(nested or {})
    for command in tool("commands", target).decode("utf-8").splitlines():
        if command in compile_by_command:
            selected.append(expanded[compile_by_command[command]])
        elif command in nested:
            selected.extend(nested.pop(command))
        elif command not in link_commands:
            words = command_words(command)
            if words not in allowed_generation and not writes_checkpoint_identity(build, words):
                raise ValueError(f"Unexpected command in the native shipping closure: {command}")
    if nested:
        raise ValueError("Ninja did not link every qualified clang-cl archive into the shipping library")
    if not selected:
        raise ValueError("Ninja reported no compile operations in the shipping closure")
    return selected


def compiler_dependency_records(directory, outputs):
    """Return each requested output's valid record, including any valid empty records."""
    remaining = set(outputs)
    records = {}
    paths = {}
    dependencies = None
    for line in ninja_tool(directory, "deps").decode("utf-8").splitlines():
        if line.startswith("    "):
            if dependencies is not None:
                name = line.strip()
                if name not in paths:
                    paths[name] = directory / name
                dependencies.add(paths[name])
        else:
            dependencies = None
            header = re.fullmatch(r"(.+): #deps \d+, deps mtime \d+ \((VALID|STALE)\)", line)
            if header:
                output = directory / header[1]
                if output in remaining and header[2] == "VALID":
                    remaining.remove(output)
                    dependencies = records[output] = set()
    if remaining:
        missing = ", ".join(sorted(str(output.relative_to(directory)) for output in remaining))
        raise ValueError(f"Ninja reported no valid compiler dependencies for {missing}")
    return records


def compiler_dependencies(directory, outputs):
    return set().union(*compiler_dependency_records(directory, outputs).values())


def shipping_notice_inputs(build, snapshot, commands):
    vendor = snapshot / "third_party"
    by_directory = {}
    paths = set()
    for entry in commands:
        directory = Path(entry["directory"])
        paths.add(directory / entry["file"])
        by_directory.setdefault(directory, set()).add(directory / entry["output"])
    for directory, outputs in by_directory.items():
        paths.update(compiler_dependencies(directory, outputs))
    inputs = set()
    for path in paths:
        resolved = path.resolve()
        if resolved.is_relative_to(vendor):
            inputs.add(resolved.relative_to(snapshot).as_posix())
        elif resolved.is_relative_to(build) and not resolved.is_relative_to(snapshot):
            inputs.add("build/" + resolved.relative_to(build).as_posix())
    return sorted(inputs)
