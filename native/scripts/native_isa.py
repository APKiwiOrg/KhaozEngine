"""Audit the production compiler options for every native translation unit."""

from pathlib import Path, PureWindowsPath
import re

from compile_commands import compile_arguments, compiler_options
from native_sub_builds import SUB_BUILDS

BASELINE_OPTIONS = {
    "linux-x64": {"-march=x86-64"},
    "linux-arm64": {"-march=armv8-a"},
    "osx-arm64": {"-arch=arm64", "-march=armv8-a", "-mmacosx-version-min=15.0"},
    "win-x64": {"/arch:sse2"},
}
OPTIONAL_MACHINE_OPTIONS = {
    "linux-x64": {"-msse2", "-mfpmath=sse", "-m64"},
}
ISA = {"linux-x64": "SSE2", "win-x64": "SSE2", "linux-arm64": "NEON", "osx-arm64": "NEON"}
TARGET_SELECTORS = {
    "-arch", "-march", "-mcpu", "-mtune", "-target", "--target",
    "-target-cpu", "-target-feature", "-triple", "-tune-cpu",
}
INDIRECT_OPTION_PREFIXES = (
    "-X", "--config", "-Wa,", "-Wp,", "-Wl,", "-specs", "--specs", "-wrapper", "-fplugin",
)
CMAKE_PCH_HEADERS = {
    "cmake_pch.h.c": "cmake_pch.h",
    "cmake_pch.hxx.cxx": "cmake_pch.hxx",
}
CLANG_PCH_OPTIONS = {"-emit-pch", "-include", "-include-pch"}


def cmake_target_directory(entry):
    directory = Path(entry.get("directory", ""))
    if not directory.is_absolute():
        return None
    directory = directory.resolve()
    output = (directory / entry.get("output", "")).resolve()
    return next((parent for parent in output.parents
                 if parent.name.endswith(".dir") and parent.parent.name == "CMakeFiles"
                 and directory in parent.parents), None)


def audit_clang_pch(entry, arguments):
    option = next(arguments, "")
    target = cmake_target_directory(entry)
    if option == "-fno-pch-timestamp":
        require(target is not None and target.name == "Jolt.dir",
                f"{entry['file']}: -fno-pch-timestamp is permitted only for Jolt's precompiled header")
        return option
    require(option in CLANG_PCH_OPTIONS, f"{entry['file']}: unexpected Clang forwarding option {option!r}")
    require(target is not None, f"{entry['file']}: expected a CMake output for Clang precompiled header options")
    directory = Path(entry["directory"]).resolve()
    source = (directory / entry["file"]).resolve()
    header = CMAKE_PCH_HEADERS.get(source.name)
    if option == "-emit-pch":
        output = (directory / entry["output"]).resolve()
        require(header is not None and source == target / source.name and output == target / (header + ".pch"),
                f"{entry['file']}: unexpected Clang precompiled header generation")
    else:
        marker = next(arguments, "")
        operand = (directory / next(arguments, "")).resolve()
        headers = (header,) if header is not None else CMAKE_PCH_HEADERS.values()
        suffix = ".pch" if option == "-include-pch" else ""
        # PrecompiledHeaders.cmake makes more headers of a target in folders with these names.
        more = operand.parent.parent == directory / "CMakeFiles" and re.fullmatch(re.escape(target.stem) + r"_header_\d", operand.parent.stem)
        require(marker == "-Xclang" and operand.name in {name + suffix for name in headers} and (operand.parent == target or more),
                f"{entry['file']}: {option} must forward the target's generated precompiled header")
    return option


def machine_options(rid, entry):
    arguments = iter(compiler_options(entry, rid))
    for option in arguments:
        key, separator, value = option.partition("=")
        if option == "-Xclang" and rid == "osx-arm64":
            audit_clang_pch(entry, arguments)
        elif key in TARGET_SELECTORS:
            yield f"{key}={value if separator else next(arguments, '')}"
        elif option.casefold().startswith(("/arch:", "-arch:")):
            yield "/arch:" + option.split(":", 1)[1].casefold()
        elif (option.startswith(("-m", "-target", "--target", "+", *INDIRECT_OPTION_PREFIXES))
              or option.casefold().startswith(("/clang:", "-clang:"))
              or (rid == "win-x64" and option.casefold() in {"/link", "-link"})):
            yield option


