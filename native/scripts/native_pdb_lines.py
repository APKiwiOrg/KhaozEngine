#!/usr/bin/env python3
"""Check that khaoz_native.pdb gives a source line inside each pose pass, which clang-cl builds."""

import argparse
import ctypes
import os
from pathlib import Path

from native_pose_object import ENTRY_POINTS

NAMESPACE = "khaoz::render::animation::passes"
SOURCE = "pose_passes_fma.cpp"
# Undecorated names, line information and no dialog on a missing file.
SYMBOL_OPTIONS = 0x2 | 0x10 | 0x200
NAME_LIMIT = 1024


class SymbolInfo(ctypes.Structure):
    _fields_ = [("SizeOfStruct", ctypes.c_uint32), ("TypeIndex", ctypes.c_uint32), ("Reserved", ctypes.c_uint64 * 2),
                ("Index", ctypes.c_uint32), ("Size", ctypes.c_uint32), ("ModBase", ctypes.c_uint64),
                ("Flags", ctypes.c_uint32), ("Value", ctypes.c_uint64), ("Address", ctypes.c_uint64),
                ("Register", ctypes.c_uint32), ("Scope", ctypes.c_uint32), ("Tag", ctypes.c_uint32),
                ("NameLen", ctypes.c_uint32), ("MaxNameLen", ctypes.c_uint32), ("Name", ctypes.c_wchar * 1)]


class LineInfo(ctypes.Structure):
    _fields_ = [("SizeOfStruct", ctypes.c_uint32), ("Key", ctypes.c_void_p), ("LineNumber", ctypes.c_uint32),
                ("FileName", ctypes.c_wchar_p), ("Address", ctypes.c_uint64)]


def read_pose_lines(library):
    """Ask DbgHelp, as a debugger or a crash report would, for the line at each pass. None where it has none."""
    dbghelp = ctypes.WinDLL("dbghelp", use_last_error=True)
    process = ctypes.c_void_p(ctypes.windll.kernel32.GetCurrentProcess())
    dbghelp.SymLoadModuleExW.restype = ctypes.c_uint64
    dbghelp.SymLoadModuleExW.argtypes = [ctypes.c_void_p, ctypes.c_void_p, ctypes.c_wchar_p, ctypes.c_wchar_p,
                                         ctypes.c_uint64, ctypes.c_uint32, ctypes.c_void_p, ctypes.c_uint32]
    dbghelp.SymFromNameW.argtypes = [ctypes.c_void_p, ctypes.c_wchar_p, ctypes.c_void_p]
    dbghelp.SymGetLineFromAddrW64.argtypes = [ctypes.c_void_p, ctypes.c_uint64, ctypes.c_void_p, ctypes.c_void_p]
    dbghelp.SymSetOptions(SYMBOL_OPTIONS)
    if not dbghelp.SymInitializeW(process, ctypes.c_wchar_p(os.fspath(library.parent)), False):
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        base = dbghelp.SymLoadModuleExW(process, None, os.fspath(library), library.stem, 0, 0, None, 0)
        if not base:
            raise ctypes.WinError(ctypes.get_last_error())
        lines = {}
        for point in ENTRY_POINTS:
            storage = ctypes.create_string_buffer(ctypes.sizeof(SymbolInfo) + NAME_LIMIT * 2)
            symbol = SymbolInfo.from_buffer(storage)
            symbol.SizeOfStruct = ctypes.sizeof(SymbolInfo)
            symbol.MaxNameLen = NAME_LIMIT
            line = LineInfo(SizeOfStruct=ctypes.sizeof(LineInfo))
            displacement = ctypes.c_uint32()
            found = (dbghelp.SymFromNameW(process, f"{library.stem}!{NAMESPACE}::{point}", storage)
                     and dbghelp.SymGetLineFromAddrW64(process, symbol.Address, ctypes.byref(displacement),
                                                       ctypes.byref(line)))
            lines[point] = (line.FileName, line.LineNumber) if found else None
        return lines
    finally:
        dbghelp.SymCleanup(process)


def line_violations(lines):
    violations = []
    for point in ENTRY_POINTS:
        found = lines.get(point)
        if not found or found[1] == 0 or found[0].replace("\\", "/").rsplit("/", 1)[-1] != SOURCE:
            violations.append(f"{point}: expected a line of {SOURCE}, found {found}")
    return violations


def check_pose_lines(library):
    lines = read_pose_lines(Path(library).resolve())
    if violations := line_violations(lines):
        raise ValueError("The PDB does not resolve the pose passes:\n  " + "\n  ".join(violations))
    return lines


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("library", type=Path)
    args = parser.parse_args()
    try:
        lines = check_pose_lines(args.library)
    except (OSError, ValueError) as error:
        parser.exit(1, f"{error}\n")
    for point, (file, line) in lines.items():
        print(f"{point}: {file}:{line}")


if __name__ == "__main__":
    main()
