"""Share the stock macOS SDK's SDL probe answers between local native gate builds."""

import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys

from .receipts import read_json, write_json
from .tools import cache_folder, result_environment
from .tree import GateError, digest

COMPILERS = {"C": "cc", "CXX": "c++", "OBJC": "clang", "OBJCXX": "clang++"}
OVERRIDE_NAMES = (
    "CC", "CXX", "OBJC", "OBJCXX", "CPATH", "C_INCLUDE_PATH", "CPLUS_INCLUDE_PATH", "OBJC_INCLUDE_PATH",
    "OBJCPLUS_INCLUDE_PATH", "CFLAGS", "CXXFLAGS", "CPPFLAGS", "OBJCFLAGS", "OBJCXXFLAGS", "ASMFLAGS",
    "LDFLAGS", "RCFLAGS", "LIBRARY_PATH", "FRAMEWORK_PATH", "SDKROOT", "DEVELOPER_DIR", "TOOLCHAINS",
    "COMPILER_PATH", "GCC_EXEC_PREFIX", "MACOSX_DEPLOYMENT_TARGET", "CONDA_PREFIX", "LIBCLANG_PATH",
    "CCC_OVERRIDE_OPTIONS", "CCC_ADD_ARGS", "CLANG_CONFIG_FILE_SYSTEM_DIR", "CLANG_CONFIG_FILE_USER_DIR",
    "CLANG_NO_DEFAULT_CONFIG", "CMAKE_PREFIX_PATH", "CMAKE_INCLUDE_PATH", "CMAKE_LIBRARY_PATH",
    "CMAKE_FRAMEWORK_PATH", "CMAKE_PROGRAM_PATH", "CMAKE_TOOLCHAIN_FILE", "CMAKE_APPLE_SILICON_PROCESSOR",
    "CMAKE_OSX_SYSROOT", "PKG_CONFIG", "PKG_CONFIG_PATH", "PKG_CONFIG_LIBDIR", "PKG_CONFIG_SYSROOT_DIR",
    "DYLD_LIBRARY_PATH", "DYLD_FRAMEWORK_PATH", "DYLD_FALLBACK_LIBRARY_PATH", "DYLD_FALLBACK_FRAMEWORK_PATH",
    "DYLD_INSERT_LIBRARIES", "LD_LIBRARY_PATH", "LD_PRELOAD",
)
OVERRIDES = re.compile(r"(?:CMAKE_|PKG_CONFIG|DYLD_|LD_|CCC_|CLANG_).*|" + "|".join(OVERRIDE_NAMES))
LANGUAGE = "C.UTF-8"
SYSTEM = Path("/usr/bin")
LOCAL_OVERLAYS = (Path("/usr/local/include"), Path("/usr/local/lib"))
APPLE_TOOLS = ("xcrun", "xcode-select", "sysctl", "sw_vers", "install_name_tool", "ar", "ranlib", "strip", "ld")
SDK_FRAMEWORKS = ("CoreMedia", "GameController", "CoreHaptics")
PRESET_KEYS = {"name", "hidden", "inherits", "condition", "generator", "binaryDir", "cacheVariables", "displayName", "description"}
STOCK_VARIABLES = {"CMAKE_OSX_ARCHITECTURES", "CMAKE_OSX_DEPLOYMENT_TARGET", "CMAKE_BUILD_TYPE",
                   "CMAKE_EXPORT_COMPILE_COMMANDS", "KHAOZ_NATIVE_PRECOMPILED_HEADERS"}
SDL = "third_party/sdl3/"
JOLT = {"third_party/jolt/Build/CMakeLists.txt", "third_party/jolt/Jolt/Jolt.cmake"}
CAPTURE = "khaoz-sdl-probe-answers.txt"
COMMAND_DEFINITION = re.compile(r"""\b(?:function|macro)\s*\(\s*"?([^\s()"]+)""", re.I)
# Renaming the existing GPU test helpers would select hosted GPU jobs.
GPU_TEST_COMMANDS = {"add_gpu_case", "add_gpu_suite"}
KEY = re.compile(r"[a-f0-9]{64}")
PROBE_NAME = re.compile(r"[A-Za-z_][A-Za-z0-9_]*")
DOCUMENTATION = re.compile(r"Have (?:include|symbol|function|library) [A-Za-z0-9_][A-Za-z0-9_./+-]*")


def _query(*command):
    return subprocess.run(command, check=True, capture_output=True, text=True, timeout=15).stdout.strip()


