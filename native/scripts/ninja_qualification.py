"""Read and classify the executed compile operations in Ninja's shipping closure."""

import re
import subprocess

from compile_commands import read_compile_commands

COMPILE_RULE = re.compile(r"(?:C|CXX|OBJC|OBJCXX|ASM)_COMPILER__")
LINK_RULE = re.compile(r"(?:C|CXX|OBJC|OBJCXX|ASM)_(?:STATIC|SHARED|MODULE)_LIBRARY_LINKER__")
COMPILE_EVIDENCE = "qualified-compile-commands.json"


def shipping_compile_commands(build):
    cache = (build / "CMakeCache.txt").read_text(encoding="utf-8")
    ninja = re.search(r"^CMAKE_MAKE_PROGRAM:FILEPATH=(.+)$", cache, re.M)[1]

    def tool(name, *args):
        return subprocess.check_output([ninja, "-t", name, *args], cwd=build)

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

    selected = []
    for command in tool("commands", "khaoz_native").decode("utf-8").splitlines():
        if command in compile_by_command:
            selected.append(expanded[compile_by_command[command]])
        elif command not in link_commands:
            raise ValueError(f"Unexpected command in the native shipping closure: {command}")
    if not selected:
        raise ValueError("Ninja reported no compile operations in the shipping closure")
    return selected
