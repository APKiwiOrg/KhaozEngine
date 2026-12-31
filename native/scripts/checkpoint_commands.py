"""The CMake compile operations that contribute to the checkpoint identity."""

import os
import re
import shlex
from dataclasses import dataclass
from functools import cached_property
from pathlib import Path

from compile_commands import compile_source, compile_target, read_compile_commands

TARGETS = ("khaoz_native_core_objects.dir", "khaoz_native_physics_objects.dir", "Jolt.dir")
PCH_SOURCE = "cmake_pch.hxx.cxx"
PCH_HEADER = "cmake_pch.hxx"
INCLUDE_FOLDERS = ("-isystem", "-iquote", "-idirafter", "-imsvc", "-external:I", "/external:I", "-I", "/I")
FORCED_HEADERS = ("-include", "-FI", "/FI")


def windows_arguments(command):
    # MSVC consumes Windows command-line quoting, including escaped quotes within a definition.
    from ctypes import POINTER, WinDLL, WinError, byref, c_int, c_void_p, c_wchar_p, get_last_error

    parse = WinDLL("shell32", use_last_error=True).CommandLineToArgvW
    parse.argtypes = c_wchar_p, POINTER(c_int)
    parse.restype = POINTER(c_wchar_p)
    release = WinDLL("kernel32").LocalFree
    release.argtypes = (c_void_p,)
    release.restype = c_void_p
    count = c_int()
    values = parse(command, byref(count))
    if not values:
        raise WinError(get_last_error())
    try:
        return tuple(values[index] for index in range(count.value))
    finally:
        release(values)


@dataclass(frozen=True)
class CheckpointCommand:
    entry: dict
    target: str
    source: Path
    output: Path
    target_folder: Path

    @property
    def directory(self):
        return Path(self.entry["directory"])

    @cached_property
    def arguments(self):
        command = self.entry["command"]
        arguments = windows_arguments(command) if os.name == "nt" else tuple(shlex.split(command))
        if not arguments or any(argument.startswith("@") for argument in arguments):
            raise ValueError(f"{self.source}: expected an expanded compiler command")
        return arguments

    @property
    def pch_header(self):
        folder = self.target_folder
        config_folder = self.output.parent
        if (self.source.name == PCH_SOURCE and self.source.parent in (folder, config_folder)
                and self.output.name.startswith("cmake_pch.") and self.output.suffix in (".obj", ".pch", ".gch")):
            return config_folder / PCH_HEADER
        return None

    @cached_property
    def paths(self):
        """Read search folders and forced headers, independently of the command that is hashed."""
        folders, forced = [], []
        arguments = iter(arg for arg in self.arguments[1:] if arg != "-Xclang")
        for argument in arguments:
            if argument.startswith(("-include-pch", "-include-pth")):
                continue
            for prefix in (*INCLUDE_FOLDERS, *FORCED_HEADERS):
                if not argument.startswith(prefix):
                    continue
                value = argument[len(prefix):] or next(arguments, "")
                if not value or value == "-":
                    raise ValueError(f"{self.source}: unsupported compiler option {argument}")
                if prefix in INCLUDE_FOLDERS:
                    folders.append(Path(os.path.abspath(self.directory / value)))
                else:
                    forced.append(value)
                break
        return tuple(folders), tuple(forced)


def checkpoint_commands(build, configuration, *, multi_config=False):
    """Select every command for the checkpoint targets and configuration."""
    entries = read_compile_commands((build / "compile_commands.json").read_bytes())
    commands = []
    for entry in entries:
        target = compile_target(entry)
        if target not in TARGETS:
            continue
        output = Path(os.path.abspath(Path(entry["directory"]) / entry["output"]))
        components = output.relative_to(build).parts
        index = components.index(target, components.index("CMakeFiles"))
        if multi_config and components[index + 1] != configuration:
            continue
        commands.append(CheckpointCommand(entry, target, compile_source(entry), output,
                                          build.joinpath(*components[:index + 1])))
    if missing := set(TARGETS) - {command.target for command in commands}:
        raise ValueError(f"{build}: no {configuration} compile commands for {', '.join(name[:-4] for name in sorted(missing))}")
    if len({command.output for command in commands}) != len(commands):
        raise ValueError(f"{build}: duplicate {configuration} checkpoint compile output")
    return commands


def pch_inputs(commands):
    """The generated CMake source, wrapper and binaries for the PCH recipes in these commands."""
    files = set()
    for command in commands:
        if header := command.pch_header:
            files.update((command.source, header, command.output))
            for arg in command.arguments:
                if arg.startswith(("/Fp", "-Fp")) and len(arg) > 3:
                    path = Path(os.path.abspath(command.directory / arg[3:]))
                    if path.parent == header.parent and re.fullmatch(r"cmake_pch(?:[.]cxx|[.]hxx)?[.]pch", path.name):
                        files.add(path)
    return files