def _identity(path):
    """What changes when a tool is replaced. macOS numbers its volumes anew at each start, so the device does not count."""
    resolved = path.resolve(strict=True)
    stat = resolved.stat()
    return [str(path), str(resolved), stat.st_ino, stat.st_size, stat.st_mtime_ns, stat.st_ctime_ns]


def apple_toolchain(tools):
    """Limit reuse to Apple's default drivers and SDK without local header or library overlays."""
    frontends = {name: SYSTEM / name for name in COMPILERS.values()}
    search = os.get_exec_path()
    if any(not os.path.isabs(folder) and not folder.startswith("~/") for folder in search):
        return None
    search = [os.path.expanduser(folder) for folder in search]
    if any(shutil.which(name) != str(path) for name, path in frontends.items()):
        return None
    apple_tools = {name: shutil.which(name) for name in APPLE_TOOLS}
    if any(apple_tools[name] != str(SYSTEM / name) for name in ("xcrun", "xcode-select")):
        return None
    if any(path.is_dir() and next(path.iterdir(), None) for path in LOCAL_OVERLAYS):
        return None

    brew = shutil.which("brew")
    prefix = Path(_query(brew, "--prefix")) if brew else Path("/opt/homebrew")
    roots = [Path.home() / "Library/Frameworks", Path("/Library/Frameworks"), Path("/Network/Library/Frameworks")]
    prefixes = {prefix, Path("/usr/local"), Path("/opt/local"), Path("/sw"), *(Path(folder).parent for folder in search)}
    roots.extend(root / suffix for root in prefixes for suffix in ("lib", "Frameworks"))
    if any((root / name).exists() for root in roots for stem in SDK_FRAMEWORKS
           for name in (f"{stem}.framework", f"lib{stem}.dylib", f"lib{stem}.tbd", f"lib{stem}.a")):
        return None

    developer = Path(_query(SYSTEM / "xcode-select", "--print-path")).resolve(strict=True)
    sdk = Path(_query(SYSTEM / "xcrun", "--sdk", "macosx", "--show-sdk-path"))
    clang = Path(_query(SYSTEM / "xcrun", "--sdk", "macosx", "--find", "clang"))
    if not sdk.resolve(strict=True).is_relative_to(developer) or not clang.resolve(strict=True).is_relative_to(developer):
        return None

    return {
        "system": [os.uname().release, _query(SYSTEM / "sw_vers", "-buildVersion")],
        "developer": _identity(developer),
        "xcode": _identity(developer.parent / "version.plist") if (developer.parent / "version.plist").is_file() else None,
        "sdk": str(sdk.resolve(strict=True)),
        "sdk settings": [_identity(sdk), digest(json.loads((sdk / "SDKSettings.json").read_bytes()))],
        "drivers": [_identity(path) for path in frontends.values()],
        "search tools": {name: _identity(Path(path)) if path else None for name, path in
                         (apple_tools | {name: shutil.which(name) for name in ("cmake", "ninja", "git")}).items()},
        "prefix": str(prefix),
        "pkg-config": next((_identity(Path(path)) for folder in [*search, str(prefix / "bin"), "/usr/local/bin"]
                            for name in ("pkg-config", "pkgconf") if (path := shutil.which(name, path=folder))), None),
        "toolchain": [_identity(path) for path in (clang, clang.with_name("ld"), clang.with_name("ar"))],
        "versions": [tools.describe(str(clang), "--version"), tools.describe("cmake", "--version"), tools.describe("ninja", "--version")],
    }


def _stock_presets(source):
    if os.path.lexists(source / "CMakeUserPresets.json"):
        return False
    document = json.loads((source / "CMakePresets.json").read_bytes())
    if document.get("include"):
        return False
    by_name = {entry["name"]: entry for entry in document["configurePresets"]}
    base, mac, dev = (by_name[name] for name in ("base", "macos-arm64", "macos-arm64-dev"))
    if base.get("generator") != "Ninja" or base.get("inherits") or mac.get("inherits") != "base" or dev.get("inherits") != "macos-arm64":
        return False
    for entry in (base, mac, dev):
        variables = entry.get("cacheVariables", {})
        if entry.keys() - PRESET_KEYS or variables.keys() - STOCK_VARIABLES:
            return False
        if any(not isinstance(value, (str, bool)) or "$" in str(value) for value in variables.values()):
            return False
    return True


def _configure_files(folder, relative=""):
    with os.scandir(folder) as entries:
        for entry in entries:
            path = relative + entry.name
            if path == "out":
                continue
            if entry.is_symlink():
                raise OSError("Configure inputs include a symlink")
            if entry.is_dir(follow_symlinks=False):
                if not path.startswith("third_party/") or path + "/" == SDL or path.startswith(SDL):
                    yield from _configure_files(entry.path, path + "/")
                continue
            listing = entry.name == "CMakeLists.txt" or entry.name.endswith((".cmake", ".cmake.in"))
            if listing or path.startswith(SDL):
                if not entry.is_file(follow_symlinks=False):
                    raise OSError("Configure inputs include a non-regular file")
                yield path, Path(entry.path), listing