def allowed_machine_options(rid):
    return BASELINE_OPTIONS[rid] | OPTIONAL_MACHINE_OPTIONS.get(rid, set())


def normalized_option(option):
    if option.startswith("-"):
        option = "/" + option[1:]
    return option


def exact_options(entry, sub_build):
    """Refuse any option the table of the sub-build does not list. Paths and dependency files are checked elsewhere."""
    found = set()
    arguments = iter(compiler_options(entry, "win-x64"))
    for option in map(normalized_option, arguments):
        if option in {"/c", "/nologo", "/TP", "/FS"} or option.startswith(("/I", "/Fo", "/Fd", "/clang:-M")):
            if option == "/I":
                next(arguments, None)
        else:
            found.add(option)
    require(found == sub_build.options,
            f"{entry['file']}: unexpected options {sorted(found - sub_build.options)}, "
            f"missing {sorted(sub_build.options - found)}")


def clang_cl_machine_options(entry, clang, forwarding):
    source = entry["file"]
    driver = compile_arguments(entry, windows=True)[0]
    require(Path(driver).stem.casefold() == "clang-cl" and Path(driver).resolve() == clang.resolve(),
            f"{source}: expected the recipe's clang-cl")
    options = {option.casefold().replace("-clang:", "/clang:", 1)
               for option in compiler_options(entry, "win-x64")}
    require(options & {"/mt", "-mt"} and not options & {"/md", "/mdd", "/mtd", "-md", "-mdd", "-mtd"},
            f"{source}: expected the static MSVC runtime")
    # Every /fp: of clang-cl changes the contraction Clang would otherwise be given.
    require(not any(option.startswith(("/fp:", "-fp:")) for option in options),
            f"{source}: unexpected MSVC floating-point option")
    required = set(forwarding)
    output = PureWindowsPath(entry["output"])
    expected_dependencies = {"-MD": None, "-MT": output, "-MF": output.with_name(output.name + ".d")}
    for option in machine_options("win-x64", entry):
        if not option.casefold().startswith(("/clang:", "-clang:")):
            raise ValueError(f"{source}: unexpected machine option {option}")
        forwarded = option[len("/clang:"):]
        option_key, operand = forwarded[:3], forwarded[3:]
        if option_key in expected_dependencies:
            expected = expected_dependencies.pop(option_key)
            actual = PureWindowsPath(operand) if operand else None
            require(actual == expected, f"{source}: {option_key} must match the compile edge")
        elif "/clang:" + forwarded in required:
            required.remove("/clang:" + forwarded)
        else:
            raise ValueError(f"{source}: unexpected Clang forwarding option {option}")
    require(not expected_dependencies and not required,
            f"{source}: missing pinned language, ISA, FP or dependency options")
    return {"/arch:sse2"}


def audit_target_flags(rid, entries, *, clang_cl=None):
    require(entries, "expected a nonempty compilation database")
    required = BASELINE_OPTIONS[rid]
    allowed = allowed_machine_options(rid)
    audited = set()
    for entry in entries:
        sub_build = None if clang_cl is None else SUB_BUILDS.get(Path(entry["directory"]).name)
        if sub_build is not None:
            flags = clang_cl_machine_options(entry, clang_cl, sub_build.forwarded)
            if sub_build.options is not None:
                exact_options(entry, sub_build)
        else:
            flags = set(machine_options(rid, entry))
        require(flags <= allowed,
                f"{entry['file']}: options {sorted(flags - allowed)} exceed the {ISA[rid]} target floor")
        require(required <= flags, f"{entry['file']}: missing baseline options {sorted(required - flags)}")
        audited.update(flags)
    return sorted(audited)


def require(condition, text):
    if not condition:
        raise ValueError(text)
