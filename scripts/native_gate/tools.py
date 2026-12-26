"""Tools the steps run and the environment that changes their results."""

import json
import os
from pathlib import Path
import platform
import re
import shutil
import subprocess
import sys

from .tree import GateError

PREFIXES = (Path("/opt/homebrew"), Path("/usr/local"))
# CMake takes these up when it first configures a folder.
COMPILE_VARIABLES = re.compile(r"(?:CMAKE_|PKG_CONFIG|CLANG).*|.*(?:FLAGS|_INCLUDE_PATH|_DEPLOYMENT_TARGET)"
                               r"|CC|CXX|OBJC|OBJCXX|CPATH|LIBRARY_PATH|SDKROOT|DEVELOPER_DIR")
RESULT_VARIABLES = re.compile(
    r"(?:KE_|KHAOZ|Khaoz|DOTNET_|COMPlus_|MSBUILD|NUGET_|VK_|MVK_|MTL_|METAL_|DYLD_|LD_|SDL_|ASAN_|UBSAN_|LC_).*|LANG|TZ|"
    + COMPILE_VARIABLES.pattern)
# Every build on this machine would share reused MSBuild nodes and compiler servers. A node keeps the environment it
# started with, and the gate ends a server together with the command that started it.
DOTNET_ENVIRONMENT = {"MSBUILDDISABLENODEREUSE": "1", "DOTNET_NOLOGO": "1", "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
                      "SharedCompilationId": f"ke-gate-{os.getpid()}"}
SCRIPT_TOOLS = ("bash", "clang", "cmake", "dotnet", "git", "jq", "ninja", "node", "perl", "ruby")


def host_rid():
    system = {"Darwin": "osx", "Linux": "linux"}.get(platform.system())
    if system is None:
        raise GateError("The native gate runs on macOS and Linux")
    return f"{system}-{'arm64' if platform.machine().lower() in ('arm64', 'aarch64') else 'x64'}"


def in_ci(environment=os.environ):
    return any(environment.get(name, "").lower() not in ("", "0", "false") for name in ("CI", "GITHUB_ACTIONS", "TF_BUILD"))


def result_environment(variables=RESULT_VARIABLES):
    return {name: value for name, value in sorted(os.environ.items()) if variables.fullmatch(name)}


def cache_folder():
    """What worktrees share: probe answers and step times. Neither holds a verdict."""
    return Path(os.environ.get("XDG_CACHE_HOME") or Path.home() / ".cache") / "khaozengine/native-gate"


class Tools:
    """Finds each tool once and describes it by path and version."""

    def __init__(self, root):
        self.recipe = json.loads((root / "native/ci/build-recipe.json").read_text(encoding="utf-8"))["linux_verification"]
        self._versions = {}

    def _llvm(self, name, package):
        """The recipe pins LLVM tools as Python packages. A tool of the same major version stands in for clang-tidy."""
        if chosen := os.environ.get(name.upper().replace("-", "_")):
            return [chosen]
        version = package.partition("==")[2]
        major = version.partition(".")[0]
        candidates = [shutil.which(f"{name}-{major}"), *(prefix / f"opt/llvm@{major}/bin/{name}" for prefix in PREFIXES),
                      Path(f"/usr/lib/llvm-{major}/bin/{name}")]
        return next(([str(path)] for path in candidates if path and Path(path).exists()), None)

    def clang_tidy(self):
        command = self._llvm("clang-tidy", self.recipe["tidy_package"])
        if command is None:
            raise GateError(f"No {self.recipe['tidy_package']}. Install LLVM of that major version or set CLANG_TIDY")
        return command

    def clang_format(self):
        package = self.recipe["format_package"]
        if "CLANG_FORMAT" not in os.environ and shutil.which("uvx"):
            return ["uvx", "--from", package, "clang-format"]
        command = self._llvm("clang-format", package)
        if command is None:
            raise GateError(f"No {package}. Install uv, LLVM of that major version or set CLANG_FORMAT")
        return command

    def describe(self, *command):
        """The resolved path and version text of a tool."""
        if command not in self._versions:
            path = shutil.which(command[0])
            if path is None:
                raise GateError(f"{command[0]} is not on PATH")
            result = subprocess.run([path, *command[1:]], capture_output=True, text=True)
            if result.returncode != 0:
                raise GateError(f"{' '.join(command)}: {result.stderr.strip()}")
            self._versions[command] = f"{os.path.realpath(path)}: {result.stdout.strip()}"
        return self._versions[command]

    def named(self, words):
        """The version of each tool that a script names and this machine has."""
        return [self.describe(name, "--version") for name in SCRIPT_TOOLS if name in words and shutil.which(name)]

    def compiler(self):
        sdk = self.describe("xcrun", "--show-sdk-version") if sys.platform == "darwin" else ""
        return [self.describe(os.environ.get("CXX", "c++"), "--version"), sdk]

    def system(self):
        return platform.platform()

    def python(self):
        return f"{sys.executable}: {sys.version}"

    def dotnet(self):
        return self.describe("dotnet", "--version")
