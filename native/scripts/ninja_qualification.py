"""Read and classify the executed compile operations in Ninja's shipping closure."""

import re
import shlex
import subprocess
from pathlib import Path

from compile_commands import read_compile_commands

COMPILE_RULE = re.compile(r"(?:C|CXX|OBJC|OBJCXX|ASM)_COMPILER__")
LINK_RULE = re.compile(r"(?:C|CXX|OBJC|OBJCXX|ASM)_(?:STATIC|SHARED|MODULE)_LIBRARY_LINKER__")
COMPILE_EVIDENCE = "qualified-compile-commands.json"


def wayland_generation_commands(build):
    cache = (build / "CMakeCache.txt").read_text(encoding="utf-8")
    if "WAYLAND_SCANNER:FILEPATH=/usr/bin/wayland-scanner" not in cache.splitlines():
        return set()

    sdl_build = build / "src/platform/sdl"
    protocols = build / "source/native/third_party/sdl3/wayland-protocols"
    command = ("cd", str(sdl_build), "&&", "/usr/bin/wayland-scanner")
    generated = sdl_build / "wayland-generated-protocols"
    return {
        (*command, mode, str(xml), str(generated / f"{xml.stem}-{suffix}"))
        for xml in protocols.glob("*.xml")
        for mode, suffix in (("client-header", "client-protocol.h"), ("private-code", "protocol.c"))
    }


def ninja_tool(build, name, *args):
    cache = (build / "CMakeCache.txt").read_text(encoding="utf-8")
    ninja = re.search(r"^CMAKE_MAKE_PROGRAM:FILEPATH=(.+)$", cache, re.M)[1]
    return subprocess.check_output([ninja, "-t", name, *args], cwd=build)


def shipping_compile_commands(build):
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
    expanded = {entry["output"]: entry for entry in read_compile_commands(tool("compdb", "-x", *compile_rules))}
    build_rules = (build / "build.ninja").read_text(encoding="utf-8")
    hooks = re.findall(r"^\s+(?:PRE_LINK|POST_BUILD) = (.+)$", build_rules, re.M)
    if set(hooks) - {":", "cd ."}:
        raise ValueError("Qualified Ninja builds cannot hide commands in pre-link or post-build hooks")

    allowed_generation = wayland_generation_commands(build)
    selected = []
    for command in tool("commands", "khaoz_native").decode("utf-8").splitlines():
        if command in compile_by_command:
            selected.append(expanded[compile_by_command[command]])
        elif command not in link_commands and (not allowed_generation or
                                                tuple(shlex.split(command)) not in allowed_generation):
            raise ValueError(f"Unexpected command in the native shipping closure: {command}")
    if not selected:
        raise ValueError("Ninja reported no compile operations in the shipping closure")
    return selected


def shipping_notice_inputs(build, snapshot, commands):
    vendor = snapshot / "third_party"
    outputs = {build / entry["output"] for entry in commands}
    paths = {Path(entry["directory"]) / entry["file"] for entry in commands}
    selected = False
    for line in ninja_tool(build, "deps").decode("utf-8").splitlines():
        if line.startswith("    "):
            if selected:
                paths.add(build / line.strip())
        else:
            selected = False
            header = re.fullmatch(r"(.+): #deps \d+, deps mtime \d+ \((VALID|STALE)\)", line)
            if header:
                output = build / header[1]
                if output in outputs and header[2] == "VALID":
                    outputs.remove(output)
                    selected = True
    if outputs:
        missing = ", ".join(sorted(str(output.relative_to(build)) for output in outputs))
        raise ValueError(f"Ninja reported no valid compiler dependencies for {missing}")
    inputs = set()
    for path in paths:
        resolved = path.resolve()
        if resolved.is_relative_to(vendor):
            inputs.add(resolved.relative_to(snapshot).as_posix())
        elif resolved.is_relative_to(build) and not resolved.is_relative_to(snapshot):
            inputs.add("build/" + resolved.relative_to(build).as_posix())
    return sorted(inputs)