def probe_inputs(source, snapshot):
    inputs = {}
    for path, file, listing in _configure_files(source):
        if path.startswith(SDL):
            content = snapshot.get(f"native/{path}") if not listing else None
            inputs[path] = content or hashlib.sha256(file.read_bytes()).hexdigest()
        elif listing:
            text = file.read_text()
            if re.search(r"\bCMAKE_PROJECT_SDL3_INCLUDE\b", text):
                return None
            names = COMMAND_DEFINITION.findall(text)
            if any(not name.lower().startswith("khaoz_") and name not in GPU_TEST_COMMANDS for name in names):
                return None
    for path in JOLT:
        inputs[path] = hashlib.sha256((source / path).read_bytes()).hexdigest()
    return inputs


def _safe_answer(name, answer):
    if not PROBE_NAME.fullmatch(name) or not isinstance(answer, list) or len(answer) != 2:
        return False
    value, help_text = answer
    return (value in ("", "1") and isinstance(help_text, str)
            and (help_text == f"Test {name}" or DOCUMENTATION.fullmatch(help_text)))


def seed_rows(store, key):
    """Read a complete validated record as rows safe to pass to CMake."""
    if not KEY.fullmatch(key):
        return []
    try:
        record = read_json(store / f"{key}.json")
        if not isinstance(record, dict) or not isinstance(answers := record.get("answers"), dict) or not answers:
            return []
        if record.get("digest") == digest([key, answers]) and all(_safe_answer(*pair) for pair in answers.items()):
            return ["\t".join([name, *answer]) for name, answer in sorted(answers.items())]
    except (RecursionError, ValueError):
        pass
    return []


class ProbeAnswers:
    def __init__(self, store, context, sdk="", toolchain=None):
        self.store = store.resolve()
        self.context = context
        self.sdk = sdk
        self.toolchain = toolchain

    @classmethod
    def for_gate(cls, gate):
        if gate.ci or not gate.is_mac or gate.preset not in ("macos-arm64", "macos-arm64-dev") or "platform" not in gate.domains:
            return None
        source = gate.root / "native"
        try:
            if result_environment(OVERRIDES) or not _stock_presets(source):
                return None
            if (inputs := probe_inputs(source, gate.tree.files)) is None or (toolchain := apple_toolchain(gate.tools)) is None:
                return None
            hook = gate.root / "scripts/native_gate/sdl_probes.cmake"
            context = digest([6, hashlib.sha256(hook.read_bytes()).hexdigest(), toolchain,
                              os.environ.get("SOURCE_DATE_EPOCH"), inputs])
            return cls(cache_folder() / "configure-probes", context, toolchain["sdk"], toolchain)
        except (GateError, OSError, AttributeError, KeyError, TypeError, ValueError, subprocess.SubprocessError):
            return None

    def environment(self):
        """What the configure runs with. Agents differ in their language, so it has one of its own."""
        language = {name: None for name in os.environ if name.startswith("LC_")} | {"LANG": LANGUAGE, "LC_ALL": LANGUAGE}
        return {**language, "KHAOZ_SDL_PROBE_CONTEXT": self.context, "KHAOZ_SDL_PROBE_STORE": str(self.store),
                "KHAOZ_SDL_PROBE_PYTHON": sys.executable, "KHAOZ_SDL_PROBE_PATH": os.environ.get("PATH", ""),
                "KHAOZ_SDL_PROBE_SDK": self.sdk, "KHAOZ_SDL_PROBE_OVERRIDES": ";".join(OVERRIDE_NAMES)}

    def publish(self, folder):
        """Publish a capture only after its configure succeeded."""
        capture = folder / CAPTURE
        try:
            key, *rows = capture.read_text(encoding="utf-8").splitlines()
            if not KEY.fullmatch(key) or not rows:
                return
            answers = {}
            for row in rows:
                name, *answer = row.split("\t")
                if not _safe_answer(name, answer) or name in answers:
                    return
                answers[name] = answer
            write_json(self.store / f"{key}.json", {"answers": answers, "digest": digest([key, answers])})
        except (OSError, ValueError):
            pass


if __name__ == "__main__":
    store, key = sys.argv[1:]
    rows = seed_rows(Path(store), key)
    if rows:
        print("\n".join(rows))
